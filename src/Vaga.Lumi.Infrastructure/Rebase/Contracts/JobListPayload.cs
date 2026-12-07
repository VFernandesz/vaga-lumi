using System.Text.Json.Serialization;

namespace Vaga.Lumi.Infrastructure.Rebase.Contracts;

/// <summary>
/// The envelope <c>GET /agent/jobs</c> returns.
/// </summary>
/// <remarks>
/// <para>
/// These types mirror the provider's JSON and nothing else: snake_case names, Portuguese field
/// names, string enumerations, and timestamps left as strings. They never leave the infrastructure
/// layer — <see cref="RebaseJobMapper"/> turns them into the application's own
/// <see cref="Application.Rebase.RebaseJob"/>.
/// </para>
/// <para>
/// Every scalar that is not a counter is nullable, including ones the OpenAPI document marks as
/// required. That is deliberate: a contract is a promise about a normal day, and this client has to
/// survive an abnormal one without throwing away a whole page of jobs. The mapper decides what a
/// missing value means, field by field.
/// </para>
/// <para>
/// Timestamps are strings for the same reason. Bound to <see cref="DateTimeOffset"/>, one
/// unparseable date anywhere in the array aborts the deserialization of the entire page; as a
/// string, it costs exactly one job's date.
/// </para>
/// <para>
/// Records, not classes, so a test can vary one field of a realistic payload with a <c>with</c>
/// expression instead of restating twenty. <see cref="JobPayload"/> pays for that with a
/// <c>ToString</c> override — see the note there.
/// </para>
/// </remarks>
internal sealed record JobListPayload
{
    [JsonPropertyName("data")]
    public IReadOnlyList<JobPayload>? Data { get; init; }

    [JsonPropertyName("meta")]
    public PagingPayload? Meta { get; init; }
}

/// <summary>The paging figures the provider reports alongside a page.</summary>
internal sealed record PagingPayload
{
    [JsonPropertyName("total")]
    public int Total { get; init; }

    [JsonPropertyName("pagina")]
    public int Page { get; init; }

    [JsonPropertyName("paginas")]
    public int Pages { get; init; }

    [JsonPropertyName("por_pagina")]
    public int PageSize { get; init; }
}

/// <summary>The company a job belongs to. Nullable in the provider's schema.</summary>
internal sealed record CompanyPayload
{
    [JsonPropertyName("slug")]
    public string? Slug { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }
}

/// <summary>
/// One job as the provider sends it. Fields this application does not use are left out; the
/// deserializer ignores what it has no property for, so adding one later is additive.
/// </summary>
internal sealed record JobPayload
{
    [JsonPropertyName("slug")]
    public string? Slug { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("company")]
    public CompanyPayload? Company { get; init; }

    [JsonPropertyName("location")]
    public string? Location { get; init; }

    [JsonPropertyName("hires_in_brazil")]
    public string? HiresInBrazil { get; init; }

    [JsonPropertyName("remote")]
    public bool? Remote { get; init; }

    [JsonPropertyName("work_mode")]
    public string? WorkMode { get; init; }

    [JsonPropertyName("remoto_comprovado")]
    public bool? RemoteVerified { get; init; }

    [JsonPropertyName("seniority")]
    public string? Seniority { get; init; }

    [JsonPropertyName("skills")]
    public IReadOnlyList<string?>? Skills { get; init; }

    [JsonPropertyName("skills_principais")]
    public IReadOnlyList<string?>? CoreSkills { get; init; }

    [JsonPropertyName("skills_diferenciais")]
    public IReadOnlyList<string?>? BonusSkills { get; init; }

    [JsonPropertyName("hiring_models")]
    public IReadOnlyList<string?>? HiringModels { get; init; }

    [JsonPropertyName("published_at")]
    public string? PublishedAt { get; init; }

    [JsonPropertyName("first_seen_at")]
    public string? FirstSeenAt { get; init; }

    [JsonPropertyName("closed_at")]
    public string? ClosedAt { get; init; }

    [JsonPropertyName("apply_url")]
    public string? ApplyUrl { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    /// <summary>
    /// The advert as Markdown. Present only when the request asks for <c>formato=markdown</c>,
    /// which this client always does.
    /// </summary>
    [JsonPropertyName("description_md")]
    public string? DescriptionMarkdown { get; init; }

    /// <summary>
    /// The advert as plain text, always present. Kept as a fallback for
    /// <see cref="DescriptionMarkdown"/>: losing the whole advert because one field stopped arriving
    /// would be a worse outcome than rendering plain text through the Markdown pipeline, where the
    /// only cost is a stray asterisk read as emphasis.
    /// </summary>
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("oculta")]
    public bool? Hidden { get; init; }

    /// <summary>
    /// Only the slug.
    /// </summary>
    /// <remarks>
    /// A record's generated <c>ToString</c> prints every property, which here would mean the whole
    /// advert. Nothing logs a payload today — every template in this namespace takes numbers — but
    /// this type is third-party content held in memory, and the cheapest way to keep it out of a
    /// log line is for the one method that formats it never to have held it.
    /// </remarks>
    public override string ToString() => $"JobPayload({Slug})";
}
