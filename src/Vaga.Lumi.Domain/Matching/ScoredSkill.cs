using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Matching;

/// <summary>
/// One skill a job asked for, as the score accounts for it.
/// </summary>
/// <remarks>
/// <para>
/// Carries both the canonical key and a name because the two have different readers. The name is
/// what a card shows — "tem: C#, PostgreSQL · falta: Go, Kafka" — and the key is what a filter URL
/// will hold (<c>?skill=dotnet</c>), so neither reader has to guess how the other spelled it.
/// </para>
/// <para>
/// The name is the vocabulary's spelling when it knows the skill, and the job's own text otherwise.
/// That means a job advertising <c>postgres</c> shows up as <c>PostgreSQL</c>: the reader is being
/// told which skill matched, and the canonical spelling is the one they will see everywhere else.
/// </para>
/// </remarks>
/// <param name="Key">The canonical skill.</param>
/// <param name="Name">What to show.</param>
/// <param name="Importance">Which of the job's three lists it came from.</param>
public sealed record ScoredSkill(SkillKey Key, string Name, SkillImportance Importance);
