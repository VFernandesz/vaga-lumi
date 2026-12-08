namespace Vaga.Lumi.Domain.Matching;

/// <summary>
/// How well one job fits one profile, and why.
/// </summary>
/// <remarks>
/// <para>
/// The reasons travel with the number on purpose. A score of 0 to 100 that cannot be explained is a
/// number people learn to distrust and then ignore; the plan's requirement is that every score shows
/// its reason, so the parts that produced it are here rather than recomputed for display.
/// </para>
/// <para>
/// The score only ever sorts and filters. No job is hidden by it — that is the plan's rule, and it
/// is why a low score never needs to be defensible as a verdict, only as an ordering.
/// </para>
/// </remarks>
public sealed record MatchScore
{
    /// <summary>
    /// The version of the rule that produced this. Stored beside the number so a formula change is
    /// detectable afterwards: without it, a recomputation has no way to tell a score it has already
    /// updated from one the previous version left behind.
    /// </summary>
    public required int AlgorithmVersion { get; init; }

    /// <summary>The number, 0 to 100, after the adjustments and clamping.</summary>
    public required int Value { get; init; }

    /// <summary>
    /// The weighted coverage of the job's skills by the profile's, 0 to 100, before any adjustment.
    /// The bulk of the score, and the part worth showing first.
    /// </summary>
    public required int SkillsScore { get; init; }

    /// <summary>
    /// What the seniority comparison added or took away. Zero when the job or the profile is silent
    /// about it — an unknown is never treated as a mismatch.
    /// </summary>
    public required int SeniorityAdjustment { get; init; }

    /// <summary>
    /// What the contract comparison added or took away, on the same terms.
    /// </summary>
    public required int HiringModelAdjustment { get; init; }

    /// <summary>
    /// Whether the job listed no skills this rule could read, which makes
    /// <see cref="SkillsScore"/> a neutral value rather than a measurement.
    /// </summary>
    /// <remarks>
    /// Worth a flag of its own rather than being inferred from an empty
    /// <see cref="Matched"/> and <see cref="Missing"/>: a screen should say "a vaga não listou
    /// skills" instead of showing a 50 it cannot account for.
    /// </remarks>
    public required bool SkillsUnknown { get; init; }

    /// <summary>The job's skills the profile has, in the job's order of importance.</summary>
    public IReadOnlyList<ScoredSkill> Matched { get; init; } = [];

    /// <summary>The job's skills the profile does not have, in the same order.</summary>
    public IReadOnlyList<ScoredSkill> Missing { get; init; } = [];

    /// <summary>
    /// Value equality, the two lists included.
    /// </summary>
    /// <remarks>
    /// Written by hand because a record compares collection properties by reference, so the same
    /// score computed twice would come out unequal. That is not a test convenience: the
    /// recomputation this exists for decides whether to write by comparing a fresh score with the
    /// stored one, and under reference equality it would rewrite every row on every round.
    /// </remarks>
    public bool Equals(MatchScore? other) =>
        other is not null
        && AlgorithmVersion == other.AlgorithmVersion
        && Value == other.Value
        && SkillsScore == other.SkillsScore
        && SeniorityAdjustment == other.SeniorityAdjustment
        && HiringModelAdjustment == other.HiringModelAdjustment
        && SkillsUnknown == other.SkillsUnknown
        && Matched.SequenceEqual(other.Matched)
        && Missing.SequenceEqual(other.Missing);

    /// <remarks>
    /// The counts stand in for the lists' contents. Two scores that differ only in which skills
    /// matched will collide in a hash bucket and be separated by <see cref="Equals(MatchScore)"/>,
    /// which is the trade a hash is for — and cheaper than hashing every skill of every job.
    /// </remarks>
    public override int GetHashCode() => HashCode.Combine(
        AlgorithmVersion,
        Value,
        SkillsScore,
        SeniorityAdjustment,
        HiringModelAdjustment,
        SkillsUnknown,
        Matched.Count,
        Missing.Count);
}
