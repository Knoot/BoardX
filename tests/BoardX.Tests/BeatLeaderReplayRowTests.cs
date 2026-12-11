using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class BeatLeaderReplayRowTests
{
    [TestCase(true)]
    [TestCase(false)]
    [TestCase(null)]
    public void ScoreSaberReplayFlagBelongsToTheReturnedScoreId(bool? hasReplay)
    {
        var fixture = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "ss-page.json"));
        var payload = JObject.Parse(fixture);
        if (hasReplay.HasValue) payload["data"]![0]!["hasReplay"] = hasReplay.Value;
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, new MapContext(new string('a', 40), "ExpertPlus", "Standard"));
        var page = ScoreSaberProvider.Parse(query, payload.ToString());
        var row = page.Rows[0];
        var personal = RestSecondaryProvider.Parse(new SecondaryQuery(RatingProvider.ScoreSaber, query.Map, row.Player.ProfileId),
            payload["data"]![0]!.ToString());
        Assert.That(personal.ScoreId, Is.EqualTo(row.ScoreId));
        Assert.That(row.HasScoreSaberReplay, Is.EqualTo(hasReplay));
        Assert.That(personal.HasScoreSaberReplay, Is.EqualTo(hasReplay));
        Assert.That(personal.WithPoints(null).HasScoreSaberReplay, Is.EqualTo(hasReplay));
        var own = new PersonalScoreSnapshot(page, PersonalStatus.Available, "", score: personal);
        var ordinary = ScoreOverview.Select(page, null, 0)!;
        var you = ScoreOverview.Select(page, own, -1)!;
        Assert.That(you.HasScoreSaberReplay, Is.EqualTo(hasReplay));
        Assert.That(you.ScoreId, Is.EqualTo(ordinary.ScoreId));
        Assert.That(ReplayRules.ScoreSaberUnavailable(you, true), Is.EqualTo(ReplayRules.ScoreSaberUnavailable(ordinary, true)));
        Assert.That(ReplayRules.ScoreSaberUnavailable(ordinary, true) == null, Is.EqualTo(hasReplay != false));
        if (hasReplay != false)
        {
            Assert.That(ReplayRules.ScoreSaberUnavailable(ordinary, null), Does.Contain("BeatmapKey unavailable"));
            Assert.That(ReplayRules.ScoreSaberUnavailable(ordinary, false), Does.Contain("does not match"));
        }
    }
    [TestCase("https://cdn.replays.beatleader.com/fixture.bsor", true)]
    [TestCase("https://api.beatleader.com/replays-storage/fixture.bsor", true)]
    [TestCase("https://storage.example.org/new/path/fixture", true)]
    [TestCase("https://cdn.replays.beatleader.com:444/fixture.bsor", true)]
    [TestCase("https://Example.org/A%2FB?token=a%2Fb", true)]
    [TestCase("http://cdn.replays.beatleader.com/fixture.bsor", false)]
    [TestCase("https://user@cdn.replays.beatleader.com/fixture.bsor", false)]
    [TestCase("/fixture.bsor", false)]
    [TestCase("https://", false)]
    [TestCase("", false)]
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
        var personal = RestSecondaryProvider.Parse(new SecondaryQuery(RatingProvider.BeatLeader, query.Map,
            page.Rows[0].Player.ProfileId), payload["data"]![0]!.ToString());
        Assert.That(page.Rows[0].BeatLeaderReplayUri?.OriginalString, Is.EqualTo(accepted ? link : null));
        Assert.That(personal.WithPoints(null).BeatLeaderReplayUri?.OriginalString, Is.EqualTo(accepted ? link : null));
        Assert.That(personal.ReplayLinkError, Is.EqualTo(page.Rows[0].ReplayLinkError));
        Assert.That(page.Rows[0].ReplayLinkError == null, Is.EqualTo(accepted));
        Assert.That(page.Rows[1].BeatLeaderReplayUri, Is.Null);
        Assert.That(page.Rows[1].ScoreId, Is.EqualTo("20900002"));
    }

    [TestCase(404, true)]
    [TestCase(410, true)]
    [TestCase(403, false)]
    [TestCase(500, false)]
    [TestCase(null, false)]
    public void ScoreSaberAbsentReplayResponseIsRecognized(int? status, bool missing) =>
        Assert.That(ReplayRules.IsMissingScoreSaberReplay(status), Is.EqualTo(missing));
}
