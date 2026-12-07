using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// The per-account call budget for the Rebase API.
/// </summary>
/// <remarks>
/// <para>
/// The provider allows 60 calls a minute per account. This class is the only thing that knows that,
/// and it is a singleton on purpose: the budget belongs to the account, not to an
/// <see cref="HttpClient"/>. The token probe and the catalogue client are separate typed clients
/// spending the same 60 calls, so a limiter attached to either one would let the pair spend 120.
/// </para>
/// <para>
/// It combines two mechanisms, which answer different questions. A token bucket paces outgoing
/// calls so the budget is never spent in a burst — the local guess. The response headers correct
/// that guess with what the provider actually counted, and a 429 or a nearly-exhausted
/// <c>X-RateLimit-Remaining</c> closes a gate until the window resets. The local pacing alone is
/// not enough, because the same account may be used from the Rebase panel at the same time.
/// </para>
/// </remarks>
internal sealed partial class RebaseCallBudget : IDisposable
{
    private const string RemainingHeader = "X-RateLimit-Remaining";
    private const string ResetHeader = "X-RateLimit-Reset";

    /// <summary>
    /// A ceiling on a stored hold, so a nonsensical <c>Retry-After</c> cannot park the client for a
    /// day. It does not shorten any actual wait: how long a caller waits is bounded separately, by
    /// <see cref="RebaseOptions.MaxBudgetWait"/>.
    /// </summary>
    private static readonly TimeSpan MaxHold = TimeSpan.FromHours(1);

    private readonly TokenBucketRateLimiter _bucket;
    private readonly TimeProvider _time;
    private readonly RebaseOptions _options;
    private readonly ILogger<RebaseCallBudget> _logger;

    /// <summary>
    /// The UTC tick count before which no call may go out. Read and written with
    /// <see cref="Interlocked"/> rather than under a lock: several callers may be observing
    /// responses at once, and the only rule is that the furthest-out hold wins.
    /// </summary>
    private long _notBeforeTicks;

    public RebaseCallBudget(
        IOptions<RebaseOptions> options,
        TimeProvider time,
        ILogger<RebaseCallBudget> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options.Value;
        _time = time;
        _logger = logger;

        _bucket = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            // The burst a caller may take without waiting. Small: the sync is a loop of sequential
            // pages, so it has no use for a burst, and a large one only makes the first seconds of
            // a round collide with whatever the panel is doing on the same account.
            TokenLimit = _options.CallBurst,
            TokensPerPeriod = 1,
            ReplenishmentPeriod = _options.ReplenishmentPeriod,
            QueueLimit = _options.CallQueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true,
        });
    }

    /// <summary>
    /// Waits until a call may go out.
    /// </summary>
    /// <exception cref="RebaseBudgetExhaustedException">
    /// When the wait would exceed <see cref="RebaseOptions.MaxBudgetWait"/>. The caller is told how
    /// long it would have had to wait, so a round can end cleanly and resume later instead of
    /// holding a worker thread for the rest of the window.
    /// </exception>
    public async Task AcquireAsync(CancellationToken cancellationToken)
    {
        var deadline = _time.GetUtcNow() + _options.MaxBudgetWait;

        await WaitForGateAsync(deadline, cancellationToken).ConfigureAwait(false);

        var remaining = deadline - _time.GetUtcNow();

        if (remaining <= TimeSpan.Zero)
        {
            throw new RebaseBudgetExhaustedException(TimeSpan.Zero);
        }

        using var timeout = new CancellationTokenSource(remaining, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeout.Token);

        RateLimitLease lease;

        try
        {
            lease = await _bucket.AcquireAsync(1, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Our own deadline, not the caller's. Reported as a spent budget rather than as a
            // cancellation, because nobody asked for this request to be abandoned.
            LogBudgetWaitExpired(_logger, _options.MaxBudgetWait.TotalSeconds);
            throw new RebaseBudgetExhaustedException(_options.MaxBudgetWait);
        }

        // Disposed at once. A token bucket does not take the permit back on release — it refills on
        // a timer — so holding the lease for the duration of the call would buy nothing.
        using (lease)
        {
            if (!lease.IsAcquired)
            {
                var retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var hint)
                    ? hint
                    : _options.ReplenishmentPeriod;

                LogQueueFull(_logger, _options.CallQueueLimit);

                throw new RebaseBudgetExhaustedException(retryAfter);
            }
        }
    }

    /// <summary>
    /// Folds what the provider reported into the budget.
    /// </summary>
    /// <remarks>
    /// Never throws. It runs on the way back from every call, including failed ones, and an
    /// exception here would turn a usable response into an error.
    /// </remarks>
    public void Observe(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);

        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            var hold = ReadRetryAfter(response)
                ?? ReadResetDelay(response)
                ?? _options.RateLimitCooldown;

            Hold(hold);
            LogRateLimited(_logger, hold.TotalSeconds);
            return;
        }

        if (ReadRemaining(response) is not { } remaining
            || remaining > _options.RemainingCallsFloor)
        {
            return;
        }

        // Close to the edge of the window. Holding until the reset is cheaper than discovering the
        // limit with a 429, which the provider may count against the account.
        var delay = ReadResetDelay(response) ?? _options.RateLimitCooldown;

        Hold(delay);
        LogSlowingDown(_logger, remaining, delay.TotalSeconds);
    }

    public void Dispose() => _bucket.Dispose();

    private async Task WaitForGateAsync(
        DateTimeOffset deadline,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var now = _time.GetUtcNow();
            var notBefore = new DateTimeOffset(Interlocked.Read(ref _notBeforeTicks), TimeSpan.Zero);

            if (notBefore <= now)
            {
                return;
            }

            if (notBefore > deadline)
            {
                throw new RebaseBudgetExhaustedException(notBefore - now);
            }

            await Task.Delay(notBefore - now, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Pushes the gate out, never in: two concurrent observations must not let the shorter hold
    /// cancel the longer one.
    /// </summary>
    private void Hold(TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        var target = (_time.GetUtcNow() + (delay > MaxHold ? MaxHold : delay)).UtcTicks;

        // Compare-and-swap in a loop rather than Exchange: Exchange would happily move the gate
        // backwards when an older, shorter hold lands second.
        while (true)
        {
            var current = Interlocked.Read(ref _notBeforeTicks);

            if (current >= target
                || Interlocked.CompareExchange(ref _notBeforeTicks, target, current) == current)
            {
                return;
            }
        }
    }

    private static int? ReadRemaining(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues(RemainingHeader, out var values))
        {
            return null;
        }

        foreach (var value in values)
        {
            if (int.TryParse(value, CultureInfo.InvariantCulture, out var remaining))
            {
                return remaining < 0 ? 0 : remaining;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads <c>Retry-After</c>, in either of the forms the HTTP specification allows.
    /// </summary>
    private TimeSpan? ReadRetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;

        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta)
        {
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }

        if (header.Date is { } date)
        {
            var delay = date - _time.GetUtcNow();
            return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
        }

        return null;
    }

    /// <summary>
    /// Reads <c>X-RateLimit-Reset</c> as a delay.
    /// </summary>
    /// <remarks>
    /// The provider documents an ISO 8601 timestamp, which is what is tried first. A bare number of
    /// seconds is accepted as well, because that is the other common spelling of this header and
    /// reading "30" as a date would silently lose the hold entirely.
    /// </remarks>
    private TimeSpan? ReadResetDelay(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues(ResetHeader, out var values))
        {
            return null;
        }

        var now = _time.GetUtcNow();

        foreach (var value in values)
        {
            if (DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var reset))
            {
                var delay = reset - now;
                return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
            }

            if (int.TryParse(value, CultureInfo.InvariantCulture, out var seconds))
            {
                return seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
            }
        }

        return null;
    }

    // Numbers and enumerations only. Nothing here takes a string, so no header value, URL or token
    // can reach a log line through these templates (security rule 10).

    [LoggerMessage(
        EventId = 1101,
        Level = LogLevel.Warning,
        Message = "The Rebase API reported its rate limit; holding calls for {HoldSeconds:0.0} s.")]
    private static partial void LogRateLimited(ILogger logger, double holdSeconds);

    [LoggerMessage(
        EventId = 1102,
        Level = LogLevel.Information,
        Message = "The Rebase minute budget is down to {Remaining} calls; holding for "
            + "{HoldSeconds:0.0} s until the window resets.")]
    private static partial void LogSlowingDown(ILogger logger, int remaining, double holdSeconds);

    [LoggerMessage(
        EventId = 1103,
        Level = LogLevel.Warning,
        Message = "A Rebase call waited {WaitSeconds:0.0} s for the local budget and gave up.")]
    private static partial void LogBudgetWaitExpired(ILogger logger, double waitSeconds);

    [LoggerMessage(
        EventId = 1104,
        Level = LogLevel.Warning,
        Message = "The Rebase call queue is full at {QueueLimit} waiting calls.")]
    private static partial void LogQueueFull(ILogger logger, int queueLimit);
}
