using BoardX.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class NativeBeatLeaderMetadataTests
{
    [TestCase("deep-fake", "Hard", 402631, "3015251", null, 2.98, 6.04, 2.17)]
    [TestCase("tangerine-rays", "Expert", 1543631, "53f13x71", -.2, 2.97, 4.82, 1.52)]
    [TestCase("resonation", "ExpertPlus", 7249, "ffef91", -.2, 3.66, 10.60, 8.31)]
    public void NativeSnapshotsMatchControlCharts(string fixture, string difficulty, int id, string leaderboardId,
        double? no, double tech, double acc, double pass)
    {
        var json = Fixture(fixture);
        var key = Key(json, difficulty);
        var (native, chart) = Read(json);
        var status = chart["difficulty"]!.Value<int>("status");
        var entry = RestRatingMetadataProvider.ParseBeatLeaderNative(key, json)!;
        if (status == 0)
        {
            Assert.That(entry.Ranking, Is.EqualTo(MapRanking.Unranked));
            Assert.That(entry.Difficulty, Is.Null);
            Assert.That(entry.BeatLeader, Is.Null);
            // A separate per-chart response grants access. Its coefficients are deliberately different.
            var grant = entry with { Difficulty = 1 };
            entry = RestRatingMetadataProvider.ParseBeatLeaderNative(key, json, grant)!;
        }
        Assert.That(entry.LeaderboardId, Is.EqualTo(leaderboardId));
        Assert.That(entry.BeatLeaderDifficultyId, Is.EqualTo(id));
        if (no == null) Assert.That(entry.BeatLeader!.ModifierValues, Is.Null);
        else Assert.That(entry.BeatLeader!.ModifierValues!["no"], Is.EqualTo(no));
        Assert.That(entry.BeatLeader!.AdditionalProfiles!.Keys, Is.EquivalentTo(new[] { "bfs", "bsf" }));

        foreach (var (speed, prefix) in new[] { (MapRatingSpeed.Normal, ""), (MapRatingSpeed.Slower, "ss"),
                     (MapRatingSpeed.Faster, "fs"), (MapRatingSpeed.SuperFast, "sf") })
        {
            var raw = chart["difficulty"]!;
            if (prefix.Length != 0) raw = raw["modifiersRating"]!;
            var effective = BeatLeaderEffectiveRatings.Calculate(entry, new(speed, MapRatingModifiers.None))!;
            double? Expected(string field) => raw.Value<double?>(prefix.Length == 0
                ? char.ToLowerInvariant(field[0]) + field[1..] : prefix + field);
            Assert.That(effective, Is.EqualTo(new BeatLeaderSkillRatings(Expected("Stars"), Expected("TechRating"),
                Expected("AccRating"), Expected("PassRating"))));
        }
        var adjusted = BeatLeaderEffectiveRatings.Calculate(entry, new(MapRatingSpeed.Normal, MapRatingModifiers.NoObstacles))!;
        Assert.That(Math.Round(adjusted.Tech!.Value, 2), Is.EqualTo(tech));
        Assert.That(Math.Round(adjusted.Acc!.Value, 2), Is.EqualTo(acc));
        Assert.That(Math.Round(adjusted.Pass!.Value, 2), Is.EqualTo(pass));
        Assert.That(native["song"]!["hash"]!.Value<string>(), Is.EqualTo(key.Map.Hash));
    }

    [Test]
    public void ParserRejectsWrongChartAndAmbiguousMatchesAndPreservesCoefficientStates()
    {
        var json = Fixture("resonation");
        var key = Key(json, "ExpertPlus");
        var (root, chart) = Read(json);
        var difficulty = (JObject)chart["difficulty"]!;
        var mode = key with { Map = new(key.Map.Hash, key.Map.Difficulty, "OneSaber") };
        Assert.That(RestRatingMetadataProvider.ParseBeatLeaderNative(mode, json), Is.Null);
        var hash = key with { Map = new(new string('a', 40), key.Map.Difficulty, key.Map.Mode) };
        Assert.That(RestRatingMetadataProvider.ParseBeatLeaderNative(hash, json), Is.Null);
        var entries = (JArray)root["leaderboards"]!;
        entries.Add(chart.DeepClone());
        Assert.That(RestRatingMetadataProvider.ParseBeatLeaderNative(key, root.ToString()), Is.Null);
        entries.RemoveAt(1);

        difficulty.Remove("modifierValues");
        Assert.That(RestRatingMetadataProvider.ParseBeatLeaderNative(key, root.ToString())!.BeatLeader!.ModifierValues, Is.Null);
        difficulty["modifierValues"] = new JObject();
        Assert.That(RestRatingMetadataProvider.ParseBeatLeaderNative(key, root.ToString())!.BeatLeader!.ModifierValues, Is.Empty);
        difficulty["modifierValues"]!["no"] = 0;
        Assert.That(RestRatingMetadataProvider.ParseBeatLeaderNative(key, root.ToString())!.BeatLeader!.ModifierValues!["no"], Is.Zero);
    }

    [Test]
    public void PersistentSingleChartBlEntryIsNotReused() => CoreTests.OwnerThread.Run(async () =>
    {
        var key = Key(Fixture("resonation"), "ExpertPlus");
        var old = new RatingMapMetadata(key with { Context = "general" }, MapRanking.Ranked, "Ranked", 123, false, DateTimeOffset.UtcNow);
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, JsonConvert.SerializeObject(new[] { old }));
            var calls = 0;
            var cache = new RatingMetadataCache((_, _) =>
            {
                calls++;
                return Task.FromResult(RestRatingMetadataProvider.ParseBeatLeaderNative(key, Fixture("resonation")));
            }, file);
            var result = await cache.ResolveAsync(key, false, current => Assert.That(current.Difficulty, Is.EqualTo(11.506705)), default);
            await cache.FlushAsync();
            Assert.That(result?.Difficulty, Is.EqualTo(11.506705));
            Assert.That(calls, Is.EqualTo(1));
        }
        finally { File.Delete(file); }
    });

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "bl-native-" + name + ".json"));

    private static (JObject Root, JObject Chart) Read(string json)
    {
        var root = JObject.Parse(json);
        return (root, (JObject)root["leaderboards"]![0]!);
    }

    private static RatingMapKey Key(string json, string difficulty) =>
        RatingMapKey.For(RatingProvider.BeatLeader, new(JObject.Parse(json)["song"]!.Value<string>("hash")!, difficulty, "Standard"));
}
