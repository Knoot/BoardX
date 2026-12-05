using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class BeatLeaderReplayRowTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void ScoreSaberReplayFlagBelongsToTheReturnedScoreId(bool hasReplay)
    {
        var fixture = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ss-page.json"));
        var payload = JObject.Parse(fixture);
        payload["data"]![0]!["hasReplay"] = hasReplay;
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, new MapContext(new string('a', 40), "ExpertPlus", "Standard"));
        var row = ScoreSaberProvider.Parse(query, payload.ToString()).Rows[0];
        var personal = RestSecondaryProvider.Parse(new SecondaryQuery(RatingProvider.ScoreSaber, query.Map, row.Player.ProfileId),
            payload["data"]![0]!.ToString());
        Assert.That(personal.ScoreId, Is.EqualTo(row.ScoreId));
        Assert.That(row.HasScoreSaberReplay, Is.EqualTo(hasReplay));
        Assert.That(personal.HasScoreSaberReplay, Is.EqualTo(hasReplay));
    }
    [TestCase("https://cdn.replays.beatleader.com/fixture.bsor", true)]
    [TestCase("https://cdn.replays.beatleader.com.example.org/fixture.bsor", false)]
    [TestCase("http://cdn.replays.beatleader.com/fixture.bsor", false)]
    [TestCase("https://cdn.replays.beatleader.com:444/fixture.bsor", false)]
    [TestCase("https://user@cdn.replays.beatleader.com/fixture.bsor", false)]
    [TestCase("/fixture.bsor", false)]
    [TestCase(null, false)]
    public void OptionalReplayLinkRemainsOnItsSourceRow(string? link, bool accepted)
    {
        var fixture = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "bl-page.json"));
        var payload = JObject.Parse(fixture);
        payload["data"]![0]!["replay"] = link;
        payload["data"]![1]!["replay"] = new JObject();
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, new MapContext(new string('a', 40), "ExpertPlus", "Standard"));
        var page = BeatLeaderProvider.Parse(query, payload.ToString());
        Assert.That(page.Rows[0].ScoreId, Is.EqualTo("20900001"));
        Assert.That(page.Rows[0].BeatLeaderReplayUri?.AbsoluteUri, Is.EqualTo(accepted ? link : null));
        Assert.That(page.Rows[1].BeatLeaderReplayUri, Is.Null);
        Assert.That(page.Rows[1].ScoreId, Is.EqualTo("20900002"));
    }
}
