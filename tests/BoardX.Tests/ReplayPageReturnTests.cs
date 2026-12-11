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
