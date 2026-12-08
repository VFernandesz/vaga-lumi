namespace Vaga.Lumi.Application.Matching;

/// <summary>
/// What one recalculation did.
/// </summary>
/// <remarks>
/// Returned rather than logged, like <c>CatalogSyncReport</c>: this layer has no logging package,
/// and a use case that hands back its outcome is the one that can be tested without a host.
/// </remarks>
public readonly record struct MatchRecalculationReport
{
    /// <summary>
    /// The answer for somebody who has not saved a profile. Nothing was read and nothing written.
    /// </summary>
    public static MatchRecalculationReport NoProfile { get; } = new() { HasProfile = false };

    /// <summary>
    /// Whether there was a profile to score against.
    /// </summary>
    /// <remarks>
    /// False is not a failure. Scoring against no profile is well defined — every skill is missing,
    /// so every job scores zero — but storing a table of zeroes says nothing that an absent row does
    /// not say more cheaply, and the list it would sort is tied either way.
    /// </remarks>
    public bool HasProfile { get; init; }

    /// <summary>How many jobs were read and scored.</summary>
    public int JobsScored { get; init; }

    public int Created { get; init; }

    public int Updated { get; init; }

    /// <summary>
    /// Jobs whose score came out the same. The number that makes idempotence observable.
    /// </summary>
    public int Unchanged { get; init; }

    /// <summary>How many rows were actually written.</summary>
    public int Written => Created + Updated;
}
