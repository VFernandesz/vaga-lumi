using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Vaga.Lumi.IntegrationTests.Authentication;

/// <summary>
/// Authenticates every request as a chosen user.
/// </summary>
/// <remarks>
/// <para>
/// Lives in the test project and is wired in only by <see cref="VagaLumiApiFactory"/>, so no
/// production code knows it exists. It is here to test what happens *after* authentication —
/// authorization and antiforgery — without completing a real GitHub exchange, which would mean
/// sending a test suite to github.com.
/// </para>
/// <para>
/// It deliberately does not replace the cookie scheme's session storage. Whether signing out
/// really ends a session is proven against the real store in
/// <c>UserSessionStoreTests</c>; this handler proves only that the checks in front of the endpoint
/// run.
/// </para>
/// </remarks>
internal sealed class StubAuthenticationHandler(
    IOptionsMonitor<StubAuthenticationOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<StubAuthenticationOptions>(options, logger, encoder)
{
    internal const string SchemeName = "Stub";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity(SchemeName);
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, Options.UserId.ToString()));
        identity.AddClaim(new Claim(ClaimTypes.Email, Options.Email));

        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(identity),
            SchemeName)));
    }
}

internal sealed class StubAuthenticationOptions : AuthenticationSchemeOptions
{
    public Guid UserId { get; set; } = Guid.CreateVersion7();

    public string Email { get; set; } = "allowed@example.com";
}
