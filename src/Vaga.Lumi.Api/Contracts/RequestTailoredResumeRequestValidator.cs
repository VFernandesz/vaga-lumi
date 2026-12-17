using System.Text;
using FluentValidation;
using Vaga.Lumi.Application.Tailoring;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// Accepts the three methods by their exact names, or none, which means the rules; the pasted
/// answer and its fingerprint belong to the manual method and to no other.
/// </summary>
/// <remarks>
/// Exact and lower case, like every other enumerated value this API reads: a second spelling that
/// happens to work is a second spelling a client starts to depend on.
/// </remarks>
internal sealed class RequestTailoredResumeRequestValidator : AbstractValidator<RequestTailoredResumeRequest>
{
    public RequestTailoredResumeRequestValidator()
    {
        RuleFor(request => request.Method)
            .Must(method => method is null
                or RequestTailoredResumeRequest.Rules
                or RequestTailoredResumeRequest.Llm
                or RequestTailoredResumeRequest.Manual)
            .WithMessage(
                $"The method must be '{RequestTailoredResumeRequest.Rules}', '{RequestTailoredResumeRequest.Llm}' or '{RequestTailoredResumeRequest.Manual}'.");

        When(request => request.Method == RequestTailoredResumeRequest.Manual, () =>
        {
            RuleFor(request => request.Answer)
                .NotEmpty()
                .Must(answer => answer is null || Encoding.UTF8.GetByteCount(answer) <= RewriteAnswer.MaxBytes)
                .WithMessage($"The answer must be at most {RewriteAnswer.MaxBytes} bytes.")
                .Must(answer => answer is null || !answer.Contains('\0', StringComparison.Ordinal))
                .WithMessage("The answer cannot hold a NUL character.");

            RuleFor(request => request.Fingerprint)
                .NotEmpty()
                .Matches("^[0-9a-f]{16}$")
                .WithMessage("The fingerprint must be the one the prompt came with.");
        }).Otherwise(() =>
        {
            RuleFor(request => request.Answer)
                .Null()
                .WithMessage("Only the manual method takes an answer.");

            RuleFor(request => request.Fingerprint)
                .Null()
                .WithMessage("Only the manual method takes a fingerprint.");
        });
    }
}
