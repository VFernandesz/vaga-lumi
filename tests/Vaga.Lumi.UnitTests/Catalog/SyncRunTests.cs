using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.UnitTests.Catalog;

/// <summary>
/// The record of a sync round.
/// </summary>
public sealed class SyncRunTests
{
    private static readonly DateTimeOffset Start =
        new(2026, 12, 7, 9, 15, 0, TimeSpan.Zero);

    /// <summary>
    /// A round starts as running and finished-at stays empty. A row left in that state is a round
    /// whose process died, which is the one failure a record written only at the end could not show.
    /// </summary>
    [Fact]
    public void Start_Leaves_TheRoundRunning()
    {
        var run = SyncRun.Start(Start);

        Assert.NotEqual(Guid.Empty, run.Id);
        Assert.Equal(SyncRunStatus.Running, run.Status);
        Assert.Equal(Start, run.StartedAt);
        Assert.Null(run.FinishedAt);
        Assert.Null(run.Error);
    }

    [Fact]
    public void Succeed_Records_TheCounts()
    {
        var run = SyncRun.Start(Start);
        var finishedAt = Start.AddMinutes(3);

        run.Succeed(new SyncRunCounts(12, 3, 4, 5, 1), finishedAt);

        Assert.Equal(SyncRunStatus.Succeeded, run.Status);
        Assert.Equal(finishedAt, run.FinishedAt);
        Assert.Equal(12, run.Created);
        Assert.Equal(3, run.Updated);
        Assert.Equal(4, run.Closed);
        Assert.Equal(5, run.PagesRead);
        Assert.Equal(1, run.Rejected);
        Assert.Null(run.Error);
    }

    /// <summary>
    /// A failed round keeps what it managed to do. Those jobs were really seen, and discarding the
    /// figures would make a partial round indistinguishable from one that did nothing.
    /// </summary>
    [Fact]
    public void Fail_Keeps_TheWorkDoneBeforeTheFailure()
    {
        var run = SyncRun.Start(Start);

        run.Fail("RateLimited", new SyncRunCounts(50, 0, 0, 1, 0), Start.AddMinutes(1));

        Assert.Equal(SyncRunStatus.Failed, run.Status);
        Assert.Equal("RateLimited", run.Error);
        Assert.Equal(50, run.Created);
        Assert.Equal(1, run.PagesRead);
    }

    [Fact]
    public void Fail_Rejects_AnEmptyReason()
    {
        var run = SyncRun.Start(Start);

        Assert.Throws<ArgumentException>(
            () => run.Fail("  ", default, Start));
    }

    /// <summary>
    /// Truncated rather than refused. A round that already failed must still be recorded, and an
    /// over-long label is the caller's mistake, not a reason to lose the only trace of what happened.
    /// </summary>
    [Fact]
    public void Fail_Truncates_AnOverLongReason()
    {
        var run = SyncRun.Start(Start);

        run.Fail(new string('e', SyncRun.ErrorMaxLength + 50), default, Start);

        Assert.Equal(SyncRun.ErrorMaxLength, run.Error?.Length);
    }

    [Fact]
    public void ARound_Can_OnlyFinishOnce()
    {
        var run = SyncRun.Start(Start);

        run.Succeed(default, Start);

        Assert.Throws<InvalidOperationException>(() => run.Succeed(default, Start));
        Assert.Throws<InvalidOperationException>(() => run.Fail("Unavailable", default, Start));
    }
}
