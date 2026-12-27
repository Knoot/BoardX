using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using BoardX.Core;
using Newtonsoft.Json;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class CoreTests
{
    private static MapContext Map(int n = 1) => new(n.ToString("x40"), "ExpertPlus", "Standard");
    private static string Fixture(string name = "bl-page.json") => File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", name));
    private static LeaderboardQuery Query(MapContext map) => new(RatingProvider.BeatLeader, map);
    private static LeaderboardPage Page(MapContext map, DateTimeOffset? time = null) => Page(Query(map), time);
    private static LeaderboardPage Page(LeaderboardQuery query, DateTimeOffset? time = null) => new(query, new List<ScoreRow>(), 0, time ?? DateTimeOffset.UtcNow);

    [TestCase("Auto", true, true, "BL")]
    [TestCase("Auto", true, false, "BL")]
    [TestCase("Auto", false, true, "SS")]
    [TestCase("Auto", false, false, "BL")]
    [TestCase("BL", false, true, "BL")]
    [TestCase("SS", true, false, "SS")]
    [TestCase("invalid", false, false, "BL")]
    public void PrimaryChoiceFollowsSpec(string configured, bool bl, bool ss, string expected) =>
        Assert.That(PrimarySelection.Resolve(configured, bl, ss), Is.EqualTo(expected));

    [Test]
    public void FixturePreservesOrderMetricsAndIntegerIds()
    {
        var page = BeatLeaderProvider.Parse(Query(Map()), Fixture());
        Assert.Multiple(() =>
        {
            Assert.That(page.Rows.Select(r => r.Rank), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(page.Rows[1].Player.ProfileId, Is.EqualTo("76561198000000001"));
            Assert.That(page.Rows[0].Accuracy, Is.EqualTo(0.973211));
            Assert.That(page.Rows[0].Pp, Is.EqualTo(698.00934));
            Assert.That(page.Rows[1].Pp, Is.Null);
            Assert.That(page.Rows[0].ModifiedScore, Is.EqualTo(2215218));
            Assert.That(page.Rows[0].ScoreId, Is.EqualTo("20900001"));
            Assert.That(page.Map, Is.EqualTo(Map()));
            Assert.That(page.Provider, Is.EqualTo("BeatLeader"));
        });
    }

    [Test]
    public void EmptyIsDistinctFromMalformed()
    {
        Assert.That(BeatLeaderProvider.Parse(Query(Map()), Fixture("bl-empty.json")).Rows, Is.Empty);
        Assert.Throws<JsonException>(() => BeatLeaderProvider.Parse(Query(Map()), "{}"));
        Assert.Throws<JsonException>(() => BeatLeaderProvider.Parse(Query(Map()), Fixture().Replace("\"page\": 1", "\"page\": 2")));
        Assert.Throws<JsonException>(() => BeatLeaderProvider.Parse(Query(Map()), Fixture().Replace("0.973211", "1.5")));
    }

    [Test]
    public void IdentityUsesExactIdsAndNamespaceRatherThanNamesOrLinks()
    {
        var resolver = new PlayerIdentityResolver();
        var first = new PlayerIdentity("BeatLeader", "76561198000000001", "steam");
        Assert.That(resolver.Match(first, new PlayerIdentity("ScoreSaber", first.ProfileId, "steam")).Status, Is.EqualTo(IdentityMatch.ExactMatch));
        Assert.That(resolver.Match(first, new PlayerIdentity("AccSaberReloaded", "76561198000000002")).Status, Is.EqualTo(IdentityMatch.NotMatched));
        Assert.That(resolver.Match(first, new PlayerIdentity("ScoreSaber", first.ProfileId, "oculus")).Status, Is.EqualTo(IdentityMatch.Ambiguous));
        Assert.That(resolver.Match(first, null).Status, Is.EqualTo(IdentityMatch.Unknown));
        Assert.That(resolver.Match(first, new PlayerIdentity("ScoreSaber", "0" + first.ProfileId)).Status, Is.EqualTo(IdentityMatch.NotMatched));
        // Two fixture rows share a name but remain separate accounts and score records.
        var rows = BeatLeaderProvider.Parse(Query(Map()), Fixture()).Rows;
        Assert.That(resolver.Match(rows[0].Player, rows[1].Player).Status, Is.EqualTo(IdentityMatch.NotMatched));
    }

    [Test]
    public void MapKeysKeepModeAndDifficultySeparate()
    {
        Assert.That(Map(), Is.Not.EqualTo(new MapContext(Map().Hash, "Expert", "Standard")));
        Assert.That(Map(), Is.Not.EqualTo(new MapContext(Map().Hash, "ExpertPlus", "Lawless")));
        Assert.Throws<ArgumentException>(() => new MapContext(Map().Hash + " WIP", "ExpertPlus", "Standard"));
    }

    [TestCase(404)]
    [TestCase(429)]
    [TestCase(500)]
    public async Task HttpFailuresAreNotEmptyPages(int status)
    {
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status))));
        using var transport = new LeaderboardHttpTransport(client);
        var provider = new BeatLeaderProvider(transport);
        var error = Assert.ThrowsAsync<ProviderException>(async () => await provider.LoadAsync(Query(Map()), CancellationToken.None));
        Assert.That(error!.StatusCode, Is.EqualTo(status));
        await Task.CompletedTask;
    }

    [Test]
    public async Task RateLimitRespectsRetryAfterWithoutAutomaticRetries()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) =>
        {
            ++calls;
            var response = new HttpResponseMessage((HttpStatusCode)429);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
            return Task.FromResult(response);
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var provider = new BeatLeaderProvider(transport);
        Assert.ThrowsAsync<ProviderException>(async () => await provider.LoadAsync(Query(Map()), CancellationToken.None));
        Assert.ThrowsAsync<ProviderException>(async () => await provider.LoadAsync(Query(Map()), CancellationToken.None));
        Assert.That(calls, Is.EqualTo(1));
        await Task.CompletedTask;
    }

    [Test]
    public async Task MockTransportConfirmsRouteAndRequiresNoRatingDlls()
    {
        using var client = new HttpClient(new Handler((request, _) =>
        {
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(request.RequestUri!.AbsoluteUri, Does.EndWith("/ExpertPlus/Standard/general/global/page?player=&page=1&count=10"));
            Assert.That(request.Headers.Authorization, Is.Null);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture()) });
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var provider = new BeatLeaderProvider(transport);
        Assert.That((await provider.LoadAsync(Query(Map()), CancellationToken.None)).Rows, Has.Count.EqualTo(2));
        Assert.That(AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name), Does.Not.Contain("BeatLeader"));
    }

    [Test]
    public async Task CancellationReleasesTheSingleRequestSlot()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var active = 0;
        var maxActive = 0;
        using var client = new HttpClient(new Handler(async (_, token) =>
        {
            var count = Interlocked.Increment(ref active);
            maxActive = Math.Max(maxActive, count);
            try
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    entered.SetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture("bl-empty.json")) };
            }
            finally { Interlocked.Decrement(ref active); }
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var provider = new BeatLeaderProvider(transport);
        using var cancellation = new CancellationTokenSource();
        var first = provider.LoadAsync(Query(Map()), cancellation.Token);
        await entered.Task;
        var second = provider.LoadAsync(Query(Map(2)), CancellationToken.None);
        Assert.That(calls, Is.EqualTo(1));
        cancellation.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await first);
        Assert.That((await second).Map, Is.EqualTo(Map(2)));
        Assert.That(maxActive, Is.EqualTo(1));
        Assert.That(active, Is.Zero);
    }

    [Test]
    public async Task OversizedResponseIsRejected()
    {
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(new string(' ', 2 * 1024 * 1024 + 1)) })));
        using var transport = new LeaderboardHttpTransport(client);
        var provider = new BeatLeaderProvider(transport);
        Assert.ThrowsAsync<ProviderException>(async () => await provider.LoadAsync(Query(Map()), CancellationToken.None));
        await Task.CompletedTask;
    }

    [Test]
    public void FloatingPointIdsAreRejectedInsteadOfRounded()
    {
        var json = Fixture().Replace("76561198000000001,", "76561198000000001.0,");
        Assert.Throws<JsonException>(() => BeatLeaderProvider.Parse(Query(Map()), json));
    }

    [Test]
    public void SameAccountDoesNotCollapseDifferentScores()
    {
        var json = Fixture().Replace("76561198000000001", "76561198000000011");
        var rows = BeatLeaderProvider.Parse(Query(Map()), json).Rows;
        Assert.That(new PlayerIdentityResolver().Match(rows[0].Player, rows[1].Player).Status, Is.EqualTo(IdentityMatch.ExactMatch));
        Assert.That(rows[0].ScoreId, Is.Not.EqualTo(rows[1].ScoreId));
        Assert.That(rows[0].Accuracy, Is.Not.EqualTo(rows[1].Accuracy));
    }

    [Test]
    public void DuplicateSelectionReusesTaskAndCacheOnReopen() => OwnerThread.Run(async () =>
    {
        var calls = 0;
        var session = new LeaderboardSession(new Provider((map, _) => { ++calls; return Task.FromResult(Page(map)); }));
        var load = session.ShowAsync(Query(Map()));
        Assert.That(session.ShowAsync(Query(Map())), Is.SameAs(load));
        await load;
        session.Hide();
        await session.ShowAsync(Query(Map()));
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(session.State.FromCache, Is.True);
        session.Hide();
    });

    [Test]
    public void StaleCompletionCannotOverwriteAnotherMapOrHiddenUi() => OwnerThread.Run(async () =>
    {
        var entered = new TaskCompletionSource();
        var stale = new TaskCompletionSource<LeaderboardPage>();
        var session = new LeaderboardSession(new Provider((map, _) =>
        {
            if (map.Map.Equals(Map(1))) { entered.SetResult(); return stale.Task; }
            return Task.FromResult(Page(map));
        }));
        var first = session.ShowAsync(Query(Map(1)));
        await entered.Task;
        await session.ShowAsync(Query(Map(2)));
        stale.SetResult(Page(Map(1))); // deliberately ignore cancellation
        await first;
        Assert.That(session.State.Page!.Map, Is.EqualTo(Map(2)));
        Assert.That(session.CacheCount, Is.EqualTo(1));
        session.Hide();
        var notifications = 0;
        session.Changed += _ => ++notifications;
        await session.DrainAsync();
        Assert.That(notifications, Is.Zero);
    });

    [Test]
    public void CloseCancelsAndReopenRecovers() => OwnerThread.Run(async () =>
    {
        var entered = new TaskCompletionSource();
        var cancelled = false;
        var calls = 0;
        var session = new LeaderboardSession(new Provider(async (map, token) =>
        {
            if (++calls == 1)
            {
                entered.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { cancelled = true; throw; }
            }
            return Page(map);
        }));
        var first = session.ShowAsync(Query(Map()));
        await entered.Task;
        session.Hide();
        await first;
        await session.ShowAsync(Query(Map()));
        Assert.That(cancelled, Is.True);
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Empty));
        session.Hide();
        await session.DrainAsync();
        Assert.That(session.PendingCount, Is.Zero);
    });

    [Test]
    public void FiveHundredFastSelectionsCancelBeforeHttp() => OwnerThread.Run(async () =>
    {
        var calls = 0;
        var session = new LeaderboardSession(new Provider((map, _) => { ++calls; return Task.FromResult(Page(map)); }));
        for (var i = 1; i <= 500; ++i) _ = session.ShowAsync(Query(Map(i)));
        session.Hide();
        await session.DrainAsync();
        Assert.That(calls, Is.Zero);
        Assert.That(session.PendingCount, Is.Zero);
        Assert.That(session.CacheCount, Is.Zero);
    });

    [Test]
    public void CacheIsBoundedExpiresAndErrorsAreNotCached() => OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var calls = 0;
        var fail = false;
        var session = new LeaderboardSession(new Provider((map, _) =>
        {
            ++calls;
            return fail ? Task.FromException<LeaderboardPage>(new ProviderException("offline")) : Task.FromResult(Page(map, now));
        }), () => now);
        for (var i = 1; i <= 35; ++i) { now += TimeSpan.FromSeconds(1); await session.ShowAsync(Query(Map(i))); }
        Assert.That(session.CacheCount, Is.EqualTo(32));
        now += TimeSpan.FromMinutes(3);
        session.Hide();
        await session.ShowAsync(Query(Map(35)));
        Assert.That(session.State.FromCache, Is.False);
        fail = true;
        await session.ShowAsync(Query(Map(36)));
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Error));
        fail = false;
        await session.ShowAsync(Query(Map(36)), true);
        Assert.That(calls, Is.EqualTo(38));
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Empty));
        session.Hide();
    });

    [Test]
    public void ScoreSaberFixturePreservesIdsRankAccuracyAndActualPp()
    {
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, Map());
        var page = ScoreSaberProvider.Parse(query, Fixture("ss-page.json"));
        Assert.Multiple(() =>
        {
            Assert.That(page.Query, Is.EqualTo(query));
            Assert.That(page.Provider, Is.EqualTo("ScoreSaber"));
            Assert.That(page.Context, Is.EqualTo("realm-2"));
            Assert.That(page.TotalPages, Is.EqualTo(2));
            Assert.That(page.Rows.Select(row => row.Rank), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(page.Rows[0].Accuracy, Is.EqualTo(0.9732109946643411));
            Assert.That(page.Rows[0].Pp, Is.EqualTo(597.374));
            Assert.That(page.Rows[1].Pp, Is.Zero);
            Assert.That(page.Rows[1].Player.ProfileId, Is.EqualTo("76561198000000001"));
            Assert.That(page.Rows[1].Player.Platform, Is.Null);
            Assert.That(page.Rows[1].Modifiers, Is.EqualTo("NF"));
            Assert.That(page.Rows[0].Timeset, Is.EqualTo("2025-01-28T16:58:41Z"));
            Assert.That(page.Rows[0].ScoreId, Is.EqualTo("86000001"));
        });
        var withoutPp = ScoreSaberProvider.Parse(query, Fixture("ss-page.json").Replace("\"pp\": 597.374,", ""));
        Assert.That(withoutPp.Rows[0].Pp, Is.Null);
        Assert.That(ScoreSaberProvider.Parse(query, Fixture("ss-empty.json")).Rows, Is.Empty);
    }

    [Test]
    public void ScoreSaberRejectsInvalidContractRatherThanDisplayingEmpty()
    {
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, Map());
        foreach (var json in new[] { "{}", Fixture("ss-page.json").Replace("\"page\": 1", "\"page\": 2"),
            Fixture("ss-page.json").Replace("\"totalPages\": 2", "\"totalPages\": 99"),
            Fixture("ss-page.json").Replace("0.922", "1.1"),
            Fixture("ss-page.json").Replace("76561198000000001,", "76561198000000001.0,") })
            Assert.Throws<JsonException>(() => ScoreSaberProvider.Parse(query, json));
        Assert.Throws<JsonReaderException>(() => ScoreSaberProvider.Parse(query, Fixture("ss-page.json") + "{}"));
    }

    [Test]
    public void PaginationPreservesRankAndOriginalOrderForBothProviders()
    {
        var blQuery = new LeaderboardQuery(RatingProvider.BeatLeader, Map(), 2);
        var ssQuery = new LeaderboardQuery(RatingProvider.ScoreSaber, Map(), 2);
        var bl = BeatLeaderProvider.Parse(blQuery, Fixture().Replace("\"page\": 1", "\"page\": 2")
            .Replace("\"rank\": 1", "\"rank\": 11").Replace("\"rank\": 2", "\"rank\": 12"));
        var ss = ScoreSaberProvider.Parse(ssQuery, Fixture("ss-page.json").Replace("\"page\": 1", "\"page\": 2")
            .Replace("\"rank\": 1", "\"rank\": 11").Replace("\"rank\": 2", "\"rank\": 12"));
        Assert.That(bl.Rows.Select(row => row.Rank), Is.EqualTo(new[] { 11, 12 }));
        Assert.That(ss.Rows.Select(row => row.Rank), Is.EqualTo(new[] { 11, 12 }));
        Assert.That(bl.TotalPages, Is.EqualTo(2));
        Assert.That(ss.PageNumber, Is.EqualTo(2));
    }

    [TestCase("Easy", 1)]
    [TestCase("Normal", 3)]
    [TestCase("Hard", 5)]
    [TestCase("Expert", 7)]
    [TestCase("ExpertPlus", 9)]
    public async Task ScoreSaberRouteUsesSourceDifficultyAndNoAuthentication(string difficulty, int value)
    {
        using var client = new HttpClient(new Handler((request, _) =>
        {
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(request.Headers.Authorization, Is.Null);
            if (request.RequestUri!.Query == "?realmId=2")
            {
                Assert.That(request.RequestUri.AbsoluteUri, Is.EqualTo($"https://scoresaber.com/api/v2/leaderboards/hash/{Map().Hash}/SoloStandard/{value}?realmId=2"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture("ss-info.json").Replace("\"difficulty\":9", "\"difficulty\":" + value)) });
            }
            Assert.That(request.RequestUri.AbsoluteUri, Does.EndWith($"/SoloStandard/{value}/scores?page=1&limit=10&sort=score&sortDirection=desc&realmId=2"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture("ss-page.json")) });
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, new MapContext(Map().Hash, difficulty, "Standard"));
        var page = await new PrimaryLeaderboardProvider(transport).LoadAsync(query, CancellationToken.None);
        Assert.That(page.Query, Is.EqualTo(query));
        Assert.That(page.Ranking, Is.EqualTo(RankingStatus.Ranked));
        Assert.That(page.Rows[1].Pp, Is.Zero, "A real zero is preserved when the map is ranked.");
    }

    [TestCase(404, true)]
    [TestCase(429, false)]
    [TestCase(500, false)]
    public void ScoreSaberFailureDoesNotFallBackToBeatLeader(int status, bool unsupported)
    {
        var calls = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            ++calls;
            Assert.That(request.RequestUri!.Host, Is.EqualTo("scoresaber.com"));
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var router = new PrimaryLeaderboardProvider(transport);
        var error = Assert.ThrowsAsync<ProviderException>(async () => await router.LoadAsync(new LeaderboardQuery(RatingProvider.ScoreSaber, Map()), CancellationToken.None));
        Assert.That(error!.StatusCode, Is.EqualTo(status));
        Assert.That(error.Unsupported, Is.EqualTo(unsupported));
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void UnsupportedScoreSaberModeDoesNotIssueRequestsOrAliasStandard()
    {
        using var client = new HttpClient(new Handler((_, _) => throw new AssertionException("Unexpected HTTP request.")));
        using var transport = new LeaderboardHttpTransport(client);
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, new MapContext(Map().Hash, "ExpertPlus", "Lawless"));
        var error = Assert.ThrowsAsync<ProviderException>(async () => await new ScoreSaberProvider(transport).LoadAsync(query, CancellationToken.None));
        Assert.That(error!.Unsupported, Is.True);
    }

    [Test]
    public async Task RateLimitIsIsolatedPerProviderWithOneSharedTransport()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            ++calls;
            return Task.FromResult(request.RequestUri!.Host == "scoresaber.com" ? new HttpResponseMessage((HttpStatusCode)429)
                : request.RequestUri.AbsolutePath.StartsWith("/leaderboard/") ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture()) });
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var router = new PrimaryLeaderboardProvider(transport);
        var ss = new LeaderboardQuery(RatingProvider.ScoreSaber, Map());
        Assert.ThrowsAsync<ProviderException>(async () => await router.LoadAsync(ss, CancellationToken.None));
        var page = await router.LoadAsync(Query(Map()), CancellationToken.None);
        Assert.That(page.Provider, Is.EqualTo("BeatLeader"));
        Assert.That(page.Rows, Is.Not.Empty);
        Assert.That(page.BeatLeaderStars, Is.Null);
        Assert.ThrowsAsync<ProviderException>(async () => await router.LoadAsync(ss, CancellationToken.None));
        Assert.That(calls, Is.EqualTo(3)); // SS scores, BL scores, optional BL metadata.
    }

    [Test]
    public void CacheSeparatesProvidersAndPagesAndRefreshInvalidatesOnlyItsQuery() => OwnerThread.Run(async () =>
    {
        var calls = 0;
        var session = new LeaderboardSession(new Provider((query, _) => { ++calls; return Task.FromResult(Page(query)); }));
        var first = Query(Map());
        var second = new LeaderboardQuery(RatingProvider.BeatLeader, Map(), 2);
        var ss = new LeaderboardQuery(RatingProvider.ScoreSaber, Map());
        await session.ShowAsync(first);
        await session.ShowAsync(second);
        await session.ShowAsync(ss);
        Assert.That(session.CacheCount, Is.EqualTo(3));
        await session.ShowAsync(first);
        Assert.That(session.State.FromCache, Is.True);
        Assert.That(session.State.Page!.Query, Is.EqualTo(first));
        await session.ShowAsync(second, true);
        await session.ShowAsync(ss);
        Assert.That(session.State.FromCache, Is.True);
        Assert.That(calls, Is.EqualTo(4));
        session.Hide();
    });

    [Test]
    public void LateProviderOrPageCompletionCannotOverwriteSelectionOrHiddenUi() => OwnerThread.Run(async () =>
    {
        var entered = new TaskCompletionSource();
        var late = new TaskCompletionSource<LeaderboardPage>();
        var first = Query(Map());
        var selected = new LeaderboardQuery(RatingProvider.ScoreSaber, Map(), 2);
        var session = new LeaderboardSession(new Provider((query, _) =>
        {
            if (query.Equals(first)) { entered.SetResult(); return late.Task; }
            return Task.FromResult(Page(query));
        }));
        var oldLoad = session.ShowAsync(first);
        await entered.Task;
        await session.ShowAsync(selected);
        session.Hide();
        var events = 0;
        session.Changed += _ => ++events;
        late.SetResult(Page(first));
        await oldLoad;
        await session.DrainAsync();
        Assert.That(events, Is.Zero);
        Assert.That(session.State.Page!.Query, Is.EqualTo(selected));
        Assert.That(session.CacheCount, Is.EqualTo(1));
        Assert.That(session.PendingCount, Is.Zero);
    });

    [Test]
    public void QueryRejectsInvalidPagesAndProvider()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LeaderboardQuery(RatingProvider.BeatLeader, Map(), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LeaderboardQuery((RatingProvider)99, Map()));
    }

    [Test, Explicit("One public REST request; run only when explicitly selecting LiveScoreSaber.")]
    public async Task LiveScoreSaber()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber,
            new MapContext("9102a2152ed870745006858ea037818f6a1eae81", "ExpertPlus", "Standard"), 2);
        var page = await new ScoreSaberProvider(transport).LoadAsync(query, CancellationToken.None);
        Assert.That(page.Rows.Count, Is.InRange(1, 10));
        Assert.That(page.Query, Is.EqualTo(query));
        Assert.That(page.Rows[0].Rank, Is.GreaterThanOrEqualTo(11));
    }

    [Test, Explicit("One public REST request; run only when explicitly selecting LiveBeatLeader.")]
    public async Task LiveBeatLeader()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        var provider = new BeatLeaderProvider(transport);
        var page = await provider.LoadAsync(Query(new MapContext("9102a2152ed870745006858ea037818f6a1eae81", "ExpertPlus", "Standard")), CancellationToken.None);
        Assert.That(page.Rows.Count, Is.InRange(1, 10));
        Assert.That(page.Rows[0].Rank, Is.EqualTo(1));
    }

    private sealed class Provider(Func<LeaderboardQuery, CancellationToken, Task<LeaderboardPage>> load) : ILeaderboardProvider
    { public Task<LeaderboardPage> LoadAsync(LeaderboardQuery map, CancellationToken token) => load(map, token); }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token); }

    // Exercise the same single-owner continuation model as Unity without loading Unity assemblies.
    internal sealed class OwnerThread : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));
        public static void Run(Func<Task> action)
        {
            var previous = Current;
            var context = new OwnerThread();
            SetSynchronizationContext(context);
            try
            {
                var task = action();
                while (!task.IsCompleted)
                    if (context._queue.TryTake(out var item, 100)) item.Callback(item.State);
                task.GetAwaiter().GetResult();
            }
            finally { SetSynchronizationContext(previous); context._queue.Dispose(); }
        }
    }
}



