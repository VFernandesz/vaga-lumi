using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.IntegrationTests.Persistence;

/// <summary>
/// A probe that answers whatever the test tells it to, and counts how often it was asked.
/// </summary>
internal sealed class StubRebaseTokenProbe(RebaseTokenStatus status) : IRebaseTokenProbe
{
    public int Calls { get; private set; }

    /// <summary>
    /// The token the store handed over, so a test can assert the store passes through what it was
    /// given rather than something it rebuilt along the way.
    /// </summary>
    public ProviderToken? LastToken { get; private set; }

    public Task<RebaseTokenStatus> ProbeAsync(
        ProviderToken token,
        CancellationToken cancellationToken)
    {
        Calls++;
        LastToken = token;
        return Task.FromResult(status);
    }
}
