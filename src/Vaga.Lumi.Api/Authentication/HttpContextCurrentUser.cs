using System.Security.Claims;
using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Api.Authentication;

/// <summary>
/// Reads the current user from the request's authenticated principal.
/// </summary>
/// <remarks>
/// There is no login yet, so in practice this returns <see langword="null"/> today and the global
/// query filter hides every personal row. That is the intended order: the scoping is in place and
/// proven before anything can authenticate, rather than bolted on afterwards.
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
