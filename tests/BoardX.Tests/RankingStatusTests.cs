using System.Net;
using BoardX.Core;
using Newtonsoft.Json;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class RankingStatusTests
{
    private static MapContext Map() => new("0000000000000000000000000000000000000001", "ExpertPlus", "Standard");
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", name));
    private static string Info(string status) => Fixture("ss-info.json").Replace("RANKED", status);

    [Test]
    public void DefaultRealmCanOnlySupplyUnrankedStatus()
    {
        var root = ScoreJson.Read(Info("RANKED"));
        root["realm"]!["realmId"] = 1;
        Assert.Throws<JsonException>(() => ScoreSaberRankingStatus.ParseMetadata(Map(), root));
        root["realm"]!["leaderboardStatus"] = "UNRANKED";
        var unranked = ScoreSaberRankingStatus.ParseMetadata(Map(), root);
        Assert.That(unranked.Ranking, Is.EqualTo(RankingStatus.Unranked));
        Assert.That(unranked.RealmId, Is.EqualTo(1));
        Assert.That(unranked.Stars, Is.Null);
        root["realm"]!["realmId"] = null;
        Assert.Throws<JsonException>(() => ScoreSaberRankingStatus.ParseMetadata(Map(), root));
    }

    [Test]
    public async Task ConcurrentColdMetadataSharesCacheAndCancellingAWaiterDoesNotCancelOwner()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var client = new HttpClient(new Handler(async (_, token) =>
        {
            Interlocked.Increment(ref calls); started.TrySetResult(true);
            await release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Info("RANKED")) };
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var metadata = new ScoreSaberRankingStatus(transport);
        var first = metadata.LoadAsync(Map(), CancellationToken.None);
        await started.Task;
        using var cancellation = new CancellationTokenSource();
        var cancelled = metadata.LoadAsync(Map(), cancellation.Token);
        var second = metadata.LoadAsync(Map(), CancellationToken.None);
        cancellation.Cancel();
        Assert.ThrowsAsync<OperationCanceledException>(async () => await cancelled);
        release.SetResult(true);
        Assert.That(await first, Is.EqualTo(RankingStatus.Ranked));
        Assert.That(await second, Is.EqualTo(RankingStatus.Ranked));
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public async Task ClearCacheDoesNotAllowAnAlreadyRunningMetadataResponseToRepopulateIt()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var client = new HttpClient(new Handler(async (_, token) =>
        {
            if (Interlocked.Increment(ref calls) == 1) { started.TrySetResult(true); await release.Task.WaitAsync(token); }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Info("RANKED")) };
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var metadata = new ScoreSaberRankingStatus(transport);
        var first = metadata.LoadAsync(Map(), CancellationToken.None);
        await started.Task;
        metadata.ClearCache();
        release.SetResult(true);
        await first;
        await metadata.LoadAsync(Map(), CancellationToken.None);
        Assert.That(calls, Is.EqualTo(2));
    }

    [TestCase("RANKED", RankingStatus.Ranked)]
    [TestCase("UNRANKED", RankingStatus.Unranked)]
    [TestCase("QUALIFIED", RankingStatus.Unranked)]
    [TestCase("LOVED", RankingStatus.Unranked)]
    [TestCase("FUTURE_STATUS", RankingStatus.Unknown)]
    public void UsesRealmStatusRatherThanInferringFromPp(string status, RankingStatus expected) =>
        Assert.That(ScoreSaberRankingStatus.Parse(Map(), Info(status)), Is.EqualTo(expected));

    [Test]
    public void WrongMapStatusIsNeverAppliedToAnotherMap() =>
        Assert.Throws<JsonException>(() => ScoreSaberRankingStatus.Parse(new MapContext(new string('a', 40), "ExpertPlus", "Standard"), Info("RANKED")));

    [Test]
    public async Task UnrankedSecondarySkipsPersonalRequestsAndCachesStatusOncePerMap()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            ++calls;
            Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo($"https://scoresaber.com/api/v2/leaderboards/hash/{Map().Hash}/SoloStandard/9?realmId=2"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Info("UNRANKED")) });
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var status = new ScoreSaberRankingStatus(transport);
        var provider = new RestSecondaryProvider(transport, status);
        for (var i = 0; i < 10; ++i)
        {
            var error = Assert.ThrowsAsync<ProviderException>(async () => await provider.LoadAsync(
                new SecondaryQuery(RatingProvider.ScoreSaber, Map(), (76561198000000001L + i).ToString()), CancellationToken.None));
            Assert.That(error!.Unranked, Is.True);
        }
        Assert.That(calls, Is.EqualTo(1));
        status.ClearCache();
        Assert.ThrowsAsync<ProviderException>(async () => await provider.LoadAsync(new SecondaryQuery(RatingProvider.ScoreSaber, Map(), "1"), CancellationToken.None));
        Assert.That(calls, Is.EqualTo(2));
        await Task.CompletedTask;
    }

    [TestCase("UNRANKED", RankingStatus.Unranked)]
    [TestCase("NEW_STATUS", RankingStatus.Unknown)]
    public async Task PrimaryKeepsScoresAndOrderButDoesNotShowPpWithoutRankedStatus(string status, RankingStatus expected)
    {
        using var client = new HttpClient(new Handler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/scores") ? Fixture("ss-page.json") : Info(status)) })));
        using var transport = new LeaderboardHttpTransport(client);
        var page = await new ScoreSaberProvider(transport).LoadAsync(new LeaderboardQuery(RatingProvider.ScoreSaber, Map()), CancellationToken.None);
        Assert.That(page.Ranking, Is.EqualTo(expected));
        Assert.That(page.Rows.Select(row => row.Rank), Is.EqualTo(new[] { 1, 2 }));
        Assert.That(page.Rows[0].ModifiedScore, Is.EqualTo(2215218));
        Assert.That(page.Rows.All(row => !row.Pp.HasValue), Is.True);
    }

    [Test]
    public async Task MetadataFailureDoesNotDiscardPrimaryPage()
    {
        using var client = new HttpClient(new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/scores")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture("ss-page.json")) }
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));
        using var transport = new LeaderboardHttpTransport(client);
        var page = await new ScoreSaberProvider(transport).LoadAsync(new LeaderboardQuery(RatingProvider.ScoreSaber, Map()), CancellationToken.None);
        Assert.That(page.Rows, Has.Count.EqualTo(2));
        Assert.That(page.Ranking, Is.EqualTo(RankingStatus.Unknown));
        Assert.That(page.Rows[0].Pp, Is.Null);
    }

    [Test]
    public void UnrankedEnrichmentHasItsOwnStatusAndIsNotANumericZero() => CoreTests.OwnerThread.Run(async () =>
    {
        using var client = new HttpClient(new Handler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(request.RequestUri!.Host == "scoresaber.com" ? Info("UNRANKED") : Fixture("as-score.json")) })));
        using var transport = new LeaderboardHttpTransport(client);
        var row = new ScoreRow(new PlayerIdentity("BeatLeader", "76561198000000001"), "1", "Fixture", 1, 100000, 1, 100, null, null);
        var page = new LeaderboardPage(new LeaderboardQuery(RatingProvider.BeatLeader, Map()), new[] { row }, 1, DateTimeOffset.UtcNow);
        EnrichmentSnapshot? snapshot = null;
        await new SecondaryEnricher(new RestSecondaryProvider(transport)).EnrichAsync(page, next => snapshot = next, false, CancellationToken.None);
        Assert.That(snapshot!.Rows[0].OtherRating.Status, Is.EqualTo(SecondaryStatus.Unranked));
        Assert.That(snapshot.Rows[0].OtherRating.Score, Is.Null);
        Assert.That(snapshot.Rows[0].AccSaber.Status, Is.EqualTo(SecondaryStatus.Available));
        Assert.That(page.Rows[0], Is.SameAs(row));
    });

    [Test, Explicit("One metadata GET for the map reported in the UI regression.")]
    public async Task LiveUnrankedScoreSaber()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        var status = await new ScoreSaberRankingStatus(transport).LoadAsync(
            new MapContext("1cc0ccb40969d5bdf1631930cb3119f4f89c3722", "Easy", "Standard"), CancellationToken.None);
        Assert.That(status, Is.EqualTo(RankingStatus.Unranked));
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token); }
}
