using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class SnapshotComparatorTests
{
    private static readonly MapContext Map = new(new string('b', 40), "Expert", "Standard");

    [Test]
    public void ComparesCommonRangeAndCountsIndependentChanges()
    {
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, Map);
        var original = new ShadowSnapshot(query, 2, 4, 15, new[]
        {
            new SnapshotRow("c", "old-c", 2), new SnapshotRow("b", "b", 3), new SnapshotRow("e", "e", 4)
        }, DateTimeOffset.UtcNow);
        var board = new LeaderboardPage(query, new[]{ Row("a", "a", 1), Row("b", "b", 2), Row("c", "c", 3), Row("d", "d", 4) },
            4, DateTimeOffset.UtcNow);
        var metrics = SnapshotComparator.Compare(original, board)!;
        Assert.That(metrics.Matched, Is.EqualTo(2));
        Assert.That(metrics.ScoreChanges, Is.EqualTo(1));
        Assert.That(metrics.PositionChanges, Is.EqualTo(2));
        Assert.That(metrics.SameScorePositionChanges, Is.EqualTo(1));
        Assert.That(metrics.OnlyOriginal, Is.EqualTo(1));
        Assert.That(metrics.OnlyBoard, Is.EqualTo(1));
        Assert.That(metrics.TotalDelta, Is.EqualTo(11));
        Assert.That(metrics.Overlap, Is.EqualTo(50));
        Assert.That(Newtonsoft.Json.JsonConvert.SerializeObject(metrics), Does.Not.Contain("old-c"));
        var country = new LeaderboardQuery(query.Provider, Map, 1, LeaderboardScope.Country, "US");
        Assert.That(SnapshotComparator.Compare(original with { Query = country }, board), Is.Null);
        Assert.That(SnapshotComparator.Compare(original with { Rows = original.Rows.Take(2).ToArray() }, board), Is.Null);
    }

    [Test]
    public void MissingScoreIdsDoNotCountAsChangesOrMatches()
    {
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, Map);
        var snapshot = new ShadowSnapshot(query, 1, 1, null, new[] { new SnapshotRow("a", null, 1) }, DateTimeOffset.UtcNow);
        var board = new LeaderboardPage(query, new[] { Row("a", "id", 1) }, 1, DateTimeOffset.UtcNow);
        var result = SnapshotComparator.Compare(snapshot, board)!;
        Assert.That(result.ScoreChanges, Is.Zero);
        Assert.That(result.Unchanged, Is.Zero);
        Assert.That(result.MissingScoreIds, Is.EqualTo(1));
    }

    private static ScoreRow Row(string player, string id, int rank) =>
        new(new PlayerIdentity("ScoreSaber", player), id, "Player", rank, 100, .95, 10, null, null);
}
