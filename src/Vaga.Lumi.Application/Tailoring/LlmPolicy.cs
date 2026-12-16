namespace Vaga.Lumi.Application.Tailoring;

/// <summary>
/// Whether a model is available, and how much one person may spend on it.
/// </summary>
/// <remarks>
/// <para>
/// Every instance runs on its operator's own key, so the budget is not a quota: it protects that
/// operator's bill from a bug that repeats calls, from other people on the allow-list spending the
/// same key, and from a stolen session (security rule 9). It is counted in tokens rather than money
/// because tokens are what every provider reports, and a local model costs none.
/// </para>
/// <para>
/// A request is allowed only if what was spent in the window, plus a reservation for it, still
/// fits. The reservation is what stops two quick requests from both slipping under the cap before
/// either has been charged: each pending model row counts at <see cref="ReservedTokensPerRequest"/>
/// until it ends and its real cost replaces it.
/// </para>
/// </remarks>
public sealed class LlmPolicy
{
    public const string SectionName = "Llm";

    /// <summary>Whether a provider is configured. Set from <c>Llm:Provider</c>, not bound directly.</summary>
    public bool Enabled { get; set; }

    /// <summary>Tokens one person may spend in <see cref="TailoringPolicy.Window"/>.</summary>
    public int DailyTokenLimit { get; set; } = 200_000;

    /// <summary>
    /// What a pending request is assumed to cost until its real cost is known: the largest prompt
    /// (forty 400-character lines and a 6,000-character advert, about 6,500 tokens) plus the
    /// largest answer.
    /// </summary>
    public int ReservedTokensPerRequest { get; set; } = 13_000;

    /// <summary>
    /// The most tokens one answer may have. Room for forty full lines in JSON: an answer cut at
    /// this limit is invalid and still paid for.
    /// </summary>
    public int MaxOutputTokens { get; set; } = 6_000;

    /// <summary>
    /// When the next request may be made, or <see langword="null"/> when one may be made now.
    /// </summary>
    /// <param name="spent">This person's model requests: when each was made and what it costs or reserves.</param>
    /// <param name="now">The present.</param>
    public DateTimeOffset? RefusedUntil(IReadOnlyList<(DateTimeOffset At, int Tokens)> spent, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(spent);

        var recent = spent
            .Where(entry => entry.At > now - TailoringPolicy.Window)
            .OrderBy(entry => entry.At)
            .ToList();

        long total = recent.Sum(entry => (long)entry.Tokens);

        if (total + ReservedTokensPerRequest <= DailyTokenLimit)
        {
            return null;
        }

        // Oldest first: the moment enough of them have aged out for this request's reservation
        // to fit is the one a Retry-After header should carry.
        foreach (var (at, tokens) in recent)
        {
            total -= tokens;

            if (total + ReservedTokensPerRequest <= DailyTokenLimit)
            {
                return at + TailoringPolicy.Window;
            }
        }

        // Unreachable while IsValid holds, since a reservation never exceeds the limit.
        return now + TailoringPolicy.Window;
    }

    /// <summary>Whether the values are inside the bounds the documentation gives.</summary>
    public bool IsValid() =>
        DailyTokenLimit is >= 1_000 and <= 10_000_000
        && ReservedTokensPerRequest >= 1
        && ReservedTokensPerRequest <= DailyTokenLimit
        && MaxOutputTokens is >= 256 and <= 16_000;
}
