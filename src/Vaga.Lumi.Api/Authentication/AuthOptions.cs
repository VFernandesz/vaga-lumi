using Vaga.Lumi.Domain.Users;

namespace Vaga.Lumi.Api.Authentication;

/// <summary>
/// Settings for login.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>
    /// The GitHub OAuth app's client id. Not a secret, but configuration all the same.
    /// </summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// The GitHub OAuth app's client secret. Comes from the environment or user-secrets, never from
    /// the repository, and is never logged.
    /// </summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// Who may sign in. An empty list lets nobody in, which is the right default for a single-tenant
    /// deployment: a misconfigured allow-list must not mean "everyone with a GitHub account".
    /// </summary>
    public string[] AllowedEmails { get; set; } = [];

    /// <summary>
    /// How long a session lasts without activity. Short, because it slides: every request inside the
    /// window pushes it out.
    /// </summary>
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromHours(8);

    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && SessionLifetime >= TimeSpan.FromMinutes(5)
        && SessionLifetime <= TimeSpan.FromDays(30);

    /// <summary>
    /// Whether an address is on the allow-list.
    /// </summary>
    /// <remarks>
    /// Both sides go through <see cref="User.NormaliseEmail"/>, so a configured
    /// <c>Person@Example.com</c> matches a GitHub account spelling it
    /// <c>person@example.com</c>. Without that, the allow-list would appear to work and then fail
    /// on a capital letter.
    /// </remarks>
    public bool Allows(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        var normalised = User.NormaliseEmail(email);

        return AllowedEmails.Any(allowed =>
            !string.IsNullOrWhiteSpace(allowed)
            && string.Equals(User.NormaliseEmail(allowed), normalised, StringComparison.Ordinal));
    }
}
