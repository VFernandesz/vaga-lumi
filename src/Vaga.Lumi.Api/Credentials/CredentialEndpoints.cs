using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Vaga.Lumi.Api.Authentication;
using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Api.Credentials;

internal static class CredentialEndpoints
{
    /// <summary>
    /// A token is a few hundred characters. The cap is on the whole body, so a caller cannot make
    /// the server buffer megabytes before validation gets a chance to reject the field.
    /// </summary>
    private const long MaxBodyBytes = 4 * 1024;

    public static void MapCredentialEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Every route here is personal, so authorisation is on the group: a route added later is
        // protected by default rather than by whoever adds it remembering.
        var group = endpoints.MapGroup("/me/credentials")
            .RequireAuthorization();

        group.MapGet("/rebase", async (
            IProviderCredentialStore store,
            CancellationToken cancellationToken) =>
        {
            var validatedAt = await store
                .GetRebaseTokenValidatedAtAsync(cancellationToken)
                .ConfigureAwait(false);

            return Results.Ok(new RebaseCredentialStatusResponse(
                Configured: validatedAt is not null,
                LastValidatedAt: validatedAt));
        })
        .WithName("RebaseCredentialStatus");

        group.MapPut("/rebase", async (
            SaveRebaseTokenRequest request,
            IValidator<SaveRebaseTokenRequest> validator,
            IProviderCredentialStore store,
            CancellationToken cancellationToken) =>
        {
            var validation = await validator
                .ValidateAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!validation.IsValid)
            {
                return Results.ValidationProblem(validation.ToDictionary());
            }

            // Create can still throw on a value the validator accepted — it trims, and a token of
            // only whitespace is empty afterwards. NotEmpty catches that, so this is belt and
            // braces rather than a second rule to keep in step.
            var token = ProviderToken.Create(request.Token!);

            var result = await store
                .SaveRebaseTokenAsync(token, cancellationToken)
                .ConfigureAwait(false);

            return result.Stored ? Results.NoContent() : Problem(result.Status);
        })
        .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
        .AddEndpointFilter<AntiforgeryFilter>()
        .WithName("SaveRebaseToken");

        group.MapDelete("/rebase", async (
            IProviderCredentialStore store,
            CancellationToken cancellationToken) =>
        {
            // The answer is the same whether a credential existed or not. Removing something that
            // is already gone is not an error, and a 404 here would only confirm the absence to a
            // caller who is already authenticated as its owner — noise, not information.
            await store.RemoveRebaseTokenAsync(cancellationToken).ConfigureAwait(false);

            return Results.NoContent();
        })
        .AddEndpointFilter<AntiforgeryFilter>()
        .WithName("RemoveRebaseToken");
    }

    /// <summary>
    /// Turns a refusal from Rebase into a response, keeping the distinctions that matter to the
    /// person reading it.
    /// </summary>
    /// <remarks>
    /// <see cref="RebaseTokenStatus.Invalid"/> and
    /// <see cref="RebaseTokenStatus.AccountWithoutAccess"/> must not collapse into one message.
    /// They correspond to Rebase answering 401 and 403, and the remedies are opposite: the first is
    /// fixed by pasting a new token, the second is not fixed by any token at all, because the
    /// account itself has no catalogue access. Telling the second user to generate a new token
    /// sends them around a loop that cannot end (see adr/0006).
    /// </remarks>
    private static IResult Problem(RebaseTokenStatus status) => status switch
    {
        RebaseTokenStatus.Invalid => Results.Problem(
            title: "Rebase refused the token.",
            detail: "Rebase did not accept this token. Check that it was copied whole, or "
                + "generate a new one in the Rebase account settings.",
            statusCode: StatusCodes.Status400BadRequest),

        RebaseTokenStatus.AccountWithoutAccess => Results.Problem(
            title: "The token works, but the account cannot read the catalogue.",
            detail: "Rebase accepted the token and then refused the request. That is an account "
                + "permission, not a bad token, so generating a new one will not help. Ask Rebase "
                + "for catalogue access on this account.",
            statusCode: StatusCodes.Status422UnprocessableEntity),

        RebaseTokenStatus.RateLimited => Results.Problem(
            title: "Rebase is rate limiting this account.",
            detail: "The token could not be checked right now because the account is over its "
                + "limit of 60 calls a minute. Nothing was saved. Try again shortly.",
            statusCode: StatusCodes.Status429TooManyRequests),

        // Unavailable, and anything a future status adds. The default is the cautious one: an
        // unrecognised outcome is not treated as the caller's fault, and nothing was stored.
        _ => Results.Problem(
            title: "Rebase could not be reached.",
            detail: "The token was not saved because it could not be checked against Rebase. "
                + "This is a problem reaching Rebase, not a problem with the token.",
            statusCode: StatusCodes.Status503ServiceUnavailable),
    };
}
