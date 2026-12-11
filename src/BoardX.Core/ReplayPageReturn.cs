using System;

namespace BoardX.Core;

// A successful provider call alone does not prove that the menu was left.
internal sealed class ReplayPageReturn(LeaderboardQuery selection)
{
    internal LeaderboardQuery Selection { get; } = selection;
    internal bool LeftMenu { get; private set; }
    internal bool Confirmed { get; private set; }

    internal void ExitMenu() => LeftMenu = true;
    internal bool Complete(bool launched) => Confirmed = launched && LeftMenu;

    internal LeaderboardQuery? Restore(LeaderboardQuery current) =>
        Confirmed && Selection.SameSelection(current) ? PageNavigation.RestoreIndependentPage(current, Selection) : null;

    internal static int ClampPage(int page, int totalPages) => Math.Min(page, Math.Max(1, totalPages));
}
