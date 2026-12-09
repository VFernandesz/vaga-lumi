using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Resumes;

/// <summary>
/// One skill as the résumé prints it.
/// </summary>
/// <remarks>
/// <para>
/// Not the same thing as <c>ProfileSkill</c>, and not derived from it. A profile's skills are the
/// input to scoring and carry a weight; these are a section of a document and carry an order
/// somebody chose. Deriving this list from the profile would be the tempting move and the wrong
/// one: a résumé version is a snapshot, so a version read next year would print whatever the
/// profile happens to say then, and a PDF generated from it would no longer match the document it
/// was generated from.
/// </para>
/// <para>
/// The canonical <see cref="SkillKey"/> is kept beside the printed name all the same, so the
/// tailored résumé can tell that the skills section already covers what a job asks for without
/// comparing spellings.
/// </para>
/// </remarks>
public sealed class ResumeSkill : IEquatable<ResumeSkill>
{
    /// <summary>The display name is at most what a key allows: it is the text somebody typed.</summary>
    public const int DisplayNameMaxLength = SkillKey.MaxLength;

    private ResumeSkill()
    {
        // EF Core materialises this through the parameterless constructor. Nothing else should:
        // it bypasses the normalisation in Create.
        Key = null!;
        DisplayName = null!;
    }

    private ResumeSkill(SkillKey key, string displayName)
    {
        Key = key;
        DisplayName = displayName;
    }

    /// <summary>The canonical skill. What a job's requirements are compared against.</summary>
    public SkillKey Key { get; private set; }

    /// <summary>
    /// What the PDF prints: the curated spelling when the vocabulary knows the skill, and otherwise
    /// the text as it was typed.
    /// </summary>
    public string DisplayName { get; private set; }

    /// <summary>
    /// Reads a skill as somebody spelled it, keeping the curated spelling where there is one.
    /// </summary>
    /// <exception cref="ArgumentException">When the name is unusable. See <see cref="SkillKey.From"/>.</exception>
    public static ResumeSkill Create(string name)
    {
        var key = SkillKey.From(name);

        return new ResumeSkill(key, SkillVocabulary.DisplayFor(key) ?? name.Trim());
    }

    public bool Equals(ResumeSkill? other) =>
        other is not null
        && Key == other.Key
        && string.Equals(DisplayName, other.DisplayName, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ResumeSkill);

    public override int GetHashCode() =>
        HashCode.Combine(Key, StringComparer.Ordinal.GetHashCode(DisplayName));

    public override string ToString() => DisplayName;
}
