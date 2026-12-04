using System.Net;
using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

// Exercise primary, personal and secondary together, using Unity's owner-thread continuation model.
// Counts are local provider calls, not a frame-time or GC benchmark and not public HTTP traffic.
public sealed class LifecycleStressTests
{
    private static LeaderboardQuery Query(int i) => new(i % 2 == 0 ? RatingProvider.BeatLeader : RatingProvider.ScoreSaber,
        new MapContext((i / 2 + 1).ToString("x40"), i % 4 < 2 ? "Expert" : "ExpertPlus", "Standard"), i % 3 + 1);
    private static LeaderboardPage Page(LeaderboardQuery query) => new(query,
        Enumerable.Range(1, 10).Select(i => new ScoreRow(new PlayerIdentity(query.ProviderName, "player-" + i),
            "score-" + i, "Fixture", (query.PageNumber - 1) * 10 + i, 100000 - i, .95, 123, "time", "")).ToArray(),
        100, DateTimeOffset.UtcNow);
    private static SecondaryScore Score(SecondaryQuery query) => new(query,
        new PlayerIdentity(query.Provider.ToString(), query.PlayerId), "secondary", 99000, .94, 100, "time", "", rank: 51);

    private sealed class Local : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken token) => Task.FromResult<PlayerIdentity?>(new("Platform", "local"));
    }
    private sealed class Primary : ILeaderboardProvider
    {
        public int Calls;
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token)
        { ++Calls; return Task.FromResult(Page(query)); }
    }
    private sealed class Scores : ISecondaryScoreProvider, IPersonalScoreProvider
    {
        public int Calls;
        public Func<SecondaryQuery, Task<SecondaryScore?>> Load = query => Task.FromResult<SecondaryScore?>(Score(query));
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) { ++Calls; return Load(query); }
    }

    [Test]
    public void FiveHundredWarmSwitchesReuseAllThreeCachesWithoutProviderCalls() => CoreTests.OwnerThread.Run(async () =>
    {
        var primary = new Primary(); var secondary = new Scores(); var personal = new Scores();
        var enricher = new SecondaryEnricher(secondary);
        var own = new PersonalScoreLoader(new Local(), personal);
        var session = new LeaderboardSession(primary, enricher: enricher, personal: own);
        var queries = Enumerable.Range(0, 8).Select(Query).ToArray();
        var pages = new Dictionary<LeaderboardQuery, LeaderboardPage>();
        foreach (var query in queries)
        {
            await session.ShowAsync(query);
            pages.Add(query, session.State.Page!);
        }
        Assert.That(primary.Calls, Is.EqualTo(8));
        Assert.That(secondary.Calls, Is.EqualTo(132));
        Assert.That(personal.Calls, Is.EqualTo(8));
        for (var i = 0; i < 500; ++i)
        {
            var query = queries[i % queries.Length];
            await session.ShowAsync(query);
            Assert.That(session.State.Page, Is.SameAs(pages[query]));
            Assert.That(session.State.FromCache, Is.True);
            Assert.That(session.Enrichment!.Page, Is.SameAs(session.State.Page));
            Assert.That(session.Enrichment.Rows.All(row => row.OtherRating.FromCache && row.AccSaber.FromCache), Is.True);
            Assert.That(session.Personal!.Page, Is.SameAs(session.State.Page));
            Assert.That(session.Personal.FromCache, Is.True);
            Assert.That(session.Personal.Secondary!.OtherRating.FromCache, Is.True);
            Assert.That(session.Personal.Secondary.AccSaber.FromCache, Is.True);
            Assert.That(session.PendingCount, Is.Zero);
        }
        Assert.That(primary.Calls, Is.EqualTo(8));
        Assert.That(secondary.Calls, Is.EqualTo(132));
        Assert.That(personal.Calls, Is.EqualTo(8));
        Assert.That(session.CacheCount, Is.EqualTo(8));
        Assert.That(enricher.CacheCount, Is.EqualTo(132));
        Assert.That(own.CacheCount, Is.EqualTo(8));
        session.Hide(); session.ClearCache(); await session.DrainAsync();
        Assert.That(session.CacheCount + enricher.CacheCount + own.CacheCount, Is.Zero);
    });

    [Test]
    public void RepeatedHideAndDrainRejectBothLatePersonalAndSecondaryResponses() => CoreTests.OwnerThread.Run(async () =>
    {
        var primary = new Primary(); var secondary = new Scores(); var personal = new Scores();
        var enricher = new SecondaryEnricher(secondary);
        var own = new PersonalScoreLoader(new Local(), personal);
        var session = new LeaderboardSession(primary, enricher: enricher, personal: own);
        var hidden = false; var lateEvents = 0;
        session.Changed += _ => { if (hidden) ++lateEvents; };
        session.EnrichmentChanged += _ => { if (hidden) ++lateEvents; };
        session.PersonalChanged += _ => { if (hidden) ++lateEvents; };
        for (var i = 0; i < 20; ++i)
        {
            hidden = false;
            var secondaryStarted = new TaskCompletionSource<SecondaryQuery>();
            var personalStarted = new TaskCompletionSource<SecondaryQuery>();
            var secondaryResponse = new TaskCompletionSource<SecondaryScore?>();
            var personalResponse = new TaskCompletionSource<SecondaryScore?>();
            secondary.Load = q => { secondaryStarted.SetResult(q); return secondaryResponse.Task; };
            personal.Load = q => { personalStarted.SetResult(q); return personalResponse.Task; };
            var load = session.ShowAsync(Query(i));
            var secondaryQuery = await secondaryStarted.Task;
            var personalQuery = await personalStarted.Task;
            session.Hide(); session.ClearCache(); hidden = true;
            secondaryResponse.SetResult(Score(secondaryQuery));
            personalResponse.SetResult(Score(personalQuery));
            await load; await session.DrainAsync();
            Assert.That(session.PendingCount, Is.Zero);
            Assert.That(session.CacheCount + enricher.CacheCount + own.CacheCount, Is.Zero);
        }
        Assert.That(lateEvents, Is.Zero);
        Assert.That(primary.Calls, Is.EqualTo(20));
        Assert.That(secondary.Calls, Is.EqualTo(20));
        Assert.That(personal.Calls, Is.EqualTo(20));
    });

    [Test]
    public async Task CancellingQueuedRequestsAcrossProvidersDoesNotStartHttpOrLoseGate()
    {
        var handler = new BlockingHandler();
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var first = transport.GetAsync(RatingProvider.BeatLeader, "https://fixture.invalid/first", CancellationToken.None);
        await handler.Started.Task;
        using var cancellation = new CancellationTokenSource();
        var queued = Enumerable.Range(0, 99).Select(i => transport.GetAsync((RatingProvider)(i % 3),
            "https://fixture.invalid/queued", cancellation.Token)).ToArray();
        cancellation.Cancel();
        foreach (var task in queued)
            try { await task; Assert.Fail("Cancelled queued request completed successfully."); }
            catch (OperationCanceledException) { }
        Assert.That(handler.Calls, Is.EqualTo(1));
        handler.Release.SetResult(true);
        await first;
        await transport.GetAsync(RatingProvider.AccSaberReloaded, "https://fixture.invalid/after", CancellationToken.None);
        Assert.That(handler.Calls, Is.EqualTo(2));
        Assert.That(handler.MaximumActive, Is.EqualTo(1));
    }
    private sealed class BlockingHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource<bool> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls; public int MaximumActive; private int _active;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            MaximumActive = Math.Max(MaximumActive, Interlocked.Increment(ref _active));
            try { Started.TrySetResult(true); await Release.Task.WaitAsync(token); return new(HttpStatusCode.OK) { Content = new StringContent("{}") }; }
            finally { Interlocked.Decrement(ref _active); }
        }
    }
}
