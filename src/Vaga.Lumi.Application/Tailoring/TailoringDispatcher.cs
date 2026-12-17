using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Application.Tailoring;

/// <summary>
/// Generates the current user's pending tailored résumés.
/// </summary>
/// <remarks>
/// <para>
/// Each generation is saved as soon as it ends, rather than once at the end of the batch the way
/// the interest outbox does. A delivery is a cheap call to repeat; a generation is a render and a
/// file, and a later row throwing should not cost the earlier ones the work they finished.
/// </para>
/// <para>
/// Repeating is safe all the same. The file key comes from the row's id, so a generation that
/// died after writing its PDF and before saving its row writes the same file when the next pass
/// picks the row up again.
/// </para>
/// </remarks>
public sealed class TailoringDispatcher
{
    private readonly ITailoringBacklog _backlog;
    private readonly IResumeStore _resumes;
    private readonly IResumeRenderer _renderer;
    private readonly IFileStorage _files;
    private readonly IBulletRewriter _rewriter;
    private readonly TailoringPolicy _policy;
    private readonly TimeProvider _time;

    public TailoringDispatcher(
        ITailoringBacklog backlog,
        IResumeStore resumes,
        IResumeRenderer renderer,
        IFileStorage files,
        IBulletRewriter rewriter,
        TailoringPolicy policy,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(backlog);
        ArgumentNullException.ThrowIfNull(resumes);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(rewriter);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(time);

        _backlog = backlog;
        _resumes = resumes;
        _renderer = renderer;
        _files = files;
        _rewriter = rewriter;
        _policy = policy;
        _time = time;
    }

    /// <summary>Generates what is waiting, up to the batch size.</summary>
    public async Task<TailoringReport> GenerateAsync(CancellationToken cancellationToken)
    {
        var pending = await _backlog
            .ListPendingAsync(_policy.BatchSize, cancellationToken)
            .ConfigureAwait(false);

        var ready = 0;
        var failed = 0;

        foreach (var item in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var row = item.Row;
            TailoringFailure? failure;

            try
            {
                failure = await GenerateOneAsync(item, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException
                && row.Method == TailoringMethod.Llm
                && row.Model is not null)
            {
                // The model was asked and paid for. Left pending, the row would be asked again at
                // every pass, so it ends here with its usage saved, and the error still reaches
                // the runner to be logged.
                row.Fail(TailoringFailure.Interrupted, _time.GetUtcNow());
                await _backlog.SaveAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            if (failure is { } reason)
            {
                row.Fail(reason, _time.GetUtcNow());
                failed++;
            }
            else
            {
                ready++;
            }

            await _backlog.SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        return new TailoringReport(ready, failed);
    }

    /// <summary>
    /// Generates one, completing its row, or answers why it could not.
    /// </summary>
    private async Task<TailoringFailure?> GenerateOneAsync(
        PendingTailoring pending,
        CancellationToken cancellationToken)
    {
        var row = pending.Row;

        // The version recorded when the request was made, not the current one: what somebody asked
        // to tailor is the résumé they were looking at. Versions never change, so this is it.
        var version = await _resumes
            .GetAsync(row.BaseVersion, cancellationToken)
            .ConfigureAwait(false);

        if (version is null)
        {
            return TailoringFailure.BaseResumeMissing;
        }

        var tailored = ResumeTailor.ByRules(version.Document, pending.JobSkills);
        int? rewritten = null;

        if (row.Method == TailoringMethod.Llm)
        {
            var (reworded, count, failure) = await RewordAsync(pending, tailored.Document, cancellationToken)
                .ConfigureAwait(false);

            if (failure is not null)
            {
                return failure;
            }

            tailored = tailored with { Document = reworded! };
            rewritten = count;
        }
        else if (row.Method == TailoringMethod.Manual)
        {
            var (reworded, count, failure) = FromPastedAnswer(pending, tailored.Document);

            if (failure is not null)
            {
                return failure;
            }

            tailored = tailored with { Document = reworded! };
            rewritten = count;
        }

        byte[] pdf;

        try
        {
            pdf = _renderer.Render(tailored.Document);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException
            and not OperationCanceledException)
        {
            // Caught whole: whatever the drawing library throws for one document is about that
            // document, and the next row in the batch deserves its turn. The renderer logs the
            // exception's type; this row records that it failed.
            return TailoringFailure.RenderFailed;
        }

        var key = TailoredFileKey.For(row.Id);

        try
        {
            await _files.WriteAsync(key, pdf, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A full or unwritable volume. Anything else is not a storage condition and is left to
            // reach the runner, which logs it and keeps the row pending for the next pass.
            return TailoringFailure.StorageFailed;
        }

        row.Complete(tailored, key, pdf.Length, _time.GetUtcNow(), rewritten);

        return null;
    }

    /// <summary>
    /// Asks the model to reword the lines the rules kept, and keeps only what passes the check.
    /// </summary>
    /// <remarks>
    /// The rules' document is the input, so the model sees only the lines that are about to be
    /// printed, and everything but their text — companies, roles, dates, tags — is copied from that
    /// document rather than taken from the answer. What the call cost is recorded before anything
    /// is decided about the answer: an unusable answer was still paid for.
    /// </remarks>
    private async Task<(ResumeDocument? Document, int Rewritten, TailoringFailure? Failure)> RewordAsync(
        PendingTailoring pending,
        ResumeDocument selected,
        CancellationToken cancellationToken)
    {
        if (!_rewriter.IsConfigured)
        {
            return (null, 0, TailoringFailure.ModelUnavailable);
        }

        var sent = BulletIds.Enumerate(selected);
        var prompt = TailoringPrompt.Build(pending.JobTitle, pending.JobSkills, pending.AdvertText, sent);

        var result = await _rewriter.RewriteAsync(prompt, cancellationToken).ConfigureAwait(false);

        pending.Row.RecordModelUse(
            result.Model,
            result.Usage.InputTokens,
            result.Usage.OutputTokens,
            result.Usage.Estimated);

        if (result.Status != BulletRewriteStatus.Answered || result.Answer is null)
        {
            return (null, 0, TailoringFailure.ModelUnavailable);
        }

        return Apply(selected, sent, RewriteAnswer.Parse(result.Answer), pending.JobSkills, tag: null);
    }

    /// <summary>
    /// Rewords the lines the rules kept with the answer the person pasted from their own assistant.
    /// </summary>
    /// <remarks>
    /// The prompt is rebuilt from what the row is generated against now and its fingerprint
    /// compared with the one the answer was pasted for: the job may have been synced between the
    /// paste and this pass, and an answer about other lines must never be printed against these.
    /// The ids carry the tag of these lines' text (<see cref="BulletIds.TagFor"/>), so an answer
    /// copied from a chat about other lines does not name them.
    /// </remarks>
    private static (ResumeDocument? Document, int Rewritten, TailoringFailure? Failure) FromPastedAnswer(
        PendingTailoring pending,
        ResumeDocument selected)
    {
        var tag = BulletIds.TagFor(selected);
        var sent = BulletIds.Enumerate(selected, tag);
        var prompt = ManualPrompt.For(pending.JobTitle, pending.JobSkills, pending.AdvertText, sent);

        if (pending.Row.ManualFingerprint is not { } fingerprint || !ManualPrompt.Matches(fingerprint, prompt))
        {
            return (null, 0, TailoringFailure.SelectionChanged);
        }

        var answered = pending.Row.ManualAnswer is { } answer
            ? RewriteAnswer.Parse(RewriteAnswer.Extract(answer))
            : null;

        return Apply(selected, sent, answered, pending.JobSkills, tag);
    }

    /// <summary>Keeps what of an answer passes the check, for a model's answer and a pasted one alike.</summary>
    private static (ResumeDocument? Document, int Rewritten, TailoringFailure? Failure) Apply(
        ResumeDocument selected,
        IReadOnlyList<SentBullet> sent,
        IReadOnlyList<RewriteLine>? answered,
        IReadOnlyList<SkillKey> jobSkills,
        string? tag)
    {
        if (answered is null)
        {
            return (null, 0, TailoringFailure.ModelOutputInvalid);
        }

        var checkedLines = BulletRewriteCheck.Check(sent, answered, jobSkills);

        if (!checkedLines.IsValid)
        {
            return (null, 0, TailoringFailure.ModelOutputInvalid);
        }

        return (BulletIds.Replace(selected, checkedLines.TextById, tag), checkedLines.Rewritten, null);
    }
}
