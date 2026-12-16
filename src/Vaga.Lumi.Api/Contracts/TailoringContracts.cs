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
/// <param name="Method">
/// How it was tailored: <c>Rules</c>; <c>Llm</c> when a model reworded the lines; <c>Manual</c> when
/// an answer pasted from the person's own assistant did.
/// </param>
/// <param name="BaseVersion">The base résumé version it was tailored from.</param>
/// <param name="Matched">The job's skills the résumé showed evidence of, as skill keys.</param>
/// <param name="KeptBullets">Lines kept from the base résumé, once ready.</param>
/// <param name="DroppedBullets">Lines left out because they spoke only of other skills.</param>
/// <param name="FileSize">The PDF's size in bytes, once ready.</param>
/// <param name="Failure">Why it ended without a PDF, when it did.</param>
/// <param name="Model">The model that was asked, for a model-reworded résumé.</param>
/// <param name="RewrittenBullets">Lines the model reworded and the check kept, once ready.</param>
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
    string? Failure,
    string? Model,
    int? RewrittenBullets);

/// <summary>One person's tailored résumés for one job, newest first.</summary>
/// <param name="LlmAvailable">
/// Whether this server has a model configured, so a screen offers the model-reworded kind only
/// where asking for it can work.
/// </param>
public sealed record TailoredResumeListResponse(IReadOnlyList<TailoredResumeResponse> Items, bool LlmAvailable);

/// <summary>Asks for a tailored résumé. An empty body asks for the rules.</summary>
/// <param name="Method"><c>rules</c>, <c>llm</c> or <c>manual</c>; absent means <c>rules</c>.</param>
/// <param name="Answer">For <c>manual</c> only: what the person's assistant answered, as pasted.</param>
/// <param name="Fingerprint">For <c>manual</c> only: the fingerprint of the prompt it answers.</param>
public sealed record RequestTailoredResumeRequest(string? Method, string? Answer = null, string? Fingerprint = null)
{
    internal const string Rules = "rules";
    internal const string Llm = "llm";
    internal const string Manual = "manual";
}

/// <summary>The prompt to paste into one's own assistant, and the fingerprint to send back with the answer.</summary>
public sealed record ManualPromptResponse(string Prompt, string Fingerprint);
