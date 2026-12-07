namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Spends one unit of the shared account budget per outgoing call.
/// </summary>
/// <remarks>
/// <para>
/// A handler rather than a wrapper around each call site, so nothing that talks to Rebase can
/// forget. It is registered on every Rebase typed client, and the budget it consults is a singleton
/// shared by all of them.
/// </para>
/// <para>
/// Its position in the chain matters: it sits inside the resilience handler, closest to the
/// network. A retry therefore passes through the budget again and costs a call, which is the truth
/// — the provider counts retries too.
/// </para>
/// </remarks>
internal sealed class RebaseBudgetHandler : DelegatingHandler
{
    private readonly RebaseCallBudget _budget;

    public RebaseBudgetHandler(RebaseCallBudget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        _budget = budget;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        await _budget.AcquireAsync(cancellationToken).ConfigureAwait(false);

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        _budget.Observe(response);

        return response;
    }
}
