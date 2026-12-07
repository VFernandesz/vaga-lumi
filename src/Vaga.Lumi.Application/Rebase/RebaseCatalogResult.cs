using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Application.Rebase;

/// <summary>
/// How a catalogue request ended.
/// </summary>
/// <remarks>
/// The failures are kept apart because they call for different handling, and three of them must
/// never be confused with each other: only <see cref="TokenInvalid"/> may mark a stored credential
/// as broken. See the remarks on each member.
/// </remarks>
public enum RebaseCatalogOutcome
{
    /// <summary>A page was read and parsed.</summary>
    Success = 1,

    /// <summary>
    /// 401: the token is absent, malformed or revoked. The round stops and records this as the
    /// reason. Marking the stored credential invalid, so a screen can ask for a new one, is a
    /// separate change: this is the only outcome that may ever do so.
    /// </summary>
    TokenInvalid = 2,

    /// <summary>
    /// 403: the token works, but the account has no catalogue access over the API. The round stops
    /// and the credential stays valid — the provider documents that a new token does not fix this,
    /// so asking the user for one would waste their time on a token that is fine.
    /// </summary>
    AccountWithoutAccess = 3,

    /// <summary>
    /// The per-account minute budget is spent, either because the API said 429 or because the local
    /// budget would have had to wait longer than it is allowed to. Says nothing about the token.
    /// </summary>
    RateLimited = 4,

    /// <summary>
    /// The API could not be reached, timed out, answered 5xx, or the circuit is open. Says nothing
    /// about the token, so a stored credential must survive it.
    /// </summary>
    Unavailable = 5,

    /// <summary>
    /// This client and the provider disagree about the contract: a 200 whose body cannot be read
    /// (malformed JSON, a missing envelope, or a body over the configured ceiling), or a 4xx saying
    /// the request itself was wrong. Both are bugs here rather than conditions out there, and
    /// neither is fixed by trying again, which is why they are not <see cref="Unavailable"/>.
    /// It is also not an empty page: an empty page would make the sync close every open job.
    /// </summary>
    UnexpectedResponse = 6,

    /// <summary>
    /// There is no usable credential for this user: none stored, or one whose ciphertext can no
    /// longer be decrypted. Kept apart from <see cref="TokenInvalid"/> because nothing was asked of
    /// the provider — a round that ends here spent no call and learned nothing about any token.
    /// </summary>
    NoCredential = 7,
}

/// <summary>
/// One page of jobs, with the paging figures the API reported.
/// </summary>
/// <remarks>
/// <see cref="Total"/> and <see cref="Pages"/> come from the provider and are only hints: the sync
/// stops when a page comes back empty, not when it believes it has read <see cref="Pages"/> pages.
/// A catalogue that changes between two calls would otherwise either truncate the round or loop.
/// </remarks>
public sealed record RebaseJobPage
{
    public IReadOnlyList<CatalogJob> Jobs { get; init; } = [];

    public int Total { get; init; }

    public int Page { get; init; }

    public int Pages { get; init; }

    public int PageSize { get; init; }

    /// <summary>
    /// How many entries in the page the mapper refused. Non-zero means the provider sent something
    /// this client could not make sense of, which is worth a log line and a <c>SyncRun</c> note
    /// rather than silence.
    /// </summary>
    public int Rejected { get; init; }
}

/// <summary>
/// The result of asking the catalogue for a page: either the page, or why there is none.
/// </summary>
/// <remarks>
/// A result type rather than exceptions for the expected failures. Every one of the outcomes is a
/// normal day for this client — the API rate-limits, restarts and rejects tokens — and the sync has
/// to branch on which it was. Exceptions would make that a catch ladder and would make it easy to
/// let one escape and abort a round that should have ended with a <c>SyncRun</c> row.
/// </remarks>
public sealed record RebaseCatalogResult
{
    private RebaseCatalogResult()
    {
    }

    public RebaseCatalogOutcome Outcome { get; private init; }

    /// <summary>The page, set if and only if <see cref="Outcome"/> is success.</summary>
    public RebaseJobPage? Page { get; private init; }

    /// <summary>
    /// How long to wait before trying again, when the API or the local budget said so. Advisory:
    /// the caller decides whether to wait or to end the round.
    /// </summary>
    public TimeSpan? RetryAfter { get; private init; }

    public bool IsSuccess => Outcome == RebaseCatalogOutcome.Success;

    public static RebaseCatalogResult Success(RebaseJobPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        return new RebaseCatalogResult
        {
            Outcome = RebaseCatalogOutcome.Success,
            Page = page,
        };
    }

    public static RebaseCatalogResult Failure(
        RebaseCatalogOutcome outcome,
        TimeSpan? retryAfter = null)
    {
        if (outcome == RebaseCatalogOutcome.Success)
        {
            throw new ArgumentOutOfRangeException(
                nameof(outcome),
                "A successful outcome must carry a page; use Success instead.");
        }

        return new RebaseCatalogResult { Outcome = outcome, RetryAfter = retryAfter };
    }
}
