using Vaga.Lumi.Application.Interests;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Reads the current user's pipeline.
/// </summary>
/// <remarks>
/// A read port beside <see cref="IJobListStore"/>, and separate from
/// <see cref="IJobInterestStore"/>, which writes. The split is not ceremony: the board is a
/// projection across three tables that no write path needs, and the writes are a single row and
/// its history row, which the board's query would make slower for no reason.
/// </remarks>
public interface IPipelineStore
{
    /// <summary>
    /// The board, with every stage as a column whether or not it holds anything.
    /// </summary>
    /// <remarks>
    /// Scoped to the signed-in user by the global query filter, like every personal read here. A
    /// board is the one screen where a leak would be least obvious and most complete — somebody
    /// else's whole job search, laid out.
    /// </remarks>
    public Task<PipelineBoard> ReadBoardAsync(CancellationToken cancellationToken);
}
