using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Domain.Matching;

/// <summary>
/// One user's stored score for one job.
/// </summary>
/// <remarks>
/// <para>
/// Personal, unlike the <see cref="Job"/> it points at. The catalogue is the provider's and the same
/// for everyone; what a person's profile makes of it is theirs, which is why this carries an owner
/// and the job does not.
/// </para>
/// <para>
/// A stored score rather than one computed per request. The list is sorted and filtered by it, and
/// sorting on a value computed in memory means reading every job to show twenty of them. The price
/// of storing it is that the rows can fall behind the rule that produced them, which is what
/// <see cref="AlgorithmVersion"/> is for.
/// </para>
/// </remarks>
public sealed class JobMatch : IUserOwned
{
    private List<ScoredSkill> _matched = [];
    private List<ScoredSkill> _missing = [];

    private JobMatch()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid JobId { get; private set; }

    /// <summary>
    /// The score, 0 to 100. The column the job list is ordered by, which is why it is a column and
    /// not a property of a JSON document.
    /// </summary>
    public int Value { get; private set; }

    /// <inheritdoc cref="MatchScore.SkillsScore"/>
    public int SkillsScore { get; private set; }

    /// <inheritdoc cref="MatchScore.SeniorityAdjustment"/>
    public int SeniorityAdjustment { get; private set; }

    /// <inheritdoc cref="MatchScore.HiringModelAdjustment"/>
    public int HiringModelAdjustment { get; private set; }

    /// <inheritdoc cref="MatchScore.SkillsUnknown"/>
    public bool SkillsUnknown { get; private set; }

    /// <summary>
    /// The version of the rule that produced this row, from <see cref="JobScorer.Version"/>.
    /// </summary>
    /// <remarks>
    /// Stored so a score can be told apart from the rule that made it. After the formula changes,
    /// every row still carrying the old version is a score nobody should trust — and because the
    /// version takes part in <see cref="MatchScore"/>'s equality, the next recalculation sees every
    /// one of them as changed and rewrites it without needing a migration to go and find them.
    /// </remarks>
    public int AlgorithmVersion { get; private set; }

    /// <inheritdoc cref="MatchScore.Matched"/>
    public IReadOnlyList<ScoredSkill> Matched => _matched;

    /// <inheritdoc cref="MatchScore.Missing"/>
    public IReadOnlyList<ScoredSkill> Missing => _missing;

    /// <summary>
    /// When this score last changed — not when it was last checked.
    /// </summary>
    /// <remarks>
    /// A recalculation that finds the same answer leaves this alone, the same property
    /// <c>Profile.UpdatedAt</c> has. It means a screen can say "this score has not moved since
    /// Tuesday" truthfully, where the other reading would show every row as fresh after every sync
    /// round and say nothing at all.
    /// </remarks>
    public DateTimeOffset ComputedAt { get; private set; }

    /// <summary>
    /// The stored score, reassembled.
    /// </summary>
    /// <remarks>
    /// The round trip is what makes <see cref="Update"/> able to compare. Keeping the parts as
    /// columns and the whole as a value object means the database can sort on the number while the
    /// domain still deals in one thing.
    /// </remarks>
    public MatchScore Score => new()
    {
        AlgorithmVersion = AlgorithmVersion,
        Value = Value,
        SkillsScore = SkillsScore,
        SeniorityAdjustment = SeniorityAdjustment,
        HiringModelAdjustment = HiringModelAdjustment,
        SkillsUnknown = SkillsUnknown,
        Matched = _matched,
        Missing = _missing,
    };

    /// <summary>
    /// A user's first score for a job.
    /// </summary>
    public static JobMatch For(Guid userId, Guid jobId, MatchScore score, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(score);

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A match needs an owner.", nameof(userId));
        }

        if (jobId == Guid.Empty)
        {
            throw new ArgumentException("A match needs a job.", nameof(jobId));
        }

        var match = new JobMatch
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            JobId = jobId,
        };

        match.Write(score, at);

        return match;
    }

    /// <summary>
    /// Brings the score up to date.
    /// </summary>
    /// <returns><see langword="true"/> when anything changed.</returns>
    /// <remarks>
    /// The return value is the point, as with <c>Job.Refresh</c>. A recalculation walks every job
    /// for every user, so without it each pass would write the whole table and
    /// <see cref="ComputedAt"/> would mean "when the last sync ran" — which the sync run already
    /// records, for everybody, in one row.
    /// </remarks>
    public bool Update(MatchScore score, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(score);

        if (score == Score)
        {
            return false;
        }

        Write(score, at);

        return true;
    }

    private void Write(MatchScore score, DateTimeOffset at)
    {
        AlgorithmVersion = score.AlgorithmVersion;
        Value = score.Value;
        SkillsScore = score.SkillsScore;
        SeniorityAdjustment = score.SeniorityAdjustment;
        HiringModelAdjustment = score.HiringModelAdjustment;
        SkillsUnknown = score.SkillsUnknown;

        // Copied rather than assigned: the lists belong to the caller's MatchScore, which is a
        // value it may keep and reuse. Sharing the instance would let a later score mutate a row
        // that was never saved.
        _matched = [.. score.Matched];
        _missing = [.. score.Missing];

        ComputedAt = at;
    }
}
