using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Records the current user's decisions about jobs.
/// </summary>
internal sealed class JobInterestStore : IJobInterestStore
{
    private readonly AppDbContext _context;
    private readonly TimeProvider _timeProvider;

    public JobInterestStore(AppDbContext context, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Applies one decision, inserting the row the first time this reader decides anything about
    /// this job.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Three steps, each needing the one before it: resolve the slug against the shared catalogue,
    /// find this reader's row for that job, then apply. The catalogue lookup carries no owner
    /// filter because <c>Jobs</c> has none — the same slug is the same job for everybody — while
    /// the interest lookup is filtered by the context, which is what makes "my row for this job"
    /// the only row this can reach.
    /// </para>
    /// <para>
    /// A no-op does not reach the database, the same way <see cref="ProfileStore"/> treats an
    /// unchanged draft: pressing hide on a hidden job must not move <c>UpdatedAt</c>, or the column
    /// stops meaning "when this was decided". It also keeps a retried delivery in phase 4 from
    /// looking like a fresh decision. The row is built before the action rather than inserted, so
    /// undoing something never done — a <c>DELETE</c> on a job nobody hid — answers without
    /// writing an empty row for every job a client happens to ask about.
    /// </para>
    /// </remarks>
    public async Task<JobInterestApplied?> ApplyAsync(
        string slug,
        JobInterestAction action,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        var jobId = await _context.Jobs
            .AsNoTracking()
            .Where(job => job.Slug == slug)
            .Select(job => job.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (jobId == Guid.Empty)
        {
            return null;
        }

        var now = Now();

        var stored = await _context.JobInterests
            .SingleOrDefaultAsync(row => row.JobId == jobId, cancellationToken)
            .ConfigureAwait(false);

        var interest = stored ?? JobInterest.For(CurrentOwner(), jobId, now);
        var changed = interest.Apply(action, now);

        if (changed)
        {
            if (stored is null)
            {
                _context.JobInterests.Add(interest);
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new JobInterestApplied(JobInterestState.Of(slug, interest), changed);
    }

    /// <summary>
    /// The clock, at the resolution the column keeps.
    /// </summary>
    /// <remarks>
    /// <c>timestamptz</c> stores microseconds; a <see cref="DateTimeOffset"/> counts 100-nanosecond
    /// ticks. Without truncating, the answer to the call that inserts a row carries three digits
    /// the stored row does not, so the first answer to an action differs from every later answer
    /// about the same state — and the route's promise is that repeating it changes nothing.
    /// Truncating here rather than relying on how the driver rounds means the value written is the
    /// value read back, whichever way it rounds.
    /// </remarks>
    private DateTimeOffset Now()
    {
        var now = _timeProvider.GetUtcNow();

        return new DateTimeOffset(now.Ticks - (now.Ticks % TicksPerMicrosecond), now.Offset);
    }

    private const long TicksPerMicrosecond = TimeSpan.TicksPerMillisecond / 1000;

    /// <summary>
    /// The user a new row belongs to.
    /// </summary>
    /// <remarks>
    /// Only needed on insert, for the reason <see cref="ProfileStore"/> gives: an existing row
    /// already carries its owner and the context refuses to save one belonging to anybody else.
    /// </remarks>
    private Guid CurrentOwner() =>
        _context.CurrentUserId
        ?? throw new InvalidOperationException(
            "A job interest cannot be read or written without an authenticated user.");
}
