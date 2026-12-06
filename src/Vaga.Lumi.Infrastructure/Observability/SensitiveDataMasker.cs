using System.Text.RegularExpressions;

namespace Vaga.Lumi.Infrastructure.Observability;

/// <summary>
/// Replaces sensitive values in text on its way out to a log sink.
/// </summary>
/// <remarks>
/// <para>
/// Two kinds of rule, and the difference matters. <em>Literals</em> are values this instance knows
/// are secret because it was told at start-up — the OAuth client secret, the database password.
/// Those are matched exactly, which is the only way to catch a secret with no recognisable shape:
/// a hex client secret looks like any other hex string. <em>Patterns</em> catch the shapes that are
/// recognisable — an e-mail, a bearer token, a Rebase token, a session cookie — including ones that
/// arrive from somewhere nobody anticipated, such as the text of an exception.
/// </para>
/// <para>
/// What this is not: a guarantee. A secret that is neither registered nor shaped like one of the
/// patterns passes through. Masking is the second line; the first is not logging the value at all,
/// which is why <c>ProviderToken.ToString</c> returns the redacted marker, why the destructuring
/// policy refuses whole objects, and why the request log is an inclusion list.
/// </para>
/// </remarks>
public sealed partial class SensitiveDataMasker
{
    /// <summary>What a masked value is replaced with.</summary>
    public const string Redacted = "***";

    /// <summary>
    /// Shorter values are ignored when registered as literals. A one or two character "secret"
    /// would match everywhere and redact the log into uselessness, which is a worse outcome than
    /// the one being prevented.
    /// </summary>
    private const int MinimumLiteralLength = 8;

    private readonly string[] _literals;

    public SensitiveDataMasker(IEnumerable<string?> literalSecrets)
    {
        ArgumentNullException.ThrowIfNull(literalSecrets);

        _literals = literalSecrets
            .Where(secret => !string.IsNullOrWhiteSpace(secret))
            .Select(secret => secret!.Trim())
            .Where(secret => secret.Length >= MinimumLiteralLength)
            .Distinct(StringComparer.Ordinal)
            // Longest first, so a secret that contains another is replaced whole rather than
            // leaving the remainder of it in the log.
            .OrderByDescending(secret => secret.Length)
            .ToArray();
    }

    public string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var masked = text;

        foreach (var literal in _literals)
        {
            masked = masked.Replace(literal, Redacted, StringComparison.Ordinal);
        }

        masked = EmailPattern().Replace(masked, Redacted);
        masked = BearerPattern().Replace(masked, $"Bearer {Redacted}");
        masked = RebaseTokenPattern().Replace(masked, Redacted);
        masked = ProtectedPayloadPattern().Replace(masked, Redacted);
        masked = CookiePattern().Replace(masked, $"$1={Redacted}");
        masked = ConnectionPasswordPattern().Replace(masked, $"$1={Redacted}");

        return masked;
    }

    /// <summary>
    /// Deliberately broad. An address is personal data wherever it turns up, and the cost of
    /// redacting something that merely looks like one is a log line that is slightly less useful.
    /// </summary>
    [GeneratedRegex(
        @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
        RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();

    /// <summary>
    /// The scheme is kept and the credential is not: "Bearer ***" still says an authenticated call
    /// was made, which is the part worth having.
    /// </summary>
    [GeneratedRegex(
        @"\bBearer\s+[A-Za-z0-9._~+/=\-]+",
        RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 200)]
    private static partial Regex BearerPattern();

    /// <summary>Rebase personal tokens, which carry a fixed prefix.</summary>
    [GeneratedRegex(
        @"\brbj_[A-Za-z0-9_\-]+",
        RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 200)]
    private static partial Regex RebaseTokenPattern();

    /// <summary>
    /// ASP.NET Data Protection payloads, which all begin the same way. These are ciphertext, but a
    /// session ticket is still a session: pasted into a cookie it is as good as the original.
    /// </summary>
    [GeneratedRegex(
        @"\bCfDJ8[A-Za-z0-9_\-]{16,}={0,2}",
        RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 200)]
    private static partial Regex ProtectedPayloadPattern();

    /// <summary>This application's own cookies, by name, wherever a cookie header is rendered.</summary>
    [GeneratedRegex(
        @"(vagalumi\.(?:session|antiforgery))=[^;,\s""]+",
        RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 200)]
    private static partial Regex CookiePattern();

    /// <summary>
    /// The password out of a connection string, wherever one is rendered.
    /// </summary>
    /// <remarks>
    /// This rule was written on the assumption that Npgsql puts connection details into its own
    /// exception messages. Checked against a real failure, it does not: an unreachable host
    /// produces a message naming the host and nothing else. The rule stays anyway, because the
    /// likelier route is more ordinary — a connection string quoted in a configuration error, a
    /// start-up message, something written by hand. The value is registered as a literal too, so
    /// the password is redacted even when it appears without the string around it.
    /// </remarks>
    [GeneratedRegex(
        @"(?i)\b(password|pwd)\s*=\s*[^;,\s""]+",
        RegexOptions.None,
        matchTimeoutMilliseconds: 200)]
    private static partial Regex ConnectionPasswordPattern();
}
