using FluentValidation;
using Vaga.Lumi.Application.Resumes;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// Bounds a submitted résumé before the domain sees it.
/// </summary>
/// <remarks>
/// <para>
/// Every rule here mirrors one the domain already enforces by throwing, exactly as
/// <see cref="SaveProfileRequestValidator"/> does and for the same reason: throwing is right for an
/// invariant and wrong as an HTTP response, where an unhandled <see cref="ArgumentException"/> is a
/// 500 that names no field. The constants come from the domain types, so the two cannot drift into
/// a state where a value passes validation and then throws.
/// </para>
/// <para>
/// Each rule is its own chain. A <c>When</c> at the end of a chain governs every rule in it, so
/// folding a conditional rule into the chain above it would switch off the unconditional ones for
/// exactly the input they exist to catch.
/// </para>
/// </remarks>
internal sealed class SaveResumeRequestValidator : AbstractValidator<SaveResumeRequest>
{
    public SaveResumeRequestValidator()
    {
        RuleFor(request => request.Header)
            .NotNull()
            .WithMessage("A résumé needs a header.");

        When(request => request.Header is not null, () => RuleFor(request => request.Header!)
            .ChildRules(ValidateHeader));

        RuleFor(request => request.Summary)
            .MaximumLength(ResumeDocument.SummaryMaxLength)
            .WithMessage($"A summary cannot exceed {ResumeDocument.SummaryMaxLength} characters.");

        RuleFor(request => request.Experience)
            .Must(entries => entries is null || entries.Count <= ResumeDocument.MaxExperience)
            .WithMessage(
                $"A résumé cannot hold more than {ResumeDocument.MaxExperience} experience "
                + "entries.");

        RuleForEach(request => request.Experience)
            .NotNull()
            .WithMessage("An experience entry cannot be null.")
            .ChildRules(ValidateExperience);

        RuleFor(request => request.Education)
            .Must(entries => entries is null || entries.Count <= ResumeDocument.MaxEducation)
            .WithMessage(
                $"A résumé cannot hold more than {ResumeDocument.MaxEducation} education entries.");

        RuleForEach(request => request.Education)
            .NotNull()
            .WithMessage("An education entry cannot be null.")
            .ChildRules(ValidateEducation);

        RuleFor(request => request.Skills)
            .Must(skills => skills is null || skills.Count <= ResumeDocument.MaxSkills)
            .WithMessage($"A résumé cannot print more than {ResumeDocument.MaxSkills} skills.");

        RuleForEach(request => request.Skills)
            .Must(name => SkillKey.TryFrom(name, out _))
            .WithMessage("'{PropertyValue}' is not a usable skill name.");

        RuleFor(request => request.Skills)
            .Must(skills => FindTheRepeat(skills) is null)
            .WithMessage(DescribeTheRepeat);
    }

    private static void ValidateHeader(InlineValidator<SaveResumeHeaderRequest> header)
    {
        header.RuleFor(who => who.FullName)
            .NotEmpty()
            .WithMessage("A résumé needs a name.")
            .MaximumLength(ResumeHeader.FullNameMaxLength)
            .WithMessage($"A name cannot exceed {ResumeHeader.FullNameMaxLength} characters.");

        header.RuleFor(who => who.Headline).MaximumLength(ResumeHeader.HeadlineMaxLength);
        header.RuleFor(who => who.Location).MaximumLength(ResumeHeader.LocationMaxLength);
        header.RuleFor(who => who.Email).MaximumLength(ResumeHeader.EmailMaxLength);
        header.RuleFor(who => who.Phone).MaximumLength(ResumeHeader.PhoneMaxLength);
    }

    private static void ValidateExperience(InlineValidator<SaveResumeExperienceRequest?> job)
    {
        job.RuleFor(entry => entry!.Company)
            .NotEmpty()
            .WithMessage("An experience entry needs a company.")
            .MaximumLength(ResumeExperience.CompanyMaxLength);

        job.RuleFor(entry => entry!.Role)
            .NotEmpty()
            .WithMessage("An experience entry needs a role.")
            .MaximumLength(ResumeExperience.RoleMaxLength);

        job.RuleFor(entry => entry!.Start)
            .Must(IsMonth)
            .WithMessage("'{PropertyValue}' is not a month in yyyy-MM form.");

        job.RuleFor(entry => entry!.End)
            .Must(IsMonth)
            .WithMessage("'{PropertyValue}' is not a month in yyyy-MM form.")
            .When(entry => entry!.End is not null);

        // Its own chain, after both months are known to parse. Comparing an unparsed month would
        // report an ordering problem on top of a format problem, for one mistake.
        job.RuleFor(entry => entry!.End)
            .Must((entry, _) => EndsAfterItStarts(entry!.Start, entry.End))
            .WithMessage("A job cannot end before it started.")
            .When(entry => IsMonth(entry!.Start) && entry.End is not null && IsMonth(entry.End));

        job.RuleFor(entry => entry!.Bullets)
            .Must(bullets => bullets is null || bullets.Count <= ResumeExperience.MaxBullets)
            .WithMessage($"One job cannot carry more than {ResumeExperience.MaxBullets} bullets.");

        job.RuleForEach(entry => entry!.Bullets)
            .NotNull()
            .WithMessage("A bullet cannot be null.")
            .ChildRules(ValidateBullet);
    }

    private static void ValidateBullet(InlineValidator<SaveResumeBulletRequest?> bullet)
    {
        bullet.RuleFor(line => line!.Text)
            .NotEmpty()
            .WithMessage("A bullet needs text.")
            .MaximumLength(ResumeBullet.TextMaxLength)
            .WithMessage($"A bullet cannot exceed {ResumeBullet.TextMaxLength} characters.");

        bullet.RuleFor(line => line!.Skills)
            .Must(skills => skills is null || skills.Count <= ResumeBullet.MaxSkills)
            .WithMessage($"A bullet cannot carry more than {ResumeBullet.MaxSkills} skills.");

        bullet.RuleForEach(line => line!.Skills)
            .Must(name => SkillKey.TryFrom(name, out _))
            .WithMessage("'{PropertyValue}' is not a usable skill name.");
    }

    private static void ValidateEducation(InlineValidator<SaveResumeEducationRequest?> course)
    {
        course.RuleFor(entry => entry!.Institution)
            .NotEmpty()
            .WithMessage("An education entry needs an institution.")
            .MaximumLength(ResumeEducation.InstitutionMaxLength);

        course.RuleFor(entry => entry!.Course)
            .NotEmpty()
            .WithMessage("An education entry needs a course.")
            .MaximumLength(ResumeEducation.CourseMaxLength);

        course.RuleFor(entry => entry!.Start)
            .Must(IsMonth)
            .WithMessage("'{PropertyValue}' is not a month in yyyy-MM form.");

        course.RuleFor(entry => entry!.End)
            .Must(IsMonth)
            .WithMessage("'{PropertyValue}' is not a month in yyyy-MM form.")
            .When(entry => entry!.End is not null);

        course.RuleFor(entry => entry!.End)
            .Must((entry, _) => EndsAfterItStarts(entry!.Start, entry.End))
            .WithMessage("A course cannot end before it started.")
            .When(entry => IsMonth(entry!.Start) && entry.End is not null && IsMonth(entry.End));
    }

    private static bool IsMonth(string? text) => YearMonth.TryParse(text, out _);

    private static bool EndsAfterItStarts(string? start, string? end) =>
        !YearMonth.TryParse(start, out var from)
        || !YearMonth.TryParse(end, out var to)
        || to.Value >= from.Value;

    private static string DescribeTheRepeat(
        SaveResumeRequest request,
        IReadOnlyList<string?>? skills)
    {
        var repeat = FindTheRepeat(skills);

        return repeat is null
            ? "Two entries are the same skill."
            : $"'{repeat.Value.First}' and '{repeat.Value.Second}' are the same skill "
                + $"({repeat.Value.Key}). Keep one of them.";
    }

    /// <summary>
    /// The first pair of names that normalise to one skill.
    /// </summary>
    /// <remarks>
    /// Names that yield no key are skipped rather than counted: they already have an error of their
    /// own, and treating them as one repeated key would report a second problem that is not there.
    /// </remarks>
    private static (string First, string Second, SkillKey Key)? FindTheRepeat(
        IReadOnlyList<string?>? skills)
    {
        if (skills is null)
        {
            return null;
        }

        var seen = new Dictionary<SkillKey, string>();

        foreach (var name in skills)
        {
            if (name is null || !SkillKey.TryFrom(name, out var key))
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

/// <summary>
/// Refuses a page this API cannot serve.
/// </summary>
/// <remarks>
/// Its own class rather than rules on the request, for the reason every other validator here is
/// one: the bounds come from <see cref="ResumeHistoryQuery"/>, so the 400 and the type that
/// enforces it cannot drift apart.
/// </remarks>
internal sealed class ResumeHistoryRequestValidator : AbstractValidator<ResumeHistoryRequest>
{
    public ResumeHistoryRequestValidator()
    {
        RuleFor(request => request.Page)
            .InclusiveBetween(1, ResumeHistoryQuery.MaxPage)
            .When(request => request.Page.HasValue)
            .WithMessage($"A page is between 1 and {ResumeHistoryQuery.MaxPage}.");

        RuleFor(request => request.PageSize)
            .InclusiveBetween(1, ResumeHistoryQuery.MaxPageSize)
            .When(request => request.PageSize.HasValue)
            .WithMessage($"A page holds between 1 and {ResumeHistoryQuery.MaxPageSize} versions.");
    }
}
