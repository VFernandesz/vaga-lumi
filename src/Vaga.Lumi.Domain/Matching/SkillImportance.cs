namespace Vaga.Lumi.Domain.Matching;

/// <summary>
/// How much a job cares about one of the skills it lists.
/// </summary>
/// <remarks>
/// Taken from which of the catalogue's three lists a skill appears in, not from reading the advert.
/// The provider separates them, so this is reported rather than inferred — and the plan asks for the
/// essential ones to weigh more.
/// </remarks>
public enum SkillImportance
{
    /// <summary>
    /// From <c>CoreSkills</c>: the job says it needs this one. Weighted heaviest, so missing it
    /// costs more than missing anything else.
    /// </summary>
    Core = 1,

    /// <summary>
    /// From <c>Skills</c> alone. Listed without being singled out either way.
    /// </summary>
    Listed = 2,

    /// <summary>
    /// From <c>BonusSkills</c>: a differentiator. Having it helps; missing it should barely hurt.
    /// </summary>
    Bonus = 3,
}
