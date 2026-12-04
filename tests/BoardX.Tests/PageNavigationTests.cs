using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class PageNavigationTests
{
    private static LeaderboardQuery Query(int page) => new(RatingProvider.BeatLeader,
        new MapContext(new string('a', 40), "ExpertPlus", "Standard"), page);

    [TestCase(1, 5, null, null, 2, 5)]
    [TestCase(5, 5, 1, 4, null, null)]
    [TestCase(7, 3, 1, 3, null, 3)]
    [TestCase(1, 0, null, null, null, null)]
    public void UsesServerPageCount(int current, int total, int? first, int? previous, int? next, int? last)
    {
        var query = Query(current);
        var response = new LeaderboardPage(query, Array.Empty<ScoreRow>(), total * query.PageSize, DateTimeOffset.UtcNow);
        var navigation = new PageNavigation(query, response);
        Assert.That(navigation.TotalPages, Is.EqualTo(total));
        Assert.That(navigation.First, Is.EqualTo(first));
        Assert.That(navigation.Previous, Is.EqualTo(previous));
        Assert.That(navigation.Next, Is.EqualTo(next));
        Assert.That(navigation.Last, Is.EqualTo(last));
    }

    [Test]
    public void PreviousResponseCannotEnableForwardNavigation()
    {
        var response = new LeaderboardPage(Query(1), Array.Empty<ScoreRow>(), 100, DateTimeOffset.UtcNow);
        var navigation = new PageNavigation(Query(2), response);
        Assert.That(navigation.TotalPages, Is.Null);
        Assert.That(navigation.Next, Is.Null);
        Assert.That(navigation.Last, Is.Null);
        Assert.That(navigation.Previous, Is.EqualTo(1));
        Assert.That(new PageNavigation(null, response).First, Is.Null);
    }
}
