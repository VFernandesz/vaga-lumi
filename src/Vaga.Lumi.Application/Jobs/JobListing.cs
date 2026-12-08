using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Application.Jobs;

/// <summary>
/// What the list shows for one job: enough for a card, and no advert.
/// </summary>
/// <remarks>
/// A read model rather than the <see cref="Job"/> entity. The reason is not layering etiquette:
/// <c>Job.DescriptionMarkdown</c> may be 200 kB, and a page of twenty entities would move four
/// megabytes to render twenty headings. The advert belongs to the detail route.
/// </remarks>
public sealed record JobListing
{
    public required string Slug { get; init; }

    public required string Title { get; init; }

    public string? CompanyName { get; init; }

    public string? Location { get; init; }

    public JobSeniority? Seniority { get; init; }

    public IReadOnlyList<JobHiringModel> HiringModels { get; init; } = [];

    public JobStatus Status { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>
    /// The score, or <see langword="null"/> for a job nobody has scored yet.
    /// </summary>
    /// <remarks>
    /// Null is a real answer with two causes: the reader has no profile, or the job arrived after
    /// the last recalculation. The screen says "not scored" rather than showing a zero, because a
    /// zero means "no skills in common" and these jobs mean "not measured".
    /// </remarks>
    public MatchSummary? Match { get; init; }

    /// <summary>
    /// What this reader has decided about the job: following it, hiding it, or neither.
    /// </summary>
    /// <remarks>
    /// Never null. A job nobody has decided anything about has no row at all, and the projection
    /// turns that into <see cref="JobInterestState.None"/> rather than a null the three screens
    /// would each have to handle. The same shape the detail page and the action routes return, so
    /// the front-end reads one thing.
    /// </remarks>
    public required JobInterestState Interest { get; init; }
}

/// <summary>
/// The score and its reason, as a card shows them: "tem C#, PostgreSQL · falta Go, Kafka".
/// </summary>
/// <param name="Value">0 to 100.</param>
/// <param name="SkillsUnknown">
/// Whether the skills part was a neutral 50 rather than a measurement, because the advert listed no
/// readable skill. The number alone cannot say so, and a card that presented it as a measurement
/// would be inventing confidence.
/// </param>
/// <param name="Matched">The display names of the job's skills the profile holds, strongest first.</param>
/// <param name="Missing">The display names of the ones it does not, in the same order.</param>
public sealed record MatchSummary(
    int Value,
    bool SkillsUnknown,
    IReadOnlyList<string> Matched,
    IReadOnlyList<string> Missing);

/// <summary>
/// One page of listings, with what it took to ask for it.
/// </summary>
/// <remarks>
/// <see cref="Total"/> is the count before paging, so a screen can say "41 vagas" and draw the last
/// page number. It costs a second query against the same filters, which is the ordinary price of a
/// page count and cheaper than the alternative of never knowing how much there is.
/// </remarks>
public sealed record JobListPage
{
    public IReadOnlyList<JobListing> Items { get; init; } = [];

    public required int Total { get; init; }

    public required int Page { get; init; }

    public required int PageSize { get; init; }
}
