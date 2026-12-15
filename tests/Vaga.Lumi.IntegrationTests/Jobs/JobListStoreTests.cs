using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Jobs;

/// <summary>
/// The job list against a real PostgreSQL: the join that keeps unscored jobs, the filters, and an
/// order that holds across pages.
/// </summary>
/// <remarks>
/// Every assertion here is about something only a database can get wrong — a left join collapsing
/// into an inner one under a query filter, a containment test against an array of converted
/// elements, nulls sorting first under <c>DESC</c>, a tie splitting across a page boundary. None of
/// them would fail against an in-memory provider.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class JobListStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly DbContextOptions<AppDbContext> _options;

    public JobListStoreTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.ConnectionString)
            .Options;
    }

    public async ValueTask InitializeAsync()
    {
        using var context = CreateContext(null);

        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // The catalogue is shared, so a count over the whole table cannot be scoped by owner the
        // way the personal tables are. Emptying it is what lets these assertions say "the list
        // holds exactly this". The matches go with it, since they point at the jobs.
        await context.JobMatches
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        // A tailored resume holds its job by a restrictive key, so it goes first.
        await context.TailoredResumes
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.Jobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// The rule the whole feature rests on: the score orders the list, it never hides a job. A
    /// reader with no profile sees the entire catalogue, every entry unscored.
    /// </summary>
    [Fact]
    public async Task List_Shows_EveryJob_IncludingTheUnscored()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");
        await SeedJobAsync("b");

        var page = await ListAsync(reader, new JobListQuery());

        Assert.Equal(2, page.Total);
        Assert.Equal(["a", "b"], page.Items.Select(item => item.Slug).Order());
        Assert.All(page.Items, item => Assert.Null(item.Match));
    }

    [Fact]
    public async Task List_Shows_TheScoreAndItsReason()
    {
        var reader = await SeedUserAsync();
        var job = await SeedJobAsync("a");
        await ScoreAsync(reader, job, 73);

        var page = await ListAsync(reader, new JobListQuery());

        var match = Assert.Single(page.Items).Match;

        Assert.NotNull(match);
        Assert.Equal(73, match.Value);
        Assert.False(match.SkillsUnknown);
        Assert.Equal([".NET"], match.Matched);
        Assert.Equal(["Kubernetes"], match.Missing);
    }

    /// <summary>
    /// Security rule 3 on the read path, and the assertion that proves the query filter lands
    /// inside the join rather than after it: Bob sees the same shared job with his own score, not
    /// Alice's, and not nothing.
    /// </summary>
    [Fact]
    public async Task List_Shows_OnlyTheReadersOwnScore()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var job = await SeedJobAsync("a");

        await ScoreAsync(alice, job, 90);
        await ScoreAsync(bob, job, 20);

        var asAlice = await ListAsync(alice, new JobListQuery());
        var asBob = await ListAsync(bob, new JobListQuery());

        Assert.Equal(90, Assert.Single(asAlice.Items).Match?.Value);
        Assert.Equal(20, Assert.Single(asBob.Items).Match?.Value);
    }

    /// <summary>
    /// A job somebody else has scored and this reader has not is still one job in this reader's
    /// list, unscored — the failure an inner join would produce is the job vanishing instead.
    /// </summary>
    [Fact]
    public async Task List_Keeps_AJobOnlySomebodyElseHasScored()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var job = await SeedJobAsync("a");

        await ScoreAsync(alice, job, 90);

        var page = await ListAsync(bob, new JobListQuery());

        Assert.Equal(1, page.Total);
        Assert.Null(Assert.Single(page.Items).Match);
    }

    /// <summary>
    /// Best first, and the unscored last rather than first — which is where PostgreSQL would put
    /// them under a plain <c>DESC</c>.
    /// </summary>
    [Fact]
    public async Task List_Orders_ByScore_WithTheUnscoredLast()
    {
        var reader = await SeedUserAsync();
        var low = await SeedJobAsync("low");
        var high = await SeedJobAsync("high");
        await SeedJobAsync("none");

        await ScoreAsync(reader, low, 10);
        await ScoreAsync(reader, high, 80);

        var page = await ListAsync(reader, new JobListQuery());

        Assert.Equal(["high", "low", "none"], page.Items.Select(item => item.Slug));
    }

    /// <summary>
    /// Equal scores break on the publication date, newest first, and an undated job comes after a
    /// dated one.
    /// </summary>
    [Fact]
    public async Task List_Breaks_ATieOnTheNewestFirst()
    {
        var reader = await SeedUserAsync();
        var old = await SeedJobAsync("old", publishedAt: Now.AddDays(-9));
        var fresh = await SeedJobAsync("fresh", publishedAt: Now.AddDays(-1));
        var undated = await SeedJobAsync("undated");

        foreach (var job in new[] { old, fresh, undated })
        {
            await ScoreAsync(reader, job, 50);
        }

        var page = await ListAsync(reader, new JobListQuery());

        Assert.Equal(["fresh", "old", "undated"], page.Items.Select(item => item.Slug));
    }

    /// <summary>
    /// The property that makes paging usable: with every row tied — which is what a reader with no
    /// profile sees — the pages are disjoint and together they are the catalogue. An order on the
    /// score alone would let a row appear on both pages and another on neither.
    /// </summary>
    /// <remarks>
    /// Forty rows and six pages, not a handful: each page is a separate <c>LIMIT</c>/<c>OFFSET</c>
    /// query, and PostgreSQL is free to order tied rows differently between them — it picks a sort
    /// strategy from the row count and the limit. A small case can pass by luck on an order that
    /// has no unique last key; this one is big enough that the luck runs out.
    /// </remarks>
    [Fact]
    public async Task List_Pages_WithoutRepeatingOrLosingATiedRow()
    {
        const int Jobs = 40;
        const int Size = 7;

        var reader = await SeedUserAsync();

        for (var index = 0; index < Jobs; index++)
        {
            await SeedJobAsync($"job-{index:D2}", publishedAt: Now);
        }

        var pages = new List<JobListPage>();

        for (var page = 1; page <= 6; page++)
        {
            pages.Add(await ListAsync(reader, new JobListQuery { PageSize = Size, Page = page }));
        }

        var seen = pages.SelectMany(page => page.Items).Select(item => item.Slug).ToList();

        Assert.Equal(Jobs, pages[0].Total);
        Assert.Equal([7, 7, 7, 7, 7, 5], pages.Select(page => page.Items.Count));
        Assert.Equal(Jobs, seen.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// A floor excludes an unscored job even at zero: there is no number to compare it with, and
    /// pretending it clears the bar would be inventing one.
    /// </summary>
    [Fact]
    public async Task List_Filters_ByMinimumScore_AndDropsTheUnscored()
    {
        var reader = await SeedUserAsync();
        var scored = await SeedJobAsync("scored");
        await SeedJobAsync("unscored");

        await ScoreAsync(reader, scored, 40);

        var atThirty = await ListAsync(reader, new JobListQuery { MinimumScore = 30 });
        var atFifty = await ListAsync(reader, new JobListQuery { MinimumScore = 50 });
        var atZero = await ListAsync(reader, new JobListQuery { MinimumScore = 0 });

        Assert.Equal(["scored"], atThirty.Items.Select(item => item.Slug));
        Assert.Empty(atFifty.Items);
        Assert.Equal(["scored"], atZero.Items.Select(item => item.Slug));
    }

    /// <summary>
    /// The filter the canonical keys exist for: a reader asking for <c>dotnet</c> finds the job
    /// that said <c>.NET Core</c>, which a query against the provider's own tags would miss.
    /// </summary>
    [Fact]
    public async Task List_Filters_BySkillKey_AcrossSpellings()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("dotnet-job", skills: [".NET Core"]);
        await SeedJobAsync("go-job", skills: ["Go"]);

        var page = await ListAsync(
            reader,
            new JobListQuery { Skill = SkillKey.From("dotnet") });

        Assert.Equal(["dotnet-job"], page.Items.Select(item => item.Slug));
    }

    [Fact]
    public async Task List_Filters_BySeniority()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("mid", seniority: JobSeniority.Mid);
        await SeedJobAsync("senior", seniority: JobSeniority.Senior);
        await SeedJobAsync("unstated");

        var page = await ListAsync(reader, new JobListQuery { Seniority = JobSeniority.Mid });

        Assert.Equal(["mid"], page.Items.Select(item => item.Slug));
    }

    /// <summary>
    /// A contract among those offered, not the only one offered.
    /// </summary>
    [Fact]
    public async Task List_Filters_ByOneOfTheContractsOffered()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("flexible", contracts: [JobHiringModel.Pj, JobHiringModel.Clt]);
        await SeedJobAsync("clt-only", contracts: [JobHiringModel.Clt]);

        var page = await ListAsync(reader, new JobListQuery { HiringModel = JobHiringModel.Pj });

        Assert.Equal(["flexible"], page.Items.Select(item => item.Slug));
    }

    [Fact]
    public async Task List_Filters_ByStatus_AndShowsEveryStatusByDefault()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("open");
        await SeedJobAsync("closed", closedAt: Now.AddDays(-1));

        var open = await ListAsync(reader, new JobListQuery { Status = JobStatus.Open });
        var all = await ListAsync(reader, new JobListQuery());

        Assert.Equal(["open"], open.Items.Select(item => item.Slug));
        Assert.Equal(2, all.Total);
    }

    /// <summary>
    /// The count is of what matched, not of what fitted on the page.
    /// </summary>
    [Fact]
    public async Task List_Counts_EverythingThatMatched()
    {
        var reader = await SeedUserAsync();

        for (var index = 0; index < 5; index++)
        {
            await SeedJobAsync($"job-{index}");
        }

        var page = await ListAsync(reader, new JobListQuery { PageSize = 2 });

        Assert.Equal(5, page.Total);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(1, page.Page);
        Assert.Equal(2, page.PageSize);
    }

    /// <summary>
    /// The one filter that drops a job the reader did not name on this request. They named it when
    /// they hid it.
    /// </summary>
    [Fact]
    public async Task List_Leaves_OutAHiddenJob()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("kept");
        await SeedJobAsync("hidden");
        await DecideAsync(reader, "hidden", JobInterestAction.Hide);

        var page = await ListAsync(reader, new JobListQuery());

        Assert.Equal(["kept"], page.Items.Select(item => item.Slug));
        Assert.Equal(1, page.Total);
    }

    /// <summary>
    /// Hiding is a filter, not a deletion. Asking for them brings them back, which is what keeps
    /// the catalogue from being a place where things disappear.
    /// </summary>
    [Fact]
    public async Task List_Brings_AHiddenJobBackOnRequest()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("kept");
        await SeedJobAsync("hidden");
        await DecideAsync(reader, "hidden", JobInterestAction.Hide);

        var page = await ListAsync(reader, new JobListQuery { IncludeHidden = true });

        Assert.Equal(2, page.Total);
        Assert.Contains(page.Items, item => item.Slug == "hidden" && item.Interest.Hidden);
    }

    /// <summary>
    /// An emptied row is not a hidden job. The filter reads the flag, never the existence of the
    /// row — unhiding would otherwise hide the job for good.
    /// </summary>
    [Fact]
    public async Task List_Keeps_AJobWhoseHidingWasUndone()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");
        await DecideAsync(reader, "a", JobInterestAction.Hide);
        await DecideAsync(reader, "a", JobInterestAction.Unhide);

        var page = await ListAsync(reader, new JobListQuery());

        Assert.Equal(["a"], page.Items.Select(item => item.Slug));
    }

    [Fact]
    public async Task List_Shows_TheReadersOwnDecision()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("followed");
        await SeedJobAsync("untouched");
        await DecideAsync(reader, "followed", JobInterestAction.Track);

        var page = await ListAsync(reader, new JobListQuery());
        var items = page.Items.ToDictionary(item => item.Slug);

        Assert.True(items["followed"].Interest.Tracked);
        Assert.Equal(Now, items["followed"].Interest.TrackedAt);

        // Not null: a job nobody has decided anything about has no row, and the projection turns
        // that into two falses so three screens do not each have to handle an absence.
        Assert.False(items["untouched"].Interest.Tracked);
        Assert.False(items["untouched"].Interest.Hidden);
        Assert.Equal("untouched", items["untouched"].Interest.Slug);
    }

    /// <summary>
    /// Security rule 3 on the second join, and the failure that would matter most: a job Alice hid
    /// disappearing from Bob's list. The filter has to land inside the join for this to hold.
    /// </summary>
    [Fact]
    public async Task List_Keeps_AJobSomebodyElseHid()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SeedJobAsync("shared");

        await DecideAsync(alice, "shared", JobInterestAction.Hide);
        await DecideAsync(alice, "shared", JobInterestAction.Track);

        var asBob = await ListAsync(bob, new JobListQuery());
        var item = Assert.Single(asBob.Items);

        Assert.Equal("shared", item.Slug);
        Assert.False(item.Interest.Hidden);
        Assert.False(item.Interest.Tracked);
    }

    [Fact]
    public async Task List_Refuses_ANullQuery()
    {
        var reader = await SeedUserAsync();

        using var context = CreateContext(reader);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => new JobListStore(context).ListAsync(null!, TestContext.Current.CancellationToken));
    }

    private async Task<JobListPage> ListAsync(Guid reader, JobListQuery query)
    {
        using var context = CreateContext(reader);

        return await new JobListStore(context)
            .ListAsync(query, TestContext.Current.CancellationToken);
    }

    private async Task DecideAsync(Guid user, string slug, JobInterestAction action)
    {
        using var context = CreateContext(user);

        var applied = await new JobInterestStore(context, new FakeTimeProvider(Now))
            .ApplyAsync(slug, action, TestContext.Current.CancellationToken);

        Assert.NotNull(applied);
    }

    private async Task ScoreAsync(Guid user, Guid job, int value)
    {
        using var context = CreateContext(user);

        await new JobMatchStore(context).UpsertAsync(
            [new ScoredJob(job, Score(value))],
            Now,
            TestContext.Current.CancellationToken);
    }

    private static MatchScore Score(int value) => new()
    {
        AlgorithmVersion = JobScorer.Version,
        Value = value,
        SkillsScore = value,
        SeniorityAdjustment = 0,
        HiringModelAdjustment = 0,
        SkillsUnknown = false,
        Matched = [Skill("dotnet")],
        Missing = [Skill("kubernetes")],
    };

    private static ScoredSkill Skill(string key)
    {
        var skillKey = SkillKey.From(key);

        return new ScoredSkill(
            skillKey,
            SkillVocabulary.DisplayFor(skillKey) ?? key,
            SkillImportance.Core);
    }

    private AppDbContext CreateContext(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"reader-{suffix}@example.com", $"gh-{suffix}", Now);

        using var context = CreateContext(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    private async Task<Guid> SeedJobAsync(
        string slug,
        IReadOnlyList<string>? skills = null,
        JobSeniority? seniority = null,
        IReadOnlyList<JobHiringModel>? contracts = null,
        DateTimeOffset? publishedAt = null,
        DateTimeOffset? closedAt = null)
    {
        var job = Job.FromCatalog(
            new CatalogJob
            {
                Slug = slug,
                Title = $"Job {slug}",
                Skills = skills ?? [],
                Seniority = seniority,
                HiringModels = contracts ?? [],
                PublishedAt = publishedAt,
                ClosedAt = closedAt,
            },
            Now);

        using var context = CreateContext(null);
        context.Jobs.Add(job);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job.Id;
    }
}
