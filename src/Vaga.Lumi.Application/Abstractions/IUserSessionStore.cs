namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Server-side storage for login sessions.
/// </summary>
/// <remarks>
/// <para>
/// The session payload crosses this boundary as opaque bytes. That is deliberate: the ASP.NET Core
/// authentication ticket is a web-framework concept, and serializing it belongs to the host that
/// owns the cookie, not to the layer that owns the table. Keeping the framework out of here also
/// keeps it out of the persistence layer, so nothing in there can reach for an
/// <c>HttpContext</c>.
/// </para>
/// <para>
/// There is no "find the sessions of user X" read. Revoking is expressed as
/// <see cref="RemoveAllForUserAsync"/>, which deletes without returning anything, so no caller can
/// enumerate another user's sessions through this interface.
/// </para>
/// </remarks>
public interface IUserSessionStore
{
    /// <summary>
    /// Starts a session and returns its key. The key is generated here, not supplied, so a caller
    /// cannot choose a predictable one.
    /// </summary>
    public Task<string> CreateAsync(
        Guid userId,
        byte[] payload,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// The session payload, or <see langword="null"/> when there is no usable session for this key —
    /// unknown, expired, or unreadable. The three are indistinguishable to the caller on purpose.
    /// </summary>
    public Task<byte[]?> FindAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the payload and pushes the expiry out. Does nothing when the session is gone, so a
    /// renewal cannot resurrect one that was signed out.
    /// </summary>
    public Task RenewAsync(
        string key,
        byte[] payload,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Ends one session. Idempotent.
    /// </summary>
    public Task RemoveAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// Ends every session a user holds, on every device.
    /// </summary>
    public Task RemoveAllForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes rows that have already expired, and reports how many. Housekeeping only — expiry is
    /// enforced on read, so this running late never extends a session.
    /// </summary>
    public Task<int> RemoveExpiredAsync(CancellationToken cancellationToken);
}
