using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.Application.Resumes;

/// <summary>
/// Which page of a user's résumé versions to read.
/// </summary>
/// <remarks>
/// The bounds are enforced in the setters as well as by the validator at the edge, for the reason
/// <c>JobListQuery</c> gives: the validator turns bad input into a 400 naming the field, and this
/// stops a caller inside the application from asking for a page of ten thousand — which is a bug
/// rather than input.
/// </remarks>
public sealed record ResumeHistoryQuery
{
    public const int DefaultPageSize = 20;

    /// <summary>The ceiling security rule 5 asks for.</summary>
    public const int MaxPageSize = 50;

    /// <summary>
    /// Far past anybody's edit history, and a bound all the same: the offset it implies is work
    /// the database does before discarding it.
    /// </summary>
    public const int MaxPage = 500;

    private readonly int _page = 1;
    private readonly int _pageSize = DefaultPageSize;

    public int Page
    {
        get => _page;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxPage);
            _page = value;
        }
    }

    public int PageSize
    {
        get => _pageSize;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxPageSize);
            _pageSize = value;
        }
    }
}

/// <summary>
/// One version as a list shows it: the number, when it was saved, and enough to recognise it by.
/// </summary>
/// <remarks>
/// <para>
/// Not the document. A list of versions is read to pick one, and shipping four whole résumés to
/// draw four lines would be paying for what nobody reads — the document comes from
/// <see cref="Abstractions.IResumeStore.GetAsync"/> once a version has been chosen.
/// </para>
/// <para>
/// The counts are what make a line recognisable without the document: "versão 3 · 4 experiências ·
/// 12 skills" is enough to tell the version where a job was added from the one where it was not.
/// </para>
/// </remarks>
/// <param name="Version">The number, counted per user.</param>
/// <param name="FullName">The name on that version, which can itself change between versions.</param>
/// <param name="Headline">The line under the name, or <see langword="null"/>.</param>
/// <param name="ExperienceCount">How many jobs it lists.</param>
/// <param name="SkillCount">How many skills it prints.</param>
/// <param name="IsCurrent">Whether this is the newest version.</param>
/// <param name="CreatedAt">When it was saved.</param>
public sealed record ResumeSummary(
    int Version,
    string FullName,
    string? Headline,
    int ExperienceCount,
    int SkillCount,
    bool IsCurrent,
    DateTimeOffset CreatedAt);

/// <summary>
/// One page of somebody's résumé versions, newest first.
/// </summary>
/// <param name="Versions">The page.</param>
/// <param name="Total">How many versions there are in all, before the page was cut.</param>
/// <param name="Page">Which page this is.</param>
/// <param name="PageSize">How many were asked for.</param>
public sealed record ResumeHistory(
    IReadOnlyList<ResumeSummary> Versions,
    int Total,
    int Page,
    int PageSize)
{
    /// <summary>What a user who has never saved a résumé reads.</summary>
    public static ResumeHistory Empty(ResumeHistoryQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        return new ResumeHistory([], 0, query.Page, query.PageSize);
    }
}

/// <summary>
/// A stored version and whether storing it wrote anything.
/// </summary>
/// <param name="Version">The version as it now stands — the new one, or the current one unchanged.</param>
/// <param name="Changed">
/// <see langword="false"/> when the document matched the current version, which a screen that
/// submitted without editing produces. Nothing downstream should treat a no-op as a new version:
/// the next change generates a PDF per version, and one per button press would be a bill.
/// </param>
public readonly record struct ResumeSaved(ResumeVersion Version, bool Changed);
