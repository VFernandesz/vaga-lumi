using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Infrastructure.Rebase;

namespace Vaga.Lumi.IntegrationTests.Rebase;

/// <summary>
/// The shared call budget: the only thing in the system that knows the account is allowed sixty
/// calls a minute.
/// </summary>
/// <remarks>
/// <para>
/// These run against the real clock with millisecond-scale settings rather than against a fake
/// <see cref="TimeProvider"/>. The budget's waiting is built on timers, and a hand-written fake
/// clock would mean re-implementing timer scheduling in the test — asserting against a second
/// implementation of the thing under test.
/// </para>
/// <para>
/// Every timing assertion is therefore a lower bound. A loaded machine can only make these waits
/// longer, never shorter, so "took at least this long" cannot flake; "took about this long" would.
/// </para>
/// </remarks>
public sealed class RebaseCallBudgetTests
{
    /// <summary>
    /// How long a call is allowed to wait for the budget in these tests. Short, so a test that
    /// expects the budget to refuse does not spend the real cooldown finding out.
    /// </summary>
    private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(100);

    [Fact]
    public async Task Budget_Lets_ABurstThrough_WithoutWaiting()
    {
        using var budget = Create(callsPerMinute: 60, burst: 3);
        var stopwatch = Stopwatch.StartNew();

        for (var call = 0; call < 3; call++)
        {
            await budget.AcquireAsync(TestContext.Current.CancellationToken);
        }

        // Three tokens are in the bucket at the start, so none of these waits for a refill. The
        // bound is loose because this asserts "did not pace", not "was fast".
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(1),
            $"A burst of three waited {stopwatch.Elapsed}.");
    }

    /// <summary>
    /// The pacing itself. A bucket of one with a hundred-millisecond refill cannot let three calls
    /// out in less than two refills, whatever the machine is doing.
    /// </summary>
    [Fact]
    public async Task Budget_Paces_CallsBeyondTheBurst()
    {
        using var budget = Create(callsPerMinute: 600, burst: 1, maxWait: TimeSpan.FromSeconds(5));
        var stopwatch = Stopwatch.StartNew();

        for (var call = 0; call < 3; call++)
        {
            await budget.AcquireAsync(TestContext.Current.CancellationToken);
        }

        Assert.True(
            stopwatch.Elapsed >= TimeSpan.FromMilliseconds(150),
            $"Three calls at ten a second took only {stopwatch.Elapsed}.");
    }

    /// <summary>
    /// A 429 closes the gate for as long as the provider asked. The caller is told how long rather
    /// than left to guess, so a sync round can end cleanly and resume later.
    /// </summary>
    [Fact]
    public async Task Budget_Holds_Calls_AfterA429_WithRetryAfterInSeconds()
    {
        using var budget = Create();

        budget.Observe(Response(HttpStatusCode.TooManyRequests, ("Retry-After", "30")));

        var exception = await Assert.ThrowsAsync<RebaseBudgetExhaustedException>(
            () => budget.AcquireAsync(TestContext.Current.CancellationToken));

        Assert.NotNull(exception.RetryAfter);
        Assert.True(
            exception.RetryAfter > TimeSpan.FromSeconds(25),
            $"The hold was reported as {exception.RetryAfter}.");
    }

    /// <summary>
    /// <c>Retry-After</c> has two legal spellings and the provider may use either. Reading only the
    /// numeric one would silently drop the hold on a response that carried a date.
    /// </summary>
    [Fact]
    public async Task Budget_Holds_Calls_AfterA429_WithRetryAfterAsADate()
    {
        using var budget = Create();
        var when = DateTimeOffset.UtcNow.AddSeconds(30).ToString("R");

        budget.Observe(Response(HttpStatusCode.TooManyRequests, ("Retry-After", when)));

        var exception = await Assert.ThrowsAsync<RebaseBudgetExhaustedException>(
            () => budget.AcquireAsync(TestContext.Current.CancellationToken));

        Assert.NotNull(exception.RetryAfter);
        Assert.True(
            exception.RetryAfter > TimeSpan.FromSeconds(20),
            $"The hold was reported as {exception.RetryAfter}.");
    }

    /// <summary>
    /// A 429 with nothing usable on it still has to produce a hold, or the client comes straight
    /// back and earns another one.
    /// </summary>
    [Fact]
    public async Task Budget_Falls_BackToTheCooldown_WhenA429CarriesNoHint()
    {
        using var budget = Create(cooldown: TimeSpan.FromSeconds(45));

        budget.Observe(Response(HttpStatusCode.TooManyRequests));

        var exception = await Assert.ThrowsAsync<RebaseBudgetExhaustedException>(
            () => budget.AcquireAsync(TestContext.Current.CancellationToken));

        Assert.True(
            exception.RetryAfter > TimeSpan.FromSeconds(40),
            $"The hold was reported as {exception.RetryAfter}.");
    }

    /// <summary>
    /// A 429 without <c>Retry-After</c> may still say when the window resets. That is better
    /// information than the configured fallback, so it wins.
    /// </summary>
    [Fact]
    public async Task Budget_Prefers_TheResetHeader_OverTheCooldown()
    {
        using var budget = Create(cooldown: TimeSpan.FromMinutes(10));
        var reset = DateTimeOffset.UtcNow.AddSeconds(20).ToString("O");

        budget.Observe(Response(HttpStatusCode.TooManyRequests, ("X-RateLimit-Reset", reset)));

        var exception = await Assert.ThrowsAsync<RebaseBudgetExhaustedException>(
            () => budget.AcquireAsync(TestContext.Current.CancellationToken));

        Assert.NotNull(exception.RetryAfter);
        Assert.True(
            exception.RetryAfter < TimeSpan.FromMinutes(1),
            $"The cooldown won over the reset header: {exception.RetryAfter}.");
    }

    /// <summary>
    /// The point of reading <c>X-RateLimit-Remaining</c> at all: stop before the 429 rather than
    /// after it. The floor is not zero because the same account is also used from the Rebase panel,
    /// which can spend what is left between reading this header and sending the next call.
    /// </summary>
    [Fact]
    public async Task Budget_Holds_Calls_WhenTheRemainingCountReachesTheFloor()
    {
        using var budget = Create(remainingFloor: 5);
        var reset = DateTimeOffset.UtcNow.AddSeconds(30).ToString("O");

        budget.Observe(Response(
            HttpStatusCode.OK,
            ("X-RateLimit-Remaining", "5"),
            ("X-RateLimit-Reset", reset)));

        await Assert.ThrowsAsync<RebaseBudgetExhaustedException>(
            () => budget.AcquireAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The header is also sent on every healthy response. Holding on those would stop the sync
    /// after its first call.
    /// </summary>
    [Fact]
    public async Task Budget_Keeps_Going_WhileTheRemainingCountIsAboveTheFloor()
    {
        using var budget = Create(remainingFloor: 5);

        budget.Observe(Response(HttpStatusCode.OK, ("X-RateLimit-Remaining", "42")));

        await budget.AcquireAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// <c>X-RateLimit-Reset</c> is documented as a timestamp, but a bare count of seconds is the
    /// other common spelling of this header. Reading "20" as a date would lose the hold entirely.
    /// </summary>
    [Fact]
    public async Task Budget_Reads_AResetHeaderGivenInSeconds()
    {
        using var budget = Create(remainingFloor: 5);

        budget.Observe(Response(
            HttpStatusCode.OK,
            ("X-RateLimit-Remaining", "0"),
            ("X-RateLimit-Reset", "30")));

        var exception = await Assert.ThrowsAsync<RebaseBudgetExhaustedException>(
            () => budget.AcquireAsync(TestContext.Current.CancellationToken));

        Assert.NotNull(exception.RetryAfter);
        Assert.True(
            exception.RetryAfter > TimeSpan.FromSeconds(25),
            $"The hold was reported as {exception.RetryAfter}.");
    }

    /// <summary>
    /// A garbled header is no information, not a reason to stop. Reading it as zero remaining would
    /// let a stray proxy header halt every sync.
    /// </summary>
    [Fact]
    public async Task Budget_Ignores_AnUnreadableRemainingHeader()
    {
        using var budget = Create(remainingFloor: 5);

        budget.Observe(Response(HttpStatusCode.OK, ("X-RateLimit-Remaining", "muitas")));

        await budget.AcquireAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Two responses can be observed at once, and the shorter hold must not undo the longer one.
    /// Without the compare-and-swap in <c>Hold</c> this passes by luck and fails under load.
    /// </summary>
    [Fact]
    public async Task Budget_Never_MovesTheHoldBackwards()
    {
        using var budget = Create();

        budget.Observe(Response(HttpStatusCode.TooManyRequests, ("Retry-After", "60")));
        budget.Observe(Response(HttpStatusCode.TooManyRequests, ("Retry-After", "1")));

        var exception = await Assert.ThrowsAsync<RebaseBudgetExhaustedException>(
            () => budget.AcquireAsync(TestContext.Current.CancellationToken));

        Assert.NotNull(exception.RetryAfter);
        Assert.True(
            exception.RetryAfter > TimeSpan.FromSeconds(30),
            $"The shorter hold won: {exception.RetryAfter}.");
    }

    /// <summary>
    /// A hold the caller can afford to wait out is waited out, rather than reported as a failure.
    /// </summary>
    [Fact]
    public async Task Budget_Waits_OutAHoldItHasTimeFor()
    {
        using var budget = Create(maxWait: TimeSpan.FromSeconds(5));

        budget.Observe(Response(
            HttpStatusCode.OK,
            ("X-RateLimit-Remaining", "0"),
            ("X-RateLimit-Reset", DateTimeOffset.UtcNow.AddMilliseconds(200).ToString("O"))));

        var stopwatch = Stopwatch.StartNew();

        await budget.AcquireAsync(TestContext.Current.CancellationToken);

        Assert.True(
            stopwatch.Elapsed >= TimeSpan.FromMilliseconds(150),
            $"The hold was not honoured; the call went out after {stopwatch.Elapsed}.");
    }

    /// <summary>
    /// Cancellation the caller asked for stays cancellation. Turning it into a spent budget would
    /// make an abandoned sync look like a rate limit and could mislead a retry decision.
    /// </summary>
    [Fact]
    public async Task Budget_Propagates_CancellationFromTheCaller()
    {
        using var budget = Create(maxWait: TimeSpan.FromMinutes(1));

        budget.Observe(Response(HttpStatusCode.TooManyRequests, ("Retry-After", "30")));

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => budget.AcquireAsync(cancellation.Token));

        Assert.IsNotType<RebaseBudgetExhaustedException>(exception);
    }

    [Fact]
    public void Budget_Rejects_ANullResponse()
    {
        using var budget = Create();

        Assert.Throws<ArgumentNullException>(() => budget.Observe(null!));
    }

    /// <summary>
    /// The handler is what makes the budget unavoidable: no call site has to remember to spend a
    /// token, and every call goes through the same one.
    /// </summary>
    [Fact]
    public async Task Handler_Spends_ABudgetTokenPerCall_AndObservesTheAnswer()
    {
        using var budget = Create(remainingFloor: 5);

        using var client = new HttpClient(new RebaseBudgetHandler(budget)
        {
            InnerHandler = new FixedResponseHandler(() => Response(
                HttpStatusCode.OK,
                ("X-RateLimit-Remaining", "0"),
                ("X-RateLimit-Reset", DateTimeOffset.UtcNow.AddSeconds(30).ToString("O")))),
        });

        using var first = await client.GetAsync(
            new Uri("https://rebase.invalid/api/v1/agent/jobs"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        // The first answer said the window is nearly spent, so the handler must refuse the second
        // call rather than send it.
        await Assert.ThrowsAsync<RebaseBudgetExhaustedException>(
            () => client.GetAsync(
                new Uri("https://rebase.invalid/api/v1/agent/jobs"),
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The budget is shared, which is the reason it is a singleton. The probe and the catalogue are
    /// different typed clients spending the same sixty calls, so a limit held by either alone would
    /// let the pair spend twice what the account has.
    /// </summary>
    [Fact]
    public async Task Handler_Shares_TheBudget_AcrossClients()
    {
        using var budget = Create(remainingFloor: 5);

        using var probe = new HttpClient(new RebaseBudgetHandler(budget)
        {
            InnerHandler = new FixedResponseHandler(() => Response(
                HttpStatusCode.OK,
                ("X-RateLimit-Remaining", "0"),
                ("X-RateLimit-Reset", DateTimeOffset.UtcNow.AddSeconds(30).ToString("O")))),
        });

        using var catalog = new HttpClient(new RebaseBudgetHandler(budget)
        {
            InnerHandler = new FixedResponseHandler(() => Response(HttpStatusCode.OK)),
        });

        using var _ = await probe.GetAsync(
            new Uri("https://rebase.invalid/api/v1/eu/skills"),
            TestContext.Current.CancellationToken);

        // What the probe learned has to hold the catalogue back too.
        await Assert.ThrowsAsync<RebaseBudgetExhaustedException>(
            () => catalog.GetAsync(
                new Uri("https://rebase.invalid/api/v1/agent/jobs"),
                TestContext.Current.CancellationToken));
    }

    private static RebaseCallBudget Create(
        int callsPerMinute = 60,
        int burst = 4,
        int remainingFloor = 5,
        TimeSpan? maxWait = null,
        TimeSpan? cooldown = null) =>
        new(
            Options.Create(new RebaseOptions
            {
                CallsPerMinute = callsPerMinute,
                CallBurst = burst,
                RemainingCallsFloor = remainingFloor,
                MaxBudgetWait = maxWait ?? ShortWait,
                RateLimitCooldown = cooldown ?? TimeSpan.FromSeconds(60),
            }),
            TimeProvider.System,
            NullLogger<RebaseCallBudget>.Instance);

    private static HttpResponseMessage Response(
        HttpStatusCode statusCode,
        params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(statusCode);

        foreach (var (name, value) in headers)
        {
            // TryAddWithoutValidation, because a Retry-After date has to be accepted verbatim
            // rather than reformatted by the header parser the test is trying to exercise.
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    private sealed class FixedResponseHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _factory;

        public FixedResponseHandler(Func<HttpResponseMessage> factory) => _factory = factory;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(_factory());
    }
}
