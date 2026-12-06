using Microsoft.AspNetCore.Antiforgery;

namespace Vaga.Lumi.Api.Authentication;

/// <summary>
/// Rejects a state-changing request that does not carry a valid antiforgery token.
/// </summary>
/// <remarks>
/// <para>
/// Minimal APIs validate antiforgery automatically only for form posts. This application speaks
/// JSON, so without an explicit filter the middleware would be present and enforce nothing — a
/// control that exists in the pipeline and not in fact.
/// </para>
/// <para>
/// The session cookie is already <c>SameSite=Lax</c>, which stops a cross-site POST from carrying
/// it. This is the second layer: <c>Lax</c> is a browser behaviour, and it does not cover a
/// same-site subdomain, which browsers consider same-site.
/// </para>
/// </remarks>
internal sealed class AntiforgeryFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var antiforgery = context.HttpContext.RequestServices.GetRequiredService<IAntiforgery>();

        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext).ConfigureAwait(false);
        }
        catch (AntiforgeryValidationException)
        {
            // No detail: the message would tell a caller which half of the double submit was wrong.
            return Results.Problem(
                title: "Invalid antiforgery token.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        return await next(context).ConfigureAwait(false);
    }
}
