using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;

using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Api.Authentication;

internal static class AuthenticationExtensions
{
    internal const string GitHubScheme = "GitHub";

    /// <summary>
    /// The callback the GitHub app must be configured with. A constant because it appears in two
    /// places that have to agree — the handler and the documentation — and because the browser
    /// reaches it through the web app's origin.
    /// </summary>
    internal const string CallbackPath = "/auth/callback";

    private const string UserEndpoint = "https://api.github.com/user";
    private const string EmailsEndpoint = "https://api.github.com/user/emails";

    public static IServiceCollection AddVagaLumiAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AuthOptions>()
            .Bind(configuration.GetSection(AuthOptions.SectionName))
            .Validate(
                options => options.IsValid(),
                $"'{AuthOptions.SectionName}' is invalid: a client id and secret are required and "
                + "the session lifetime must be between five minutes and thirty days.")
            // At boot. Lazily, the first request would get a 500 and the cause would be buried in
            // a handler that looks unrelated to configuration.
            .ValidateOnStart();

        services.AddSingleton<ITicketStoreFactoryMarker>(provider =>
            new ITicketStoreFactoryMarker(new DatabaseTicketStore(
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<IOptions<AuthOptions>>().Value.SessionLifetime)));

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie()
            .AddOAuth(GitHubScheme, _ => { });

        services.AddOptions<CookieAuthenticationOptions>(
                CookieAuthenticationDefaults.AuthenticationScheme)
            .Configure<ITicketStoreFactoryMarker, IOptions<AuthOptions>>(
                (cookie, store, auth) => ConfigureCookie(cookie, store.Store, auth.Value));

        services.AddOptions<OAuthOptions>(GitHubScheme)
            .Configure<IOptions<AuthOptions>>((oauth, auth) => ConfigureGitHub(oauth, auth.Value));

        services.AddAuthorization();

        return services;
    }

    private static void ConfigureCookie(
        CookieAuthenticationOptions options,
        ITicketStore store,
        AuthOptions auth)
    {
        options.Cookie.Name = "vagalumi.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;

        // Always, not SameAsRequest. The browser reaches a single origin on http://localhost, which
        // Chrome and Firefox treat as a secure context and so accept Secure cookies on
        // (adr/0005). SameAsRequest would silently drop the flag the day this runs behind a proxy
        // that terminates TLS.
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;

        options.ExpireTimeSpan = auth.SessionLifetime;
        options.SlidingExpiration = true;

        // What makes signing out take effect on the server rather than only in the browser.
        options.SessionStore = store;

        // This is an API behind a proxy, not a site that renders its own login page: an
        // unauthenticated call gets a status code, never a 302 to a login form that the caller
        // would then receive as the body of its fetch.
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };

        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    }

    private static void ConfigureGitHub(OAuthOptions options, AuthOptions auth)
    {
        options.ClientId = auth.ClientId;
        options.ClientSecret = auth.ClientSecret;
        options.CallbackPath = CallbackPath;
        options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;

        // A GitHub OAuth app issues no id_token and publishes no discovery document, so this is
        // plain OAuth 2.0 and AddOpenIdConnect does not apply.
        options.AuthorizationEndpoint = "https://github.com/login/oauth/authorize";
        options.TokenEndpoint = "https://github.com/login/oauth/access_token";
        options.UserInformationEndpoint = UserEndpoint;

        options.Scope.Clear();
        options.Scope.Add("read:user");
        options.Scope.Add("user:email");

        // GitHub's access token is of no further use: the catalogue is reached with the user's own
        // Rebase token, not with anything from GitHub. Not keeping it means it never enters a
        // session row.
        options.SaveTokens = false;

        // Nothing GitHub says about the user is trusted into the identity. The principal is rebuilt
        // from scratch below, so a claim added upstream cannot appear in a session.
        options.ClaimActions.Clear();

        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;

        options.Events.OnCreatingTicket = OnCreatingTicketAsync;
        options.Events.OnRemoteFailure = OnRemoteFailure;
    }

    /// <summary>
    /// Turns a successful GitHub authorization into a local identity, or refuses it.
    /// </summary>
    private static async Task OnCreatingTicketAsync(OAuthCreatingTicketContext context)
    {
        var services = context.HttpContext.RequestServices;
        var auth = services.GetRequiredService<IOptions<AuthOptions>>().Value;
        var cancellationToken = context.HttpContext.RequestAborted;

        var emailsJson = await ReadEmailsAsync(context, cancellationToken).ConfigureAwait(false);

        if (emailsJson is null)
        {
            context.Fail("GitHub did not return the account's e-mail addresses.");
            return;
        }

        // Verified addresses only, then the allow-list. Both checks live in the selector.
        var email = GitHubEmailSelector.SelectAllowed(emailsJson, auth);

        if (email is null)
        {
            // One message for "not on the list" and for "no verified address", so the redirect
            // that follows cannot be used to find out which e-mails are allowed.
            context.Fail("This account is not allowed to sign in.");
            return;
        }

        var accounts = services.GetRequiredService<IUserAccountStore>();
        var userId = await accounts
            .EnsureAsync(email, ExternalLoginIdOf(context), cancellationToken)
            .ConfigureAwait(false);

        // A fresh identity holding the two claims this application uses. NameIdentifier is the
        // local id, which is what the per-user query filter compares against — GitHub's numeric id
        // would not even parse as a Guid, and every personal query would silently return nothing.
        var identity = new ClaimsIdentity(GitHubScheme);
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, userId.ToString()));
        identity.AddClaim(new Claim(ClaimTypes.Email, email));

        context.Principal = new ClaimsPrincipal(identity);
    }

    private static async Task<string?> ReadEmailsAsync(
        OAuthCreatingTicketContext context,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, EmailsEndpoint);
        request.Headers.Authorization = new("Bearer", context.AccessToken);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        // GitHub rejects requests without a User-Agent. A generic one: nothing identifying the
        // owner goes to a third party.
        request.Headers.UserAgent.ParseAdd("VagaLumi/1.0");

        using var response = await context.Backchannel
            .SendAsync(request, cancellationToken)
            .ConfigureAwait(false);

        return response.IsSuccessStatusCode
            ? await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>
    /// GitHub's account id, kept for the record of which provider account first used an address.
    /// </summary>
    private static string ExternalLoginIdOf(OAuthCreatingTicketContext context) =>
        context.User.TryGetProperty("id", out var id)
            ? $"github:{id.GetRawText()}"
            : "github:unknown";

    /// <summary>
    /// Any failure in the remote leg — a refused account, a denied consent, a bad correlation
    /// cookie — ends as a redirect to the front page rather than as an unhandled exception page.
    /// </summary>
    private static Task OnRemoteFailure(RemoteFailureContext context)
    {
        // A fixed, parameterless path. Echoing the failure reason into the URL would put a
        // third-party-influenced string in front of the browser for no benefit.
        context.Response.Redirect("/?login=failed");
        context.HandleResponse();

        return Task.CompletedTask;
    }

    /// <summary>
    /// Carries the ticket store as a singleton without registering <see cref="ITicketStore"/>
    /// itself.
    /// </summary>
    /// <remarks>
    /// Registering <c>ITicketStore</c> in the container would let the cookie handler pick it up by
    /// convention for every scheme, including ones added later that are not meant to be
    /// server-side. Wrapping it keeps the wiring explicit: exactly one scheme is given this store,
    /// in <see cref="ConfigureCookie"/>.
    /// </remarks>
    internal sealed class ITicketStoreFactoryMarker(ITicketStore store)
    {
        public ITicketStore Store { get; } = store;
    }
}
