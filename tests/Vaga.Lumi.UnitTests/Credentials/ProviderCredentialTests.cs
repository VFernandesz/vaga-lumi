using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.UnitTests.Credentials;

public sealed class ProviderCredentialTests
{
    private static readonly DateTimeOffset ValidatedAt = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private const string KeyVersion = "Vaga.Lumi.ProviderCredential.Rebase.v1";

    private static ProviderCredential Issue(Guid? userId = null, string ciphertext = "cipher") =>
        ProviderCredential.Issue(
            userId ?? Guid.CreateVersion7(),
            CredentialProvider.Rebase,
            ciphertext,
            KeyVersion,
            ValidatedAt);

    /// <summary>
    /// An owner-less credential would sit outside the global filter's reach, so it is rejected at
    /// construction rather than caught later by the write guard.
    /// </summary>
    [Fact]
    public void Issue_Rejects_AnEmptyUserId()
    {
        var exception = Assert.Throws<ArgumentException>(() => Issue(Guid.Empty));

        Assert.Equal("userId", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Issue_Rejects_EmptyCiphertext(string ciphertext)
    {
        Assert.Throws<ArgumentException>(() => Issue(ciphertext: ciphertext));
    }

    [Fact]
    public void Issue_Rejects_CiphertextOverTheStorageLimit()
    {
        var tooLong = new string('x', ProviderCredential.TokenCiphertextMaxLength + 1);

        var exception = Assert.Throws<ArgumentException>(() => Issue(ciphertext: tooLong));

        Assert.Equal("tokenCiphertext", exception.ParamName);
    }

    [Fact]
    public void Issue_Rejects_AnEmptyKeyVersion()
    {
        var exception = Assert.Throws<ArgumentException>(() => ProviderCredential.Issue(
            Guid.CreateVersion7(),
            CredentialProvider.Rebase,
            "cipher",
            "  ",
            ValidatedAt));

        Assert.Equal("keyVersion", exception.ParamName);
    }

    [Fact]
    public void Issue_KeepsWhatItWasGiven()
    {
        var userId = Guid.CreateVersion7();

        var credential = Issue(userId);

        Assert.Equal(userId, credential.UserId);
        Assert.Equal(CredentialProvider.Rebase, credential.Provider);
        Assert.Equal("cipher", credential.TokenCiphertext);
        Assert.Equal(KeyVersion, credential.KeyVersion);
        Assert.Equal(ValidatedAt, credential.LastValidatedAt);
        Assert.Equal(7, credential.Id.Version);
    }

    [Fact]
    public void Rotate_ReplacesTheCiphertextAndStampsTheValidation()
    {
        var credential = Issue();
        var later = ValidatedAt.AddDays(30);

        credential.Rotate("new-cipher", "Vaga.Lumi.ProviderCredential.Rebase.v2", later);

        Assert.Equal("new-cipher", credential.TokenCiphertext);
        Assert.Equal("Vaga.Lumi.ProviderCredential.Rebase.v2", credential.KeyVersion);
        Assert.Equal(later, credential.LastValidatedAt);
    }

    /// <summary>
    /// Rotation must never move a credential between users: that is the one field the write guard
    /// relies on being immutable.
    /// </summary>
    [Fact]
    public void Rotate_DoesNotChangeTheOwner()
    {
        var userId = Guid.CreateVersion7();
        var credential = Issue(userId);

        credential.Rotate("new-cipher", KeyVersion, ValidatedAt);

        Assert.Equal(userId, credential.UserId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Rotate_Rejects_EmptyCiphertext(string ciphertext)
    {
        var credential = Issue();

        Assert.Throws<ArgumentException>(
            () => credential.Rotate(ciphertext, KeyVersion, ValidatedAt));
    }
}
