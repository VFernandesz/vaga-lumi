using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Catalog;

/// <summary>
/// The upsert and the close, against a real PostgreSQL.
/// </summary>
/// <remarks>
/// A real database rather than an in-memory provider, because most of what is worth checking here
/// is the database's own doing: the unique index on the slug, the array columns the skills live in,
/// the GIN index that makes them searchable, and a set-based update that never loads a row.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class JobCatalogStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset FirstRound =
        new(2026, 12, 7, 9, 15, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset SecondRound = FirstRound.AddHours(12);

    private readonly DbContextOptions<AppDbContext> _options;

    public JobCatalogStoreTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.ConnectionString)
            .Options;
    }

    public async ValueTask InitializeAsync()
    {
        using var context = CreateContext();

        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // The catalogue is shared, not per user, so a test cannot scope a whole-table assertion by
        // having its own owner the way the personal tables can. Emptying it first is what lets the
        // assertions below say "the table holds exactly this". Safe because the classes sharing
        // this container run one at a time.
        // A tailored resume holds its job by a restrictive key, so it goes first.
        await context.TailoredResumes
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.Jobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Upsert_Inserts_JobsItHasNotSeen()
    {
        var counts = await UpsertAsync([Source("a"), Source("b")], FirstRound);

        Assert.Equal(2, counts.Created);
        Assert.Equal(0, counts.Updated);

        using var context = CreateContext();
        var stored = await context.Jobs
            .OrderBy(job => job.Slug)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a", "b"], stored.Select(job => job.Slug));
        Assert.All(stored, job => Assert.Equal(FirstRound, job.LastSeenAt));
        Assert.All(stored, job => Assert.Equal(JobStatus.Open, job.Status));
    }

    [Fact]
    public async Task Upsert_Matches_AnExistingJob_ByItsSlug()
    {
        await UpsertAsync([Source("a")], FirstRound);

        var counts = await UpsertAsync(
            [Source("a") with { Title = "A different title" }],
            SecondRound);

        Assert.Equal(0, counts.Created);
        Assert.Equal(1, counts.Updated);

        using var context = CreateContext();
        var job = await context.Jobs.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal("A different title", job.Title);
        Assert.Equal(FirstRound, job.FirstSeenAt);
        Assert.Equal(SecondRound, job.LastSeenAt);
    }

    /// <summary>
    /// The property the plan calls idempotency: running the round again changes nothing. Only
    /// <see cref="Job.LastSeenAt"/> moves, which is what it is for.
    /// </summary>
    [Fact]
    public async Task Upsert_Reports_Nothing_WhenTheCatalogueIsUnchanged()
    {
        await UpsertAsync([Source("a"), Source("b")], FirstRound);

        var counts = await UpsertAsync([Source("a"), Source("b")], SecondRound);

        Assert.Equal(0, counts.Created);
        Assert.Equal(0, counts.Updated);

        using var context = CreateContext();
        Assert.All(
            await context.Jobs.ToListAsync(TestContext.Current.CancellationToken),
            job => Assert.Equal(SecondRound, job.LastSeenAt));
    }

    /// <summary>
    /// The provider should never send the same slug twice on one page. If it did, the store would
    /// look the slug up before either copy was saved, miss it both times and insert two rows —
    /// which the unique index rejects, failing a whole page of fifty jobs over one duplicate.
    /// </summary>
    [Fact]
    public async Task Upsert_Collapses_ARepeatedSlugOnOnePage()
    {
        var counts = await UpsertAsync(
            [Source("a"), Source("a") with { Title = "The later one wins" }],
            FirstRound);

        Assert.Equal(1, counts.Created);

        using var context = CreateContext();
        var job = await context.Jobs.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal("The later one wins", job.Title);
    }

    /// <summary>
    /// The unique index is in the database, not only in the store's logic. Without it, a second
    /// writer — a manual fix, a future endpoint — could put the same job in twice.
    /// </summary>
    [Fact]
    public async Task TheDatabase_Refuses_ASecondRowForTheSameSlug()
    {
        await UpsertAsync([Source("a")], FirstRound);

        using var context = CreateContext();
        context.Jobs.Add(Job.FromCatalog(Source("a"), SecondRound));

        await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The skills survive the round trip through PostgreSQL arrays, in order. The order is part of
    /// the data: the change detection compares the lists as sequences.
    /// </summary>
    [Fact]
    public async Task Upsert_RoundTrips_TheTagCollections()
    {
        await UpsertAsync(
            [
                Source("a") with
                {
                    Skills = [".NET", "PostgreSQL", "Docker"],
                    CoreSkills = [".NET"],
                    BonusSkills = ["Kafka", "Go"],
                    HiringModels = [JobHiringModel.Pj, JobHiringModel.Clt],
                },
            ],
            FirstRound);

        using var context = CreateContext();
        var job = await context.Jobs.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal([".NET", "PostgreSQL", "Docker"], job.Skills);
        Assert.Equal([".NET"], job.CoreSkills);
        Assert.Equal(["Kafka", "Go"], job.BonusSkills);
        Assert.Equal([JobHiringModel.Pj, JobHiringModel.Clt], job.HiringModels);
    }

    /// <summary>
    /// The question the skills column exists to answer, asked through the provider so the
    /// translation and the GIN index are both exercised rather than assumed.
    /// </summary>
    [Fact]
    public async Task TheDatabase_Can_FindJobsByOneSkill()
    {
        await UpsertAsync(
            [
                Source("a") with { Skills = [".NET", "PostgreSQL"] },
                Source("b") with { Skills = ["Go"] },
            ],
            FirstRound);

        using var context = CreateContext();
        var matches = await context.Jobs
            .Where(job => job.Skills.Contains("PostgreSQL"))
            .Select(job => job.Slug)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a"], matches);
    }

    /// <summary>
    /// Enums are stored as text. A row read months from now should say "Closed", not "2", and
    /// renumbering the enum must not silently reinterpret what is already there.
    /// </summary>
    [Fact]
    public async Task Upsert_Writes_TheEnums_AsText()
    {
        await UpsertAsync([Source("a") with { Seniority = JobSeniority.Senior }], FirstRound);

        using var context = CreateContext();
        var status = await context.Database
            .SqlQuery<string>($"""SELECT "Status" AS "Value" FROM "Jobs" WHERE "Slug" = 'a'""")
            .SingleAsync(TestContext.Current.CancellationToken);

        var seniority = await context.Database
            .SqlQuery<string>($"""SELECT "Seniority" AS "Value" FROM "Jobs" WHERE "Slug" = 'a'""")
            .SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Open", status);
        Assert.Equal("Senior", seniority);
    }

    [Fact]
    public async Task Upsert_Accepts_AnEmptyPage()
    {
        var counts = await UpsertAsync([], FirstRound);

        Assert.Equal(0, counts.Created);
        Assert.Equal(0, counts.Updated);
    }

    [Fact]
    public async Task Close_Closes_OnlyWhatTheRoundDidNotSee()
    {
        await UpsertAsync([Source("stays"), Source("goes")], FirstRound);
        await UpsertAsync([Source("stays")], SecondRound);

        var closedAt = SecondRound.AddMinutes(2);
        var closed = await CloseAsync(SecondRound, closedAt);

        Assert.Equal(1, closed);

        using var context = CreateContext();
        var jobs = await context.Jobs
            .OrderBy(job => job.Slug)
            .ToDictionaryAsync(job => job.Slug, TestContext.Current.CancellationToken);

        Assert.Equal(JobStatus.Closed, jobs["goes"].Status);
        Assert.Equal(closedAt, jobs["goes"].ClosedAt);
        Assert.Equal(JobStatus.Open, jobs["stays"].Status);
        Assert.Null(jobs["stays"].ClosedAt);
    }

    /// <summary>
    /// Closing never deletes. Somebody may have applied to the job, and the pipeline keeps that
    /// history: a row that vanished from the catalogue must not take an application with it.
    /// </summary>
    [Fact]
    public async Task Close_Deletes_Nothing()
    {
        await UpsertAsync([Source("a"), Source("b")], FirstRound);

        await CloseAsync(SecondRound, SecondRound);

        using var context = CreateContext();
        Assert.Equal(2, await context.Jobs.CountAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Already-closed jobs are left exactly as they are, so repeating a round does not keep moving
    /// the closing date forward and lose when the job actually went away.
    /// </summary>
    [Fact]
    public async Task Close_Leaves_AlreadyClosedJobsAlone()
    {
        await UpsertAsync([Source("a")], FirstRound);

        var firstClosedAt = SecondRound.AddMinutes(1);
        Assert.Equal(1, await CloseAsync(SecondRound, firstClosedAt));

        var later = SecondRound.AddDays(1);
        Assert.Equal(0, await CloseAsync(later, later));

        using var context = CreateContext();
        var job = await context.Jobs.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(firstClosedAt, job.ClosedAt);
    }

    private AppDbContext CreateContext() => new(_options, new TestCurrentUser { Id = null });

    private async Task<Application.Abstractions.JobUpsertCounts> UpsertAsync(
        IReadOnlyList<CatalogJob> jobs,
        DateTimeOffset seenAt)
    {
        using var context = CreateContext();

        return await new JobCatalogStore(context)
            .UpsertAsync(jobs, seenAt, TestContext.Current.CancellationToken);
    }

    private async Task<int> CloseAsync(DateTimeOffset seenAt, DateTimeOffset closedAt)
    {
        using var context = CreateContext();

        return await new JobCatalogStore(context)
            .CloseJobsNotSeenAsync(seenAt, closedAt, TestContext.Current.CancellationToken);
    }

    private static CatalogJob Source(string slug) => new()
    {
        Slug = slug,
        Title = $"Job {slug}",
        CompanyName = "Acme",
        CompanySlug = "acme",
        Location = "Remoto",
        HiringInBrazil = JobHiringInBrazil.Yes,
        IsRemote = true,
        WorkMode = JobWorkMode.Remote,
        RemoteVerified = true,
        Seniority = JobSeniority.Mid,
        Skills = [".NET"],
        CoreSkills = [".NET"],
        BonusSkills = [],
        HiringModels = [JobHiringModel.Pj],
        DescriptionMarkdown = "## Sobre",
        SourceUrl = $"https://rebasedev.com.br/jobs/{slug}",
        ApplyUrl = "https://acme.example/apply",
    };
}
