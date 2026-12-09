using Microsoft.AspNetCore.Mvc;
using Vaga.Lumi.Application.Resumes;
using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// A whole résumé as somebody submitted it.
/// </summary>
/// <remarks>
/// <para>
/// The résumé is sent whole rather than patched field by field, for the reason the profile is: a
/// screen that edits a résumé shows all of it at once, so a partial update would have to guess
/// whether a missing job was deleted or merely not sent — and guessing wrong silently destroys what
/// somebody spent an evening typing. Sending the whole thing is also what makes the save
/// idempotent, which is what lets the store answer whether this is a new version at all.
/// </para>
/// <para>
/// Every member is nullable even where the domain requires it. A contract that refused to bind a
/// missing name would answer 400 with a framework message about JSON; binding it as null lets the
/// validator answer 400 naming the field, in the same shape as every other refusal here.
/// </para>
/// </remarks>
public sealed record SaveResumeRequest
{
    public SaveResumeHeaderRequest? Header { get; init; }

    public string? Summary { get; init; }

    public IReadOnlyList<SaveResumeExperienceRequest?>? Experience { get; init; }

    public IReadOnlyList<SaveResumeEducationRequest?>? Education { get; init; }

    /// <summary>
    /// Skill names as typed. The server canonicalises them, so <c>.NET Core</c> and <c>dotnet</c>
    /// are the same skill and sending both is refused rather than printed twice.
    /// </summary>
    public IReadOnlyList<string?>? Skills { get; init; }
}

/// <inheritdoc cref="ResumeHeader"/>
public sealed record SaveResumeHeaderRequest
{
    public string? FullName { get; init; }

    public string? Headline { get; init; }

    public string? Location { get; init; }

    public string? Email { get; init; }

    public string? Phone { get; init; }
}

/// <summary>One job, with its period as two <c>yyyy-MM</c> strings.</summary>
/// <remarks>
/// Strings rather than dates, because the value has no day. A <c>date</c> on the wire would make
/// every client invent one, and the one it invents would end up printed.
/// </remarks>
public sealed record SaveResumeExperienceRequest
{
    public string? Company { get; init; }

    public string? Role { get; init; }

    public string? Start { get; init; }

    /// <summary><see langword="null"/> for the job somebody is still in.</summary>
    public string? End { get; init; }

    public IReadOnlyList<SaveResumeBulletRequest?>? Bullets { get; init; }
}

/// <inheritdoc cref="ResumeBullet"/>
public sealed record SaveResumeBulletRequest
{
    public string? Text { get; init; }

    /// <summary>The skills this line is evidence of, as typed. May be empty.</summary>
    public IReadOnlyList<string?>? Skills { get; init; }
}

/// <inheritdoc cref="ResumeEducation"/>
public sealed record SaveResumeEducationRequest
{
    public string? Institution { get; init; }

    public string? Course { get; init; }

    public string? Start { get; init; }

    public string? End { get; init; }
}

/// <summary>
/// The version list's query string.
/// </summary>
/// <remarks>
/// Nullable numbers rather than defaults, for the reason <see cref="JobListRequest"/> gives: a
/// query string is text, and <c>?page=zero</c> should be a 400 naming the field rather than page
/// one. The defaults live on <see cref="ResumeHistoryQuery"/>, which is also what enforces them.
/// </remarks>
public sealed record ResumeHistoryRequest
{
    [FromQuery(Name = "page")]
    public int? Page { get; init; }

    [FromQuery(Name = "pageSize")]
    public int? PageSize { get; init; }

    /// <summary>
    /// Reads a request the validator has already approved.
    /// </summary>
    /// <remarks>
    /// The query object's setters bound these again, which is not redundancy worth removing: this
    /// conversion is the only place the two meet, and a bound enforced in the type cannot be
    /// skipped by a caller that forgot the validator.
    /// </remarks>
    public ResumeHistoryQuery ToQuery() => new()
    {
        Page = Page ?? 1,
        PageSize = PageSize ?? ResumeHistoryQuery.DefaultPageSize,
    };
}

/// <summary>
/// One version of a résumé, whole.
/// </summary>
/// <param name="Version">The number, counted per user from 1.</param>
/// <param name="IsCurrent">
/// Whether this is the newest. Sent rather than left to the client to work out, because a client
/// reading one version has nothing to compare it with.
/// </param>
/// <param name="CreatedAt">When it was saved. There is no updated-at: a version is never updated.</param>
public sealed record ResumeResponse(
    int Version,
    bool IsCurrent,
    DateTimeOffset CreatedAt,
    ResumeHeaderResponse Header,
    string? Summary,
    IReadOnlyList<ResumeExperienceResponse> Experience,
    IReadOnlyList<ResumeEducationResponse> Education,
    IReadOnlyList<ResumeSkillResponse> Skills);

/// <inheritdoc cref="ResumeHeader"/>
public sealed record ResumeHeaderResponse(
    string FullName,
    string? Headline,
    string? Location,
    string? Email,
    string? Phone);

/// <inheritdoc cref="ResumeExperience"/>
public sealed record ResumeExperienceResponse(
    string Company,
    string Role,
    string Start,
    string? End,
    IReadOnlyList<ResumeBulletResponse> Bullets);

/// <summary>
/// One line, with the canonical keys it is tagged with.
/// </summary>
/// <remarks>
/// The keys travel as canonical values rather than as display names, the way the profile's do: a
/// screen that offers to tag a line needs to know how the server spelled what is already there.
/// </remarks>
public sealed record ResumeBulletResponse(string Text, IReadOnlyList<string> Skills);

/// <inheritdoc cref="ResumeEducation"/>
public sealed record ResumeEducationResponse(
    string Institution,
    string Course,
    string Start,
    string? End);

/// <summary>One printed skill, with the key beside the name.</summary>
public sealed record ResumeSkillResponse(string Key, string DisplayName);

/// <summary>
/// One page of somebody's versions, newest first, without the documents.
/// </summary>
/// <remarks>
/// <paramref name="Total"/> is counted before the page is cut, so a screen can say how many
/// versions there are rather than how many it was handed.
/// </remarks>
public sealed record ResumeHistoryResponse(
    IReadOnlyList<ResumeSummaryResponse> Versions,
    int Total,
    int Page,
    int PageSize);

/// <inheritdoc cref="ResumeSummary"/>
public sealed record ResumeSummaryResponse(
    int Version,
    string FullName,
    string? Headline,
    int ExperienceCount,
    int SkillCount,
    bool IsCurrent,
    DateTimeOffset CreatedAt);
