namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Thrown when a call cannot be made within the time the local budget is allowed to wait.
/// </summary>
/// <remarks>
/// An exception rather than a return value because it is raised inside a
/// <see cref="DelegatingHandler"/>, where the only alternative would be to invent an
/// <see cref="HttpResponseMessage"/> that never came from a server. The client catches it at the
/// edge and turns it into a rate-limited outcome, so it never escapes the infrastructure layer.
/// </remarks>
internal sealed class RebaseBudgetExhaustedException : Exception
{
    public RebaseBudgetExhaustedException()
        : this("The local Rebase call budget is spent.", null)
    {
    }

    public RebaseBudgetExhaustedException(string message)
        : this(message, null)
    {
    }

    public RebaseBudgetExhaustedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public RebaseBudgetExhaustedException(TimeSpan retryAfter)
        : this("The local Rebase call budget is spent.", null) => RetryAfter = retryAfter;

    /// <summary>
    /// How long the budget believes the caller should wait. Advisory, and never negative.
    /// </summary>
    public TimeSpan? RetryAfter { get; }
}
