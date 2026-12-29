using BoardX.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using static BoardX.Core.ScoreSaberProfileData;

namespace BoardX.Tests;

public sealed class ScoreSaberProfileTests
{
    private static readonly RankingModes Modes = RankingModes.Default;
    private static readonly ProfileChart ChartA = new("123", new MapContext(new string('a', 40), "Expert", "Standard"), "Song", "Artist");
    private const string History = """
        {"metadata":{"page":2,"itemsPerPage":5,"totalItems":6},"data":[
        {"score":{"id":2345,"player":{"id":"42","name":"Tester"},"accuracy":0.92,"pp":280.5,"modifiedScore":440,
        "mods":["FS","DA"],"hasReplay":true,"playOutcome":"CLEAR","createdAt":"2026-12-28T14:01:03.100Z"},
        "leaderboard":{"id":123,"map":{"hash":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","songName":"Song","songAuthorName":"Artist"},
        "difficulty":{"id":123,"difficulty":7,"gameMode":"SoloStandard"},
        "realm":{"realmId":2,"leaderboardStatus":"RANKED","stars":5.7}}}]}
        """;

    [Test]
    public void SummaryUsesUtcBaselineForTheSelectedRealm()
    {
        const string json = """
            {"player":{"id":"42","name":"Test","country":"ru","stats":{"realmId":2,"totalPP":430.5,"rank":50,"countryRank":6,"plusOnePP":23.45}},
             "history":[{"createdAt":"2026-12-28T00:00:00.003Z","totalPP":428,"rank":52},
                        {"createdAt":"2026-12-26T00:00:00Z","totalPP":410,"rank":57}]}
            """;
        var now = DateTimeOffset.Parse("2026-12-29T01:00:00+03:00");
        var data = Summary(json, "42", Modes, now);
        Assert.That(data.Profile.Country, Is.EqualTo("RU"));
        Assert.That(data.PlusOne, Is.EqualTo(23.45));
        Assert.That(data.Trend.Points.Length, Is.EqualTo(30));
        Assert.That(data.Profile.Total - data.Trend.Points[^1], Is.EqualTo(2.5));
        Assert.That(data.Trend.Places[^1] - data.Profile.GlobalRank, Is.EqualTo(2));
        Assert.That(data.Trend.Points[^2], Is.Null);
        Assert.That(data.Trend.Points[^3], Is.EqualTo(410));
        Assert.Throws<JsonException>(() => Summary(json, "43", Modes, now));
        Assert.Throws<JsonException>(() => Summary(json, "42", new RankingModes(null, 1), now));
    }

    [Test]
    public void RankingsShowFiveAroundOwnerAndUseCountryPositions()
    {
        var data = new JObject { ["data"] = JArray.FromObject(Enumerable.Range(1, 10).Select(i => new
        {
            id = i.ToString(), name = "Name", country = "RU",
            stats = new { realmId = 2, rank = 100 + i, countryRank = i, totalPP = 400 - i }
        })) };
        var rows = Rankings(data, Modes, "6", 106, "RU");
        Assert.That(rows.Select(x => x.Rank), Is.EqualTo(new[] { 4, 5, 6, 7, 8 }));
        Assert.That(Rankings(data, Modes, "6", 106)[2].Rank, Is.EqualTo(106));
        Assert.Throws<JsonException>(() => Rankings(data, Modes, "6", 106, "US"));
        Assert.That(RankingsPath(Modes, 6, "RU"), Does.Contain("countryRank&countries=RU"));
    }

    [Test]
    public void ScoresCombineTopAndRecentWithServerFilters()
    {
        var options = new ProfileListOptions(ProfileSort.PP, Search: "A & B", ReplaysOnly: true);
        var top = ScoresPath("42", Modes, ProfileList.All, 1, options, null);
        Assert.That(top, Is.EqualTo("players/42/scores?realmId=2&page=1&limit=6&personalBest=true&sort=top&search=A%20%26%20B&hasReplay=true"));
        Assert.That(ScoresPath("42", Modes, ProfileList.All, 2, default, null), Does.Contain("personalBest=true&sort=recent"));
        Assert.That(ScoresPath("42", new RankingModes(null, 1), ProfileList.Attempts, 3,
            new ProfileListOptions(ProfileSort.Date, true), null), Does.EndWith("realmId=1&page=3&limit=6&personalBest=all&sort=oldest"));
        Assert.That(ScoresPath("42", Modes, ProfileList.Current, 2, options with { Sort = ProfileSort.Accuracy }, ChartA),
            Does.EndWith("page=2&limit=5&personalBest=all&sort=accuracy&leaderboardId=123&hasReplay=true"));
    }

    [Test]
    public void HistoryReplaysUseExactAttemptAndRestoreProvider()
    {
        var page = Page(History, "42", Modes, ProfileList.Current, 2, ChartA);
        Assert.That(page.Total, Is.EqualTo(6));
        var row = page.Plays.Single();
        Assert.That(row.Chart.Stars, Is.EqualTo(5.7));
        Assert.That(row.Points, Is.EqualTo(280.5));
        Assert.That(row.Replay!.Provider, Is.EqualTo(RatingProvider.ScoreSaber));
        Assert.That(row.Replay.ScoreId, Is.EqualTo("2345"));
        Assert.That(row.Replay.Modifiers, Is.EqualTo("FS,DA"));
        Assert.That(ReplayRules.ScoreSaberUnavailable(row.Replay, true), Is.Null);
        var board = new LeaderboardQuery(RatingProvider.BeatLeader, ChartA.Map);
        var state = new ProfileReplayState(board, "42", false, ProfileList.Current, new int[4], row.Chart, 1,
            historyOrder: new ProfileListOptions(ProfileSort.Date, ReplaysOnly: true), provider: RatingProvider.ScoreSaber);
        var saved = new ReplayPageReturn(board, state);
        saved.ExitMenu();
        saved.Complete(true);
        var restored = saved.TakeProfile(board, "42")!;
        Assert.That(restored.Provider, Is.EqualTo(RatingProvider.ScoreSaber));
        Assert.That(restored.HistoryOrder.ReplaysOnly, Is.True);
        Assert.That(restored.HistoryPage, Is.EqualTo(1));
    }

    [TestCase("FAIL", "Failed")]
    [TestCase("QUIT", "Quit")]
    [TestCase("RESTART", "Restart")]
    public void AttemptsCanBeUnrankedAndWithoutReplay(string outcome, string label)
    {
        var json = History.Replace("CLEAR", outcome).Replace("RANKED", "UNRANKED").Replace("true", "false")
            .Replace("\"realmId\":2", "\"realmId\":1");
        var row = Page(json, "42", Modes, ProfileList.Current, 2, ChartA).Plays.Single();
        Assert.That(row.Outcome, Is.EqualTo(label));
        Assert.That(row.Replay, Is.Null);
        Assert.That(row.Chart.Stars, Is.Null);
        Assert.That(row.Points, Is.Null);
    }

    [Test]
    public void RejectMismatchedHistory()
    {
        Assert.Throws<JsonException>(() => Page(History, "43", Modes, ProfileList.Current, 2, ChartA));
        Assert.Throws<JsonException>(() => Page(History, "42", Modes, ProfileList.Current, 1, ChartA));
        Assert.Throws<JsonException>(() => Page(History, "42", Modes, ProfileList.Current, 2, ChartA with { Id = "124" }));
        Assert.Throws<JsonException>(() => Page(History.Replace("SoloStandard", "SoloLawless"), "42", Modes, ProfileList.Current, 2, ChartA));
        Assert.Throws<JsonException>(() => Page(History, "42", new RankingModes(null, 1), ProfileList.Current, 2, ChartA));
    }

    [Test, Explicit("Public ScoreSaber v2 endpoints only. No session or replay download.")]
    public async Task LiveScoreSaberProfile()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var browser = new PlayerProfileBrowser(transport, auth, new PlayerProfileService(transport));
        var top = await transport.GetAsync(RatingProvider.ScoreSaber,
            "https://scoresaber.com/api/v2/players?page=1&limit=5&realmId=2&sort=rank&sortDirection=asc", default);
        var id = ScoreJson.Id(ScoreJson.Read(top)["data"]![2]!["id"]);
        foreach (var modes in Modes.RealmOptions())
        {
            var summary = await browser.ScoreSaberProfile(id, modes, default);
            Assert.That(summary.Profile.Total, Is.Positive);
            Assert.That(summary.Trend.Points.Any(v => v.HasValue), Is.True);
            foreach (var global in new[] { false, true })
            {
                var rows = await browser.ScoreSaberRanks(summary.Profile, modes, global, default);
                Assert.That(rows.Any(r => r.Id == id), Is.True);
            }
            var best = await browser.ScoreSaberScores(id, modes, ProfileList.All, 1,
                new ProfileListOptions(ProfileSort.PP, ReplaysOnly: true), null, default);
            var selected = best.Plays.First().Chart;
            var chart = await browser.ResolveScoreSaber(selected.Map, default);
            Assert.That(chart.Id, Is.EqualTo(selected.Id));
            var history = await browser.ScoreSaberScores(id, modes, ProfileList.Current, 1,
                new ProfileListOptions(ProfileSort.Date, ReplaysOnly: true), chart, default);
            Assert.That(history.Plays.First().Replay, Is.Not.Null);
            var attempts = await browser.ScoreSaberScores(id, modes, ProfileList.Attempts, 1, default, null, default);
            Assert.That(attempts.Plays, Is.Not.Empty);
        }
    }
}
