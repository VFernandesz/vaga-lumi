using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Tailoring;

/// <summary>
/// One tailored résumé for one job: asked for, then generated in the background.
/// </summary>
/// <remarks>
/// <para>
/// A row per generation, never overwritten. Asking again for the same job makes another row, so
/// "the PDF I sent them in March" stays answerable after the base résumé, the job's skills or this
/// code have all changed. That is also why <see cref="BaseVersion"/> is recorded when the request
/// is made rather than when the worker gets to it: what somebody asked to tailor is the résumé they
/// were looking at, and base versions never change, so the worker can load exactly that one.
/// </para>
/// <para>
/// The lifecycle is one step long. A row is born <see cref="TailoringStatus.Pending"/> and ends
/// <see cref="TailoringStatus.Ready"/> or <see cref="TailoringStatus.Failed"/>, once. There is no
/// retry on the same row: a generation that failed is a fact about that attempt, and asking again
/// is a new attempt with its own row.
/// </para>
/// <para>
/// Personal in the full sense — <see cref="IUserOwned"/>, so the global query filter and the
/// write-side ownership check both apply (security rule 3).
/// </para>
/// </remarks>
public sealed class TailoredResume : IUserOwned
{
    /// <summary>Long enough for any key the storage writes; a bound on the column.</summary>
    public const int FileKeyMaxLength = 200;

    /// <summary>Longer than any provider's model name; a bound on the column.</summary>
    public const int ModelMaxLength = 100;

    /// <summary>
    /// The longest pasted answer kept, in characters. The answer is also held to
    /// 64 KiB of UTF-8 before it gets here; this is the column's bound.
    /// </summary>
    public const int ManualAnswerMaxLength = 65_536;

    /// <summary>The length of a prompt's fingerprint: lowercase hexadecimal.</summary>
    public const int FingerprintLength = 16;

    private readonly List<SkillKey> _matched = [];

    private TailoredResume()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
    }

    private TailoredResume(
        Guid id,
        Guid userId,
        Guid jobId,
        int baseVersion,
        TailoringMethod method,
        DateTimeOffset at)
    {
        Id = id;
        UserId = userId;
        JobId = jobId;
        BaseVersion = baseVersion;
        Method = method;
        Status = TailoringStatus.Pending;
        RequestedAt = at;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid JobId { get; private set; }

    /// <summary>The base résumé version this was tailored from, fixed when it was asked for.</summary>
    public int BaseVersion { get; private set; }

    public TailoringMethod Method { get; private set; }

    public TailoringStatus Status { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>When it became ready or failed; <see langword="null"/> while it is pending.</summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>
    /// The tailored résumé that was printed, kept beside the PDF.
    /// </summary>
    /// <remarks>
    /// Stored rather than recomputed, for the reason the row exists at all: recomputing it later
    /// would use the job's skills and the rules as they are then, and could produce a document the
    /// PDF does not show.
    /// </remarks>
    public ResumeDocument? Document { get; private set; }

    /// <summary>The job's skills the résumé gave evidence of, in the job's order.</summary>
    public IReadOnlyList<SkillKey> Matched => _matched;

    public int? KeptBullets { get; private set; }

    public int? DroppedBullets { get; private set; }

    /// <summary>
    /// Where the PDF is, in the file storage. Chosen by the server, never by a request.
    /// </summary>
    public string? FileKey { get; private set; }

    public long? FileSize { get; private set; }

    public TailoringFailure? Failure { get; private set; }

    /// <summary>The model that reworded the lines; <see langword="null"/> for the rules mode.</summary>
    public string? Model { get; private set; }

    /// <summary>Tokens sent to the model, as the provider counted them or as estimated.</summary>
    public int? InputTokens { get; private set; }

    /// <summary>Tokens the model answered with, as the provider counted them or as estimated.</summary>
    public int? OutputTokens { get; private set; }

    /// <summary>
    /// Whether the token counts are an estimate, because the provider reported none. An estimate
    /// is still charged against the daily budget: a call is never counted as free.
    /// </summary>
    public bool TokensEstimated { get; private set; }

    /// <summary>How many printed lines are in the model's words rather than the person's.</summary>
    public int? RewrittenBullets { get; private set; }

    /// <summary>
    /// The answer the person pasted from their own assistant, kept only until the row ends;
    /// <see langword="null"/> for any other method and once the row is done.
    /// </summary>
    public string? ManualAnswer { get; private set; }

    /// <summary>
    /// The fingerprint of the prompt the pasted answer replies to, so the worker can tell whether
    /// the lines it would print are still the lines that were sent.
    /// </summary>
    public string? ManualFingerprint { get; private set; }

    /// <summary>
    /// Asks for a tailored résumé, to be generated in the background.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When there is no owner or no job, or the base version cannot be one.
    /// </exception>
    public static TailoredResume Request(
        Guid userId,
        Guid jobId,
        int baseVersion,
        TailoringMethod method,
        DateTimeOffset at)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A tailored résumé must belong to a user.", nameof(userId));
        }

        if (jobId == Guid.Empty)
        {
            throw new ArgumentException("A tailored résumé must be for a job.", nameof(jobId));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(baseVersion, ResumeVersion.FirstVersion);

        if (!Enum.IsDefined(method) || method == TailoringMethod.Manual)
        {
            // A manual row without its answer could never be generated; RequestManual makes one.
            throw new ArgumentOutOfRangeException(nameof(method), method, "Unknown tailoring method.");
        }

        // Version 7 from the timestamp, so one person's generations sort in the order they were
        // asked for — the same choice every other id here makes.
        return new TailoredResume(Guid.CreateVersion7(at), userId, jobId, baseVersion, method, at);
    }

    /// <summary>
    /// Records the generated résumé and where its PDF was written.
    /// </summary>
    /// <exception cref="InvalidOperationException">When this generation is not pending.</exception>
    /// <exception cref="ArgumentException">When the key is blank or too long, or the size is not positive.</exception>
    /// <param name="result">The résumé printed and what the tailoring did.</param>
    /// <param name="fileKey">Where the PDF was written.</param>
    /// <param name="fileSize">The PDF's size in bytes.</param>
    /// <param name="at">When it was finished.</param>
    /// <param name="rewrittenBullets">For a model row, how many lines are in the model's words.</param>
    /// <summary>
    /// Asks for a tailored résumé whose lines are reworded by the answer the person pasted from
    /// their own assistant, to be checked and generated in the background.
    /// </summary>
    public static TailoredResume RequestManual(
        Guid userId,
        Guid jobId,
        int baseVersion,
        string answer,
        string fingerprint,
        DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(answer);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(answer.Length, ManualAnswerMaxLength, nameof(answer));
        ArgumentNullException.ThrowIfNull(fingerprint);

        // PostgreSQL text cannot hold it, so it is refused here rather than by the database.
        if (answer.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("An answer cannot hold a NUL character.", nameof(answer));
        }

        if (fingerprint.Length != FingerprintLength || !fingerprint.All(char.IsAsciiHexDigitLower))
        {
            throw new ArgumentException("A fingerprint is 16 lowercase hexadecimal characters.", nameof(fingerprint));
        }

        var row = Request(userId, jobId, baseVersion, TailoringMethod.Rules, at);

        row.Method = TailoringMethod.Manual;
        row.ManualAnswer = answer;
        row.ManualFingerprint = fingerprint;

        return row;
    }

    public void Complete(
        TailoredDocument result,
        string fileKey,
        long fileSize,
        DateTimeOffset at,
        int? rewrittenBullets = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileKey);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fileKey.Length, FileKeyMaxLength, nameof(fileKey));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fileSize);

        EnsurePending();

        Status = TailoringStatus.Ready;
        Document = result.Document;
        _matched.Clear();
        _matched.AddRange(result.Matched);
        KeptBullets = result.Kept;
        DroppedBullets = result.Dropped;
        FileKey = fileKey;
        FileSize = fileSize;
        RewrittenBullets = rewrittenBullets;
        ManualAnswer = null;
        CompletedAt = at;
    }

    /// <summary>
    /// Records which model was asked and what the call cost, before the row ends either way.
    /// </summary>
    /// <remarks>
    /// Called whether or not the answer turns out usable: a malformed answer was still paid for,
    /// and the daily budget counts it.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// When this is not a pending model row.
    /// </exception>
    /// <exception cref="ArgumentException">When the model is unnamed or too long, or a count is negative.</exception>
    public void RecordModelUse(string model, int inputTokens, int outputTokens, bool estimated)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(model.Length, ModelMaxLength, nameof(model));
        ArgumentOutOfRangeException.ThrowIfNegative(inputTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(outputTokens);

        if (Method != TailoringMethod.Llm)
        {
            throw new InvalidOperationException("Only a model row records a model's use.");
        }

        EnsurePending();

        Model = model;
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        TokensEstimated = estimated;
    }

    /// <summary>
    /// Records that this generation will not produce a PDF, and why.
    /// </summary>
    /// <exception cref="InvalidOperationException">When this generation is not pending.</exception>
    public void Fail(TailoringFailure failure, DateTimeOffset at)
    {
        if (!Enum.IsDefined(failure))
        {
            throw new ArgumentOutOfRangeException(nameof(failure), failure, "Unknown failure.");
        }

        EnsurePending();

        Status = TailoringStatus.Failed;
        Failure = failure;
        ManualAnswer = null;
        CompletedAt = at;
    }

    /// <summary>
    /// Refuses a second ending. A generation that already became ready keeps the PDF it pointed at;
    /// one that failed stays a record of that attempt.
    /// </summary>
    private void EnsurePending()
    {
        if (Status != TailoringStatus.Pending)
        {
            throw new InvalidOperationException(
                $"This tailored résumé is already {Status}; it cannot end twice.");
        }
    }

    public override string ToString() => $"{Status} tailoring of v{BaseVersion}";
}

/// <summary>Where a tailored résumé is in its one-step life.</summary>
public enum TailoringStatus
{
    Pending = 1,
    Ready = 2,
    Failed = 3,
}

/// <summary>
/// How a résumé was tailored.
/// </summary>
/// <remarks>
/// Recorded per row, because the next change adds a model and the two produce different documents
/// from the same input: a PDF has to say which of them wrote it.
/// </remarks>
public enum TailoringMethod
{
    /// <summary>By the skill tags alone. See <see cref="ResumeTailor.ByRules"/>.</summary>
    Rules = 1,

    /// <summary>
    /// The rules' selection, with the kept lines reworded by a model and checked line by line. See
    /// <see cref="BulletRewriteCheck"/>.
    /// </summary>
    Llm = 2,

    /// <summary>
    /// The rules' selection, with the kept lines reworded by an answer the person pasted from their
    /// own assistant, checked line by line like a model's.
    /// </summary>
    Manual = 3,
}

/// <summary>Why a generation ended without a PDF.</summary>
/// <remarks>
/// There is no "the job is gone": the row holds a foreign key to the job, and the catalogue never
/// deletes one, so the state could not be reached and would only be a branch nobody can test.
/// </remarks>
public enum TailoringFailure
{
    /// <summary>
    /// The base version it was asked from is not there. A foreign key makes this unreachable today;
    /// it exists so that a row which somehow lost its version ends, rather than being tried again
    /// at every poll for ever.
    /// </summary>
    BaseResumeMissing = 1,

    /// <summary>
    /// The PDF could not be drawn. The document was valid, so in practice this is a character the
    /// embedded font has no glyph for — an emoji, or a script other than Latin, Greek or Cyrillic.
    /// </summary>
    RenderFailed = 2,

    /// <summary>The PDF was drawn but could not be written.</summary>
    StorageFailed = 3,

    /// <summary>
    /// The model could not be asked: the provider failed, timed out, or is no longer configured.
    /// </summary>
    ModelUnavailable = 4,

    /// <summary>
    /// The model answered, but not about exactly the lines it was given, or not in the shape asked
    /// for. None of the answer is used.
    /// </summary>
    ModelOutputInvalid = 5,

    /// <summary>
    /// The model answered, then something unexpected stopped the generation. The row ends rather
    /// than staying pending, because trying it again would pay for a second call.
    /// </summary>
    Interrupted = 6,

    /// <summary>
    /// A pasted answer replied to a prompt that no longer matches: the job or the résumé changed
    /// between the paste and the generation. Nothing of the answer is used.
    /// </summary>
    SelectionChanged = 7,
}
