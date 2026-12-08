using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Interests;

/// <summary>
/// What this reader has decided about one job, as a screen shows it.
/// </summary>
/// <remarks>
/// A read model over <see cref="JobInterest"/>, like every other DTO here (security rule 4). It
/// carries the timestamps because the screens use them — "seguindo desde 2 de dezembro" is worth
/// more than a filled-in star — and nothing else from the row: its id is an implementation detail
/// and its owner is the caller.
/// </remarks>
/// <param name="Slug">The job the decision is about, as the caller named it.</param>
/// <param name="Tracked">Whether the reader is following it.</param>
/// <param name="TrackedAt">When following started, or <see langword="null"/>.</param>
/// <param name="Hidden">Whether it is hidden from their list.</param>
/// <param name="HiddenAt">When it was hidden, or <see langword="null"/>.</param>
public sealed record JobInterestState(
    string Slug,
    bool Tracked,
    DateTimeOffset? TrackedAt,
    bool Hidden,
    DateTimeOffset? HiddenAt)
{
    /// <summary>What a job nobody has decided anything about looks like.</summary>
    /// <remarks>
    /// Used by the read paths, which have no row to project for most jobs and must not create one
    /// to answer a question. It is the same answer an emptied row gives, which is correct: a job
    /// untracked and unhidden is indistinguishable from a job never touched, and the only thing
    /// that remembers the difference is the audit of the calls, not this.
    /// </remarks>
    public static JobInterestState None(string slug) => new(slug, false, null, false, null);

    /// <summary>Projects a stored row.</summary>
    public static JobInterestState Of(string slug, JobInterest interest)
    {
        ArgumentNullException.ThrowIfNull(interest);

        return new JobInterestState(
            slug,
            interest.Tracked,
            interest.TrackedAt,
            interest.Hidden,
            interest.HiddenAt);
    }
}

/// <summary>
/// The state after an action, and whether the action changed anything.
/// </summary>
/// <param name="State">The decision as it now stands.</param>
/// <param name="Changed">
/// <see langword="false"/> when the action asked for what was already true, which a double click
/// and a retried delivery both produce. The route answers the same either way — that is what makes
/// it idempotent — but the caller that will forward this to the provider needs to know, so that a
/// no-op does not become an outgoing call.
/// </param>
public readonly record struct JobInterestApplied(JobInterestState State, bool Changed);
