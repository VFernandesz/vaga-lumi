using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.UnitTests.Catalog;

/// <summary>
/// The catalogue entity: what it copies from the provider, what it keeps for itself, and how it
/// decides something changed.
/// </summary>
public sealed class JobTests
{
    private static readonly DateTimeOffset FirstRound =
        new(2026, 12, 7, 9, 15, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset SecondRound = FirstRound.AddHours(12);

    [Fact]
    public void FromCatalog_Copies_TheCatalogueData()
    {
        var job = Job.FromCatalog(Source(), FirstRound);

        Assert.NotEqual(Guid.Empty, job.Id);
        Assert.Equal("dotnet-dev", job.Slug);
        Assert.Equal("Senior .NET Developer", job.Title);
        Assert.Equal("Acme", job.CompanyName);
        Assert.Equal(JobSeniority.Senior, job.Seniority);
        Assert.Equal([".NET", "PostgreSQL"], job.Skills);
        Assert.Equal([JobHiringModel.Pj], job.HiringModels);
        Assert.Equal(JobStatus.Open, job.Status);
        Assert.Equal(FirstRound, job.FirstSeenAt);
        Assert.Equal(FirstRound, job.LastSeenAt);
        Assert.Null(job.ClosedAt);
    }

    /// <summary>
    /// A job the catalogue already lists as closed arrives closed. The sync does not have to notice
    /// it separately, and the pipeline keeps whatever history it had.
    /// </summary>
    [Fact]
    public void FromCatalog_Honours_AClosingDateTheProviderAlreadySent()
    {
        var closedAt = FirstRound.AddDays(-2);

        var job = Job.FromCatalog(Source() with { ClosedAt = closedAt }, FirstRound);

        Assert.Equal(JobStatus.Closed, job.Status);
        Assert.Equal(closedAt, job.ClosedAt);
    }

    [Fact]
    public void FromCatalog_Rejects_AMissingSlugOrTitle()
    {
        Assert.Throws<ArgumentException>(
            () => Job.FromCatalog(Source() with { Slug = "  " }, FirstRound));

        Assert.Throws<ArgumentException>(
            () => Job.FromCatalog(Source() with { Title = string.Empty }, FirstRound));
    }

    /// <summary>
    /// The mapper bounds everything before this point, so reaching the limit here means a bug. The
    /// entity throws rather than truncating, because a silently shortened slug would be a different
    /// job with the same name.
    /// </summary>
    [Fact]
    public void FromCatalog_Rejects_ValuesOverTheirLimits()
    {
        Assert.Throws<ArgumentException>(() => Job.FromCatalog(
            Source() with { Slug = new string('s', Job.SlugMaxLength + 1) },
            FirstRound));

        Assert.Throws<ArgumentException>(() => Job.FromCatalog(
            Source() with { Title = new string('t', Job.TitleMaxLength + 1) },
            FirstRound));

        Assert.Throws<ArgumentException>(() => Job.FromCatalog(
            Source() with { Skills = [new string('x', Job.SkillMaxLength + 1)] },
            FirstRound));

        Assert.Throws<ArgumentException>(() => Job.FromCatalog(
            Source() with
            {
                Skills = [.. Enumerable.Range(0, Job.MaxSkills + 1).Select(i => $"s{i}")],
            },
            FirstRound));
    }

    /// <summary>
    /// The heart of idempotency. A round touches every job it sees, so without this the second run
    /// of an unchanged catalogue would report the whole thing as updated.
    /// </summary>
    [Fact]
    public void Refresh_Reports_NoChange_WhenNothingChanged()
    {
        var job = Job.FromCatalog(Source(), FirstRound);

        var changed = job.Refresh(Source(), SecondRound);

        Assert.False(changed);
        Assert.Equal(SecondRound, job.LastSeenAt);
        Assert.Equal(FirstRound, job.FirstSeenAt);
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public void Refresh_Reports_AChange_ForEachFieldTheCatalogueOwns(CatalogJob changed)
    {
        var job = Job.FromCatalog(Source(), FirstRound);

        Assert.True(job.Refresh(changed, SecondRound));
    }

    public static TheoryData<CatalogJob> Changes() =>
    [
        Source() with { Title = "Staff .NET Developer" },
        Source() with { CompanyName = "Globex" },
        Source() with { CompanySlug = "globex" },
        Source() with { Location = "São Paulo" },
        Source() with { HiringInBrazil = JobHiringInBrazil.No },
        Source() with { IsRemote = false },
        Source() with { WorkMode = JobWorkMode.Hybrid },
        Source() with { RemoteVerified = false },
        Source() with { Seniority = JobSeniority.Staff },
        Source() with { Skills = [".NET"] },
        Source() with { Skills = ["PostgreSQL", ".NET"] },
        Source() with { CoreSkills = [] },
        Source() with { BonusSkills = ["Kafka"] },
        Source() with { HiringModels = [JobHiringModel.Clt] },
        Source() with { DescriptionMarkdown = "## Outra coisa" },
        Source() with { SourceUrl = "https://example.com/other" },
        Source() with { ApplyUrl = "https://example.com/apply-2" },
        Source() with { PublishedAt = FirstRound },
        Source() with { ClosedAt = FirstRound },
    ];

    /// <summary>
    /// Skill order carries meaning in the data, so reordering is a change. Treating it as equal
    /// would hide a real edit to the advert behind a set comparison nobody asked for.
    /// </summary>
    [Fact]
    public void Refresh_Treats_AReorderedSkillList_AsAChange()
    {
        var job = Job.FromCatalog(Source(), FirstRound);

        Assert.True(job.Refresh(Source() with { Skills = ["PostgreSQL", ".NET"] }, SecondRound));
    }

    [Fact]
    public void Refresh_Closes_AJobTheProviderClosed()
    {
        var job = Job.FromCatalog(Source(), FirstRound);
        var closedAt = SecondRound.AddHours(-1);

        job.Refresh(Source() with { ClosedAt = closedAt }, SecondRound);

        Assert.Equal(JobStatus.Closed, job.Status);
        Assert.Equal(closedAt, job.ClosedAt);
    }

    /// <summary>
    /// A job this instance closed for not appearing, and which then reappears, goes back to open.
    /// A job that is in the catalogue is governed by the catalogue, in both directions; local
    /// closing only ever applies to jobs a round did not see at all, so the two rules never meet.
    /// </summary>
    [Fact]
    public void Refresh_Reopens_AJobThatCameBack()
    {
        var job = Job.FromCatalog(Source() with { ClosedAt = FirstRound }, FirstRound);

        var changed = job.Refresh(Source(), SecondRound);

        Assert.True(changed);
        Assert.Equal(JobStatus.Open, job.Status);
        Assert.Null(job.ClosedAt);
    }

    /// <summary>
    /// The slug is how the caller found this row. Letting a mismatch through would rewrite the
    /// natural key and merge two jobs into one.
    /// </summary>
    [Fact]
    public void Refresh_Refuses_AnEntryWithADifferentSlug()
    {
        var job = Job.FromCatalog(Source(), FirstRound);

        Assert.Throws<ArgumentException>(
            () => job.Refresh(Source() with { Slug = "another-job" }, SecondRound));
    }

    [Fact]
    public void Refresh_And_FromCatalog_Reject_ANullEntry()
    {
        var job = Job.FromCatalog(Source(), FirstRound);

        Assert.Throws<ArgumentNullException>(() => Job.FromCatalog(null!, FirstRound));
        Assert.Throws<ArgumentNullException>(() => job.Refresh(null!, SecondRound));
    }

    private static CatalogJob Source() => new()
    {
        Slug = "dotnet-dev",
        Title = "Senior .NET Developer",
        CompanyName = "Acme",
        CompanySlug = "acme",
        Location = "Remoto - Brasil",
        HiringInBrazil = JobHiringInBrazil.Yes,
        IsRemote = true,
        WorkMode = JobWorkMode.Remote,
        RemoteVerified = true,
        Seniority = JobSeniority.Senior,
        Skills = [".NET", "PostgreSQL"],
        CoreSkills = [".NET"],
        BonusSkills = [],
        HiringModels = [JobHiringModel.Pj],
        DescriptionMarkdown = "## Sobre",
        SourceUrl = "https://rebasedev.com.br/jobs/dotnet-dev",
        ApplyUrl = "https://acme.example/apply",
        PublishedAt = null,
        ClosedAt = null,
    };
}
