using System.Net;
using BoardX.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class SecondaryTests
{
    private static MapContext Map(int n = 1) => new(n.ToString("x40"), "ExpertPlus", "Standard");
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", name));
    private static SecondaryQuery Query(RatingProvider provider) => new(provider, Map(), "76561198000000001");
    private static LeaderboardPage Page(int count = 10, int map = 1, bool duplicates = false)
    {
        var rows = Enumerable.Range(0, count).Select(i => new ScoreRow(
            new PlayerIdentity("BeatLeader", (76561198000000001L + (duplicates ? 0 : i)).ToString(), "steam"),
            "primary-" + i, "Same name", i + 1, 95000 - i, 0.95, 10 + i, "primary time", "NF")).ToList();
        return new LeaderboardPage(new LeaderboardQuery(RatingProvider.BeatLeader, Map(map)), rows, count, DateTimeOffset.UtcNow);
    }
    private static SecondaryScore Score(SecondaryQuery query, string? id = null, double? points = 123.45, string? platform = null) =>
        new(query, new PlayerIdentity(query.Provider.ToString(), id ?? query.PlayerId, platform), "secondary-id", 90000, 0.9, points, "secondary time", "");

    [Test]
    public void HidingPointsColumnRejectsLateResultsAndReusesPrimaryPage() => CoreTests.OwnerThread.Run(async () =>
    {
        var page = Page(count: 1);
        var primaryCalls = 0;
        var started = new TaskCompletionSource<SecondaryQuery>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<SecondaryScore?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken oldToken = default;
        var calls = new List<RatingProvider>();
        var enricher = new SecondaryEnricher(new Provider((query, token) =>
        {
            calls.Add(query.Provider);
            if (query.Provider == RatingProvider.ScoreSaber)
            {
                oldToken = token;
                started.SetResult(query);
                return late.Task;
            }
            return Task.FromResult<SecondaryScore?>(Score(query));
        }));
        var session = new LeaderboardSession(new Primary((_, _) =>
        {
            ++primaryCalls;
            return Task.FromResult(page);
        }), enricher: enricher);
        var original = session.ShowAsync(page.Query);
        var oldQuery = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await session.SetPointsColumnsAsync(PointsColumns.AccSaber);
        Assert.That(oldToken.IsCancellationRequested, Is.True);
        var updated = session.Enrichment;
        late.SetResult(Score(oldQuery));
        await original;
        await session.DrainAsync();

        Assert.That(primaryCalls, Is.EqualTo(1));
        Assert.That(session.State.Page, Is.SameAs(page));
        Assert.That(session.Enrichment, Is.SameAs(updated));
        Assert.That(updated!.Rows.Single().OtherRating.Status, Is.EqualTo(SecondaryStatus.Hidden));
        Assert.That(updated.Rows.Single().AccSaber.Status, Is.EqualTo(SecondaryStatus.Available));
        Assert.That(calls, Is.EqualTo(new[] { RatingProvider.ScoreSaber, RatingProvider.AccSaberReloaded }));
        Assert.That(enricher.CacheCount, Is.EqualTo(1));
    });

    [Test]
    public void AddingAccSaberKeepsCompletedScoreSaberCellsUntilRefresh() => CoreTests.OwnerThread.Run(async () =>
    {
        var page = Page(count: 2);
        var now = page.RetrievedAt;
        var primaryCalls = 0;
        var calls = new List<RatingProvider>();
        var enricher = new SecondaryEnricher(new Provider((query, _) =>
        {
            calls.Add(query.Provider);
            var missing = query.Provider == RatingProvider.ScoreSaber && query.PlayerId == page.Rows[1].Player.ProfileId;
            return Task.FromResult<SecondaryScore?>(missing ? null : Score(query));
        }), now: () => now);
        var session = new LeaderboardSession(new Primary((_, _) =>
        {
            ++primaryCalls;
            return Task.FromResult(page);
        }), now: () => now, enricher: enricher, pointsColumns: PointsColumns.None);

        await session.ShowAsync(page.Query);
        await session.SetPointsColumnsAsync(PointsColumns.ScoreSaber);
        var original = session.Enrichment!;
        Assert.That(original.Rows.Select(row => row.OtherRating.Status),
            Is.EqualTo(new[] { SecondaryStatus.Available, SecondaryStatus.NotFound }));

        now = now.AddMinutes(3);
        await session.SetPointsColumnsAsync(PointsColumns.ScoreSaber | PointsColumns.AccSaber);
        Assert.That(primaryCalls, Is.EqualTo(1));
        Assert.That(calls, Is.EqualTo(new[] { RatingProvider.ScoreSaber, RatingProvider.ScoreSaber,
            RatingProvider.AccSaberReloaded, RatingProvider.AccSaberReloaded }));
        Assert.That(session.Enrichment!.Rows.Select(row => row.OtherRating),
            Is.EqualTo(original.Rows.Select(row => row.OtherRating)));

        await session.ShowAsync(page.Query, refresh: true);
        Assert.That(primaryCalls, Is.EqualTo(2));
        Assert.That(calls.Count(provider => provider == RatingProvider.ScoreSaber), Is.EqualTo(4));
    });

    [TestCase(RatingProvider.BeatLeader, PointsColumns.None, null)]
    [TestCase(RatingProvider.BeatLeader, PointsColumns.BeatLeader, null)]
    [TestCase(RatingProvider.BeatLeader, PointsColumns.ScoreSaber, RatingProvider.ScoreSaber)]
    [TestCase(RatingProvider.BeatLeader, PointsColumns.AccSaber, RatingProvider.AccSaberReloaded)]
    [TestCase(RatingProvider.ScoreSaber, PointsColumns.ScoreSaber, null)]
    [TestCase(RatingProvider.ScoreSaber, PointsColumns.BeatLeader, RatingProvider.BeatLeader)]
    [TestCase(RatingProvider.ScoreSaber, PointsColumns.AccSaber, RatingProvider.AccSaberReloaded)]
    public async Task PointsSelectionQueriesOnlyTheRequestedSecondaryProvider(
        RatingProvider primary, PointsColumns columns, RatingProvider? expected)
    {
        var fixture = Page(count: 1);
        var page = new LeaderboardPage(new LeaderboardQuery(primary, fixture.Map), fixture.Rows.ToArray(), 1, fixture.RetrievedAt);
        var calls = new List<RatingProvider>();
        var enricher = new SecondaryEnricher(new Provider((query, _) =>
        {
            calls.Add(query.Provider);
            return Task.FromResult<SecondaryScore?>(Score(query));
        }));
        EnrichmentSnapshot? snapshot = null;
        await enricher.EnrichAsync(page, state => snapshot = state, false, CancellationToken.None, columns);
        if (!expected.HasValue)
        {
            Assert.That(calls, Is.Empty);
            Assert.That(snapshot, Is.Null);
            return;
        }

        Assert.That(calls, Is.EqualTo(new[] { expected.Value }));
        var row = snapshot!.Rows.Single();
        var accSaber = expected == RatingProvider.AccSaberReloaded;
        Assert.That((accSaber ? row.AccSaber : row.OtherRating).Status, Is.EqualTo(SecondaryStatus.Available));
        Assert.That((accSaber ? row.OtherRating : row.AccSaber).Status, Is.EqualTo(SecondaryStatus.Hidden));
        Assert.That(page.Rows[0].Pp, Is.EqualTo(fixture.Rows[0].Pp));
    }

    [Test]
    public void ActualApAndProvenanceArePreservedWithoutInferringPlayMatch()
    {
        var score = RestSecondaryProvider.Parse(Query(RatingProvider.AccSaberReloaded), Fixture("as-score.json"));
        Assert.Multiple(() =>
        {
            Assert.That(score.Points, Is.EqualTo(123.456));
            Assert.That(score.Accuracy, Is.EqualTo(0.95));
            Assert.That(score.Player.ProfileId, Is.EqualTo("76561198000000001"));
            Assert.That(score.Player.PlatformId, Is.Null);
            Assert.That(score.ScoreId, Is.EqualTo("00000000-0000-0000-0000-000000000003"));
            Assert.That(score.BeatLeaderScoreId, Is.EqualTo("20900001"));
            Assert.That(score.ScoreSaberScoreId, Is.EqualTo("86000001"));
            Assert.That(score.Query.Context, Is.EqualTo("active-score"));
            Assert.That(score.Timeset, Is.EqualTo("2026-01-01T10:00:00Z"));
        });
        var bl = RestSecondaryProvider.Parse(Query(RatingProvider.BeatLeader), Fixture("bl-score.json"));
        Assert.That(bl.Points, Is.Zero);
        var ss = RestSecondaryProvider.Parse(Query(RatingProvider.ScoreSaber), JObject.Parse(Fixture("ss-page.json"))["data"]![0]!.ToString());
        Assert.That(ss.Points, Is.EqualTo(597.374));
        Assert.That(ss.Player.Platform, Is.Null);
    }

    [Test]
    public void InvalidMapMetricsAndImpreciseIdsAreRejected()
    {
        var query = Query(RatingProvider.AccSaberReloaded);
        var json = Fixture("as-score.json");
        foreach (var bad in new[] { json.Replace("EXPERT_PLUS", "EXPERT"), json.Replace("Standard", "Lawless"),
            json.Replace("0.95", "1.01"), json.Replace("123.456", "-1"), json.Replace("76561198000000001,", "76561198000000001.0,") })
            Assert.Throws<JsonException>(() => RestSecondaryProvider.Parse(query, bad));
        Assert.Throws<ProviderException>(() => RestSecondaryProvider.Parse(query, json.Replace("\"active\":true", "\"active\":false")));
        Assert.Throws<ProviderException>(() => RestSecondaryProvider.Parse(query, json.Replace("\"partial\":false", "\"partial\":true")));
        Assert.Throws<ProviderException>(() => RestSecondaryProvider.Parse(Query(RatingProvider.BeatLeader), Fixture("bl-score.json").Replace("\"validForGeneral\":true", "\"validForGeneral\":false")));
    }

    [TestCase(RatingProvider.AccSaberReloaded)]
    [TestCase(RatingProvider.BeatLeader)]
    [TestCase(RatingProvider.ScoreSaber)]
    public async Task PersonalRequestsAreReadOnlyAndUseVerifiedMapAndIdRoutes(RatingProvider provider)
    {
        var query = Query(provider);
        using var client = new HttpClient(new Handler((request, _) =>
        {
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(request.Headers.Authorization, Is.Null);
            var url = request.RequestUri!.AbsoluteUri;
            string json;
            if (provider == RatingProvider.AccSaberReloaded)
            {
                Assert.That(url, Is.EqualTo($"https://api.accsaber.com/v1/users/{query.PlayerId}/scores/by-hash/{query.Map.Hash}?difficulty=EXPERT_PLUS&characteristic=Standard"));
                json = Fixture("as-score.json");
            }
            else if (provider == RatingProvider.BeatLeader)
            {
                Assert.That(url, Is.EqualTo($"https://api.beatleader.com/score/{query.PlayerId}/{query.Map.Hash}/ExpertPlus/Standard?leaderboardContext=General"));
                json = Fixture("bl-score.json");
            }
            else
            {
                if (url == $"https://scoresaber.com/api/v2/leaderboards/hash/{query.Map.Hash}/SoloStandard/9?realmId=2")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture("ss-info.json")) });
                Assert.That(url, Is.EqualTo($"https://scoresaber.com/api/v2/players/{query.PlayerId}/scores/hash/{query.Map.Hash}/SoloStandard/9?realmId=2"));
                json = JObject.Parse(Fixture("ss-page.json"))["data"]![0]!.ToString();
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }));
        using var transport = new LeaderboardHttpTransport(client);
        Assert.That((await new RestSecondaryProvider(transport).LoadAsync(query, CancellationToken.None))!.Query, Is.EqualTo(query));
    }

    [TestCase(404)]
    [TestCase(429)]
    [TestCase(500)]
    public async Task MissingAndFailedLookupAreDifferent(int status)
    {
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status))));
        using var transport = new LeaderboardHttpTransport(client);
        var provider = new RestSecondaryProvider(transport);
        if (status == 404) Assert.That(await provider.LoadAsync(Query(RatingProvider.AccSaberReloaded), CancellationToken.None), Is.Null);
        else Assert.ThrowsAsync<ProviderException>(async () => await provider.LoadAsync(Query(RatingProvider.AccSaberReloaded), CancellationToken.None));
    }

    [Test]
    public void PageIsNeverResortedOrRewrittenAndLookupsAreBounded() => CoreTests.OwnerThread.Run(async () =>
    {
        var calls = 0;
        var page = Page();
        var primaryRows = page.Rows.ToArray();
        var enricher = new SecondaryEnricher(new Provider((query, _) => { ++calls; return Task.FromResult<SecondaryScore?>(Score(query)); }));
        EnrichmentSnapshot? last = null;
        await enricher.EnrichAsync(page, snapshot => last = snapshot, false, CancellationToken.None);
        Assert.That(calls, Is.EqualTo(20));
        Assert.That(last!.Page, Is.SameAs(page));
        Assert.That(page.Rows, Is.EqualTo(primaryRows));
        Assert.That(page.Rows.Select(row => row.Rank), Is.EqualTo(Enumerable.Range(1, 10)));
        Assert.That(page.Rows[0].Accuracy, Is.EqualTo(0.95));
        Assert.That(page.Rows[0].Pp, Is.EqualTo(10));
        Assert.That(last.Rows.All(row => row.AccSaber.PlayMatch == PlayMatchStatus.Unknown && row.OtherRating.Status == SecondaryStatus.Available), Is.True);
        Assert.That(enricher.CacheCount, Is.EqualTo(20));
    });

    [Test]
    public void DuplicatePlayersAreDeduplicatedAndRefreshInvalidatesLookups() => CoreTests.OwnerThread.Run(async () =>
    {
        var calls = 0;
        var enricher = new SecondaryEnricher(new Provider((query, _) => { ++calls; return Task.FromResult<SecondaryScore?>(Score(query)); }));
        var page = Page(10, duplicates: true);
        await enricher.EnrichAsync(page, _ => { }, false, CancellationToken.None);
        Assert.That(calls, Is.EqualTo(2));
        EnrichmentSnapshot? last = null;
        var notifications = 0;
        await enricher.EnrichAsync(page, snapshot => { last = snapshot; ++notifications; }, false, CancellationToken.None);
        Assert.That(calls, Is.EqualTo(2));
        Assert.That(notifications, Is.EqualTo(2), "Cached cells should be published in one batch after the initial state.");
        Assert.That(last!.Rows.All(row => row.AccSaber.FromCache && row.OtherRating.FromCache), Is.True);
        await enricher.EnrichAsync(page, _ => { }, true, CancellationToken.None);
        Assert.That(calls, Is.EqualTo(4));
    });

    [Test]
    public void CanonicalIdMismatchAndPlatformConflictNeverPublishPointsAsMatched() => CoreTests.OwnerThread.Run(async () =>
    {
        var enricher = new SecondaryEnricher(new Provider((query, _) => Task.FromResult<SecondaryScore?>(
            query.Provider == RatingProvider.AccSaberReloaded ? Score(query, id: "linked-but-different") : Score(query, platform: "oculus"))));
        EnrichmentSnapshot? last = null;
        await enricher.EnrichAsync(Page(1), snapshot => last = snapshot, false, CancellationToken.None);
        Assert.That(last!.Rows[0].AccSaber.Status, Is.EqualTo(SecondaryStatus.IdentityMismatch));
        Assert.That(last.Rows[0].OtherRating.Status, Is.EqualTo(SecondaryStatus.IdentityMismatch));
        Assert.That(last.Rows[0].AccSaber.Score!.Player.ProfileId, Is.EqualTo("linked-but-different"));
    });

    [Test]
    public void NullMetricAndNoScoreAreDistinctFromZeroAndFromFailure() => CoreTests.OwnerThread.Run(async () =>
    {
        EnrichmentSnapshot? last = null;
        var enricher = new SecondaryEnricher(new Provider((query, _) => Task.FromResult<SecondaryScore?>(
            query.Provider == RatingProvider.AccSaberReloaded ? null : Score(query, points: null))));
        await enricher.EnrichAsync(Page(1), snapshot => last = snapshot, false, CancellationToken.None);
        Assert.That(last!.Rows[0].AccSaber.Status, Is.EqualTo(SecondaryStatus.NotFound));
        Assert.That(last.Rows[0].OtherRating.Status, Is.EqualTo(SecondaryStatus.UnknownMetric));
    });

    [Test]
    public void ProviderOutageDoesNotHideOtherResultsOrIssueTenRetries() => CoreTests.OwnerThread.Run(async () =>
    {
        var asCalls = 0;
        var enricher = new SecondaryEnricher(new Provider((query, _) =>
        {
            if (query.Provider == RatingProvider.AccSaberReloaded) { ++asCalls; throw new ProviderException("AS offline", 503); }
            return Task.FromResult<SecondaryScore?>(Score(query));
        }));
        EnrichmentSnapshot? last = null;
        await enricher.EnrichAsync(Page(), snapshot => last = snapshot, false, CancellationToken.None);
        Assert.That(asCalls, Is.EqualTo(1));
        Assert.That(last!.Rows.All(row => row.AccSaber.Status == SecondaryStatus.Error && row.OtherRating.Status == SecondaryStatus.Available), Is.True);
    });

    [Test]
    public void ProviderOutageStillAllowsValidCachedScoresForOtherPlayers() => CoreTests.OwnerThread.Run(async () =>
    {
        var fail = false;
        var enricher = new SecondaryEnricher(new Provider((query, _) =>
        {
            if (fail && query.Provider == RatingProvider.AccSaberReloaded) throw new ProviderException("AS offline", 503);
            return Task.FromResult<SecondaryScore?>(Score(query));
        }));
        await enricher.EnrichAsync(Page(1), _ => { }, false, CancellationToken.None);
        fail = true;
        var page = Page(2);
        var reversed = new LeaderboardPage(page.Query, page.Rows.Reverse().ToList(), page.Total, page.RetrievedAt);
        EnrichmentSnapshot? last = null;
        await enricher.EnrichAsync(reversed, snapshot => last = snapshot, false, CancellationToken.None);
        Assert.That(last!.Rows[0].AccSaber.Status, Is.EqualTo(SecondaryStatus.Error));
        Assert.That(last.Rows[1].AccSaber.Status, Is.EqualTo(SecondaryStatus.Available));
        Assert.That(last.Rows[1].AccSaber.FromCache, Is.True);
    });

    [Test]
    public void PrimaryIsPublishedBeforeSecondaryAndErrorsDoNotReplaceIt() => CoreTests.OwnerThread.Run(async () =>
    {
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var page = Page(1);
        var enricher = new SecondaryEnricher(new Provider(async (query, _) =>
        {
            entered.TrySetResult(); await release.Task;
            throw new ProviderException("offline", 500);
        }));
        var session = new LeaderboardSession(new Primary((_, _) => Task.FromResult(page)), enricher: enricher);
        var load = session.ShowAsync(page.Query);
        await entered.Task;
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Ready));
        Assert.That(session.State.Page, Is.SameAs(page));
        Assert.That(load.IsCompleted, Is.False);
        release.SetResult();
        await load;
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Ready));
        Assert.That(session.Enrichment!.Rows[0].AccSaber.Status, Is.EqualTo(SecondaryStatus.Error));
        session.Hide();
    });

    [Test]
    public void LateSecondaryCompletionCannotPublishOrPopulateCacheAfterMapChangeAndHide() => CoreTests.OwnerThread.Run(async () =>
    {
        var entered = new TaskCompletionSource<SecondaryQuery>();
        var late = new TaskCompletionSource<SecondaryScore?>();
        var enricher = new SecondaryEnricher(new Provider((query, _) => { entered.TrySetResult(query); return late.Task; }));
        var firstPage = Page(1);
        var nextPage = Page(0, map: 2);
        var session = new LeaderboardSession(new Primary((query, _) => Task.FromResult(query.Map.Equals(firstPage.Map) ? firstPage : nextPage)), enricher: enricher);
        var first = session.ShowAsync(firstPage.Query);
        var oldQuery = await entered.Task;
        await session.ShowAsync(nextPage.Query);
        session.Hide();
        var events = 0;
        session.EnrichmentChanged += _ => ++events;
        late.SetResult(Score(oldQuery));
        await first;
        await session.DrainAsync();
        Assert.That(events, Is.Zero);
        Assert.That(enricher.CacheCount, Is.Zero);
        Assert.That(session.State.Page, Is.SameAs(nextPage));
        Assert.That(session.PendingCount, Is.Zero);
    });

    [Test]
    public void TimeBudgetLeavesCompletedCellsAndMarksRemainingAsErrors() => CoreTests.OwnerThread.Run(async () =>
    {
        var enricher = new SecondaryEnricher(new Provider(async (query, token) =>
        {
            if (query.Provider == RatingProvider.AccSaberReloaded) await Task.Delay(Timeout.Infinite, token);
            return Score(query);
        }), budget: TimeSpan.FromMilliseconds(50));
        EnrichmentSnapshot? last = null;
        await enricher.EnrichAsync(Page(1), snapshot => last = snapshot, false, CancellationToken.None);
        Assert.That(last!.Rows[0].OtherRating.Status, Is.EqualTo(SecondaryStatus.Available));
        Assert.That(last.Rows[0].AccSaber.Status, Is.EqualTo(SecondaryStatus.Error));
        Assert.That(last.Rows[0].AccSaber.Reason, Does.Contain("budget"));
    });

    [Test]
    public void WrongSecondaryContextNeverReplacesPrimaryOrEntersCache() => CoreTests.OwnerThread.Run(async () =>
    {
        var page = Page(1);
        var enricher = new SecondaryEnricher(new Provider((query, _) => Task.FromResult<SecondaryScore?>(
            Score(new SecondaryQuery(query.Provider, Map(2), query.PlayerId)))));
        var session = new LeaderboardSession(new Primary((_, _) => Task.FromResult(page)), enricher: enricher);
        await session.ShowAsync(page.Query);
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Ready));
        Assert.That(session.State.Page, Is.SameAs(page));
        Assert.That(session.Enrichment!.Rows[0].OtherRating.Status, Is.EqualTo(SecondaryStatus.Error));
        Assert.That(enricher.CacheCount, Is.Zero);
        session.Hide();
    });

    [Test]
    public void CacheIsBoundedExpiresAndDoesNotCacheErrors() => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var calls = 0;
        var fail = false;
        var enricher = new SecondaryEnricher(new Provider((query, _) =>
        {
            ++calls;
            if (fail) throw new ProviderException("offline", 500);
            return Task.FromResult<SecondaryScore?>(Score(query));
        }), () => now);
        for (var map = 1; map <= 14; ++map) { now += TimeSpan.FromSeconds(1); await enricher.EnrichAsync(Page(map: map), _ => { }, false, CancellationToken.None); }
        Assert.That(enricher.CacheCount, Is.EqualTo(256));
        now += TimeSpan.FromMinutes(3);
        await enricher.EnrichAsync(Page(map: 14), _ => { }, false, CancellationToken.None);
        Assert.That(calls, Is.EqualTo(300));
        fail = true;
        await enricher.EnrichAsync(Page(1, map: 15), _ => { }, false, CancellationToken.None);
        fail = false;
        await enricher.EnrichAsync(Page(1, map: 15), _ => { }, false, CancellationToken.None);
        Assert.That(calls, Is.EqualTo(304));
        enricher.ClearCache();
        Assert.That(enricher.CacheCount, Is.Zero);
    });

    [Test, Explicit("Four public GET requests for one player; select LiveSecondaryProviders explicitly.")]
    public async Task LiveSecondaryProviders()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        var map = new MapContext("8f0291484cd2dc2673253cb0f0689166e89fa79d", "ExpertPlus", "Standard");
        var page = await new BeatLeaderProvider(transport).LoadAsync(new LeaderboardQuery(RatingProvider.BeatLeader, map), CancellationToken.None);
        var provider = new RestSecondaryProvider(transport);
        foreach (var source in new[] { RatingProvider.BeatLeader, RatingProvider.ScoreSaber, RatingProvider.AccSaberReloaded })
        {
            var query = new SecondaryQuery(source, map, page.Rows[0].Player.ProfileId);
            if (source == RatingProvider.ScoreSaber)
            {
                // This AS map is unranked on SS: the metadata check must suppress PP and the personal lookup.
                var error = Assert.ThrowsAsync<ProviderException>(async () => await provider.LoadAsync(query, CancellationToken.None));
                Assert.That(error!.Unranked, Is.True);
                continue;
            }
            var score = await provider.LoadAsync(query, CancellationToken.None);
            Assert.That(score, Is.Not.Null);
            Assert.That(score!.Query, Is.EqualTo(query));
            Assert.That(score.Points, Is.GreaterThanOrEqualTo(0));
            Assert.That(score.Player.ProfileId, Is.EqualTo(query.PlayerId));
        }
    }

    private sealed class Provider(Func<SecondaryQuery, CancellationToken, Task<SecondaryScore?>> load) : ISecondaryScoreProvider
    { public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) => load(query, token); }
    private sealed class Primary(Func<LeaderboardQuery, CancellationToken, Task<LeaderboardPage>> load) : ILeaderboardProvider
    { public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token) => load(query, token); }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token); }
}
