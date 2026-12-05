namespace Vaga.Lumi.IntegrationTests.Persistence;

/// <summary>
/// A clock the test moves by hand.
/// </summary>
/// <remarks>
/// Hand-written rather than taken from <c>Microsoft.Extensions.TimeProvider.Testing</c>: two members
/// are all this needs, and a package would have to be justified under rule 11 for less code than
/// this file contains.
/// </remarks>
internal sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan amount) => _now = _now.Add(amount);
}
