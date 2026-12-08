using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Domain.Interests;

/// <summary>
/// What one person has decided about one job: that they are following it, that they do not want to
/// see it again, or both at different times.
/// </summary>
/// <remarks>
/// <para>
/// Personal, like <c>JobMatch</c> and for the same reason. The provider already has a notion of a
/// hidden job — <see cref="CatalogJob.Hidden"/> arrives with every sync round — but it belongs to
/// whichever account's token paid for that round, and the <see cref="Job"/> row it describes is
/// shared by everybody here. A flag on the job would hide one person's rejects from everyone.
/// </para>
/// <para>
/// Two independent facts rather than one state, because they answer different questions: following
/// is "I want to come back to this", hiding is "stop showing me this". A job can be followed and
/// then hidden — a process that ended badly is the obvious case — and collapsing them into a single
/// enum would make that unrepresentable.
/// </para>
/// <para>
/// The row survives being emptied. Untracking and unhiding leave <see cref="Tracked"/> and
/// <see cref="Hidden"/> false rather than deleting it, which keeps this the one place anything
/// personal about a job can hang: the pipeline card in phase 4, and the delivery state of the call
/// that tells the provider. Deleting and recreating would cost a round trip to save a row.
/// </para>
/// </remarks>
public sealed class JobInterest : IUserOwned
{
    private JobInterest()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid JobId { get; private set; }

    /// <summary>Whether this person is following the job.</summary>
    public bool Tracked { get; private set; }

    /// <summary>When following started, or <see langword="null"/> while it is not followed.</summary>
    public DateTimeOffset? TrackedAt { get; private set; }

    /// <summary>Whether the job is hidden from this person's list.</summary>
    public bool Hidden { get; private set; }

    /// <inheritdoc cref="TrackedAt"/>
    public DateTimeOffset? HiddenAt { get; private set; }

    /// <summary>When this person first decided anything about this job.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// When either flag last changed — not when it was last asked for.
    /// </summary>
    /// <remarks>
    /// The same reading <c>JobMatch.ComputedAt</c> has. Repeating an action that changes nothing
    /// leaves this alone, so it keeps meaning "when this decision was made" rather than "when a
    /// button was last pressed".
    /// </remarks>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>A row that has nothing left to say.</summary>
    public bool IsEmpty => !Tracked && !Hidden;

    /// <summary>
    /// A fresh row, deciding nothing yet.
    /// </summary>
    /// <remarks>
    /// Created by the store before an action is applied, so the two steps stay separate: this one
    /// knows who and which job, the action knows what. Returned empty on purpose — a row that said
    /// "tracked" the moment it existed would make <see cref="Apply"/> unable to report whether it
    /// changed anything.
    /// </remarks>
    public static JobInterest For(Guid userId, Guid jobId, DateTimeOffset at)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(jobId, Guid.Empty);

        return new JobInterest
        {
            Id = Guid.CreateVersion7(at),
            UserId = userId,
            JobId = jobId,
            CreatedAt = at,
            UpdatedAt = at,
        };
    }

    /// <summary>
    /// Applies one decision.
    /// </summary>
    /// <returns>
    /// Whether anything changed. Every action is idempotent, which is what lets the route be a
    /// <c>PUT</c> or a <c>DELETE</c> and the answer the same either way — and what will let the
    /// call that forwards this to the provider be retried without a second thought.
    /// </returns>
    public bool Apply(JobInterestAction action, DateTimeOffset at) => action switch
    {
        JobInterestAction.Track => SetTracked(true, at),
        JobInterestAction.Untrack => SetTracked(false, at),
        JobInterestAction.Hide => SetHidden(true, at),
        JobInterestAction.Unhide => SetHidden(false, at),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown action."),
    };

    private bool SetTracked(bool tracked, DateTimeOffset at)
    {
        if (Tracked == tracked)
        {
            return false;
        }

        Tracked = tracked;
        TrackedAt = tracked ? at : null;
        UpdatedAt = at;

        return true;
    }

    private bool SetHidden(bool hidden, DateTimeOffset at)
    {
        if (Hidden == hidden)
        {
            return false;
        }

        Hidden = hidden;
        HiddenAt = hidden ? at : null;
        UpdatedAt = at;

        return true;
    }
}

/// <summary>
/// The four things a person can decide about a job.
/// </summary>
/// <remarks>
/// Paired on purpose: every action has an undo with the same shape, so nothing here is a one-way
/// door. Hiding a job must be reversible or the list becomes a place where things disappear.
/// </remarks>
public enum JobInterestAction
{
    Track = 1,
    Untrack = 2,
    Hide = 3,
    Unhide = 4,
}
