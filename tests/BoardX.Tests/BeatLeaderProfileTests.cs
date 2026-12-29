using System.Net;
using BoardX.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using static BoardX.Core.BeatLeaderProfileData;

namespace BoardX.Tests;

public sealed class BeatLeaderProfileTests
{
    private static readonly RankingModes Modes = RankingModes.Default;
    private static readonly MapContext Map = new(new string('a', 40), "ExpertPlus", "Standard");
    private static readonly ProfileChart ChartA = new("abc91", Map, "Song", "Artist");
    private const string Attempt = """
        {"playerId":"42","leaderboardId":"abc91","type":1,"timeset":1700000000,"scoreId":981,
         "baseScore":990,"modifiedScore":1000,"accuracy":0.97,"pp":320,"fcAccuracy":0.982,"fcPp":360,"replay":"https://api.beatleader.com/otherreplays/981.bsor"}
        """;
    private const string PageJson = """
        {"metadata":{"itemsPerPage":6,"page":1,"total":10},"data":[
         {"playerId":"42","timepost":1700000001,"accuracy":0.951,"pp":0,"endType":3,"time":53.2,
          "leaderboardId":"abc91","leaderboard":{"id":"abc91","song":{"name":"Song","author":"Artist",
          "hash":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","coverImage":"https://cdn.beatsaver.com/song.jpg"},
          "difficulty":{"difficultyName":"ExpertPlus","modeName":"Standard"}}}]}
        """;

    [Test]
    public void DailySnapshotsUseUtcAndKeepGaps()
    {
        var midnight = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        var rows = new[] { new { timestamp = midnight.ToUnixTimeSeconds(), pp = 110.45, rank = 11 },
            new { timestamp = midnight.AddDays(-2).ToUnixTimeSeconds(), pp = 98d, rank = 10 },
            new { timestamp = midnight.AddDays(-30).ToUnixTimeSeconds(), pp = 20d, rank = 50 } };
        var series = Trend(JsonConvert.SerializeObject(rows), midnight.AddHours(23).ToOffset(TimeSpan.FromHours(5)));
        Assert.That(series.Points, Has.Length.EqualTo(30));
        Assert.That(series.Points[^1], Is.EqualTo(110.45));
        Assert.That(series.Places[^2], Is.Null);
        Assert.That(series.Places[^3], Is.EqualTo(10));
        Assert.That(series.Points.Count(v => v.HasValue), Is.EqualTo(2));
    }

    [Test]
    public void ShortRankingsKeepOrderAndUseGlobalPlaceForFriends()
    {
        const string json = """
            {"country":[{"id":"9","name":"A","rank":200,"countryRank":3,"pp":30},
            {"id":"42","name":"B","rank":500,"countryRank":4,"pp":25}],
            "global":[],"friends":[{"id":"42","name":"B","rank":500,"countryRank":4,"pp":25}]}
            """;
        var value = Rankings(json, true);
        Assert.That(value.Country.Select(r => r.Rank), Is.EqualTo(new[] { 3, 4 }));
        Assert.That(value.Friends!.Single().Rank, Is.EqualTo(500));
        Assert.That(value.ReferencePoints("42", 24), Is.EqualTo(25));
        Assert.That(value.ReferencePoints("99", 24), Is.EqualTo(24));
        Assert.That(value.ReferencePoints("99", null), Is.Null);
        Assert.That(Rankings(json, false).Friends, Is.Null);
    }

    [Test]
    public void ListsKeepMapIdentityAndDoNotSynthesizeMissingPp()
    {
        var data = Page(PageJson, "42", Modes, ProfileList.Attempts, 1);
        Assert.That(data.Total, Is.EqualTo(10));
        var item = data.Plays.Single();
        Assert.That(item.Chart.Map, Is.EqualTo(Map));
        Assert.That(item.Chart.Cover, Is.EqualTo("https://cdn.beatsaver.com/song.jpg"));
        Assert.That(item.Date?.ToUnixTimeSeconds(), Is.EqualTo(1700000001));
        Assert.That(item.Points, Is.Null);
        Assert.That(item.Outcome, Is.EqualTo("Restart"));
        Assert.That(Page(PageJson, "42", Modes, ProfileList.All, 1).Plays[0].Outcome, Is.Null);
        Assert.Throws<JsonException>(() => Page(PageJson, "43", Modes, ProfileList.All, 1));
        Assert.Throws<JsonException>(() => Page(PageJson, "42", Modes, ProfileList.All, 2));
    }

    [Test]
    public void MapHistoryPreservesEachAttemptAndOnlyItsOwnReplay()
    {
        var failed = JObject.Parse(Attempt);
        failed["type"] = 2;
        failed["timeset"] = 1700000100;
        failed["replay"] = null;
        var rows = History("[" + Attempt + "," + failed + "]", "42", ChartA, default);
        Assert.That(rows.Total, Is.EqualTo(2));
        Assert.That(rows.Plays[0].Outcome, Is.EqualTo("Failed"));
        Assert.That(rows.Plays[0].Replay, Is.Null);
        var score = rows.Plays[1].Replay!;
        Assert.That(score.Map, Is.EqualTo(Map));
        Assert.That(score.PlayerId, Is.EqualTo("42"));
        Assert.That(score.ScoreId, Is.EqualTo("981"));
        Assert.That(rows.Plays[1].Date?.ToUnixTimeSeconds(), Is.EqualTo(1700000000));
        Assert.That(rows.Plays[1].FcAccuracy, Is.EqualTo(.982));
        Assert.That(rows.Plays[1].FcPp, Is.EqualTo(360));
        Assert.That(score.Timeset, Is.Null, "The end time must never be used to find a local replay by start time.");
        Assert.That(score.AttemptBaseScore, Is.EqualTo(990));
        Assert.That(score.ReplayUri?.AbsolutePath, Is.EqualTo("/otherreplays/981.bsor"));
        Assert.Throws<JsonException>(() => History("[" + Attempt + "]", "41", ChartA, default));
        Assert.Throws<JsonException>(() => History("[" + Attempt + "]", "42", ChartA with { Id = "other" }, default));
        Assert.Throws<OperationCanceledException>(() => History("[" + Attempt + "]", "42", ChartA, new CancellationToken(true)));
    }

    [Test]
    public void AttemptReplayUsesPlayerChartAndRawScoreInsteadOfFinishTime()
    {
        var score = History("[" + Attempt + "]", "42", ChartA, default).Plays.Single().Replay!;
        Assert.That(ReplayRules.MatchesAttempt(score, "42", Map.Hash, Map.Difficulty, Map.Mode, 990), Is.True);
        Assert.That(ReplayRules.MatchesAttempt(score, "42", Map.Hash, Map.Difficulty, Map.Mode, 1000), Is.False);
        Assert.That(ReplayRules.MatchesAttempt(score, "43", Map.Hash, Map.Difficulty, Map.Mode, 990), Is.False);
        Assert.That(ReplayRules.MatchesAttempt(score, "42", Map.Hash, "Easy", Map.Mode, 990), Is.False);
        Assert.That(ReplayRules.MatchesAttempt(score, "42", Map.Hash, Map.Difficulty, "NoArrows", 990), Is.False);
        Assert.That(ReplayRules.MatchesAttempt(score, "42", new string('b',40), Map.Difficulty, Map.Mode, 990), Is.False);
        Assert.That(ReplayRules.MatchesAttempt(score with { ReplayUri = null }, "42", Map.Hash, Map.Difficulty, Map.Mode, 990), Is.False);
        Assert.That(ReplayRules.MatchesRemoteBeatLeader(score, Map.Hash, Map.Difficulty, Map.Mode, null, () => 1700000000), Is.False);
        Assert.That(ReplayRules.MatchesLocalBeatLeader(score, "42", Map.Hash, Map.Difficulty, Map.Mode, () => 1700000000), Is.False);
        var ordinary = score with { AttemptBaseScore = null, Timeset = "1700000000" };
        Assert.That(ReplayRules.MatchesRemoteBeatLeader(ordinary, Map.Hash, Map.Difficulty, Map.Mode, "1699999808", () => 1699999808), Is.False);
    }

    private const string LegacyAttempt = """
        {"playerId":"42","leaderboardId":"abc91","type":1,"timeset":1700000000,"scoreId":null,
         "baseScore":990,"modifiedScore":990,"accuracy":0.97,"modifiers":null,"replay":null}
        """;
    private const string Personal = """
        {"playerId":"42","leaderboardId":"abc91","id":981,"timepost":1700000000,"timeset":"1699999808",
         "baseScore":990,"modifiedScore":792,"accuracy":0.97,"modifiers":"NO","validForGeneral":true,
         "replay":"https://cdn.replays.beatleader.com/981.bsor"}
        """;
    private static readonly SecondaryQuery PersonalQuery = new(RatingProvider.BeatLeader, Map, "42");

    [Test]
    public void ArchivedAttemptWithoutScoreIdKeepsItsOwnLinkAndSkipsPersonalLookup()
    {
        var archived = JObject.Parse(LegacyAttempt);
        archived["replay"] = "https://api.beatleader.com/otherreplays/777.bsor";
        archived["modifiedScore"] = 0;
        var newer = JObject.Parse(Attempt);
        newer["timeset"] = 1710000000;
        newer["baseScore"] = 1050;
        var page = History("[" + archived + "," + newer + "]", "42", ChartA, default);
        Assert.That(page.Plays[0].Replay?.ScoreId, Is.EqualTo("981"));
        var old = page.Plays[1];
        Assert.That(old.Replay, Is.Not.Null);
        Assert.That(old.MissingReplay, Is.Null);
        var replay = old.Replay!;
        Assert.That(replay.ScoreId, Is.Empty, "Do not report a view against a replacement score.");
        Assert.That(replay.ReplayUri?.AbsolutePath, Is.EqualTo("/otherreplays/777.bsor"));
        Assert.That(ReplayRules.MatchesAttempt(replay, "42", Map.Hash, Map.Difficulty, Map.Mode, 990), Is.True);
        Assert.That(ReplayRules.MatchesAttempt(replay, "42", Map.Hash, Map.Difficulty, Map.Mode, 1050), Is.False);
    }

    [TestCase("https://api.beatleader.com/otherreplays/777.bsor", null)]
    [TestCase("https://api.beatleader.com/otherreplays/777.bsor", -1)]
    [TestCase("https://api.beatleader.com/otherreplays/not-an-id.bsor", 990)]
    [TestCase("https://api.beatleader.com/otherreplays/777.bsor?x=1", 990)]
    [TestCase("https://api.beatleader.com:444/otherreplays/777.bsor", 990)]
    [TestCase("https://different.example.org/otherreplays/777.bsor", 990)]
    public void MissingIdRequiresAValidArchiveLinkAndBaseScore(string url, int? score)
    {
        var row = JObject.Parse(LegacyAttempt);
        row.Remove("scoreId");
        row["baseScore"] = score;
        row["replay"] = url;
        Assert.That(History("[" + row + "]", "42", ChartA, default).Plays.Single().Replay, Is.Null);
    }

    [Test]
    public void LegacyReplayRequiresThePersonalStartTimeInTheDownloadedFile()
    {
        var history = History("[" + LegacyAttempt + "]", "42", ChartA, default);
        var result = MatchPersonalReplay(history, PersonalReplayScore(PersonalQuery, ChartA.Id, Personal));
        Assert.That(result, Is.Not.Null);
        Assert.That(result!.Value.Play, Is.SameAs(history.Plays.Single()));
        var replay = result.Value.Replay;
        Assert.That(replay.ScoreId, Is.EqualTo("981"));
        Assert.That(replay.ReplayUri!.Host, Is.EqualTo("cdn.replays.beatleader.com"));
        Assert.That(replay.Score, Is.EqualTo(792));
        Assert.That(replay.AttemptBaseScore, Is.EqualTo(990));
        bool Matches(string? time, int score = 990) =>
            ReplayRules.MatchesAttempt(replay, "42", Map.Hash, Map.Difficulty, Map.Mode, score, time);
        Assert.That(Matches("1699999808"), Is.True);
        Assert.That(Matches("1700000000"), Is.False);
        Assert.That(Matches(null), Is.False);
        Assert.That(Matches("1699999808", 792), Is.False);
        Assert.That(ReplayRules.MatchesLocalBeatLeader(replay, "42", Map.Hash,
            Map.Difficulty, Map.Mode, () => 1699999808), Is.False);
    }

    [TestCase("playerId", "43")]
    [TestCase("leaderboardId", "abc71")]
    public void PersonalReplayRejectsAnotherOwnerOrChart(string field, string value)
    {
        var row = JObject.Parse(Personal);
        row[field] = value;
        Assert.Throws<JsonException>(() => PersonalReplayScore(PersonalQuery, ChartA.Id, row.ToString()));
    }

    [TestCase("baseScore", 991)]
    [TestCase("accuracy", 0.969)]
    [TestCase("timepost", 1700000001)]
    [TestCase("timepost", null)]
    [TestCase("timeset", null)]
    [TestCase("timeset", "1700000001")]
    [TestCase("replay", "https://example.org/981.bsor")]
    [TestCase("replay", "http://api.beatleader.com/981.bsor")]
    [TestCase("replay", null)]
    public void DifferentOrIncompletePersonalResultCannotSupplyReplay(string field, object? value)
    {
        var row = JObject.Parse(Personal);
        row[field] = value == null ? null : JToken.FromObject(value);
        var history = History("[" + LegacyAttempt + "]", "42", ChartA, default);
        Assert.That(MatchPersonalReplay(history, PersonalReplayScore(PersonalQuery, ChartA.Id, row.ToString())), Is.Null);
    }

    [Test]
    public void OnlyOneUnambiguousClearedAttemptCanUseThePersonalLink()
    {
        var personal = PersonalReplayScore(PersonalQuery, ChartA.Id, Personal);
        bool Match(string rows) => MatchPersonalReplay(History("[" + rows + "]", "42", ChartA, default), personal) != null;
        Assert.That(Match(LegacyAttempt + "," + LegacyAttempt), Is.False);
        Assert.That(Match(Attempt), Is.False);
        var row = JObject.Parse(LegacyAttempt);
        row["type"] = 2;
        Assert.That(Match(row.ToString()), Is.False);
        row["type"] = 1;
        row["scoreId"] = 444;
        Assert.That(Match(row.ToString()), Is.False);
        row["scoreId"] = 981;
        Assert.That(Match(row.ToString()), Is.True);
        row["modifiers"] = "FS";
        Assert.That(Match(row.ToString()), Is.False);
        row["modifiers"] = null;
        row["scoreId"] = null;
        row["replay"] = "https://cdn.replays.beatleader.com/other.bsor";
        Assert.That(Match(row.ToString()), Is.False);
    }

    [Test]
    public void MissingReplayUsesOnePersonalRequestInTheSelectedContext() => CoreTests.OwnerThread.Run(async () =>
    {
        var calls = new List<string>();
        using var client = new HttpClient(new Handler((uri, _) =>
        {
            calls.Add(uri.PathAndQuery);
            var score = JObject.Parse(Personal);
            score["validContexts"] = 8192;
            return Task.FromResult(score.ToString());
        }));
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var browser = new PlayerProfileBrowser(transport, auth, new PlayerProfileService(transport));
        var direct = History("[" + Attempt + "]", "42", ChartA, default);
        Assert.That(await browser.FindAttemptReplay(direct, default), Is.Null);
        Assert.That(calls, Is.Empty);
        var chart = ChartA with { Map = new MapContext(Map.Hash, Map.Difficulty, Map.Mode, new RankingModes("fs", 2)) };
        var history = History("[" + LegacyAttempt + "," + LegacyAttempt.Replace("1700000000", "1690000000") + "]",
            "42", chart, default);
        var match = await browser.FindAttemptReplay(history, default);
        Assert.That(match!.Value.Play, Is.SameAs(history.Plays[0]));
        Assert.That(await browser.FindAttemptReplay(history, default), Is.Not.Null);
        Assert.That(calls, Is.EqualTo(new[] { "/score/42/" + Map.Hash + "/ExpertPlus/Standard?leaderboardContext=8192" }));
        browser.Clear();
        await browser.FindAttemptReplay(history, default);
        Assert.That(calls.Count, Is.EqualTo(2));
    });

    [Test]
    public void BuiltInLevelAndBadChartDoNotEraseOtherSongs()
    {
        var root = JObject.Parse(PageJson);
        var rows = (JArray)root["data"]!;
        var custom = (JObject)rows[0]!;
        var ost = (JObject)custom.DeepClone();
        ost["leaderboard"]!["song"]!["hash"] = "FullCharge";
        ost["leaderboard"]!["difficulty"]!["status"] = 7;
        ost["leaderboard"]!["difficulty"]!["stars"] = 7.379834;
        var invalid = (JObject)ost.DeepClone();
        invalid["leaderboard"]!["song"]!["hash"] = "../bad";
        rows.Insert(0, ost);
        rows.Insert(1, invalid);
        var page = Page(root.ToString(), "42", Modes, ProfileList.All, 1);
        Assert.That(page.Plays, Has.Length.EqualTo(2));
        Assert.That(page.Total, Is.EqualTo(10));
        Assert.That(page.Plays[0].Chart.Map.BuiltIn, Is.True);
        Assert.That(page.Plays[0].Chart.Map.Hash, Is.EqualTo("FullCharge"));
        Assert.That(page.Plays[0].Chart.Ranking, Is.EqualTo(MapRanking.Unranked));
        Assert.That(page.Plays[0].Chart.Stars, Is.EqualTo(7.379834));
        Assert.That(page.Plays[1].Chart.Map, Is.EqualTo(Map));
        Assert.Throws<ArgumentException>(() => new MapContext("FullCharge", "ExpertPlus", "Standard"));
        Assert.Throws<ArgumentException>(() => MapContext.ProfileLevel("FullCharge", "ExpertPlus", "Standard", Modes, 0));
    }

    [Test]
    public void ProfileStarsAndFcUseTheSelectedContextAndAvailableFields()
    {
        var root = JObject.Parse(PageJson);
        var item = root["data"]![0]!;
        var diff = item["leaderboard"]!["difficulty"]!;
        diff["status"] = 3;
        diff["stars"] = 6.4;
        diff["modifiersRating"] = new JObject { ["fsStars"] = 8.5 };
        item["fcAccuracy"] = .975;
        item["fcPp"] = 340;
        var ranked = Page(root.ToString(), "42", new RankingModes("fs",2), ProfileList.Ranked, 1).Plays.Single();
        Assert.That(ranked.Chart.Ranking, Is.EqualTo(MapRanking.Ranked));
        Assert.That(ranked.Chart.Stars, Is.EqualTo(8.5));
        Assert.That(ranked.FcAccuracy, Is.EqualTo(.975));
        Assert.That(ranked.FcPp, Is.EqualTo(340));
        diff["status"] = 0;
        diff["stars"] = null;
        item["fcAccuracy"] = 0;
        item["fcPp"] = 0;
        var unranked = Page(root.ToString(), "42", Modes, ProfileList.All, 1).Plays.Single();
        Assert.That(unranked.Chart.Ranking, Is.EqualTo(MapRanking.Unranked));
        Assert.That(unranked.Chart.Stars, Is.Null);
        Assert.That(unranked.FcPp, Is.Null);
        Assert.That(unranked.FcAccuracy, Is.Null);
        item["fullCombo"] = true;
        item["pp"] = 230;
        var fc = Page(root.ToString(), "42", Modes, ProfileList.Attempts, 1).Plays.Single();
        Assert.That(fc.FcPp, Is.EqualTo(fc.Points));
        Assert.That(fc.FcAccuracy, Is.EqualTo(fc.Accuracy));
    }

    [TestCase("http://api.beatleader.com/1.bsor")]
    [TestCase("https://beatleader.com.example.org/1.bsor")]
    [TestCase("https://user@api.beatleader.com/1.bsor")]
    public void InvalidSourceKeepsAttemptWithoutLaunching(string source)
    {
        var row = JObject.Parse(Attempt);
        row["replay"] = source;
        Assert.That(History("[" + row + "]", "42", ChartA, default).Plays.Single().Replay, Is.Null);
    }

    [Test]
    public void PersonalReplayCannotStealHistoryDuringIndexing()
    {
        var context = new ReplayContext();
        context.Replace(ReplayOwner.ProfileHistory);
        var revision = context.Revision;
        Assert.That(context.CanOpen(ReplayOwner.MyReplay), Is.False);
        context.Replace(ReplayOwner.None);
        Assert.That(context.CanPublish(revision), Is.False);
        Assert.That(context.CanOpen(ReplayOwner.MyReplay), Is.True);
    }

    private sealed class Handler(Func<Uri, CancellationToken, Task<string>> response) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var content = await response(request.RequestUri!, token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
        }
    }

    [Test]
    public void FilterParametersEscapeSearchAndRetainTheRequestedOrder()
    {
        Assert.That(default(ProfileListOptions).Parameters(ProfileList.All), Is.EqualTo("&sortBy=date&order=desc"));
        var options = new ProfileListOptions(ProfileSort.Stars, true, "  A&B + 雪  ", 3.5m, 7);
        Assert.That(options.Parameters(ProfileList.Ranked), Is.EqualTo(
            "&sortBy=stars&order=asc&search=A%26B%20%2B%20%E9%9B%AA&noSearchSort=true&stars_from=3.5&stars_to=7"));
        Assert.That(options.Parameters(ProfileList.Attempts), Is.EqualTo(
            "&sortBy=date&order=asc&search=A%26B%20%2B%20%E9%9B%AA&stars_from=3.5&stars_to=7"));
        Assert.That(new ProfileListOptions(ProfileSort.PP).Parameters(ProfileList.Attempts), Is.EqualTo("&sortBy=pp&order=desc"));
        Assert.That(new ProfileListOptions(ProfileSort.Accuracy).Parameters(ProfileList.All), Is.EqualTo("&sortBy=acc&order=desc"));
        Assert.That(new ProfileListOptions(ProfileSort.Rank).Parameters(ProfileList.All), Is.EqualTo("&sortBy=rank&order=desc"));
    }

    [Test]
    public void RelevanceIsOnlyAvailableOnScoreListsWithSearchText()
    {
        var options = new ProfileListOptions(ProfileSort.Relevance, false, "  ", 3, 8.5m);
        Assert.That(options.LastSortFor(ProfileList.All), Is.EqualTo(ProfileSort.Rank));
        Assert.That(options.SortFor(ProfileList.All), Is.EqualTo(ProfileSort.Date));
        options = options.WithSearch("  A & B  ");
        foreach (var tab in new[] { ProfileList.All, ProfileList.Ranked })
        {
            Assert.That(options.LastSortFor(tab), Is.EqualTo(ProfileSort.Relevance));
            Assert.That(options.SortFor(tab), Is.EqualTo(ProfileSort.Relevance));
            Assert.That(options.Parameters(tab), Is.EqualTo(
                "&sortBy=date&order=desc&search=A%20%26%20B&noSearchSort=false&stars_from=3&stars_to=8.5"));
            Assert.That((options with { Ascending = true }).Parameters(tab), Does.Contain("order=asc").And.Contain("noSearchSort=false"));
        }
        Assert.That(options.SortFor(ProfileList.Attempts), Is.EqualTo(ProfileSort.Date));
        Assert.That(options.Parameters(ProfileList.Attempts), Does.Not.Contain("noSearchSort"));
        Assert.That(options.LastSortFor(ProfileList.Current), Is.EqualTo(ProfileSort.Accuracy));
        var cleared = options.WithSearch(" ");
        Assert.That(cleared.Search, Is.Null);
        Assert.That(cleared.Sort, Is.EqualTo(ProfileSort.Date));
        Assert.That(cleared.Parameters(ProfileList.All), Is.EqualTo("&sortBy=date&order=desc&stars_from=3&stars_to=8.5"));
        Assert.That((options with { Sort = ProfileSort.PP }).WithSearch("").Sort, Is.EqualTo(ProfileSort.PP));
    }

    [Test]
    public void StarBoundsCanBeClearedAndInvalidChangesKeepThePreviousRange()
    {
        var options = default(ProfileListOptions);
        Assert.That(options.TrySetStars(true, " 4,25 ", out var minimum), Is.True);
        Assert.That(minimum.MinStars, Is.EqualTo(4.25m));
        Assert.That(minimum.TrySetStars(false, "8.5", out var range), Is.True);
        Assert.That(range.MaxStars, Is.EqualTo(8.5m));
        foreach (var value in new[] { "-1", "9", "2..3", "NaN", "1e2", "xyz" })
        {
            Assert.That(range.TrySetStars(true, value, out var unchanged), Is.False);
            Assert.That(unchanged, Is.EqualTo(range));
        }
        Assert.That(range.TrySetStars(false, "4", out _), Is.False);
        Assert.That(range.TrySetStars(false, "", out var cleared), Is.True);
        Assert.That(cleared, Is.EqualTo(minimum));
        Assert.That(cleared.TrySetStars(true, " ", out var reset), Is.True);
        Assert.That(reset, Is.EqualTo(options));
    }

    [Test]
    public void AttemptOrderingPreservesOriginalReplayAndKeepsMissingPointsLast()
    {
        var original = History("[" + Attempt + "]", "42", ChartA, default).Plays.Single();
        var other = original with { Points = 1, Accuracy = 0.98, Date = original.Date!.Value.AddDays(-1), Replay = null };
        var missing = other with { Points = null, Accuracy = null, Date = null };
        var page = new ProfilePage(3, new[] { original, other, missing });
        Assert.That(new ProfileListOptions(ProfileSort.PP, true).OrderHistory(page).Plays,
            Is.EqualTo(new[] { other, original, missing }));
        Assert.That(new ProfileListOptions(ProfileSort.Accuracy).OrderHistory(page).Plays,
            Is.EqualTo(new[] { other, original, missing }));
        var earliest = new ProfileListOptions(ProfileSort.Date, true).OrderHistory(page);
        Assert.That(earliest.Plays[1].Replay, Is.SameAs(original.Replay));
        Assert.That(default(ProfileListOptions).OrderHistory(page), Is.SameAs(page));
        Assert.That(page.Plays[0], Is.SameAs(original));
    }

    [Test]
    public void FilteredResultsUseSeparateCacheKeysAndKeepFiltersOnLaterPages() => CoreTests.OwnerThread.Run(async () =>
    {
        var calls = new List<string>();
        using var client = new HttpClient(new Handler((uri, _) =>
        {
            calls.Add(uri.PathAndQuery);
            var data = JObject.Parse(PageJson);
            data["metadata"]!["page"] = uri.Query.Contains("page=2") ? 2 : 1;
            return Task.FromResult(data.ToString());
        }));
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var browser = new PlayerProfileBrowser(transport, auth, new PlayerProfileService(transport));
        var filter = new ProfileListOptions(ProfileSort.PP, true, "Song", 2, 7.5m);
        var first = await browser.Scores("42", Modes, ProfileList.Ranked, 1, default, filter);
        await browser.Scores("42", Modes, ProfileList.Ranked, 2, default, filter);
        await browser.Scores("42", Modes, ProfileList.Ranked, 1, default, filter with { MaxStars = null });
        await browser.Scores("42", Modes, ProfileList.Ranked, 1, default, filter with { Ascending = false });
        await browser.Scores("42", Modes, ProfileList.Ranked, 1, default, filter with { Search = "Other" });
        Assert.That(await browser.Scores("42", Modes, ProfileList.Ranked, 1, default, filter), Is.SameAs(first));
        Assert.That(calls, Has.Count.EqualTo(5));
        Assert.That(calls[1], Is.EqualTo(calls[0].Replace("page=1", "page=2")));
        Assert.That(calls[1], Does.Contain("stars_to=7.5").And.Contain("leaderboardContext=General").And.Contain("type=ranked"));

        var relevance = filter with { Sort = ProfileSort.Relevance };
        var date = filter with { Sort = ProfileSort.Date };
        var ranked = await browser.Scores("42", Modes, ProfileList.Ranked, 1, default, relevance);
        Assert.That(await browser.Scores("42", Modes, ProfileList.Ranked, 1, default, date), Is.Not.SameAs(ranked));
        Assert.That(await browser.Scores("42", Modes, ProfileList.Ranked, 1, default, relevance), Is.SameAs(ranked));
        await browser.Scores("42", Modes, ProfileList.Ranked, 2, default, relevance);
        Assert.That(calls[5], Does.Contain("noSearchSort=false"));
        Assert.That(calls[6], Is.EqualTo(calls[5].Replace("noSearchSort=false", "noSearchSort=true")));
        Assert.That(calls[7], Is.EqualTo(calls[5].Replace("page=1", "page=2")));
    });

    [Test]
    public void RequestsAreLazyAndIsolatedByContextAndTab() => CoreTests.OwnerThread.Run(async () =>
    {
        var calls = new List<string>();
        using var client = new HttpClient(new Handler((uri, _) =>
        {
            calls.Add(uri.PathAndQuery);
            return Task.FromResult(uri.AbsolutePath == "/map/scorestats" ? "[" + Attempt + "]" : PageJson);
        }));
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var browser = new PlayerProfileBrowser(transport, auth, new PlayerProfileService(transport));
        Assert.That(calls, Is.Empty);
        var page = await browser.Scores("42", Modes, ProfileList.All, 1, default);
        Assert.That(await browser.Scores("42", Modes, ProfileList.All, 1, default), Is.SameAs(page));
        await browser.Scores("42", Modes, ProfileList.Ranked, 1, default);
        await browser.Scores("42", new RankingModes("fs", 2), ProfileList.Ranked, 1, default);
        await browser.Scores("42", Modes, ProfileList.Attempts, 1, default);
        var history = await browser.Attempts("42", ChartA, default);
        Assert.That(await browser.Attempts("42", ChartA, default), Is.SameAs(history));
        Assert.That(calls, Has.Count.EqualTo(5));
        Assert.That(calls[0], Does.Contain("/scores?page=1&count=6").And.Not.Contain("type=ranked"));
        Assert.That(calls[1], Does.Contain("type=ranked"));
        Assert.That(calls[2], Does.Contain("leaderboardContext=8192"));
        Assert.That(calls[3], Does.StartWith("/player/42/scoresstats?").And.Not.Contain("leaderboardContext"));
        Assert.That(calls[4], Is.EqualTo("/map/scorestats?playerId=42&leaderboardId=abc91"));
        browser.Clear();
        await browser.Attempts("42", ChartA, default);
        Assert.That(calls, Has.Count.EqualTo(6));
    });

    [Test]
    public void LeavingHistoryDiscardsLateReplayLookup() => CoreTests.OwnerThread.Run(async () =>
    {
        var wait = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) =>
        {
            calls++;
            started.TrySetResult();
            return wait.Task;
        }));
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var browser = new PlayerProfileBrowser(transport, auth, new PlayerProfileService(transport));
        var history = History("[" + LegacyAttempt + "]", "42", ChartA, default);
        using var stop = new CancellationTokenSource();
        var first = browser.FindAttemptReplay(history, stop.Token);
        await started.Task;
        stop.Cancel();
        wait.SetResult(Personal);
        try { await first; Assert.Fail("Late personal replay accepted"); }
        catch (OperationCanceledException) { }
        Assert.That(history.Plays[0].Replay, Is.Null);
        Assert.That(await browser.FindAttemptReplay(history, default), Is.Not.Null);
        Assert.That(calls, Is.EqualTo(2));
    });

    [Test]
    public void CancelledLoadCannotPopulateCacheAfterSelectionChange() => CoreTests.OwnerThread.Run(async () =>
    {
        var wait = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        using var client = new HttpClient(new Handler((_, _) =>
        {
            count++;
            started.TrySetResult();
            return wait.Task;
        }));
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var browser = new PlayerProfileBrowser(transport, auth, new PlayerProfileService(transport));
        using var stop = new CancellationTokenSource();
        var first = browser.Scores("42", Modes, ProfileList.All, 1, stop.Token);
        await started.Task;
        stop.Cancel();
        wait.SetResult(PageJson);
        try { await first; Assert.Fail("Late result accepted"); }
        catch (OperationCanceledException) { }
        await browser.Scores("42", Modes, ProfileList.All, 1, default);
        Assert.That(count, Is.EqualTo(2));
    });

    private static double Weighted(IEnumerable<double> points) =>
        points.OrderByDescending(value => value).Select((value, i) => value * Math.Pow(.965, i)).Sum();

    [TestCase(1)]
    [TestCase(5)]
    [TestCase(100)]
    [TestCase(135)]
    [TestCase(900)]
    public void PlusOneAccountsForDisplacedScores(int count)
    {
        var scores = Enumerable.Range(0, count).Select(i => 430.0 * Math.Pow(.997, i)).ToArray();
        var total = Weighted(scores);
        var threshold = PlusOne(scores.Take(100).ToArray(), count, total);
        if (count == 135)
        {
            // Even inserting at the very end gains 1 PP. The first page cannot prove that.
            Assert.That(threshold, Is.Null);
            threshold = PlusOne(scores, count, total);
            Assert.That(threshold, Is.EqualTo(1 / Math.Pow(.965, count)).Within(1e-8));
        }
        Assert.That(threshold, Is.Positive);
        Assert.That(Weighted(scores.Append(threshold!.Value)) - total, Is.EqualTo(1).Within(1e-8));
    }

    [Test]
    public void PlusOneRejectsIncompleteAndMismatchedResults()
    {
        Assert.That(PlusOne(Array.Empty<double>(), 0, 100), Is.Null);
        Assert.Throws<JsonException>(() => PlusOne(new[] { 50.0, 60 }, 2, 106));
        Assert.Throws<JsonException>(() => PlusOne(new[] { 100.0 }, 1, 300));
        Assert.Throws<JsonException>(() => PlusOne(new[] { 100.0 }, 2, 50));
        Assert.Throws<JsonException>(() => CompactPoints(CompactJson(1, 2, new[] { 22.0 }), 1));
        Assert.Throws<JsonException>(() => CompactPoints(CompactJson(1, 1, new[] { 22.0 }), 2));
        Assert.Throws<JsonException>(() => CompactPoints(CompactJson(1, 1, new[] { -1.0 }), 1));
    }

    private static string CompactJson(int page, int total, IEnumerable<double> scores) =>
        JsonConvert.SerializeObject(new
        {
            metadata = new { page, itemsPerPage = 100, total },
            data = scores.Select(pp => new { score = new { pp } })
        });

    [Test]
    public void PlusOneOnlyRequestsMoreScoresWhenNeededAndSeparatesContexts() => CoreTests.OwnerThread.Run(async () =>
    {
        var scores = Enumerable.Repeat(250d, 100).Append(10d).ToArray();
        var calls = new List<string>();
        using var client = new HttpClient(new Handler((uri, _) =>
        {
            calls.Add(uri.PathAndQuery);
            var page = uri.Query.Contains("page=2") ? 2 : 1;
            var list = uri.Query.Contains("leaderboardContext=4") ? new[] { 200.0 } : scores;
            return Task.FromResult(CompactJson(page, list.Length, list.Skip(100 * (page - 1)).Take(100)));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var browser = new PlayerProfileBrowser(transport, auth, new PlayerProfileService(transport));
        var player = new PlayerProfileSnapshot(RatingProvider.BeatLeader, "42", PlayerProfileState.Available,
            DateTimeOffset.UtcNow, Total: Weighted(scores), Context: "General");
        var result = await browser.BeatLeaderPlusOne(player, Modes, default);
        Assert.That(Weighted(scores.Append(result!.Value)) - player.Total, Is.EqualTo(1).Within(1e-8));
        Assert.That(calls, Has.Count.EqualTo(2));
        Assert.That(calls[0], Is.EqualTo("/player/42/scores/compact?type=ranked&sortBy=pp&order=desc&count=100&page=1&leaderboardContext=General"));
        Assert.That(await browser.BeatLeaderPlusOne(player, Modes, default), Is.EqualTo(result));
        var classic = new RankingModes("standard", 2);
        Assert.That(await browser.BeatLeaderPlusOne(player, classic, default), Is.Null);
        Assert.That(await browser.BeatLeaderPlusOne(player with { Total = null }, Modes, default), Is.Null);
        Assert.That(await browser.BeatLeaderPlusOne(player with { State = PlayerProfileState.Stale }, Modes, default), Is.Null);
        Assert.That(calls, Has.Count.EqualTo(2));
        var other = player with { Total = 200, Context = classic.ContextName };
        Assert.That(await browser.BeatLeaderPlusOne(other, classic, default), Is.EqualTo(1 / .965).Within(1e-9));
        Assert.That(calls, Has.Count.EqualTo(3));
        Assert.That(calls.Last(), Does.EndWith("leaderboardContext=4"));
    });

    [Test, Explicit("Read-only public BeatLeader profile and compact scores.")]
    public async Task LiveBeatLeaderPlusOne()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var profiles = new PlayerProfileService(transport);
        var browser = new PlayerProfileBrowser(transport, auth, profiles);
        var owner = Environment.GetEnvironmentVariable("BOARDX_TEST_PUBLIC_BL_ID");
        if (string.IsNullOrEmpty(owner))
        {
            var top = await transport.GetAsync(RatingProvider.BeatLeader,
                "https://api.beatleader.com/v2/players?page=1&count=1&sortBy=pp&order=desc", default);
            owner = ScoreJson.Id(ScoreJson.Read(top)["data"]![0]!["id"]);
        }
        profiles.SetAccount(owner);
        foreach (var mode in new[] { Modes, new RankingModes("standard", 2), new RankingModes("fs", 2), new RankingModes("dnc", 2) })
        {
            profiles.SetModes(mode);
            var player = await browser.Profile(owner, default);
            var result = await browser.BeatLeaderPlusOne(player, mode, default);
            TestContext.WriteLine($"{mode.ContextName}: {result:F4}");
            if (mode == Modes) Assert.That(result, Is.Positive);
        }
    }

    [Test, Explicit("Public BL endpoints only. Does not sign in or download replays.")]
    public async Task LiveBeatLeaderProfile()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var profiles = new PlayerProfileService(transport);
        var browser = new PlayerProfileBrowser(transport, auth, profiles);
        var top = await transport.GetAsync(RatingProvider.BeatLeader,
            "https://api.beatleader.com/v2/players?page=1&count=1&sortBy=pp&order=desc", default);
        var id = ScoreJson.Id(ScoreJson.Read(top)["data"]![0]!["id"]);
        profiles.SetAccount(id);
        var profile = await browser.Profile(id, default);
        Assert.That(profile.State, Is.EqualTo(PlayerProfileState.Available));
        Assert.That((await browser.Mini(profile, Modes, default)).Global, Is.Not.Empty);
        Assert.That((await browser.Timeline(id, Modes, default)).Points.Any(v => v.HasValue), Is.True);
        foreach (var tab in new[] { ProfileList.All, ProfileList.Ranked, ProfileList.Attempts })
        {
            var page = await browser.Scores(id, Modes, tab, 1, default);
            Assert.That(page.Plays, Is.Not.Empty);
            if (tab != ProfileList.Attempts) continue;
            var chart = await browser.Resolve(page.Plays[0].Chart.Map, default);
            Assert.That(chart.Id, Is.EqualTo(page.Plays[0].Chart.Id));
            var history = await browser.Attempts(id, chart, default);
            Assert.That(history.Plays, Is.Not.Empty);
            TestContext.WriteLine($"Attempts: {history.Total}, replay links: {history.Plays.Count(p => p.Replay != null)}");
        }
    }
}
