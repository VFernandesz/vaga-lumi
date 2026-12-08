using FluentValidation;
using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Domain.Catalog;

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
            // The only thing worth checking before asking the database: a path segment longer than
            // any slug can be is not a job, and turning it into a query would be work done for an
            // answer already known. Anything else that is not a job is a 404, because "no such
            // job" is the honest answer to a well-formed slug nobody has.
            if (slug.Length > Job.SlugMaxLength)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["slug"] = [$"A slug cannot be longer than {Job.SlugMaxLength} characters."],
                });
            }

            var job = await reader.FindAsync(slug, cancellationToken).ConfigureAwait(false);

            return job is null ? Results.NotFound() : Results.Ok(Describe(job));
        })
        .WithName("Job");
    }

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
            : null);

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
            : null);
}
