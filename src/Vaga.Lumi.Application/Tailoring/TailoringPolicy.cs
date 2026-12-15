namespace Vaga.Lumi.Application.Tailoring;

/// <summary>
/// How often tailored résumés are generated, and how many one person may ask for.
/// </summary>
/// <remarks>
/// <para>
/// Read by both hosts: the API enforces <see cref="DailyLimit"/> when a request arrives, and the
/// worker reads the rest to decide when to run and how much to take at once.
/// </para>
/// <para>
/// The daily limit is counted in the database, from the rows themselves, on a rolling
/// <see cref="Window"/>. The ASP.NET Core rate limiter on the route is the other half and does a
/// different job: it stops a burst, in memory, and forgets everything when the process restarts.
/// This one survives a restart and holds across instances, because the count is the table.
/// </para>
/// <para>
/// A rolling window rather than a calendar day, so there is no midnight in some time zone at
/// which the allowance resets — and no question of whose time zone that is.
/// </para>
/// </remarks>
public sealed class TailoringPolicy
{
    public const string SectionName = "Tailoring";

    /// <summary>The period the daily limit is counted over.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>
    /// Whether the worker generates at all. Off, requests are still recorded and wait.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// How often the worker looks for pending generations. Short, because somebody is watching the
    /// screen for the PDF; a poll that finds nothing reads one partial index.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How many generations one account gets per pass, so one account cannot starve the rest.</summary>
    public int BatchSize { get; set; } = 5;

    /// <summary>
    /// How many generations one person may ask for in a <see cref="Window"/>.
    /// </summary>
    /// <remarks>
    /// Generous for the rules mode, which costs a few milliseconds of CPU. The bound exists for the
    /// disk it fills and for the mode that comes next, where every generation is a paid call.
    /// </remarks>
    public int DailyLimit { get; set; } = 20;

    /// <summary>
    /// When the next request may be made, or <see langword="null"/> when one may be made now.
    /// </summary>
    /// <param name="requestedAt">When this person's recent requests were made, in any order.</param>
    /// <param name="now">The present.</param>
    /// <remarks>
    /// The answer is the moment enough of the recent requests have aged out of the window to open
    /// one slot — which is what a <c>Retry-After</c> header should say, rather than "tomorrow".
    /// </remarks>
    public DateTimeOffset? RefusedUntil(IReadOnlyList<DateTimeOffset> requestedAt, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(requestedAt);

        var recent = requestedAt
            .Where(at => at > now - Window)
            .Order()
            .ToList();

        if (recent.Count < DailyLimit)
        {
            return null;
        }

        // With the limit at N and C recent requests, a slot opens when C - N + 1 of them have aged
        // out — that is, when the (C - N)th oldest does. C is above N only when two requests raced
        // past the check together, and the answer is still the right one then.
        return recent[recent.Count - DailyLimit] + Window;
    }

    /// <summary>Whether the values are inside the bounds the documentation gives.</summary>
    public bool IsValid() =>
        PollInterval >= TimeSpan.FromSeconds(1)
        && PollInterval <= TimeSpan.FromMinutes(5)
        && BatchSize is >= 1 and <= 50
        && DailyLimit is >= 1 and <= 500;
}
