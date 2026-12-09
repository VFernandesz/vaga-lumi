using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Resumes;

/// <summary>
/// One line under a job, with the skills it is evidence of.
/// </summary>
/// <remarks>
/// <para>
/// The tags are the point, and they are why a bullet is a type rather than a string. The plan's
/// no-LLM mode picks which bullets a tailored résumé keeps by matching these against the job's
/// skills (<c>Llm__Provider=None</c>), so the whole feature works with no model at all. With a
/// model they do a second job: they are what lets the prompt carry only the relevant lines instead
/// of a whole career, which is both cheaper and the smaller thing to hand a third party
/// (security rule 9).
/// </para>
/// <para>
/// Canonical <see cref="SkillKey"/>, not free text, for the reason that type exists: a bullet
/// tagged <c>.NET</c> and a job asking for <c>dotnet</c> have to match, and where the comparison is
/// between keys that mistake does not compile.
/// </para>
/// <para>
/// A tag is a claim about the line, so an untagged bullet is not a broken one — it is a line that
/// is always worth printing, like "led the migration". The rules mode keeps those.
/// </para>
/// </remarks>
public sealed class ResumeBullet : IEquatable<ResumeBullet>
{
    /// <summary>
    /// Long enough for a sentence with a number in it, short enough that it stays a bullet. A
    /// paragraph here would be a summary in the wrong place, and the PDF has one column.
    /// </summary>
    public const int TextMaxLength = 400;

    /// <summary>
    /// More tags than this on one line means the line is really several, and a tag that matches
    /// everything selects nothing.
    /// </summary>
    public const int MaxSkills = 10;

    private readonly List<SkillKey> _skills = [];

    private ResumeBullet()
    {
        // EF Core materialises this through the parameterless constructor. Nothing else should:
        // it bypasses the normalisation in Create.
        Text = null!;
    }

    private ResumeBullet(string text, List<SkillKey> skills)
    {
        Text = text;
        _skills = skills;
    }

    public string Text { get; private set; }

    /// <summary>The skills this line is evidence of. May be empty.</summary>
    public IReadOnlyList<SkillKey> Skills => _skills;

    /// <summary>
    /// Reads a bullet as somebody wrote it, with the skills they tagged it with.
    /// </summary>
    /// <remarks>
    /// Duplicate tags are dropped rather than refused — unlike a profile's duplicate skills, a
    /// repeated tag carries no second piece of information to lose. The order is kept, because it
    /// is the order somebody chose.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// When the text is blank or over <see cref="TextMaxLength"/>, when there are more than
    /// <see cref="MaxSkills"/> tags, or when a tag is not a usable skill name.
    /// </exception>
    public static ResumeBullet Create(string text, IReadOnlyList<string>? skills = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        var trimmed = text.Trim();

        if (trimmed.Length > TextMaxLength)
        {
            throw new ArgumentException(
                $"A bullet cannot exceed {TextMaxLength} characters.",
                nameof(text));
        }

        var tags = skills ?? [];

        if (tags.Count > MaxSkills)
        {
            throw new ArgumentException(
                $"A bullet cannot carry more than {MaxSkills} skills.",
                nameof(skills));
        }

        var kept = new List<SkillKey>(tags.Count);

        foreach (var tag in tags)
        {
            var key = SkillKey.From(tag);

            if (!kept.Contains(key))
            {
                kept.Add(key);
            }
        }

        return new ResumeBullet(trimmed, kept);
    }

    public bool Equals(ResumeBullet? other) =>
        other is not null
        && string.Equals(Text, other.Text, StringComparison.Ordinal)
        && _skills.SequenceEqual(other._skills);

    public override bool Equals(object? obj) => Equals(obj as ResumeBullet);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Text, StringComparer.Ordinal);

        foreach (var skill in _skills)
        {
            hash.Add(skill);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => Text;
}
