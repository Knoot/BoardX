using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ScopeTests
{
    private static readonly MapContext Map = new(new string('a', 40), "Expert", "Standard");

    [Test]
    public async Task BlockCacheSeparatesCountryFollowingAndOwner()
    {
        var blocks = new LeaderboardBlockCache();
        var provider = new EmptyProvider();
        var token = CancellationToken.None;
        LeaderboardQuery Query(LeaderboardScope scope, string? country = null, string? owner = null, int page = 1) =>
            new(RatingProvider.BeatLeader, Map, page, scope, country, owner);
        foreach (var query in new[]
        {
            Query(LeaderboardScope.Global), Query(LeaderboardScope.Country, "US", "1"),
            Query(LeaderboardScope.Country, "CA", "1"), Query(LeaderboardScope.Following, owner: "1"),
            Query(LeaderboardScope.Following, owner: "2"), Query(LeaderboardScope.Country, "US", "1", page: 2)
        })
            await blocks.LoadVisualAsync(query, provider, token);
        Assert.That(provider.Queries, Has.Count.EqualTo(5));
        Assert.That(provider.Queries.All(query => query.PageSize == 100), Is.True);
    }

    [Test]
    public async Task RepeatedScopedBlocksRemainBounded()
    {
        var blocks = new LeaderboardBlockCache();
        var provider = new EmptyProvider();
        for (var i = 1; i <= 160; i++)
        {
            var query = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 1, LeaderboardScope.Following, playerId: i.ToString());
            await blocks.LoadVisualAsync(query, provider, CancellationToken.None);
            Assert.That(blocks.Count, Is.LessThanOrEqualTo(16));
        }
        Assert.That(provider.Queries, Has.Count.EqualTo(160));
    }

    [Test]
    public void ScoreSaberCountryUsesFilterPositionAndRejectsOtherCountries()
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ss-page.json");
        var payload = JObject.Parse(File.ReadAllText(path));
        foreach (var row in payload["data"]!) row["player"]!["country"] = "US";
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, Map, 1, LeaderboardScope.Country, "US", "1");
        var page = ScoreSaberProvider.Parse(query, payload.ToString());
        Assert.That(page.Rows.Select(row => row.Rank), Is.EqualTo(Enumerable.Range(1, page.Rows.Count)));
        payload["data"]![0]!["player"]!["country"] = "CA";
        Assert.Throws<Newtonsoft.Json.JsonException>(() => ScoreSaberProvider.Parse(query, payload.ToString()));
    }

    private sealed class EmptyProvider : ILeaderboardProvider
    {
        internal List<LeaderboardQuery> Queries { get; } = new();
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token)
        {
            Queries.Add(query);
            return Task.FromResult(new LeaderboardPage(query, Array.Empty<ScoreRow>(), 0, DateTimeOffset.UtcNow));
        }
    }
}
