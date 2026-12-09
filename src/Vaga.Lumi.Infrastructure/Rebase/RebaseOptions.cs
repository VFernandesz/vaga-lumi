namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Settings for the Rebase Jobs API client.
/// </summary>
public sealed class RebaseOptions
{
    public const string SectionName = "Rebase";

    /// <summary>
    /// Root of the API. Configured rather than hard-coded so a test can point the client at a stub.
    /// </summary>
    public string BaseAddress { get; set; } = "https://rebasedev.com.br/api/v1/";

    /// <summary>
    /// How long a single call may take. The probe runs while a user waits on a form, so it fails
    /// fast rather than holding the request open.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How many calls a minute this instance allows itself. Below the provider's 60 on purpose:
    /// the same account is also used from the Rebase panel, and the margin is what keeps a human
    /// browsing their own jobs from being rate-limited by this application's sync.
    /// </summary>
    public int CallsPerMinute { get; set; } = 50;

    /// <summary>
    /// How many calls may go out back to back before the pacing bites. The sync is a sequential
    /// loop of pages and has no use for a burst; a small one only absorbs the jitter of a retry.
    /// </summary>
    public int CallBurst { get; set; } = 4;

    /// <summary>
    /// How many calls may queue for the budget at once. A ceiling, not a target: reaching it means
    /// something is calling far more often than the sync does, and failing fast is better than
    /// growing an unbounded queue of requests nobody is waiting for any more.
    /// </summary>
    public int CallQueueLimit { get; set; } = 64;

    /// <summary>
    /// The longest a single call may wait for the budget before giving up. Bounded so a worker is
    /// never parked for a whole rate-limit window: the round ends, says why, and resumes later.
    /// Must stay below <see cref="CatalogAttemptTimeout"/>, which is checked in
    /// <see cref="IsValid"/> and explained there.
    /// </summary>
    public TimeSpan MaxBudgetWait { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The value of <c>X-RateLimit-Remaining</c> at which this client stops and waits for the
    /// window to reset. Not zero: the gap between reading the header and sending the next call is
    /// enough for the panel to spend what is left.
    /// </summary>
    public int RemainingCallsFloor { get; set; } = 5;

    /// <summary>
    /// How long to hold calls after a 429 that carried no usable <c>Retry-After</c> or
    /// <c>X-RateLimit-Reset</c>. A full minute, because that is the provider's window.
    /// </summary>
    public TimeSpan RateLimitCooldown { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long one attempt at a catalogue call may take. Separate from <see cref="Timeout"/>,
    /// which belongs to the probe: the probe runs while a person waits on a form, whereas a
    /// catalogue page is a background job fetching a large body and can afford to be patient.
    /// </summary>
    public TimeSpan CatalogAttemptTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// How long one call that writes the hidden list may take, retries included.
    /// </summary>
    /// <remarks>
    /// There are no retries inside it — see <c>RebaseClientRegistration</c> — so this is the whole
    /// of one delivery. Shorter than a catalogue page because the request has no body and the
    /// response is a status code, and longer than <see cref="MaxBudgetWait"/> because the wait for
    /// the local budget happens inside it.
    /// </remarks>
    public TimeSpan InterestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a catalogue call may take including every retry. The outermost bound, so a
    /// misconfigured retry policy cannot hold a request open indefinitely.
    /// </summary>
    public TimeSpan CatalogTotalTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>
    /// How many times a catalogue call is retried. Only transport failures and 5xx are retried, so
    /// this is a bound on how long somebody else's outage is tolerated, not on how often a rejected
    /// request is repeated.
    /// </summary>
    public int MaxRetryAttempts { get; set; } = 3;

    /// <summary>
    /// The first retry delay. It grows exponentially from here, with jitter.
    /// </summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The largest response body this client will read. A page of fifty adverts is a few hundred
    /// kilobytes, so this is generous — its job is to make an unbounded body impossible, since the
    /// response comes from a third party and is read into memory to be parsed.
    /// </summary>
    public int MaxResponseBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>
    /// How often the token bucket gains a call, derived from <see cref="CallsPerMinute"/>.
    /// </summary>
    public TimeSpan ReplenishmentPeriod =>
        TimeSpan.FromSeconds(60d / Math.Max(CallsPerMinute, 1));

    /// <summary>
    /// The base address as a <see cref="Uri"/>, with the trailing slash it needs.
    /// </summary>
    /// <remarks>
    /// <see cref="HttpClient"/> resolves a relative request URI against the base the way a browser
    /// resolves a link: without the trailing slash, <c>https://host/api/v1</c> plus
    /// <c>eu/skills</c> gives <c>https://host/api/eu/skills</c> — the last segment is treated as a
    /// document and replaced. That produces a 404 that looks like a rejected token, so the slash is
    /// added here instead of being left to whoever writes the configuration.
    /// </remarks>
    public Uri ResolvedBaseAddress =>
        new(BaseAddress.EndsWith('/') ? BaseAddress : BaseAddress + '/');

    /// <summary>
    /// Whether the settings are usable. Checked at registration rather than at the first call, so a
    /// typo in configuration is a start-up failure and not a token that mysteriously never validates.
    /// </summary>
    /// <remarks>
    /// HTTPS is required, not merely preferred: the token travels in the <c>Authorization</c> header
    /// of every call, so a plain-HTTP base address would put it on the wire in clear text. A test
    /// stub therefore has to serve HTTPS too, which is the right default to make awkward to break.
    /// </remarks>
    public bool IsValid() =>
        Uri.TryCreate(BaseAddress, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && Timeout > TimeSpan.Zero
        && Timeout <= TimeSpan.FromMinutes(1)
        // Never above the provider's documented 60: configuration may tighten the budget, never
        // loosen it past what the account is actually allowed.
        && CallsPerMinute is > 0 and <= 60
        && CallBurst is > 0 and <= 60
        && CallQueueLimit > 0
        && MaxBudgetWait > TimeSpan.Zero
        && MaxBudgetWait <= TimeSpan.FromMinutes(5)
        && RemainingCallsFloor >= 0
        && RateLimitCooldown > TimeSpan.Zero
        && RateLimitCooldown <= TimeSpan.FromMinutes(10)
        && CatalogAttemptTimeout > TimeSpan.Zero
        && CatalogAttemptTimeout <= TimeSpan.FromMinutes(5)
        // The budget is consulted inside the per-attempt timeout, so waiting for it has to fit
        // within one attempt. Were it not to, a wait for the local budget would surface as an
        // attempt timeout, be retried as if it were a network failure, and spend the very calls
        // the budget was holding back.
        && CatalogAttemptTimeout > MaxBudgetWait
        && InterestTimeout > TimeSpan.Zero
        && InterestTimeout <= TimeSpan.FromMinutes(2)
        // The same rule as the catalogue's attempt timeout, for the same reason: the budget is
        // consulted inside this bound, so a wait for it has to fit within one call or it surfaces
        // as a timeout.
        && InterestTimeout > MaxBudgetWait
        // A total that is not longer than one attempt would cut the first retry off before it ran,
        // which looks like a retry policy and is not one.
        && CatalogTotalTimeout > CatalogAttemptTimeout
        && CatalogTotalTimeout <= TimeSpan.FromMinutes(10)
        && MaxRetryAttempts is >= 0 and <= 10
        && RetryBaseDelay > TimeSpan.Zero
        && RetryBaseDelay <= TimeSpan.FromSeconds(30)
        && MaxResponseBytes >= 64 * 1024;
}
