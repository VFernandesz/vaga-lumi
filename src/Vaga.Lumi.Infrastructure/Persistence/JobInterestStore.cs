using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Records the current user's decisions about jobs, and what happened in their processes.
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
    /// stops meaning "when this was decided", and a retried delivery must not look like a fresh
    /// decision. The row is built before the action rather than inserted, so undoing something
    /// never done — a <c>DELETE</c> on a job nobody hid — answers without writing an empty row for
    /// every job a client happens to ask about.
    /// </para>
    /// </remarks>
    public async Task<JobInterestApplied?> ApplyAsync(
        string slug,
        JobInterestAction action,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        if (await FindJobAsync(slug, cancellationToken).ConfigureAwait(false) is not { } jobId)
        {
            return null;
        }

        var now = Now();
        var stored = await FindInterestAsync(jobId, cancellationToken).ConfigureAwait(false);
        var interest = stored ?? JobInterest.For(CurrentOwner(), jobId, now);

        var change = interest.Apply(action, now);

        await PersistAsync(interest, stored, change, cancellationToken).ConfigureAwait(false);

        return new JobInterestApplied(JobInterestState.Of(slug, interest), change.Changed);
    }

    /// <summary>
    /// Moves one process, writing the history row the move produced.
    /// </summary>
    /// <remarks>
    /// The same three steps as <see cref="ApplyAsync"/>, with the move's own date: a stage reached
    /// last Tuesday is recorded as last Tuesday, while <c>UpdatedAt</c> stays the clock's. One
    /// <c>SaveChanges</c> covers the row and its history row, so there is no stage that moved
    /// without the history saying when.
    /// </remarks>
    public async Task<JobInterestApplied?> MoveAsync(
        string slug,
        PipelineMove move,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        ArgumentNullException.ThrowIfNull(move);

        if (await FindJobAsync(slug, cancellationToken).ConfigureAwait(false) is not { } jobId)
        {
            return null;
        }

        var now = Now();
        var stored = await FindInterestAsync(jobId, cancellationToken).ConfigureAwait(false);

        // Taking off the board a job that was never on it. The domain answers the same, and
        // reaching it would mean building a row to find out it had nothing to do.
        if (stored is null && move.Stage is null)
        {
            return new JobInterestApplied(JobInterestState.None(slug), Changed: false);
        }

        var interest = stored ?? JobInterest.For(CurrentOwner(), jobId, now);

        var change = interest.MoveTo(
            move.Stage,
            move.Outcome,
            move.Note,
            Occurred(move.OccurredAt, now),
            now);

        await PersistAsync(interest, stored, change, cancellationToken).ConfigureAwait(false);

        return new JobInterestApplied(JobInterestState.Of(slug, interest), change.Changed);
    }

    /// <summary>
    /// Writes something in one process's history without moving it.
    /// </summary>
    /// <remarks>
    /// Refuses rather than creates. A note is about a process, and a job nobody is following has
    /// no process — so this is the one write here that will not insert the interest row it is
    /// missing, because inserting one would answer "where is this note" with "on a board you did
    /// not ask for".
    /// </remarks>
    public async Task<PipelineNoteWritten> AddNoteAsync(
        string slug,
        PipelineNote note,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        ArgumentNullException.ThrowIfNull(note);

        if (await FindJobAsync(slug, cancellationToken).ConfigureAwait(false) is not { } jobId)
        {
            return PipelineNoteWritten.Refused(PipelineWriteOutcome.NoSuchJob);
        }

        var interest = await FindInterestAsync(jobId, cancellationToken).ConfigureAwait(false);

        if (interest is not { Tracked: true })
        {
            return PipelineNoteWritten.Refused(PipelineWriteOutcome.NotInThePipeline);
        }

        var now = Now();

        var written = interest.AddNote(
            note.Kind,
            note.Text,
            Occurred(note.OccurredAt, now),
            now);

        _context.JobInterestEvents.Add(written);

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new PipelineNoteWritten(PipelineWriteOutcome.Done, PipelineEventView.Of(written));
    }

    /// <summary>
    /// Saves a change, and nothing when there was none.
    /// </summary>
    /// <remarks>
    /// The insert of a first-time row and the insert of its history row go in the same
    /// <c>SaveChanges</c>, which is one transaction. The history row already carries the
    /// interest's id — <see cref="JobInterest.For"/> assigns it before anything is saved — so the
    /// two are not ordered by a round trip.
    /// </remarks>
    private async Task PersistAsync(
        JobInterest interest,
        JobInterest? stored,
        JobInterestChange change,
        CancellationToken cancellationToken)
    {
        if (!change.Changed)
        {
            return;
        }

        if (stored is null)
        {
            _context.JobInterests.Add(interest);
        }

        if (change.Event is { } written)
        {
            _context.JobInterestEvents.Add(written);
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The job with this slug, or <see langword="null"/>. Unfiltered: jobs are shared.</summary>
    private async Task<Guid?> FindJobAsync(string slug, CancellationToken cancellationToken)
    {
        var jobId = await _context.Jobs
            .AsNoTracking()
            .Where(job => job.Slug == slug)
            .Select(job => job.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return jobId == Guid.Empty ? null : jobId;
    }

    /// <summary>This reader's row for that job, tracked so changes to it are saved.</summary>
    private Task<JobInterest?> FindInterestAsync(Guid jobId, CancellationToken cancellationToken) =>
        _context.JobInterests.SingleOrDefaultAsync(
            row => row.JobId == jobId, cancellationToken);

    /// <summary>
    /// When the caller says it happened, or now.
    /// </summary>
    /// <remarks>
    /// Truncated like <see cref="Now"/>, and for the same reason: a date that came in with more
    /// precision than the column keeps would be answered back differently from how it was stored,
    /// and the answer to a write is what the screen then draws.
    /// </remarks>
    private static DateTimeOffset Occurred(DateTimeOffset? asked, DateTimeOffset now) =>
        asked is { } when ? Truncate(when) : now;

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
    private DateTimeOffset Now() => Truncate(_timeProvider.GetUtcNow());

    private static DateTimeOffset Truncate(DateTimeOffset value) =>
        new(value.Ticks - (value.Ticks % TicksPerMicrosecond), value.Offset);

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
