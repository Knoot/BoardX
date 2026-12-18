using System.Net;
using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class BlockLoadingTests
{
    [Test]
    public void AdjacentVisualPagesReuseOneBlockAndIndexExpiresWithIt() => CoreTests.OwnerThread.Run(async () =>
    {
        var map = new MapContext(new string('a', 40), "Expert", "Standard");
        var now = DateTimeOffset.UtcNow;
        var provider = new Provider(() => now);
        var cache = new LeaderboardBlockCache(now: () => now);
        var session = new LeaderboardSession(provider, now: () => now, blocks: cache);
        var first = new LeaderboardQuery(RatingProvider.BeatLeader, map);
        await session.ShowAsync(first);
        Assert.That(session.State.Page!.Rows.Select(row => row.Rank), Is.EqualTo(Enumerable.Range(1, 10)));
        await session.ShowAsync(new LeaderboardQuery(first.Provider, map, 10));
        Assert.That(session.State.Page!.Rows.Select(row => row.Rank), Is.EqualTo(Enumerable.Range(91, 10)));
        Assert.That(session.State.FromCache, Is.True);
        Assert.That(provider.Pages, Is.EqualTo(new[] { 1 }));

        await session.ShowAsync(new LeaderboardQuery(first.Provider, map, 11));
        Assert.That(session.State.Page!.Rows.Select(row => row.Rank), Is.EqualTo(Enumerable.Range(101, 10)));
        Assert.That(provider.Pages, Is.EqualTo(new[] { 1, 2 }));
        var player = new SecondaryQuery(first.Provider, map, "101");
        Assert.That(cache.FindPlayer(player)?.Rank, Is.EqualTo(101));
        now += TimeSpan.FromMinutes(2);
        Assert.That(cache.FindPlayer(player), Is.Null);

        await session.ShowAsync(first, refresh: true);
        Assert.That(provider.Pages, Is.EqualTo(new[] { 1, 2, 1 }));
    });

    [Test]
    public void JournalCountsRepeatedDisplaysAndConfirmedInternalMatchesByBlock() => CoreTests.OwnerThread.Run(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var journal = new DiagnosticJournal(dir, "0.26.2", "1.40.8") { Mode = BoardRunMode.Normal };
            var map = new MapContext(new string('a', 40), "Expert", "Standard");
            var provider = new Provider(() => DateTimeOffset.UtcNow);
            var blocks = new LeaderboardBlockCache(journal);
            var session = new LeaderboardSession(provider, journal: journal, blocks: blocks);
            var first = new LeaderboardQuery(RatingProvider.BeatLeader, map);
            await session.ShowAsync(first);
            await session.ShowAsync(first.WithPage(2));
            await session.ShowAsync(first);
            var player = blocks.FindPlayer(new SecondaryQuery(first.Provider, map, "30"), purpose: "youCandidate")!;
            blocks.ConfirmRow(player, "youMatch");
            var secondary = blocks.FindPlayer(new SecondaryQuery(first.Provider, map, "31"))!;
            blocks.ConfirmRow(secondary, "enrichmentMatch");
            blocks.Clear();
            await journal.FinishAsync();
            var records = Directory.GetFiles(dir).SelectMany(File.ReadLines).Select(JObject.Parse)
                .Where(row => row.Value<string>("kind") == "block").ToArray();
            Assert.That(provider.Pages, Is.EqualTo(new[] { 1 }));
            Assert.That(records.Select(row => row["data"]!.Value<long>("block")).Distinct().Count(), Is.EqualTo(1));
            Assert.That(records.Where(row => row.Value<string>("detail") == "display").Select(row => row["data"]!.Value<int>("visualPage")),
                Is.EqualTo(new[] { 1, 2, 1 }));
            var ended = records.Single(row => row.Value<string>("detail") == "ended")["data"]!;
            Assert.That(ended.Value<int>("displays"), Is.EqualTo(3));
            Assert.That(ended.Value<int>("uniquePages"), Is.EqualTo(2));
            Assert.That(ended.Value<int>("uniqueRecords"), Is.EqualTo(22));
            Assert.That(ended.Value<int>("internalOnly"), Is.EqualTo(2));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    });

    [Test]
    public void SecondaryTopBlockIsReusableAsPrimaryAndRelativeUsesItsAnchor() => CoreTests.OwnerThread.Run(async () =>
    {
        var map = new MapContext(new string('a', 40), "Expert", "Standard");
        var response = JObject.Parse(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "bl-page.json")));
        response["metadata"]!["itemsPerPage"] = 100;
        var anchor = response["data"]![0]!.Value<string>("playerId")!;
        var handler = new ReplyHandler(response.ToString());
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var blocks = new LeaderboardBlockCache();
        var secondary = new RestSecondaryProvider(transport, checkScoreSaberMetadata: false, blocks: blocks);
        var key = RatingMapKey.For(RatingProvider.BeatLeader, map);
        var metadata = new RatingMapMetadata(key, MapRanking.Ranked, "Ranked", 5, false, DateTimeOffset.UtcNow);
        var token = CancellationToken.None;
        await secondary.LoadTopAsync(metadata, token);
        var visual = await blocks.LoadVisualAsync(new LeaderboardQuery(key.Provider, map), new BeatLeaderProvider(transport), token);
        Assert.That(handler.Urls, Has.Count.EqualTo(1));
        Assert.That(visual.Rows[0].Player.ProfileId, Is.EqualTo(anchor));
        var relative = await secondary.LoadRelativeAsync(metadata, anchor, token);
        Assert.That(relative.Received, Is.EqualTo(visual.Rows.Count));
        Assert.That(handler.Urls[1].AbsolutePath, Does.EndWith("/global/around"));
        Assert.That(handler.Urls[1].Query, Does.Contain("count=100"));
        Assert.That(handler.Urls[1].Query, Does.Contain("player=" + anchor));
    });

    private sealed class ReplyHandler(string json) : HttpMessageHandler
    {
        internal List<Uri> Urls { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Urls.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Test]
    public async Task SlowProviderDoesNotBlockAnotherOrOvertakeSameProvider()
    {
        using var handler = new GateHandler();
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client, parallelProviders: true);
        const string url = "https://example.invalid/data";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var first = transport.GetAsync(RatingProvider.BeatLeader, url, deadline.Token);
        await handler.Entered.Task.WaitAsync(deadline.Token);
        var same = transport.GetAsync(RatingProvider.BeatLeader, url, deadline.Token);
        try
        {
            await transport.GetAsync(RatingProvider.ScoreSaber, url, deadline.Token);
            Assert.That(same.IsCompleted, Is.False);
        }
        finally
        {
            handler.Release.TrySetResult(true);
            await Task.WhenAll(first, same);
        }
    }

    private sealed class Provider(Func<DateTimeOffset> now) : ILeaderboardProvider
    {
        internal List<int> Pages { get; } = new();
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token)
        {
            Assert.That(query.PageSize, Is.EqualTo(100));
            Pages.Add(query.PageNumber);
            var rows = Enumerable.Range((query.PageNumber - 1) * 100 + 1, 100).Select(rank =>
                new ScoreRow(new PlayerIdentity(query.ProviderName, rank.ToString()), rank.ToString(), "Player", rank,
                    100, 0.95, 5, null, null)).ToArray();
            return Task.FromResult(new LeaderboardPage(query, rows, 200, now()));
        }
    }

    private sealed class GateHandler : HttpMessageHandler
    {
        internal readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Entered.TrySetResult(true)) await Release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }
}
