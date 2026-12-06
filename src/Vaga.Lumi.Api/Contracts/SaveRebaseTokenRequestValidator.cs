using FluentValidation;
using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// Bounds the token before anything is done with it.
/// </summary>
/// <remarks>
/// <see cref="ProviderToken"/> enforces the same limits and throws, which is right for a domain
/// invariant but wrong as an HTTP response: an unhandled <see cref="ArgumentException"/> is a 500
/// that tells the caller nothing. This turns the same rules into a 400 that says which field is
/// wrong — and, deliberately, never quotes the value back, because the value is the secret.
/// </remarks>
internal sealed class SaveRebaseTokenRequestValidator : AbstractValidator<SaveRebaseTokenRequest>
{
    public SaveRebaseTokenRequestValidator()
    {
        RuleFor(request => request.Token)
            .NotEmpty()
            .WithMessage("A token is required.")
            .MaximumLength(ProviderToken.MaxLength)
            .WithMessage($"A token cannot exceed {ProviderToken.MaxLength} characters.");
    }
}
