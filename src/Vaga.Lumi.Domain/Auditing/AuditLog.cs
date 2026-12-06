namespace Vaga.Lumi.Domain.Auditing;

/// <summary>
/// The sensitive actions worth a permanent record.
/// </summary>
/// <remarks>
/// A closed set rather than a free string. An audit trail whose action names are typed at each call
/// site drifts into near-duplicates — "token.saved", "TokenSaved", "save_token" — and a trail you
/// cannot filter reliably is a trail nobody reads. The numbers are explicit because they are stored.
/// </remarks>
public enum AuditAction
{
    /// <summary>A Rebase token was stored for the first time or replaced.</summary>
    RebaseTokenSaved = 1,

    /// <summary>A stored Rebase token was removed.</summary>
    RebaseTokenRemoved = 2,
}

/// <summary>
/// One recorded action, belonging to the user who performed it.
/// </summary>
/// <remarks>
/// Append-only by construction: there is no method that changes a row once written, because an
/// audit trail that can be edited answers a different question than the one it is kept for. It is
/// a personal entity like any other, so the global query filter applies and one user's trail is
/// unreachable from another's session.
/// </remarks>
public sealed class AuditLog : IUserOwned
{
    private AuditLog()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
    }

    private AuditLog(
        Guid id,
        Guid userId,
        AuditAction action,
        string? targetId,
        string? ipAddress,
        DateTimeOffset at)
    {
        Id = id;
        UserId = userId;
        Action = action;
        TargetId = targetId;
        IpAddress = ipAddress;
        At = at;
    }

    /// <summary>
    /// Long enough for an IPv6 address with a scope id, and no longer. The column is bounded for
    /// the same reason every other one is: a value arriving from a request header must not be able
    /// to decide how much is written.
    /// </summary>
    public const int IpAddressMaxLength = 64;

    public const int TargetIdMaxLength = 128;

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public AuditAction Action { get; private set; }

    /// <summary>
    /// What the action was about, when that is not the user: here, the provider whose credential
    /// changed. Never the credential's value, and never anything derived from it.
    /// </summary>
    public string? TargetId { get; private set; }

    /// <summary>
    /// Where the request came from, or <see langword="null"/> when it could not be determined.
    /// </summary>
    /// <remarks>
    /// Personal data, kept deliberately: "a token was replaced and I do not recognise where from"
    /// is the whole point of the record. It is stored, never logged — security rule 10 keeps it out
    /// of the log stream, where it would spread beyond the one table that is meant to hold it.
    /// </remarks>
    public string? IpAddress { get; private set; }

    public DateTimeOffset At { get; private set; }

    public static AuditLog Record(
        Guid userId,
        AuditAction action,
        string? targetId,
        string? ipAddress,
        DateTimeOffset at)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("An audit entry must belong to a user.", nameof(userId));
        }

        if (!Enum.IsDefined(action))
        {
            throw new ArgumentOutOfRangeException(
                nameof(action),
                "An audit entry must name a known action.");
        }

        return new AuditLog(
            Guid.CreateVersion7(),
            userId,
            action,
            Clamp(targetId, TargetIdMaxLength),
            Clamp(ipAddress, IpAddressMaxLength),
            at);
    }

    /// <summary>
    /// Truncates rather than throws. These two values are incidental to the action: refusing to
    /// record that a token was replaced because the address was unusually long would lose the part
    /// that matters to protect the part that does not.
    /// </summary>
    private static string? Clamp(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();

        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
