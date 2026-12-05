namespace Vaga.Lumi.Domain.Users;

/// <summary>
/// A person allowed to use this instance.
/// </summary>
/// <remarks>
/// Identity comes from the external login provider, so there is no password here to leak. The
/// verified e-mail is the identity this project keys on, not the provider's user id: that keeps
/// adding or swapping a provider a configuration change rather than a data migration.
/// </remarks>
public sealed class User
{
    private User()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
        Email = null!;
        ExternalLoginId = null!;
    }

    private User(Guid id, string email, string externalLoginId, DateTimeOffset createdAt)
    {
        Id = id;
        Email = email;
        ExternalLoginId = externalLoginId;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    /// <summary>
    /// The verified primary e-mail from the login provider, normalised to lower case. Unique.
    /// </summary>
    public string Email { get; private set; }

    /// <summary>
    /// The provider's stable identifier for the account, kept so a renamed account still resolves.
    /// </summary>
    public string ExternalLoginId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Registers a user that the login provider has already authenticated and whose e-mail the
    /// caller has already checked against the allow-list.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When the e-mail or the external login id is missing, or the e-mail exceeds
    /// <see cref="EmailMaxLength"/>.
    /// </exception>
    public static User Register(string email, string externalLoginId, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(externalLoginId);

        var normalised = NormaliseEmail(email);

        if (normalised.Length > EmailMaxLength)
        {
            throw new ArgumentException(
                $"An e-mail address cannot exceed {EmailMaxLength} characters.",
                nameof(email));
        }

        if (externalLoginId.Length > ExternalLoginIdMaxLength)
        {
            throw new ArgumentException(
                $"An external login id cannot exceed {ExternalLoginIdMaxLength} characters.",
                nameof(externalLoginId));
        }

        return new User(Guid.CreateVersion7(), normalised, externalLoginId.Trim(), createdAt);
    }

    /// <summary>
    /// The RFC 5321 maximum for a forward path, used as the storage limit.
    /// </summary>
    public const int EmailMaxLength = 254;

    public const int ExternalLoginIdMaxLength = 128;

    /// <summary>
    /// Lower-cases with the invariant culture: the solution runs with InvariantGlobalization, and
    /// a culture-sensitive comparison here would make the uniqueness rule depend on the host.
    /// </summary>
    public static string NormaliseEmail(string email)
    {
        ArgumentNullException.ThrowIfNull(email);

        return email.Trim().ToLowerInvariant();
    }
}
