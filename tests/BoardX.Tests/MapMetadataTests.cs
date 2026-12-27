using System.Net;
using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

[SetCulture("ru-RU")]
public sealed class MapMetadataTests
{
    [TestCase("Standard", "11.506705", 11.506705)]
    [TestCase("Lawless", "11.506705", null)]
    [TestCase("Standard", "0", null)]
    [TestCase("Standard", "\"11.5\"", null)]
    public void BeatLeaderStarsRequireMatchingContextAndPositiveNumber(string mode, string stars, double? expected)
    {
        var map = Map();
        var json = $"{{\"song\":{{\"hash\":\"{map.Hash}\"}},\"difficulty\":{{\"difficultyName\":\"ExpertPlus\",\"modeName\":\"{mode}\",\"stars\":{stars}}}}}";
        Assert.That(BeatLeaderProvider.ParseMetadata(map, json).Stars, Is.EqualTo(expected));
    }

    private static MapContext Map() => new(new string('0', 39) + "1", "ExpertPlus", "Standard");

    [Test]
    public void ScoreSaberRefreshDropsCachedPagesWithOldPpApplicability() => CoreTests.OwnerThread.Run(async () =>
    {
        var map = Map();
        var ranked = true;
        var metadataCalls = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Query == "?realmId=2")
            {
                ++metadataCalls;
                return Info(ranked ? "RANKED" : "UNRANKED");
            }
            var scores = JObject.Parse(Fixture("ss-page.json"));
            if (request.RequestUri.Query.Contains("page=2")) scores["metadata"]!["page"] = 2;
            return scores.ToString();
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var session = new LeaderboardSession(new PrimaryLeaderboardProvider(transport));
        var first = new LeaderboardQuery(RatingProvider.ScoreSaber, map);
        var second = new LeaderboardQuery(RatingProvider.ScoreSaber, map, 2);
        await session.ShowAsync(second);
        Assert.That(session.State.Page!.Rows[0].Pp, Is.Not.Null);
        ranked = false;
        await session.ShowAsync(first, refresh: true);
        await session.ShowAsync(second);
        Assert.That(session.State.Page!.Ranking, Is.EqualTo(RankingStatus.Unranked));
        Assert.That(session.State.Page.Rows[0].Pp, Is.Null);
        Assert.That(metadataCalls, Is.EqualTo(2));
    });

    [Test]
    public void SwitchingMapsRejectsLateMetadataAndDoesNotCacheAbandonedPage() => CoreTests.OwnerThread.Run(async () =>
    {
        var first = new LeaderboardQuery(RatingProvider.BeatLeader, Map());
        var second = new LeaderboardQuery(RatingProvider.BeatLeader,
            new MapContext(new string('a', 40), "ExpertPlus", "Standard"));
        var handler = new SwitchingMetadataHandler(first.Map, second.Map, Fixture("bl-page.json"));
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var session = new LeaderboardSession(new PrimaryLeaderboardProvider(transport));
        var abandoned = session.ShowAsync(first);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stalePages = 0;
        session.Changed += state => { if (first.Equals(state.Page?.Query)) ++stalePages; };
        var selected = session.ShowAsync(second);
        handler.Release.SetResult(true);
        await Task.WhenAll(abandoned, selected);
        Assert.That(stalePages, Is.Zero);
        Assert.That(session.State.Page!.Query, Is.EqualTo(second));
        Assert.That(session.State.Page.BeatLeaderStatus, Is.EqualTo(2));
        Assert.That(session.State.MapMetadataPending, Is.False);
        Assert.That(session.CacheCount, Is.EqualTo(1));
        await session.ShowAsync(first);
        Assert.That(handler.FirstMetadataCalls, Is.EqualTo(2));
        Assert.That(session.State.Page!.BeatLeaderStatus, Is.EqualTo(3));
    });

    private sealed class SwitchingMetadataHandler(MapContext first, MapContext second, string scores) : HttpMessageHandler
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int FirstMetadataCalls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (!path.StartsWith("/leaderboard/"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(scores) };
            var map = path.Contains(first.Hash) ? first : second;
            if (map == first && ++FirstMetadataCalls == 1)
            {
                Started.SetResult(true);
                // Model a response that arrives after the caller has requested cancellation.
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            var status = map == first ? 3 : 2;
            var json = $"{{\"song\":{{\"hash\":\"{map.Hash}\"}},\"difficulty\":{{\"difficultyName\":\"ExpertPlus\",\"modeName\":\"Standard\",\"status\":{status}}}}}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void BeatLeaderScoresPublishWhileMetadataIsPending(bool metadataFails) => CoreTests.OwnerThread.Run(async () =>
    {
        var scoresReady = new TaskCompletionSource<LeaderboardPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new AwaitingMetadataHandler(scoresReady.Task, Fixture("bl-page.json"), metadataFails));
        using var transport = new LeaderboardHttpTransport(client);
        var session = new LeaderboardSession(new PrimaryLeaderboardProvider(transport));
        session.Changed += state =>
        {
            if (state.MapMetadataPending && state.Page is { BeatLeaderStatus: null } page) scoresReady.TrySetResult(page);
        };
        await session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map()));
        Assert.That(scoresReady.Task.IsCompletedSuccessfully, Is.True);
        Assert.That(session.State.MapMetadataPending, Is.False);
        Assert.That(session.State.Page!.BeatLeaderStatus, Is.EqualTo(metadataFails ? (int?)null : 3));
        Assert.That(session.State.Page.Rows[0], Is.SameAs(scoresReady.Task.Result.Rows[0]));
    });

    private sealed class AwaitingMetadataHandler(Task<LeaderboardPage> scoresReady, string scores, bool metadataFails) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (!request.RequestUri!.AbsolutePath.StartsWith("/leaderboard/"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(scores) };
            var page = await scoresReady.WaitAsync(token);
            if (metadataFails) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var json = $"{{\"song\":{{\"hash\":\"{page.Map.Hash}\"}},\"difficulty\":{{\"difficultyName\":\"ExpertPlus\",\"modeName\":\"Standard\",\"status\":3}}}}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }
    [Test]
    public void BeatLeaderPagesShareStarsUntilRefresh()
    {
        var metadataCalls = 0;
        var map = Map();
        var otherMap = new MapContext(new string('a', 40), map.Difficulty, map.Mode);
        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/leaderboard/"))
            {
                ++metadataCalls;
                var hash = request.RequestUri.AbsolutePath.Contains(otherMap.Hash) ? otherMap.Hash : map.Hash;
                return $"{{\"song\":{{\"hash\":\"{hash}\"}},\"difficulty\":{{\"difficultyName\":\"ExpertPlus\",\"modeName\":\"Standard\",\"stars\":{metadataCalls},\"status\":{metadataCalls}}}}}";
            }
            var page = JObject.Parse(Fixture("bl-page.json"));
            if (request.RequestUri.Query.Contains("page=2")) page["metadata"]!["page"] = 2;
            return page.ToString();
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var provider = new PrimaryLeaderboardProvider(transport);
        var first = new LeaderboardQuery(RatingProvider.BeatLeader, map);
        var second = new LeaderboardQuery(RatingProvider.BeatLeader, map, 2);
        CoreTests.OwnerThread.Run(async () =>
        {
            var session = new LeaderboardSession(provider);
            await session.ShowAsync(first);
            await session.ShowAsync(second);
            Assert.That(session.State.Page!.BeatLeaderStars, Is.EqualTo(1));
            Assert.That(session.State.Page.BeatLeaderStatus, Is.EqualTo(1));
            Assert.That(metadataCalls, Is.EqualTo(1));
            await session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, otherMap));
            Assert.That(session.State.Page!.BeatLeaderStars, Is.EqualTo(2));
            await session.ShowAsync(first, refresh: true);
            await session.ShowAsync(second);
            Assert.That(session.State.Page!.BeatLeaderStars, Is.EqualTo(3));
            Assert.That(session.State.Page.BeatLeaderStatus, Is.EqualTo(3));
            await session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, otherMap, 2));
            Assert.That(session.State.Page!.BeatLeaderStars, Is.EqualTo(2));
            Assert.That(metadataCalls, Is.EqualTo(3));
        });

    }
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", name));
    private static string Info(string status = "RANKED", JToken? stars = null)
    {
        var root = JObject.Parse(Fixture("ss-info.json"));
        root["realm"]!["leaderboardStatus"] = status;
        if (stars != null) root["realm"]!["stars"] = stars;
        return root.ToString();
    }

    [Test]
    public void RankedStarsKeepProviderContextPrecisionAndMapUnderRussianCulture()
    {
        var info = ScoreSaberRankingStatus.ParseMetadata(Map(), Info(stars: new JValue(7.123456)));
        Assert.That(info.Provider, Is.EqualTo(RatingProvider.ScoreSaber));
        Assert.That(info.Context, Is.EqualTo("realm-2"));
        Assert.That(info.Map, Is.EqualTo(Map()));
        Assert.That(info.RawStatus, Is.EqualTo("RANKED"));
        Assert.That(info.Stars, Is.EqualTo(7.123456));
    }

    [TestCase("UNRANKED", "unranked")]
    [TestCase("QUALIFIED", "qualified")]
    [TestCase("LOVED", "loved")]
    [TestCase("FUTURE_STATUS", "status unknown")]
    public void NonRankedStatusesRemainDistinctAndNeverExposeApplicableStars(string status, string display)
    {
        var info = ScoreSaberRankingStatus.ParseMetadata(Map(), Info(status, new JValue(7.5)));
        Assert.That(info.RawStatus, Is.EqualTo(status));
        Assert.That(info.DisplayStatus, Is.EqualTo(display));
        Assert.That(info.ReportedStars, Is.EqualTo(7.5));
        Assert.That(info.Stars, Is.Null);
    }

    [TestCase("null")]
    [TestCase("-1")]
    [TestCase("\"NaN\"")]
    [TestCase("\"Infinity\"")]
    [TestCase("\"7.5\"")]
    [TestCase("{}")]
    public void InvalidOptionalStarsDoNotDiscardRankingOrPrimaryScores(string stars)
    {
        var info = ScoreSaberRankingStatus.ParseMetadata(Map(), Info(stars: JToken.Parse(stars)));
        Assert.That(info.Ranking, Is.EqualTo(RankingStatus.Ranked));
        Assert.That(info.Stars, Is.Null);
    }

    [Test]
    public void MissingAndZeroStarsAreNotInvented()
    {
        Assert.That(ScoreSaberRankingStatus.ParseMetadata(Map(), Info()).Stars, Is.Null);
        var zero = ScoreSaberRankingStatus.ParseMetadata(Map(), Info(stars: new JValue(0)));
        Assert.That(zero.ReportedStars, Is.Zero);
        Assert.That(zero.Stars, Is.Null);
        Assert.That(zero.Ranking, Is.EqualTo(RankingStatus.Ranked));
    }

    [Test]
    public void MetadataCannotBeAttachedToAnotherProviderOrMap()
    {
        var info = ScoreSaberRankingStatus.ParseMetadata(Map(), Info(stars: new JValue(7.5)));
        Assert.Throws<ArgumentException>(() => new LeaderboardPage(new LeaderboardQuery(RatingProvider.BeatLeader, Map()),
            Array.Empty<ScoreRow>(), 0, DateTimeOffset.UtcNow, metadata: info));
        Assert.Throws<ArgumentException>(() => new LeaderboardPage(new LeaderboardQuery(RatingProvider.ScoreSaber,
            new MapContext(new string('a', 40), "ExpertPlus", "Standard")), Array.Empty<ScoreRow>(), 0, DateTimeOffset.UtcNow, metadata: info));
    }

    [Test]
    public async Task PaginationReusesMetadataWithoutExtraGetAndRefreshInvalidatesIt()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            ++calls;
            if (request.RequestUri!.Query == "?realmId=2") return Info(stars: new JValue(7.123456));
            var page = JObject.Parse(Fixture("ss-page.json"));
            if (request.RequestUri.Query.Contains("page=2")) page["metadata"]!["page"] = 2;
            return page.ToString();
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var metadata = new ScoreSaberRankingStatus(transport);
        var provider = new ScoreSaberProvider(transport, metadata);
        var first = await provider.LoadAsync(new LeaderboardQuery(RatingProvider.ScoreSaber, Map()), CancellationToken.None);
        var second = await provider.LoadAsync(new LeaderboardQuery(RatingProvider.ScoreSaber, Map(), 2), CancellationToken.None);
        Assert.That(calls, Is.EqualTo(3)); // Two scores pages and the existing metadata request.
        Assert.That(second.Metadata, Is.SameAs(first.Metadata));
        Assert.That(second.Metadata!.Stars, Is.EqualTo(7.123456));
        Assert.That(second.Rows[0].Pp, Is.EqualTo(597.374));
        metadata.ClearCache();
        await provider.LoadAsync(new LeaderboardQuery(RatingProvider.ScoreSaber, Map()), CancellationToken.None);
        Assert.That(calls, Is.EqualTo(5));
    }

    [Test, Explicit("One anonymous SS metadata GET to verify status and stars contract.")]
    public async Task LiveMapMetadata()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        var map = new MapContext("9102a2152ed870745006858ea037818f6a1eae81", "ExpertPlus", "Standard");
        var info = await new ScoreSaberRankingStatus(transport).LoadMetadataAsync(map, CancellationToken.None);
        Assert.That(info.Map, Is.EqualTo(map));
        Assert.That(info.Ranking, Is.EqualTo(RankingStatus.Ranked));
        Assert.That(info.Stars, Is.GreaterThan(0));
    }

    private sealed class Handler(Func<HttpRequestMessage, string> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response(request)) });
    }
}
