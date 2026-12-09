using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;

namespace Vaga.Lumi.Api.Pipeline;

internal static class PipelineEndpoints
{
    public static void MapPipelineEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // The whole group is personal — it is nothing but one person's decisions — so
        // authorisation goes on the group and a route added here later is protected by default
        // rather than by whoever adds it remembering to.
        var group = endpoints.MapGroup("/pipeline")
            .RequireAuthorization();

        // Read-only, and the writes live on the job they are about
        // (PUT /jobs/{slug}/stage, POST /jobs/{slug}/events). A board is a projection: there is
        // nothing here to address, and a PUT on it would be a client telling the server what the
        // board should look like, which is the opposite of how it is built.
        group.MapGet("/", async (
            IPipelineStore store,
            CancellationToken cancellationToken) =>
        {
            var board = await store.ReadBoardAsync(cancellationToken).ConfigureAwait(false);

            return Results.Ok(Describe(board));
        })
        .WithName("Pipeline");
    }

    private static PipelineResponse Describe(PipelineBoard board) => new(
        [.. board.Columns.Select(Describe)],
        board.Total,
        board.Shown,
        board.Truncated);

    private static PipelineColumnResponse Describe(PipelineColumn column) => new(
        column.Stage.ToString(),
        column.Cards.Count,
        [.. column.Cards.Select(Describe)]);

    /// <summary>
    /// One card, with its enums as their names like everywhere else here.
    /// </summary>
    private static PipelineCardResponse Describe(PipelineCard card) => new(
        card.Slug,
        card.Title,
        card.CompanyName,
        card.JobStatus.ToString(),
        card.Stage.ToString(),
        card.StageSince,
        card.Outcome?.ToString(),
        card.TrackedAt,
        card.UpdatedAt,
        card.Score,
        card.Hidden);
}
