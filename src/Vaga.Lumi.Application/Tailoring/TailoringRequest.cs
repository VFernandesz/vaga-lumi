using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Application.Tailoring;

/// <summary>What asking for a tailored résumé came to.</summary>
public enum TailoringRequestOutcome
{
    /// <summary>A new generation is waiting for the worker.</summary>
    Queued = 1,

    /// <summary>One was already waiting for this job, and that one is the answer.</summary>
    AlreadyQueued = 2,

    /// <summary>There is no such job.</summary>
    JobNotFound = 3,

    /// <summary>There is no base résumé to tailor yet.</summary>
    NoBaseResume = 4,

    /// <summary>The daily limit is spent; see <see cref="TailoringRequest.RetryAt"/>.</summary>
    LimitReached = 5,

    /// <summary>A model was asked for, and this server has none configured.</summary>
    ModelNotConfigured = 6,

    /// <summary>The daily token budget is spent; see <see cref="TailoringRequest.RetryAt"/>.</summary>
    CostCapReached = 7,

    /// <summary>
    /// A pasted answer replied to a prompt that no longer matches: the job or the résumé changed
    /// since it was copied.
    /// </summary>
    SelectionChanged = 8,

    /// <summary>A pasted answer holds nothing in the shape the prompt asked for.</summary>
    AnswerUnreadable = 9,

    /// <summary>
    /// A pasted answer is in the shape asked for but not about exactly the lines sent: one is
    /// missing, repeated or extra, or the answer came from a chat about other lines.
    /// </summary>
    AnswerMismatch = 10,

    /// <summary>
    /// A request arrived while a generation of another kind for the job was still pending — a
    /// pasted answer, which no pending row holds, or a click for the other kind. A click for the
    /// pending row's own kind is answered with that row instead.
    /// </summary>
    StillGenerating = 11,
}

/// <summary>
/// What asking for a tailored résumé came to.
/// </summary>
/// <param name="Outcome">Which of the answers it was.</param>
/// <param name="Resume">The generation, when there is one to show.</param>
/// <param name="RetryAt">When the next request may be made, when the limit refused this one.</param>
public sealed record TailoringRequest(
    TailoringRequestOutcome Outcome,
    TailoredResume? Resume,
    DateTimeOffset? RetryAt)
{
    public static TailoringRequest Queued(TailoredResume resume) =>
        new(TailoringRequestOutcome.Queued, resume, null);

    public static TailoringRequest AlreadyQueued(TailoredResume resume) =>
        new(TailoringRequestOutcome.AlreadyQueued, resume, null);

    public static TailoringRequest JobNotFound { get; } =
        new(TailoringRequestOutcome.JobNotFound, null, null);

    public static TailoringRequest NoBaseResume { get; } =
        new(TailoringRequestOutcome.NoBaseResume, null, null);

    public static TailoringRequest LimitReached(DateTimeOffset retryAt) =>
        new(TailoringRequestOutcome.LimitReached, null, retryAt);

    public static TailoringRequest ModelNotConfigured { get; } =
        new(TailoringRequestOutcome.ModelNotConfigured, null, null);

    public static TailoringRequest CostCapReached(DateTimeOffset retryAt) =>
        new(TailoringRequestOutcome.CostCapReached, null, retryAt);

    public static TailoringRequest SelectionChanged { get; } =
        new(TailoringRequestOutcome.SelectionChanged, null, null);

    public static TailoringRequest AnswerUnreadable { get; } =
        new(TailoringRequestOutcome.AnswerUnreadable, null, null);

    public static TailoringRequest StillGenerating { get; } =
        new(TailoringRequestOutcome.StillGenerating, null, null);

    public static TailoringRequest AnswerMismatch { get; } =
        new(TailoringRequestOutcome.AnswerMismatch, null, null);
}

/// <summary>Whether a prompt for the manual mode could be built.</summary>
public enum ManualPromptStatus
{
    Ready = 1,
    JobNotFound = 2,
    NoBaseResume = 3,
}

/// <summary>The prompt to paste into one's own assistant, when there is one.</summary>
public sealed record ManualPromptLookup(ManualPromptStatus Status, ManualPrompt? Prompt)
{
    public static ManualPromptLookup JobNotFound { get; } = new(ManualPromptStatus.JobNotFound, null);

    public static ManualPromptLookup NoBaseResume { get; } = new(ManualPromptStatus.NoBaseResume, null);
}

/// <summary>
/// A generation waiting for the worker, with the job's skills it will be tailored against.
/// </summary>
/// <param name="Row">The tracked row.</param>
/// <param name="JobSkills">
/// The job's canonical skills. Never missing: the row's foreign key keeps the job there.
/// </param>
/// <param name="JobTitle">The job's title, for a model prompt.</param>
/// <param name="AdvertText">
/// The advert as plain text, already cut to <see cref="TailoringPrompt.AdvertMaxLength"/>;
/// <see langword="null"/> when the job has none.
/// </param>
public sealed record PendingTailoring(
    TailoredResume Row,
    IReadOnlyList<SkillKey> JobSkills,
    string JobTitle,
    string? AdvertText);

/// <summary>What one pass did for one account.</summary>
/// <param name="Ready">Generations that produced a PDF.</param>
/// <param name="Failed">Generations that ended without one.</param>
public readonly record struct TailoringReport(int Ready, int Failed)
{
    public bool IsEmpty => Ready == 0 && Failed == 0;
}

/// <summary>
/// Where a generation's PDF is written.
/// </summary>
/// <remarks>
/// Derived from the row's id and nothing else, so a generation that died between writing the file
/// and saving its row writes the same key when it runs again, and no request ever contributes a
/// character to a path. The file storage accepts this shape and refuses every other.
/// </remarks>
public static class TailoredFileKey
{
    public static string For(Guid id) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"tailored/{id:N}.pdf");
}
