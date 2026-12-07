using Vaga.Lumi.Application.Catalog;
using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.UnitTests.Catalog;

/// <summary>
/// One sync round: what it reads, what it closes, and — more to the point — when it refuses to
/// close anything.
/// </summary>
/// <remarks>
/// Closing is the destructive half of a sync. A round that closes on incomplete information turns
/// a provider hiccup into a catalogue that looks empty, so most of what follows is about the cases
/// where the sweep must stop and say so instead of drawing a conclusion.
/// </remarks>
public sealed class CatalogSynchronizerTests
{
    private static readonly DateTimeOffset Start =
        new(2026, 12, 7, 9, 15, 0, TimeSpan.Zero);

    [Fact]
    public async Task Run_Reads_EveryPage_ThenCloses_WhatItDidNotSee()
    {
        var source = new FakeCatalogSource(page => page switch
        {
            1 => Page(pages: 2, jobs: Jobs(1, 50)),
            _ => Page(pages: 2, jobs: Jobs(51, 60)),
        });

        var jobs = new FakeJobCatalogStore { ClosesToReport = 7 };
        var report = await RunAsync(source, jobs);

        Assert.True(report.IsSuccess);
        Assert.Equal([1, 2], source.RequestedPages);
        Assert.Equal(60, report.Counts.Created);
        Assert.Equal(2, report.Counts.PagesRead);
        Assert.Equal(7, report.Counts.Closed);
        Assert.Equal(1, jobs.CloseCalls);
    }

    /// <summary>
    /// Every page is written with the round's start time, not the time of its own write. That is
    /// what makes "close everything not seen in this round" an exact comparison rather than a race
    /// against a clock that moved while the round was running.
    /// </summary>
    [Fact]
    public async Task Run_Stamps_EveryPage_WithTheRoundStart()
    {
        var source = new FakeCatalogSource(page => Page(pages: 3, jobs: Jobs(page, page)));
        var jobs = new FakeJobCatalogStore();

        await RunAsync(source, jobs);

        Assert.Equal(3, jobs.SeenAtPerCall.Count);
        Assert.Single(jobs.SeenAtPerCall.Distinct());
        Assert.Equal(jobs.SeenAtPerCall[0], jobs.ClosedForSeenAt);
    }

    [Fact]
    public async Task Run_Stops_AtTheLastPageTheProviderReports()
    {
        var source = new FakeCatalogSource(_ => Page(pages: 1, jobs: Jobs(1, 3)));

        var report = await RunAsync(source, new FakeJobCatalogStore());

        Assert.True(report.IsSuccess);
        Assert.Equal([1], source.RequestedPages);
    }

    /// <summary>
    /// An empty catalogue is a real answer, and closing everything is the right response to it:
    /// every job really is gone. The provider agreeing it has no pages is what separates this from
    /// the case below.
    /// </summary>
    [Fact]
    public async Task Run_Treats_AnEmptyCatalogue_AsComplete()
    {
        var source = new FakeCatalogSource(_ => Page(pages: 0, jobs: []));
        var jobs = new FakeJobCatalogStore { ClosesToReport = 400 };

        var report = await RunAsync(source, jobs);

        Assert.True(report.IsSuccess);
        Assert.Equal(400, report.Counts.Closed);
        Assert.Equal(0, report.Counts.PagesRead);
    }

    /// <summary>
    /// The case this whole design exists for. A page of fifty entries the mapper refused looks
    /// exactly like the end of the catalogue, and the provider is still claiming there are more
    /// pages. Treating that as the end would close every job the round never reached.
    /// </summary>
    [Fact]
    public async Task Run_Closes_Nothing_WhenAPageIsEmptyButMorePagesAreClaimed()
    {
        var source = new FakeCatalogSource(_ => Page(pages: 3, jobs: [], total: 150));
        var jobs = new FakeJobCatalogStore { ClosesToReport = 400 };

        var report = await RunAsync(source, jobs);

        Assert.False(report.IsSuccess);
        Assert.Equal(SyncRunStatus.Failed, report.Status);
        Assert.Equal(0, jobs.CloseCalls);
        Assert.Equal(0, report.Counts.Closed);
    }

    /// <summary>
    /// The same shape, reached the other way: the page was not empty on the wire, every entry on it
    /// was refused. The refusal count is carried into the record so the cause is visible.
    /// </summary>
    [Fact]
    public async Task Run_Closes_Nothing_WhenEveryEntryOnAPageWasRefused()
    {
        var source = new FakeCatalogSource(_ => Page(pages: 1, jobs: [], total: 50, rejected: 50));
        var jobs = new FakeJobCatalogStore { ClosesToReport = 400 };

        var report = await RunAsync(source, jobs);

        Assert.False(report.IsSuccess);
        Assert.Equal(0, jobs.CloseCalls);
        Assert.Equal(50, report.Counts.Rejected);
    }

    /// <summary>
    /// A round that gave up mid-sweep keeps what it managed to write — those jobs were really
    /// seen — but closes nothing, because it has no idea what else is out there.
    /// </summary>
    [Fact]
    public async Task Run_Keeps_ItsPartialWork_WhenAPageFails_AndClosesNothing()
    {
        var source = new FakeCatalogSource(page => page == 1
            ? Page(pages: 3, jobs: Jobs(1, 50))
            : RebaseCatalogResult.Failure(
                RebaseCatalogOutcome.RateLimited,
                TimeSpan.FromSeconds(42)));

        var jobs = new FakeJobCatalogStore { ClosesToReport = 400 };
        var report = await RunAsync(source, jobs);

        Assert.False(report.IsSuccess);
        Assert.Equal(50, report.Counts.Created);
        Assert.Equal(1, report.Counts.PagesRead);
        Assert.Equal(0, jobs.CloseCalls);
        Assert.Equal(TimeSpan.FromSeconds(42), report.RetryAfter);
    }

    /// <summary>
    /// The recorded reason is the outcome's name and nothing else. A sync round reads third-party
    /// content by the megabyte, and an error column is exactly where a fragment of it would end up
    /// stored and later rendered.
    /// </summary>
    [Theory]
    [InlineData(RebaseCatalogOutcome.TokenInvalid)]
    [InlineData(RebaseCatalogOutcome.AccountWithoutAccess)]
    [InlineData(RebaseCatalogOutcome.RateLimited)]
    [InlineData(RebaseCatalogOutcome.Unavailable)]
    [InlineData(RebaseCatalogOutcome.UnexpectedResponse)]
    [InlineData(RebaseCatalogOutcome.NoCredential)]
    public async Task Run_Records_TheOutcomeName_AsTheReason(RebaseCatalogOutcome outcome)
    {
        var source = new FakeCatalogSource(_ => RebaseCatalogResult.Failure(outcome));

        var report = await RunAsync(source, new FakeJobCatalogStore());

        Assert.Equal(SyncRunStatus.Failed, report.Status);
        Assert.Equal(outcome.ToString(), report.Error);
    }

    /// <summary>
    /// The round is written before it runs. A record kept only until the end cannot show the one
    /// failure that matters most — a process that died halfway — because there would be no row.
    /// </summary>
    [Fact]
    public async Task Run_Writes_TheRound_AsRunning_BeforeReadingAnything()
    {
        var runs = new RecordingSyncRunStore();
        var source = new FakeCatalogSource(_ => Page(pages: 1, jobs: Jobs(1, 2)));

        var report = await RunAsync(source, new FakeJobCatalogStore(), runs);

        Assert.Equal([SyncRunStatus.Running, SyncRunStatus.Succeeded], runs.SavedStatuses);
        Assert.NotNull(runs.Last);
        Assert.Equal(report.RunId, runs.Last.Id);
        Assert.NotNull(runs.Last.FinishedAt);
    }

    [Fact]
    public async Task Run_Writes_AFailedRound_Too()
    {
        var runs = new RecordingSyncRunStore();
        var source = new FakeCatalogSource(
            _ => RebaseCatalogResult.Failure(RebaseCatalogOutcome.Unavailable));

        await RunAsync(source, new FakeJobCatalogStore(), runs);

        Assert.Equal([SyncRunStatus.Running, SyncRunStatus.Failed], runs.SavedStatuses);
        Assert.NotNull(runs.Last);
        Assert.Equal("Unavailable", runs.Last.Error);
    }

    /// <summary>
    /// A provider that keeps claiming more pages cannot make the sweep run forever, and the round
    /// that hits the ceiling closes nothing: it never found the end of the catalogue.
    /// </summary>
    [Fact]
    public async Task Run_Stops_AtTheLargestPageTheApiAccepts_WithoutClosing()
    {
        var source = new FakeCatalogSource(page => Page(pages: 10_000, jobs: Jobs(page, page)));
        var jobs = new FakeJobCatalogStore { ClosesToReport = 400 };

        var report = await RunAsync(source, jobs);

        Assert.False(report.IsSuccess);
        Assert.Equal(RebaseJobQuery.MaxPage, source.RequestedPages.Count);
        Assert.Equal(0, jobs.CloseCalls);
    }

    [Fact]
    public void Constructor_Rejects_MissingDependencies()
    {
        var source = new FakeCatalogSource(_ => Page(pages: 0, jobs: []));
        var jobs = new FakeJobCatalogStore();
        var runs = new RecordingSyncRunStore();

        Assert.Throws<ArgumentNullException>(
            () => new CatalogSynchronizer(null!, jobs, runs, TimeProvider.System));
        Assert.Throws<ArgumentNullException>(
            () => new CatalogSynchronizer(source, null!, runs, TimeProvider.System));
        Assert.Throws<ArgumentNullException>(
            () => new CatalogSynchronizer(source, jobs, null!, TimeProvider.System));
        Assert.Throws<ArgumentNullException>(
            () => new CatalogSynchronizer(source, jobs, runs, null!));
    }

    private static Task<CatalogSyncReport> RunAsync(
        FakeCatalogSource source,
        FakeJobCatalogStore jobs,
        RecordingSyncRunStore? runs = null) =>
        new CatalogSynchronizer(
            source,
            jobs,
            runs ?? new RecordingSyncRunStore(),
            new AdvancingTimeProvider(Start, TimeSpan.FromMinutes(1)))
            .RunAsync(TestContext.Current.CancellationToken);

    private static RebaseCatalogResult Page(
        int pages,
        List<CatalogJob> jobs,
        int total = 0,
        int rejected = 0) =>
        RebaseCatalogResult.Success(new RebaseJobPage
        {
            Jobs = jobs,
            Pages = pages,
            Page = 1,
            PageSize = 50,
            Total = total == 0 ? jobs.Count : total,
            Rejected = rejected,
        });

    private static List<CatalogJob> Jobs(int from, int to) =>
        [.. Enumerable
            .Range(from, to - from + 1)
            .Select(index => new CatalogJob { Slug = $"job-{index}", Title = $"Job {index}" })];
}
