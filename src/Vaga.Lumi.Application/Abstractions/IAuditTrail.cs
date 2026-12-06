using Vaga.Lumi.Domain.Auditing;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Records sensitive actions against the current user.
/// </summary>
/// <remarks>
/// Write-only on purpose, like <see cref="IProviderCredentialStore"/>: nothing in the application
/// needs to read the trail yet, and an interface that cannot express "read the trail" cannot grow a
/// route that exposes one user's history to another.
/// </remarks>
public interface IAuditTrail
{
    /// <summary>
    /// Stages a record that an action happened, stamped with the caller's address and the current
    /// time. It is written when the caller commits its own work, not before.
    /// </summary>
    /// <remarks>
    /// Deliberately not a save of its own. The record and the change it describes belong in one
    /// transaction: a trail written separately can keep an entry for a change that was rolled back,
    /// or lose one for a change that succeeded, and either turns the trail into something you have
    /// to corroborate rather than something you can rely on.
    /// </remarks>
    /// <param name="action">What happened.</param>
    /// <param name="targetId">
    /// What it was about, when that is not the user. Never a secret or anything derived from one.
    /// </param>
    public void Record(AuditAction action, string? targetId);
}
