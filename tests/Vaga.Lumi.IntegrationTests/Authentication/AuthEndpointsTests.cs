using System.Net;
using Vaga.Lumi.Api.Authentication;

namespace Vaga.Lumi.IntegrationTests.Authentication;

/// <summary>
/// Drives the auth endpoints against the real host.
/// </summary>
/// <remarks>
/// No database and no container: none of these paths reaches one. An anonymous call is refused
/// before any query, and the login redirect is built from configuration. That keeps the suite
/// honest about what each test proves — a failure here is the pipeline, not PostgreSQL.
/// </remarks>
public sealed class AuthEndpointsTests
{
    /// <summary>
    /// Redirects are inspected, never followed: following the login redirect would send the test
    /// suite to github.com.
    /// </summary>
    private static HttpClient CreateClient(VagaLumiApiFactory factory) =>
        factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

    private static string AntiforgeryCookie(HttpResponseMessage response) =>
        Assert.Single(
            response.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith("vagalumi.antiforgery=", StringComparison.Ordinal));

    [Fact]
    public async Task Login_Redirects_ToGitHub()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(
            new Uri("/auth/login", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);

        var location = response.Headers.Location;
        Assert.NotNull(location);
        Assert.Equal("github.com", location.Host);
        Assert.Equal("/login/oauth/authorize", location.AbsolutePath);
    }

    /// <summary>
    /// The login limit is enforced, not only declared: ten a minute from one address, then 429.
    /// </summary>
    /// <remarks>
    /// Declaring a policy and tagging a route with it does nothing without the rate-limiting
    /// middleware in the pipeline, and nothing fails when it is missing. This test is what tells
    /// the two apart; before it existed the middleware was missing and the suite was green.
    /// </remarks>
    [Fact]
    public async Task Login_IsRateLimited()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        var statuses = new List<HttpStatusCode>();

        for (var attempt = 0; attempt < 11; attempt++)
        {
            using var response = await client.GetAsync(
                new Uri("/auth/login", UriKind.Relative),
                TestContext.Current.CancellationToken);

            statuses.Add(response.StatusCode);
        }

        Assert.All(statuses[..10], status => Assert.Equal(HttpStatusCode.Found, status));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[10]);
    }

    /// <summary>
    /// The scopes are what the consent screen shows and what the token can do. <c>user:email</c> is
    /// required to read the verified addresses the allow-list is checked against; anything broader
    /// would ask the owner for access this application does not use.
    /// </summary>
    [Fact]
    public async Task Login_Asks_ForOnlyTheScopesItNeeds()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(
            new Uri("/auth/login", UriKind.Relative),
            TestContext.Current.CancellationToken);

        var query = System.Web.HttpUtility.ParseQueryString(response.Headers.Location!.Query);
        var scopes = (query["scope"] ?? string.Empty).Split(
            [' ', ','],
            StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(["read:user", "user:email"], scopes.Order().ToArray());
        Assert.Equal("test-client-id", query["client_id"]);
    }

    /// <summary>
    /// The state parameter is the CSRF defence for the OAuth leg itself: without it, an attacker
    /// can replay their own authorization code at the victim's browser and log the victim into the
    /// attacker's account.
    /// </summary>
    [Fact]
    public async Task Login_Sends_AStateParameter_AndSetsItsCorrelationCookie()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(
            new Uri("/auth/login", UriKind.Relative),
            TestContext.Current.CancellationToken);

        var query = System.Web.HttpUtility.ParseQueryString(response.Headers.Location!.Query);
        Assert.False(string.IsNullOrWhiteSpace(query["state"]));

        var correlation = Assert.Single(
            response.Headers.GetValues("Set-Cookie"),
            cookie => cookie.Contains(".AspNetCore.Correlation.", StringComparison.Ordinal));

        Assert.Contains("httponly", correlation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", correlation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", correlation, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The return target is attacker-supplied, so anything that is not a path on this origin is
    /// replaced. Otherwise this is an open redirect: the victim signs in for real and is then
    /// handed somewhere that asks for something.
    /// </summary>
    /// <remarks>
    /// Asserted on the guard itself. The value is round-tripped inside the OAuth <c>state</c>,
    /// which is an encrypted payload — an earlier version of this test looked for
    /// <c>attacker.test</c> in there and passed because nothing in it is readable, not because
    /// anything had been rejected.
    /// </remarks>
    [Theory]
    [InlineData("https://attacker.test/", "/")]
    [InlineData("//attacker.test/", "/")]
    [InlineData("/\\attacker.test", "/")]
    [InlineData("http://attacker.test", "/")]
    [InlineData("javascript:alert(1)", "/")]
    [InlineData("mailto:person@example.com", "/")]
    [InlineData("vagas", "/")]
    [InlineData("", "/")]
    [InlineData("   ", "/")]
    [InlineData(null, "/")]
    [InlineData("/vagas", "/vagas")]
    [InlineData("/vagas?page=2", "/vagas?page=2")]
    [InlineData("/", "/")]
    public void TheReturnTarget_IsKept_OnThisOrigin(string? requested, string expected)
    {
        Assert.Equal(expected, AuthEndpoints.LocalReturnPath(requested));
    }

    /// <summary>
    /// And end to end: a hostile returnUrl does not change where the browser is actually sent.
    /// </summary>
    [Fact]
    public async Task Login_Redirects_ToGitHub_EvenWithAHostileReturnUrl()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(
            new Uri("/auth/login?returnUrl=https%3A%2F%2Fattacker.test%2F", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("github.com", response.Headers.Location?.Host);
    }

    /// <summary>
    /// An API answers with a status code. A 302 to a login page would arrive at a <c>fetch</c> as
    /// the body of a redirect it then followed, and the page would render the login form as data.
    /// </summary>
    [Fact]
    public async Task Me_Refuses_AnAnonymousCaller_WithAStatusCode()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(
            new Uri("/auth/me", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Logout_Refuses_AnAnonymousCaller()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var response = await client.PostAsync(
            new Uri("/auth/logout", UriKind.Relative),
            content: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// The antiforgery token is handed out to anyone, which is fine: it carries no authority on its
    /// own, and the page needs it before it can make its first state-changing call.
    /// </summary>
    [Fact]
    public async Task AntiforgeryToken_IsIssued_WithACookieTheScriptCannotRead()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(
            new Uri("/auth/antiforgery", UriKind.Relative),
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"token\":", body, StringComparison.Ordinal);

        var cookie = AntiforgeryCookie(response);

        // The page reads its token from the response body, never from this cookie, so the cookie
        // stays HttpOnly. Anything else hands the pair's other half to any script on the page.
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Over plain HTTP the endpoint has to work at all. With <c>SecurePolicy.Always</c> the
    /// antiforgery system checks the request scheme and throws, so every state-changing call in the
    /// shipped configuration — which has no TLS, per adr/0005 — would answer 500. This is the
    /// regression test for that: it is a 500 that no other test would notice, because nothing else
    /// asks for a token.
    /// </summary>
    [Fact]
    public async Task AntiforgeryToken_Works_OverPlainHttp_AndTheCookieIsNotMarkedSecure()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(
            new Uri("/auth/antiforgery", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("secure", AntiforgeryCookie(response), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The other half of the same decision: behind a proxy that terminates TLS, the cookie does get
    /// <c>Secure</c>. The scheme arrives in <c>X-Forwarded-Proto</c>, which <c>UseForwardedHeaders</c>
    /// turns into the request scheme, so the policy follows the browser's connection rather than
    /// this process's.
    /// </summary>
    [Fact]
    public async Task AntiforgeryCookie_IsSecure_WhenTheBrowsersConnectionWas()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri("/auth/antiforgery", UriKind.Relative));
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await client.SendAsync(
            request,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("secure", AntiforgeryCookie(response), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The callback must not be reachable with a fabricated code: no correlation cookie means the
    /// request did not start here.
    /// </summary>
    [Fact]
    public async Task Callback_Refuses_ARequestThatDidNotStartHere()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(
            new Uri("/auth/callback?code=made-up&state=made-up", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // The remote-failure handler turns it into a redirect to the front page rather than an
        // exception page, and no session cookie is issued.
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("/?login=failed", response.Headers.Location?.OriginalString);

        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values
            : [];

        Assert.DoesNotContain(cookies, cookie =>
            cookie.StartsWith("vagalumi.session=", StringComparison.Ordinal)
            && !cookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));
    }
}
