using Vaga.Lumi.Infrastructure.Observability;

namespace Vaga.Lumi.IntegrationTests.Observability;

/// <summary>
/// Every fixture here is deliberately low-entropy and self-describing.
/// </summary>
/// <remarks>
/// An earlier draft used realistic-looking hex, and the pre-commit secret scanner refused the
/// commit — correctly, since it cannot tell a test fixture from the real thing. The fix is the
/// fixture, not an allow-list entry: on a public repository the scanner should stay strict, and a
/// suppression added once is a suppression that covers the next value too. The tests lose nothing,
/// because what they prove is that no *pattern* matches these values and only registering them as
/// literals redacts them — and that is as true of an obviously fake string as of a real one.
/// </remarks>
public sealed class SensitiveDataMaskerTests
{
    private static SensitiveDataMasker Masker(params string?[] literals) => new(literals);

    [Theory]
    [InlineData("owner@example.com")]
    [InlineData("first.last+tag@sub.example.co.uk")]
    [InlineData("UPPER@EXAMPLE.COM")]
    public void An_EmailAddress_IsRedacted(string address)
    {
        var masked = Masker().Mask($"the user {address} signed in");

        Assert.DoesNotContain(address, masked, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(SensitiveDataMasker.Redacted, masked, StringComparison.Ordinal);
        Assert.Contains("signed in", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void A_BearerHeader_KeepsItsSchemeAndLosesItsCredential()
    {
        var masked = Masker().Mask("Authorization: Bearer placeholder.bearer-not_real");

        Assert.DoesNotContain("placeholder.bearer-not_real", masked, StringComparison.Ordinal);

        // The scheme survives: "an authenticated call happened" is the part worth keeping.
        Assert.Contains("Bearer", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void A_RebaseToken_IsRedacted_ByItsPrefix()
    {
        var masked = Masker().Mask("probing with rbj_aaaaaaaaaaaaaaaa failed");

        Assert.DoesNotContain("rbj_", masked, StringComparison.Ordinal);
        Assert.Contains("failed", masked, StringComparison.Ordinal);
    }

    /// <summary>
    /// A Data Protection payload is ciphertext, but a session ticket pasted into a cookie is as
    /// good as the original, so it does not belong in a log either.
    /// </summary>
    [Fact]
    public void A_ProtectedPayload_IsRedacted()
    {
        const string payload = "CfDJ8KRTe0WEzetMrOLfIGFQjbdRVeQaToHy7abcdefgh";

        var masked = Masker().Mask($"ticket={payload}");

        Assert.DoesNotContain(payload, masked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vagalumi.session")]
    [InlineData("vagalumi.antiforgery")]
    public void A_SessionCookie_LosesItsValueAndKeepsItsName(string cookie)
    {
        var masked = Masker().Mask($"Cookie: {cookie}=placeholder-cookie-value; other=kept");

        Assert.DoesNotContain("placeholder-cookie-value", masked, StringComparison.Ordinal);
        Assert.Contains(cookie, masked, StringComparison.Ordinal);

        // A cookie that is not ours is left alone: this redacts what it knows is sensitive.
        Assert.Contains("other=kept", masked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Password=placeholder-db-password;")]
    [InlineData("pwd = placeholder-db-password;")]
    [InlineData("PASSWORD=placeholder-db-password")]
    public void A_ConnectionStringPassword_IsRedacted(string fragment)
    {
        var masked = Masker().Mask($"Host=db;Username=vagalumi;{fragment}");

        Assert.DoesNotContain("placeholder-db-password", masked, StringComparison.Ordinal);
        Assert.Contains("Host=db", masked, StringComparison.Ordinal);
    }

    /// <summary>
    /// The rule patterns cannot catch this: a client secret is hex and looks like any other hex.
    /// Registering the literal is the only thing that works, which is why the set-up reads it from
    /// configuration at start-up.
    /// </summary>
    [Fact]
    public void A_RegisteredLiteral_IsRedacted_EvenWithNoRecognisableShape()
    {
        const string secret = "placeholder-client-secret-not-real";

        var masked = Masker(secret).Mask($"exchange failed with client_secret={secret}");

        Assert.DoesNotContain(secret, masked, StringComparison.Ordinal);
        Assert.Contains("exchange failed", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void A_LiteralIsRedacted_WhereverItAppears_NotOnlyInItsOriginalContext()
    {
        const string password = "a-generated-password";

        var masked = Masker(password).Mask($"connection refused; the value was {password} alone");

        Assert.DoesNotContain(password, masked, StringComparison.Ordinal);
    }

    /// <summary>
    /// Longest first. A shorter secret that is a substring of a longer one would otherwise leave
    /// the remainder of the longer one readable.
    /// </summary>
    [Fact]
    public void OverlappingLiterals_AreRedacted_LongestFirst()
    {
        const string shorter = "sharedprefix";
        const string longer = "sharedprefix-and-the-rest";

        var masked = Masker(shorter, longer).Mask($"value={longer}");

        Assert.DoesNotContain("and-the-rest", masked, StringComparison.Ordinal);
    }

    /// <summary>
    /// A very short "secret" would match everywhere. Redacting the log into uselessness is a worse
    /// outcome than the one being prevented, so short literals are ignored.
    /// </summary>
    [Theory]
    [InlineData("a")]
    [InlineData("abc")]
    [InlineData("1234567")]
    public void A_LiteralTooShortToBeSpecific_IsIgnored(string literal)
    {
        var text = $"the letter {literal} appears in ordinary words";

        Assert.Equal(text, Masker(literal).Mask(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_MissingLiteral_IsIgnored(string? literal)
    {
        const string text = "nothing sensitive here at all";

        Assert.Equal(text, Masker(literal).Mask(text));
    }

    [Fact]
    public void OrdinaryText_IsLeftAlone()
    {
        const string text = "GET /health/live responded 200 in 1.2 ms";

        Assert.Equal(text, Masker("a-registered-secret").Mask(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void EmptyInput_IsHandled(string? text)
    {
        Assert.Equal(string.Empty, Masker().Mask(text));
    }

    /// <summary>
    /// Several secrets of different kinds in one line, which is what an exception message looks
    /// like in practice.
    /// </summary>
    [Fact]
    public void SeveralKindsOfSecret_InOneLine_AreAllRedacted()
    {
        const string clientSecret = "placeholder-client-secret-not-real";

        var masked = Masker(clientSecret).Mask(
            $"failed for owner@example.com using rbj_aaaaaaaaaaaa and {clientSecret} "
            + "with Authorization: Bearer placeholder-bearer-not-real and Password=placeholder-db-password");

        foreach (var secret in new[]
        {
            "owner@example.com", "rbj_", clientSecret, "placeholder-bearer-not-real", "placeholder-db-password",
        })
        {
            Assert.DoesNotContain(secret, masked, StringComparison.Ordinal);
        }
    }
}
