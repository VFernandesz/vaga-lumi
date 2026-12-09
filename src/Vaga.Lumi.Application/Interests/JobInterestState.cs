using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Interests;

/// <summary>
/// Whether the provider has been told what this reader decided.
/// </summary>
/// <remarks>
/// About the row and not about one field of it. The stage and the hiding share a queue, an attempt
/// counter and a failure, because a pass brings the whole row in line rather than half of it — so
/// there is one answer to "has the provider been told", and a screen does not have to show two
/// badges that are nearly always the same.
/// </remarks>
public enum JobInterestSync
{
    /// <summary>The provider holds what this reader decided, or there was nothing to tell it.</summary>
    Settled = 1,

    /// <summary>On its way: queued, or waiting out a failure before being tried again.</summary>
    Pending = 2,

    /// <summary>
    /// Not delivered, and not going to be without somebody doing something. The one state a
    /// screen has to show: a hide button that quietly failed to reach the provider is a lie, and
    /// the provider is where the user's other devices and the Rebase panel read the same list.
    /// </summary>
    Failed = 3,
}

/// <summary>
/// What this reader has decided about one job, as a screen shows it.
/// </summary>
/// <remarks>
/// <para>
/// A read model over <see cref="JobInterest"/>, like every other DTO here (security rule 4). It
/// carries the timestamps because the screens use them — "seguindo desde 2 de dezembro" is worth
/// more than a filled-in star — and nothing else from the row: its id is an implementation detail
/// and its owner is the caller.
/// </para>
/// <para>
/// The delivery is two plain booleans rather than the <see cref="Sync"/> enum they produce. The
/// job list builds this inside a query the database runs, where a comparison between two columns
/// translates and a C# <c>switch</c> does not; deriving the enum on the way out keeps the shape
/// the same for the list, the job page and the four action routes, which is the whole point of
/// there being one of it.
/// </para>
/// </remarks>
/// <param name="Slug">The job the decision is about, as the caller named it.</param>
/// <param name="Stage">Where the process stands, or <see langword="null"/> if it is not on the board.</param>
/// <param name="StageSince">When the current stage began, or <see langword="null"/>.</param>
/// <param name="Outcome">How it ended, which only a closed process has.</param>
/// <param name="TrackedAt">When the job entered the pipeline, or <see langword="null"/>.</param>
/// <param name="Hidden">Whether it is hidden from their list.</param>
/// <param name="HiddenAt">When it was hidden, or <see langword="null"/>.</param>
/// <param name="DeliveryPending">Whether the provider still has to be told something.</param>
/// <param name="DeliveryGaveUp">Whether this instance has stopped trying to tell it.</param>
/// <param name="DeliveryFailure">Why the last attempt failed, or <see langword="null"/>.</param>
public sealed record JobInterestState(
    string Slug,
    PipelineStage? Stage,
    DateTimeOffset? StageSince,
    PipelineOutcome? Outcome,
    DateTimeOffset? TrackedAt,
    bool Hidden,
    DateTimeOffset? HiddenAt,
    bool DeliveryPending = false,
    bool DeliveryGaveUp = false,
    JobInterestDeliveryFailure? DeliveryFailure = null)
{
    /// <summary>
    /// Whether the reader is following the job, which is the stage being set.
    /// </summary>
    /// <remarks>
    /// Sent as well as the stage, and derived from it here, so a client that only wants to draw a
    /// filled-in button needs no table of stages — and so the two can never contradict each other
    /// on the wire.
    /// </remarks>
    public bool Tracked => Stage is not null;

    /// <summary>How the forwarding of this decision is going.</summary>
    public JobInterestSync Sync => (DeliveryPending, DeliveryGaveUp) switch
    {
        (false, _) => JobInterestSync.Settled,
        (true, true) => JobInterestSync.Failed,
        (true, false) => JobInterestSync.Pending,
    };

    /// <summary>What a job nobody has decided anything about looks like.</summary>
    /// <remarks>
    /// Used by the read paths, which have no row to project for most jobs and must not create one
    /// to answer a question. It is the same answer an emptied row gives, which is correct: a job
    /// untracked and unhidden is indistinguishable from a job never touched, and the only thing
    /// that remembers the difference is the audit of the calls, not this.
    /// </remarks>
    public static JobInterestState None(string slug) =>
        new(slug, null, null, null, null, false, null);

    /// <summary>Projects a stored row.</summary>
    public static JobInterestState Of(string slug, JobInterest interest)
    {
        ArgumentNullException.ThrowIfNull(interest);

        return new JobInterestState(
            slug,
            interest.Stage,
            interest.StageSince,
            interest.Outcome,
            interest.TrackedAt,
            interest.Hidden,
            interest.HiddenAt,
            interest.DeliveryPending,
            interest.DeliveryGaveUp,
            interest.DeliveryFailure);
    }
}

/// <summary>
/// The state after an action, and whether the action changed anything.
/// </summary>
/// <param name="State">The decision as it now stands.</param>
/// <param name="Changed">
/// <see langword="false"/> when the action asked for what was already true, which a double click
/// and a retried delivery both produce. The route answers the same either way — that is what makes
/// it idempotent — but nothing downstream should treat a no-op as a fresh decision.
/// </param>
public readonly record struct JobInterestApplied(JobInterestState State, bool Changed);
