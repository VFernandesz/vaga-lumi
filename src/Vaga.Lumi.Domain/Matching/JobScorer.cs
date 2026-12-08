using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Profiles;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Matching;

/// <summary>
/// Scores a job against a profile: the rule the plan calls version 1, by rules rather than by model.
/// </summary>
/// <remarks>
/// <para>
/// A pure function of a job and a profile. No clock, no configuration, no randomness and no
/// input/output — which is what makes the score reproducible, and reproducibility is the whole
/// reason it is worth storing. The same job and the same profile must produce the same number next
/// month, or a stored score means nothing and a recomputation cannot be verified.
/// </para>
/// <para>
/// This is also where the job side of a skill finally gets normalised. The catalogue holds whatever
/// the advertiser typed; <see cref="SkillKey"/> is what both sides are reduced to before anything is
/// compared, so a profile saying <c>.NET</c> and a job saying <c>dotnet</c> are the same skill
/// (<c>docs/adr/0014</c>).
/// </para>
/// <para>
/// Every unknown is neutral, never a penalty. A job that states no seniority, lists no contract or
/// lists no skills is a job this rule knows less about — not a worse job — and treating silence as a
/// mismatch would push exactly the jobs with thin adverts to the bottom. See
/// <c>docs/adr/0015</c>.
/// </para>
/// </remarks>
public static class JobScorer
{
    /// <summary>
    /// The version stored with every score this produces. Raise it whenever a change here would
    /// give an existing pair a different number.
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// What each of the catalogue's three lists is worth. The ratios are the rule's only real claim
    /// about relative importance: missing an essential skill costs three times what missing a
    /// differentiator does.
    /// </summary>
    private const int CoreWeight = 3;

    /// <inheritdoc cref="CoreWeight"/>
    private const int ListedWeight = 2;

    /// <inheritdoc cref="CoreWeight"/>
    private const int BonusWeight = 1;

    /// <summary>
    /// The skills score for a job that lists none this rule can read.
    /// </summary>
    /// <remarks>
    /// Neutral rather than 0 or 100. Zero would bury a job for its advertiser's omission, and a
    /// hundred would float an unknown above a job whose requirements are known and met. Halfway is
    /// the honest answer to "no evidence", and <see cref="MatchScore.SkillsUnknown"/> says so out
    /// loud so a screen can explain the number instead of defending it.
    /// </remarks>
    private const int UnknownSkillsScore = 50;

    /// <summary>
    /// What the seniority comparison is worth. Deliberately small against a skills score of 0 to
    /// 100: seniority reorders jobs of similar fit, and must not outweigh having the skills.
    /// </summary>
    private const int SeniorityMatch = 10;

    /// <summary>
    /// One step away — a senior post for somebody aiming at mid, or the reverse. A light penalty,
    /// because this is the adjacent job people actually take.
    /// </summary>
    private const int SeniorityOneStepAway = -5;

    /// <summary>Two steps or more. Still a penalty rather than an exclusion.</summary>
    private const int SeniorityFarAway = -10;

    /// <summary>
    /// What the contract comparison is worth. The penalty is larger than the bonus because a
    /// contract that does not suit is a concrete obstacle, where one that does is merely expected.
    /// It cannot zero a score, per the plan.
    /// </summary>
    private const int HiringModelMatch = 5;

    /// <inheritdoc cref="HiringModelMatch"/>
    private const int HiringModelMiss = -10;

    /// <summary>
    /// Scores one job.
    /// </summary>
    /// <param name="job">The job, as the catalogue reported it.</param>
    /// <param name="profile">
    /// The profile to score against, or <see langword="null"/> for somebody who has not filled one
    /// in. Null is treated exactly like an empty profile: every listed skill is missing, which is
    /// the truthful answer and leaves the whole list tied rather than inventing a preference.
    /// </param>
    public static MatchScore Score(Job job, Profile? profile)
    {
        ArgumentNullException.ThrowIfNull(job);

        var required = RequirementsOf(job);
        var held = Held(profile);

        var matched = new List<ScoredSkill>();
        var missing = new List<ScoredSkill>();
        var earned = 0;
        var available = 0;

        foreach (var skill in required)
        {
            var weight = WeightOf(skill.Importance);

            // Measured against the strongest the profile could claim, so the denominator does not
            // depend on which skills happen to be held.
            available += weight * ProfileSkill.MaxWeight;

            if (held.TryGetValue(skill.Key, out var strength))
            {
                matched.Add(skill);
                earned += weight * strength;
            }
            else
            {
                missing.Add(skill);
            }
        }

        var unknown = available == 0;
        var skills = unknown ? UnknownSkillsScore : Percentage(earned, available);
        var seniority = SeniorityAdjustment(job.Seniority, profile?.TargetSeniority);
        var hiringModel = HiringModelAdjustment(job.HiringModels, profile?.PreferredHiringModels);

        return new MatchScore
        {
            AlgorithmVersion = Version,
            Value = Math.Clamp(skills + seniority + hiringModel, 0, 100),
            SkillsScore = skills,
            SeniorityAdjustment = seniority,
            HiringModelAdjustment = hiringModel,
            SkillsUnknown = unknown,
            Matched = matched,
            Missing = missing,
        };
    }

    /// <summary>
    /// The job's skills, canonicalised, de-duplicated and ordered by importance.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Public because the job's own page lists these beside the score, and two implementations of
    /// "the skills this job asks for" would eventually disagree — leaving a reader looking at a
    /// list of requirements that is not the one the number was computed from.
    /// </para>
    /// <para>
    /// The three lists are collected strongest first, and a key already seen is skipped — so a job
    /// listing <c>Postgres</c> among its core skills and <c>PostgreSQL</c> among its bonus ones
    /// counts once, as core. Without that, the same requirement would appear twice in the
    /// denominator and once in the explanation.
    /// </para>
    /// <para>
    /// A tag that yields no key is skipped rather than counted as missing. It is the provider's
    /// unreadable text, and charging the reader for it would lower the score of a job nobody can
    /// fail to match.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<ScoredSkill> RequirementsOf(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);

        var seen = new HashSet<SkillKey>();
        var required = new List<ScoredSkill>();

        // The collection order is the output order: core first, then merely listed, then bonus.
        Collect(job.CoreSkills, SkillImportance.Core);
        Collect(job.Skills, SkillImportance.Listed);
        Collect(job.BonusSkills, SkillImportance.Bonus);

        return required;

        void Collect(IReadOnlyList<string> values, SkillImportance importance)
        {
            foreach (var value in values)
            {
                if (!SkillKey.TryFrom(value, out var key) || !seen.Add(key))
                {
                    continue;
                }

                required.Add(new ScoredSkill(
                    key,
                    SkillVocabulary.DisplayFor(key) ?? value.Trim(),
                    importance));
            }
        }
    }

    /// <summary>
    /// What the profile claims, by canonical key, with the weight it was given.
    /// </summary>
    /// <remarks>
    /// The weight is what makes coverage partial: a skill weighted 1 of 5 covers a fifth of the
    /// requirement it meets. "I have touched it" and "this is what I do" should not score alike.
    /// </remarks>
    private static Dictionary<SkillKey, int> Held(Profile? profile) =>
        profile is null
            ? []
            : profile.Skills.ToDictionary(skill => skill.Key, skill => skill.Weight);

    private static int WeightOf(SkillImportance importance) => importance switch
    {
        SkillImportance.Core => CoreWeight,
        SkillImportance.Bonus => BonusWeight,
        _ => ListedWeight,
    };

    /// <summary>
    /// Compares the job's seniority with the one being aimed at.
    /// </summary>
    /// <remarks>
    /// The distance is arithmetic on <see cref="JobSeniority"/>, which therefore has to stay
    /// numbered in ascending order of seniority. A renumbering would silently change every score, so
    /// a test asserts the order rather than leaving it to this comment.
    /// </remarks>
    private static int SeniorityAdjustment(JobSeniority? offered, JobSeniority? wanted)
    {
        if (offered is not { } job || wanted is not { } target)
        {
            return 0;
        }

        return Math.Abs((int)job - (int)target) switch
        {
            0 => SeniorityMatch,
            1 => SeniorityOneStepAway,
            _ => SeniorityFarAway,
        };
    }

    /// <summary>
    /// Compares the contracts on offer with the ones preferred.
    /// </summary>
    /// <remarks>
    /// Any overlap is a match: a job offering PJ or CLT to somebody who will take PJ suits them, and
    /// counting the CLT against it would punish the job for being flexible.
    /// </remarks>
    private static int HiringModelAdjustment(
        IReadOnlyList<JobHiringModel> offered,
        IReadOnlyList<JobHiringModel>? preferred)
    {
        if (preferred is null || preferred.Count == 0 || offered.Count == 0)
        {
            return 0;
        }

        return offered.Any(preferred.Contains) ? HiringModelMatch : HiringModelMiss;
    }

    /// <summary>
    /// Rounds half away from zero, in decimal.
    /// </summary>
    /// <remarks>
    /// Decimal rather than double because this number is stored, compared and recomputed: a score
    /// that depended on how a binary floating point division rounded would be reproducible only by
    /// luck, which is the one property the whole design is built around.
    /// </remarks>
    private static int Percentage(int earned, int available) =>
        (int)Math.Round(100m * earned / available, MidpointRounding.AwayFromZero);
}
