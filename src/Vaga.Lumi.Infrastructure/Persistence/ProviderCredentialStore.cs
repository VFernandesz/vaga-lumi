using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Auditing;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Infrastructure.Security;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Stores provider tokens for the current user, validated and encrypted.
/// </summary>
/// <remarks>
/// The order inside <see cref="SaveRebaseTokenAsync"/> is the design: the token is proven against
/// the provider before it is encrypted, and encrypted before it reaches the database. A token that
/// does not work never becomes a row, so a stored credential always means "this worked at
/// <see cref="ProviderCredential.LastValidatedAt"/>".
/// </remarks>
internal sealed class ProviderCredentialStore : IProviderCredentialStore
{
    private readonly AppDbContext _context;
    private readonly IRebaseTokenProbe _probe;
    private readonly ProviderCredentialProtector _protector;
    private readonly IAuditTrail _audit;
    private readonly TimeProvider _timeProvider;

    public ProviderCredentialStore(
        AppDbContext context,
        IRebaseTokenProbe probe,
        ProviderCredentialProtector protector,
        IAuditTrail audit,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _probe = probe;
        _protector = protector;
        _audit = audit;
        _timeProvider = timeProvider;
    }

    public async Task<SaveCredentialResult> SaveRebaseTokenAsync(
        ProviderToken token,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);

        // Checked before the probe, not after: there is no reason to spend one of the account's 60
        // calls a minute on a token that could not be stored anyway.
        var owner = CurrentOwner();

        var status = await _probe.ProbeAsync(token, cancellationToken).ConfigureAwait(false);

        if (status is not RebaseTokenStatus.Valid)
        {
            return new SaveCredentialResult(status, Stored: false);
        }

        var ciphertext = _protector.Protect(CredentialProvider.Rebase, token);
        var validatedAt = _timeProvider.GetUtcNow();

        // The global query filter restricts this to the current user, and a unique index covers
        // (UserId, Provider), so there is at most one row to find.
        var existing = await _context.ProviderCredentials
            .SingleOrDefaultAsync(
                credential => credential.Provider == CredentialProvider.Rebase,
                cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            _context.ProviderCredentials.Add(ProviderCredential.Issue(
                owner,
                CredentialProvider.Rebase,
                ciphertext,
                ProviderCredentialProtector.SchemeVersion,
                validatedAt));
        }
        else
        {
            existing.Rotate(ciphertext, ProviderCredentialProtector.SchemeVersion, validatedAt);
        }

        // Recorded here rather than by the endpoint, and staged rather than saved, so that the
        // credential and the record of it changing are one write. An endpoint can forget to audit;
        // a store that cannot store without auditing cannot.
        _audit.Record(AuditAction.RebaseTokenSaved, nameof(CredentialProvider.Rebase));

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new SaveCredentialResult(status, Stored: true);
    }

    public async Task<bool> RemoveRebaseTokenAsync(CancellationToken cancellationToken)
    {
        _ = CurrentOwner();

        var existing = await _context.ProviderCredentials
            .SingleOrDefaultAsync(
                credential => credential.Provider == CredentialProvider.Rebase,
                cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            return false;
        }

        _context.ProviderCredentials.Remove(existing);

        // Only on a real removal. The method is idempotent, and recording a deletion that did not
        // happen would make the trail describe a token the user never had.
        _audit.Record(AuditAction.RebaseTokenRemoved, nameof(CredentialProvider.Rebase));

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return true;
    }

    public async Task<DateTimeOffset?> GetRebaseTokenValidatedAtAsync(
        CancellationToken cancellationToken)
    {
        _ = CurrentOwner();

        // Projects the one column a screen can show. The ciphertext is not selected, so it does not
        // travel out of the database for a call that only needs to answer "is a token set?".
        var timestamps = await _context.ProviderCredentials
            .Where(credential => credential.Provider == CredentialProvider.Rebase)
            .Select(credential => credential.LastValidatedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return timestamps.Count == 0 ? null : timestamps[0];
    }

    /// <summary>
    /// The user every operation here is scoped to.
    /// </summary>
    /// <remarks>
    /// Taken from the context rather than from <c>ICurrentUser</c> directly, so that this and the
    /// global query filter cannot disagree about who the caller is.
    /// </remarks>
    private Guid CurrentOwner() =>
        _context.CurrentUserId
        ?? throw new InvalidOperationException(
            "Provider credentials cannot be read or written without an authenticated user.");
}
