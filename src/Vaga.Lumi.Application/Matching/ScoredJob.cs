using Vaga.Lumi.Domain.Matching;

namespace Vaga.Lumi.Application.Matching;

/// <summary>
/// A job's id and what it scored.
/// </summary>
/// <remarks>
/// The whole <c>Job</c> is not passed to the store: the score is already computed, and the
/// store's only question is which row to write it on. Passing the entity would invite a store that
/// reads the job's fields and a second place where scoring could happen.
/// </remarks>
/// <param name="JobId">The job this score is for.</param>
/// <param name="Score">The score, as <see cref="JobScorer"/> computed it.</param>
public readonly record struct ScoredJob(Guid JobId, MatchScore Score);
