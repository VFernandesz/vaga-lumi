using Vaga.Lumi.Api.Authentication;

namespace Vaga.Lumi.IntegrationTests.Authentication;

/// <summary>
/// The allow-list. It is the whole of the authorization decision at this stage, so its edges matter
/// more than its happy path.
/// </summary>
public sealed class AuthOptionsTests
{
    private static AuthOptions WithAllowed(params string[] allowed) => new()
    {
        ClientId = "id",
        ClientSecret = "secret",
        AllowedEmails = allowed,
    };

    [Fact]
    public void Allows_TheConfiguredAddress()
    {
        Assert.True(WithAllowed("person@example.com").Allows("person@example.com"));
    }

    /// <summary>
    /// Both sides are normalised, so the list works regardless of how either was typed. Without
    /// this the allow-list would appear to work and then fail on a capital letter — and the failure
    /// would look like "GitHub returned the wrong address".
    /// </summary>
    [Theory]
    [InlineData("Person@Example.com", "person@example.com")]
    [InlineData("person@example.com", "PERSON@EXAMPLE.COM")]
    [InlineData("  person@example.com  ", "person@example.com")]
    [InlineData("person@example.com", "  Person@Example.Com ")]
    public void Allows_IgnoresCaseAndSurroundingSpace(string configured, string presented)
    {
        Assert.True(WithAllowed(configured).Allows(presented));
    }

    [Fact]
    public void Allows_AnyAddressOnAListOfSeveral()
    {
        var options = WithAllowed("first@example.com", "second@example.com");

        Assert.True(options.Allows("second@example.com"));
    }

    [Fact]
    public void Refuses_AnAddressNotOnTheList()
    {
        Assert.False(WithAllowed("person@example.com").Allows("stranger@example.com"));
    }

    /// <summary>
    /// The default must be "nobody", not "everybody". A deployment that forgot to configure the
    /// list has to be unusable rather than open to every GitHub account in the world.
    /// </summary>
    [Fact]
    public void Refuses_Everything_WhenTheListIsEmpty()
    {
        Assert.False(new AuthOptions().Allows("person@example.com"));
        Assert.False(WithAllowed().Allows("person@example.com"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Refuses_AnAbsentAddress(string? presented)
    {
        Assert.False(WithAllowed("person@example.com").Allows(presented!));
    }

    /// <summary>
    /// A blank entry in configuration — a stray comma, an unset variable — must not become a
    /// wildcard that lets through an empty or whitespace address.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankEntry_LetsNobodyIn(string blank)
    {
        var options = WithAllowed(blank, "person@example.com");

        Assert.False(options.Allows(blank));
        Assert.False(options.Allows("stranger@example.com"));
        Assert.True(options.Allows("person@example.com"));
    }

    /// <summary>
    /// Matching is whole-string. A list entry must not behave like a suffix or a pattern, or
    /// <c>@example.com</c> would admit a domain and <c>person</c> would admit a prefix.
    /// </summary>
    [Theory]
    [InlineData("person@example.com.attacker.test")]
    [InlineData("notperson@example.com")]
    [InlineData("person@example.co")]
    [InlineData("person@example.com ,other@example.com")]
    public void Refuses_AnAddressThatMerelyResembles_AnAllowedOne(string presented)
    {
        Assert.False(WithAllowed("person@example.com").Allows(presented));
    }

    [Fact]
    public void IsValid_Requires_AClientIdAndSecret()
    {
        Assert.False(new AuthOptions { ClientSecret = "secret" }.IsValid());
        Assert.False(new AuthOptions { ClientId = "id" }.IsValid());
        Assert.True(new AuthOptions { ClientId = "id", ClientSecret = "secret" }.IsValid());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(60 * 24 * 31)]
    public void IsValid_Refuses_AnUnreasonableSessionLifetime(int minutes)
    {
        var options = new AuthOptions
        {
            ClientId = "id",
            ClientSecret = "secret",
            SessionLifetime = TimeSpan.FromMinutes(minutes),
        };

        Assert.False(options.IsValid());
    }
}
