using FluentValidation;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// Refuses a query string this API cannot act on.
/// </summary>
/// <remarks>
/// <para>
/// Every rule mirrors a bound the application enforces by throwing. The duplication is deliberate,
/// for the reason the profile's validator gives: throwing is right for an invariant and wrong as an
/// HTTP response, and the constants come from the application's own types so the two cannot drift.
/// </para>
/// <para>
/// A filter is refused rather than ignored. These URLs are meant to be saved and shared, so a word
/// this API does not know is better answered with "that is not a seniority" than with a page of
/// results the link did not ask for — which the reader would take for the answer.
/// </para>
/// </remarks>
internal sealed class JobListRequestValidator : AbstractValidator<JobListRequest>
{
    public JobListRequestValidator()
    {
        RuleFor(request => request.Page)
            .InclusiveBetween(1, JobListQuery.MaxPage)
            .When(request => request.Page.HasValue)
            .WithMessage($"A page is between 1 and {JobListQuery.MaxPage}.");

        RuleFor(request => request.PageSize)
            .InclusiveBetween(1, JobListQuery.MaxPageSize)
            .When(request => request.PageSize.HasValue)
            .WithMessage($"A page holds between 1 and {JobListQuery.MaxPageSize} jobs.");

        RuleFor(request => request.MinScore)
            .InclusiveBetween(JobListQuery.MinScore, JobListQuery.MaxScore)
            .When(request => request.MinScore.HasValue)
            .WithMessage(
                $"A score is between {JobListQuery.MinScore} and {JobListQuery.MaxScore}.");

        // Each of these is its own chain, never appended to another, because a When at the end of a
        // chain governs every rule in it (docs/adr/0007 found that the hard way).
        RuleFor(request => request.Skill)
            .Must(skill => SkillKey.TryFrom(skill, out _))
            .When(request => !string.IsNullOrWhiteSpace(request.Skill))
            .WithMessage("'{PropertyValue}' is not a usable skill.");

        RuleFor(request => request.Level)
            .Must(level => JobWire.TryReadSeniority(level, out _))
            .When(request => !string.IsNullOrWhiteSpace(request.Level))
            .WithMessage($"'{{PropertyValue}}' is not a seniority. Try one of: {Seniorities}.");

        RuleFor(request => request.Contract)
            .Must(contract => JobWire.TryReadHiringModel(contract, out _))
            .When(request => !string.IsNullOrWhiteSpace(request.Contract))
            .WithMessage($"'{{PropertyValue}}' is not a contract. Try one of: {HiringModels}.");

        RuleFor(request => request.Status)
            .Must(JobWire.IsStatusWord)
            .When(request => !string.IsNullOrWhiteSpace(request.Status))
            .WithMessage($"'{{PropertyValue}}' is not a status. Try one of: {Statuses}.");

        RuleFor(request => request.IncludeHidden)
            .Must(JobWire.IsFlagWord)
            .When(request => !string.IsNullOrWhiteSpace(request.IncludeHidden))
            .WithMessage($"'{{PropertyValue}}' is not true or false.");
    }

    private static string Seniorities { get; } = Words<JobSeniority>();

    private static string HiringModels { get; } = Words<JobHiringModel>();

    private static string Statuses { get; } =
        $"{Words<JobStatus>()}, {JobWire.EveryStatus}";

    /// <summary>
    /// The accepted words, listed in the message rather than left for the reader to guess. Built
    /// from the enum so a new member cannot be missing from the help.
    /// </summary>
    private static string Words<T>()
        where T : struct, Enum =>
        string.Join(", ", JobWire.NamesOf<T>().Select(name => name.ToLowerInvariant()));
}
