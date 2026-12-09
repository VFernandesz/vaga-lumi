using FluentValidation;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// Refuses a move this API cannot act on.
/// </summary>
/// <remarks>
/// <para>
/// Every rule mirrors a bound the domain enforces by throwing, for the reason
/// <see cref="JobListRequestValidator"/> gives: throwing is right for an invariant and wrong as an
/// HTTP response, and the constants come from the domain's own type so the two cannot drift.
/// </para>
/// <para>
/// Each rule is its own chain. A <c>When</c> at the end of a chain governs every rule in it, which
/// <c>docs/adr/0007</c> found the hard way, and the cost of getting it wrong here is a validator
/// that stops checking the note the moment a date is absent.
/// </para>
/// </remarks>
internal sealed class MoveStageRequestValidator : AbstractValidator<MoveStageRequest>
{
    public MoveStageRequestValidator(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        RuleFor(request => request.Stage)
            .NotEmpty()
            .WithMessage($"A stage is required. One of: {PipelineWire.Stages}.");

        RuleFor(request => request.Stage)
            .Must(stage => JobWire.TryReadStage(stage, out _))
            .When(request => !string.IsNullOrWhiteSpace(request.Stage))
            .WithMessage($"'{{PropertyValue}}' is not a stage. Try one of: {PipelineWire.Stages}.");

        RuleFor(request => request.Outcome)
            .Must(outcome => PipelineWire.TryReadOutcome(outcome, out _))
            .When(request => !string.IsNullOrWhiteSpace(request.Outcome))
            .WithMessage(
                $"'{{PropertyValue}}' is not an outcome. Try one of: {PipelineWire.Outcomes}.");

        // Checked only once the stage itself reads, so a typo in the stage produces one refusal
        // about the stage rather than two about different fields.
        RuleFor(request => request.Outcome)
            .Must((request, _) => PipelineWire.OutcomeFitsStage(request))
            .When(request =>
                !string.IsNullOrWhiteSpace(request.Outcome)
                && JobWire.TryReadStage(request.Stage, out _))
            .WithMessage(
                $"Only a process at {nameof(PipelineStage.Closed)} has an outcome.");

        RuleFor(request => request.Note)
            .MaximumLength(JobInterestEvent.NoteMaxLength)
            .WithMessage(
                $"A note cannot be longer than {JobInterestEvent.NoteMaxLength} characters.");

        RuleFor(request => request.OccurredAt)
            .Must(when => PipelineWire.Happened(when!.Value, timeProvider.GetUtcNow()))
            .When(request => request.OccurredAt.HasValue)
            .WithMessage(PipelineWire.OutsideTheWindow);
    }
}

/// <summary>
/// Refuses a history row this API cannot act on.
/// </summary>
/// <remarks>
/// The note is required here and optional on a move, which is the difference between the two
/// routes: a move records itself, and this one records nothing but what was written.
/// </remarks>
internal sealed class AddEventRequestValidator : AbstractValidator<AddEventRequest>
{
    public AddEventRequestValidator(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        RuleFor(request => request.Note)
            .NotEmpty()
            .WithMessage("A note cannot be empty.");

        RuleFor(request => request.Note)
            .MaximumLength(JobInterestEvent.NoteMaxLength)
            .WithMessage(
                $"A note cannot be longer than {JobInterestEvent.NoteMaxLength} characters.");

        RuleFor(request => request.Kind)
            .Must(kind => PipelineWire.TryReadNoteKind(kind, out _))
            .When(request => !string.IsNullOrWhiteSpace(request.Kind))
            .WithMessage($"'{{PropertyValue}}' is not a kind. Try one of: {PipelineWire.NoteKinds}.");

        RuleFor(request => request.OccurredAt)
            .Must(when => PipelineWire.Happened(when!.Value, timeProvider.GetUtcNow()))
            .When(request => request.OccurredAt.HasValue)
            .WithMessage(PipelineWire.OutsideTheWindow);
    }
}
