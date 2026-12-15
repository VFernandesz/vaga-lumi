using FluentValidation;
using Vaga.Lumi.Api.Authentication;
using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Api.Jobs;

internal static class JobEndpoints
{
    public static void MapJobEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Authorisation on the group. The catalogue itself is the provider's and shared, but the
        // score beside each job is the reader's, so this list is personal even where its rows are
        // not — and a route added here later is protected by default rather than by whoever adds it
        // remembering to.
        var group = endpoints.MapGroup("/jobs")
            .RequireAuthorization();

        group.MapGet("/", async (
            [AsParameters] JobListRequest request,
            IValidator<JobListRequest> validator,
            IJobListStore store,
            CancellationToken cancellationToken) =>
        {
            var validation = await validator
                .ValidateAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!validation.IsValid)
            {
                return Results.ValidationProblem(validation.ToDictionary());
            }

            var page = await store
                .ListAsync(JobWire.ToQuery(request), cancellationToken)
                .ConfigureAwait(false);

            return Results.Ok(Describe(page));
        })
        .WithName("Jobs");

        // One job, by the slug the list handed out. The advert travels with it, which is why this
        // route exists at all rather than the list carrying everything.
        group.MapGet("/{slug}", async (
            string slug,
            JobReader reader,
            CancellationToken cancellationToken) =>
        {
            if (TooLong(slug) is { } refusal)
            {
                return refusal;
            }

            var job = await reader.FindAsync(slug, cancellationToken).ConfigureAwait(false);

            return job is null ? Results.NotFound() : Results.Ok(Describe(job));
        })
        .WithName("Job");

        MapInterest(group, "tracking", "Tracking", JobInterestAction.Track, JobInterestAction.Untrack);
        MapInterest(group, "hidden", "Hidden", JobInterestAction.Hide, JobInterestAction.Unhide);

        // Where the process stands. A PUT, because a stage is a value being set rather than an
        // event being posted: sending the same stage twice leaves one process at one stage, which
        // is what makes a flaky connection harmless. Taking the job off the board is the DELETE
        // on `tracking` above, not a stage of its own.
        group.MapPut("/{slug}/stage", async (
            string slug,
            MoveStageRequest request,
            IValidator<MoveStageRequest> validator,
            IJobInterestStore store,
            CancellationToken cancellationToken) =>
        {
            if (TooLong(slug) is { } refusal)
            {
                return refusal;
            }

            var validation = await validator
                .ValidateAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!validation.IsValid)
            {
                return Results.ValidationProblem(validation.ToDictionary());
            }

            var applied = await store
                .MoveAsync(slug, PipelineWire.ToMove(request), cancellationToken)
                .ConfigureAwait(false);

            return applied is { } result ? Results.Ok(Describe(result.State)) : Results.NotFound();
        })
        .AddEndpointFilter<AntiforgeryFilter>()
        .WithName("MoveStage");

        // Something that happened, without moving anything. A POST, because each call adds a row:
        // two identical notes are two things said, and the one case where repeating it by accident
        // is unwelcome — a double-submitted form — is cheaper to fix with another note than with a
        // method that pretends the history is a value.
        group.MapPost("/{slug}/events", async (
            string slug,
            AddEventRequest request,
            IValidator<AddEventRequest> validator,
            IJobInterestStore store,
            CancellationToken cancellationToken) =>
        {
            if (TooLong(slug) is { } refusal)
            {
                return refusal;
            }

            var validation = await validator
                .ValidateAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!validation.IsValid)
            {
                return Results.ValidationProblem(validation.ToDictionary());
            }

            var written = await store
                .AddNoteAsync(slug, PipelineWire.ToNote(request), cancellationToken)
                .ConfigureAwait(false);

            return written.Outcome switch
            {
                PipelineWriteOutcome.Done => Results.Ok(Describe(written.Event!)),
                PipelineWriteOutcome.NoSuchJob => Results.NotFound(),

                // The job exists and the note does not fit it yet: a 409 and not a 404, so a
                // client can tell "no such job" from "save it first".
                PipelineWriteOutcome.NotInThePipeline => Results.Problem(
                    title: "This job is not in your pipeline.",
                    detail: "Save the job before writing in its history.",
                    statusCode: StatusCodes.Status409Conflict),
                _ => throw new InvalidOperationException($"Unknown outcome {written.Outcome}."),
            };
        })
        .AddEndpointFilter<AntiforgeryFilter>()
        .WithName("AddJobEvent");
    }

    /// <summary>
    /// The one check worth making before asking the database.
    /// </summary>
    /// <remarks>
    /// A path segment longer than any slug can be is not a job, and turning it into a query would
    /// be work done for an answer already known. Anything else that is not a job is a 404,
    /// because "no such job" is the honest answer to a well-formed slug nobody has.
    /// </remarks>
    internal static IResult? TooLong(string slug) =>
        slug.Length <= Job.SlugMaxLength
            ? null
            : Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["slug"] = [$"A slug cannot be longer than {Job.SlugMaxLength} characters."],
            });

    /// <summary>
    /// One decision as a pair of routes on a sub-resource of the job.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>PUT</c> makes it so, <c>DELETE</c> undoes it, and neither has a body: the state is the
    /// URL and the method, so there is nothing to validate beyond the slug and nothing a client can
    /// get half right. Both are idempotent, which is what lets a double click, a retry after a
    /// timeout and the delivery to the provider in phase 4 all be the same call sent twice. It also
    /// matches the provider's own shape — <c>PUT</c> and <c>DELETE</c> on
    /// <c>/eu/ocultas/{slug}</c> — so forwarding will be one call per call rather than a
    /// translation.
    /// </para>
    /// <para>
    /// Written once for both pairs because the two differ only in the word and the actions. Writing
    /// them out four times would be four places for the antiforgery filter to be forgotten from,
    /// which is exactly the mistake <c>docs/adr/0007</c> is about.
    /// </para>
    /// </remarks>
    private static void MapInterest(
        IEndpointRouteBuilder group,
        string resource,
        string name,
        JobInterestAction set,
        JobInterestAction clear)
    {
        group.MapPut($"/{{slug}}/{resource}", Apply(set))
            .AddEndpointFilter<AntiforgeryFilter>()
            .WithName($"Set{name}");

        group.MapDelete($"/{{slug}}/{resource}", Apply(clear))
            .AddEndpointFilter<AntiforgeryFilter>()
            .WithName($"Clear{name}");
    }

    /// <summary>
    /// The handler both methods of a pair share.
    /// </summary>
    /// <remarks>
    /// Answers with the resulting state rather than with 204, so a screen that has just hidden a
    /// job knows what to draw without asking again — and so the two methods answer the same body,
    /// which is what makes "did this take effect" a question a client never has to ask twice.
    /// </remarks>
    private static Delegate Apply(JobInterestAction action) => async (
        string slug,
        IJobInterestStore store,
        CancellationToken cancellationToken) =>
    {
        if (TooLong(slug) is { } refusal)
        {
            return refusal;
        }

        var applied = await store
            .ApplyAsync(slug, action, cancellationToken)
            .ConfigureAwait(false);

        // No such job in the catalogue. A 404 and not a 204: a client that hid something which does
        // not exist has to be able to tell, or a typo in a slug looks like a decision recorded.
        return applied is { } result ? Results.Ok(Describe(result.State)) : Results.NotFound();
    };

    private static JobInterestResponse Describe(JobInterestState interest) => new(
        interest.Tracked,
        interest.Stage?.ToString(),
        interest.StageSince,
        interest.Outcome?.ToString(),
        interest.TrackedAt,
        interest.Hidden,
        interest.HiddenAt,
        interest.Sync.ToString(),
        interest.DeliveryFailure?.ToString());

    /// <summary>
    /// One job as the wire sees it.
    /// </summary>
    /// <remarks>
    /// The advert arrives here already sanitised: <see cref="JobReader"/> is the only way this
    /// endpoint can reach a job, and sanitising is the whole of what it adds to the store.
    /// </remarks>
    private static JobDetailResponse Describe(JobDetail job) => new(
        job.Slug,
        job.Title,
        job.CompanyName,
        job.CompanySlug,
        job.Location,
        job.HiringInBrazil.ToString(),
        job.IsRemote,
        job.WorkMode?.ToString(),
        job.RemoteVerified,
        job.Seniority?.ToString(),
        [.. job.Skills.Select(Describe)],
        [.. job.HiringModels.Select(model => model.ToString())],
        job.Status.ToString(),
        job.PublishedAt,
        job.ClosedAt,
        job.SourceUrl,
        job.ApplyUrl,
        job.DescriptionMarkdown,
        job.Match is { } match
            ? new JobMatchDetailResponse(
                match.Value,
                match.SkillsScore,
                match.SeniorityAdjustment,
                match.HiringModelAdjustment,
                match.SkillsUnknown,
                match.AlgorithmVersion,
                match.ComputedAt,
                [.. match.Matched.Select(Describe)],
                [.. match.Missing.Select(Describe)])
            : null,
        Describe(job.Interest),
        [.. job.Events.Select(Describe)]);

    /// <summary>One row of the process's history, newest first as the store read them.</summary>
    private static PipelineEventResponse Describe(PipelineEventView row) => new(
        row.Kind.ToString(),
        row.FromStage?.ToString(),
        row.ToStage?.ToString(),
        row.Outcome?.ToString(),
        row.Note,
        row.OccurredAt);

    private static JobSkillResponse Describe(JobSkill skill) =>
        new(skill.Name, skill.Importance.ToString());

    private static JobListResponse Describe(JobListPage page) => new(
        [.. page.Items.Select(Describe)],
        page.Total,
        page.Page,
        page.PageSize);

    /// <summary>
    /// One listing as the wire sees it.
    /// </summary>
    /// <remarks>
    /// The enums travel as their names, like everywhere else here: a client reading <c>"Mid"</c>
    /// needs no table, and renumbering an enum must not change what a URL means.
    /// </remarks>
    private static JobSummaryResponse Describe(JobListing job) => new(
        job.Slug,
        job.Title,
        job.CompanyName,
        job.Location,
        job.Seniority?.ToString(),
        [.. job.HiringModels.Select(model => model.ToString())],
        job.Status.ToString(),
        job.PublishedAt,
        job.Match is { } match
            ? new JobMatchResponse(
                match.Value,
                match.SkillsUnknown,
                match.Matched,
                match.Missing)
            : null,
        Describe(job.Interest));
}
