using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ReplayPageReturnTests
{
    private static readonly MapContext Map = new(new string('a', 40), "Expert", "Standard");

    [TestCase(RatingProvider.BeatLeader, LeaderboardScope.Global)]
    [TestCase(RatingProvider.ScoreSaber, LeaderboardScope.Global)]
    [TestCase(RatingProvider.BeatLeader, LeaderboardScope.Country)]
    [TestCase(RatingProvider.ScoreSaber, LeaderboardScope.Country)]
    [TestCase(RatingProvider.BeatLeader, LeaderboardScope.Following)]
    public void FirstReturnedSelectionUsesTheSavedPage(RatingProvider provider, LeaderboardScope scope)
    {
        var saved = new LeaderboardQuery(provider, Map, 5, scope, "US", "owner");
        var current = new LeaderboardQuery(provider, Map, 1, scope, "US", "owner");
        var pending = new ReplayPageReturn(saved);
        pending.ExitMenu();
        Assert.That(pending.Restore(current), Is.Null, "Table waits for the launch result");
        Assert.That(pending.Complete(true), Is.True);
        Assert.That(pending.Restore(current), Is.EqualTo(saved));
        var secondReplay = new ReplayPageReturn(pending.Restore(current)!);
        secondReplay.ExitMenu();
        Assert.That(secondReplay.Complete(true), Is.True);
        Assert.That(secondReplay.Restore(current), Is.EqualTo(saved));
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public void UnsupportedFailedOrCancelledLaunchDoesNotRestore(bool launched, bool leftMenu)
    {
        var saved = new LeaderboardQuery(RatingProvider.ScoreSaber, Map, 3);
        var pending = new ReplayPageReturn(saved);
        if (leftMenu) pending.ExitMenu();
        Assert.That(pending.Complete(launched), Is.False);
        Assert.That(pending.Restore(saved), Is.Null);
    }

    [Test]
    public void RejectsIncompatibleMapProviderScopeCountryOrOwner()
    {
        var saved = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 5, LeaderboardScope.Country, "US", "owner");
        var pending = new ReplayPageReturn(saved);
        pending.ExitMenu();
        pending.Complete(true);

        var candidates = new[]
        {
            new LeaderboardQuery(saved.Provider, new MapContext(new string('b', 40), "Expert", "Standard"), 1, saved.Selection, "US", "owner"),
            new LeaderboardQuery(saved.Provider, new MapContext(Map.Hash, "Hard", "Standard"), 1, saved.Selection, "US", "owner"),
            new LeaderboardQuery(saved.Provider, new MapContext(Map.Hash, "Expert", "OneSaber"), 1, saved.Selection, "US", "owner"),
            new LeaderboardQuery(RatingProvider.ScoreSaber, Map, 1, saved.Selection, "US", "owner"),
            new LeaderboardQuery(saved.Provider, Map, 1, LeaderboardScope.Following, playerId: "owner"),
            new LeaderboardQuery(saved.Provider, Map, 1, saved.Selection, "GB", "owner"),
            new LeaderboardQuery(saved.Provider, Map, 1, saved.Selection, "US", "other")
        };

        foreach (var candidate in candidates) Assert.That(pending.Restore(candidate), Is.Null);
    }

    [Test]
    public void RestoresProfileHistoryOnceWithItsOwnChartAndOriginalListPages()
    {
        var board = new LeaderboardQuery(RatingProvider.ScoreSaber, Map, 5, LeaderboardScope.Country, "RU", "owner");
        var song = new ProfileChart("42", new MapContext(new string('b', 40), "Hard", "Standard"), "Song", "Artist");
        var pages = new[] { 2, 6, 4, 0 };
        var filters = new ProfileListOptions(ProfileSort.Stars, true, "Song", 3, 6.5m);
        var historyOrder = new ProfileListOptions(ProfileSort.PP);
        var pending = new ReplayPageReturn(board, new ProfileReplayState(board, "owner", true,
            ProfileList.Ranked, pages, song, 3, filters, historyOrder));
        Array.Clear(pages, 0, pages.Length);
        pending.ExitMenu();
        Assert.That(pending.TakeProfile(board, "owner"), Is.Null);
        pending.Complete(true);
        Assert.That(pending.Restore(board.WithPage(1)), Is.EqualTo(board));
        var restored = pending.TakeProfile(board.WithPage(4), "owner")!;
        Assert.That(restored.Tab, Is.EqualTo(ProfileList.Ranked));
        Assert.That(restored.Global, Is.True);
        Assert.That(restored.History, Is.EqualTo(song));
        Assert.That(restored.HistoryPage, Is.EqualTo(3));
        Assert.That(restored.Filters, Is.EqualTo(filters));
        Assert.That(restored.HistoryOrder, Is.EqualTo(historyOrder));
        restored.CopyPagesTo(pages);
        Assert.That(pages, Is.EqualTo(new[] { 2, 6, 4, 0 }));
        Assert.That(pending.TakeProfile(board, "owner"), Is.Null);
    }

    [Test]
    public void CurrentHistoryRequiresConfirmedLaunchSameAccountAndContextEvenOnGlobal()
    {
        var board = new LeaderboardQuery(RatingProvider.BeatLeader, Map);
        var chart = new ProfileChart("42", Map, "Song", "Artist");
        var state = new ProfileReplayState(board, "owner", false, ProfileList.Current, new int[4], chart, 1);
        ReplayPageReturn Return(bool launched = true)
        {
            var pending = new ReplayPageReturn(board, state);
            pending.ExitMenu();
            pending.Complete(launched);
            return pending;
        }

        Assert.That(Return(false).TakeProfile(board, "owner"), Is.Null);
        var changed = Return();
        Assert.That(changed.TakeProfile(board, "other"), Is.Null);
        Assert.That(changed.TakeProfile(board, "owner"), Is.Null);
        var mode = new MapContext(Map.Hash, Map.Difficulty, Map.Mode, new RankingModes("fs", 2));
        Assert.That(Return().TakeProfile(new LeaderboardQuery(board.Provider, mode), "owner"), Is.Null);
        Assert.That(Return().TakeProfile(board, "owner"), Is.SameAs(state));
    }

    [TestCase(2, 0, 0)]
    [TestCase(2, 5, 0)]
    [TestCase(2, 10, 1)]
    [TestCase(2, 11, 2)]
    [TestCase(2, 23, 2)]
    public void HistoryPageIsZeroBasedAndClampedToAvailableAttempts(int index, int count, int expected) =>
        Assert.That(ProfileReplayState.ClampHistoryPage(index, count), Is.EqualTo(expected));

    [TestCase(5, 8, 5)]
    [TestCase(5, 3, 3)]
    [TestCase(5, 0, 1)]
    public void ClampsOnlyWhenTheNewTotalsRequireIt(int previous, int total, int expected) =>
        Assert.That(ReplayPageReturn.ClampPage(previous, total), Is.EqualTo(expected));

    [Test]
    public void SessionReceivesRestoredQueryAsItsFirstLoad() => CoreTests.OwnerThread.Run(async () =>
    {
        var provider = new RecordingProvider();
        var session = new LeaderboardSession(provider);
        var selection = new LeaderboardQuery(RatingProvider.ScoreSaber, Map);
        var replay = new ReplayPageReturn(new LeaderboardQuery(selection.Provider, Map, 4));
        replay.ExitMenu();
        replay.Complete(true);
        await session.ShowAsync(replay.Restore(selection));
        Assert.That(provider.Queries.Select(query => query.PageNumber), Is.EqualTo(new[] { 4 }));
    });

    private sealed class RecordingProvider : ILeaderboardProvider
    {
        internal readonly List<LeaderboardQuery> Queries = new();
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token)
        {
            Queries.Add(query);
            return Task.FromResult(new LeaderboardPage(query, Array.Empty<ScoreRow>(), 50, DateTimeOffset.UtcNow));
        }
    }
}
