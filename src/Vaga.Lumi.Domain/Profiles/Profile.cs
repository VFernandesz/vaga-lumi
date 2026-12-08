using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Domain.Profiles;

/// <summary>
/// What one user is looking for, and what they bring to it. The input side of scoring.
/// </summary>
/// <remarks>
/// <para>
/// One row per user, and personal in the full sense: <see cref="IUserOwned"/>, so the global query
/// filter and the write-side ownership check both apply.
/// </para>
/// <para>
/// A profile always exists as soon as it is asked for, even empty. That keeps "no profile yet" out
/// of the scoring rules, where it would otherwise be a second null case beside "a profile with no
/// skills" — two states that mean the same thing and would need the same branch twice.
/// </para>
/// </remarks>
public sealed class Profile : IUserOwned
{
    /// <summary>
    /// Enough for anyone's real skills and a bound on the request body. A hundred weighted skills
    /// is already more than scoring can use meaningfully.
    /// </summary>
    public const int MaxSkills = 100;

    private List<ProfileSkill> _skills = [];

    private List<JobHiringModel> _preferredHiringModels = [];

    private Profile()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
    }

    private Profile(Guid id, Guid userId, DateTimeOffset at)
    {
        Id = id;
        UserId = userId;
        CreatedAt = at;
        UpdatedAt = at;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public JobSeniority? TargetSeniority { get; private set; }

    public IReadOnlyList<JobHiringModel> PreferredHiringModels => _preferredHiringModels;

    /// <summary>
    /// The claimed skills, each with a canonical <see cref="SkillKey"/>. No two share a key.
    /// </summary>
    public IReadOnlyList<ProfileSkill> Skills => _skills;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// When the profile last actually changed. Not touched by a save that changed nothing, so it
    /// means what it says rather than "when it was last submitted".
    /// </summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Starts an empty profile for a user.
    /// </summary>
    /// <exception cref="ArgumentException">When there is no owner.</exception>
    public static Profile Create(Guid userId, DateTimeOffset at)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A profile must belong to a user.", nameof(userId));
        }

        return new Profile(Guid.CreateVersion7(), userId, at);
    }

    /// <summary>
    /// Replaces the whole profile with what was submitted.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when something changed. The caller uses it to decide whether to write
    /// at all, and a later phase uses it to decide whether every score needs recomputing — which is
    /// the expensive consequence of a profile edit and must not be paid for a no-op save.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// When the draft carries more than <see cref="MaxSkills"/> skills, two skills that normalise to
    /// the same <see cref="SkillKey"/>, or an enumeration value that is not defined.
    /// </exception>
    public bool Replace(ProfileDraft draft, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var skills = Validate(draft.Skills);
        var hiringModels = Validate(draft.PreferredHiringModels);
        var target = Validate(draft.TargetSeniority);

        var changed = target != TargetSeniority
            || !hiringModels.SequenceEqual(_preferredHiringModels)
            || !skills.SequenceEqual(_skills);

        TargetSeniority = target;
        _preferredHiringModels = hiringModels;
        _skills = skills;

        if (changed)
        {
            UpdatedAt = at;
        }

        return changed;
    }

    /// <summary>
    /// Checks the skills and copies them, keeping the order they were submitted in.
    /// </summary>
    /// <remarks>
    /// Two spellings of one skill are refused rather than merged. Merging would have to pick a
    /// weight, and picking either one throws away something the person typed on purpose; the
    /// submitted order is kept because it is the order the screen will show them in.
    /// </remarks>
    private static List<ProfileSkill> Validate(IReadOnlyList<ProfileSkill> skills)
    {
        ArgumentNullException.ThrowIfNull(skills);

        if (skills.Count > MaxSkills)
        {
            throw new ArgumentException(
                $"A profile cannot hold more than {MaxSkills} skills.",
                nameof(skills));
        }

        var keys = new Dictionary<SkillKey, ProfileSkill>();
        var kept = new List<ProfileSkill>(skills.Count);

        foreach (var skill in skills)
        {
            ArgumentNullException.ThrowIfNull(skill, nameof(skills));

            if (!keys.TryAdd(skill.Key, skill))
            {
                throw new ArgumentException(
                    $"'{keys[skill.Key].DisplayName}' and '{skill.DisplayName}' are the same "
                    + $"skill ({skill.Key}). Keep one of them.",
                    nameof(skills));
            }

            kept.Add(skill);
        }

        return kept;
    }

    /// <summary>
    /// De-duplicates the contract preferences and refuses an undefined value.
    /// </summary>
    /// <remarks>
    /// Duplicates are dropped rather than refused, unlike duplicate skills: a repeated preference
    /// carries no second piece of information to lose.
    /// </remarks>
    private static List<JobHiringModel> Validate(IReadOnlyList<JobHiringModel> hiringModels)
    {
        ArgumentNullException.ThrowIfNull(hiringModels);

        var kept = new List<JobHiringModel>(hiringModels.Count);

        foreach (var model in hiringModels)
        {
            if (!Enum.IsDefined(model))
            {
                throw new ArgumentException(
                    $"'{(int)model}' is not a hiring model.",
                    nameof(hiringModels));
            }

            if (!kept.Contains(model))
            {
                kept.Add(model);
            }
        }

        return kept;
    }

    private static JobSeniority? Validate(JobSeniority? target)
    {
        if (target is { } value && !Enum.IsDefined(value))
        {
            throw new ArgumentException($"'{(int)value}' is not a seniority.", nameof(target));
        }

        return target;
    }
}
