using FluentValidation;
using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Jobs;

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
    }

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
