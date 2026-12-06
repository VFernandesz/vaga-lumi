using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// The body of <c>PUT /me/credentials/rebase</c>.
/// </summary>
/// <remarks>
/// An explicit DTO, per the project's rules, and the only shape in which a token ever travels: in,
/// never out. There is no response type carrying a token, not even a masked or truncated one — a
/// prefix is still part of a secret, and a field that sometimes holds one is a field that ends up
/// in a log.
/// </remarks>
/// <param name="Token">The personal token from the Rebase account settings.</param>
public sealed record SaveRebaseTokenRequest(string? Token);

/// <summary>
/// What <c>GET /me/credentials/rebase</c> returns: whether a token is stored, and when it last
/// worked. Never the token, and nothing derived from it.
/// </summary>
/// <param name="Configured">Whether a Rebase token is stored for the current user.</param>
/// <param name="LastValidatedAt">
/// When the stored token was last proven against Rebase, or <see langword="null"/> when there is
/// none. Proof of storage without disclosure: enough for a screen to say "saved and working", and
/// useless to anyone who obtains it.
/// </param>
public sealed record RebaseCredentialStatusResponse(
    bool Configured,
    DateTimeOffset? LastValidatedAt);
