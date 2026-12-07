using System.Globalization;
using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Infrastructure.Rebase.Contracts;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Turns the provider's payload into this application's own job records.
/// </summary>
/// <remarks>
/// <para>
/// This is where "everything from the API is untrusted input" (security rule 7) stops being a
/// principle and becomes code: every string is trimmed and bounded, every list is bounded and
/// de-duplicated, every enumeration falls back instead of throwing, and every URL is checked for
/// scheme and shape before it is kept.
/// </para>
/// <para>
/// The mapper is deliberately pure and static — no logger, no clock, no configuration. It takes a
/// payload and returns a page plus a count of what it refused; the caller does the logging. That
/// keeps every rule here testable without a host, which matters because these rules are the ones
/// an attacker-adjacent payload meets first.
/// </para>
/// <para>
/// It never throws on bad data. A payload that cannot be read at all returns <c>null</c>, and a
/// single unusable entry is counted rather than propagated: one malformed job must not cost the
/// other forty-nine on the page.
/// </para>
/// </remarks>
internal static class RebaseJobMapper
{
    /// <summary>
    /// The slug is the natural key and a unique index. It is the one field that is not truncated:
    /// two long slugs sharing a prefix would collapse into one row and silently overwrite
    /// each other, so an over-long slug costs the job instead.
    /// </summary>
    private const int SlugMaxLength = 200;

    private const int TitleMaxLength = 300;
    private const int CompanyNameMaxLength = 200;
    private const int CompanySlugMaxLength = 200;
    private const int LocationMaxLength = 200;

    /// <summary>
    /// A skill is a tag, not prose. Anything longer is not a skill that went slightly over, it is a
    /// different kind of value, so it is dropped rather than truncated into a plausible-looking one.
    /// </summary>
    private const int SkillMaxLength = 80;

    private const int MaxSkillsPerList = 100;

    /// <summary>
    /// Generous for an advert and still bounded. The sync writes this to a column and a later phase
    /// sends it to an LLM, so an unbounded field here is a cost ceiling as much as a storage one.
    /// </summary>
    private const int DescriptionMaxLength = 200_000;

    /// <summary>
    /// The de facto ceiling browsers and proxies apply. A URL longer than this is not useful to
    /// anyone, and this one is rendered as a link.
    /// </summary>
    private const int UrlMaxLength = 2048;

    /// <summary>
    /// Reads a page of jobs.
    /// </summary>
    /// <returns>
    /// The page, or <c>null</c> when the envelope itself is unusable. Null is not an empty page:
    /// the sync closes jobs it did not see, so "I could not read the answer" and "there are no
    /// jobs" must never arrive as the same value.
    /// </returns>
    public static RebaseJobPage? MapPage(JobListPayload? payload)
    {
        if (payload?.Data is not { } entries || payload.Meta is not { } meta)
        {
            return null;
        }

        var jobs = new List<RebaseJob>(entries.Count);
        var rejected = 0;

        foreach (var entry in entries)
        {
            if (MapJob(entry) is { } job)
            {
                jobs.Add(job);
            }
            else
            {
                rejected++;
            }
        }

        return new RebaseJobPage
        {
            Jobs = jobs,
            Total = Math.Max(meta.Total, 0),
            Page = Math.Max(meta.Page, 0),
            Pages = Math.Max(meta.Pages, 0),
            PageSize = Math.Max(meta.PageSize, 0),
            Rejected = rejected,
        };
    }

    /// <summary>
    /// Reads one job, or returns <c>null</c> if it cannot be identified.
    /// </summary>
    /// <remarks>
    /// Only two fields can cost an entry: a slug that cannot serve as a key, and a missing title.
    /// Everything else degrades — a bad date becomes no date, an unknown work mode becomes no work
    /// mode — because a job with a usable key and title is still worth showing to its reader.
    /// </remarks>
    internal static RebaseJob? MapJob(JobPayload? payload)
    {
        if (payload is null)
        {
            return null;
        }

        var slug = payload.Slug?.Trim();

        if (string.IsNullOrEmpty(slug) || slug.Length > SlugMaxLength)
        {
            return null;
        }

        var title = Bound(payload.Title, TitleMaxLength);

        if (title is null)
        {
            return null;
        }

        return new RebaseJob
        {
            Slug = slug,
            Title = title,
            CompanyName = Bound(payload.Company?.Name, CompanyNameMaxLength),
            CompanySlug = Bound(payload.Company?.Slug, CompanySlugMaxLength),
            Location = Bound(payload.Location, LocationMaxLength),
            HiringInBrazil = ReadHiringInBrazil(payload.HiresInBrazil),
            IsRemote = payload.Remote ?? false,
            WorkMode = ReadWorkMode(payload.WorkMode),
            RemoteVerified = payload.RemoteVerified ?? false,
            Seniority = ReadSeniority(payload.Seniority),
            Skills = ReadSkills(payload.Skills),
            CoreSkills = ReadSkills(payload.CoreSkills),
            BonusSkills = ReadSkills(payload.BonusSkills),
            HiringModels = ReadHiringModels(payload.HiringModels),
            PublishedAt = ReadTimestamp(payload.PublishedAt),
            FirstSeenAt = ReadTimestamp(payload.FirstSeenAt),
            ClosedAt = ReadTimestamp(payload.ClosedAt),
            ApplyUrl = ReadUrl(payload.ApplyUrl),
            SourceUrl = ReadUrl(payload.Url),
            DescriptionMarkdown = Bound(
                payload.DescriptionMarkdown ?? payload.Description,
                DescriptionMaxLength),
            Hidden = payload.Hidden ?? false,
        };
    }

    /// <summary>
    /// Trims, rejects blanks, and truncates to <paramref name="maxLength"/>.
    /// </summary>
    private static string? Bound(string? value, int maxLength)
    {
        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    /// <summary>
    /// Reads a tag list: trimmed, blanks and over-long entries dropped, de-duplicated without
    /// regard to case, and capped.
    /// </summary>
    /// <remarks>
    /// The cap is on the number kept, not a reason to reject the list: a provider sending two
    /// hundred skills for one job is odd, not hostile, and the first hundred are still the useful
    /// signal for scoring.
    /// </remarks>
    private static List<string> ReadSkills(IReadOnlyList<string?>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<string>(Math.Min(values.Count, MaxSkillsPerList));

        foreach (var value in values)
        {
            if (kept.Count == MaxSkillsPerList)
            {
                break;
            }

            var skill = value?.Trim();

            if (string.IsNullOrEmpty(skill) || skill.Length > SkillMaxLength)
            {
                continue;
            }

            if (seen.Add(skill))
            {
                kept.Add(skill);
            }
        }

        return kept;
    }

    private static List<RebaseHiringModel> ReadHiringModels(IReadOnlyList<string?>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        // Distinct keeps the first occurrence and its position, so a repeated "pj" collapses
        // without reordering what the provider sent.
        return
        [
            .. values
                .Select(ReadHiringModel)
                .Where(static model => model.HasValue)
                .Select(static model => model!.Value)
                .Distinct(),
        ];
    }

    private static RebaseHiringModel? ReadHiringModel(string? value) => Normalise(value) switch
    {
        "pj" => RebaseHiringModel.Pj,
        "eor" => RebaseHiringModel.Eor,
        "clt" => RebaseHiringModel.Clt,
        _ => null,
    };

    /// <summary>
    /// Reads the hiring-in-Brazil flag.
    /// </summary>
    /// <remarks>
    /// Unknown is both the provider's own third value and the fallback. That is safe here, and only
    /// here, because the two mean the same thing to a reader: nobody knows. A filter must therefore
    /// never treat Unknown as No.
    /// </remarks>
    private static RebaseHiringInBrazil ReadHiringInBrazil(string? value) => Normalise(value) switch
    {
        "yes" => RebaseHiringInBrazil.Yes,
        "no" => RebaseHiringInBrazil.No,
        _ => RebaseHiringInBrazil.Unknown,
    };

    private static RebaseWorkMode? ReadWorkMode(string? value) => Normalise(value) switch
    {
        "remote" => RebaseWorkMode.Remote,
        "hybrid" => RebaseWorkMode.Hybrid,
        "onsite" => RebaseWorkMode.Onsite,
        _ => null,
    };

    /// <summary>
    /// Reads the seniority, which the provider spells in Portuguese.
    /// </summary>
    /// <remarks>
    /// Both the accented spellings the API documents and their unaccented forms are accepted. Not
    /// for tidiness: the values travel as UTF-8 through a JSON reader, a container with
    /// <c>InvariantGlobalization</c> and a database, and a single mis-encoded hop would turn every
    /// "sênior" into no seniority at all. The unaccented arm costs one line and removes a whole
    /// class of silent data loss.
    /// </remarks>
    private static RebaseSeniority? ReadSeniority(string? value) => Normalise(value) switch
    {
        "júnior" or "junior" => RebaseSeniority.Junior,
        "pleno" => RebaseSeniority.Mid,
        "sênior" or "senior" => RebaseSeniority.Senior,
        "staff" => RebaseSeniority.Staff,
        "liderança" or "lideranca" => RebaseSeniority.Leadership,
        _ => null,
    };

    /// <summary>
    /// Lower-cases with the invariant culture, so the mapping does not depend on the host's locale.
    /// </summary>
    private static string? Normalise(string? value) =>
        value is null ? null : value.Trim().ToLowerInvariant();

    /// <summary>
    /// Reads a timestamp, or nothing.
    /// </summary>
    /// <remarks>
    /// <see cref="DateTimeStyles.AssumeUniversal"/> settles what an offset-less timestamp means.
    /// The provider documents ISO 8601 with an offset, so this arm should never run; when it does,
    /// reading the value as UTC is wrong by at most the provider's offset, whereas the alternative —
    /// assuming the host's local time — is wrong by a different amount on every machine, which is
    /// the harder bug to see.
    /// </remarks>
    private static DateTimeOffset? ReadTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    /// <summary>
    /// Keeps a URL only if it is absolute and http(s).
    /// </summary>
    /// <remarks>
    /// The scheme check is the point. These URLs are rendered as links, so a <c>javascript:</c> or
    /// <c>data:</c> value arriving from a third party and reaching an <c>href</c> is stored XSS.
    /// Rejecting it here means the front end is not the only thing standing between the provider's
    /// data and the DOM. Nothing fetches these server-side (security rule 8), so this is not an
    /// SSRF guard and does not try to be one.
    /// </remarks>
    private static string? ReadUrl(string? value)
    {
        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > UrlMaxLength)
        {
            return null;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp
            ? trimmed
            : null;
    }
}
