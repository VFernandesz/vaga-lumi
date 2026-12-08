using FluentValidation;
using Vaga.Lumi.Domain.Profiles;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// Bounds a submitted profile before the domain sees it.
/// </summary>
/// <remarks>
/// <para>
/// Every rule here mirrors one the domain already enforces by throwing. That duplication is the
/// point: throwing is right for an invariant and wrong as an HTTP response, where an unhandled
/// <see cref="ArgumentException"/> is a 500 that names no field. The constants come from the domain
/// types, so the two cannot drift into a state where a value passes validation and then throws.
/// </para>
/// <para>
/// The interesting rule is the last one. Two spellings of one skill are not a bad field — each is
/// fine on its own — so it is checked across the list, and the message names both so the person can
/// see why.
/// </para>
/// </remarks>
internal sealed class SaveProfileRequestValidator : AbstractValidator<SaveProfileRequest>
{
    /// <summary>
    /// Three today, and a cap rather than an exact count so adding a hiring model is not a
    /// validation change. Duplicates are dropped by the domain, so a list longer than this is
    /// padding, not preference.
    /// </summary>
    private const int MaxHiringModels = 10;

    public SaveProfileRequestValidator()
    {
        RuleFor(request => request.TargetSeniority)
            .Must(value => value is null || ProfileWire.TryReadSeniority(value, out _))
            .WithMessage("'{PropertyValue}' is not a seniority.");

        RuleFor(request => request.PreferredHiringModels)
            .Must(models => models is null || models.Count <= MaxHiringModels)
            .WithMessage($"At most {MaxHiringModels} hiring models can be sent.");

        RuleForEach(request => request.PreferredHiringModels)
            .Must(value => ProfileWire.TryReadHiringModel(value, out _))
            .WithMessage("'{PropertyValue}' is not a hiring model.");

        RuleFor(request => request.Skills)
            .Must(skills => skills is null || skills.Count <= Profile.MaxSkills)
            .WithMessage($"A profile cannot hold more than {Profile.MaxSkills} skills.");

        RuleForEach(request => request.Skills)
            .NotNull()
            .WithMessage("A skill cannot be null.")
            .ChildRules(skill =>
            {
                skill.RuleFor(entry => entry!.Name)
                    .NotEmpty()
                    .WithMessage("A skill needs a name.")
                    .MaximumLength(SkillKey.MaxLength)
                    .WithMessage($"A skill cannot exceed {SkillKey.MaxLength} characters.");

                // Its own chain, and not appended to the one above, because a When at the end of a
                // chain governs every rule in it: folded into the rules above, a blank name would
                // skip NotEmpty as well and reach the domain, which throws — a 500 for input the
                // validator exists to turn into a 400. The condition is only here to keep a blank
                // name from collecting two messages for one mistake.
                skill.RuleFor(entry => entry!.Name)
                    .Must(name => SkillKey.TryFrom(name, out _))
                    .WithMessage("'{PropertyValue}' is not a usable skill name.")
                    .When(entry => !string.IsNullOrWhiteSpace(entry!.Name));

                skill.RuleFor(entry => entry!.Weight)
                    .InclusiveBetween(ProfileSkill.MinWeight, ProfileSkill.MaxWeight);

                skill.RuleFor(entry => entry!.Years)
                    .InclusiveBetween(0, ProfileSkill.MaxYears)
                    .When(entry => entry!.Years is not null);
            });

        RuleFor(request => request.Skills)
            .Must(NoSkillTwice)
            .WithMessage(DescribeTheRepeat);
    }

    /// <summary>
    /// Whether any two entries normalise to the same skill.
    /// </summary>
    /// <remarks>
    /// Names that yield no key are skipped rather than counted: they already have an error of their
    /// own, and treating them as one repeated key would report a second problem that is not there.
    /// </remarks>
    private static bool NoSkillTwice(IReadOnlyList<SaveProfileSkillRequest?>? skills) =>
        FindTheRepeat(skills) is null;

    private static string DescribeTheRepeat(SaveProfileRequest request, IReadOnlyList<SaveProfileSkillRequest?>? skills)
    {
        var repeat = FindTheRepeat(skills);

        return repeat is null
            ? "Two entries are the same skill."
            : $"'{repeat.Value.First}' and '{repeat.Value.Second}' are the same skill "
                + $"({repeat.Value.Key}). Keep one of them.";
    }

    private static (string First, string Second, SkillKey Key)? FindTheRepeat(
        IReadOnlyList<SaveProfileSkillRequest?>? skills)
    {
        if (skills is null)
        {
            return null;
        }

        var seen = new Dictionary<SkillKey, string>();

        foreach (var skill in skills)
        {
            if (skill?.Name is not { } name || !SkillKey.TryFrom(name, out var key))
            {
                continue;
            }

            if (seen.TryGetValue(key, out var first))
            {
                return (first.Trim(), name.Trim(), key);
            }

            seen[key] = name;
        }

        return null;
    }
}
