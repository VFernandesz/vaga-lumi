using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Profiles;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.UnitTests.Matching;

/// <summary>
/// Version 1 of the score: what each part contributes, what silence contributes, and the arithmetic
/// of the cases worth pinning exactly.
/// </summary>
/// <remarks>
/// The exact numbers are asserted rather than ranges. A score is stored, sorted on and recomputed,
/// so "roughly 70" is not a property worth defending — if a change moves a number, a test should
/// say which number and by how much, and the version constant should move with it.
/// </remarks>
public sealed class JobScorerTests
{
    private static readonly Guid Owner = Guid.CreateVersion7();

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The version is asserted as a literal, not against <see cref="JobScorer.Version"/>.
    /// </summary>
    /// <remarks>
    /// Compared with the constant, this test passes whatever the constant says, which is the one
    /// thing it must not do: stored scores are stamped with it, and the recomputation decides what
    /// to redo by comparing stamps. Changing the formula means changing this number here as well —
    /// that second edit is the point.
    /// </remarks>
    [Fact]
    public void Score_Stamps_TheRuleVersion()
    {
        var score = JobScorer.Score(Job(), Profile());

        Assert.Equal(1, score.AlgorithmVersion);
        Assert.Equal(JobScorer.Version, score.AlgorithmVersion);
    }

    /// <summary>
    /// Everything the job asks for, at the strongest weight: full marks on skills, and the
    /// adjustments take it over 100 where it is clamped.
    /// </summary>
    [Fact]
    public void Score_Gives_FullMarksForEverythingAtFullWeight()
    {
        var job = Job(
            core: ["C#"],
            listed: ["C#", "PostgreSQL"],
            bonus: ["Docker"],
            seniority: JobSeniority.Mid,
            contracts: [JobHiringModel.Pj]);
        var profile = Profile(
            seniority: JobSeniority.Mid,
            contracts: [JobHiringModel.Pj],
            skills: [Skill("C#", 5), Skill("PostgreSQL", 5), Skill("Docker", 5)]);

        var score = JobScorer.Score(job, profile);

        Assert.Equal(100, score.SkillsScore);
        Assert.Equal(10, score.SeniorityAdjustment);
        Assert.Equal(5, score.HiringModelAdjustment);
        Assert.Equal(100, score.Value);
        Assert.Empty(score.Missing);
    }

    /// <summary>
    /// The weighting, with the arithmetic spelled out. Core is worth 3, a merely listed skill 2, a
    /// bonus 1, and each is scaled by the profile's own weight out of 5.
    /// </summary>
    [Fact]
    public void Score_Weighs_CoreSkillsHeaviest()
    {
        // Core C# (3), listed PostgreSQL (2), bonus Docker (1). Available: (3 + 2 + 1) * 5 = 30.
        var job = Job(core: ["C#"], listed: ["PostgreSQL"], bonus: ["Docker"]);

        // Holds only the core one, at full weight: earned 3 * 5 = 15 of 30.
        var onlyCore = JobScorer.Score(job, Profile(skills: [Skill("C#", 5)]));

        // Holds only the bonus one, at full weight: earned 1 * 5 = 5 of 30.
        var onlyBonus = JobScorer.Score(job, Profile(skills: [Skill("Docker", 5)]));

        Assert.Equal(50, onlyCore.SkillsScore);
        Assert.Equal(17, onlyBonus.SkillsScore);
    }

    /// <summary>
    /// The profile's weight makes coverage partial. "I have touched it" must not score like "this is
    /// what I do", or the weights would be decoration.
    /// </summary>
    [Theory]
    [InlineData(5, 100)]
    [InlineData(4, 80)]
    [InlineData(3, 60)]
    [InlineData(1, 20)]
    public void Score_Scales_CoverageByTheProfilesWeight(int weight, int expected)
    {
        var job = Job(core: ["C#"], listed: []);

        var score = JobScorer.Score(job, Profile(skills: [Skill("C#", weight)]));

        Assert.Equal(expected, score.SkillsScore);
    }

    /// <summary>
    /// The half of adr/0014 this rule completes: the job side is the advertiser's text, and it is
    /// canonicalised here before anything is compared.
    /// </summary>
    [Fact]
    public void Score_Matches_AcrossSpellings()
    {
        var job = Job(core: ["dotnet"], listed: ["Postgres", "k8s"]);
        var profile = Profile(skills: [
            Skill(".NET Core", 5),
            Skill("PostgreSQL", 5),
            Skill("Kubernetes", 5),
        ]);

        var score = JobScorer.Score(job, profile);

        Assert.Equal(100, score.SkillsScore);
        Assert.Empty(score.Missing);
    }

    /// <summary>
    /// What a card needs: which skills are held, which are not, and which of the missing ones the
    /// job called essential. Ordered core first.
    /// </summary>
    [Fact]
    public void Score_Reports_WhatIsHeldAndWhatIsMissing()
    {
        var job = Job(core: ["C#", "Go"], listed: ["postgres"], bonus: ["Kafka"]);
        var profile = Profile(skills: [Skill("C#", 4), Skill("PostgreSQL", 3)]);

        var score = JobScorer.Score(job, profile);

        Assert.Equal(["C#", "PostgreSQL"], score.Matched.Select(skill => skill.Name));
        Assert.Equal(["Go", "Apache Kafka"], score.Missing.Select(skill => skill.Name));
        Assert.Equal(SkillImportance.Core, score.Missing[0].Importance);
        Assert.Equal(SkillImportance.Bonus, score.Missing[1].Importance);
    }

    /// <summary>
    /// The name shown is the vocabulary's spelling, not the advertiser's: the reader sees the same
    /// word here, in their profile and in a filter.
    /// </summary>
    [Fact]
    public void Score_Names_ASkillTheWayTheVocabularyDoes()
    {
        var score = JobScorer.Score(Job(core: ["postgres"], listed: []), Profile());

        Assert.Equal("PostgreSQL", Assert.Single(score.Missing).Name);
        Assert.Equal("postgresql", score.Missing[0].Key.Value);
    }

    /// <summary>
    /// A skill the vocabulary has never heard of keeps the advertiser's text, so the card does not
    /// show a folded key to a person.
    /// </summary>
    [Fact]
    public void Score_Names_AnUnknownSkillAsTheJobWroteIt()
    {
        var score = JobScorer.Score(Job(core: [" Gleam "], listed: []), Profile());

        Assert.Equal("Gleam", Assert.Single(score.Missing).Name);
        Assert.Equal("gleam", score.Missing[0].Key.Value);
    }

    /// <summary>
    /// One requirement, not two. A job that lists two spellings of a skill would otherwise count it
    /// twice in the denominator and twice in the explanation.
    /// </summary>
    [Fact]
    public void Score_Counts_OneSkillOnceAtItsStrongestImportance()
    {
        var job = Job(core: ["Postgres"], listed: ["PostgreSQL"], bonus: ["psql"]);

        var score = JobScorer.Score(job, Profile(skills: [Skill("postgres", 5)]));

        Assert.Equal(SkillImportance.Core, Assert.Single(score.Matched).Importance);
        Assert.Equal(100, score.SkillsScore);
    }

    /// <summary>
    /// A tag that yields no key is the provider's unreadable text. Counting it as missing would
    /// lower the score of a job nobody could fail to match.
    /// </summary>
    /// <remarks>
    /// The tag is a lone combining acute accent, which is the whole of this branch's reach:
    /// <see cref="Job"/> already refuses a blank tag, so the only text that gets this far and
    /// still yields no key is text that folds away to nothing.
    /// </remarks>
    [Fact]
    public void Score_Ignores_ASkillTagItCannotRead()
    {
        var job = Job(core: ["C#"], listed: ["́"]);

        var score = JobScorer.Score(job, Profile(skills: [Skill("C#", 5)]));

        Assert.Equal(100, score.SkillsScore);
        Assert.Empty(score.Missing);
        Assert.False(score.SkillsUnknown);
    }

    /// <summary>
    /// A tie rounds up, away from zero — the one case where the rounding mode is visible.
    /// </summary>
    /// <remarks>
    /// Two core skills (3 + 3) and one listed (2) make the denominator (3 + 3 + 2) * 5 = 40;
    /// holding one core and the listed one at weight 1 earns 3 + 2 = 5, which is exactly 12.5%.
    /// Banker's rounding would answer 12. Without this case the rounding mode could be changed
    /// without a single test noticing.
    /// </remarks>
    [Fact]
    public void Score_Rounds_AHalfAwayFromZero()
    {
        var job = Job(core: ["C#", "PostgreSQL"], listed: ["Docker"]);

        var score = JobScorer.Score(job, Profile(skills: [Skill("C#", 1), Skill("Docker", 1)]));

        Assert.Equal(13, score.SkillsScore);
    }

    /// <summary>
    /// A job that lists no skills is one this rule knows less about, not a worse job. Zero would
    /// bury it for its advertiser's omission.
    /// </summary>
    [Fact]
    public void Score_Treats_AJobWithNoSkillsAsUnknown()
    {
        var score = JobScorer.Score(Job(core: [], listed: [], bonus: []), Profile());

        Assert.True(score.SkillsUnknown);
        Assert.Equal(50, score.SkillsScore);
        Assert.Empty(score.Matched);
        Assert.Empty(score.Missing);
    }

    /// <summary>
    /// An empty profile scores zero on skills, truthfully: there is no evidence of fit. Every job
    /// ties, which leaves the list in whatever order it already had rather than inventing one.
    /// </summary>
    [Fact]
    public void Score_Gives_NothingForSkillsWithoutAProfile()
    {
        var job = Job(core: ["C#"], listed: ["PostgreSQL"]);

        var none = JobScorer.Score(job, null);
        var empty = JobScorer.Score(job, Profile());

        Assert.Equal(0, none.SkillsScore);
        Assert.Equal(0, none.Value);
        Assert.False(none.SkillsUnknown);
        Assert.Equal(["C#", "PostgreSQL"], none.Missing.Select(skill => skill.Name));
        Assert.Equal(none, empty);
    }

    [Theory]
    [InlineData(JobSeniority.Mid, 10)]
    [InlineData(JobSeniority.Senior, -5)]
    [InlineData(JobSeniority.Junior, -5)]
    [InlineData(JobSeniority.Staff, -10)]
    [InlineData(JobSeniority.Leadership, -10)]
    public void Score_Adjusts_ForTheDistanceFromTheTargetSeniority(
        JobSeniority offered,
        int expected)
    {
        var job = Job(core: [], listed: [], seniority: offered);

        var score = JobScorer.Score(job, Profile(seniority: JobSeniority.Mid));

        Assert.Equal(expected, score.SeniorityAdjustment);
    }

    /// <summary>
    /// Silence on either side is neutral. Treating an unstated seniority as a mismatch would push
    /// every thinly written advert to the bottom.
    /// </summary>
    [Fact]
    public void Score_Adjusts_NothingWhenEitherSideIsSilentAboutSeniority()
    {
        var withoutTarget = JobScorer.Score(
            Job(core: [], listed: [], seniority: JobSeniority.Staff),
            Profile());

        var withoutJob = JobScorer.Score(
            Job(core: [], listed: [], seniority: null),
            Profile(seniority: JobSeniority.Mid));

        Assert.Equal(0, withoutTarget.SeniorityAdjustment);
        Assert.Equal(0, withoutJob.SeniorityAdjustment);
    }

    /// <summary>
    /// Any overlap counts. A job offering PJ or CLT to somebody who will take PJ suits them, and
    /// counting the CLT against it would punish the job for being flexible.
    /// </summary>
    [Fact]
    public void Score_Adjusts_UpForAnyContractInCommon()
    {
        var job = Job(core: [], listed: [], contracts: [JobHiringModel.Clt, JobHiringModel.Pj]);

        var score = JobScorer.Score(job, Profile(contracts: [JobHiringModel.Pj]));

        Assert.Equal(5, score.HiringModelAdjustment);
    }

    [Fact]
    public void Score_Adjusts_DownWhenNoContractSuits()
    {
        var job = Job(core: [], listed: [], contracts: [JobHiringModel.Clt]);

        var score = JobScorer.Score(job, Profile(contracts: [JobHiringModel.Pj]));

        Assert.Equal(-10, score.HiringModelAdjustment);
    }

    [Fact]
    public void Score_Adjusts_NothingWhenEitherSideIsSilentAboutContracts()
    {
        var withoutPreference = JobScorer.Score(
            Job(core: [], listed: [], contracts: [JobHiringModel.Clt]),
            Profile());

        var withoutJob = JobScorer.Score(
            Job(core: [], listed: [], contracts: []),
            Profile(contracts: [JobHiringModel.Pj]));

        Assert.Equal(0, withoutPreference.HiringModelAdjustment);
        Assert.Equal(0, withoutJob.HiringModelAdjustment);
    }

    /// <summary>
    /// The plan's rule: a contract that does not suit adjusts the score, it never zeroes it. A job
    /// whose skills match is still worth seeing.
    /// </summary>
    [Fact]
    public void Score_Never_ZeroesAGoodMatchOverTheContract()
    {
        var job = Job(core: ["C#"], listed: [], contracts: [JobHiringModel.Clt]);
        var profile = Profile(contracts: [JobHiringModel.Pj], skills: [Skill("C#", 5)]);

        var score = JobScorer.Score(job, profile);

        Assert.Equal(100, score.SkillsScore);
        Assert.Equal(90, score.Value);
    }

    /// <summary>
    /// The adjustments cannot take a score outside the range it is advertised as having, in either
    /// direction.
    /// </summary>
    [Fact]
    public void Score_Stays_BetweenZeroAndOneHundred()
    {
        var best = JobScorer.Score(
            Job(core: ["C#"], listed: [], seniority: JobSeniority.Mid, contracts: [JobHiringModel.Pj]),
            Profile(
                seniority: JobSeniority.Mid,
                contracts: [JobHiringModel.Pj],
                skills: [Skill("C#", 5)]));

        var worst = JobScorer.Score(
            Job(core: ["Go"], listed: [], seniority: JobSeniority.Leadership, contracts: [JobHiringModel.Clt]),
            Profile(
                seniority: JobSeniority.Junior,
                contracts: [JobHiringModel.Pj],
                skills: [Skill("C#", 5)]));

        Assert.Equal(100, best.Value);
        Assert.Equal(0, worst.Value);
    }

    /// <summary>
    /// The property the whole design rests on: the same inputs produce the same number, so a stored
    /// score can be trusted and a recomputation can be verified.
    /// </summary>
    [Fact]
    public void Score_Is_Reproducible()
    {
        var job = Job(core: ["C#", "Go"], listed: ["postgres"], bonus: ["Kafka"]);
        var profile = Profile(
            seniority: JobSeniority.Senior,
            contracts: [JobHiringModel.Eor],
            skills: [Skill("C#", 4), Skill("PostgreSQL", 2)]);

        Assert.Equal(JobScorer.Score(job, profile), JobScorer.Score(job, profile));
    }

    /// <summary>
    /// The seniority adjustment is arithmetic on this enumeration, so its numbering is part of the
    /// rule. Renumbering it would silently change every score ever computed.
    /// </summary>
    [Fact]
    public void JobSeniority_Is_NumberedInAscendingOrder()
    {
        Assert.Equal(
            [
                JobSeniority.Junior,
                JobSeniority.Mid,
                JobSeniority.Senior,
                JobSeniority.Staff,
                JobSeniority.Leadership,
            ],
            Enum.GetValues<JobSeniority>().OrderBy(seniority => (int)seniority));
    }

    [Fact]
    public void Score_Refuses_ANullJob()
    {
        Assert.Throws<ArgumentNullException>(() => JobScorer.Score(null!, Profile()));
    }

    private static ProfileSkill Skill(string name, int weight) => ProfileSkill.Create(name, weight);

    private static Profile Profile(
        JobSeniority? seniority = null,
        IReadOnlyList<JobHiringModel>? contracts = null,
        IReadOnlyList<ProfileSkill>? skills = null)
    {
        var profile = Domain.Profiles.Profile.Create(Owner, Now);

        profile.Replace(
            new ProfileDraft
            {
                TargetSeniority = seniority,
                PreferredHiringModels = contracts ?? [],
                Skills = skills ?? [],
            },
            Now);

        return profile;
    }

    private static Job Job(
        IReadOnlyList<string>? core = null,
        IReadOnlyList<string>? listed = null,
        IReadOnlyList<string>? bonus = null,
        JobSeniority? seniority = null,
        IReadOnlyList<JobHiringModel>? contracts = null) =>
        Domain.Catalog.Job.FromCatalog(
            new CatalogJob
            {
                Slug = "a-job",
                Title = "A job",
                CoreSkills = core ?? [],
                Skills = listed ?? [],
                BonusSkills = bonus ?? [],
                Seniority = seniority,
                HiringModels = contracts ?? [],
            },
            Now);
}
