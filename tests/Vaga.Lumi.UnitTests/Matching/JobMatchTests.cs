using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.UnitTests.Matching;

/// <summary>
/// The stored score: what it keeps, and when it admits to having changed.
/// </summary>
/// <remarks>
/// <see cref="JobMatch.Update"/> is the method the whole recalculation leans on. A version of it
/// that always reported a change would rewrite every row on every sync round and make
/// <see cref="JobMatch.ComputedAt"/> meaningless; one that never did would leave a wrong score on
/// screen for good. Both failures are silent, so both are pinned here.
/// </remarks>
public sealed class JobMatchTests
{
    private static readonly Guid Owner = Guid.CreateVersion7();

    private static readonly Guid JobId = Guid.CreateVersion7();

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Later = Now.AddHours(12);

    [Fact]
    public void For_Keeps_EveryPartOfTheScore()
    {
        var score = Score(value: 73, matched: ["dotnet"], missing: ["kubernetes"]);

        var match = JobMatch.For(Owner, JobId, score, Now);

        Assert.Equal(Owner, match.UserId);
        Assert.Equal(JobId, match.JobId);
        Assert.Equal(Now, match.ComputedAt);
        Assert.Equal(score, match.Score);
        Assert.Equal(["dotnet"], match.Matched.Select(skill => skill.Key.Value));
        Assert.Equal(["kubernetes"], match.Missing.Select(skill => skill.Key.Value));
    }

    [Fact]
    public void For_Refuses_AMatchWithNoOwner()
    {
        Assert.Throws<ArgumentException>(() => JobMatch.For(Guid.Empty, JobId, Score(), Now));
    }

    [Fact]
    public void For_Refuses_AMatchWithNoJob()
    {
        Assert.Throws<ArgumentException>(() => JobMatch.For(Owner, Guid.Empty, Score(), Now));
    }

    /// <summary>
    /// The property the recalculation is built on: the same score, computed again, is not a change.
    /// </summary>
    [Fact]
    public void Update_Reports_NoChangeForAnIdenticalScore()
    {
        var match = JobMatch.For(Owner, JobId, Score(value: 73, matched: ["dotnet"]), Now);

        var changed = match.Update(Score(value: 73, matched: ["dotnet"]), Later);

        Assert.False(changed);
        Assert.Equal(Now, match.ComputedAt);
    }

    [Fact]
    public void Update_Moves_TheScoreAndTheTimestamp()
    {
        var match = JobMatch.For(Owner, JobId, Score(value: 73), Now);

        var changed = match.Update(Score(value: 40), Later);

        Assert.True(changed);
        Assert.Equal(40, match.Value);
        Assert.Equal(Later, match.ComputedAt);
    }

    /// <summary>
    /// A score that changed only in which skills it names is still a change. The explanation is
    /// shown beside the number, so an explanation that no longer matches the profile is as wrong as
    /// a number that does not.
    /// </summary>
    [Fact]
    public void Update_Notices_AnExplanationThatMoved()
    {
        var match = JobMatch.For(Owner, JobId, Score(matched: ["dotnet"], missing: ["docker"]), Now);

        var changed = match.Update(Score(matched: ["docker"], missing: ["dotnet"]), Later);

        Assert.True(changed);
        Assert.Equal(["docker"], match.Matched.Select(skill => skill.Key.Value));
    }

    /// <summary>
    /// A new rule version is a change even when every number it produced is the same. This is what
    /// lets a formula change reach the stored rows without a migration going to find them.
    /// </summary>
    [Fact]
    public void Update_Notices_ANewRuleVersion()
    {
        var match = JobMatch.For(Owner, JobId, Score(version: 1), Now);

        var changed = match.Update(Score(version: 2), Later);

        Assert.True(changed);
        Assert.Equal(2, match.AlgorithmVersion);
    }

    /// <summary>
    /// The stored lists are copies. The caller's <see cref="MatchScore"/> is a value it may hold on
    /// to and reuse, and a row that shared its list could be changed by code that never touched it.
    /// </summary>
    [Fact]
    public void Update_Copies_TheSkillLists()
    {
        var matched = new List<ScoredSkill> { Skill("dotnet") };
        var match = JobMatch.For(
            Owner,
            JobId,
            new MatchScore
            {
                AlgorithmVersion = 1,
                Value = 50,
                SkillsScore = 50,
                SeniorityAdjustment = 0,
                HiringModelAdjustment = 0,
                SkillsUnknown = false,
                Matched = matched,
            },
            Now);

        matched.Add(Skill("docker"));

        Assert.Single(match.Matched);
    }

    [Fact]
    public void Update_Refuses_ANullScore()
    {
        var match = JobMatch.For(Owner, JobId, Score(), Now);

        Assert.Throws<ArgumentNullException>(() => match.Update(null!, Later));
    }

    private static MatchScore Score(
        int value = 50,
        int version = JobScorer.Version,
        IReadOnlyList<string>? matched = null,
        IReadOnlyList<string>? missing = null) =>
        new()
        {
            AlgorithmVersion = version,
            Value = value,
            SkillsScore = value,
            SeniorityAdjustment = 0,
            HiringModelAdjustment = 0,
            SkillsUnknown = false,
            Matched = [.. (matched ?? []).Select(Skill)],
            Missing = [.. (missing ?? []).Select(Skill)],
        };

    private static ScoredSkill Skill(string key) => new(
        SkillKey.From(key),
        SkillVocabulary.DisplayFor(SkillKey.From(key)) ?? key,
        SkillImportance.Core);
}
