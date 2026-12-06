namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Finds or creates the local account behind an external login.
/// </summary>
public interface IUserAccountStore
{
    /// <summary>
    /// Returns the local user id for a verified e-mail address, creating the account on first login.
    /// </summary>
    /// <remarks>
    /// Keyed on the e-mail, not on the provider's account id, because the allow-list is a list of
    /// e-mail addresses: if the account were keyed on the provider id, the same person signing in
    /// from a second GitHub account would become a second user with a second set of data. The
    /// caller must have established that the address is verified — this is not the place that
    /// decides whether to trust it.
    /// </remarks>
    public Task<Guid> EnsureAsync(
        string verifiedEmail,
        string externalLoginId,
        CancellationToken cancellationToken);
}
