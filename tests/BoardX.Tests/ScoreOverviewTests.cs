using System.Net;
using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ScoreOverviewTests
{
    private static readonly MapContext Map = new(new string('a', 40), "Expert", "Standard");

    [Test]
    public void ReadsBeatLeaderProfileAndPlayFromSeparateObjects()
    {
        var response = BeatLeaderResponse();
        var page = BeatLeaderProvider.Parse(new LeaderboardQuery(RatingProvider.BeatLeader, Map), response.ToString());
        var row = page.Rows[0];
        Assert.That(row.Profile!.Name, Is.EqualTo("Fixture A"));
        Assert.That(row.Profile.Country, Is.EqualTo("GB"));
        Assert.That(row.Profile.AvatarUrl, Is.EqualTo("https://example.test/avatar.png"));
        Assert.That(row.Profile.GlobalRank, Is.EqualTo(120));
        Assert.That(row.Profile.CountryRank, Is.EqualTo(0));
        Assert.That(row.Profile.TotalPp, Is.EqualTo(1234.5));
        Assert.That(row.Profile.Prestige, Is.Zero);
        Assert.That(row.Profile.Level, Is.EqualTo(7));
        Assert.That(row.Profile.Experience, Is.EqualTo(42));
        Assert.That(row.PlayDetails.Device!.HeadsetId, Is.EqualTo(512));
        Assert.That(row.PlayDetails.Device.ControllerId, Is.EqualTo(1));
        Assert.That(row.PlayDetails.Pauses, Is.Zero);
        Assert.That(row.PlayDetails.WallsHit, Is.Null);
        Assert.That(row.PlayDetails.BombCuts, Is.EqualTo(2));
        Assert.That(row.PlayDetails.FullCombo, Is.False);
        Assert.That(row.MatchFields.MaxCombo, Is.EqualTo(111));

        var overview = ScoreOverview.Select(page, null, 0)!;
        Assert.That(overview.Headset, Is.EqualTo("Meta Quest 3"));
        Assert.That(overview.Controllers, Is.EqualTo("Oculus Touch"));
        Assert.That(overview.ProfileLink()!.Host, Is.EqualTo("beatleader.com"));
        Assert.That(ScoreOverview.Select(page, null, 1)!.ApplicablePoints(true), Is.Null);
        Assert.That(ScoreOverview.Select(page, null, 2), Is.Null);
        Assert.That(ScoreOverview.Select(page, null, -1), Is.Null);
    }

    [TestCase("Touch", "touch", "Touch")]
    [TestCase("Touch", "Index", "Touch / Index")]
    [TestCase(null, "Index", "\u2014 / Index")]
    [TestCase("Touch", null, "Touch / \u2014")]
    [TestCase(null, null, "\u2014")]
    public void ScoreSaberPreservesEachControllerAndDoesNotInferFromTheHeadset(string? left, string? right, string output)
    {
        var score = Fixture("ss-page.json")["data"]![0]!;
        score["player"]!["country"] = "gb";
        score["player"]!["avatar"] = "https://example.test/avatar.png";
        score["player"]!["pp"] = 5000; // Leaderboard player DTO does not define profile PP.
        score["device"] = new JObject { ["hmd"] = "Quest 2", ["controllerLeft"] = left, ["controllerRight"] = right };
        score["legacyHmdId"] = 16;
        score["badCuts"] = 0;
        score["missedNotes"] = "bogus";
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, Map);
        var row = ScoreSaberProvider.ParseScore(score);
        var page = new LeaderboardPage(query, new[] { row }, 1, DateTimeOffset.UtcNow);
        var overview = ScoreOverview.Select(page, null, 0)!;
        Assert.That(row.Profile!.Name, Is.EqualTo("Fixture SS"));
        Assert.That(row.Profile.Country, Is.EqualTo("GB"));
        Assert.That(row.Profile.AvatarUrl, Is.Not.Null);
        Assert.That(row.Profile.TotalPp, Is.Null);
        Assert.That(row.Profile.Realm, Is.Null);
        Assert.That(row.PlayDetails.Device!.LeftController, Is.EqualTo(left));
        Assert.That(row.PlayDetails.Device.RightController, Is.EqualTo(right));
        Assert.That(overview.Controllers, Is.EqualTo(output));
        Assert.That(overview.Headset, Is.EqualTo("Quest 2"));
        Assert.That(overview.Details.BadCuts, Is.Zero);
        Assert.That(overview.Details.MissedNotes, Is.Null);
        Assert.That(overview.Details.Pauses, Is.Null);
        Assert.That(overview.ProfileLink()!.Host, Is.EqualTo("scoresaber.com"));
        Assert.That(overview.ApplicablePoints(false), Is.Null);
        Assert.That(overview.ApplicablePoints(true), Is.EqualTo(row.Pp));
    }

    [Test]
    public void UnknownOptionalDataIsIgnoredAndVerifiedLegacyIdIsUsable()
    {
        var score = Fixture("ss-page.json")["data"]![0]!;
        score["player"]!["name"] = new JObject();
        score["player"]!["avatar"] = new JArray();
        score["device"] = new JArray();
        score["legacyHmdId"] = 32;
        var row = ScoreSaberProvider.ParseScore(score);
        var page = new LeaderboardPage(new LeaderboardQuery(RatingProvider.ScoreSaber, Map), new[] { row }, 1, DateTimeOffset.UtcNow);
        Assert.That(row.Profile, Is.Null);
        Assert.That(ScoreOverview.Select(page, null, 0)!.Headset, Is.EqualTo("Quest"));

        var bad = BeatLeaderResponse();
        bad["data"]![0]!["player"]!["rank"] = new JObject();
        bad["data"]![0]!["player"]!["pp"] = "invalid";
        var bl = BeatLeaderProvider.Parse(new LeaderboardQuery(RatingProvider.BeatLeader, Map), bad.ToString()).Rows[0];
        Assert.That(bl.Profile!.GlobalRank, Is.Null);
        Assert.That(bl.Profile.TotalPp, Is.Null);
        Assert.That(bl.Profile.Experience, Is.EqualTo(42));
    }

    [Test]
    public void SocialsRequirePublicVisibilityMatchingServiceAndSecureExactHost()
    {
        var profile = Fixture("bl-page.json")["data"]![0]!["player"]!;
        JToken Social(string service, string url, bool? hidden) =>
            new JObject { ["service"] = service, ["link"] = url, ["hidden"] = hidden };
        profile["socials"] = new JArray(
            Social("Twitter", "https://twitter.com/hidden", true),
            Social("Twitter", "http://twitter.com/insecure", false),
            Social("Twitter", "https://twitter.com.evil.test/no", false),
            Social("YouTube", "https://www.twitch.tv/wrong-service", false),
            Social("YouTube", "https://www.youtube.com/unknown", null),
            Social("YouTube", "https://user@www.youtube.com/credentials", false),
            Social("Twitter", "https://x.com:8080/port", false),
            Social("twitter", "https://x.com/public", false),
            Social("Twitch", "https://www.twitch.tv/public", false));

        var links = ScoreJson.Profile((JObject)profile, RatingProvider.BeatLeader)!.Socials!;
        Assert.That(links.Twitter!.AbsoluteUri, Is.EqualTo("https://x.com/public"));
        Assert.That(links.Twitch!.AbsoluteUri, Is.EqualTo("https://www.twitch.tv/public"));
        Assert.That(links.YouTube, Is.Null);
    }

    [Test]
    public void CachedPageAndPersonalProjectionReuseProviderDataWithoutHttp() => CoreTests.OwnerThread.Run(async () =>
    {
        var response = BeatLeaderResponse();
        response["metadata"]!["itemsPerPage"] = 100;
        using var handler = new ReplyHandler(response.ToString());
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var blocks = new LeaderboardBlockCache();
        var provider = new BeatLeaderProvider(transport, loadStars: false);
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, Map);
        var token = CancellationToken.None;
        var page = await blocks.LoadVisualAsync(query, provider, token);
        var cached = blocks.TryLoadVisual(query)!;
        var row = cached.Rows[0];
        Assert.That(row, Is.SameAs(page.Rows[0]));
        var secondaryQuery = new SecondaryQuery(query.Provider, Map, row.Player.ProfileId);
        var secondary = new RestSecondaryProvider(transport, blocks: blocks);
        var converted = secondary.FindInBlocks(secondaryQuery);
        Assert.That(converted!.Profile, Is.SameAs(row.Profile));
        Assert.That(converted.WithPoints(null).BeatLeaderReplayUri, Is.EqualTo(row.BeatLeaderReplayUri));
        Assert.That(converted.WithPoints(null).PlayDetails.Device, Is.SameAs(row.PlayDetails.Device));
        Assert.That(converted.MatchFields.MaxCombo, Is.EqualTo(111));

        var personal = new PersonalScoreLoader(new LocalPlayer(row.Player), new PersonalScoreProvider(secondary), blocks: blocks);
        var own = await personal.LoadAsync(cached, false, token);
        var overview = ScoreOverview.Select(cached, own, -1);
        Assert.That(overview!.Name, Is.EqualTo(row.Profile!.Name));
        Assert.That(overview.Profile, Is.SameAs(row.Profile));
        Assert.That(overview.ReplayUri!.Host, Is.EqualTo("cdn.replays.beatleader.com"));
        Assert.That(overview.Details.Device, Is.SameAs(row.PlayDetails.Device));
        Assert.That(ScoreOverview.Select(page, own, -1), Is.Null);
        var offPage = blocks.TryLoadVisual(new LeaderboardQuery(query.Provider, Map, 2))!;
        var offPageOwn = await personal.LoadAsync(offPage, false, token);
        Assert.That(offPageOwn.FromPage, Is.False);
        Assert.That(ScoreOverview.Select(offPage, offPageOwn, -1)!.Profile, Is.SameAs(row.Profile));
        Assert.That(ScoreOverview.Select(offPage, offPageOwn, -1)!.Details.Device, Is.SameAs(row.PlayDetails.Device));
        Assert.That(handler.Calls, Is.EqualTo(1));
    });

    private static JObject BeatLeaderResponse()
    {
        var response = Fixture("bl-page.json");
        var score = response["data"]![0]!;
        var player = score["player"]!;
        player["country"] = "gb";
        player["avatar"] = "https://example.test/avatar.png";
        player["rank"] = 120;
        player["countryRank"] = 0;
        player["pp"] = 1234.5;
        player["prestige"] = 0;
        player["level"] = 7;
        player["experience"] = 42;
        score["hmd"] = 512;
        score["replay"] = "https://cdn.replays.beatleader.com/fixture.bsor";
        score["controller"] = 1;
        score["pauses"] = 0;
        score["bombCuts"] = 2;
        score["fullCombo"] = false;
        score["maxCombo"] = 111;
        return response;
    }

    private static JObject Fixture(string name) =>
        JObject.Parse(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", name)));

    private sealed class LocalPlayer(PlayerIdentity player) : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken token) => Task.FromResult<PlayerIdentity?>(player);
    }

    private sealed class ReplyHandler(string payload) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) });
        }
    }
}
