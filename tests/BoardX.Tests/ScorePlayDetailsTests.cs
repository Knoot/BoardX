using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ScorePlayDetailsTests
{
    private static MapContext Map() => new(new string('a', 40), "ExpertPlus", "Standard");

    private static JObject Fixture(string name) => JObject.Parse(File.ReadAllText(
        Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", name)));

    [Test]
    public void BeatLeaderPreservesZeroAndDoesNotCoerceInvalidOptionalFields()
    {
        var payload = Fixture("bl-page.json");
        var row = payload["data"]![0]!;
        row["badCuts"] = 0;
        row["missedNotes"] = -1;
        row["bombCuts"] = 3;
        row["wallsHit"] = 2147483648L;
        row["pauses"] = "0";
        row["fullCombo"] = "true";

        var details = BeatLeaderProvider.Parse(new LeaderboardQuery(RatingProvider.BeatLeader, Map()),
            payload.ToString()).Rows[0].PlayDetails;
        Assert.That(details.BadCuts, Is.Zero);
        Assert.That(details.MissedNotes, Is.Null);
        Assert.That(details.BombCuts, Is.EqualTo(3));
        Assert.That(details.WallsHit, Is.Null);
        Assert.That(details.Pauses, Is.Null);
        Assert.That(details.FullCombo, Is.Null);
    }

    [Test]
    public void ScoreSaberPreservesExplicitFalseAndLeavesUnsupportedCountersUnknown()
    {
        var payload = Fixture("ss-page.json");
        var row = payload["data"]![0]!;
        row["badCuts"] = 0;
        row["missedNotes"] = 0;
        row["fullCombo"] = false;
        row["pauses"] = 0;
        var page = ScoreSaberProvider.Parse(new LeaderboardQuery(RatingProvider.ScoreSaber, Map()), payload.ToString());
        var personal = RestSecondaryProvider.Parse(new SecondaryQuery(RatingProvider.ScoreSaber, Map(), page.Rows[0].Player.ProfileId),
            row.ToString());
        Assert.That(page.Rows[0].PlayDetails.FullCombo, Is.False);
        Assert.That(personal.PlayDetails.FullCombo, Is.False);
        Assert.That(personal.PlayDetails.MissedNotes, Is.Zero);
        Assert.That(personal.PlayDetails.Pauses, Is.Null);
        Assert.That(personal.PlayDetails.BombCuts, Is.Null);
        Assert.That(personal.PlayDetails.WallsHit, Is.Null);
        Assert.That(page.Rows[1].PlayDetails.FullCombo, Is.Null);
    }
}
