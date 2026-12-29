using System;

namespace BoardX.Core;

// A successful provider call alone does not prove that the menu was left.
internal sealed class ReplayPageReturn(LeaderboardQuery selection, ProfileReplayState? profile = null)
{
    internal LeaderboardQuery Selection { get; } = selection;
    internal bool LeftMenu { get; private set; }
    internal bool Confirmed { get; private set; }

    internal void ExitMenu() => LeftMenu = true;
    internal bool Complete(bool launched) => Confirmed = launched && LeftMenu;

    internal LeaderboardQuery? Restore(LeaderboardQuery current) =>
        Confirmed && Selection.SameSelection(current) ? PageNavigation.RestoreIndependentPage(current, Selection) : null;

    internal ProfileReplayState? TakeProfile(LeaderboardQuery? current, string? playerId)
    {
        if (!Confirmed) return null;
        var saved = profile;
        profile = null;
        return saved != null && saved.Owner == playerId && current != null && Selection.SameSelection(current)
            && saved.Board.Equals(Selection) ? saved : null;
    }

    internal static int ClampPage(int page, int totalPages) => Math.Min(page, Math.Max(1, totalPages));
}

// Only navigation state survives gameplay. Scores and profile data are loaded for the verified owner again.
internal sealed class ProfileReplayState(LeaderboardQuery board, string owner, bool global, ProfileList tab,
    int[] pages, ProfileChart history, int historyPage, ProfileListOptions filters = default, ProfileListOptions historyOrder = default,
    RatingProvider provider = RatingProvider.BeatLeader, AccCategory category = AccCategory.Overall, bool accAttempts = false)
{
    private readonly int[] _pages = (int[])pages.Clone();
    internal LeaderboardQuery Board { get; } = board;
    internal string Owner { get; } = owner;
    internal bool Global { get; } = global;
    internal RatingProvider Provider { get; } = provider;
    internal AccCategory Category { get; } = category;
    internal bool AccAttempts { get; } = accAttempts;
    internal ProfileList Tab { get; } = tab;
    internal ProfileChart History { get; } = history;
    internal int HistoryPage { get; } = historyPage;
    internal ProfileListOptions Filters { get; } = filters;
    internal ProfileListOptions HistoryOrder { get; } = historyOrder;

    internal void CopyPagesTo(int[] pages) => _pages.CopyTo(pages, 0);

    internal static int ClampHistoryPage(int index, int count) =>
        Math.Min(index, Math.Max(0, (count - 1) / BeatLeaderProfileData.HistorySize));
}
