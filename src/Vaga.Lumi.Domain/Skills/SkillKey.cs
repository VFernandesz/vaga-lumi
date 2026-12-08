using System.Diagnostics.CodeAnalysis;
using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Domain.Skills;

/// <summary>
/// The canonical identity of a skill: what two spellings of the same thing have in common.
/// </summary>
/// <remarks>
/// <para>
/// A type rather than a <see cref="string"/> on purpose. A job's skills arrive from the provider as
/// free text (<see cref="Job.Skills"/>) and a profile's arrive typed by hand, so the one bug this
/// whole feature exists to prevent is comparing a raw spelling with a canonical one and concluding
/// the skill is missing. Where the parameter is a <see cref="SkillKey"/>, that mistake does not
/// compile.
/// </para>
/// <para>
/// The value is opaque and is not a display name: <c>dotnet</c> is the key whose display name is
/// <c>.NET</c>. Keys are chosen to be readable in a URL, because the plan puts them in one
/// (<c>?skill=dotnet</c>), and they are stable — renaming one is a data migration, not an edit.
/// </para>
/// </remarks>
public sealed record SkillKey
{
    /// <summary>
    /// Borrowed from the catalogue rather than declared again, so a skill the provider can send is
    /// never one this type has to refuse. Folding only ever shortens a value, so a name that fits
    /// here produces a key that fits too.
    /// </summary>
    public const int MaxLength = Job.SkillMaxLength;

    private SkillKey(string value) => Value = value;

    /// <summary>The canonical form. Lower case, unaccented, with internal whitespace collapsed.</summary>
    public string Value { get; }

    /// <summary>
    /// Reads a skill as a person spelled it.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When the name is blank, longer than <see cref="MaxLength"/>, or folds away to nothing — which
    /// a name made only of combining marks does.
    /// </exception>
    public static SkillKey From(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var trimmed = name.Trim();

        if (trimmed.Length > MaxLength)
        {
            throw new ArgumentException(
                $"A skill cannot exceed {MaxLength} characters.",
                nameof(name));
        }

        return TryFrom(name, out var key)
            ? key
            : throw new ArgumentException(
                "A skill must contain at least one character that is not an accent mark.",
                nameof(name));
    }

    /// <summary>
    /// Reads a skill without throwing.
    /// </summary>
    /// <remarks>
    /// For input that is somebody else's to judge. A validator needs to turn an unusable name into a
    /// 400 naming the field, which it cannot do by catching the exception <see cref="From"/> throws
    /// for a domain invariant — and it needs a key for the names that are fine, in order to spot two
    /// spellings of one skill in the same request.
    /// </remarks>
    /// <returns><see langword="true"/> when the name yields a key.</returns>
    public static bool TryFrom(string? name, [NotNullWhen(true)] out SkillKey? key)
    {
        key = null;

        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var trimmed = name.Trim();

        if (trimmed.Length > MaxLength)
        {
            return false;
        }

        var canonical = SkillVocabulary.Canonicalize(trimmed);

        if (canonical.Length == 0)
        {
            return false;
        }

        key = new SkillKey(canonical);

        return true;
    }

    /// <summary>
    /// Rebuilds a key from a value that was already canonical — a stored one.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="From"/>, and trusting, because the two answer different questions.
    /// Re-folding a stored key would quietly rewrite history: the day a synonym is added to
    /// <see cref="SkillVocabulary"/>, every row holding the old key would read back as the new one
    /// while the database still said otherwise. A key that was canonical when it was written stays
    /// what it was until something migrates it on purpose.
    /// </remarks>
    /// <exception cref="ArgumentException">When the value is blank or over <see cref="MaxLength"/>.</exception>
    public static SkillKey FromCanonical(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        return value.Length <= MaxLength
            ? new SkillKey(value)
            : throw new ArgumentException(
                $"A skill key cannot exceed {MaxLength} characters.",
                nameof(value));
    }

    public override string ToString() => Value;
}
