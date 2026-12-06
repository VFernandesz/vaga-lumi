using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vaga.Lumi.Api.Authentication;

/// <summary>
/// One entry of GitHub's <c>/user/emails</c> response.
/// </summary>
/// <remarks>
/// A deliberate DTO rather than reading the raw <see cref="JsonElement"/> at the call site, per the
/// explicit-DTO rule: the two fields that decide whether somebody gets in are named here, so a
/// typo in a property name is a compile error instead of a silent <c>false</c>.
/// </remarks>
internal sealed class GitHubEmail
{
    [JsonPropertyName("email")]
    public string? Email { get; set; }

    /// <summary>
    /// Whether GitHub has confirmed the person controls this address.
    /// </summary>
    /// <remarks>
    /// The single most important field in the login flow. Anyone can *add* any address to a GitHub
    /// account; only the person who receives the mail can verify it. Matching the allow-list against
    /// an unverified address would let a stranger claim the owner's e-mail and sign in as them.
    /// </remarks>
    [JsonPropertyName("verified")]
    public bool Verified { get; set; }

    [JsonPropertyName("primary")]
    public bool Primary { get; set; }
}

/// <summary>
/// Reads GitHub's e-mail list and picks the address to authenticate with.
/// </summary>
internal static class GitHubEmailSelector
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The first verified address that the allow-list accepts, preferring the primary one, or
    /// <see langword="null"/> when there is none.
    /// </summary>
    /// <remarks>
    /// Every verified address is considered, not only the primary one: the owner may well have the
    /// allow-listed address as a secondary. Unverified addresses are filtered out before the
    /// allow-list is consulted, so an unverified match can never be the reason somebody gets in.
    /// </remarks>
    public static string? SelectAllowed(string json, AuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var emails = Parse(json);

        if (emails.Count == 0)
        {
            return null;
        }

        return emails
            .Where(entry => entry.Verified && !string.IsNullOrWhiteSpace(entry.Email))
            .OrderByDescending(entry => entry.Primary)
            .Select(entry => entry.Email!)
            .FirstOrDefault(options.Allows);
    }

    private static List<GitHubEmail> Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<GitHubEmail>>(json, Options) ?? [];
        }
        catch (JsonException)
        {
            // Third-party response: malformed means nobody signs in, not an unhandled exception.
            return [];
        }
    }
}
