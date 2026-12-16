using Vaga.Lumi.Application.Abstractions;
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
    private readonly TailoringPolicy _policy;
    private readonly TimeProvider _time;

    public TailoringDispatcher(
        ITailoringBacklog backlog,
        IResumeStore resumes,
        IResumeRenderer renderer,
        IFileStorage files,
        TailoringPolicy policy,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(backlog);
        ArgumentNullException.ThrowIfNull(resumes);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(time);

        _backlog = backlog;
        _resumes = resumes;
        _renderer = renderer;
        _files = files;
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

        foreach (var (row, jobSkills, _, _) in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var failure = await GenerateOneAsync(row, jobSkills, cancellationToken)
                .ConfigureAwait(false);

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
        TailoredResume row,
        IReadOnlyList<SkillKey> jobSkills,
        CancellationToken cancellationToken)
    {
        // The version recorded when the request was made, not the current one: what somebody asked
        // to tailor is the résumé they were looking at. Versions never change, so this is it.
        var version = await _resumes
            .GetAsync(row.BaseVersion, cancellationToken)
            .ConfigureAwait(false);

        if (version is null)
        {
            return TailoringFailure.BaseResumeMissing;
        }

        var tailored = ResumeTailor.ByRules(version.Document, jobSkills);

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

        row.Complete(tailored, key, pdf.Length, _time.GetUtcNow());

        return null;
    }
}
