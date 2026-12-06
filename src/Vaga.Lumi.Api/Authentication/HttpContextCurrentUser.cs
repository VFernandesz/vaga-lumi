using System.Security.Claims;
using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Api.Authentication;

/// <summary>
/// Reads the current user from the request's authenticated principal.
/// </summary>
/// <remarks>
/// Written before there was a login, when it always returned <see langword="null"/> and the global
/// query filter hid every personal row. That was the intended order: the scoping was in place and
/// proven before anything could authenticate, rather than bolted on afterwards. It now returns the
/// signed-in user, and the behaviour for an anonymous request is unchanged.
/// </remarks>
internal sealed class HttpContextCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid? Id
    {
        get
        {
            var subject = accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);

            // A malformed or absent claim is treated as "no user", never as a parse failure that
            // could surface the raw claim value in an error.
            return Guid.TryParse(subject, out var id) ? id : null;
        }
    }
}
