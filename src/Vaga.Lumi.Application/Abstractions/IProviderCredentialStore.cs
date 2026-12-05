using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// The outcome of trying to store a token.
/// </summary>
/// <param name="Status">What the provider said about the token.</param>
/// <param name="Stored">
/// Whether the credential was written. Only ever <see langword="true"/> for
/// <see cref="RebaseTokenStatus.Valid"/>.
/// </param>
public readonly record struct SaveCredentialResult(RebaseTokenStatus Status, bool Stored);

/// <summary>
/// Stores third-party tokens for the current user, encrypted at rest.
/// </summary>
/// <remarks>
/// There is no read method that returns plaintext to a caller outside the infrastructure layer, and
/// no method that returns the ciphertext either. That omission is the control: security rule 2 says
/// the token is write-only from the API's point of view, and an interface that cannot express
/// "give me the token" cannot be misused into doing so.
/// </remarks>
public interface IProviderCredentialStore
{
    /// <summary>
    /// Validates the token against the provider and, only if it works, encrypts and stores it.
    /// </summary>
    public Task<SaveCredentialResult> SaveRebaseTokenAsync(
        ProviderToken token,
        CancellationToken cancellationToken);

    /// <summary>
    /// Removes the current user's Rebase credential. Idempotent.
    /// </summary>
    /// <returns><see langword="true"/> when a credential existed and was removed.</returns>
    public Task<bool> RemoveRebaseTokenAsync(CancellationToken cancellationToken);

    /// <summary>
    /// When the stored credential was last proven to work, or <see langword="null"/> when there is
    /// none. This is what a screen can show instead of the token.
    /// </summary>
    public Task<DateTimeOffset?> GetRebaseTokenValidatedAtAsync(CancellationToken cancellationToken);
}
