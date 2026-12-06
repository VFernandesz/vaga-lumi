namespace Vaga.Lumi.Domain.Users;

/// <summary>
/// A server-side login session: what makes signing out take effect on the server.
/// </summary>
/// <remarks>
/// <para>
/// ASP.NET Core's cookie authentication is stateless by default — the cookie *is* the session, an
/// encrypted ticket the server does not record. Signing out only asks the browser to drop it, so a
/// cookie that was copied keeps working until it expires. Keeping the ticket here instead means the
/// cookie carries nothing but <see cref="Id"/>, and deleting this row ends the session for whoever
/// holds a copy.
/// </para>
/// <para>
/// This entity carries a <c>UserId</c> and deliberately does **not** implement
/// <c>IUserOwned</c>. It cannot: the session is read in order to discover who the caller is, so a
/// filter comparing against the current user would need the answer it is being asked to produce.
/// What stands in for the filter is <see cref="Id"/> — 256 bits of randomness, never derived from
/// the user — so the only way to reach a row is to already hold the session key.
/// </para>
/// </remarks>
public sealed class UserSession
{
    /// <summary>
    /// Base64url of 32 random bytes is 43 characters. The column has room to spare so the format can
    /// change without a migration.
    /// </summary>
    public const int IdMaxLength = 64;

    /// <summary>
    /// The protected ticket is a Data Protection payload wrapping the serialized claims. It grows
    /// with the number of claims; this project stores few, so the bound is generous rather than tight.
    /// </summary>
    public const int ProtectedTicketMaxLength = 8192;

    private UserSession()
    {
        Id = null!;
        ProtectedTicket = null!;
    }

    /// <summary>
    /// The session key, which is also what the cookie carries. Unguessable by construction.
    /// </summary>
    public string Id { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>
    /// The authentication ticket, encrypted. It holds the e-mail among its claims, so storing it in
    /// the clear would put personal data in every database dump for no benefit: the key ring already
    /// exists for the provider tokens.
    /// </summary>
    public string ProtectedTicket { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset LastSeenAt { get; private set; }

    /// <summary>
    /// When this session stops being accepted. Enforced on every read, not only by the cleanup job:
    /// a job that fails to run must not leave expired sessions working.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; private set; }

    public static UserSession Start(
        string id,
        Guid userId,
        string protectedTicket,
        DateTimeOffset startedAt,
        DateTimeOffset expiresAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedTicket);

        if (id.Length > IdMaxLength)
        {
            throw new ArgumentException(
                $"A session id cannot exceed {IdMaxLength} characters.",
                nameof(id));
        }

        if (protectedTicket.Length > ProtectedTicketMaxLength)
        {
            throw new ArgumentException(
                $"A protected ticket cannot exceed {ProtectedTicketMaxLength} characters.",
                nameof(protectedTicket));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A session needs an owner.", nameof(userId));
        }

        if (expiresAt <= startedAt)
        {
            throw new ArgumentException(
                "A session cannot expire before it starts.",
                nameof(expiresAt));
        }

        return new UserSession
        {
            Id = id,
            UserId = userId,
            ProtectedTicket = protectedTicket,
            CreatedAt = startedAt,
            LastSeenAt = startedAt,
            ExpiresAt = expiresAt,
        };
    }

    /// <summary>
    /// Replaces the ticket and pushes the expiry out, which is what a sliding expiration does.
    /// </summary>
    public void Renew(string protectedTicket, DateTimeOffset seenAt, DateTimeOffset expiresAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedTicket);

        if (protectedTicket.Length > ProtectedTicketMaxLength)
        {
            throw new ArgumentException(
                $"A protected ticket cannot exceed {ProtectedTicketMaxLength} characters.",
                nameof(protectedTicket));
        }

        if (expiresAt <= seenAt)
        {
            throw new ArgumentException(
                "A session cannot expire before it is renewed.",
                nameof(expiresAt));
        }

        ProtectedTicket = protectedTicket;
        LastSeenAt = seenAt;
        ExpiresAt = expiresAt;
    }

    public bool HasExpiredAt(DateTimeOffset moment) => moment >= ExpiresAt;
}
