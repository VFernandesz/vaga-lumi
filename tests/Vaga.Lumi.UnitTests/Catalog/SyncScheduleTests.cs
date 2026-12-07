using Vaga.Lumi.Application.Catalog;

namespace Vaga.Lumi.UnitTests.Catalog;

/// <summary>
/// The arithmetic behind "twice a day": which slot comes next, from any instant.
/// </summary>
/// <remarks>
/// Worth its own tests because the service that waits on this answer cannot be asked the same
/// questions — proving that a round at 21:15 waits until tomorrow would mean waiting a day for it.
/// </remarks>
public sealed class SyncScheduleTests
{
    private static readonly TimeOnly Morning = new(9, 15);
    private static readonly TimeOnly Evening = new(21, 15);
    private static readonly TimeOnly[] BothSlots = [Morning, Evening];

    [Fact]
    public void Next_Picks_TheComingSlot_LaterToday()
    {
        var next = SyncSchedule.Next(Utc(2026, 12, 7, 6, 0), BothSlots);

        Assert.Equal(Utc(2026, 12, 7, 9, 15), next);
    }

    [Fact]
    public void Next_Picks_TheSecondSlot_OnceTheFirstHasPassed()
    {
        var next = SyncSchedule.Next(Utc(2026, 12, 7, 9, 16), BothSlots);

        Assert.Equal(Utc(2026, 12, 7, 21, 15), next);
    }

    /// <summary>
    /// The case that costs a day when it is wrong: past the last slot, the next one is tomorrow's
    /// first, not today's.
    /// </summary>
    [Fact]
    public void Next_Rolls_OverToTomorrow_AfterTheLastSlot()
    {
        var next = SyncSchedule.Next(Utc(2026, 12, 7, 23, 50), BothSlots);

        Assert.Equal(Utc(2026, 12, 8, 9, 15), next);
    }

    /// <summary>
    /// Strictly after, so the round that has just run at its own slot does not qualify for it
    /// again. Were this inclusive, a round finishing within the same instant it started would loop.
    /// </summary>
    [Fact]
    public void Next_Skips_ASlotItIsStandingOn()
    {
        var next = SyncSchedule.Next(Utc(2026, 12, 7, 9, 15), BothSlots);

        Assert.Equal(Utc(2026, 12, 7, 21, 15), next);
    }

    [Fact]
    public void Next_Handles_ASingleSlotADay()
    {
        var next = SyncSchedule.Next(Utc(2026, 12, 7, 10, 0), [Morning]);

        Assert.Equal(Utc(2026, 12, 8, 9, 15), next);
    }

    /// <summary>
    /// Configuration is a list, so it can arrive in any order and with repeats. Neither changes
    /// which instant comes next.
    /// </summary>
    [Fact]
    public void Next_Ignores_OrderAndRepeats()
    {
        var next = SyncSchedule.Next(
            Utc(2026, 12, 7, 0, 0),
            [Evening, Morning, Morning]);

        Assert.Equal(Utc(2026, 12, 7, 9, 15), next);
    }

    /// <summary>
    /// The clock the scheduler reads is UTC, but nothing stops a caller passing an offset. The
    /// answer has to be about the same instant, not about the local wall clock.
    /// </summary>
    [Fact]
    public void Next_Reads_AnOffsetClock_AsTheInstantItIs()
    {
        // 07:00 at UTC-3 is 10:00 UTC, so the morning slot has gone.
        var next = SyncSchedule.Next(
            new DateTimeOffset(2026, 12, 7, 7, 0, 0, TimeSpan.FromHours(-3)),
            BothSlots);

        Assert.Equal(Utc(2026, 12, 7, 21, 15), next);
    }

    [Fact]
    public void Next_Refuses_AnEmptySchedule() =>
        Assert.Throws<ArgumentException>(
            () => SyncSchedule.Next(Utc(2026, 12, 7, 9, 0), []));

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}
