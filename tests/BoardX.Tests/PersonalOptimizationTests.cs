using System.Net;
using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class PersonalOptimizationTests
{
    private static readonly MapContext Map = new(new string('a', 40), "Expert", "Standard");

    [Test]
    public async Task ConfirmedMissIsSharedUntilTtlOrRefreshAndServiceErrorsAreRetried()
    {
        var now = DateTimeOffset.UtcNow;
        var cache = new PersonalNotFoundCache(now: () => now);
        using var handler = new Handler(HttpStatusCode.NotFound, HttpStatusCode.NotFound,
            HttpStatusCode.ServiceUnavailable, HttpStatusCode.NotFound);
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var rest = new RestSecondaryProvider(transport, missing: cache);
        var you = new PersonalScoreProvider(rest);
        var query = new SecondaryQuery(RatingProvider.BeatLeader, Map, "123");

        Assert.That(await you.LoadAsync(query, CancellationToken.None), Is.Null);
        Assert.That(await rest.LoadAsync(query, CancellationToken.None), Is.Null);
        Assert.That(handler.Calls, Is.EqualTo(1));
        now += TimeSpan.FromMinutes(2);
        Assert.That(await you.LoadAsync(query, CancellationToken.None), Is.Null);
        Assert.That(handler.Calls, Is.EqualTo(2));
        cache.Refresh(Map);
        Assert.ThrowsAsync<ProviderException>(async () => await rest.LoadAsync(query, CancellationToken.None));
        Assert.That(await you.LoadAsync(query, CancellationToken.None), Is.Null);
        Assert.That(handler.Calls, Is.EqualTo(4));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await rest.LoadAsync(query, cancelled.Token));
        Assert.That(handler.Calls, Is.EqualTo(4));
    }

    [Test]
    public async Task GameplayInvalidationAllowsNewOwnResult()
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "bl-score.json");
        var payload = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path));
        var id = payload.Value<string>("playerId")!;
        var cache = new PersonalNotFoundCache();
        using var handler = new AppearanceHandler(payload.ToString());
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var you = new PersonalScoreProvider(new RestSecondaryProvider(transport, missing: cache));
        var query = new SecondaryQuery(RatingProvider.BeatLeader, Map, id);
        Assert.That(await you.LoadAsync(query, CancellationToken.None), Is.Null);
        new LeaderboardSession(new Pages(), missing: cache).InvalidatePersonalAfterPlay(Map);
        Assert.That((await you.LoadAsync(query, CancellationToken.None))?.Player.ProfileId, Is.EqualTo(id));
    }

    [Test]
    public void YouFindsPlayerInAnotherCachedBlock() => CoreTests.OwnerThread.Run(async () =>
    {
        var provider = new Pages();
        var blocks = new LeaderboardBlockCache();
        var token = CancellationToken.None;
        await blocks.LoadAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map, 2, 100), provider, token);
        var page = await provider.LoadAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map), token);
        var personal = new PendingPersonal();
        var result = await new PersonalScoreLoader(new Local(), personal, blocks: blocks).LoadAsync(page, false, token);
        Assert.That(result.FromPage, Is.False);
        Assert.That(result.Score?.Player.ProfileId, Is.EqualTo("123"));
        Assert.That(personal.Calls, Is.Zero);
    });

    private sealed class AppearanceHandler(string content) : HttpMessageHandler
    {
        private bool _missing = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = _missing ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
            _missing = false;
            return Task.FromResult(response);
        }
    }

    [Test]
    public void PageChangeSharesPendingYouAndUpdatesItsPlacement() => CoreTests.OwnerThread.Run(async () =>
    {
        var personal = new PendingPersonal();
        var session = new LeaderboardSession(new Pages(), personal: new PersonalScoreLoader(new Local(), personal));
        var start = session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map));
        await personal.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var second = session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map, 2));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (session.State.Page?.PageNumber != 2) await Task.Delay(10, deadline.Token);
        Assert.That(personal.Token.IsCancellationRequested, Is.False);
        personal.Result.SetResult(null);
        await Task.WhenAll(start, second);
        Assert.That(personal.Calls, Is.EqualTo(1));
        Assert.That(session.Personal!.Page.PageNumber, Is.EqualTo(2));
        Assert.That(session.Personal.Status, Is.EqualTo(PersonalStatus.Available));
        Assert.That(session.Personal.FromPage, Is.True);
    });

    [TestCase(101, 1000, 500, 1)]
    [TestCase(101, 1000, 2000, 3)]
    [TestCase(1000, 1000, 201, 3)]
    [TestCase(1, 1000, 1, 1)]
    [TestCase(1001, 1000, 2000, null)]
    [TestCase(101, 1000, null, null)]
    public void PercentileSelectsAValidBlock(int rank, int primary, int? secondary, int? block) =>
        Assert.That(SecondaryEnricher.PercentileBlock(rank, primary, secondary), Is.EqualTo(block));

    [Test]
    public async Task CancellingPageDuringConfiguredDelayDoesNotSendFallback()
    {
        using var cancellation = new CancellationTokenSource();
        var page = await new Pages().LoadAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map, 2), cancellation.Token);
        var provider = new Secondary();
        var enricher = new SecondaryEnricher(provider, pageChangeDelay: TimeSpan.FromSeconds(1));
        var work = enricher.EnrichAsync(page, _ => { }, false, cancellation.Token, PointsColumns.ScoreSaber,
            retainedRows: null, visualPageChanged: true);
        cancellation.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await work);
        Assert.That(provider.Calls, Is.Zero);
    }

    private sealed class Secondary : ISecondaryScoreProvider
    {
        internal int Calls;
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<SecondaryScore?>(null);
        }
    }

    private sealed class Handler(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(statuses[Calls++]));
    }

    private sealed class Local : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult<PlayerIdentity?>(new PlayerIdentity("Platform", "123", "steam", "123"));
    }

    private sealed class Pages : ILeaderboardProvider
    {
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken)
        {
            var id = query.PageNumber == 1 ? "456" : "123";
            var row = new ScoreRow(new PlayerIdentity("BeatLeader", id, "steam", id), id, "Player",
                query.PageNumber == 1 ? 1 : 11, 100, 0.95, 5, null, null);
            return Task.FromResult(new LeaderboardPage(query, new[] { row }, 20, DateTimeOffset.UtcNow));
        }
    }

    private sealed class PendingPersonal : IPersonalScoreProvider
    {
        internal int Calls;
        internal CancellationToken Token;
        internal readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<SecondaryScore?> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            Token = cancellationToken;
            Entered.TrySetResult(true);
            return Result.Task;
        }
    }
}
