namespace BoardX.Core;

public readonly struct PageNavigation
{
    public int? TotalPages { get; }
    public int? First { get; }
    public int? Previous { get; }
    public int? Next { get; }
    public int? Last { get; }

    public static LeaderboardQuery RestoreIndependentPage(LeaderboardQuery selection, LeaderboardQuery? independent) =>
        independent != null && selection.SameSelection(independent)
            ? new LeaderboardQuery(selection.Provider, selection.Map, independent.PageNumber, selection.Selection,
                selection.Country, selection.PlayerId)
            : selection;

    public PageNavigation(LeaderboardQuery? selection, LeaderboardPage? response)
    {
        TotalPages = selection != null && selection.Equals(response?.Query) ? response!.TotalPages : null;
        var current = selection?.PageNumber ?? 1;
        First = current > 1 ? 1 : null;
        Previous = current > 1 ? (TotalPages is int count && count > 0 && count < current ? count : current - 1) : null;
        Next = TotalPages > current ? current + 1 : null;
        Last = TotalPages is int last && last > 0 && last != current ? last : null;
    }
}
