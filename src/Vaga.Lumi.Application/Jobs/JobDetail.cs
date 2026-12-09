using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Matching;

namespace Vaga.Lumi.Application.Jobs;

/// <summary>
/// One job in full, with this reader's score and the whole of its reason.
/// </summary>
/// <remarks>
/// A read model, like <see cref="JobListing"/>, and for the same reason: nothing outside this
/// assembly should hold a <see cref="Job"/> and be able to call <c>Refresh</c> on it. The
/// difference between the two is the advert, which is why the list does not carry one.
/// </remarks>
public sealed record JobDetail
{
    public required string Slug { get; init; }

    public required string Title { get; init; }

    public string? CompanyName { get; init; }

    public string? CompanySlug { get; init; }

    public string? Location { get; init; }

    public JobHiringInBrazil HiringInBrazil { get; init; }

    public bool IsRemote { get; init; }

    public JobWorkMode? WorkMode { get; init; }

    /// <summary>Whether the provider checked that the job really is remote.</summary>
    public bool RemoteVerified { get; init; }

    public JobSeniority? Seniority { get; init; }

    /// <summary>The job's own skill tags, strongest list first, as the provider spelled them.</summary>
    public IReadOnlyList<JobSkill> Skills { get; init; } = [];

    public IReadOnlyList<JobHiringModel> HiringModels { get; init; } = [];

    public JobStatus Status { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }

    public DateTimeOffset? ClosedAt { get; init; }

    /// <summary>Where the advert lives, and where to apply. Shown as links; never fetched here.</summary>
    public string? SourceUrl { get; init; }

    public string? ApplyUrl { get; init; }

    /// <summary>
    /// The advert.
    /// </summary>
    /// <remarks>
    /// <strong>Untrusted as it leaves the store.</strong> This is the provider's Markdown exactly as
    /// it was stored, which is what <c>docs/adr/0013</c> decided: sanitising happens on the way out,
    /// so a fix to the sanitiser reaches every advert already here. <see cref="JobReader"/> is the
    /// one caller that performs it, and the only one an endpoint should use. Null when the job has
    /// no advert, or when the sanitiser could make nothing safe of it.
    /// </remarks>
    public string? DescriptionMarkdown { get; init; }

    /// <summary>The score, or <see langword="null"/> for a job nobody has scored yet.</summary>
    public MatchDetail? Match { get; init; }

    /// <inheritdoc cref="JobListing.Interest"/>
    public required JobInterestState Interest { get; init; }

    /// <summary>
    /// The newest rows of this process's history, most recent first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Empty for a job that is not on the board, and for one that is but has had nothing said
    /// about it yet. Bounded by <see cref="MaxEvents"/>, the same window the provider shows:
    /// enough to read a process's shape, and a fixed cost for a page that already carries an
    /// advert.
    /// </para>
    /// <para>
    /// On the detail and not on the list, for the reason the advert is: twenty cards would each
    /// bring twenty rows to draw a title.
    /// </para>
    /// </remarks>
    public IReadOnlyList<PipelineEventView> Events { get; init; } = [];

    /// <summary>How many history rows the page carries. The provider's window.</summary>
    public const int MaxEvents = 20;
}

/// <summary>One of a job's skill tags, with how much the job said it mattered.</summary>
/// <param name="Name">The provider's spelling, which is the one a reader recognises.</param>
/// <param name="Importance">Core, listed or bonus, from the list the tag came from.</param>
public sealed record JobSkill(string Name, SkillImportance Importance);

/// <summary>
/// The score with every part that produced it, which the list's <see cref="MatchSummary"/> trims.
/// </summary>
/// <remarks>
/// The detail page is where "explainable" has to be literally true: the parts add up in front of
/// the reader, so a number they disagree with can be argued with rather than merely distrusted.
/// </remarks>
public sealed record MatchDetail
{
    public required int Value { get; init; }

    /// <summary>The weighted skill coverage before the adjustments, 0 to 100.</summary>
    public required int SkillsScore { get; init; }

    public required int SeniorityAdjustment { get; init; }

    public required int HiringModelAdjustment { get; init; }

    /// <summary>
    /// Whether the advert listed no skill the vocabulary could read, which makes
    /// <see cref="SkillsScore"/> a neutral value rather than a measurement.
    /// </summary>
    public required bool SkillsUnknown { get; init; }

    /// <summary>Which version of the rule produced this, so a stale number can be recognised.</summary>
    public required int AlgorithmVersion { get; init; }

    /// <summary>When the score last changed — not when it was last checked.</summary>
    public required DateTimeOffset ComputedAt { get; init; }

    public IReadOnlyList<JobSkill> Matched { get; init; } = [];

    public IReadOnlyList<JobSkill> Missing { get; init; } = [];
}
