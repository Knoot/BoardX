using BoardX.Core;
using BoardX.UI;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class StableTableLayoutTests
{
    private static readonly MapContext Map = new(new string('a', 40), "ExpertPlus", "Standard");
    private static readonly PlayerIdentity Own = new("BeatLeader", "own");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static LeaderboardPage Page(int count, int number = 2, MapContext? map = null)
    {
        var rows = Enumerable.Range(0, count).Select(i => new ScoreRow(
            i == 0 ? Own : new PlayerIdentity("BeatLeader", $"player-{i}"), $"score-{i}", $"Player {i}",
            (number - 1) * 10 + i + 1, 100000 - i, .95, null, null, null)).ToArray();
        return new LeaderboardPage(new LeaderboardQuery(RatingProvider.BeatLeader, map ?? Map, number), rows, 30, Now);
    }

    private static PersonalScoreSnapshot Personal(LeaderboardPage page, string scoreId, int? rank) =>
        new(page, PersonalStatus.Available, "test", Own,
            new SecondaryScore(new SecondaryQuery(page.Query.Provider, page.Map, Own.ProfileId), Own,
                scoreId, 100000, .95, null, null, null),
            scopeRank: rank.HasValue ? new ScopeRank(rank.Value, ScopeRankSource.CachedBlock, Now) : null);

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(5)]
    [TestCase(10)]
    public void FixedGeometryForEveryPageSizeAndAvailablePlacement(int count)
    {
        var page = Page(count);
        AssertGeometry(PersonalRowState.Resolve(page, null), PersonalRowPlacement.Hidden);
        AssertGeometry(PersonalRowState.Resolve(page, Personal(page, "personal", 10)), PersonalRowPlacement.Above);
        AssertGeometry(PersonalRowState.Resolve(page, Personal(page, "personal", 21)), PersonalRowPlacement.Below);
        AssertGeometry(PersonalRowState.Resolve(page, Personal(page, "personal", null)), PersonalRowPlacement.Below);
        if (count > 0)
            AssertGeometry(PersonalRowState.Resolve(page, Personal(page, "score-0", 11)), PersonalRowPlacement.OnPage);
    }

    [Test]
    public void ChangingMapPageAndLatePersonalUpdatesKeepsFooterAndNavigationFixed()
    {
        var full = Page(10);
        var personal = Personal(full, "personal", 10);
        AssertGeometry(PersonalRowState.Resolve(full, personal), PersonalRowPlacement.Above);

        var partial = Page(5, 1);
        AssertGeometry(PersonalRowState.Resolve(partial, personal), PersonalRowPlacement.Hidden);
        AssertGeometry(PersonalRowState.Resolve(partial, Personal(partial, "personal", 10)), PersonalRowPlacement.Below);
        AssertGeometry(PersonalRowState.Resolve(partial, Personal(partial, "score-0", 1)), PersonalRowPlacement.OnPage);

        var empty = Page(0, 1, new MapContext(new string('b', 40), "ExpertPlus", "Standard"));
        AssertGeometry(PersonalRowState.Resolve(null, null), PersonalRowPlacement.Hidden);
        AssertGeometry(PersonalRowState.Resolve(empty, personal), PersonalRowPlacement.Hidden);
        AssertGeometry(PersonalRowState.Resolve(empty, Personal(empty, "personal", null)), PersonalRowPlacement.Below);
    }

    private static void AssertGeometry(PersonalRowState state, PersonalRowPlacement expected)
    {
        Assert.That(state.Placement, Is.EqualTo(expected));
        var above = state.Placement == PersonalRowPlacement.Above;
        var rowsTop = BoardStyle.RowsTop(above);
        var rowsEnd = rowsTop + BoardStyle.RowCount * BoardStyle.RowHeight;
        var youTop = BoardStyle.YouTop(above);
        var youEnd = youTop + BoardStyle.YouHeight;
        const float tolerance = .001f;

        Assert.Multiple(() =>
        {
            Assert.That(BoardStyle.ScopeButtonHeight, Is.EqualTo(6.25f).Within(tolerance));
            Assert.That(BoardStyle.ProfileHeight, Is.EqualTo(2 * BoardStyle.ScopeButtonHeight + BoardStyle.Gap).Within(tolerance));
            Assert.That(BoardStyle.MapRatingHeight, Is.EqualTo(6.25f).Within(tolerance));
            Assert.That(BoardStyle.InformationHeight, Is.EqualTo(3 * BoardStyle.ScopeButtonHeight + 2 * BoardStyle.Gap).Within(tolerance));
            Assert.That(BoardStyle.DefaultWidth, Is.EqualTo(86f));
            Assert.That(BoardStyle.RowCount, Is.EqualTo(10));
            Assert.That(BoardStyle.RowHeight, Is.EqualTo(4.85f));
            Assert.That(BoardStyle.YouHeight, Is.EqualTo(5.05f));
            Assert.That(rowsTop, Is.EqualTo(above ? 31.05f : 25.65f).Within(tolerance));
            Assert.That(youTop, Is.EqualTo(above ? 25.65f : 74.5f).Within(tolerance));
            Assert.That(above ? rowsTop - youEnd : youTop - rowsEnd, Is.EqualTo(BoardStyle.Gap).Within(tolerance));
            Assert.That(BoardStyle.NavigationTop - Math.Max(rowsEnd, youEnd), Is.EqualTo(BoardStyle.Gap).Within(tolerance));
            Assert.That(BoardStyle.NavigationTop, Is.EqualTo(79.9f).Within(tolerance));
            Assert.That(BoardStyle.FooterTop, Is.EqualTo(84.75f).Within(tolerance));
            Assert.That(BoardStyle.ContentHeight, Is.EqualTo(89.35f).Within(tolerance));
            Assert.That(state.Separate, Is.EqualTo(expected is PersonalRowPlacement.Above or PersonalRowPlacement.Below));
        });
    }
}
