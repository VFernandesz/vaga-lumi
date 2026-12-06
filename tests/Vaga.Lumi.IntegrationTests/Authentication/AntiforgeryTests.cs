using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Vaga.Lumi.IntegrationTests.Authentication;

/// <summary>
/// Proves the antiforgery check actually runs on a state-changing endpoint.
/// </summary>
/// <remarks>
/// Worth its own class because the failure mode is invisible: minimal APIs validate antiforgery
/// automatically only for form posts, so <c>UseAntiforgery</c> on a JSON API sits in the pipeline
/// and enforces nothing. Every other test would still pass.
/// </remarks>
public sealed class AntiforgeryTests
{
    private static VagaLumiApiFactory SignedIn() =>
        new(VagaLumiApiFactory.UnreachableDatabase, signedInAs: Guid.CreateVersion7());

    private static HttpClient CreateClient(VagaLumiApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>
    /// An authenticated caller with no token is refused. This is the test that would fail if the
    /// filter were removed from the endpoint, or if someone trusted <c>UseAntiforgery</c> alone.
    /// </summary>
    [Fact]
    public async Task Logout_Refuses_AnAuthenticatedCallerWithNoToken()
    {
        using var factory = SignedIn();
        using var client = CreateClient(factory);

        using var response = await client.PostAsync(
            new Uri("/auth/logout", UriKind.Relative),
            content: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Logout_Refuses_AFabricatedToken()
    {
        using var factory = SignedIn();
        using var client = CreateClient(factory);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri("/auth/logout", UriKind.Relative));
        request.Headers.Add("X-CSRF-TOKEN", "a-token-somebody-made-up");

        using var response = await client.SendAsync(
            request,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// The double submit needs both halves. A request token with no matching cookie must fail, or
    /// the token would be something an attacker could simply fetch and replay.
    /// </summary>
    [Fact]
    public async Task Logout_Refuses_ARealTokenWithoutItsCookie()
    {
        using var factory = SignedIn();
        using var client = CreateClient(factory);

        using var issued = await client.GetAsync(
            new Uri("/auth/antiforgery", UriKind.Relative),
            TestContext.Current.CancellationToken);

        var body = await issued.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var token = System.Text.Json.JsonDocument.Parse(body).RootElement
            .GetProperty("token").GetString();

        Assert.False(string.IsNullOrWhiteSpace(token));

        // A fresh client, so the antiforgery cookie from the call above is not sent back.
        using var stranger = CreateClient(factory);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri("/auth/logout", UriKind.Relative));
        request.Headers.Add("X-CSRF-TOKEN", token);

        using var response = await stranger.SendAsync(
            request,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// The refusal says nothing useful. Which half of the double submit was wrong is information
    /// only an attacker benefits from.
    /// </summary>
    [Fact]
    public async Task TheRefusal_Explains_Nothing()
    {
        using var factory = SignedIn();
        using var client = CreateClient(factory);

        using var response = await client.PostAsync(
            new Uri("/auth/logout", UriKind.Relative),
            content: null,
            TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain("cookie", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("header", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AntiforgeryValidationException", body, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// A read is not protected by antiforgery and must not be: the token is fetched before the
    /// first write, and requiring one here would be a chicken and egg.
    /// </summary>
    [Fact]
    public async Task Me_Needs_NoToken()
    {
        using var factory = SignedIn();
        using var client = CreateClient(factory);

        using var response = await client.GetAsync(
            new Uri("/auth/me", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
