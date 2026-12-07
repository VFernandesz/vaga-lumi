namespace Vaga.Lumi.Application.Rebase;

/// <summary>
/// Whether the advertiser hires in Brazil, as the catalogue reports it.
/// </summary>
/// <remarks>
/// <see cref="Unknown"/> is a value the API itself returns, not a parse failure standing in for
/// one. It matters: a job that may or may not hire in Brazil must not be filtered out as if the
/// answer were "no".
/// </remarks>
public enum RebaseHiringInBrazil
{
    Unknown = 0,
    Yes = 1,
    No = 2,
}

/// <summary>
/// How the work is done, when the catalogue says.
/// </summary>
public enum RebaseWorkMode
{
    Remote = 1,
    Hybrid = 2,
    Onsite = 3,
}

/// <summary>
/// The seniority the catalogue assigned.
/// </summary>
/// <remarks>
/// The API spells these in Portuguese (<c>júnior</c>, <c>pleno</c>, <c>sênior</c>, <c>staff</c>,
/// <c>liderança</c>). They are translated here on purpose: the wire vocabulary is the provider's,
/// and the scoring rules in a later phase should not be reading accented Portuguese string
/// literals to decide a bonus.
/// </remarks>
public enum RebaseSeniority
{
    Junior = 1,
    Mid = 2,
    Senior = 3,
    Staff = 4,
    Leadership = 5,
}

/// <summary>
/// The contract on offer.
/// </summary>
public enum RebaseHiringModel
{
    /// <summary>Contractor, the usual arrangement for Brazilian developers.</summary>
    Pj = 1,

    /// <summary>Employer of record, used by foreign companies hiring in Brazil.</summary>
    Eor = 2,

    /// <summary>Employment under the Brazilian labour code.</summary>
    Clt = 3,
}

/// <summary>
/// One job from the Rebase catalogue, in this application's own vocabulary.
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
public sealed record RebaseJob
{
    /// <summary>The natural key, and the only field an upsert is allowed to match on.</summary>
    public required string Slug { get; init; }

    public required string Title { get; init; }

    public string? CompanyName { get; init; }

    public string? CompanySlug { get; init; }

    public string? Location { get; init; }

    public RebaseHiringInBrazil HiringInBrazil { get; init; }

    /// <summary>
    /// The catalogue's own remote flag, kept separately from <see cref="WorkMode"/>: the two
    /// disagree in the data, and resolving the disagreement is a scoring decision, not a parsing one.
    /// </summary>
    public bool IsRemote { get; init; }

    public RebaseWorkMode? WorkMode { get; init; }

    /// <summary>Whether the curation confirmed the job really is remote.</summary>
    public bool RemoteVerified { get; init; }

    public RebaseSeniority? Seniority { get; init; }

    /// <summary>Every skill the catalogue tagged, normalised and de-duplicated.</summary>
    public IReadOnlyList<string> Skills { get; init; } = [];

    /// <summary>The skills the advert treats as required.</summary>
    public IReadOnlyList<string> CoreSkills { get; init; } = [];

    /// <summary>The skills the advert treats as a bonus.</summary>
    public IReadOnlyList<string> BonusSkills { get; init; } = [];

    public IReadOnlyList<RebaseHiringModel> HiringModels { get; init; } = [];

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
