namespace Vaga.Lumi.Application.Rebase;

/// <summary>
/// One page of a catalogue request.
/// </summary>
/// <remarks>
/// The bounds are the provider's, and they are enforced here rather than trusted to the caller
/// because the API answers 422 instead of clamping: asking for 100 jobs a page does not return 50,
/// it returns nothing and spends a call from the minute's budget.
/// </remarks>
public sealed record RebaseJobQuery
{
    /// <summary>The largest page number the API accepts.</summary>
    public const int MaxPage = 500;

    /// <summary>The largest page size the API accepts.</summary>
    public const int MaxPageSize = 50;

    private readonly int _page = 1;
    private readonly int _pageSize = MaxPageSize;

    public int Page
    {
        get => _page;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxPage);
            _page = value;
        }
    }

    /// <summary>
    /// Defaults to the maximum: the sync reads the whole catalogue, and a smaller page only spends
    /// more of the per-minute budget for the same data.
    /// </summary>
    public int PageSize
    {
        get => _pageSize;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxPageSize);
            _pageSize = value;
        }
    }

    /// <summary>
    /// Whether to include jobs the account hid in the Rebase panel. True by default, because the
    /// catalogue is mirrored in full and hiding is a display decision made locally — dropping
    /// hidden jobs here would make the local "unhide" button lie.
    /// </summary>
    public bool IncludeHidden { get; init; } = true;
}
