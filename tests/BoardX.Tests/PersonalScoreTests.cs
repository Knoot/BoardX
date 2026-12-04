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
    private static SecondaryScore Score(SecondaryQuery q, string id = Id, string platform = "steam") =>
        new(q, new PlayerIdentity("BeatLeader", id, platform), "personal", 96000, .96, 124, "time", "", rank: 43);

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
        provider.Load = (q, _) => Task.FromResult<SecondaryScore?>(Score(q, q.PlayerId));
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
