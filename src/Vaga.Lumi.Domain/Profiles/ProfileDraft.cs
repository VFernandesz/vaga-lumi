using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Domain.Profiles;

/// <summary>
/// A whole profile as somebody submitted it.
/// </summary>
/// <remarks>
/// The profile is replaced as a unit rather than patched field by field. A screen that edits skills
/// shows them all at once, so a partial update would have to guess whether a missing skill was
/// removed or merely not sent — and guessing wrong silently deletes what a person spent time
/// entering. Sending the whole thing also makes the save idempotent, which is what lets
/// <see cref="Profile.Replace"/> answer whether anything actually changed.
/// </remarks>
public sealed record ProfileDraft
{
    /// <summary>
    /// The seniority being aimed at, which is not necessarily the one already held. Optional: a
    /// profile with no target gets no level bonus rather than a wrong one.
    /// </summary>
    public JobSeniority? TargetSeniority { get; init; }

    /// <summary>
    /// The contracts worth considering. An empty list means no preference, which scores every
    /// contract alike — never "none of them".
    /// </summary>
    public IReadOnlyList<JobHiringModel> PreferredHiringModels { get; init; } = [];

    public IReadOnlyList<ProfileSkill> Skills { get; init; } = [];
}
