using FluentValidation;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// Accepts the two methods by their exact names, or none, which means the rules.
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
                or RequestTailoredResumeRequest.Llm)
            .WithMessage($"The method must be '{RequestTailoredResumeRequest.Rules}' or '{RequestTailoredResumeRequest.Llm}'.");
    }
}
