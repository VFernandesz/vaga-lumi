namespace Vaga.Lumi.Application.Catalog;

/// <summary>
/// When the next sync round is due.
/// </summary>
/// <remarks>
/// <para>
/// A pure function of the clock and a list of times of day, kept apart from the service that waits
/// on it. A scheduler that computes its own delays inside a loop can only be tested by waiting for
/// it; this way the arithmetic — midnight, a slot that has just passed, a slot hit exactly — is a
/// unit test, and the loop around it has nothing left to get wrong.
/// </para>
/// <para>
/// The times are UTC, which is a decision and not a shortcut. The provider refreshes its catalogue
/// at 06:00 and 18:00 in São Paulo, so the obvious spelling is an IANA zone — and
/// <see cref="TimeZoneInfo.FindSystemTimeZoneById(string)"/> throws for
/// <c>America/Sao_Paulo</c> under <c>InvariantGlobalization</c>, which is how this solution builds.
/// Brazil has had no daylight saving since 2019, so UTC minus three is a constant and 09:15/21:15
/// UTC are 06:15/18:15 there. Should that change, the configured times move by an hour; the
/// alternative was a scheduler that works in a container and throws on a developer's machine.
/// </para>
/// </remarks>
public static class SyncSchedule
{
    /// <summary>
    /// The first of <paramref name="timesOfDayUtc"/> strictly after <paramref name="now"/>.
    /// </summary>
    /// <remarks>
    /// Strictly after, so a round that starts and finishes within the same instant as its slot does
    /// not immediately qualify for it again.
    /// </remarks>
    /// <exception cref="ArgumentException">When no times are given.</exception>
    public static DateTimeOffset Next(DateTimeOffset now, IReadOnlyList<TimeOnly> timesOfDayUtc)
    {
        ArgumentNullException.ThrowIfNull(timesOfDayUtc);

        if (timesOfDayUtc.Count == 0)
        {
            throw new ArgumentException(
                "A schedule with no times has no next run.",
                nameof(timesOfDayUtc));
        }

        var utc = now.ToUniversalTime();
        var today = DateOnly.FromDateTime(utc.UtcDateTime);
        var next = DateTimeOffset.MaxValue;

        foreach (var time in timesOfDayUtc)
        {
            // Today's occurrence if it is still ahead, otherwise tomorrow's. Only two candidates are
            // needed: a time of day cannot be more than one day away.
            var candidate = At(today, time);

            if (candidate <= utc)
            {
                candidate = At(today.AddDays(1), time);
            }

            if (candidate < next)
            {
                next = candidate;
            }
        }

        return next;
    }

    private static DateTimeOffset At(DateOnly date, TimeOnly time) =>
        new(new DateTime(date, time, DateTimeKind.Utc));
}
