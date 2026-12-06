using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Api.Auditing;

/// <summary>
/// Reads the caller's address from the current request.
/// </summary>
/// <remarks>
/// This is whatever <c>UseForwardedHeaders</c> left behind, so behind a proxy it is the forwarded
/// address and in front of one it is the socket's. Either way it is recorded as evidence and never
/// used to authorise anything, which is why a spoofed header here is a bad audit entry rather than
/// a bypass.
/// </remarks>
internal sealed class HttpContextRequestOrigin(IHttpContextAccessor accessor) : IRequestOrigin
{
    public string? ClientAddress =>
        accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
}
