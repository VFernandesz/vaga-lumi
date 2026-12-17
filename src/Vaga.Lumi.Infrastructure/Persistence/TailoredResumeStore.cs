using System.Buffers.Binary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Infrastructure.Persistence;

internal sealed class TailoredResumeStore : ITailoredResumeStore
{
    private readonly AppDbContext _context;
    private readonly ICurrentUser _currentUser;
    private readonly TailoringPolicy _policy;
    private readonly LlmPolicy _llm;
    private readonly IMarkdownSanitizer _sanitizer;
    private readonly TimeProvider _time;

    public TailoredResumeStore(
        AppDbContext context,
        ICurrentUser currentUser,
        TailoringPolicy policy,
        LlmPolicy llm,
        IMarkdownSanitizer sanitizer,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(llm);
        ArgumentNullException.ThrowIfNull(sanitizer);
        ArgumentNullException.ThrowIfNull(time);

        _context = context;
        _currentUser = currentUser;
        _policy = policy;
        _llm = llm;
        _sanitizer = sanitizer;
        _time = time;
    }

    public async Task<TailoringRequest> RequestAsync(
        string slug,
        TailoringMethod method,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(slug);

        if (!Enum.IsDefined(method))
        {
            throw new ArgumentOutOfRangeException(nameof(method), method, "Unknown tailoring method.");
        }

        if (method == TailoringMethod.Manual)
        {
            throw new ArgumentOutOfRangeException(
                nameof(method),
                method,
                "A manual request carries an answer and goes through RequestManualAsync.");
        }

        var jobId = await JobIdAsync(slug, cancellationToken).ConfigureAwait(false);

        if (jobId is not { } job)
        {
            return TailoringRequest.JobNotFound;
        }

        await using var transaction = await SerialiseAsync(cancellationToken).ConfigureAwait(false);

        var now = _time.GetUtcNow();
        var since = now - TailoringPolicy.Window;

        if (await GuardAsync(job, now, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            // A second click gets its own row back; a click for another kind does not get a row
            // it did not ask for, passed off as the one it did.
            return refused.Outcome == TailoringRequestOutcome.AlreadyQueued && refused.Resume!.Method != method
                ? TailoringRequest.StillGenerating
                : refused;
        }

        if (method == TailoringMethod.Llm)
        {
            if (!_llm.Enabled)
            {
                return TailoringRequest.ModelNotConfigured;
            }

            if (await BudgetRefusedUntilAsync(since, now, cancellationToken).ConfigureAwait(false) is { } budgetAt)
            {
                return TailoringRequest.CostCapReached(budgetAt);
            }
        }

        // The version current now is the one tailored, even if a newer one is saved before the
        // worker gets here: what somebody asked for is the résumé they were looking at.
        var baseVersion = await _context.ResumeVersions
            .AsNoTracking()
            .MaxAsync(resume => (int?)resume.Version, cancellationToken)
            .ConfigureAwait(false);

        if (baseVersion is not { } version)
        {
            return TailoringRequest.NoBaseResume;
        }

        var requested = TailoredResume.Request(Owner(), job, version, method, now);

        _context.TailoredResumes.Add(requested);

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return TailoringRequest.Queued(requested);
    }

    /// <summary>
    /// When this person's token budget opens again, or <see langword="null"/> when it covers one
    /// more model request now.
    /// </summary>
    /// <remarks>
    /// A row that ended counts what it cost; a row still pending counts its reservation, since its
    /// cost is not known yet and two quick requests must not both slip under the cap.
    /// </remarks>
    private async Task<DateTimeOffset?> BudgetRefusedUntilAsync(
        DateTimeOffset since,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var rows = await _context.TailoredResumes
            .AsNoTracking()
            .Where(tailored => tailored.Method == TailoringMethod.Llm && tailored.RequestedAt > since)
            .Select(tailored => new
            {
                tailored.RequestedAt,
                tailored.Status,
                tailored.InputTokens,
                tailored.OutputTokens,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var spent = rows
            .Select(row => (
                row.RequestedAt,
                row.Status == TailoringStatus.Pending
                    ? _llm.ReservedTokensPerRequest
                    : (row.InputTokens ?? 0) + (row.OutputTokens ?? 0)))
            .ToList();

        return _llm.RefusedUntil(spent, now);
    }

    public async Task<ManualPromptLookup> GetManualPromptAsync(string slug, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(slug);

        var job = await JobSourceAsync(slug, cancellationToken).ConfigureAwait(false);

        if (job is null)
        {
            return ManualPromptLookup.JobNotFound;
        }

        var built = await BuildManualPromptAsync(job, cancellationToken).ConfigureAwait(false);

        return built is { } found
            ? new ManualPromptLookup(ManualPromptStatus.Ready, found.Prompt)
            : ManualPromptLookup.NoBaseResume;
    }

    public async Task<TailoringRequest> RequestManualAsync(
        string slug,
        string answer,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(slug);
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(fingerprint);

        var job = await JobSourceAsync(slug, cancellationToken).ConfigureAwait(false);

        if (job is null)
        {
            return TailoringRequest.JobNotFound;
        }

        await using var transaction = await SerialiseAsync(cancellationToken).ConfigureAwait(false);

        var now = _time.GetUtcNow();

        if (await GuardAsync(job.Id, now, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            // The pending row does not hold this answer, so handing it back would drop the paste.
            return refused.Outcome == TailoringRequestOutcome.AlreadyQueued
                ? TailoringRequest.StillGenerating
                : refused;
        }

        // Rebuilt rather than stored: the same inputs give the same text, so a fingerprint that
        // differs means the job or the résumé moved since the copy, and the answer is about other
        // lines. The worker makes the same comparison again when it gets to the row.
        if (await BuildManualPromptAsync(job, cancellationToken).ConfigureAwait(false) is not { } built)
        {
            return TailoringRequest.NoBaseResume;
        }

        if (!ManualPrompt.Matches(fingerprint, built.Prompt))
        {
            return TailoringRequest.SelectionChanged;
        }

        // Read and matched against the lines now, so a wrong paste is told at once and spends
        // nothing; the worker reads it again, with the rest of the check.
        if (RewriteAnswer.Parse(RewriteAnswer.Extract(answer)) is not { } lines)
        {
            return TailoringRequest.AnswerUnreadable;
        }

        if (!BulletRewriteCheck.Check(built.Sent, lines, job.SkillKeys).IsValid)
        {
            return TailoringRequest.AnswerMismatch;
        }

        var requested = TailoredResume.RequestManual(Owner(), job.Id, built.Version, answer, fingerprint, now);

        _context.TailoredResumes.Add(requested);

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return TailoringRequest.Queued(requested);
    }

    /// <summary>
    /// Opens a transaction holding this person's request lock, so their requests are weighed one
    /// after another: each reads the limits, the budget and the pending rows only after the one
    /// before it has written its row or given up. Other people's requests do not wait.
    /// </summary>
    /// <remarks>
    /// A transaction-level advisory lock: released by the commit or by the rollback that disposing
    /// an uncommitted transaction makes, so no path can leave it held. The two-key form, whose keys
    /// never meet the single-key ones the background locks use. The person's id is folded into
    /// the second key; two people who share a fold only wait on each other, which costs a moment
    /// and nothing else.
    /// </remarks>
    private async Task<IDbContextTransaction> SerialiseAsync(CancellationToken cancellationToken)
    {
        var key = LockKeyOf(Owner());
        var transaction = await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await _context.Database
                .ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({RequestLockClass}, {key})", cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return transaction;
    }

    /// <summary>The first key of the request lock: "VLTR", for Vaga.Lumi tailoring requests.</summary>
    private const int RequestLockClass = 0x564C_5452;

    /// <summary>
    /// Every part of the id, folded into one number: ids whose first bytes are a timestamp would
    /// otherwise share a key with everyone who signed up in the same minute.
    /// </summary>
    private static int LockKeyOf(Guid user)
    {
        Span<byte> bytes = stackalloc byte[16];
        user.TryWriteBytes(bytes);

        return BinaryPrimitives.ReadInt32LittleEndian(bytes)
            ^ BinaryPrimitives.ReadInt32LittleEndian(bytes[4..])
            ^ BinaryPrimitives.ReadInt32LittleEndian(bytes[8..])
            ^ BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]);
    }

    /// <summary>
    /// The refusals every kind of request shares: one already in flight for the job, and the daily
    /// limit. <see langword="null"/> when the request may go on.
    /// </summary>
    private async Task<TailoringRequest?> GuardAsync(Guid job, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // One in flight per job. A second click while the first is still drawing gets the same
        // row back rather than a second PDF of the same thing — and does not spend the day's limit.
        var pending = await _context.TailoredResumes
            .AsNoTracking()
            .Where(tailored => tailored.JobId == job && tailored.Status == TailoringStatus.Pending)
            .OrderByDescending(tailored => tailored.RequestedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (pending is not null)
        {
            return TailoringRequest.AlreadyQueued(pending);
        }

        var since = now - TailoringPolicy.Window;

        // Every request counts, failed ones too: a generation that failed still cost the work, and
        // a limit that only counted successes would let a document that always fails run forever.
        var recent = await _context.TailoredResumes
            .AsNoTracking()
            .Where(tailored => tailored.RequestedAt > since)
            .Select(tailored => tailored.RequestedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return _policy.RefusedUntil(recent, now) is { } retryAt
            ? TailoringRequest.LimitReached(retryAt)
            : null;
    }

    /// <summary>
    /// The manual prompt for the current base version, the version it was built from and the lines
    /// it sends; <see langword="null"/> when there is no base résumé.
    /// </summary>
    /// <remarks>
    /// The same path the worker takes — the rules' selection, the ids, the advert converted by
    /// <see cref="AdvertText"/> — so the two arrive at the same text and the same fingerprint.
    /// </remarks>
    private async Task<(int Version, ManualPrompt Prompt, IReadOnlyList<SentBullet> Sent)?> BuildManualPromptAsync(
        JobSource job,
        CancellationToken cancellationToken)
    {
        var current = await _context.ResumeVersions
            .AsNoTracking()
            .OrderByDescending(resume => resume.Version)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (current is null)
        {
            return null;
        }

        var selected = ResumeTailor.ByRules(current.Document, job.SkillKeys).Document;
        var sent = BulletIds.Enumerate(selected, BulletIds.TagFor(selected));
        var prompt = ManualPrompt.For(
            job.Title,
            job.SkillKeys,
            AdvertText.From(job.DescriptionMarkdown, _sanitizer),
            sent);

        return (current.Version, prompt, sent);
    }

    private Task<JobSource?> JobSourceAsync(string slug, CancellationToken cancellationToken) =>
        _context.Jobs
            .AsNoTracking()
            .Where(job => job.Slug == slug)
            .Select(job => new JobSource(job.Id, job.SkillKeys, job.Title, job.DescriptionMarkdown))
            .FirstOrDefaultAsync(cancellationToken);

    private sealed record JobSource(
        Guid Id,
        IReadOnlyList<SkillKey> SkillKeys,
        string Title,
        string? DescriptionMarkdown);

    public async Task<IReadOnlyList<TailoredResume>?> ListForJobAsync(
        string slug,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(slug);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var jobId = await JobIdAsync(slug, cancellationToken).ConfigureAwait(false);

        if (jobId is not { } job)
        {
            return null;
        }

        return await _context.TailoredResumes
            .AsNoTracking()
            .Where(tailored => tailored.JobId == job)
            .OrderByDescending(tailored => tailored.RequestedAt)
            .ThenByDescending(tailored => tailored.Id)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<TailoredResume?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        _context.TailoredResumes
            .AsNoTracking()
            .FirstOrDefaultAsync(tailored => tailored.Id == id, cancellationToken);

    private async Task<Guid?> JobIdAsync(string slug, CancellationToken cancellationToken) =>
        await _context.Jobs
            .AsNoTracking()
            .Where(job => job.Slug == slug)
            .Select(job => (Guid?)job.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

    private Guid Owner() =>
        _currentUser.Id
        ?? throw new InvalidOperationException(
            "A tailored résumé cannot be requested without a signed-in user.");
}
