using Vaga.Lumi.Api.Authentication;

namespace Vaga.Lumi.IntegrationTests.Authentication;

/// <summary>
/// Picks the address a login is authorized against. This is the gate: everything after it assumes
/// the address belongs to the person signing in.
/// </summary>
public sealed class GitHubEmailSelectorTests
{
    private const string Allowed = "person@example.com";

    private static AuthOptions Options => new()
    {
        ClientId = "id",
        ClientSecret = "secret",
        AllowedEmails = [Allowed],
    };

    private static string Json(params (string Email, bool Verified, bool Primary)[] entries) =>
        "[" + string.Join(",", entries.Select(entry =>
            $$"""{"email":"{{entry.Email}}","verified":{{(entry.Verified ? "true" : "false")}},"primary":{{(entry.Primary ? "true" : "false")}}}""")) + "]";

    [Fact]
    public void Selects_AVerifiedAllowedAddress()
    {
        var json = Json((Allowed, Verified: true, Primary: true));

        Assert.Equal(Allowed, GitHubEmailSelector.SelectAllowed(json, Options));
    }

    /// <summary>
    /// The most important test in the file. Anyone can add any address to a GitHub account; only
    /// the person who receives the mail can verify it. Accepting an unverified address would let a
    /// stranger type the owner's e-mail into their own account and sign in as the owner.
    /// </summary>
    [Fact]
    public void Refuses_AnAllowedAddressThatIsNotVerified()
    {
        var json = Json((Allowed, Verified: false, Primary: true));

        Assert.Null(GitHubEmailSelector.SelectAllowed(json, Options));
    }

    /// <summary>
    /// And it must not be rescued by a second, verified address that is not on the list: the
    /// decision is about one address being both verified and allowed, not about the account having
    /// one of each.
    /// </summary>
    [Fact]
    public void Refuses_WhenTheAllowedAddressIsUnverified_AndAVerifiedOneIsNotAllowed()
    {
        var json = Json(
            (Allowed, Verified: false, Primary: true),
            ("stranger@example.com", Verified: true, Primary: false));

        Assert.Null(GitHubEmailSelector.SelectAllowed(json, Options));
    }

    /// <summary>
    /// The allow-listed address need not be the primary one. The owner may well keep a different
    /// address as primary on GitHub.
    /// </summary>
    [Fact]
    public void Selects_AnAllowedSecondaryAddress()
    {
        var json = Json(
            ("other@example.com", Verified: true, Primary: true),
            (Allowed, Verified: true, Primary: false));

        Assert.Equal(Allowed, GitHubEmailSelector.SelectAllowed(json, Options));
    }

    [Fact]
    public void Refuses_WhenNoAddressIsOnTheList()
    {
        var json = Json(
            ("one@example.com", Verified: true, Primary: true),
            ("two@example.com", Verified: true, Primary: false));

        Assert.Null(GitHubEmailSelector.SelectAllowed(json, Options));
    }

    [Fact]
    public void Matches_TheListRegardlessOfCase()
    {
        var json = Json(("PERSON@Example.COM", Verified: true, Primary: true));

        Assert.Equal("PERSON@Example.COM", GitHubEmailSelector.SelectAllowed(json, Options));
    }

    /// <summary>
    /// The response is third-party input. Malformed means nobody signs in, not an unhandled
    /// exception that surfaces as a 500 in the middle of the OAuth callback.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("[{\"email\":null,\"verified\":true}]")]
    [InlineData("[{\"verified\":true}]")]
    [InlineData("[1,2,3]")]
    public void Refuses_AMalformedOrEmptyResponse(string json)
    {
        Assert.Null(GitHubEmailSelector.SelectAllowed(json, Options));
    }

    [Fact]
    public void Refuses_Everything_WhenTheAllowListIsEmpty()
    {
        var json = Json((Allowed, Verified: true, Primary: true));

        var options = new AuthOptions { ClientId = "id", ClientSecret = "secret" };

        Assert.Null(GitHubEmailSelector.SelectAllowed(json, options));
    }

    /// <summary>
    /// An entry with a blank address must not satisfy a blank allow-list entry.
    /// </summary>
    [Fact]
    public void Refuses_ABlankAddress_AgainstABlankListEntry()
    {
        var json = Json(("", Verified: true, Primary: true));

        var options = new AuthOptions
        {
            ClientId = "id",
            ClientSecret = "secret",
            AllowedEmails = [""],
        };

        Assert.Null(GitHubEmailSelector.SelectAllowed(json, options));
    }
}
