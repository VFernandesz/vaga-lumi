namespace Vaga.Lumi.Domain.Resumes;

/// <summary>
/// A whole résumé, as a document.
/// </summary>
/// <remarks>
/// <para>
/// A value rather than an entity. It has no identity of its own and is never changed — a
/// <see cref="ResumeVersion"/> holds one, and editing produces a new version holding a new document. That
/// is what makes equality here load-bearing rather than decorative: it is the whole of how the
/// store decides whether a save is a new version or a no-op, so every piece of it compares by
/// value, lists element by element and in order.
/// </para>
/// <para>
/// The core sections and no more: who you are, a summary, what you have done, where you studied,
/// what you know. Projects, languages, certifications and links are each a field on this record
/// when they come, which is the cheapest kind of change to a JSON column — no table, no migration
/// beyond the default, and an old document that lacks the field reads back with it empty.
/// </para>
/// </remarks>
public sealed class ResumeDocument : IEquatable<ResumeDocument>
{
    /// <summary>
    /// Two or three sentences. Longer than this stops being a summary, and the generator in the
    /// next change has to fit it on a page it does not control.
    /// </summary>
    public const int SummaryMaxLength = 1_200;

    /// <summary>A long career with room to spare, and a bound on the request body.</summary>
    public const int MaxExperience = 25;

    public const int MaxEducation = 10;

    /// <summary>
    /// More than a page of skills is a word cloud. The profile's hundred is for scoring, where
    /// nobody reads them; these are printed.
    /// </summary>
    public const int MaxSkills = 60;

    private readonly List<ResumeExperience> _experience = [];
    private readonly List<ResumeEducation> _education = [];
    private readonly List<ResumeSkill> _skills = [];

    private ResumeDocument()
    {
        // EF Core materialises this through the parameterless constructor. Nothing else should.
        Header = null!;
    }

    private ResumeDocument(
        ResumeHeader header,
        string? summary,
        List<ResumeExperience> experience,
        List<ResumeEducation> education,
        List<ResumeSkill> skills)
    {
        Header = header;
        Summary = summary;
        _experience = experience;
        _education = education;
        _skills = skills;
    }

    public ResumeHeader Header { get; private set; }

    /// <summary>The opening paragraph, or <see langword="null"/> when there is none.</summary>
    public string? Summary { get; private set; }

    /// <summary>
    /// The jobs, in the order they should be printed.
    /// </summary>
    /// <remarks>
    /// Submitted order, not sorted by date. Most people want newest first and some want a
    /// relevant older role on top; sorting here would silently overrule that, and the one thing a
    /// résumé editor must not do is rearrange somebody's career behind their back.
    /// </remarks>
    public IReadOnlyList<ResumeExperience> Experience => _experience;

    public IReadOnlyList<ResumeEducation> Education => _education;

    public IReadOnlyList<ResumeSkill> Skills => _skills;

    /// <summary>
    /// Reads a whole document.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When the summary is too long, a list is over its bound, or two skills are the same skill.
    /// </exception>
    public static ResumeDocument Create(
        ResumeHeader header,
        string? summary = null,
        IReadOnlyList<ResumeExperience>? experience = null,
        IReadOnlyList<ResumeEducation>? education = null,
        IReadOnlyList<ResumeSkill>? skills = null)
    {
        ArgumentNullException.ThrowIfNull(header);

        return new ResumeDocument(
            header,
            ResumeText.Optional(summary, SummaryMaxLength, nameof(summary), "A summary"),
            Bounded(experience, MaxExperience, nameof(experience), "experience entries"),
            Bounded(education, MaxEducation, nameof(education), "education entries"),
            Distinct(Bounded(skills, MaxSkills, nameof(skills), "skills")));
    }

    public bool Equals(ResumeDocument? other) =>
        other is not null
        && Header == other.Header
        && string.Equals(Summary, other.Summary, StringComparison.Ordinal)
        && _experience.SequenceEqual(other._experience)
        && _education.SequenceEqual(other._education)
        && _skills.SequenceEqual(other._skills);

    public override bool Equals(object? obj) => Equals(obj as ResumeDocument);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Header);
        hash.Add(Summary, StringComparer.Ordinal);

        foreach (var entry in _experience)
        {
            hash.Add(entry);
        }

        foreach (var entry in _education)
        {
            hash.Add(entry);
        }

        foreach (var skill in _skills)
        {
            hash.Add(skill);
        }

        return hash.ToHashCode();
    }

    /// <summary>Copies a list, refusing one that is too long or holds a null.</summary>
    private static List<T> Bounded<T>(
        IReadOnlyList<T>? items,
        int max,
        string parameterName,
        string what)
        where T : class
    {
        var given = items ?? [];

        if (given.Count > max)
        {
            throw new ArgumentException(
                $"A résumé cannot hold more than {max} {what}.",
                parameterName);
        }

        foreach (var item in given)
        {
            ArgumentNullException.ThrowIfNull(item, parameterName);
        }

        return [.. given];
    }

    /// <summary>
    /// Refuses two spellings of one skill, the way a profile does.
    /// </summary>
    /// <remarks>
    /// Refused rather than de-duplicated, because a printed list showing "Postgres" and
    /// "PostgreSQL" is a mistake somebody wants to be told about — silently dropping one would
    /// leave them wondering which of the two the screen ate.
    /// </remarks>
    private static List<ResumeSkill> Distinct(List<ResumeSkill> skills)
    {
        var seen = new Dictionary<Skills.SkillKey, ResumeSkill>();

        foreach (var skill in skills)
        {
            if (!seen.TryAdd(skill.Key, skill))
            {
                throw new ArgumentException(
                    $"'{seen[skill.Key].DisplayName}' and '{skill.DisplayName}' are the same "
                    + $"skill ({skill.Key}). Keep one of them.",
                    nameof(skills));
            }
        }

        return skills;
    }
}
