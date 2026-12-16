using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class MapSkillTriangleTests
{
    private static readonly MapContext Map = new(new string('A', 40), "Expert", "Standard");
    private static readonly BeatLeaderSkillRatings Normal = new(8, 7.5, 5, 15);
    private static readonly BeatLeaderSkillRatings Slower = new(5, 3, 2, 9);
    private static readonly BeatLeaderSkillRatings Faster = new(10, 12, 8, 16);
    private static readonly BeatLeaderSkillRatings SuperFast = new(12, 15, 10, 20);

    private static RatingMapMetadata Metadata(BeatLeaderMapRatings? profiles) =>
        new(RatingMapKey.For(RatingProvider.BeatLeader, Map), MapRanking.Unranked, "Unranked", 8, false, default,
            BeatLeader: profiles, Authenticated: true);

    [TestCase(0, 0)]
    [TestCase(7.5, .5)]
    [TestCase(15, 1)]
    [TestCase(22, 1)]
    public void NormalizesEachAxis(double rating, double expected) =>
        Assert.That(MapSkillNormalization.Normalize(rating), Is.EqualTo(expected));

    [TestCase(null)]
    [TestCase(-1d)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.NegativeInfinity)]
    public void RejectsInvalidOrAbsentValues(double? rating) =>
        Assert.That(MapSkillNormalization.FromRatings(rating, 8, 5), Is.Null);

    [Test]
    public void GeometryReachesAxesAndUsesOriginForZero()
    {
        var outline = SkillTriangleGeometry.Outline;
        Assert.That(outline.Tech.X, Is.LessThan(0));
        Assert.That(outline.Tech.Y, Is.Positive);
        Assert.That(outline.Acc, Is.EqualTo(new TrianglePoint(-outline.Tech.X, outline.Tech.Y)));
        Assert.That(outline.Pass, Is.EqualTo(new TrianglePoint(0, -1)));
        var figure = MapSkillNormalization.FromRatings(0, 7.5, 22);
        Assert.That(figure, Is.EqualTo(new SkillTriangleGeometry(default, outline.Acc.Scale(.5), outline.Pass)));
        Assert.That(MapSkillNormalization.FromRatings(0, 0, 0), Is.Null);
    }

    [Test]
    public void SwitchingSpeedUsesOriginalProfilesEveryTime()
    {
        var metadata = Metadata(new(0, Normal, Slower, Faster, SuperFast, null));
        var expected = new[] { Normal, Slower, Faster, SuperFast, Normal };
        var speeds = new[] { MapRatingSpeed.Normal, MapRatingSpeed.Slower, MapRatingSpeed.Faster,
            MapRatingSpeed.SuperFast, MapRatingSpeed.Normal };
        for (var i = 0; i < speeds.Length; i++)
            Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, new(speeds[i], default)), Is.EqualTo(expected[i]));
        Assert.That(metadata.BeatLeader!.Normal, Is.SameAs(Normal));
        Assert.That(metadata.Ranking, Is.EqualTo(MapRanking.Unranked));
        Assert.That(metadata.Status, Is.EqualTo("Unranked"));
        Assert.That(metadata.Difficulty, Is.EqualTo(8));
    }

    [Test]
    public void AppliesAdditionalCoefficientsOnlyToSkillsAndKeepsUnclampedRatings()
    {
        var metadata = Metadata(new(0, Normal, Slower, Faster, SuperFast, new Dictionary<string, double>
        {
            ["fs"] = .25, ["da"] = .25, ["nb"] = -.125,
            ["pm"] = 0, ["nf"] = -1, ["sc"] = 9, ["sa"] = 9, ["if"] = 9, ["custom"] = 9
        }));
        var modifiers = new MapModifierSnapshot(MapRatingSpeed.Faster,
            MapRatingModifiers.DisappearingArrows | MapRatingModifiers.NoBombs | MapRatingModifiers.ProMode | MapRatingModifiers.NoArrows);
        var effective = BeatLeaderEffectiveRatings.Calculate(metadata, modifiers)!;
        Assert.That(effective, Is.EqualTo(new BeatLeaderSkillRatings(10, 13.5, 9, 18)));
        Assert.That(MapSkillNormalization.FromRatings(effective.Tech, effective.Acc, effective.Pass)!.Value.Pass,
            Is.EqualTo(SkillTriangleGeometry.Outline.Pass));
        Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, modifiers), Is.EqualTo(effective));
        Assert.That(metadata.BeatLeader!.FasterSong, Is.EqualTo(Faster));
    }

    [TestCase(0, 11.506705, 4.571715, 13.253788, 10.392517)]
    [TestCase(1, 10.330034, 4.335897, 12.2439165, 8.632603)]
    [TestCase(2, 13.693076, 4.991789, 15.295416, 12.825233)]
    [TestCase(3, 17.177828, 5.6036677, 18.625763, 17.003174)]
    public void StockSpeedUsesPublicResonationRatings(int speed, double stars, double tech, double acc, double pass)
    {
        var result = BeatLeaderEffectiveRatings.Calculate(Resonation(), new((MapRatingSpeed)speed, default));
        Assert.That(result, Is.EqualTo(new BeatLeaderSkillRatings(stars, tech, acc, pass)));
    }

    [Test]
    public void RealNoObstaclesCoefficientChangesSkillsButPreservesStarsAndRankedStatus()
    {
        var metadata = Resonation();
        var modifiers = new MapModifierSnapshot(MapRatingSpeed.Faster, MapRatingModifiers.NoObstacles);
        var rating = BeatLeaderEffectiveRatings.Calculate(metadata, modifiers)!;
        Assert.Multiple(() =>
        {
            Assert.That(rating.Stars, Is.EqualTo(13.693076));
            Assert.That(rating.Tech, Is.EqualTo(3.9934312).Within(1e-6));
            Assert.That(rating.Acc, Is.EqualTo(12.2363328).Within(1e-6));
            Assert.That(rating.Pass, Is.EqualTo(10.2601864).Within(1e-6));
            Assert.That(metadata.Ranking, Is.EqualTo(MapRanking.Ranked));
            Assert.That(metadata.BeatLeader!.Status, Is.EqualTo(3));
            Assert.That(metadata.Difficulty, Is.EqualTo(11.506705));
        });
    }

    [Test]
    public void IncludesOtherRegisteredStockCoefficients()
    {
        var metadata = Metadata(new(0, Normal, Slower, Faster, SuperFast, new Dictionary<string, double>
        {
            ["sa"] = .125, ["if"] = .125, ["be"] = -.25, ["zm"] = -.5, ["nf"] = -1
        }));
        var active = MapRatingModifiers.StrictAngles | MapRatingModifiers.InstaFail
            | MapRatingModifiers.BatteryEnergy | MapRatingModifiers.ZenMode;
        Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, new(default, active)),
            Is.EqualTo(new BeatLeaderSkillRatings(8, 3.75, 2.5, 7.5)));
    }

    private static RatingMapMetadata Resonation()
    {
        var map = new MapContext("9102a2152ed870745006858ea037818f6a1eae81", "ExpertPlus", "Standard");
        var json = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "bl-resonation-ratings.json"));
        return RestRatingMetadataProvider.Parse(RatingMapKey.For(RatingProvider.BeatLeader, map), json)!;
    }

    [Test]
    public void AbsentSpeedObjectKeepsNormalAndIgnoresCoefficients()
    {
        var metadata = Metadata(new(0, Normal, null, null, null, new Dictionary<string, double> { ["fs"] = .25 }));
        Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, new(MapRatingSpeed.Faster, default)), Is.EqualTo(Normal));
    }

    [Test]
    public void AbsentAndPartialSpeedProfilesNeverBorrowNormalValues()
    {
        var partial = new BeatLeaderSkillRatings(0, null, 4, 0);
        var metadata = Metadata(new(0, Normal, partial, null, SuperFast, null));
        Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, new(MapRatingSpeed.Faster, default)), Is.Null);
        Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, new(MapRatingSpeed.Slower, default)), Is.EqualTo(partial));
        Assert.That(BeatLeaderEffectiveRatings.Calculate(null, default), Is.Null);
        Assert.That(BeatLeaderEffectiveRatings.Calculate(Metadata(null), default), Is.EqualTo(new BeatLeaderSkillRatings(8, null, null, null)));
    }

    [TestCase(-2d)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.MaxValue)]
    public void InvalidComputedValuesAreUnavailable(double coefficient)
    {
        var metadata = Metadata(new(0, Normal, Slower, Faster, SuperFast,
            new Dictionary<string, double> { ["nb"] = coefficient }));
        Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, new(MapRatingSpeed.Faster, MapRatingModifiers.NoBombs)),
            Is.EqualTo(new BeatLeaderSkillRatings(10, null, null, null)));
    }

    [Test]
    public void ParsedCoefficientsDistinguishMissingNullInvalidAndZero()
    {
        var json = $$$"""
             {"song":{"hash":"{{{Map.Hash}}}"},"difficulty":{"difficultyName":"Expert","modeName":"Standard",
             "status":0,"stars":8,"techRating":7,"accRating":4,"passRating":12,"modifiersRating":{},
             "modifierValues":{"gn":0,"na":null,"nb":"bad"} } }
             """;
        var metadata = RestRatingMetadataProvider.Parse(RatingMapKey.For(RatingProvider.BeatLeader, Map), json)!;
        var ratings = metadata.BeatLeader!;
        Assert.That(ratings.ModifierValues!["gn"], Is.Zero);
        Assert.That(ratings.ModifierValues.ContainsKey("no"), Is.False);
        Assert.That(ratings.UnavailableModifierValues!.ContainsKey("no"), Is.False);
        Assert.That(ratings.UnavailableModifierValues["na"], Is.EqualTo(BeatLeaderRatingFieldState.Null));
        Assert.That(ratings.UnavailableModifierValues["nb"], Is.EqualTo(BeatLeaderRatingFieldState.Invalid));
        var active = MapRatingModifiers.GhostNotes | MapRatingModifiers.NoArrows | MapRatingModifiers.NoBombs | MapRatingModifiers.NoObstacles;
        Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, new(default, active)), Is.EqualTo(ratings.Normal));
        Assert.That(BeatLeaderEffectiveRatings.Calculate(metadata, new(MapRatingSpeed.Faster, active))!.Stars, Is.Null);
    }

    [Test]
    public void HoverUpdatesInPlaceAndClosesOnContextChangeOrPrivateInvalidation()
    {
        var hover = new MapSkillHover();
        hover.Update(Map, true, true);
        hover.SetHovered(true);
        Assert.That(hover.Visible, Is.True);
        hover.Update(Map, true, false);
        Assert.That(hover.Visible, Is.False);
        hover.Update(Map, true, true);
        Assert.That(hover.Visible, Is.True);
        hover.Update(Map, false, true);
        Assert.That(hover.Visible, Is.False);
        hover.SetHovered(true);
        var difficulty = new MapContext(Map.Hash, "ExpertPlus", Map.Mode);
        hover.Update(difficulty, false, true);
        Assert.That(hover.Visible, Is.False);
        hover.SetHovered(true);
        hover.Update(new MapContext(difficulty.Hash, difficulty.Difficulty, "OneSaber"), false, true);
        Assert.That(hover.Visible, Is.False);
        hover.SetHovered(true);
        hover.Update(new MapContext(new string('B', 40), Map.Difficulty, Map.Mode), false, true);
        Assert.That(hover.Visible, Is.False);
        hover.Update(null, false, true);
        Assert.That(hover.Visible, Is.False);
    }
}
