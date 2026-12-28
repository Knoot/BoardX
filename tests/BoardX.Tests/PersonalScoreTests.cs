using System.Net;
using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class PersonalScoreTests
{
    private const string Id = "76561198000000001";
    private static MapContext Map(int n = 1) => new(n.ToString("x40"), "ExpertPlus", "Standard");
    private static LeaderboardPage Page(params ScoreRow[] rows) => new(new LeaderboardQuery(RatingProvider.BeatLeader, Map()), rows, rows.Length, DateTimeOffset.UtcNow);
    private static ScoreRow Row(string id = Id) => new(new PlayerIdentity("BeatLeader", id, "steam"), "score", "Same name", 42, 95000, .95, 123, "time", "NF");
    private sealed class Local : ILocalPlayerSource
    {
        public PlayerIdentity? Identity = new("Platform", Id, "steam", Id);
        public Task<PlayerIdentity?> GetAsync(CancellationToken token) => Task.FromResult(Identity);
    }
    private sealed class Provider : IPersonalScoreProvider
    {
        public int Calls;
        public Func<SecondaryQuery, CancellationToken, Task<SecondaryScore?>> Load = (q, _) => Task.FromResult<SecondaryScore?>(Score(q));
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) { ++Calls; return Load(query, token); }
    }
    private static SecondaryScore Score(SecondaryQuery q, string id = Id, string platform = "steam", DateTimeOffset? at = null) =>
        new(q, new PlayerIdentity("BeatLeader", id, platform), "personal", 96000, .96, 124, "time", "", rank: 43, retrievedAt: at);

    [Test]
    public async Task MissingIdentityMakesNoRequest()
    {
        var provider = new Provider();
        var result = await new PersonalScoreLoader(new Local { Identity = null }, provider).LoadAsync(Page(), false, CancellationToken.None);
        Assert.That(result.Status, Is.EqualTo(PersonalStatus.NoIdentity));
        Assert.That(provider.Calls, Is.Zero);
    }

    [Test]
    public async Task ExactPageIdentityReusesRankScoreAndProvenanceWithoutRequest()
    {
        var provider = new Provider();
        var row = Row();
        var page = Page(row);
        var result = await new PersonalScoreLoader(new Local(), provider).LoadAsync(page, false, CancellationToken.None);
        Assert.That(result.FromPage, Is.True);
        Assert.That(result.Score!.Rank, Is.EqualTo(42));
        Assert.That(result.Score.ScoreId, Is.EqualTo(row.ScoreId));
        Assert.That(result.Score.RetrievedAt, Is.EqualTo(page.RetrievedAt));
        Assert.That(provider.Calls, Is.Zero);
    }

    [Test]
    public async Task EqualNameDoesNotMatchDifferentIdentity()
    {
        var provider = new Provider();
        var result = await new PersonalScoreLoader(new Local(), provider).LoadAsync(Page(Row("other")), false, CancellationToken.None);
        Assert.That(result.FromPage, Is.False);
        Assert.That(result.Score!.Rank, Is.EqualTo(43));
        Assert.That(provider.Calls, Is.EqualTo(1));
    }

    [TestCase("different", "steam")]
    [TestCase(Id, "oculus")]
    public async Task MismatchedReturnedIdentityIsNeitherAttributedNorCached(string id, string platform)
    {
        var provider = new Provider { Load = (q, _) => Task.FromResult<SecondaryScore?>(Score(q, id, platform)) };
        var loader = new PersonalScoreLoader(new Local(), provider);
        var result = await loader.LoadAsync(Page(), false, CancellationToken.None);
        Assert.That(result.Status, Is.EqualTo(PersonalStatus.IdentityMismatch));
        Assert.That(result.Score, Is.Null);
        Assert.That(loader.CacheCount, Is.Zero);
    }

    [Test]
    public async Task PositiveCacheExpiresRefreshesAndSeparatesPlayers()
    {
        var local = new Local(); var provider = new Provider(); var now = DateTimeOffset.UtcNow;
        provider.Load = (q, _) => Task.FromResult<SecondaryScore?>(Score(q, q.PlayerId, at: now));
        var loader = new PersonalScoreLoader(local, provider, () => now);
        await loader.LoadAsync(Page(), false, CancellationToken.None);
        Assert.That((await loader.LoadAsync(Page(), false, CancellationToken.None)).FromCache, Is.True);
        await loader.LoadAsync(Page(), true, CancellationToken.None);
        now = now.AddMinutes(3);
        await loader.LoadAsync(Page(), false, CancellationToken.None);
        local.Identity = new PlayerIdentity("Platform", "other", "steam");
        await loader.LoadAsync(Page(), false, CancellationToken.None);
        Assert.That(provider.Calls, Is.EqualTo(4));
    }

    [TestCase(false, PersonalStatus.NotFound)]
    [TestCase(true, PersonalStatus.Error)]
    public async Task MissingAndFailedResultsStayDistinctAndAreNotCached(bool fail, PersonalStatus status)
    {
        var provider = new Provider { Load = (_, _) => fail ? Task.FromException<SecondaryScore?>(new HttpRequestException()) : Task.FromResult<SecondaryScore?>(null) };
        var loader = new PersonalScoreLoader(new Local(), provider);
        Assert.That((await loader.LoadAsync(Page(), false, CancellationToken.None)).Status, Is.EqualTo(status));
        Assert.That(loader.CacheCount, Is.Zero);
    }

    [Test]
    public void HideRejectsLatePersonalResponseEvenWhenProviderIgnoresCancellation() => CoreTests.OwnerThread.Run(async () =>
    {
        var started = new TaskCompletionSource<bool>(); var response = new TaskCompletionSource<SecondaryScore?>();
        SecondaryQuery? query = null;
        var provider = new Provider { Load = (q, _) => { query = q; started.SetResult(true); return response.Task; } };
        var loader = new PersonalScoreLoader(new Local(), provider);
        var session = new LeaderboardSession(new Primary(), personal: loader);
        var available = 0;
        session.PersonalChanged += state => { if (state.Status == PersonalStatus.Available) ++available; };
        var task = session.ShowAsync(Page().Query);
        await started.Task;
        session.Hide();
        response.SetResult(Score(query!));
        await task; await session.DrainAsync();
        Assert.That(available, Is.Zero);
        Assert.That(loader.CacheCount, Is.Zero);
        Assert.That(session.PendingCount, Is.Zero);
    });

    [TestCase(RatingProvider.BeatLeader, LeaderboardScope.Country)]
    [TestCase(RatingProvider.BeatLeader, LeaderboardScope.Following)]
    [TestCase(RatingProvider.ScoreSaber, LeaderboardScope.Country)]
    public void YouKeepsScopedPositionThroughFourVisualPagesWithOneHttpRequest(RatingProvider rating, LeaderboardScope scope) =>
        CoreTests.OwnerThread.Run(async () =>
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            ++calls;
            Assert.That(request.RequestUri!.Query, Does.Contain(rating == RatingProvider.BeatLeader ? "count=100" : "limit=100"));
            return WireBlock(rating);
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var blocks = new LeaderboardBlockCache();
        var personal = new Provider();
        var session = new LeaderboardSession(new PrimaryLeaderboardProvider(transport, loadMetadata: false),
            personal: new PersonalScoreLoader(new Local(), personal, blocks: blocks), blocks: blocks);
        foreach (var page in new[] { 1, 2, 3, 4, 1 })
        {
            await session.ShowAsync(Scoped(rating, scope, page));
            Assert.That(session.Personal?.ScopeRank?.Position, Is.EqualTo(13), $"page {page}");
            Assert.That(session.Personal?.FromPage, Is.EqualTo(page == 2));
            Assert.That(session.Personal?.ScopeRank?.Source,
                Is.EqualTo(page == 2 ? ScopeRankSource.VisualPage : ScopeRankSource.CachedBlock));
            Assert.That(session.AroundYouTarget(Scoped(rating, scope, page))?.Page,
                Is.EqualTo(page == 2 ? (int?)null : 2));
        }
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(personal.Calls, Is.Zero);
    });

    [Test]
    public void AroundYouUsesTheCachedRowOffsetWhenBeatLeaderRankDiffers() => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var blocks = new LeaderboardBlockCache(now: () => now);
        var personal = new Provider();
        var primary = new ScopedPrimary(query =>
        {
            var first = (query.PageNumber - 1) * 100 + 1;
            var rows = Enumerable.Range(first, Math.Min(100, 121 - first))
                .Select(position => position == 111 ? RankedRow(110) : RankedRow(position, $"other{position}"));
            return ScopedPage(query, now, rows.ToArray());
        });
        var session = new LeaderboardSession(primary, () => now,
            personal: new PersonalScoreLoader(new Local(), personal, () => now, blocks: blocks), blocks: blocks);
        var firstPage = Scoped(RatingProvider.BeatLeader, LeaderboardScope.Following);
        await session.ShowAsync(firstPage.WithPage(12));
        await session.ShowAsync(firstPage);
        Assert.That(session.Personal?.ScopeRank?.Position, Is.EqualTo(110));
        var target = session.AroundYouTarget(firstPage);
        Assert.That(target?.Page, Is.EqualTo(12));
        await session.ShowAsync(firstPage.WithPage(target!.Value.Page));
        Assert.That(session.AroundYouTarget(firstPage.WithPage(12)), Is.Null);
        Assert.That(session.Personal?.FromPage, Is.True);
        Assert.That(primary.Calls, Is.EqualTo(2));
        Assert.That(personal.Calls, Is.Zero);
    });

    [TestCase(RatingProvider.BeatLeader)]
    [TestCase(RatingProvider.ScoreSaber)]
    public void AroundYouChecksTheCurrentOwnerSelectionAndExpiryWithoutLoading(RatingProvider rating) =>
        CoreTests.OwnerThread.Run(async () =>
        {
            var now = DateTimeOffset.UtcNow;
            var local = new Local();
            var personal = new Provider { Load = (q, _) => Task.FromResult<SecondaryScore?>(Score(q, at: now)) };
            var primary = new ScopedPrimary(q => ScopedPage(q, now, RankedRow(1, "other")));
            var loader = new PersonalScoreLoader(local, personal, () => now) { CurrentOwner = () => local.Identity?.ProfileId };
            var session = new LeaderboardSession(primary, () => now, personal: loader);
            var query = new LeaderboardQuery(rating, Map());
            await session.ShowAsync(query);
            Assert.That(session.AroundYouTarget(query)?.Page, Is.EqualTo(5));
            Assert.That(session.AroundYouTarget(query.WithPage(2)), Is.Null);
            Assert.That(session.AroundYouTarget(Scoped(rating, LeaderboardScope.Country)), Is.Null);
            var owner = local.Identity;
            local.Identity = new PlayerIdentity("Platform", "different", "steam");
            Assert.That(session.AroundYouTarget(query), Is.Null);
            local.Identity = owner;
            now = now.AddMinutes(2);
            Assert.That(session.AroundYouTarget(query), Is.Null);
            Assert.That(primary.Calls, Is.EqualTo(1));
            Assert.That(personal.Calls, Is.EqualTo(1));
        });

    [Test]
    public void AroundYouRejectsAGlobalRankThatConflictsWithTheOrdinaryBlock() => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var blocks = new LeaderboardBlockCache(now: () => now);
        var personal = new Provider { Load = (q, _) => Task.FromResult<SecondaryScore?>(Score(q, at: now)) };
        var primary = new ScopedPrimary(q => ScopedPage(q, now, Enumerable.Range(1, 100)
            .Select(rank => RankedRow(rank, $"other{rank}")).ToArray()));
        var session = new LeaderboardSession(primary, () => now,
            personal: new PersonalScoreLoader(new Local(), personal, () => now, blocks: blocks), blocks: blocks);
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, Map());
        await session.ShowAsync(query);
        Assert.That(session.Personal?.ScopeRank?.Position, Is.EqualTo(43));
        Assert.That(session.AroundYouTarget(query), Is.Null);
        Assert.That(primary.Calls, Is.EqualTo(1));
        Assert.That(personal.Calls, Is.EqualTo(1));
    });

    [Test]
    public void AroundYouPersistsUnknownScopedPositionWithoutSearching() => CoreTests.OwnerThread.Run(async () =>
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var journal = new DiagnosticJournal(dir.FullName, "test", "1.44.1") { Mode = BoardRunMode.Normal };
            var now = DateTimeOffset.UtcNow;
            var personal = new Provider { Load = (q, _) => Task.FromResult<SecondaryScore?>(Score(q, at: now)) };
            var primary = new ScopedPrimary(q => ScopedPage(q, now, RankedRow(1, "other")));
            var session = new LeaderboardSession(primary, () => now,
                personal: new PersonalScoreLoader(new Local(), personal, () => now), journal: journal);
            var query = Scoped(RatingProvider.ScoreSaber, LeaderboardScope.Country);
            await session.ShowAsync(query);
            Assert.That(session.Personal?.Score?.Rank, Is.EqualTo(43));
            Assert.That(session.AroundYouTarget(query, recordUnavailable: true), Is.Null);
            Assert.That(primary.Calls, Is.EqualTo(1));
            Assert.That(personal.Calls, Is.EqualTo(1));
            await journal.EndSessionAsync();
            var persisted = dir.GetFiles("boardx-*.jsonl").SelectMany(file => File.ReadLines(file.FullName))
                .Select(JObject.Parse).Single(row => row.Value<string>("kind") == "aroundYou");
            Assert.That(persisted.Value<string>("detail"), Is.EqualTo("positionUnknown"));
            Assert.That(persisted["data"]!.Value<string>("scope"), Is.EqualTo("country"));
            Assert.That(persisted["data"]!.Value<string>("personalStatus"), Is.EqualTo("Available"));
            Assert.That(persisted.ToString(), Does.Not.Contain(Id).And.Not.Contain(query.Map.Hash));
        }
        finally
        {
            foreach (var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }
    });

    [TestCase(LeaderboardScope.Global, LeaderboardScope.Country)]
    [TestCase(LeaderboardScope.Country, LeaderboardScope.Following)]
    public async Task AScoreFromAnotherScopeDoesNotProveItsPosition(LeaderboardScope stored, LeaderboardScope active)
    {
        var provider = new Provider();
        var blocks = new LeaderboardBlockCache();
        var loader = new PersonalScoreLoader(new Local(), provider, blocks: blocks);
        await blocks.LoadAsync(Scoped(RatingProvider.BeatLeader, stored, size: 100),
            new ScopedPrimary(q => ScopedPage(q, DateTimeOffset.UtcNow, Row())), CancellationToken.None);
        var result = await loader.LoadAsync(ScopedPage(Scoped(RatingProvider.BeatLeader, active), DateTimeOffset.UtcNow),
            false, CancellationToken.None);
        Assert.That(result.Score?.ScoreId, Is.EqualTo("score"));
        Assert.That(result.ScopeRank, Is.Null);
        Assert.That(provider.Calls, Is.Zero);
    }

    [Test]
    public async Task ScopedRankComesFromAnotherBlockAndSurvivesEvictionUntilItsOriginalExpiry()
    {
        var now = DateTimeOffset.UtcNow;
        var blocks = new LeaderboardBlockCache(now: () => now);
        var provider = new Provider();
        var loader = new PersonalScoreLoader(new Local(), provider, () => now, blocks: blocks);
        var query = Scoped(RatingProvider.BeatLeader, LeaderboardScope.Country);
        await blocks.LoadAsync(Scoped(RatingProvider.BeatLeader, LeaderboardScope.Country, 2, size: 100),
            new ScopedPrimary(q => ScopedPage(q, now, RankedRow(113))), CancellationToken.None);
        var result = await loader.LoadAsync(ScopedPage(query, now), false, CancellationToken.None);
        Assert.That(result.ScopeRank?.Position, Is.EqualTo(113));
        Assert.That(result.ScopeRank?.Source, Is.EqualTo(ScopeRankSource.CachedBlock));
        blocks.Clear();
        now = now.AddSeconds(119);
        Assert.That(loader.Rebase(ScopedPage(query, now), result).ScopeRank?.Position, Is.EqualTo(113));
        now = now.AddSeconds(1);
        Assert.That(loader.Rebase(ScopedPage(query, now), result).ScopeRank, Is.Null);
        Assert.That(provider.Calls, Is.Zero);
    }

    [Test]
    public async Task NewerCompatibleBlockReplacesRememberedPositionOnRebase()
    {
        var now = DateTimeOffset.UtcNow;
        var blocks = new LeaderboardBlockCache(now: () => now);
        var personal = new Provider();
        var loader = new PersonalScoreLoader(new Local(), personal, () => now, blocks: blocks);
        var query = Scoped(RatingProvider.BeatLeader, LeaderboardScope.Following);
        await blocks.LoadAsync(Scoped(RatingProvider.BeatLeader, LeaderboardScope.Following, 2, size: 100),
            new ScopedPrimary(q => ScopedPage(q, now, RankedRow(111))), CancellationToken.None);
        var previous = await loader.LoadAsync(ScopedPage(query, now), false, CancellationToken.None);
        now = now.AddSeconds(1);
        await blocks.LoadAsync(Scoped(RatingProvider.BeatLeader, LeaderboardScope.Following, size: 100),
            new ScopedPrimary(q => ScopedPage(q, now, RankedRow(13))), CancellationToken.None);
        var rebased = loader.Rebase(ScopedPage(query, now), previous);
        Assert.That(rebased.ScopeRank?.Position, Is.EqualTo(13));
        Assert.That(rebased.Score?.ScoreId, Is.EqualTo("score13"));
        Assert.That(personal.Calls, Is.Zero);
    }

    [TestCase("country")]
    [TestCase("owner")]
    [TestCase("map")]
    [TestCase("difficulty")]
    [TestCase("characteristic")]
    [TestCase("provider")]
    public async Task PriorRankIsIsolatedBySelection(string changed)
    {
        var provider = new Provider();
        var now = DateTimeOffset.UtcNow;
        var blocks = new LeaderboardBlockCache();
        var loader = new PersonalScoreLoader(new Local(), provider, blocks: blocks);
        var original = Scoped(RatingProvider.BeatLeader, LeaderboardScope.Country);
        await blocks.LoadAsync(Scoped(RatingProvider.BeatLeader, LeaderboardScope.Country, size: 100),
            new ScopedPrimary(q => ScopedPage(q, now, RankedRow(13))), CancellationToken.None);
        await loader.LoadAsync(ScopedPage(original, now), false, CancellationToken.None);
        var map = changed switch
        {
            "map" => Map(2),
            "difficulty" => new MapContext(Map().Hash, "Hard", "Standard"),
            "characteristic" => new MapContext(Map().Hash, "ExpertPlus", "OneSaber"),
            _ => Map()
        };
        var selection = new LeaderboardQuery(changed == "provider" ? RatingProvider.ScoreSaber : RatingProvider.BeatLeader, map, 1,
            LeaderboardScope.Country, changed == "country" ? "GB" : "US", changed == "owner" ? "other" : Id);
        var result = await loader.LoadAsync(ScopedPage(selection, now), false, CancellationToken.None);
        Assert.That(result.ScopeRank, Is.Null);
        Assert.That(result.Status, Is.EqualTo(changed == "owner" ? PersonalStatus.IdentityMismatch : PersonalStatus.Available));
        if (changed == "owner")
        {
            Assert.That(result.Score, Is.Null);
            Assert.That(provider.Calls, Is.Zero);
        }
    }

    [Test]
    public void RefreshRemovesOldRankAndNewPlayUpdatesItEvenWhenRevisitingACachedPage() => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var blocks = new LeaderboardBlockCache(now: () => now);
        var personal = new Provider();
        var includePlay = true;
        var rank = 13;
        var primary = new ScopedPrimary(q => ScopedPage(q, now, Enumerable.Range(1, 40)
            .Select(i => RankedRow(i, includePlay && i == rank ? Id : $"other{i}")).ToArray()));
        var session = new LeaderboardSession(primary, () => now,
            personal: new PersonalScoreLoader(new Local(), personal, () => now, blocks: blocks), blocks: blocks);
        var first = Scoped(RatingProvider.BeatLeader, LeaderboardScope.Country);
        await session.ShowAsync(first);
        Assert.That(session.Personal?.ScopeRank?.Position, Is.EqualTo(13));
        includePlay = false;
        now = now.AddSeconds(1);
        await session.ShowAsync(first, refresh: true);
        Assert.That(session.Personal?.ScopeRank, Is.Null);
        rank = 9;
        includePlay = true;
        now = now.AddSeconds(1);
        await session.ShowAsync(Scoped(RatingProvider.BeatLeader, LeaderboardScope.Country, 2), refresh: true);
        Assert.That(session.Personal?.ScopeRank?.Position, Is.EqualTo(9));
        await session.ShowAsync(first);
        Assert.That(session.Personal?.ScopeRank?.Position, Is.EqualTo(9));
        await session.ShowAsync(Scoped(RatingProvider.BeatLeader, LeaderboardScope.Country, 2));
        Assert.That(session.Personal?.ScopeRank?.Position, Is.EqualTo(9));
        Assert.That(primary.Calls, Is.EqualTo(3));
        Assert.That(personal.Calls, Is.EqualTo(1));
    });

    private static LeaderboardQuery Scoped(RatingProvider provider, LeaderboardScope scope, int page = 1, int size = 10) =>
        new(provider, Map(), page, scope, "US", Id, size);

    private static LeaderboardPage ScopedPage(LeaderboardQuery query, DateTimeOffset now, params ScoreRow[] rows) =>
        new(query, rows, 120, now);

    private static ScoreRow RankedRow(int rank, string id = Id) =>
        new(new PlayerIdentity("BeatLeader", id, "steam"), $"score{rank}", id, rank, 95000, .95, null, null, null);

    private sealed class ScopedPrimary(Func<LeaderboardQuery, LeaderboardPage> load) : ILeaderboardProvider
    {
        public int Calls;
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token)
        {
            ++Calls;
            return Task.FromResult(load(query));
        }
    }

    private static string WireBlock(RatingProvider provider)
    {
        var data = new JArray();
        for (var rank = 1; rank <= 40; rank++)
        {
            var id = rank == 13 ? Id : $"other{rank}";
            data.Add(new JObject
            {
                ["id"] = rank,
                ["rank"] = provider == RatingProvider.BeatLeader ? rank : rank + 700,
                ["playerId"] = id,
                ["player"] = new JObject { ["id"] = id, ["country"] = "US", ["name"] = "Player" },
                ["modifiedScore"] = 95000,
                ["accuracy"] = .95,
                ["pp"] = 0
            });
        }
        return new JObject
        {
            ["data"] = data,
            ["metadata"] = new JObject { ["page"] = 1, ["itemsPerPage"] = 100, ["total"] = 40, ["totalItems"] = 40, ["totalPages"] = 1 }
        }.ToString();
    }

    private sealed class Primary : ILeaderboardProvider
    {
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token) => Task.FromResult(Page());
    }

    [TestCase("UNRANKED")]
    [TestCase("NEW_STATUS")]
    public async Task PersonalScoreOnUnrankedOrUnknownMapKeepsAccuracyAndRankWithoutPp(string status)
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            ++calls;
            var fixture = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures",
                request.RequestUri!.AbsolutePath.Contains("/players/") ? "ss-page.json" : "ss-info.json"));
            return request.RequestUri.AbsolutePath.Contains("/players/") ? JObject.Parse(fixture)["data"]![0]!.ToString() : fixture.Replace("RANKED", status);
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var result = await new PersonalScoreProvider(new RestSecondaryProvider(transport)).LoadAsync(
            new SecondaryQuery(RatingProvider.ScoreSaber, Map(), Id), CancellationToken.None);
        Assert.That(result!.Points, Is.Null);
        Assert.That(result.Rank, Is.EqualTo(1));
        Assert.That(result.Accuracy, Is.EqualTo(.9732109946643411));
        Assert.That(result.Score, Is.EqualTo(2215218));
        Assert.That(calls, Is.EqualTo(2));
    }
    [Test]
    public async Task PersonalCacheIsBoundedAndClearable()
    {
        var loader = new PersonalScoreLoader(new Local(), new Provider());
        for (var i = 1; i <= 40; ++i)
            await loader.LoadAsync(new LeaderboardPage(new LeaderboardQuery(RatingProvider.BeatLeader, Map(i)),
                Array.Empty<ScoreRow>(), 0, DateTimeOffset.UtcNow), false, CancellationToken.None);
        Assert.That(loader.CacheCount, Is.EqualTo(32));
        loader.ClearCache();
        Assert.That(loader.CacheCount, Is.Zero);
    }

    [Test]
    public void IdentityChangeRejectsOldResponseAndLoadsCurrentPlayer() => CoreTests.OwnerThread.Run(async () =>
    {
        var local = new Local(); var started = new TaskCompletionSource<bool>();
        var oldResponse = new TaskCompletionSource<SecondaryScore?>(); SecondaryQuery? oldQuery = null;
        var provider = new Provider { Load = (q, _) =>
        {
            if (q.PlayerId == Id) { oldQuery = q; started.TrySetResult(true); return oldResponse.Task; }
            return Task.FromResult<SecondaryScore?>(Score(q, q.PlayerId));
        } };
        var loader = new PersonalScoreLoader(local, provider);
        var session = new LeaderboardSession(new Primary(), personal: loader);
        var old = session.ShowAsync(Page().Query);
        await started.Task;
        local.Identity = new PlayerIdentity("Platform", "new", "steam");
        session.NotifyIdentityChanged();
        oldResponse.SetResult(Score(oldQuery!));
        await old; await session.DrainAsync();
        Assert.That(session.Personal!.Score!.Player.ProfileId, Is.EqualTo("new"));
        Assert.That(loader.CacheCount, Is.EqualTo(1));
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Empty));
        session.Hide();
    });

    [Test, Explicit("Four anonymous GET requests; no local game identity or authentication.")]
    public async Task LivePersonalScore()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        var map = new MapContext("8f0291484cd2dc2673253cb0f0689166e89fa79d", "ExpertPlus", "Standard");
        var page = await new BeatLeaderProvider(transport).LoadAsync(new LeaderboardQuery(RatingProvider.BeatLeader, map), CancellationToken.None);
        var provider = new PersonalScoreProvider(new RestSecondaryProvider(transport));
        foreach (var source in new[] { RatingProvider.BeatLeader, RatingProvider.ScoreSaber })
        {
            var query = new SecondaryQuery(source, map, page.Rows[0].Player.ProfileId);
            var score = await provider.LoadAsync(query, CancellationToken.None);
            Assert.That(score, Is.Not.Null);
            Assert.That(score!.Player.ProfileId, Is.EqualTo(query.PlayerId));
            Assert.That(score.Rank, Is.GreaterThan(0));
            Assert.That(score.Accuracy, Is.InRange(0d, 1d));
            if (source == RatingProvider.ScoreSaber) Assert.That(score.Points, Is.Null);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, string> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response(request)) });
    }
}
