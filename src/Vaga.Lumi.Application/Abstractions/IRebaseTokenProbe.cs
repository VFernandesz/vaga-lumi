using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// What a probe of the Rebase API concluded about a token.
/// </summary>
/// <remarks>
/// The three failure cases are distinct because the user has to do something different about each,
/// and collapsing them would send people to generate a token that was never the problem.
/// </remarks>
public enum RebaseTokenStatus
{
    /// <summary>The token works and the account has catalogue access.</summary>
    Valid = 1,

    /// <summary>
    /// 401 from the API: absent, malformed or revoked. The user needs a new token.
    /// </summary>
    Invalid = 2,

    /// <summary>
    /// 403 from the API: the token itself is valid, but the account has no catalogue access — in
    /// practice because it stopped accepting the "Novidades" e-mails. Documented as not fixable by
    /// generating another token, so the user must not be told to try that.
    /// </summary>
    AccountWithoutAccess = 3,

    /// <summary>
    /// 429: the per-account minute budget is spent. Says nothing about the token.
    /// </summary>
    RateLimited = 4,

    /// <summary>
    /// The API could not be reached or answered 5xx. Says nothing about the token, so a stored
    /// credential must not be discarded on the strength of it.
    /// </summary>
    Unavailable = 5,
}

/// <summary>
/// Asks the Rebase API whether a token actually works.
/// </summary>
/// <remarks>
/// There is no token-introspection endpoint, and <c>/api/v1/meta</c> cannot serve as one: the
/// documentation states it answers without a token at all, so probing it would accept any string.
/// An implementation must therefore call a route that requires the token.
/// </remarks>
public interface IRebaseTokenProbe
{
    public Task<RebaseTokenStatus> ProbeAsync(ProviderToken token, CancellationToken cancellationToken);
}
