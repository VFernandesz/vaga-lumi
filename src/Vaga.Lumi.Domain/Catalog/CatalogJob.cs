namespace Vaga.Lumi.Domain.Catalog;

/// <summary>
/// One job as the catalogue reports it, in this application's own vocabulary.
/// </summary>
/// <remarks>
/// <para>
/// This is the anti-corruption layer the plan asks for: nothing above the infrastructure layer
/// sees the provider's JSON, its Portuguese field names or its string enumerations. A rename on
/// their side is a change to one mapper, not to the sync job, the scoring rules and the screens.
/// </para>
/// <para>
/// Every value here has already been validated and bounded by the mapper, so a consumer can treat
/// the strings as safe to store — but not as safe to render: <see cref="DescriptionMarkdown"/> is
/// still third-party Markdown and is sanitised at render time, never trusted because it arrived
/// through a typed object.
/// </para>
/// </remarks>
public sealed record CatalogJob
{
    /// <summary>The natural key, and the only field an upsert is allowed to match on.</summary>
    public required string Slug { get; init; }

    public required string Title { get; init; }

    public string? CompanyName { get; init; }

    public string? CompanySlug { get; init; }

    public string? Location { get; init; }

    public JobHiringInBrazil HiringInBrazil { get; init; }

    /// <summary>
    /// The catalogue's own remote flag, kept separately from <see cref="WorkMode"/>: the two
    /// disagree in the data, and resolving the disagreement is a scoring decision, not a parsing one.
    /// </summary>
    public bool IsRemote { get; init; }

    public JobWorkMode? WorkMode { get; init; }

    /// <summary>Whether the curation confirmed the job really is remote.</summary>
    public bool RemoteVerified { get; init; }

    public JobSeniority? Seniority { get; init; }

    /// <summary>Every skill the catalogue tagged, normalised and de-duplicated.</summary>
    public IReadOnlyList<string> Skills { get; init; } = [];

    /// <summary>The skills the advert treats as required.</summary>
    public IReadOnlyList<string> CoreSkills { get; init; } = [];

    /// <summary>The skills the advert treats as a bonus.</summary>
    public IReadOnlyList<string> BonusSkills { get; init; } = [];

    public IReadOnlyList<JobHiringModel> HiringModels { get; init; } = [];

    public DateTimeOffset? PublishedAt { get; init; }

    public DateTimeOffset? FirstSeenAt { get; init; }

    /// <summary>When the catalogue closed the job, if it has.</summary>
    public DateTimeOffset? ClosedAt { get; init; }

    /// <summary>Where to apply. Never fetched by this application (security rule 8).</summary>
    public string? ApplyUrl { get; init; }

    /// <summary>The job's page in the Rebase panel.</summary>
    public string? SourceUrl { get; init; }

    /// <summary>The advert as Markdown, unsanitised. See the remarks on this type.</summary>
    public string? DescriptionMarkdown { get; init; }

    /// <summary>Whether the account has hidden this job in the Rebase panel.</summary>
    public bool Hidden { get; init; }
}
