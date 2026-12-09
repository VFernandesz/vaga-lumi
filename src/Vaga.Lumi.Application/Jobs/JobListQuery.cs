using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Application.Jobs;

/// <summary>
/// One page of the job list, with whatever the reader filtered by.
/// </summary>
/// <remarks>
/// <para>
/// The bounds are enforced in the setters as well as by the validator at the edge. The validator is
/// what turns bad input into a 400 naming the field; this is what stops a caller inside the
/// application from asking for a page of ten thousand, which is a bug rather than input.
/// </para>
/// <para>
/// Every filter is optional and null means "do not filter", with one exception worth naming:
/// <see cref="Status"/> null means every status, and the default view is decided at the edge rather
/// than here. A reader who removes the filter wants the whole catalogue; a reader who has not
/// touched it wants the jobs they can still apply to.
/// </para>
/// </remarks>
public sealed record JobListQuery
{
    public const int DefaultPageSize = 20;

    /// <summary>
    /// The ceiling security rule 5 asks for. Generous for a screen and small enough that a page is
    /// one round trip rather than a transfer.
    /// </summary>
    public const int MaxPageSize = 50;

    /// <summary>
    /// Far past any catalogue this provider has, and a bound all the same: the offset it implies is
    /// work the database does before discarding it.
    /// </summary>
    public const int MaxPage = 1000;

    public const int MinScore = 0;
    public const int MaxScore = 100;

    private readonly int _page = 1;
    private readonly int _pageSize = DefaultPageSize;
    private readonly int? _minimumScore;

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

    /// <summary>
    /// The lowest score to include.
    /// </summary>
    /// <remarks>
    /// A job with no score at all is excluded by any floor, including zero: it cannot be shown to
    /// clear a bar it has no number for. That is why this filter is the one a reader with no
    /// profile should be told about rather than silently given an empty list.
    /// </remarks>
    public int? MinimumScore
    {
        get => _minimumScore;
        init
        {
            if (value is { } score)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(score, MinScore);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(score, MaxScore);
            }

            _minimumScore = value;
        }
    }

    /// <summary>
    /// A canonical key, not a spelling. <c>?skill=dotnet</c> finds the job that said
    /// <c>.NET Core</c>, which is the whole point of the vocabulary.
    /// </summary>
    public SkillKey? Skill { get; init; }

    public JobSeniority? Seniority { get; init; }

    /// <summary>Jobs offering this contract among others, not jobs offering only it.</summary>
    public JobHiringModel? HiringModel { get; init; }

    /// <summary>Null for every status.</summary>
    public JobStatus? Status { get; init; }

    /// <summary>
    /// Only the jobs at this pipeline stage.
    /// </summary>
    /// <remarks>
    /// A filter on the reader's own decision rather than on the catalogue, which is what makes it
    /// worth having here as well as on the board: "as vagas em processo que ainda estão abertas"
    /// is a question about both halves, and the board cannot ask the catalogue's half.
    /// </remarks>
    public PipelineStage? Stage { get; init; }

    /// <summary>
    /// Whether to include the jobs this reader has hidden.
    /// </summary>
    /// <remarks>
    /// False by default, which is the one filter here that removes a job the reader did not ask to
    /// remove on this visit — they asked once, by hiding it. It is still a filter and not a
    /// deletion: <c>?ocultas=1</c> brings them back, and the screen says how many there are, so
    /// hiding never becomes a way for the catalogue to lose things quietly.
    /// </remarks>
    public bool IncludeHidden { get; init; }

    /// <summary>How many rows to skip. Derived, so no caller computes it from the page twice.</summary>
    public int Skip => (Page - 1) * PageSize;
}
