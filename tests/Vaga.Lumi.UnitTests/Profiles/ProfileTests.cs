using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Profiles;

namespace Vaga.Lumi.UnitTests.Profiles;

/// <summary>
/// The profile aggregate: what a whole-profile save accepts, and how it decides something changed.
/// </summary>
public sealed class ProfileTests
{
    private static readonly Guid Owner = Guid.CreateVersion7();

    private static readonly DateTimeOffset Created =
        new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Later = Created.AddHours(3);

    [Fact]
    public void Create_Starts_AnEmptyProfileForTheUser()
    {
        var profile = Profile.Create(Owner, Created);

        Assert.NotEqual(Guid.Empty, profile.Id);
        Assert.Equal(Owner, profile.UserId);
        Assert.Null(profile.TargetSeniority);
        Assert.Empty(profile.Skills);
        Assert.Empty(profile.PreferredHiringModels);
        Assert.Equal(Created, profile.CreatedAt);
        Assert.Equal(Created, profile.UpdatedAt);
    }

    [Fact]
    public void Create_Refuses_AProfileWithNoOwner()
    {
        Assert.Throws<ArgumentException>(() => Profile.Create(Guid.Empty, Created));
    }

    [Fact]
    public void Replace_Stores_TheWholeDraft()
    {
        var profile = Profile.Create(Owner, Created);

        var changed = profile.Replace(Draft(), Later);

        Assert.True(changed);
        Assert.Equal(JobSeniority.Mid, profile.TargetSeniority);
        Assert.Equal([JobHiringModel.Pj, JobHiringModel.Eor], profile.PreferredHiringModels);
        Assert.Equal(["csharp", "postgresql"], profile.Skills.Select(skill => skill.Key.Value));
        Assert.Equal(Later, profile.UpdatedAt);
    }

    /// <summary>
    /// The point of the return value. A screen that saves on every blur must not rewrite the row,
    /// and must not move <see cref="Profile.UpdatedAt"/>, when nothing is different — a later phase
    /// recomputes every score from that signal.
    /// </summary>
    [Fact]
    public void Replace_Reports_NoChangeWhenTheDraftIsTheSame()
    {
        var profile = Profile.Create(Owner, Created);
        profile.Replace(Draft(), Later);

        var changed = profile.Replace(Draft(), Later.AddDays(1));

        Assert.False(changed);
        Assert.Equal(Later, profile.UpdatedAt);
    }

    [Fact]
    public void Replace_Notices_AMovedWeight()
    {
        var profile = Profile.Create(Owner, Created);
        profile.Replace(Draft(), Created);

        var changed = profile.Replace(
            Draft() with { Skills = [ProfileSkill.Create("C#", 4), ProfileSkill.Create("Postgres", 3)] },
            Later);

        Assert.True(changed);
        Assert.Equal(Later, profile.UpdatedAt);
    }

    /// <summary>
    /// Order is part of the profile: it is the order the screen lists the skills in, so reordering
    /// them is a change worth storing.
    /// </summary>
    [Fact]
    public void Replace_Notices_AReorderedList()
    {
        var profile = Profile.Create(Owner, Created);
        profile.Replace(Draft(), Created);

        var changed = profile.Replace(
            Draft() with { Skills = [.. Draft().Skills.Reverse()] },
            Later);

        Assert.True(changed);
    }

    [Fact]
    public void Replace_Removes_WhatTheDraftLeavesOut()
    {
        var profile = Profile.Create(Owner, Created);
        profile.Replace(Draft(), Created);

        profile.Replace(new ProfileDraft(), Later);

        Assert.Empty(profile.Skills);
        Assert.Empty(profile.PreferredHiringModels);
        Assert.Null(profile.TargetSeniority);
    }

    /// <summary>
    /// Two spellings of one skill are refused, not merged. Merging would have to choose a weight,
    /// and either choice silently discards something that was typed deliberately.
    /// </summary>
    [Fact]
    public void Replace_Refuses_TwoSpellingsOfTheSameSkill()
    {
        var profile = Profile.Create(Owner, Created);

        var exception = Assert.Throws<ArgumentException>(() => profile.Replace(
            new ProfileDraft
            {
                Skills = [ProfileSkill.Create("Postgres", 3), ProfileSkill.Create("PostgreSQL", 5)],
            },
            Later));

        Assert.Contains("postgresql", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A refused draft must leave the profile as it was. Half a profile stored is worse than none.
    /// </summary>
    [Fact]
    public void Replace_Keeps_TheProfileIntactWhenTheDraftIsRefused()
    {
        var profile = Profile.Create(Owner, Created);
        profile.Replace(Draft(), Created);

        Assert.Throws<ArgumentException>(() => profile.Replace(
            new ProfileDraft
            {
                Skills = [ProfileSkill.Create("C#", 1), ProfileSkill.Create("c sharp", 2)],
            },
            Later));

        Assert.Equal(2, profile.Skills.Count);
        Assert.Equal(JobSeniority.Mid, profile.TargetSeniority);
        Assert.Equal(Created, profile.UpdatedAt);
    }

    [Fact]
    public void Replace_Refuses_MoreSkillsThanTheLimit()
    {
        var profile = Profile.Create(Owner, Created);
        var skills = Enumerable.Range(0, Profile.MaxSkills + 1)
            .Select(index => ProfileSkill.Create($"skill-{index}", 3))
            .ToArray();

        Assert.Throws<ArgumentException>(
            () => profile.Replace(new ProfileDraft { Skills = skills }, Later));
    }

    /// <summary>
    /// A repeated contract preference carries no second piece of information, so it is dropped
    /// rather than refused — the opposite of a repeated skill, which carries a second weight.
    /// </summary>
    [Fact]
    public void Replace_Drops_ARepeatedHiringModel()
    {
        var profile = Profile.Create(Owner, Created);

        profile.Replace(
            new ProfileDraft
            {
                PreferredHiringModels = [JobHiringModel.Pj, JobHiringModel.Pj, JobHiringModel.Clt],
            },
            Later);

        Assert.Equal([JobHiringModel.Pj, JobHiringModel.Clt], profile.PreferredHiringModels);
    }

    [Fact]
    public void Replace_Refuses_AnUndefinedEnumValue()
    {
        var profile = Profile.Create(Owner, Created);

        Assert.Throws<ArgumentException>(() => profile.Replace(
            new ProfileDraft { PreferredHiringModels = [(JobHiringModel)99] },
            Later));

        Assert.Throws<ArgumentException>(() => profile.Replace(
            new ProfileDraft { TargetSeniority = (JobSeniority)99 },
            Later));
    }

    [Fact]
    public void Replace_Refuses_ANullDraft()
    {
        var profile = Profile.Create(Owner, Created);

        Assert.Throws<ArgumentNullException>(() => profile.Replace(null!, Later));
    }

    private static ProfileDraft Draft() => new()
    {
        TargetSeniority = JobSeniority.Mid,
        PreferredHiringModels = [JobHiringModel.Pj, JobHiringModel.Eor],
        Skills = [ProfileSkill.Create("C#", 5, 7), ProfileSkill.Create("Postgres", 3)],
    };
}
