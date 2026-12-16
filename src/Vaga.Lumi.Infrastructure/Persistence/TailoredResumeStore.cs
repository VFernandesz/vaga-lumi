using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Infrastructure.Persistence;

internal sealed class TailoredResumeStore : ITailoredResumeStore
{
    private readonly AppDbContext _context;
    private readonly ICurrentUser _currentUser;
    private readonly TailoringPolicy _policy;
    private readonly LlmPolicy _llm;
    private readonly TimeProvider _time;

    public TailoredResumeStore(
        AppDbContext context,
        ICurrentUser currentUser,
        TailoringPolicy policy,
        LlmPolicy llm,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(llm);
        ArgumentNullException.ThrowIfNull(time);

        _context = context;
        _currentUser = currentUser;
        _policy = policy;
        _llm = llm;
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

        var jobId = await JobIdAsync(slug, cancellationToken).ConfigureAwait(false);

        if (jobId is not { } job)
        {
            return TailoringRequest.JobNotFound;
        }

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

        var now = _time.GetUtcNow();
        var since = now - TailoringPolicy.Window;

        // Every request counts, failed ones too: a generation that failed still cost the work, and
        // a limit that only counted successes would let a document that always fails run forever.
        var recent = await _context.TailoredResumes
            .AsNoTracking()
            .Where(tailored => tailored.RequestedAt > since)
            .Select(tailored => tailored.RequestedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (_policy.RefusedUntil(recent, now) is { } retryAt)
        {
            return TailoringRequest.LimitReached(retryAt);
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
