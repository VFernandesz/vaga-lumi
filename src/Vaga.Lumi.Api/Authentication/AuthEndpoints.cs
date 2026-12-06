using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Vaga.Lumi.Api.Contracts;

namespace Vaga.Lumi.Api.Authentication;

internal static class AuthEndpoints
{
    /// <summary>
    /// The rate-limiting policy applied to the login entry point.
    /// </summary>
    internal const string LoginRateLimitPolicy = "login";

    public static void MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup("/auth");

        // Starts the OAuth dance. A GET because it is a top-level navigation the browser follows;
        // it changes nothing on the server, so it needs no antiforgery token.
        group.MapGet("/login", (string? returnUrl, HttpContext http) =>
        {
            var properties = new AuthenticationProperties
            {
                // Only a path on this origin is ever used as the return target. Taking the caller's
                // URL as given would make this an open redirect.
                RedirectUri = LocalReturnPath(returnUrl),
            };

            return Results.Challenge(properties, [AuthenticationExtensions.GitHubScheme]);
        })
        .RequireRateLimiting(LoginRateLimitPolicy)
        .WithName("Login");

        group.MapPost("/logout", async (HttpContext http) =>
        {
            // Removes the session row, not just the cookie: the ticket store's RemoveAsync runs
            // from here, so a copy of the cookie stops working immediately.
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme)
                .ConfigureAwait(false);

            return Results.NoContent();
        })
        .RequireAuthorization()
        .AddEndpointFilter<AntiforgeryFilter>()
        .WithName("Logout");

        group.MapGet("/me", (HttpContext http) =>
        {
            var email = http.User.FindFirstValue(ClaimTypes.Email);

            return string.IsNullOrEmpty(email)
                ? Results.Unauthorized()
                : Results.Ok(new CurrentUserResponse(email));
        })
        .RequireAuthorization()
        .WithName("CurrentUser");

        // Hands the browser the token the antiforgery filter expects back in a header. A GET, so
        // the page can fetch it before its first state-changing call.
        group.MapGet("/antiforgery", (HttpContext http, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(http);

            return Results.Ok(new AntiforgeryTokenResponse(tokens.RequestToken ?? string.Empty));
        })
        .WithName("AntiforgeryToken");
    }

    /// <summary>
    /// Keeps a return target on this origin.
    /// </summary>
    /// <remarks>
    /// An attacker-supplied <c>returnUrl</c> is the classic open redirect: the victim sees a link to
    /// the real site, signs in for real, and is then handed to somewhere else that asks for
    /// something. Anything that is not a single-slash relative path is replaced by the front page.
    /// <c>//host</c> is rejected explicitly — it is protocol-relative, so a browser reads it as
    /// another origin.
    /// </remarks>
    internal static string LocalReturnPath(string? returnUrl) =>
        !string.IsNullOrWhiteSpace(returnUrl)
        && returnUrl.StartsWith('/')
        && !returnUrl.StartsWith("//", StringComparison.Ordinal)
        && !returnUrl.StartsWith("/\\", StringComparison.Ordinal)
            ? returnUrl
            : "/";
}
