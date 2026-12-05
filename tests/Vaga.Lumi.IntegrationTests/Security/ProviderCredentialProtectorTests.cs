using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Infrastructure.Security;

namespace Vaga.Lumi.IntegrationTests.Security;

/// <summary>
/// Exercises the encryption of stored tokens against a real Data Protection key ring on disk.
/// </summary>
/// <remarks>
/// On disk rather than ephemeral, because the property that matters is that a token encrypted in
/// one process can be decrypted in the next one. An in-memory key ring passes a round-trip test
/// while failing the thing the round trip is standing in for.
/// </remarks>
public sealed class ProviderCredentialProtectorTests : IDisposable
{
    // Deliberately a run of one repeated character after the documented rbj_ prefix. A realistic
    // looking token here has real entropy, and the secret scanner that guards this public
    // repository cannot tell a convincing fixture from a leak — nor should it have to guess. This
    // shape keeps the scanner strict instead of teaching it to ignore a pattern.
    private const string Token = "rbj_aaaaaaaaaaaaaaaa";

    private readonly DirectoryInfo _keys;

    public ProviderCredentialProtectorTests() =>
        _keys = Directory.CreateDirectory(Path.Join(
            Path.GetTempPath(),
            "vaga-lumi-tests",
            Guid.NewGuid().ToString("n")));

    public void Dispose() => _keys.Delete(recursive: true);

    [Fact]
    public void Protect_ThenUnprotect_ReturnsTheToken()
    {
        var protector = CreateProtector();

        var ciphertext = protector.Protect(CredentialProvider.Rebase, ProviderToken.Create(Token));

        Assert.Equal(Token, protector.Unprotect(CredentialProvider.Rebase, ciphertext));
    }

    /// <summary>
    /// The obvious assertion, and worth making: a round-trip test passes just as happily over an
    /// identity function, which would store the token in clear text.
    /// </summary>
    [Fact]
    public void Protect_DoesNotReturn_ThePlaintext()
    {
        var ciphertext = CreateProtector()
            .Protect(CredentialProvider.Rebase, ProviderToken.Create(Token));

        AssertDoesNotRevealTheToken(ciphertext, Token);
    }

    /// <summary>
    /// Two calls must not produce the same ciphertext. Equal ciphertexts would let anyone with read
    /// access to the table tell that two users pasted the same token, without decrypting anything.
    /// </summary>
    [Fact]
    public void Protect_Produces_ADifferentCiphertextEachTime()
    {
        var protector = CreateProtector();
        var token = ProviderToken.Create(Token);

        Assert.NotEqual(
            protector.Protect(CredentialProvider.Rebase, token),
            protector.Protect(CredentialProvider.Rebase, token));
    }

    /// <summary>
    /// The decisive test: a separate protector instance over the same key ring on disk decrypts what
    /// the first one wrote. That is what survives a container restart.
    /// </summary>
    [Fact]
    public void Unprotect_Reads_ACiphertextWrittenByAnotherInstance()
    {
        var ciphertext = CreateProtector()
            .Protect(CredentialProvider.Rebase, ProviderToken.Create(Token));

        Assert.Equal(Token, CreateProtector().Unprotect(CredentialProvider.Rebase, ciphertext));
    }

    /// <summary>
    /// A ciphertext written against a different key ring must not decrypt. This is what the
    /// <c>dpkeys</c> volume protects: a lost key ring means the rows are unreadable, which is the
    /// intended failure, not a silent fallback to something that still works.
    /// </summary>
    [Fact]
    public void Unprotect_Refuses_ACiphertextFromAnotherKeyRing()
    {
        var ciphertext = CreateProtector()
            .Protect(CredentialProvider.Rebase, ProviderToken.Create(Token));

        var otherRing = Directory.CreateDirectory(Path.Join(_keys.FullName, "other"));

        try
        {
            var stranger = new ProviderCredentialProtector(
                DataProtectionProvider.Create(otherRing));

            Assert.Null(stranger.Unprotect(CredentialProvider.Rebase, ciphertext));
        }
        finally
        {
            otherRing.Delete(recursive: true);
        }
    }

    [Fact]
    public void Unprotect_Refuses_ATamperedCiphertext()
    {
        var protector = CreateProtector();
        var ciphertext = protector.Protect(CredentialProvider.Rebase, ProviderToken.Create(Token));

        // Flip one character in the middle of the payload.
        var middle = ciphertext.Length / 2;
        var tampered = string.Concat(
            ciphertext.AsSpan(0, middle),
            ciphertext[middle] == 'A' ? "B" : "A",
            ciphertext.AsSpan(middle + 1));

        Assert.Null(protector.Unprotect(CredentialProvider.Rebase, tampered));
    }

    [Fact]
    public void Unprotect_Refuses_SomethingThatIsNotACiphertextAtAll()
    {
        Assert.Null(CreateProtector().Unprotect(CredentialProvider.Rebase, "not a payload"));
    }

    /// <summary>
    /// The purpose string includes the provider, so a payload stored for one provider cannot be
    /// read as another's. Data Protection derives the key from the purpose, so this is enforced by
    /// cryptography rather than by a check someone could forget.
    /// </summary>
    [Fact]
    public void TheCiphertext_IsBound_ToTheProviderItWasWrittenFor()
    {
        var protector = CreateProtector();
        var ciphertext = protector.Protect(CredentialProvider.Rebase, ProviderToken.Create(Token));

        // There is only one provider today, so the binding is asserted one level down, on the
        // purpose string itself: a different purpose over the same key ring must not decrypt.
        var differentPurpose = DataProtectionProvider
            .Create(_keys)
            .CreateProtector("Vaga.Lumi.ProviderCredential.SomethingElse.dp.v1");

        Assert.Throws<CryptographicException>(() => differentPurpose.Unprotect(ciphertext));
    }

    /// <summary>
    /// Asserts that a stored value does not give the token back by any trivial means.
    /// </summary>
    /// <remarks>
    /// "Does not contain the token" is too weak on its own: base64 of the token contains neither
    /// the token nor its <c>rbj_</c> prefix, so an implementation that encoded instead of
    /// encrypting would satisfy it while storing the secret in a form anyone can read. Mistaking
    /// encoding for encryption is common enough to be worth an assertion of its own.
    /// </remarks>
    internal static void AssertDoesNotRevealTheToken(string stored, string token)
    {
        Assert.NotEqual(token, stored);
        Assert.DoesNotContain(token, stored, StringComparison.Ordinal);
        Assert.DoesNotContain("rbj_", stored, StringComparison.Ordinal);

        if (Convert.TryFromBase64String(stored, new byte[stored.Length], out var written))
        {
            var decoded = Convert.FromBase64String(stored).AsSpan(0, written);
            Assert.DoesNotContain(
                token,
                System.Text.Encoding.UTF8.GetString(decoded),
                StringComparison.Ordinal);
        }
    }

    private ProviderCredentialProtector CreateProtector() =>
        new(DataProtectionProvider.Create(_keys));
}
