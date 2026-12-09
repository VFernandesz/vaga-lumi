namespace Vaga.Lumi.Application.Interests;

/// <summary>
/// How hard, and how often, to try telling the provider about a hidden job.
/// </summary>
/// <remarks>
/// <para>
/// In the application layer rather than beside the other options classes, which live in the
/// infrastructure because only the infrastructure reads them. This one is read by the use case, so
/// it belongs with the use case; the host binds it from configuration and registers the value.
/// </para>
/// <para>
/// A class with settable properties because that is what the configuration binder needs, and with
/// defaults that are a working policy on their own: an instance that configures nothing gets
/// sensible behaviour rather than zeros.
/// </para>
/// </remarks>
public sealed class InterestDeliveryPolicy
{
    public const string SectionName = "InterestDelivery";

    /// <summary>Whether decisions are forwarded at all.</summary>
    /// <remarks>
    /// On by default, but worth being able to turn off: hiding goes on working locally with this
    /// false, which is what somebody developing against a shared Rebase account wants.
    /// </remarks>
    public bool Enabled { get; set; } = true;

    /// <summary>How often the worker looks for decisions that are due.</summary>
    /// <remarks>
    /// Short, unlike the catalogue's twice a day. Hiding a job is a thing somebody does and then
    /// expects to have happened; a poll is cheap because it reads one partial index and usually
    /// finds nothing.
    /// </remarks>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How many decisions one user's turn may deliver.</summary>
    /// <remarks>
    /// A bound on how much of the sixty-calls-a-minute budget one pass can spend before the next
    /// user gets a turn, and on how long a single pass holds the lock. What is left over is still
    /// due and goes out on the next poll.
    /// </remarks>
    public int BatchSize { get; set; } = 25;

    /// <summary>
    /// How many consecutive failures a decision is given before this instance stops trying.
    /// </summary>
    /// <remarks>
    /// Only failures the decision is answerable for are counted — a rate limit or a missing token
    /// is not one of them. With the default delays, eight attempts span about two hours.
    /// </remarks>
    public int MaxAttempts { get; set; } = 8;

    /// <summary>The wait after the first failure. It doubles from here.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The longest the doubling is allowed to reach.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// How long to wait when nothing can be delivered for this account: no stored token, one the
    /// provider rejects, or an account without catalogue access.
    /// </summary>
    /// <remarks>
    /// Long, because the fix is a person doing something — storing a new token, or asking the
    /// provider for access. Polling at the ordinary rate would spend a call a minute learning the
    /// same thing, and 401 is the one answer that must not be hammered.
    /// </remarks>
    public TimeSpan BlockedDelay { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The wait after <paramref name="attempts"/> consecutive failures, or <see langword="null"/>
    /// when there have been enough of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deterministic, with no jitter, which is the opposite of the choice the catalogue's retry
    /// pipeline makes. The reason the pipeline needs jitter does not apply here: a pass runs under
    /// an advisory lock, so two instances never deliver at the same moment, and within a pass the
    /// calls are sequential. A delay that can be written down is one a test can assert and an
    /// operator can predict.
    /// </para>
    /// <para>
    /// The exponent is clamped before it is used rather than after. Shifting by the attempt count
    /// would overflow long before <see cref="MaxDelay"/> capped anything, and the overflow is
    /// silent.
    /// </para>
    /// </remarks>
    public TimeSpan? NextDelay(int attempts)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempts);

        if (attempts >= MaxAttempts)
        {
            return null;
        }

        var doublings = Math.Min(attempts - 1, 30);
        var delay = BaseDelay * Math.Pow(2, doublings);

        return delay < MaxDelay ? delay : MaxDelay;
    }

    /// <summary>
    /// Whether the settings are usable, checked at start-up rather than at the first delivery.
    /// </summary>
    public bool IsValid() =>
        PollInterval >= TimeSpan.FromSeconds(1)
        && PollInterval <= TimeSpan.FromMinutes(15)
        && BatchSize is > 0 and <= 500
        && MaxAttempts is > 0 and <= 50
        && BaseDelay > TimeSpan.Zero
        && BaseDelay <= TimeSpan.FromMinutes(10)
        && MaxDelay >= BaseDelay
        && MaxDelay <= TimeSpan.FromHours(12)
        && BlockedDelay > TimeSpan.Zero
        && BlockedDelay <= TimeSpan.FromHours(12);
}
