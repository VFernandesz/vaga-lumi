using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Catalog;

/// <summary>
/// Whether a job is still taking applications.
/// </summary>
/// <remarks>
/// A closed job is never deleted. Somebody may have applied to it, and the pipeline keeps that
/// history; a row that vanished from the catalogue must not take an application with it.
/// </remarks>
public enum JobStatus
{
    Open = 1,
    Closed = 2,
}

/// <summary>
/// A job in the local catalogue, kept in step with the provider's by the sync.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately not <see cref="IUserOwned"/>. The catalogue is the provider's, not a user's: the
/// same job has the same slug for everyone, and `docs/PLAN.md` gives this entity no `UserId`. What
/// is personal is what a user does about a job — the match score, the application, the decision to
/// hide it — and each of those is its own entity that does carry an owner.
/// </para>
/// <para>
/// That also means nothing per-account is stored here. The catalogue reports whether the account
/// that fetched it has hidden a job; writing that onto a shared row would make one user's choice
/// everyone's. Hiding arrives in a later phase as a personal entity.
/// </para>
/// <para>
/// The length limits live here rather than beside the HTTP client, because they are what the
/// columns are sized to. The mapper that reads the provider's payload uses these same constants, so
/// the two cannot drift into a state where a value passes validation and then fails to insert.
/// </para>
/// </remarks>
public sealed class Job
{
    /// <summary>
    /// The natural key. Longer than any slug the provider has issued, and the one field the sync is
    /// allowed to match on.
    /// </summary>
    public const int SlugMaxLength = 200;

    public const int TitleMaxLength = 300;
    public const int CompanyNameMaxLength = 200;
    public const int CompanySlugMaxLength = 200;
    public const int LocationMaxLength = 200;

    /// <summary>A skill is a tag, not prose.</summary>
    public const int SkillMaxLength = 80;

    public const int MaxSkills = 100;

    /// <summary>
    /// Generous for an advert and still bounded. A later phase sends this to a language model, so
    /// the ceiling is a cost bound as much as a storage one.
    /// </summary>
    public const int DescriptionMaxLength = 200_000;

    /// <summary>The de facto ceiling browsers and proxies apply, and this is rendered as a link.</summary>
    public const int UrlMaxLength = 2048;

    private Job()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
        Slug = null!;
        Title = null!;
    }

    public Guid Id { get; private set; }

    public string Slug { get; private set; }

    public string Title { get; private set; }

    public string? CompanyName { get; private set; }

    public string? CompanySlug { get; private set; }

    public string? Location { get; private set; }

    public JobHiringInBrazil HiringInBrazil { get; private set; }

    public bool IsRemote { get; private set; }

    public JobWorkMode? WorkMode { get; private set; }

    public bool RemoteVerified { get; private set; }

    public JobSeniority? Seniority { get; private set; }

    public IReadOnlyList<string> Skills { get; private set; } = [];

    public IReadOnlyList<string> CoreSkills { get; private set; } = [];

    public IReadOnlyList<string> BonusSkills { get; private set; } = [];

    public IReadOnlyList<JobHiringModel> HiringModels { get; private set; } = [];

    /// <summary>
    /// Every skill the advert asks for, canonicalised and de-duplicated: the column a filter reads.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Derived from the three tag lists above and stored beside them, because the three cannot be
    /// searched. A reader filtering by <c>?skill=dotnet</c> is holding a <see cref="SkillKey"/>,
    /// while the lists hold whatever the advertiser typed — so a query against them would miss
    /// <c>.NET Core</c> and find nothing, which is the one mistake the whole vocabulary exists to
    /// prevent (<c>docs/adr/0014</c>).
    /// </para>
    /// <para>
    /// Importance is not kept here. <c>JobScorer</c> needs to know which list a skill came from and
    /// works that out from the lists themselves; this column answers only "does this job ask for
    /// X", which is the question an index can answer. A test asserts the two agree on the set.
    /// </para>
    /// <para>
    /// Tags the vocabulary cannot read are dropped rather than stored raw. A key that is not a key
    /// would be unreachable by any filter and indistinguishable, in the column, from one that is.
    /// </para>
    /// </remarks>
    public IReadOnlyList<SkillKey> SkillKeys { get; private set; } = [];

    /// <summary>
    /// The advert as Markdown, as the provider sent it. Stored unsanitised and sanitised at render
    /// time: a stored value is only ever as trustworthy as the day it was written, and sanitising
    /// on the way in would mean a fix to the sanitiser could not reach the rows already here.
    /// </summary>
    public string? DescriptionMarkdown { get; private set; }

    /// <summary>The job's page in the provider's panel.</summary>
    public string? SourceUrl { get; private set; }

    /// <summary>Where to apply. Never fetched server-side (security rule 8).</summary>
    public string? ApplyUrl { get; private set; }

    public DateTimeOffset? PublishedAt { get; private set; }

    public JobStatus Status { get; private set; }

    /// <summary>When this instance first saw the job. Never changes.</summary>
    public DateTimeOffset FirstSeenAt { get; private set; }

    /// <summary>
    /// The start of the most recent sync round that saw the job. The round's own start time rather
    /// than the moment of the write, so that "everything not seen in this round" is an exact
    /// comparison instead of a race against a clock ticking mid-round.
    /// </summary>
    public DateTimeOffset LastSeenAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>
    /// Creates a job from what the catalogue reported.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When a value is missing or over its limit. The mapper bounds everything before this point,
    /// so reaching here means a bug rather than bad input — which is exactly when throwing is right.
    /// </exception>
    public static Job FromCatalog(CatalogJob source, DateTimeOffset seenAt)
    {
        ArgumentNullException.ThrowIfNull(source);

        var job = new Job
        {
            Id = Guid.CreateVersion7(),
            Slug = Require(source.Slug, SlugMaxLength, nameof(source.Slug)),
            Title = Require(source.Title, TitleMaxLength, nameof(source.Title)),
            FirstSeenAt = seenAt,
        };

        job.Apply(source, seenAt);

        return job;
    }

    /// <summary>
    /// Brings the job up to date with what the catalogue now reports.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when something other than <see cref="LastSeenAt"/> changed.
    /// </returns>
    /// <remarks>
    /// The return value is the point. A sync round touches every job it sees, so without it every
    /// round would report the whole catalogue as updated and the "running twice changes nothing"
    /// property would be unobservable.
    /// </remarks>
    public bool Refresh(CatalogJob source, DateTimeOffset seenAt)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (!string.Equals(source.Slug, Slug, StringComparison.Ordinal))
        {
            // The slug is how the caller found this row. A mismatch means the caller matched the
            // wrong job, and silently rewriting the key would merge two jobs into one.
            throw new ArgumentException(
                "A job can only be refreshed from the catalogue entry with the same slug.",
                nameof(source));
        }

        var changed = Differs(source);

        Title = Require(source.Title, TitleMaxLength, nameof(source.Title));
        Apply(source, seenAt);

        return changed;
    }

    /// <summary>
    /// Copies the catalogue's values over, including the status it implies.
    /// </summary>
    /// <remarks>
    /// A job that appears in the catalogue is governed by the catalogue, in both directions: the
    /// provider's <c>closed_at</c> closes it, and its absence reopens a job this instance had closed
    /// locally for not appearing. Local closing only ever applies to jobs the round did not see at
    /// all, so the two rules cannot contradict each other.
    /// </remarks>
    private void Apply(CatalogJob source, DateTimeOffset seenAt)
    {
        CompanyName = Bound(source.CompanyName, CompanyNameMaxLength, nameof(source.CompanyName));
        CompanySlug = Bound(source.CompanySlug, CompanySlugMaxLength, nameof(source.CompanySlug));
        Location = Bound(source.Location, LocationMaxLength, nameof(source.Location));
        HiringInBrazil = source.HiringInBrazil;
        IsRemote = source.IsRemote;
        WorkMode = source.WorkMode;
        RemoteVerified = source.RemoteVerified;
        Seniority = source.Seniority;
        Skills = Tags(source.Skills, nameof(source.Skills));
        CoreSkills = Tags(source.CoreSkills, nameof(source.CoreSkills));
        BonusSkills = Tags(source.BonusSkills, nameof(source.BonusSkills));
        SkillKeys = Keys(CoreSkills, Skills, BonusSkills);
        HiringModels = [.. source.HiringModels];
        DescriptionMarkdown = Bound(
            source.DescriptionMarkdown,
            DescriptionMaxLength,
            nameof(source.DescriptionMarkdown));
        SourceUrl = Bound(source.SourceUrl, UrlMaxLength, nameof(source.SourceUrl));
        ApplyUrl = Bound(source.ApplyUrl, UrlMaxLength, nameof(source.ApplyUrl));
        PublishedAt = source.PublishedAt;
        ClosedAt = source.ClosedAt;
        Status = source.ClosedAt is null ? JobStatus.Open : JobStatus.Closed;
        LastSeenAt = seenAt;
    }

    /// <summary>
    /// Whether anything the catalogue owns differs from what is stored.
    /// </summary>
    /// <remarks>
    /// <see cref="FirstSeenAt"/> and <see cref="LastSeenAt"/> are excluded: they are this
    /// instance's bookkeeping, not the provider's data, and including <see cref="LastSeenAt"/>
    /// would make every job differ on every round.
    /// </remarks>
    private bool Differs(CatalogJob source) =>
        !string.Equals(source.Title, Title, StringComparison.Ordinal)
        || !string.Equals(source.CompanyName, CompanyName, StringComparison.Ordinal)
        || !string.Equals(source.CompanySlug, CompanySlug, StringComparison.Ordinal)
        || !string.Equals(source.Location, Location, StringComparison.Ordinal)
        || source.HiringInBrazil != HiringInBrazil
        || source.IsRemote != IsRemote
        || source.WorkMode != WorkMode
        || source.RemoteVerified != RemoteVerified
        || source.Seniority != Seniority
        || !source.Skills.SequenceEqual(Skills, StringComparer.Ordinal)
        || !source.CoreSkills.SequenceEqual(CoreSkills, StringComparer.Ordinal)
        || !source.BonusSkills.SequenceEqual(BonusSkills, StringComparer.Ordinal)
        || !source.HiringModels.SequenceEqual(HiringModels)
        || !string.Equals(source.DescriptionMarkdown, DescriptionMarkdown, StringComparison.Ordinal)
        || !string.Equals(source.SourceUrl, SourceUrl, StringComparison.Ordinal)
        || !string.Equals(source.ApplyUrl, ApplyUrl, StringComparison.Ordinal)
        || source.PublishedAt != PublishedAt
        || source.ClosedAt != ClosedAt

        // Derived from the three lists above, so for a row written by this version of the code it
        // can only differ when they do. It is compared anyway, because a derived column that
        // disagrees with what it was derived from is stale whatever the provider sent — which is
        // exactly the state of every row written before the column existed. That makes the first
        // round after the migration fill them, and report those jobs as updated, which they are.
        || !Keys(source.CoreSkills, source.Skills, source.BonusSkills).SequenceEqual(SkillKeys);

    private static string Require(string? value, int maxLength, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);

        return value.Length <= maxLength
            ? value
            : throw new ArgumentException($"{name} cannot exceed {maxLength} characters.", name);
    }

    private static string? Bound(string? value, int maxLength, string name)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return value.Length <= maxLength
            ? value
            : throw new ArgumentException($"{name} cannot exceed {maxLength} characters.", name);
    }

    /// <summary>
    /// Canonicalises the tag lists into one de-duplicated set of keys.
    /// </summary>
    /// <remarks>
    /// Strongest list first, so the order is stable and legible, though nothing depends on it: the
    /// column is a set and is read with a containment test. A tag the vocabulary refuses is
    /// dropped, which is the same answer <c>JobScorer</c> gives it. <c>Distinct</c> keeps the
    /// first occurrence of each key, which is what makes "strongest first" survive the
    /// de-duplication.
    /// </remarks>
    private static List<SkillKey> Keys(params IReadOnlyList<string>[] lists) =>
        [.. lists
            .SelectMany(list => list)
            .Select(value => SkillKey.TryFrom(value, out var key) ? key : null)
            .OfType<SkillKey>()
            .Distinct()];

    private static IReadOnlyList<string> Tags(IReadOnlyList<string> values, string name)
    {
        if (values.Count > MaxSkills)
        {
            throw new ArgumentException($"{name} cannot hold more than {MaxSkills} entries.", name);
        }

        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > SkillMaxLength)
            {
                throw new ArgumentException(
                    $"{name} must hold non-empty tags of at most {SkillMaxLength} characters.",
                    name);
            }
        }

        return [.. values];
    }
}
