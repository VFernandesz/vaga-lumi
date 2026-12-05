using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.UnitTests.Credentials;

public sealed class ProviderTokenTests
{
    // Deliberately a run of one repeated character after the documented rbj_ prefix. A realistic
    // looking token here has real entropy, and the secret scanner that guards this public
    // repository cannot tell a convincing fixture from a leak — nor should it have to guess. This
    // shape keeps the scanner strict instead of teaching it to ignore a pattern.
    private const string Sample = "rbj_aaaaaaaaaaaaaaaa";

    [Fact]
    public void Create_KeepsTheValue_ForReveal()
    {
        var token = ProviderToken.Create(Sample);

        Assert.Equal(Sample, token.Reveal());
    }

    [Fact]
    public void Create_TrimsSurroundingWhitespace()
    {
        var token = ProviderToken.Create($"  {Sample}\n");

        Assert.Equal(Sample, token.Reveal());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_Rejects_AnEmptyToken(string value)
    {
        Assert.Throws<ArgumentException>(() => ProviderToken.Create(value));
    }

    [Fact]
    public void Create_Rejects_AValueOverTheLimit()
    {
        var tooLong = new string('x', ProviderToken.MaxLength + 1);

        var exception = Assert.Throws<ArgumentException>(() => ProviderToken.Create(tooLong));

        Assert.Equal("value", exception.ParamName);
    }

    /// <summary>
    /// The refusal must not quote the value it refused: an over-long token is still a secret, and a
    /// validation error is one of the things most likely to be logged.
    /// </summary>
    [Fact]
    public void Create_Rejects_AValueOverTheLimit_WithoutQuotingIt()
    {
        var tooLong = new string('x', ProviderToken.MaxLength + 1);

        var exception = Assert.Throws<ArgumentException>(() => ProviderToken.Create(tooLong));

        Assert.DoesNotContain(tooLong, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_Accepts_AValueExactlyAtTheLimit()
    {
        var atLimit = new string('x', ProviderToken.MaxLength);

        var token = ProviderToken.Create(atLimit);

        Assert.Equal(ProviderToken.MaxLength, token.Reveal().Length);
    }

    /// <summary>
    /// This is the point of the type. Interpolating the token into a string — which is what a log
    /// call, an exception message or a debugger watch does — must not yield the secret.
    /// </summary>
    [Fact]
    public void ToString_Masks_TheToken()
    {
        var token = ProviderToken.Create(Sample);

        Assert.Equal("***", token.ToString());
        Assert.DoesNotContain(Sample, $"token: {token}", StringComparison.Ordinal);
    }

    [Fact]
    public void Equality_ComparesTheUnderlyingValue()
    {
        Assert.Equal(ProviderToken.Create(Sample), ProviderToken.Create(Sample));
        Assert.NotEqual(ProviderToken.Create(Sample), ProviderToken.Create($"{Sample}0"));
    }

    /// <summary>
    /// Case matters: the API treats the token as opaque, so normalising it the way an e-mail is
    /// normalised would silently corrupt a valid token.
    /// </summary>
    [Fact]
    public void Equality_IsCaseSensitive()
    {
        Assert.NotEqual(ProviderToken.Create("rbj_ABC"), ProviderToken.Create("rbj_abc"));
    }
}
