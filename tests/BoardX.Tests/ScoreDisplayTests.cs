using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ScoreDisplayTests
{
    private static readonly MapContext Map = new(new string('a', 40), "ExpertPlus", "Standard");
    private static readonly DateTimeOffset Start = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [TestCase(59, "Just now")]
    [TestCase(60, "1 minute")]
    [TestCase(2700, "45 minutes")]
    [TestCase(3600, "1 hour")]
    [TestCase(43200, "12 hours")]
    [TestCase(86400, "1 day")]
    [TestCase(518400, "6 days")]
    [TestCase(604800, "1 week")]
    [TestCase(1814400, "3 weeks")]
    public void RelativeTimeUsesWholeEnglishUnits(int seconds, string expected) =>
        Assert.That(ScoreDisplay.RelativeTime(Start, Start.AddSeconds(seconds)), Is.EqualTo(expected));

    [Test]
    public void MonthsAndYearsUseCalendarBoundaries()
    {
        Assert.That(ScoreDisplay.RelativeTime(Start, Start.AddMonths(1)), Is.EqualTo("1 month"));
        Assert.That(ScoreDisplay.RelativeTime(Start, Start.AddMonths(8)), Is.EqualTo("8 months"));
        Assert.That(ScoreDisplay.RelativeTime(Start, Start.AddYears(1)), Is.EqualTo("1 year"));
        Assert.That(ScoreDisplay.RelativeTime(Start, Start.AddYears(2)), Is.EqualTo("2 years"));
        Assert.That(ScoreDisplay.RelativeTime(Start, Start.AddSeconds(-1)), Is.EqualTo("\u2014"));
    }

    [Test]
    public void ProvidersRequireTheirOwnTimeFormats()
    {
        Assert.That(ScoreDisplay.ResultTime(RatingProvider.BeatLeader, "1704067200"), Is.EqualTo(Start));
        Assert.That(ScoreDisplay.ResultTime(RatingProvider.ScoreSaber, "2024-01-01T00:00:00.000Z"), Is.EqualTo(Start));
        Assert.That(ScoreDisplay.ResultTime(RatingProvider.ScoreSaber, "2024-01-01T03:00:00+03:00"), Is.EqualTo(Start));
        Assert.That(ScoreDisplay.ResultTime(RatingProvider.BeatLeader, "1704067200000"), Is.Null);
        Assert.That(ScoreDisplay.ResultTime(RatingProvider.ScoreSaber, "2024-01-01T00:00:00"), Is.Null);
        Assert.That(ScoreDisplay.ResultTime(RatingProvider.ScoreSaber, "1704067200"), Is.Null);
        Assert.That(ScoreDisplay.ResultTime(RatingProvider.BeatLeader, null), Is.Null);
    }

    [TestCase(1, 2, 3, 4, false, "10", false, true)]
    [TestCase(1, 2, 3, 4, true, "10", false, true)]
    [TestCase(1, 2, null, null, true, "3+", false, true)]
    [TestCase(0, 0, null, null, true, "FC", true, false)]
    [TestCase(0, 0, null, null, false, "\u2014", false, false)]
    [TestCase(0, 0, 0, 0, false, "0", false, false)]
    public void MistakesKeepsMissingCountsAndReportsContradictoryCombo(int? bad, int? missed, int? bombs,
        int? walls, bool fc, string expected, bool combo, bool errors)
    {
        var details = new ScorePlayDetails(bad, missed, bombs, walls, 9, fc);
        Assert.That(ScoreDisplay.Mistakes(details), Is.EqualTo((expected, combo, errors)));
    }

    [TestCase(RatingProvider.BeatLeader)]
    [TestCase(RatingProvider.ScoreSaber)]
    [TestCase(RatingProvider.AccSaberReloaded)]
    [SetCulture("ru-RU")]
    public void PointsUseValueProviderAndResetWhenCellLosesItsValue(RatingProvider provider)
    {
        var player = new PlayerIdentity(provider.ToString(), "test-player");
        var score = new SecondaryScore(new SecondaryQuery(provider, Map, player.ProfileId), player, "1", 100, .9, 0, null, null);
        Assert.That(ScoreDisplay.Points(provider, 0), Is.EqualTo(("0.00", (RatingProvider?)provider)));
        Assert.That(ScoreDisplay.Points(new SecondaryCell(provider, SecondaryStatus.Available, "", score)),
            Is.EqualTo(("0.00*", (RatingProvider?)provider)));
        Assert.That(ScoreDisplay.Points(provider, 428.5).Text, Is.EqualTo("428.50"));
        Assert.That(ScoreDisplay.Points(provider, 546.47071).Text, Is.EqualTo("546.47"));
        var rounded = new SecondaryScore(score.Query, player, "2", 100, .9, 1234.567, null, null);
        Assert.That(ScoreDisplay.Points(new SecondaryCell(provider, SecondaryStatus.Available, "", rounded)),
            Is.EqualTo(("1234.57*", (RatingProvider?)provider)));
        Assert.That(ScoreDisplay.Points(provider, null), Is.EqualTo(("—", (RatingProvider?)null)));
        foreach (var status in new[] { SecondaryStatus.Loading, SecondaryStatus.NotFound, SecondaryStatus.Error,
                     SecondaryStatus.IdentityMismatch, SecondaryStatus.Unsupported, SecondaryStatus.Hidden })
            Assert.That(ScoreDisplay.Points(new SecondaryCell(provider, status, "", score)).ColorProvider, Is.Null);
    }

    [TestCase(0xFFFFFFu, true)]
    [TestCase(0x000000u, false)]
    [TestCase(0x505B69u, false)]
    public void BadgePicksHigherContrastForeground(uint color, bool dark) =>
        Assert.That(ScoreDisplay.UseDarkBadgeText(color), Is.EqualTo(dark));

    [Test]
    public async Task BeatLeaderProfileSurvivesPageBlockPersonalAndPointsCopy()
    {
        var payload = JObject.Parse(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "bl-page.json")));
        var original = (JObject)payload["data"]![0]!;
        var player = (JObject)original["player"]!;
        player["country"] = "ru";
        player["clans"] = JArray.Parse("""
            [{"id":1,"tag":"ONE","name":"First","color":"#47ffaf"},
             {"id":"2","tag":"TWO","color":"invalid"}, {"tag":"THREE"}, {"tag":{}}, null]
            """);
        original["timeset"] = new JObject();
        payload["metadata"]!["itemsPerPage"] = 100;
        var blocks = new LeaderboardBlockCache();
        var page = await blocks.LoadVisualAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map),
            new FixturePrimary(payload.ToString()), CancellationToken.None);
        var row = page.Rows[0];
        Assert.That(row.Timeset, Is.Null);
        Assert.That(row.Profile?.Country, Is.EqualTo("RU"));
        Assert.That(row.Profile!.Clans.Select(clan => clan.Tag), Is.EqualTo(new[] { "ONE", "TWO", "THREE" }));
        Assert.That(row.Profile.Clans.Select(clan => clan.Color), Is.EqualTo(new uint?[] { 0x47ffaf, null, null }));
        var personal = await new PersonalScoreLoader(new Local(row.Player), new PersonalNever(), blocks: blocks)
            .LoadAsync(page, false, CancellationToken.None);
        Assert.That(personal.Score!.WithPoints(null).Profile, Is.SameAs(row.Profile));
        var rest = RestSecondaryProvider.Parse(new SecondaryQuery(RatingProvider.BeatLeader, Map, row.Player.ProfileId), original.ToString());
        Assert.That(rest.Profile!.Clans[0].Name, Is.EqualTo("First"));
    }

    [Test]
    public void ScoreSaberDoesNotImportClansAndIgnoresMalformedProfileFields()
    {
        var player = JObject.Parse("""{"country":"QQ","clans":[{"tag":"BL"}]}""");
        Assert.That(ScoreJson.Profile(player, RatingProvider.ScoreSaber), Is.Null);
        player["country"] = "gb";
        var profile = ScoreJson.Profile(player, RatingProvider.ScoreSaber);
        Assert.That(profile?.Country, Is.EqualTo("GB"));
        Assert.That(profile!.Clans, Is.Empty);
        player["country"] = new JObject();
        Assert.That(ScoreJson.Profile(player, RatingProvider.ScoreSaber), Is.Null);
    }

    private sealed class FixturePrimary(string payload) : ILeaderboardProvider
    {
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token) =>
            Task.FromResult(BeatLeaderProvider.Parse(query, payload));
    }

    private sealed class Local(PlayerIdentity player) : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken token) => Task.FromResult<PlayerIdentity?>(player);
    }

    private sealed class PersonalNever : IPersonalScoreProvider
    {
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) =>
            throw new AssertionException("The primary block already supplies the personal result.");
    }
}
