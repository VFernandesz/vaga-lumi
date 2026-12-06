namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// What <c>GET /auth/me</c> returns.
/// </summary>
/// <remarks>
/// The e-mail and nothing else. Not the local user id: the front end has no use for it, and an id
/// in a response is an id that ends up in a log or a URL. Explicit DTO per the project's rules —
/// the entity is never returned.
/// </remarks>
/// <param name="Email">The verified address the session was established with.</param>
public sealed record CurrentUserResponse(string Email);

/// <summary>
/// What <c>GET /auth/antiforgery</c> returns.
/// </summary>
/// <remarks>
/// The request half of the antiforgery pair. It carries no authority on its own: the server only
/// accepts it alongside the cookie half, which is why handing it to any caller is safe.
/// </remarks>
/// <param name="Token">The value to send back in the antiforgery header.</param>
public sealed record AntiforgeryTokenResponse(string Token);
