namespace Vaga.Lumi.Domain.Credentials;

/// <summary>
/// Which third party a <see cref="ProviderCredential"/> belongs to.
/// </summary>
public enum CredentialProvider
{
    Rebase = 1,
}

/// <summary>
/// A third-party token belonging to one user, held as ciphertext.
/// </summary>
/// <remarks>
/// The entity never sees the plaintext: the caller encrypts and hands over the ciphertext, which
/// keeps the key handling in Infrastructure and keeps the token out of the domain entirely. The API
/// has no route that returns this, by design — the credential is write-only from outside.
/// </remarks>
public sealed class ProviderCredential : IUserOwned
{
    private ProviderCredential()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
        TokenCiphertext = null!;
        KeyVersion = null!;
    }

    private ProviderCredential(
        Guid id,
        Guid userId,
        CredentialProvider provider,
        string tokenCiphertext,
        string keyVersion,
        DateTimeOffset lastValidatedAt)
    {
        Id = id;
        UserId = userId;
        Provider = provider;
        TokenCiphertext = tokenCiphertext;
        KeyVersion = keyVersion;
        LastValidatedAt = lastValidatedAt;
    }

    public const int TokenCiphertextMaxLength = 4096;

    public const int KeyVersionMaxLength = 128;

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public CredentialProvider Provider { get; private set; }

    /// <summary>
    /// The token, already encrypted. Never logged and never returned by the API.
    /// </summary>
    public string TokenCiphertext { get; private set; }

    /// <summary>
    /// Identifies the protector purpose that produced <see cref="TokenCiphertext"/>, so a future
    /// key rotation knows what still needs re-encrypting.
    /// </summary>
    public string KeyVersion { get; private set; }

    /// <summary>
    /// When the token was last proven to work against the provider.
    /// </summary>
    public DateTimeOffset LastValidatedAt { get; private set; }

    public static ProviderCredential Issue(
        Guid userId,
        CredentialProvider provider,
        string tokenCiphertext,
        string keyVersion,
        DateTimeOffset lastValidatedAt)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A credential must belong to a user.", nameof(userId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(tokenCiphertext);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyVersion);

        if (tokenCiphertext.Length > TokenCiphertextMaxLength)
        {
            throw new ArgumentException(
                $"Ciphertext cannot exceed {TokenCiphertextMaxLength} characters.",
                nameof(tokenCiphertext));
        }

        if (keyVersion.Length > KeyVersionMaxLength)
        {
            throw new ArgumentException(
                $"A key version cannot exceed {KeyVersionMaxLength} characters.",
                nameof(keyVersion));
        }

        return new ProviderCredential(
            Guid.CreateVersion7(),
            userId,
            provider,
            tokenCiphertext,
            keyVersion,
            lastValidatedAt);
    }

    /// <summary>
    /// Replaces the stored ciphertext after the new token has been validated.
    /// </summary>
    public void Rotate(string tokenCiphertext, string keyVersion, DateTimeOffset validatedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenCiphertext);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyVersion);

        TokenCiphertext = tokenCiphertext;
        KeyVersion = keyVersion;
        LastValidatedAt = validatedAt;
    }
}
