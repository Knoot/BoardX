using BoardX.Core;
using Newtonsoft.Json;
using NUnit.Framework;
using static BoardX.Core.AccSaberProfileData;

namespace BoardX.Tests;

public sealed class AccSaberProfileTests
{
    private static readonly RankingModes Modes = RankingModes.Default;
    private const string ChartId = "11111111-2222-3333-4444-555555555555";
    private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly ProfileChart Chart = new(ChartId, new MapContext(Hash, "ExpertPlus", "Standard"), "Song", "Artist");

    private const string TrueId = "b0000000-0000-0000-0000-000000000001";
    private const string OverallId = "b0000000-0000-0000-0000-000000000005";

    [Test]
    public void CategoriesAndSkillUseIdentityAndCodes()
    {
        var profile = JsonConvert.SerializeObject(new { id = "42", country = "ru", statistics = new[]
        {
            new { userId = "42", categoryId = TrueId, ranking = 4, countryRanking = 1, ap = 91.5 },
            new { userId = "42", categoryId = OverallId, ranking = 5, countryRanking = 2, ap = 101.4 }
        } });
        var data = Profile(profile, "42").Categories;
        Assert.That(data[0].Country, Is.EqualTo("RU"));
        Assert.That(data[0].Total, Is.EqualTo(101.4));
        Assert.That(data[1].GlobalRank, Is.EqualTo(4));
        Assert.That(data[2].Total, Is.Null);
        Assert.Throws<JsonException>(() => Profile(profile, "43"));
        var skills = Skills("""{"userId":"42","skills":[{"categoryCode":"tech_acc","skillLevel":48.2}]}""", "42");
        Assert.That(skills[3], Is.EqualTo(48.2));
        Assert.That(skills[1], Is.Null);
        Assert.That(Threshold("""{"userId":"42","categoryCode":"overall"}""", "42", AccCategory.Overall).Value, Is.Null);
        Assert.Throws<JsonException>(() => Threshold("""{"userId":"42","categoryCode":"overall"}""", "42", AccCategory.Tech));
    }

    [Test]
    public void ChangeHistoryUsesMidnightInsteadOfLastPlayToday()
    {
        var json = JsonConvert.SerializeObject(new[]
        {
            new { userId = "42", categoryId = TrueId, createdAt = "2026-12-24T03:40:00Z", ap = 90, ranking = 42 },
            new { userId = "42", categoryId = TrueId, createdAt = "2026-12-27T20:00:00.123456Z", ap = 95, ranking = 40 },
            new { userId = "42", categoryId = TrueId, createdAt = "2026-12-28T11:10:40Z", ap = 100, ranking = 35 }
        });
        var now = DateTimeOffset.Parse("2026-12-28T15:00:00Z");
        var trend = Trend(json, "42", AccCategory.True, now);
        Assert.That(trend.Places[^1], Is.EqualTo(40));
        Assert.That(trend.Points[^1], Is.EqualTo(95));
        Assert.That(trend.Points[^2], Is.EqualTo(90));
        Assert.That(trend.Points[^3], Is.EqualTo(90));
        Assert.That(trend.Points[0], Is.Null);
        Assert.Throws<JsonException>(() => Trend(json, "42", AccCategory.Tech, now));
    }

    [Test]
    public void CountryRankingIsScopedAndCentered()
    {
        var json = JsonConvert.SerializeObject(new { content = Enumerable.Range(1, 10).Select(i =>
            new { country = "RU", ranking = i + 100, userId = i, userName = "Test", countryRanking = i, ap = 500 - i }) });
        Assert.That(Rankings(json, "6", "RU").Select(r => r.Rank), Is.EqualTo(new[] { 4, 5, 6, 7, 8 }));
        Assert.That(Rankings(json, "6", null)[2].Rank, Is.EqualTo(106));
        Assert.Throws<JsonException>(() => Rankings(json, "6", "US"));
        Assert.That(RankPath(AccCategory.Standard, 1, "RU"), Is.EqualTo("leaderboards/standard_acc?page=0&size=5&country=RU"));
    }

    [Test]
    public void FilterAndPagingParametersAreTabSpecific()
    {
        var order = new ProfileListOptions(ProfileSort.Stars, true, "A & B", 3.5m, 9);
        Assert.That(ListPath(AccCategory.Tech, ProfileList.Missing, 2, order, null),
            Is.EqualTo("missing-maps?page=2&size=6&sort=complexity,asc&categoryId=tech_acc&search=A%20%26%20B&complexityMin=3.5&complexityMax=9"));
        Assert.That(ListPath(AccCategory.Overall, ProfileList.All, 0, new ProfileListOptions(ProfileSort.PP), null),
            Is.EqualTo("scores?page=0&size=6&sort=ap,desc"));
        Assert.That(ListPath(AccCategory.Tech, ProfileList.Current, 1, default, Chart),
            Is.EqualTo("plays?page=1&size=5&sort=endedAt,desc&mapDifficultyId=" + ChartId));
        Assert.That(ListPath(AccCategory.Tech, ProfileList.Attempts, 0, default, null),
            Is.EqualTo("plays?page=0&size=6&sort=endedAt,desc"));
    }

    [Test]
    public void MissingMapsResolveByMapAndDifficultyBeforeDownload()
    {
        const string mapId = "22222222-2222-2222-2222-222222222222";
        var item = new { mapId, id = ChartId, difficulty = "EXPERT_PLUS", characteristic = "Standard",
            categoryId = TrueId, complexity = 7.4, rankedAt = "2026-12-24T15:00:00Z", coverUrl = "https://other.example/f.jpg" };
        var json = JsonConvert.SerializeObject(new { number = 0, size = 6, totalElements = 1, content = new[] { item } });
        var map = Page(json, "42", Modes, ProfileList.Missing, 0, null).AccMaps!.Single();
        Assert.That(map.Cover, Is.Null);
        Assert.That(PreviewHash("https://eu.cdn.beatsaver.com/" + Hash + ".jpg"), Is.EqualTo(Hash));
        Assert.That(PreviewHash("https://cdn.beatsaver.com/unknown.jpg"), Is.Null);
        Assert.That(map.Category, Is.EqualTo("True"));
        var detail = JsonConvert.SerializeObject(new { id = mapId, songHash = Hash, difficulties = new[] { item } });
        Assert.That(Resolve(detail, Modes, null, map).Map, Is.EqualTo(Chart.Map));
        Assert.Throws<ProviderException>(() => Resolve(detail, Modes, null, map with { Id = mapId }));
        Assert.Throws<JsonException>(() => Resolve(detail, Modes, null, map with { MapId = ChartId }));
        Assert.Throws<JsonException>(() => Page(json, "42", Modes, ProfileList.Missing, 1, null));
    }

    [Test]
    public void NativeReplayUsesExactEndTimeAndRequiresMatchingBsor()
    {
        var attempt = new { endedAt = "2026-12-28T16:41:10.145294Z", scoreNoMods = 1234, accuracy = .97,
            endType = "completed", hasReplay = true, map = new { id = ChartId, difficulty = "EXPERT_PLUS", characteristic = "Standard" } };
        var json = JsonConvert.SerializeObject(new { number = 0, size = 5, totalElements = 1, content = new[] { attempt } });
        var replay = Page(json, "42", Modes, ProfileList.Current, 0, Chart).Plays.Single().Replay!;
        Assert.That(replay.ReplayUri!.OriginalString, Is.EqualTo(Api + "users/42/plays/2026-12-28T16%3A41%3A10.145294Z/replay.bsor"));
        Assert.That(ReplayRules.MatchesAttempt(replay, "42", Hash, "ExpertPlus", "Standard", 1234, "1798476070"), Is.True);
        Assert.That(ReplayRules.MatchesAttempt(replay, "42", Hash, "ExpertPlus", "Standard", 1234, "1798476069"), Is.False);
        Assert.That(ReplayRules.MatchesAttempt(replay, "43", Hash, "ExpertPlus", "Standard", 1234, "1798476070"), Is.False);
        Assert.That(Page(json.Replace("true", "false"), "42", Modes, ProfileList.Current, 0, Chart).Plays.Single().Replay, Is.Null);
        Assert.Throws<JsonException>(() => Page(json.Replace("EXPERT_PLUS", "HARD"), "42", Modes, ProfileList.Current, 0, Chart));
    }

    [TestCase(RatingProvider.BeatLeader)]
    [TestCase(RatingProvider.ScoreSaber)]
    public void LinkedScoreMustMatchOwnerDifficultyAndBaseScore(RatingProvider provider)
    {
        var link = new AccReplay("42", 1234, "65", "76");
        var json = provider == RatingProvider.BeatLeader
            ? JsonConvert.SerializeObject(new { id = 65, playerId = "42", song = new { hash = Hash }, baseScore = 1234,
                difficulty = new { difficultyName = "ExpertPlus", modeName = "Standard" }, replay = "https://cdn.replays.beatleader.com/a.bsor" })
            : JsonConvert.SerializeObject(new { score = new { id = 76, player = new { id = "42" }, unmodifiedScore = 1234,
                hasReplay = true }, leaderboard = new { map = new { hash = Hash }, difficulty = new { difficulty = 9, gameMode = "SoloStandard" } } });
        Assert.That(LinkedReplay(json, Chart, link, provider).Provider, Is.EqualTo(provider));
        Assert.Throws<JsonException>(() => LinkedReplay(json, Chart, link with { Owner = "43" }, provider));
        Assert.Throws<JsonException>(() => LinkedReplay(json, Chart, link with { BaseScore = 1235 }, provider));
        Assert.Throws<JsonException>(() => LinkedReplay(json.Replace(Hash, new string('b', 40)), Chart, link, provider));
    }

    [Test]
    public void ReplayReturnKeepsCategoryAndHistoryKindIndependentOfPrimary()
    {
        var board = new LeaderboardQuery(RatingProvider.ScoreSaber, Chart.Map);
        var state = new ProfileReplayState(board, "42", true, ProfileList.Current, new int[5], Chart, 3,
            provider: AS, category: AccCategory.Tech, accAttempts: true);
        var saved = new ReplayPageReturn(board, state);
        saved.ExitMenu();
        saved.Complete(true);
        var restored = saved.TakeProfile(board, "42")!;
        Assert.That(restored.Provider, Is.EqualTo(AS));
        Assert.That(restored.Category, Is.EqualTo(AccCategory.Tech));
        Assert.That(restored.AccAttempts, Is.True);
        Assert.That(restored.HistoryPage, Is.EqualTo(3));
    }

    [Test, Explicit("Public read-only AS profile, score references and chart metadata. No replay or map download.")]
    public async Task LiveAccSaberProfile()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        using var auth = new BeatLeaderAuthentication(_ => { });
        var browser = new PlayerProfileBrowser(transport, auth, new PlayerProfileService(transport));
        var owner = Environment.GetEnvironmentVariable("BOARDX_TEST_PUBLIC_AS_ID");
        if (string.IsNullOrEmpty(owner))
        {
            var top = await transport.GetAsync(AS, Api + "leaderboards/overall?page=0&size=5", default);
            owner = ScoreJson.Id(ScoreJson.Read(top)["content"]![0]!["userId"]);
        }
        var summary = await browser.AccSummary(owner, default);
        Assert.That(summary.Categories[0].Total, Is.Positive);
        Assert.That((await browser.AccSkills(owner, default)).Any(v => v.HasValue), Is.True);
        foreach (var category in new[] { AccCategory.Overall, AccCategory.True })
        {
            var player = summary.Categories[(int)category];
            var trend = await browser.AccTimeline(owner, category, default);
            Assert.That(trend.Points.Length, Is.EqualTo(30));
            await browser.AccPlusOne(owner, category, default);
            var entries = await browser.AccRanks(player, category, category == AccCategory.True, default);
            Assert.That(entries.Any(e => e.Id == owner), Is.True);
        }
        Task<ProfilePage> Load(ProfileList tab, ProfileChart? chart = null, bool attempts = false,
            AccCategory category = AccCategory.Overall) =>
            browser.AccPage(owner, Modes, category, tab, 0, default, chart, attempts, default);
        var scores = await Load(ProfileList.All);
        var chart = scores.Plays.First().Chart;
        var current = await browser.AccResolve(Modes, chart.Map, null, default);
        Assert.That(current.Id, Is.EqualTo(chart.Id));
        var history = await Load(ProfileList.Current, current);
        Assert.That(history.Plays, Is.Not.Empty);
        if (history.Plays.FirstOrDefault(p => p.AccReplay != null)?.AccReplay is { } link)
        {
            var replay = await browser.AccLinkedReplay(chart, link, default);
            Assert.That(replay?.PlayerId, Is.EqualTo(owner));
            TestContext.WriteLine("Verified linked score: " + replay!.Provider);
        }
        var attempts = await Load(ProfileList.Attempts);
        if (attempts.AccMaps!.FirstOrDefault() is { } attempt)
        {
            var selected = await browser.AccResolve(Modes, null, attempt, default);
            var plays = await Load(ProfileList.Current, selected, true);
            Assert.That(plays.Plays, Is.Not.Empty);
            TestContext.WriteLine("Available native replay links: " + plays.Plays.Count(p => p.Replay != null));
        }
        var missing = await Load(ProfileList.Missing, category: AccCategory.True);
        if (missing.AccMaps!.FirstOrDefault() is { } map)
        {
            Assert.That(map.Category, Is.EqualTo("True"));
            Assert.That((await browser.AccResolve(Modes, null, map, default)).Id, Is.EqualTo(map.Id));
        }
    }
}
