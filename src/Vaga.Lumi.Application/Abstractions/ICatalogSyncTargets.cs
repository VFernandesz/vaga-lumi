namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Whose credentials a sync round can use.
/// </summary>
/// <remarks>
/// <para>
/// The one read in the application that is not scoped to a single user, and deliberately narrow
/// because of it. A background round has no signed-in user: before it can scope anything by
/// <c>UserId</c> it has to find out which ids exist, and that question cannot be asked from inside
/// a per-user scope.
/// </para>
/// <para>
/// So the port returns ids and nothing else. No e-mail, no ciphertext, no row — just enough to open
/// a scope per user and let the global query filter take over from there.
/// </para>
/// </remarks>
public interface ICatalogSyncTargets
{
    /// <summary>
    /// The users with a stored Rebase credential, in a stable order.
    /// </summary>
    public Task<IReadOnlyList<Guid>> ListUserIdsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The users with a saved profile, in a stable order.
    /// </summary>
    /// <remarks>
    /// A different question from the one above and deliberately a second method rather than a
    /// parameter. Scoring and syncing have no reason to involve the same accounts: the round is
    /// paid for by whoever's token works, while the scores belong to everyone with a profile —
    /// including somebody who never stored a token and reads a catalogue a colleague's sync filled.
    /// </remarks>
    public Task<IReadOnlyList<Guid>> ListProfiledUserIdsAsync(CancellationToken cancellationToken);
}
