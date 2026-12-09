using Microsoft.AspNetCore.Mvc;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// The job list's query string.
/// </summary>
/// <remarks>
/// <para>
/// Every field is a string or a nullable number, deliberately: a query string is text, and a
/// parameter that failed to bind would otherwise arrive as a silent default. <c>level=plenno</c>
/// should be a 400 naming the field, not a page of every seniority.
/// </para>
/// <para>
/// The names are the API's, in English like the rest of the code. The screen's own URL is in
/// Portuguese (<c>?nota=70&amp;nivel=pleno</c>) and translates on its way here, which keeps a
/// shareable link readable to the person sharing it without putting a second language in the
/// contract.
/// </para>
/// </remarks>
public sealed record JobListRequest
{
    [FromQuery(Name = "page")]
    public int? Page { get; init; }

    [FromQuery(Name = "pageSize")]
    public int? PageSize { get; init; }

    [FromQuery(Name = "minScore")]
    public int? MinScore { get; init; }

    /// <summary>A canonical skill key, as the profile and the score report them.</summary>
    [FromQuery(Name = "skill")]
    public string? Skill { get; init; }

    [FromQuery(Name = "level")]
    public string? Level { get; init; }

    [FromQuery(Name = "contract")]
    public string? Contract { get; init; }

    /// <summary>
    /// <c>open</c>, <c>closed</c> or <c>all</c>. Absent means <c>open</c>: a reader who has not
    /// touched this wants the jobs they can still apply to, and one who clears it wants everything.
    /// </summary>
    [FromQuery(Name = "status")]
    public string? Status { get; init; }

    /// <summary>
    /// <c>true</c> to include the jobs this reader hid. Absent or <c>false</c> leaves them out.
    /// </summary>
    /// <remarks>
    /// A word rather than a <c>bool?</c>, for the reason this record's remarks give. A bool here
    /// would make <c>?includeHidden=yes</c> a framework binding failure — a 400 without a field
    /// name, shaped unlike every other refusal from this endpoint — and <c>?includeHidden=0</c> a
    /// silent false that happens to be right for the wrong reason.
    /// </remarks>
    [FromQuery(Name = "includeHidden")]
    public string? IncludeHidden { get; init; }
}

/// <summary>One page of the list, as the wire sees it.</summary>
public sealed record JobListResponse(
    IReadOnlyList<JobSummaryResponse> Items,
    int Total,
    int Page,
    int PageSize);

/// <summary>
/// One card. No advert: that is the detail route's, and a page of twenty would otherwise carry
/// megabytes of Markdown to draw twenty headings.
/// </summary>
public sealed record JobSummaryResponse(
    string Slug,
    string Title,
    string? CompanyName,
    string? Location,
    string? Seniority,
    IReadOnlyList<string> HiringModels,
    string Status,
    DateTimeOffset? PublishedAt,
    JobMatchResponse? Match,
    JobInterestResponse Interest);

/// <summary>
/// The score and its reason.
/// </summary>
/// <param name="Value">0 to 100.</param>
/// <param name="SkillsUnknown">
/// Whether the skills half was a neutral 50 rather than a measurement. Sent so the screen can say
/// "not measured" instead of presenting the number as one.
/// </param>
/// <param name="Matched">Display names of the job's skills the profile holds.</param>
/// <param name="Missing">Display names of the ones it does not.</param>
public sealed record JobMatchResponse(
    int Value,
    bool SkillsUnknown,
    IReadOnlyList<string> Matched,
    IReadOnlyList<string> Missing);

/// <summary>
/// Reads the query string's words. Each one answers "is this a value" without throwing, so the
/// validator can refuse it with a message and the mapper can trust it afterwards.
/// </summary>
internal static class JobWire
{
    /// <summary>The word that clears the status filter rather than setting it.</summary>
    public const string EveryStatus = "all";

    /// <summary>The two words a flag accepts, as this API spells them.</summary>
    public static readonly string[] FlagWords = ["true", "false"];

    public static bool TryReadSeniority(string? value, out JobSeniority seniority) =>
        TryRead(value, out seniority);

    public static bool TryReadHiringModel(string? value, out JobHiringModel model) =>
        TryRead(value, out model);

    public static bool TryReadStatus(string? value, out JobStatus status) =>
        TryRead(value, out status);

    /// <summary>The words an enum filter accepts, in the spelling the API answers with.</summary>
    public static string[] NamesOf<T>()
        where T : struct, Enum => Names<T>.All;

    /// <summary>
    /// A word from the vocabulary, and only a word.
    /// </summary>
    /// <remarks>
    /// <c>Enum.TryParse</c> alone would take two kinds of input this contract does not offer. A
    /// number outside the enum — <c>?level=99</c> — it accepts and <c>Enum.IsDefined</c> then
    /// refuses. A number inside it — <c>?level=1</c> — passes both, and filters by whichever
    /// member happens to sit at that position: an implementation detail promoted to a public
    /// contract, and one that would quietly change the meaning of a saved link the day the enum
    /// is reordered. So the word is matched against the names, which makes the check on the parsed
    /// value redundant rather than load-bearing.
    /// </remarks>
    private static bool TryRead<T>(string? value, out T parsed)
        where T : struct, Enum
    {
        parsed = default;

        return value is not null
            && Array.Exists(Names<T>.All, name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase))
            && Enum.TryParse(value, ignoreCase: true, out parsed);
    }

    /// <summary>The names of one enum, read once.</summary>
    private static class Names<T>
        where T : struct, Enum
    {
        public static readonly string[] All = Enum.GetNames<T>();
    }

    /// <summary>Whether a flag's word is one of the two this API accepts.</summary>
    public static bool IsFlagWord(string? value) =>
        Array.Exists(FlagWords, word => string.Equals(word, value, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether the status word is one this API accepts, <see cref="EveryStatus"/> included.
    /// </summary>
    public static bool IsStatusWord(string? value) =>
        string.Equals(value, EveryStatus, StringComparison.OrdinalIgnoreCase)
        || TryReadStatus(value, out _);

    /// <summary>
    /// Turns a validated request into the application's query.
    /// </summary>
    /// <remarks>
    /// The throws here mirror the profile mapper's: every value has been checked by the validator,
    /// so reaching one means the validator and this method have drifted apart — a bug, for which a
    /// 500 is the right answer, and better than a filter silently dropped from a shared link.
    /// </remarks>
    public static JobListQuery ToQuery(JobListRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new JobListQuery
        {
            Page = request.Page ?? 1,
            PageSize = request.PageSize ?? JobListQuery.DefaultPageSize,
            MinimumScore = request.MinScore,
            Skill = ReadSkill(request.Skill),
            Seniority = ReadSeniority(request.Level),
            HiringModel = ReadHiringModel(request.Contract),
            Status = ReadStatus(request.Status),
            IncludeHidden = ReadFlag(request.IncludeHidden),
        };
    }

    /// <summary>A flag's word, absent meaning false.</summary>
    private static bool ReadFlag(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return IsFlagWord(value)
            ? bool.Parse(value)
            : throw new InvalidOperationException($"'{value}' is not true or false.");
    }

    private static SkillKey? ReadSkill(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return SkillKey.TryFrom(value, out var key)
            ? key
            : throw new InvalidOperationException($"'{value}' is not a usable skill.");
    }

    /// <summary>
    /// Absent means open, and <c>all</c> means no filter at all — which is why this cannot be the
    /// generic reader below: here a missing value and a cleared one are different answers.
    /// </summary>
    private static JobStatus? ReadStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return JobStatus.Open;
        }

        if (string.Equals(value, EveryStatus, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return TryReadStatus(value, out var status)
            ? status
            : throw new InvalidOperationException($"'{value}' is not a job status.");
    }

    private static JobSeniority? ReadSeniority(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return TryReadSeniority(value, out var seniority)
            ? seniority
            : throw new InvalidOperationException($"'{value}' is not a seniority.");
    }

    private static JobHiringModel? ReadHiringModel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return TryReadHiringModel(value, out var model)
            ? model
            : throw new InvalidOperationException($"'{value}' is not a hiring model.");
    }
}

/// <summary>
/// One job in full.
/// </summary>
/// <remarks>
/// <paramref name="DescriptionMarkdown"/> is the only field here that was written by somebody
/// outside this system. It has been through the sanitiser (<c>docs/adr/0013</c>) and is still
/// Markdown, never HTML: the screen renders it with <c>react-markdown</c> and
/// <c>rehype-sanitize</c>, so the one API that could turn a mistake in a sanitiser into script on
/// our own origin is never reached for.
/// </remarks>
public sealed record JobDetailResponse(
    string Slug,
    string Title,
    string? CompanyName,
    string? CompanySlug,
    string? Location,
    string HiringInBrazil,
    bool IsRemote,
    string? WorkMode,
    bool RemoteVerified,
    string? Seniority,
    IReadOnlyList<JobSkillResponse> Skills,
    IReadOnlyList<string> HiringModels,
    string Status,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ClosedAt,
    string? SourceUrl,
    string? ApplyUrl,
    string? DescriptionMarkdown,
    JobMatchDetailResponse? Match,
    JobInterestResponse Interest);

/// <summary>A skill the job asks for, and how much it said it mattered.</summary>
public sealed record JobSkillResponse(string Name, string Importance);

/// <summary>
/// What this reader has decided about a job.
/// </summary>
/// <remarks>
/// <para>
/// The same shape in three places — each card, the job page, and the answer to each of the four
/// action routes — so a screen that has just hidden a job can replace what it was showing with what
/// it got back, rather than reconstructing it. Never null and never absent: a job nobody has
/// decided anything about is two falses, which is also what an undone decision leaves behind.
/// </para>
/// <para>
/// <paramref name="Sync"/> is about hiding and nothing else, because hiding is the only decision
/// forwarded to the provider. It is sent rather than kept internal so a screen can stop claiming
/// something happened that did not: a job hidden here and still showing in the Rebase panel is a
/// difference the person is going to notice, and a button that lied about it is worse than one
/// that says it could not.
/// </para>
/// </remarks>
/// <param name="Tracked">Whether the reader is following the job.</param>
/// <param name="TrackedAt">When following started, or <see langword="null"/>.</param>
/// <param name="Hidden">Whether the job is hidden from their list.</param>
/// <param name="HiddenAt">When it was hidden, or <see langword="null"/>.</param>
/// <param name="Sync">
/// <c>Settled</c>, <c>Pending</c> or <c>Failed</c> — whether the provider has been told.
/// </param>
/// <param name="SyncFailure">
/// Why the last attempt to tell it failed, or <see langword="null"/> when none has. Present while
/// <paramref name="Sync"/> is still <c>Pending</c> too, which is a retry in progress rather than a
/// problem.
/// </param>
public sealed record JobInterestResponse(
    bool Tracked,
    DateTimeOffset? TrackedAt,
    bool Hidden,
    DateTimeOffset? HiddenAt,
    string Sync,
    string? SyncFailure);

/// <summary>
/// The score with every part that produced it.
/// </summary>
/// <remarks>
/// The parts are sent rather than only the total so the page can show the arithmetic. A score
/// nobody can check is a number people learn to ignore, which is the one outcome that would make
/// the whole feature pointless.
/// </remarks>
public sealed record JobMatchDetailResponse(
    int Value,
    int SkillsScore,
    int SeniorityAdjustment,
    int HiringModelAdjustment,
    bool SkillsUnknown,
    int AlgorithmVersion,
    DateTimeOffset ComputedAt,
    IReadOnlyList<JobSkillResponse> Matched,
    IReadOnlyList<JobSkillResponse> Missing);
