namespace Vaga.Lumi.Domain.Credentials;

/// <summary>
/// A third-party token in plaintext, wrapped so that logging it is hard by construction.
/// </summary>
/// <remarks>
/// Security rule 10 asks for masking in the logger. This is the other half: a type whose
/// <see cref="ToString"/> is already masked, so interpolating it into a message, or handing it to a
/// structured logger as <c>{Token}</c>, yields <c>***</c> rather than the secret. Reading the real
/// value takes an explicit <see cref="Reveal"/> call, which shows up in a diff and in review.
/// </remarks>
public sealed class ProviderToken : IEquatable<ProviderToken>
{
    /// <summary>
    /// Generous upper bound on an accepted token, so a pasted file cannot become a prompt or a
    /// database write. The real tokens are far shorter.
    /// </summary>
    public const int MaxLength = 512;

    private readonly string _value;

    private ProviderToken(string value) => _value = value;

    public static ProviderToken Create(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        var trimmed = value.Trim();

        if (trimmed.Length > MaxLength)
        {
            // The length is safe to state; the value is not.
            throw new ArgumentException(
                $"A token cannot exceed {MaxLength} characters.",
                nameof(value));
        }

        return new ProviderToken(trimmed);
    }

    /// <summary>
    /// Returns the plaintext. Call this only where the secret is genuinely needed: sending it to the
    /// provider, or handing it to the encryptor.
    /// </summary>
    public string Reveal() => _value;

    /// <summary>
    /// Masked on purpose. See the remarks on the type.
    /// </summary>
    public override string ToString() => "***";

    public bool Equals(ProviderToken? other) =>
        other is not null && string.Equals(_value, other._value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ProviderToken);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_value);
}
