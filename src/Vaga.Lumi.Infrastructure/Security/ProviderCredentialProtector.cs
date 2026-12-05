using Microsoft.AspNetCore.DataProtection;
using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Infrastructure.Security;

/// <summary>
/// Encrypts and decrypts third-party tokens with ASP.NET Data Protection.
/// </summary>
/// <remarks>
/// <para>
/// Each provider gets its own purpose string, so a ciphertext written for one provider cannot be
/// decrypted as another's: Data Protection derives the key from the purpose, and a mismatch throws
/// rather than returning the wrong plaintext.
/// </para>
/// <para>
/// The key id travels inside the payload, so rotating the key ring does not strand rows written
/// before the rotation. What the <c>v1</c> suffix versions is this scheme — the purpose string and
/// the fact that the payload is a Data Protection blob. Changing either means a <c>v2</c> purpose
/// and a migration path, which is why <see cref="ProviderCredential.KeyVersion"/> records the
/// scheme that produced each row.
/// </para>
/// </remarks>
internal sealed class ProviderCredentialProtector
{
    /// <summary>
    /// Written into <see cref="ProviderCredential.KeyVersion"/>. Identifies the scheme, not the
    /// Data Protection key — that one rides in the payload and rotates on its own.
    /// </summary>
    public const string SchemeVersion = "dp.v1";

    private const string PurposePrefix = "Vaga.Lumi.ProviderCredential";

    private readonly IDataProtectionProvider _provider;

    public ProviderCredentialProtector(IDataProtectionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
    }

    public string Protect(CredentialProvider provider, ProviderToken token)
    {
        ArgumentNullException.ThrowIfNull(token);

        return ProtectorFor(provider).Protect(token.Reveal());
    }

    /// <summary>
    /// Returns the plaintext token, or <see langword="null"/> when the payload cannot be decrypted —
    /// a revoked key, a tampered row, or a ciphertext written for a different purpose.
    /// </summary>
    /// <remarks>
    /// Failure is a return value rather than an exception because the caller's reaction is the same
    /// as for a missing credential: ask the user for the token again. The exception carries no
    /// detail worth surfacing and some worth not logging.
    /// </remarks>
    public string? Unprotect(CredentialProvider provider, string ciphertext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ciphertext);

        try
        {
            return ProtectorFor(provider).Unprotect(ciphertext);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    private IDataProtector ProtectorFor(CredentialProvider provider) =>
        _provider.CreateProtector($"{PurposePrefix}.{provider}.{SchemeVersion}");
}
