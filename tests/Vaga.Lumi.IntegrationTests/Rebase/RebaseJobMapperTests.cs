using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Infrastructure.Rebase;
using Vaga.Lumi.Infrastructure.Rebase.Contracts;

namespace Vaga.Lumi.IntegrationTests.Rebase;

/// <summary>
/// The rules that stand between the provider's JSON and everything this application stores.
/// </summary>
/// <remarks>
/// These are unit tests by nature — no container, no host, no network. They live in this project
/// because the mapper and its payloads are internal to the infrastructure assembly, and this is
/// the project that assembly grants access to. Making them public to place them elsewhere would
/// widen the API surface to suit the test runner, which is the wrong trade.
/// </remarks>
public sealed class RebaseJobMapperTests
{
    private const string Slug = "dotnet-developer-acme";

    /// <summary>
    /// The envelope is required. Returning null rather than an empty page is the whole point: the
    /// sync closes every job it did not see in a round, so reading "I could not parse this" as
    /// "there are no jobs" would close the entire catalogue.
    /// </summary>
    [Fact]
    public void MapPage_Refuses_APayloadWithoutData()
    {
        Assert.Null(RebaseJobMapper.MapPage(new JobListPayload { Meta = new PagingPayload() }));
    }

    [Fact]
    public void MapPage_Refuses_APayloadWithoutMeta()
    {
        Assert.Null(RebaseJobMapper.MapPage(new JobListPayload { Data = [] }));
    }

    [Fact]
    public void MapPage_Refuses_ANullPayload()
    {
        Assert.Null(RebaseJobMapper.MapPage(null));
    }

    /// <summary>
    /// An empty page is a real answer and must survive as one, distinct from the null above.
    /// </summary>
    [Fact]
    public void MapPage_Reads_AnEmptyPage_AsAPage()
    {
        var page = RebaseJobMapper.MapPage(new JobListPayload
        {
            Data = [],
            Meta = new PagingPayload { Total = 0, Page = 3, Pages = 2, PageSize = 50 },
        });

        Assert.NotNull(page);
        Assert.Empty(page.Jobs);
        Assert.Equal(0, page.Rejected);
        Assert.Equal(3, page.Page);
    }

    [Fact]
    public void MapPage_Keeps_ThePagingFigures()
    {
        var page = RebaseJobMapper.MapPage(new JobListPayload
        {
            Data = [Payload()],
            Meta = new PagingPayload { Total = 137, Page = 2, Pages = 3, PageSize = 50 },
        });

        Assert.NotNull(page);
        Assert.Equal(137, page.Total);
        Assert.Equal(2, page.Page);
        Assert.Equal(3, page.Pages);
        Assert.Equal(50, page.PageSize);
    }

    /// <summary>
    /// Negative counters are nonsense a sync should not have to defend against downstream.
    /// </summary>
    [Fact]
    public void MapPage_Floors_NegativePagingFigures_AtZero()
    {
        var page = RebaseJobMapper.MapPage(new JobListPayload
        {
            Data = [],
            Meta = new PagingPayload { Total = -5, Page = -1, Pages = -2, PageSize = -50 },
        });

        Assert.NotNull(page);
        Assert.Equal(0, page.Total);
        Assert.Equal(0, page.Page);
        Assert.Equal(0, page.Pages);
        Assert.Equal(0, page.PageSize);
    }

    /// <summary>
    /// One unusable entry costs that entry and nothing else. The alternative — failing the page —
    /// would let a single malformed job hide the forty-nine beside it.
    /// </summary>
    [Fact]
    public void MapPage_Counts_UnusableEntries_WithoutLosingTheRest()
    {
        var page = RebaseJobMapper.MapPage(new JobListPayload
        {
            Data =
            [
                Payload(),
                Payload() with { Slug = "   " },
                Payload() with { Slug = "second" },
                null!,
                Payload() with { Title = null },
            ],
            Meta = new PagingPayload { Total = 5, Page = 1, Pages = 1, PageSize = 50 },
        });

        Assert.NotNull(page);
        Assert.Equal(2, page.Jobs.Count);
        Assert.Equal(3, page.Rejected);
        Assert.Equal([Slug, "second"], page.Jobs.Select(job => job.Slug));
    }

    [Fact]
    public void MapJob_Reads_AFullyPopulatedJob()
    {
        var job = RebaseJobMapper.MapJob(Payload());

        Assert.NotNull(job);
        Assert.Equal(Slug, job.Slug);
        Assert.Equal("Senior .NET Developer", job.Title);
        Assert.Equal("Acme", job.CompanyName);
        Assert.Equal("acme", job.CompanySlug);
        Assert.Equal("Remoto - Brasil", job.Location);
        Assert.Equal(RebaseHiringInBrazil.Yes, job.HiringInBrazil);
        Assert.True(job.IsRemote);
        Assert.Equal(RebaseWorkMode.Remote, job.WorkMode);
        Assert.True(job.RemoteVerified);
        Assert.Equal(RebaseSeniority.Senior, job.Seniority);
        Assert.Equal([".NET", "PostgreSQL"], job.Skills);
        Assert.Equal([".NET"], job.CoreSkills);
        Assert.Equal(["Kafka"], job.BonusSkills);
        Assert.Equal([RebaseHiringModel.Pj, RebaseHiringModel.Clt], job.HiringModels);
        Assert.Equal("https://rebasedev.com.br/jobs/dotnet-developer-acme", job.SourceUrl);
        Assert.Equal("https://acme.example/apply", job.ApplyUrl);
        Assert.Equal("## Sobre", job.DescriptionMarkdown);
        Assert.False(job.Hidden);
    }

    // The slug is the natural key and a unique index. It is the only string that is dropped rather
    // than truncated: two long slugs sharing the first two hundred characters would collapse onto
    // one row and overwrite each other on every sync.

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MapJob_Refuses_AJobWithoutASlug(string? slug)
    {
        Assert.Null(RebaseJobMapper.MapJob(Payload() with { Slug = slug }));
    }

    [Fact]
    public void MapJob_Refuses_AnOverLongSlug_RatherThanTruncatingIt()
    {
        Assert.Null(RebaseJobMapper.MapJob(Payload() with { Slug = new string('s', 201) }));
    }

    [Fact]
    public void MapJob_Accepts_ASlugAtTheLimit()
    {
        var slug = new string('s', 200);

        Assert.Equal(slug, RebaseJobMapper.MapJob(Payload() with { Slug = slug })?.Slug);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void MapJob_Refuses_AJobWithoutATitle(string? title)
    {
        Assert.Null(RebaseJobMapper.MapJob(Payload() with { Title = title }));
    }

    [Fact]
    public void MapJob_Trims_TheSlugAndTheTitle()
    {
        var job = RebaseJobMapper.MapJob(Payload() with { Slug = "  a-slug \n", Title = " Dev " });

        Assert.NotNull(job);
        Assert.Equal("a-slug", job.Slug);
        Assert.Equal("Dev", job.Title);
    }

    /// <summary>
    /// Everything that is not the key is truncated rather than rejected: a job with an absurdly
    /// long title is still a job worth showing, and a bounded column is what the storage needs.
    /// </summary>
    [Fact]
    public void MapJob_Truncates_TheFieldsThatAreNotTheKey()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            Title = new string('t', 500),
            Location = new string('l', 500),
            Company = new CompanyPayload { Name = new string('c', 500), Slug = new string('s', 500) },
            DescriptionMarkdown = new string('d', 300_000),
        });

        Assert.NotNull(job);
        Assert.Equal(300, job.Title.Length);
        Assert.Equal(200, job.Location?.Length);
        Assert.Equal(200, job.CompanyName?.Length);
        Assert.Equal(200, job.CompanySlug?.Length);
        Assert.Equal(200_000, job.DescriptionMarkdown?.Length);
    }

    [Fact]
    public void MapJob_Reads_AMissingCompany_AsNoCompany()
    {
        var job = RebaseJobMapper.MapJob(Payload() with { Company = null });

        Assert.NotNull(job);
        Assert.Null(job.CompanyName);
        Assert.Null(job.CompanySlug);
    }

    /// <summary>
    /// The advert is the one field whose loss would be felt. When the Markdown flavour stops
    /// arriving — a renamed field, a request that forgot <c>formato=markdown</c> — the plain text
    /// is kept instead, because a stray asterisk read as emphasis is a far smaller cost than an
    /// empty advert.
    /// </summary>
    [Fact]
    public void MapJob_Falls_BackToThePlainDescription_WhenTheMarkdownIsAbsent()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            DescriptionMarkdown = null,
            Description = "Plain text advert",
        });

        Assert.Equal("Plain text advert", job?.DescriptionMarkdown);
    }

    [Fact]
    public void MapJob_Prefers_TheMarkdownDescription()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            DescriptionMarkdown = "## Markdown",
            Description = "Plain",
        });

        Assert.Equal("## Markdown", job?.DescriptionMarkdown);
    }

    [Fact]
    public void MapJob_Reads_NoDescription_AtAll_AsNull()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            DescriptionMarkdown = null,
            Description = null,
        });

        Assert.NotNull(job);
        Assert.Null(job.DescriptionMarkdown);
    }

    [Theory]
    [InlineData("yes", RebaseHiringInBrazil.Yes)]
    [InlineData("YES", RebaseHiringInBrazil.Yes)]
    [InlineData("no", RebaseHiringInBrazil.No)]
    [InlineData("unknown", RebaseHiringInBrazil.Unknown)]
    [InlineData("perhaps", RebaseHiringInBrazil.Unknown)]
    [InlineData(null, RebaseHiringInBrazil.Unknown)]
    public void MapJob_Reads_TheHiringInBrazilFlag(string? value, RebaseHiringInBrazil expected)
    {
        Assert.Equal(expected, RebaseJobMapper.MapJob(Payload() with { HiresInBrazil = value })?.HiringInBrazil);
    }

    [Theory]
    [InlineData("remote", RebaseWorkMode.Remote)]
    [InlineData("Hybrid", RebaseWorkMode.Hybrid)]
    [InlineData("onsite", RebaseWorkMode.Onsite)]
    [InlineData("hibrido", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void MapJob_Reads_TheWorkMode(string? value, RebaseWorkMode? expected)
    {
        Assert.Equal(expected, RebaseJobMapper.MapJob(Payload() with { WorkMode = value })?.WorkMode);
    }

    /// <summary>
    /// The provider spells seniority in Portuguese. Both the accented spellings and their
    /// unaccented forms are accepted, so one mis-encoded hop cannot turn every senior role into a
    /// role with no seniority at all.
    /// </summary>
    [Theory]
    [InlineData("júnior", RebaseSeniority.Junior)]
    [InlineData("junior", RebaseSeniority.Junior)]
    [InlineData("pleno", RebaseSeniority.Mid)]
    [InlineData("sênior", RebaseSeniority.Senior)]
    [InlineData("senior", RebaseSeniority.Senior)]
    [InlineData("SÊNIOR", RebaseSeniority.Senior)]
    [InlineData("staff", RebaseSeniority.Staff)]
    [InlineData("liderança", RebaseSeniority.Leadership)]
    [InlineData("lideranca", RebaseSeniority.Leadership)]
    [InlineData("principal", null)]
    [InlineData(null, null)]
    public void MapJob_Reads_TheSeniority(string? value, RebaseSeniority? expected)
    {
        Assert.Equal(expected, RebaseJobMapper.MapJob(Payload() with { Seniority = value })?.Seniority);
    }

    [Fact]
    public void MapJob_Reads_TheHiringModels_WithoutRepeats_OrUnknownValues()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            HiringModels = ["pj", "PJ", "freelance", null, "clt", "  eor  "],
        });

        Assert.Equal(
            [RebaseHiringModel.Pj, RebaseHiringModel.Clt, RebaseHiringModel.Eor],
            job?.HiringModels);
    }

    [Fact]
    public void MapJob_Normalises_TheSkillLists()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            Skills = ["  C#  ", "c#", null, "", "   ", "PostgreSQL"],
        });

        Assert.Equal(["C#", "PostgreSQL"], job?.Skills);
    }

    /// <summary>
    /// A skill is a tag, not prose. An over-long one is dropped rather than truncated, because
    /// truncating it would produce a plausible-looking tag that matches nothing.
    /// </summary>
    [Fact]
    public void MapJob_Drops_AnOverLongSkill()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            Skills = ["Go", new string('x', 81), new string('y', 80)],
        });

        Assert.NotNull(job);
        Assert.Equal(2, job.Skills.Count);
        Assert.Contains("Go", job.Skills);
        Assert.Contains(new string('y', 80), job.Skills);
    }

    [Fact]
    public void MapJob_Caps_TheNumberOfSkillsItKeeps()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            Skills = [.. Enumerable.Range(0, 500).Select(index => $"skill-{index}")],
        });

        Assert.NotNull(job);
        Assert.Equal(100, job.Skills.Count);
        Assert.Equal("skill-0", job.Skills[0]);
    }

    [Fact]
    public void MapJob_Reads_MissingSkillLists_AsEmpty()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            Skills = null,
            CoreSkills = null,
            BonusSkills = null,
            HiringModels = null,
        });

        Assert.NotNull(job);
        Assert.Empty(job.Skills);
        Assert.Empty(job.CoreSkills);
        Assert.Empty(job.BonusSkills);
        Assert.Empty(job.HiringModels);
    }

    [Fact]
    public void MapJob_Reads_Timestamps_AsUtc()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            PublishedAt = "2026-12-01T09:30:00-03:00",
            FirstSeenAt = "2026-12-01T06:00:00Z",
            ClosedAt = null,
        });

        Assert.NotNull(job);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 12, 30, 0, TimeSpan.Zero), job.PublishedAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero), job.FirstSeenAt);
        Assert.Null(job.ClosedAt);
    }

    /// <summary>
    /// One unparseable date costs that date. Binding the field to a <c>DateTimeOffset</c> in the
    /// payload instead would have cost the whole page.
    /// </summary>
    [Theory]
    [InlineData("não informado")]
    [InlineData("0000-00-00")]
    [InlineData("")]
    [InlineData("   ")]
    public void MapJob_Reads_AnUnparseableTimestamp_AsNoTimestamp(string value)
    {
        var job = RebaseJobMapper.MapJob(Payload() with { PublishedAt = value });

        Assert.NotNull(job);
        Assert.Null(job.PublishedAt);
    }

    /// <summary>
    /// The scheme check is the reason this method exists. These URLs are rendered as links, so a
    /// <c>javascript:</c> value arriving from a third party and reaching an <c>href</c> is stored
    /// cross-site scripting — and the front end should not be the only thing standing in the way.
    /// </summary>
    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html;base64,PHNjcmlwdD4=")]
    [InlineData("file:///etc/passwd")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("/relative/path")]
    [InlineData("not a url at all")]
    public void MapJob_Refuses_AUrlThatIsNotHttp(string url)
    {
        var job = RebaseJobMapper.MapJob(Payload() with { Url = url, ApplyUrl = url });

        Assert.NotNull(job);
        Assert.Null(job.SourceUrl);
        Assert.Null(job.ApplyUrl);
    }

    [Theory]
    [InlineData("https://example.com/jobs/1")]
    [InlineData("http://example.com/jobs/1")]
    public void MapJob_Keeps_AnHttpUrl(string url)
    {
        Assert.Equal(url, RebaseJobMapper.MapJob(Payload() with { Url = url })?.SourceUrl);
    }

    [Fact]
    public void MapJob_Refuses_AnOverLongUrl()
    {
        var url = "https://example.com/" + new string('p', 2048);

        Assert.Null(RebaseJobMapper.MapJob(Payload() with { Url = url })?.SourceUrl);
    }

    /// <summary>
    /// Missing booleans read as false rather than throwing. False is the conservative reading for
    /// each of them: a job is not assumed remote, not assumed verified, and not assumed hidden.
    /// </summary>
    [Fact]
    public void MapJob_Reads_MissingBooleans_AsFalse()
    {
        var job = RebaseJobMapper.MapJob(Payload() with
        {
            Remote = null,
            RemoteVerified = null,
            Hidden = null,
        });

        Assert.NotNull(job);
        Assert.False(job.IsRemote);
        Assert.False(job.RemoteVerified);
        Assert.False(job.Hidden);
    }

    [Fact]
    public void MapJob_Refuses_ANullPayload()
    {
        Assert.Null(RebaseJobMapper.MapJob(null));
    }

    private static JobPayload Payload() => new()
    {
        Slug = Slug,
        Title = "Senior .NET Developer",
        Company = new CompanyPayload { Name = "Acme", Slug = "acme" },
        Location = "Remoto - Brasil",
        HiresInBrazil = "yes",
        Remote = true,
        WorkMode = "remote",
        RemoteVerified = true,
        Seniority = "sênior",
        Skills = [".NET", "PostgreSQL"],
        CoreSkills = [".NET"],
        BonusSkills = ["Kafka"],
        HiringModels = ["pj", "clt"],
        PublishedAt = "2026-12-01T09:30:00-03:00",
        FirstSeenAt = "2026-12-01T09:35:00-03:00",
        ClosedAt = null,
        ApplyUrl = "https://acme.example/apply",
        Url = "https://rebasedev.com.br/jobs/dotnet-developer-acme",
        DescriptionMarkdown = "## Sobre",
        Description = "Sobre",
        Hidden = false,
    };
}
