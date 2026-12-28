using BoardX.Core;
using System.Net;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class RatingMetadataCacheTests
{
    private static readonly MapContext Map = new(new string('a', 40), "ExpertPlus", "Standard");
    private static RatingMapMetadata Entry(RatingMapKey key, MapRanking ranking, bool intermediate = false) =>
        new(key, ranking, ranking.ToString(), ranking == MapRanking.Ranked ? 8 : null, intermediate, default, GlobalTotal: 123);

    [TestCase("active-realm", 1)]
    [TestCase("realm-2", 1)]
    [TestCase("active-realm", 2)]
    public async Task Ppv3SkipsPreviousOrInconsistentCacheEntries(string context, int realm)
    {
        var path = Path.GetTempFileName();
        try
        {
            var key = RatingMapKey.For(RatingProvider.ScoreSaber, Map);
            var stale = Entry(key with { Context = context }, MapRanking.Ranked) with
                { ScoreSaberRealmId = realm, ConfirmedAt = DateTimeOffset.UtcNow };
            File.WriteAllText(path, new JArray(JObject.FromObject(stale)).ToString());
            var seen = new List<RatingMapMetadata>();
            var cache = new RatingMetadataCache((k, _) => Task.FromResult<RatingMapMetadata?>(
                Entry(k, MapRanking.Ranked) with { ScoreSaberRealmId = 2, Difficulty = 9 }), path);
            var result = await cache.ResolveAsync(key, false, seen.Add, default);
            await cache.FlushAsync();
            Assert.That(result?.Difficulty, Is.EqualTo(9));
            Assert.That(seen.Any(item => item.Difficulty == stale.Difficulty), Is.False);
        }
        finally { File.Delete(path); }
    }

    [TestCase(true, "b0000000-0000-0000-0000-000000000001", "True")]
    [TestCase(true, "b0000000-0000-0000-0000-000000000002", "Standard")]
    [TestCase(true, "b0000000-0000-0000-0000-000000000003", "Tech")]
    [TestCase(true, "b0000000-0000-0000-0000-000000000099", null)]
    [TestCase(false, "b0000000-0000-0000-0000-000000000003", null)]
    public async Task AccSaberMetadataMatchesExactCharacteristicAndUsesComplexity(bool ranked, string categoryId, string? category)
    {
        var body = new JObject
        {
            ["songHash"] = Map.Hash,
            ["difficulties"] = new JArray(new JObject
            {
                ["difficulty"] = "EXPERT_PLUS", ["characteristic"] = "Lawless",
                ["rankedAt"] = "2026-11-07T21:00:08.117347Z", ["complexity"] = 12
            }, new JObject
            {
                ["difficulty"] = "EXPERT_PLUS", ["characteristic"] = "Standard",
                ["rankedAt"] = ranked ? new JValue("2026-11-07T21:00:08.117347Z") : JValue.CreateNull(), ["complexity"] = 10.9,
                ["categoryId"] = categoryId,
                ["statistics"] = new JObject { ["totalScores"] = 504 }
            })
        };
        using var client = new HttpClient(new Handler(_ => body.ToString()));
        using var transport = new LeaderboardHttpTransport(client);
        var provider = new RestRatingMetadataProvider(transport);
        var key = RatingMapKey.For(RatingProvider.AccSaberReloaded, Map);
        var metadata = await provider.LoadAsync(key, CancellationToken.None);
        Assert.That(metadata!.Ranking, Is.EqualTo(ranked ? MapRanking.Ranked : MapRanking.Unranked));
        Assert.That(metadata.Difficulty, Is.EqualTo(10.9));
        Assert.That(metadata.AccSaberCategory, Is.EqualTo(category));
        Assert.That(metadata.GlobalTotal, Is.EqualTo(ranked ? (int?)504 : null));

        body["songHash"] = new string('b', 40);
        Assert.That(await provider.LoadAsync(key, CancellationToken.None), Is.Null);
    }

    [TestCase(MapRanking.Ranked, false, 168)]
    [TestCase(MapRanking.Unranked, false, 24)]
    [TestCase(MapRanking.Unavailable, false, 24)]
    [TestCase(MapRanking.Ranked, true, 1)]
    public void PersistentCacheUsesSeparateTtlsAndRetainsStaleOnFailure(MapRanking ranking, bool intermediate, int hours) =>
        CoreTests.OwnerThread.Run(async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(directory, "metadata.json");
                var now = DateTimeOffset.UtcNow;
                var key = RatingMapKey.For(RatingProvider.BeatLeader, Map);
                var token = CancellationToken.None;
                var first = new RatingMetadataCache((key, _) => Task.FromResult<RatingMapMetadata?>(Entry(key, ranking, intermediate)), path, () => now);
                await first.ResolveAsync(key, false, _ => { }, token);
                Assert.That(first.GetGlobalTotal(key), Is.EqualTo(123));
                await first.FlushAsync();

                var calls = 0;
                var second = new RatingMetadataCache((key, _) =>
                {
                    if (++calls == 1) throw new ProviderException("Unavailable", 503);
                    return Task.FromResult<RatingMapMetadata?>(Entry(key, MapRanking.Ranked));
                }, path, () => now);

                now = now.AddHours(hours).AddSeconds(-1);
                var restored = await second.ResolveAsync(key, false, _ => { }, token);
                Assert.That(restored!.Ranking, Is.EqualTo(ranking));
                Assert.That(calls, Is.Zero);
                Assert.That(second.GetGlobalTotal(key), Is.Null);

                now = now.AddSeconds(1);
                var displayed = new List<RatingMapMetadata>();
                Assert.That(await second.ResolveAsync(key, false, displayed.Add, token), Is.Null);
                Assert.That(displayed.Single().ConfirmedAt, Is.EqualTo(restored.ConfirmedAt));
                Assert.That(calls, Is.EqualTo(1));

                var refreshed = await second.ResolveAsync(key, true, _ => { }, token);
                Assert.That(refreshed!.Ranking, Is.EqualTo(MapRanking.Ranked));
                Assert.That(refreshed.ConfirmedAt, Is.EqualTo(now));
                Assert.That(calls, Is.EqualTo(2));
                await second.FlushAsync();
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        });

    [Test]
    public void MetadataDoesNotBlockPrimaryOrOtherProvidersAndIsReusedAcrossQueries() => CoreTests.OwnerThread.Run(async () =>
    {
        var slow = new TaskCompletionSource<RatingMapMetadata?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<RatingMapKey>();
        var lookup = new List<RatingProvider>();
        var cache = new RatingMetadataCache((key, _) =>
        {
            calls.Add(key);
            return key.Provider == RatingProvider.ScoreSaber ? slow.Task
                : Task.FromResult<RatingMapMetadata?>(Entry(key, key.Provider == RatingProvider.BeatLeader ? MapRanking.Unranked : MapRanking.Ranked));
        });
        var session = new LeaderboardSession(new Primary(), metadata: cache, enricher: new SecondaryEnricher(new Secondary(lookup)));
        var first = session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (!lookup.Contains(RatingProvider.AccSaberReloaded)) await Task.Delay(10, deadline.Token);
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Ready));
        Assert.That(first.IsCompleted, Is.False);
        Assert.That(lookup, Is.EqualTo(new[] { RatingProvider.AccSaberReloaded }));

        var next = session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map, 2));
        slow.SetResult(Entry(RatingMapKey.For(RatingProvider.ScoreSaber, Map), MapRanking.Unavailable));
        await next;
        Assert.That(session.Enrichment!.Rows[0].OtherRating.Status, Is.EqualTo(SecondaryStatus.Unsupported));

        await session.ShowAsync(new LeaderboardQuery(RatingProvider.ScoreSaber, Map));
        Assert.That(session.Enrichment!.Rows[0].OtherRating.Status, Is.EqualTo(SecondaryStatus.Unranked));
        Assert.That(calls, Has.Count.EqualTo(3));
        Assert.That(lookup, Has.None.EqualTo(RatingProvider.BeatLeader));
        Assert.That(lookup, Has.None.EqualTo(RatingProvider.ScoreSaber));
        session.Hide();
        await session.DrainAsync();
    });

    [Test]
    public void RefreshRequeriesEvenFreshMetadataAndRestoresEnrichment() => CoreTests.OwnerThread.Run(async () =>
    {
        var ranked = false;
        var lookup = new List<RatingProvider>();
        var cache = new RatingMetadataCache((key, _) => Task.FromResult<RatingMapMetadata?>(
            Entry(key, ranked ? MapRanking.Ranked : MapRanking.Unranked)));
        var session = new LeaderboardSession(new Primary(), pointsColumns: PointsColumns.None, metadata: cache,
            enricher: new SecondaryEnricher(new Secondary(lookup)));
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, Map);
        await session.ShowAsync(query);
        Assert.That(session.Ratings, Has.Count.EqualTo(3));
        Assert.That(lookup, Is.Empty);
        await session.SetPointsColumnsAsync(PointsColumns.ScoreSaber);
        Assert.That(lookup, Is.Empty);
        ranked = true;
        await session.ShowAsync(query, refresh: true);
        Assert.That(lookup, Is.EqualTo(new[] { RatingProvider.ScoreSaber }));
        Assert.That(session.Enrichment!.Rows[0].OtherRating.Status, Is.EqualTo(SecondaryStatus.Available));
    });

    [Test]
    public void ExpiredNegativeIsDisplayedWhileRevalidatingAndCannotSuppressNewRankedResults() => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var ranked = new TaskCompletionSource<RatingMapMetadata?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup = new List<RatingProvider>();
        var revalidate = false;
        var cache = new RatingMetadataCache((key, _) =>
            revalidate && key.Provider == RatingProvider.ScoreSaber ? ranked.Task
                : Task.FromResult<RatingMapMetadata?>(Entry(key, MapRanking.Unranked)), now: () => now);
        var session = new LeaderboardSession(new Primary(), pointsColumns: PointsColumns.ScoreSaber, metadata: cache,
            enricher: new SecondaryEnricher(new Secondary(lookup)));
        await session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map));
        revalidate = true;
        now = now.AddHours(24);
        var next = session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map, 2));
        Assert.That(session.Ratings[RatingProvider.ScoreSaber].Ranking, Is.EqualTo(MapRanking.Unranked));
        Assert.That(lookup, Is.Empty);
        ranked.SetResult(Entry(RatingMapKey.For(RatingProvider.ScoreSaber, Map), MapRanking.Ranked));
        await next;
        Assert.That(session.Ratings[RatingProvider.ScoreSaber].Ranking, Is.EqualTo(MapRanking.Ranked));
        Assert.That(lookup, Is.EqualTo(new[] { RatingProvider.ScoreSaber }));
    });

    [Test]
    public void GlobalTopPageIsSharedAndOnlyMissingPlayersUsePersonalFallback() => CoreTests.OwnerThread.Run(async () =>
    {
        var top = JObject.Parse(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ss-page.json")));
        var score = ((JArray)top["data"]!)[0];
        var player = score["player"]!;
        player["id"] = "76561198000000001";
        ((JArray)top["data"]!).Replace(new JArray(score.DeepClone()));
        top["metadata"]!["page"] = 1;
        top["metadata"]!["itemsPerPage"] = 100;
        top["metadata"]!["totalItems"] = 1;
        top["metadata"]!["totalPages"] = 1;
        var personal = score.DeepClone();
        personal["player"]!["id"] = "76561198000000002";
        var requests = new List<Uri>();
        using var client = new HttpClient(new Handler(uri =>
        {
            requests.Add(uri);
            return uri.Query.Contains("limit=100") ? top.ToString() : personal.ToString();
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var cache = new RatingMetadataCache((key, _) => Task.FromResult<RatingMapMetadata?>(Entry(key, MapRanking.Ranked)));
        var session = new LeaderboardSession(new Primary(twoPlayers: true), pointsColumns: PointsColumns.ScoreSaber,
            metadata: cache, enricher: new SecondaryEnricher(new RestSecondaryProvider(transport, checkScoreSaberMetadata: false)));
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, Map);
        await session.ShowAsync(query);
        Assert.That(session.Enrichment!.Rows.Select(row => row.OtherRating.Status), Is.All.EqualTo(SecondaryStatus.Available));
        await session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map, 2));
        Assert.That(requests, Has.Count.EqualTo(2));
        Assert.That(requests[0].Query, Does.Contain("limit=100"));
        Assert.That(requests[1].AbsolutePath, Does.Contain("/players/76561198000000002/"));
    });

    [Test]
    public void AuthReadyRefreshesOnlyCurrentBeatLeaderMetadataWithoutReloadingScores() => CoreTests.OwnerThread.Run(async () =>
    {
        var publicLoads = new List<RatingProvider>();
        var provider = new Primary();
        var cache = new RatingMetadataCache((key, _) =>
        {
            publicLoads.Add(key.Provider);
            return Task.FromResult<RatingMapMetadata?>(Entry(key, MapRanking.Unranked));
        });
        var session = new LeaderboardSession(provider, metadata: cache);
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 2);
        var ready = false;
        var privateLoads = 0;
        var delayed = new TaskCompletionSource<RatingMapMetadata?>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.AuthenticatedRatings = (key, _, _) =>
        {
            if (!ready) return Task.FromResult<RatingMapMetadata?>(null);
            privateLoads++;
            return Task.FromResult<RatingMapMetadata?>(Entry(key, MapRanking.Unranked) with { Difficulty = 5.36, Authenticated = true });
        };
        await session.ShowAsync(query);
        await session.DrainAsync();
        var page = session.State.Page;
        Assert.That(session.Ratings[RatingProvider.BeatLeader].Difficulty, Is.Null);

        ready = true;
        await session.AuthenticationChangedAsync(true);
        await session.DrainAsync();
        Assert.That(session.State.Page, Is.SameAs(page));
        Assert.That(provider.Loads, Is.EqualTo(1));
        Assert.That(session.Ratings[RatingProvider.BeatLeader].Difficulty, Is.EqualTo(5.36));
        Assert.That(privateLoads, Is.EqualTo(1));
        Assert.That(publicLoads, Has.Count.EqualTo(3));

        session.AuthenticatedRatings = (_, _, _) => delayed.Task;
        await session.AuthenticationChangedAsync(true);
        session.Hide();
        delayed.SetResult(Entry(RatingMapKey.For(RatingProvider.BeatLeader, Map), MapRanking.Unranked)
            with { Difficulty = 8, Authenticated = true });
        await session.DrainAsync();
        Assert.That(session.Ratings, Is.Empty);
    });

    private sealed class Primary(bool twoPlayers = false) : ILeaderboardProvider
    {
        internal int Loads { get; private set; }

        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token)
        {
            Loads++;
            return Task.FromResult(new LeaderboardPage(query, Enumerable.Range(1, twoPlayers ? 2 : 1).Select(index => new ScoreRow(
                new PlayerIdentity(query.ProviderName, "7656119800000000" + index), "primary-" + index,
                "Player", index, 100, 0.95, 5, null, null)).ToArray(), 20, DateTimeOffset.UtcNow));
        }
    }

    private sealed class Handler(Func<Uri, string> resolve) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(resolve(request.RequestUri!)) });
    }

    private sealed class Secondary(List<RatingProvider> calls) : ISecondaryScoreProvider
    {
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token)
        {
            calls.Add(query.Provider);
            return Task.FromResult<SecondaryScore?>(new SecondaryScore(query,
                new PlayerIdentity(query.Provider.ToString(), query.PlayerId), "secondary", 100, 0.95, 5, null, null));
        }
    }
}
