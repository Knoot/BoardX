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

    [TestCase(LeaderboardScope.Global)]
    [TestCase(LeaderboardScope.Country)]
    public void YouFindsPlayerInAnotherCachedBlockWithItsOriginalAge(LeaderboardScope scope) => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var original = now;
        var provider = new Pages(() => now);
        var blocks = new LeaderboardBlockCache(now: () => now);
        var token = CancellationToken.None;
        await blocks.LoadAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map, 2, 100), provider, token);
        now += TimeSpan.FromSeconds(100);
        var page = await provider.LoadAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map, 1, scope, "US", "123"), token);
        var personal = new PendingPersonal();
        var loader = new PersonalScoreLoader(new Local(), personal, now: () => now, blocks: blocks);
        var result = await loader.LoadAsync(page, false, token);
        Assert.That(result.FromPage, Is.False);
        Assert.That(result.Score?.Player.ProfileId, Is.EqualTo("123"));
        Assert.That(result.Score?.RetrievedAt, Is.EqualTo(original));
        Assert.That(personal.Calls, Is.Zero);
        now += TimeSpan.FromSeconds(20);
        Assert.That(loader.CanReuse(page, result), Is.False);
    });

    [TestCase("show")]
    [TestCase("handoff")]
    [TestCase("columns")]
    public void FreshPageNeverRestoresExpiredEmbeddedYou(string action) => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var provider = new Pages(() => now, embedded: true);
        var personal = new PendingPersonal();
        var blocks = new LeaderboardBlockCache(now: () => now);
        var loader = new PersonalScoreLoader(new Local(), personal, now: () => now, blocks: blocks);
        var session = new LeaderboardSession(provider, () => now, personal: loader, blocks: blocks);
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, Map);
        await session.ShowAsync(query);
        Assert.That(session.Personal?.EmbeddedPersonal, Is.Not.Null);
        var original = session.Personal!.Score;
        now += TimeSpan.FromSeconds(100);
        var next = query.WithPage(11);
        await session.ShowAsync(next);
        var page = session.State.Page;
        Assert.That(session.Personal?.Score, Is.SameAs(original));
        Assert.That(session.CanUsePersonal(session.Personal!), Is.True);
        now += TimeSpan.FromSeconds(25);
        Assert.That(session.HasFreshPage(next), Is.True);
        Assert.That(session.CanUsePersonal(session.Personal!), Is.False);
        var seen = new List<PersonalScoreSnapshot>();
        session.PersonalChanged += seen.Add;
        var renewal = action switch
        {
            "show" => session.ShowAsync(next),
            "handoff" => session.CheckDisplayedPersonal(),
            _ => session.SetPointsColumnsAsync(PointsColumns.None)
        };
        await personal.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(session.Personal?.Status, Is.EqualTo(PersonalStatus.Loading));
        Assert.That(session.State.Page, Is.SameAs(page));
        personal.Result.SetResult(new SecondaryScore(new(RatingProvider.BeatLeader, Map, "123"),
            new("BeatLeader", "123", "steam"), "789", 200, 0.9, 10, null, null, retrievedAt: now));
        await renewal;
        Assert.That(seen.Select(value => value.Score), Does.Not.Contain(original));
        Assert.That(session.Personal?.Score?.ScoreId, Is.EqualTo("789"));
        Assert.That(provider.Calls, Is.EqualTo(2));
        Assert.That(personal.Calls, Is.EqualTo(1));
    });

    [TestCase(119, true)]
    [TestCase(120, false)]
    [TestCase(-1, false)]
    public void PositiveYouUsesSourceAgeAtStrictBoundaries(int age, bool usable) => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var page = await new Pages(() => now).LoadAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map), default);
        var personal = new PendingPersonal();
        personal.Result.SetResult(new SecondaryScore(new(RatingProvider.BeatLeader, Map, "123"),
            new("BeatLeader", "123", "steam"), "789", 200, 0.9, 10, null, null, retrievedAt: now));
        var loader = new PersonalScoreLoader(new Local(), personal, now: () => now);
        var first = await loader.LoadAsync(page, false, default);
        now += TimeSpan.FromSeconds(age);
        Assert.That(loader.CanReuse(page, first), Is.EqualTo(usable));
    });

    [Test]
    public void CompletedTaskDoesNotExtendTheAgeOfCachedPersonal() => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var original = now;
        var provider = new Pages(() => now, embedded: false, alwaysOther: true);
        var personal = new PendingPersonal();
        SecondaryScore Score(string id) => new(new(RatingProvider.BeatLeader, Map, "123"),
            new("BeatLeader", "123", "steam"), id, 200, 0.9, 10, null, null, retrievedAt: now);
        personal.Result.SetResult(Score("789"));
        var loader = new PersonalScoreLoader(new Local(), personal, now: () => now);
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, Map);
        await loader.LoadAsync(await provider.LoadAsync(query, default), false, default);
        now += TimeSpan.FromSeconds(115);
        var session = new LeaderboardSession(provider, () => now, personal: loader);
        await session.ShowAsync(query);
        Assert.That(session.Personal?.FromCache, Is.True);
        Assert.That(session.Personal?.Score?.RetrievedAt, Is.EqualTo(original));
        personal.Result = new();
        now += TimeSpan.FromSeconds(15);
        personal.Result.SetResult(Score("790"));
        await session.ShowAsync(query);
        Assert.That(session.Personal?.Score?.ScoreId, Is.EqualTo("790"));
        Assert.That(personal.Calls, Is.EqualTo(2));
        Assert.That(provider.Calls, Is.EqualTo(2));
    });

    [TestCase(false)]
    [TestCase(true)]
    public void NewOwnerDuringFirstPersonalGetsOneResolutionOnTheVisiblePage(bool notify) => CoreTests.OwnerThread.Run(async () =>
    {
        var source = new Local();
        var provider = new Pages(alwaysOther: true);
        var personal = new PendingPersonal();
        var loader = new PersonalScoreLoader(source, personal) { CurrentOwner = () => source.Id };
        var session = new LeaderboardSession(provider, personal: loader);
        var first = personal.Result;
        var load = session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map));
        await personal.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        personal.Result = new();
        source.Id = "321";
        if (notify) session.NotifyIdentityChanged();
        else Assert.That(loader.IsCurrent(new("Platform", "123", "steam")), Is.False);
        first.SetResult(new(new(RatingProvider.BeatLeader, Map, "123"), new("BeatLeader", "123", "steam"),
            "789", 100, 0.9, null, null, null));
        personal.Result.SetResult(new(new(RatingProvider.BeatLeader, Map, "321"), new("BeatLeader", "321", "steam"),
            "790", 100, 0.9, null, null, null));
        await load;
        await session.DrainAsync();
        Assert.That(session.Personal?.Score?.ScoreId, Is.EqualTo("790"));
        Assert.That(personal.Calls, Is.EqualTo(2));
        Assert.That(provider.Calls, Is.EqualTo(1));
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
        internal string Id = "123";
        public Task<PlayerIdentity?> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult<PlayerIdentity?>(new PlayerIdentity("Platform", Id, "steam", Id));
    }

    private sealed class Pages(Func<DateTimeOffset>? now = null, bool embedded = false, bool alwaysOther = false) : ILeaderboardProvider
    {
        internal int Calls;
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            var at = now?.Invoke() ?? DateTimeOffset.UtcNow;
            var id = query.PageNumber == 1 || embedded || alwaysOther ? "456" : "123";
            var row = new ScoreRow(new PlayerIdentity("BeatLeader", id, "steam", id), id, "Player",
                query.PageNumber == 1 ? 1 : 11, 100, 0.95, 5, null, null);
            var page = new LeaderboardPage(query, new[] { row }, embedded ? 220 : 20, at);
            if (embedded && query.PageNumber == 1)
                page.EmbeddedPersonal = new(query, new ScoreRow(new("BeatLeader", "123", "steam"), "778", "Player", 158, 100,
                    0.95, 5, null, null), at);
            return Task.FromResult(page);
        }
    }

    private sealed class PendingPersonal : IPersonalScoreProvider
    {
        internal int Calls;
        internal CancellationToken Token;
        internal readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<SecondaryScore?> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            Token = cancellationToken;
            Entered.TrySetResult(true);
            return Result.Task;
        }
    }
}
