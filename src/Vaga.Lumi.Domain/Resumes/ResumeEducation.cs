namespace Vaga.Lumi.Domain.Resumes;

/// <summary>
/// One course somebody took, finished or not.
/// </summary>
/// <remarks>
/// Deliberately thinner than <see cref="ResumeExperience"/>: no bullets and no skill tags. What a
/// degree is evidence of is the degree, and a tailored résumé reorders experience rather than
/// education — so tagging here would add a field the generator has no use for.
/// </remarks>
public sealed class ResumeEducation : IEquatable<ResumeEducation>
{
    public const int InstitutionMaxLength = 160;
    public const int CourseMaxLength = 160;

    private ResumeEducation()
    {
        // EF Core materialises this through the parameterless constructor. Nothing else should.
        Institution = null!;
        Course = null!;
    }

    private ResumeEducation(string institution, string course, YearMonth start, YearMonth? end)
    {
        Institution = institution;
        Course = course;
        Start = start;
        End = end;
    }

    public string Institution { get; private set; }

    public string Course { get; private set; }

    public YearMonth Start { get; private set; }

    /// <summary>
    /// When it ended, or <see langword="null"/> for one still under way — or one abandoned.
    /// </summary>
    /// <remarks>
    /// The two look the same here, and that is the honest shape: a résumé that distinguished
    /// "studying" from "dropped out" would be asking somebody to label their own gap, and the
    /// field would be wrong more often than it was useful.
    /// </remarks>
    public YearMonth? End { get; private set; }

    /// <summary>
    /// Reads one course.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When a field is blank or too long, or the end is before the start.
    /// </exception>
    public static ResumeEducation Create(
        string institution,
        string course,
        YearMonth start,
        YearMonth? end = null)
    {
        var named = ResumeText.Required(
            institution,
            InstitutionMaxLength,
            nameof(institution),
            "An institution");

        var titled = ResumeText.Required(course, CourseMaxLength, nameof(course), "A course");

        if (end is { } finished && finished < start)
        {
            throw new ArgumentException(
                $"A course cannot end ({finished}) before it started ({start}).",
                nameof(end));
        }

        return new ResumeEducation(named, titled, start, end);
    }

    public bool Equals(ResumeEducation? other) =>
        other is not null
        && string.Equals(Institution, other.Institution, StringComparison.Ordinal)
        && string.Equals(Course, other.Course, StringComparison.Ordinal)
        && Start == other.Start
        && End == other.End;

    public override bool Equals(object? obj) => Equals(obj as ResumeEducation);

    public override int GetHashCode() => HashCode.Combine(
        StringComparer.Ordinal.GetHashCode(Institution),
        StringComparer.Ordinal.GetHashCode(Course),
        Start,
        End);

    public override string ToString() => $"{Course} — {Institution}";
}
