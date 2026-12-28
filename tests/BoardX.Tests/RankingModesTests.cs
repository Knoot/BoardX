using System.Net;
using BoardX.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class RankingModesTests
{
    private static MapContext Map(string bl = "general", int ss = 2) =>
        new(new string('a', 40), "ExpertPlus", "Standard", new(bl, ss));

    [Test]
    public void ContextOptionsPreserveRealmAndRoundTripWithoutSharingQueries()
    {
        string[] keys = ["general", "standard", "fs", "sf", "nopause", "golf", "scpm", "ss", "bfs", "bsf", "dnc"];
        int[] ids = [2, 4, 8192, 16384, 8, 16, 32, 4096, 32768, 65536, 2048];
        var options = new RankingModes("golf", 1).ContextOptions();
        Assert.That(options.Length, Is.EqualTo(keys.Length));
        Assert.That(options.Select(m => m.ContextName), Is.Unique);
        Assert.That(options.Select(m => m.ScoreSaber), Is.All.EqualTo(1));
        var pages = new HashSet<LeaderboardQuery>();
        var scores = new HashSet<SecondaryQuery>();
        for (var i = 0; i < keys.Length; ++i)
        {
            var modes = options[i];
            Assert.That(modes.BeatLeader, Is.EqualTo(keys[i]));
            Assert.That(modes.ContextId, Is.EqualTo(ids[i]));
            var map = Map(modes.BeatLeader, modes.ScoreSaber);
            Assert.That(JsonConvert.DeserializeObject<MapContext>(JsonConvert.SerializeObject(map)), Is.EqualTo(map));
            Assert.That(map.SameDifficulty(Map()), Is.True);
            Assert.That(pages.Add(new(RatingProvider.BeatLeader, map)), Is.True);
            Assert.That(scores.Add(new(RatingProvider.BeatLeader, map, "123")), Is.True);
            Assert.That(ShadowNavigation.FromBeatLeader(map, null, keys[i], "global", 3)?.Query.Context, Is.EqualTo(keys[i]));
        }
        Assert.That(new RankingModes("bad/path", 77), Is.EqualTo(RankingModes.Default));
        foreach (var mode in options)
        {
            var realms = mode.RealmOptions();
            Assert.That(realms.Select(m => m.RealmName), Is.EqualTo(new[] { "Default", "PPv3" }));
            Assert.That(realms, Is.EqualTo(new[] { mode, new RankingModes(mode.BeatLeader, 2) }));
        }
        Assert.That(Map("general", 1), Is.Not.EqualTo(Map()));
        Assert.That(new LeaderboardQuery(RatingProvider.ScoreSaber, Map("fs", 1)).SameSelection(
            new(RatingProvider.ScoreSaber, Map("fs", 2))), Is.False);
    }

    [Test]
    public void DefaultRealmIsIsolatedFromPpv3()
    {
        var map = Map("general", 1);
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, map);
        Assert.That(ScoreSaberProvider.MetadataUrl(map), Does.EndWith("?realmId=1"));
        Assert.That(ScoreSaberProvider.ScoresPath(query.WithPage(2)), Does.EndWith("&realmId=1"));
        Assert.That(ScoreSaberReadQuery.ForCombined(query, 2), Is.Null);
        Assert.That(ScoreSaberReadQuery.ForCombined(query, 1)?.Path, Does.EndWith("&realmId=1&includePlayerScore=true"));
        var json = new JObject
        {
            ["map"] = new JObject { ["hash"] = map.Hash },
            ["difficulty"] = new JObject { ["difficulty"] = 9, ["gameMode"] = "SoloStandard" },
            ["id"] = 283461, ["maxScore"] = 1024995,
            ["realm"] = new JObject { ["realmId"] = 1, ["leaderboardStatus"] = "RANKED", ["stars"] = 7.2, ["positiveModifiers"] = false }
        }.ToString();
        Assert.That(ScoreSaberRankingStatus.ParseMetadata(map, json).SupportsFriends, Is.True);
        Assert.Throws<JsonException>(() => ScoreSaberRankingStatus.ParseMetadata(Map(), json));
        var key = RatingMapKey.For(RatingProvider.ScoreSaber, map);
        var rating = RestRatingMetadataProvider.Parse(key, json)!;
        Assert.That(rating.Key.Context, Is.EqualTo("realm-1"));
        Assert.That(LocalPoints.SupportsCurve(rating), Is.False);
        var row = new ScoreRow(new("BeatLeader", "123"), "12", "Test", 1, 1006723, .98217356, null, null, "",
            matchFields: new(1006723, null, null));
        Assert.That(LocalPoints.Estimate(rating, row), Is.EqualTo(509.687).Within(.001));
    }

    [Test]
    public async Task PersonalAndProfileFollowSelectedModes()
    {
        var map = Map("fs", 1);
        var urls = new List<string>();
        using var client = new HttpClient(new Handler(uri =>
        {
            urls.Add(uri.PathAndQuery);
            if (uri.AbsolutePath.StartsWith("/v3/"))
                return """{"metadata":{"page":1,"itemsPerPage":10,"total":0},"data":[]}""";
            if (uri.AbsolutePath.StartsWith("/player/"))
                return """{"id":"123","name":"Test","country":"US","rank":5,"pp":400}""";
            if (uri.AbsolutePath.EndsWith("/basic"))
                return """{"id":"123","country":"US","stats":{"realmId":1,"realmName":"Default","rank":3,"totalPP":200}}""";
            if (uri.AbsolutePath.StartsWith("/score/"))
                return """{"id":10,"playerId":"123","modifiedScore":100,"accuracy":0.97,"pp":100,"validForGeneral":false,"validContexts":8192}""";
            return """{"id":11,"player":{"id":"123"},"rank":3,"modifiedScore":100,"accuracy":0.97,"pp":99}""";
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var bl = new BeatLeaderProvider(transport);
        await bl.LoadAsync(new(RatingProvider.BeatLeader, map), default);
        var provider = new RestSecondaryProvider(transport, checkScoreSaberMetadata: false);
        Assert.That((await provider.LoadAsync(new(RatingProvider.BeatLeader, map, "123"), default))?.Points, Is.EqualTo(100));
        Assert.ThrowsAsync<ProviderException>(() => provider.LoadAsync(new(RatingProvider.BeatLeader, Map("sf"), "123"), default));
        Assert.That((await provider.LoadAsync(new(RatingProvider.ScoreSaber, map, "123"), default))?.Points, Is.EqualTo(99));
        var profiles = new PlayerProfileService(transport);
        profiles.SetAccount("123");
        profiles.SetModes(map.Modes);
        var profile = await profiles.GetAsync(RatingProvider.BeatLeader, "123", PlayerProfileRequest.Open, default);
        Assert.That(profile.Context, Is.EqualTo("Faster Song"));
        var ss = await profiles.GetAsync(RatingProvider.ScoreSaber, "123", PlayerProfileRequest.Open, default);
        Assert.That(ss.Total, Is.EqualTo(200));
        Assert.That(urls[0], Does.Contain("/fs/global/page?"));
        Assert.That(urls[1], Does.EndWith("?leaderboardContext=8192"));
        Assert.That(urls[3], Does.EndWith("?realmId=1"));
        Assert.That(urls[4], Does.EndWith("&leaderboardContext=8192"));
        Assert.That(urls[5], Does.EndWith("?realmId=1"));
        profiles.SetModes(new("fs", 2));
        Assert.That(profiles.Peek(RatingProvider.ScoreSaber, "123"), Is.Null);
        Assert.That(profiles.Peek(RatingProvider.BeatLeader, "123"), Is.EqualTo(profile));
    }

    [Test]
    public void SpeedContextUsesOwnStars()
    {
        var normal = new BeatLeaderSkillRatings(5, 4, 3, 2);
        var ratings = new BeatLeaderMapRatings(3, normal, null, normal with { Stars = 8 }, null, null);
        var metadata = new RatingMapMetadata(RatingMapKey.For(RatingProvider.BeatLeader, Map("fs")), MapRanking.Ranked,
            "Ranked", 5, false, default, BeatLeader: ratings);
        Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, default)?.Stars, Is.EqualTo(8));
    }

    [TestCase(RatingProvider.ScoreSaber)]
    [TestCase(RatingProvider.BeatLeader)]
    public void LateResponseCannotRestoreOldMode(RatingProvider provider) => CoreTests.OwnerThread.Run(async () =>
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<LeaderboardPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new LeaderboardQuery(provider, Map());
        var next = new LeaderboardQuery(provider, provider == RatingProvider.BeatLeader ? Map("fs") : Map("general", 1));
        var session = new LeaderboardSession(new Primary(query =>
        {
            if (!query.Equals(first)) return Task.FromResult(Page(query));
            started.TrySetResult(true);
            return late.Task;
        }));
        var pending = session.ShowAsync(first);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await session.ShowAsync(next);
        late.SetResult(Page(first));
        await pending;
        Assert.That(session.State.Page?.Query, Is.EqualTo(next));
        Assert.That(session.CacheCount, Is.EqualTo(1));
        await session.ShowAsync(first);
        Assert.That(session.CacheCount, Is.EqualTo(2));
        session.InvalidatePersonalAfterPlay(next.Map);
        Assert.That(session.CacheCount, Is.Zero);
        static LeaderboardPage Page(LeaderboardQuery query) => new(query, Array.Empty<ScoreRow>(), 0, DateTimeOffset.UtcNow);
    });

    private sealed class Primary(Func<LeaderboardQuery, Task<LeaderboardPage>> load) : ILeaderboardProvider
    {
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token) => load(query);
    }

    private sealed class Handler(Func<Uri, string> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body(request.RequestUri!)) });
    }
}
