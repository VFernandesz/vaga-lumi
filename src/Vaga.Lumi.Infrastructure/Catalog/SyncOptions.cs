using System.Globalization;

namespace Vaga.Lumi.Infrastructure.Catalog;

/// <summary>
/// Settings for the scheduled sync.
/// </summary>
public sealed class SyncOptions
{
    public const string SectionName = "Sync";

    /// <summary>
    /// 06:15 and 18:15 in São Paulo: a quarter of an hour after the provider refreshes, so the
    /// round reads a catalogue that has finished changing.
    /// </summary>
    private static readonly TimeOnly[] DefaultTimes = [new(9, 15), new(21, 15)];

    /// <summary>
    /// The times of day the round runs at, in UTC, as <c>HH:mm</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Empty by default rather than pre-filled, which is a workaround for how configuration binds
    /// collections: the binder adds to the instance a property already holds instead of replacing
    /// it, so a default of two times plus two configured times would schedule four rounds. Starting
    /// empty makes configuration authoritative, and <see cref="ResolveTimes"/> supplies the default
    /// when nothing was configured at all.
    /// </para>
    /// <para>
    /// UTC, not a named zone — <see cref="SyncSchedule"/> explains why, and why 09:15 and 21:15 are
    /// the right two numbers for a provider that refreshes at 06:00 and 18:00 in São Paulo.
    /// </para>
    /// </remarks>
    public IList<string> TimesUtc { get; } = [];

    /// <summary>
    /// Whether to run a round as soon as the worker starts, before waiting for the next slot.
    /// </summary>
    /// <remarks>
    /// Off by default. A container that crash-loops would otherwise spend the account's call budget
    /// on a round per restart, and the catalogue only changes twice a day. It is there because a
    /// first run after <c>docker compose up</c> otherwise waits up to twelve hours to show anything.
    /// </remarks>
    public bool RunOnStartup { get; set; }

    /// <summary>
    /// Whether the scheduler runs at all. Off leaves the worker up and idle, which is what a
    /// developer wants while working on something else against a shared account.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The times a round was configured for, or the default pair when none were.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// When a configured value is not an <c>HH:mm</c> time. Thrown rather than skipped: a typo that
    /// silently dropped a slot would halve the sync frequency and look like nothing at all.
    /// </exception>
    public IReadOnlyList<TimeOnly> ResolveTimes()
    {
        if (TimesUtc.Count == 0)
        {
            return DefaultTimes;
        }

        var times = new List<TimeOnly>(TimesUtc.Count);

        foreach (var value in TimesUtc)
        {
            if (!TimeOnly.TryParseExact(
                value,
                "HH:mm",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var time))
            {
                throw new InvalidOperationException(
                    $"'{SectionName}:TimesUtc' holds a value that is not an HH:mm UTC time.");
            }

            times.Add(time);
        }

        return times;
    }

    /// <summary>
    /// Whether the settings are usable, checked at start-up rather than at the first slot.
    /// </summary>
    public bool IsValid()
    {
        try
        {
            return ResolveTimes().Count > 0;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
