namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Where the current request came from.
/// </summary>
/// <remarks>
/// A port for the same reason <see cref="ICurrentUser"/> is one: the persistence layer records this
/// but must not reach for <c>HttpContext</c> to get it. Separate from <see cref="ICurrentUser"/>
/// because it answers a different question — that one is identity, this one is provenance, and a
/// request can have either without the other.
/// </remarks>
public interface IRequestOrigin
{
    /// <summary>
    /// The caller's address, or <see langword="null"/> when it cannot be determined.
    /// </summary>
    /// <remarks>
    /// Behind a proxy this is only as trustworthy as the forwarded-headers configuration that
    /// produced it, which is why it is recorded as evidence and never used to decide anything.
    /// </remarks>
    public string? ClientAddress { get; }
}
