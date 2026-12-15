namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// One tailored résumé, as the job page shows it.
/// </summary>
/// <remarks>
/// No file key and no document. The key is the server's business — the PDF is reached through
/// <c>/tailored-resumes/{id}/pdf</c>, which checks ownership through the row — and the document is
/// what the PDF already shows; sending it as JSON too would double the payload of a list a screen
/// polls.
/// </remarks>
/// <param name="Status"><c>Pending</c>, <c>Ready</c> or <c>Failed</c>.</param>
/// <param name="Method">How it was tailored. <c>Rules</c> for now.</param>
/// <param name="BaseVersion">The base résumé version it was tailored from.</param>
/// <param name="Matched">The job's skills the résumé showed evidence of, as skill keys.</param>
/// <param name="KeptBullets">Lines kept from the base résumé, once ready.</param>
/// <param name="DroppedBullets">Lines left out because they spoke only of other skills.</param>
/// <param name="FileSize">The PDF's size in bytes, once ready.</param>
/// <param name="Failure">Why it ended without a PDF, when it did.</param>
public sealed record TailoredResumeResponse(
    Guid Id,
    string Status,
    string Method,
    int BaseVersion,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<string> Matched,
    int? KeptBullets,
    int? DroppedBullets,
    long? FileSize,
    string? Failure);

/// <summary>One person's tailored résumés for one job, newest first.</summary>
public sealed record TailoredResumeListResponse(IReadOnlyList<TailoredResumeResponse> Items);
