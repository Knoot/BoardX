using System;
using System.Runtime.CompilerServices;

namespace BoardX.Core;

internal static class LocalPoints
{
    // Each immutable speed profile belongs to one map. Share the curve across its rows and pages.
    private static readonly ConditionalWeakTable<BeatLeaderSkillRatings, BeatLeaderV4Curve> BeatLeaderCurves = new();

    internal static double? Estimate(RatingMapMetadata metadata, ScoreRow row, PointsCurve? scoreSaber = null)
    {
        if (metadata.Ranking != MapRanking.Ranked || !(row.Accuracy > 0 && row.Accuracy <= 1)) return null;
        double? estimate = metadata.Key.Provider switch
        {
            RatingProvider.BeatLeader when metadata.BeatLeader is { Status: 3 } ratings =>
                BeatLeader(ratings, row.Accuracy, row.Modifiers),
            RatingProvider.AccSaberReloaded when metadata.Difficulty is >= 0 =>
                PointsCurve.AccSaber.Evaluate(row.Accuracy) * (metadata.Difficulty + 18) * 61,
            RatingProvider.ScoreSaber when scoreSaber != null && SupportsCurve(metadata) =>
                ScoreSaber(scoreSaber, metadata.ScoreSaberMaxScore!.Value, row),
            _ => null
        };
        return estimate is >= 0 and < double.PositiveInfinity ? estimate : null;
    }

    internal static bool SupportsCurve(RatingMapMetadata metadata) =>
        metadata.Key.Provider == RatingProvider.ScoreSaber && metadata.Key.Context == ScoreSaberProvider.RealmContext
        && metadata.Ranking == MapRanking.Ranked && metadata.ScoreSaberRealmId == ScoreSaberProvider.RealmId
        && metadata.ScoreSaberMaxScore > 0 && metadata.ScoreSaberPositiveModifiers == false;

    private static double? ScoreSaber(PointsCurve curve, long maximum, ScoreRow row)
    {
        if (!string.IsNullOrEmpty(row.Modifiers))
            foreach (var mod in row.Modifiers!.Split(','))
                if (mod.Trim().ToUpperInvariant() is "NA" or "NB" or "NO" or "SS" or "ZM") return 0;
        // Use the integer base score to avoid rounding the BL accuracy before interpolation.
        var accuracy = row.MatchFields.BaseScore is long score ? (double)score / maximum : row.Accuracy;
        return accuracy > 0 && accuracy <= 1 && Math.Abs(accuracy - row.Accuracy) < 0.00001
            ? curve.Evaluate(accuracy) : null;
    }

    private static double? BeatLeader(BeatLeaderMapRatings ratings, double accuracy, string? modifiers)
    {
        if (ratings.Notes is not > 0 || ratings.NoteSpan is not (> 0 and < double.PositiveInfinity)) return null;
        var skills = ratings.Normal;
        double speed = 1, multiplier = 1;
        if (!string.IsNullOrEmpty(modifiers))
        {
            foreach (var mod in modifiers!.Split(','))
            {
                var code = mod.Trim().ToLowerInvariant();
                if (code is "" or "nf" or "be" or "if") continue;
                if (code is "ss" or "fs" or "sf")
                {
                    if (speed != 1) return null;
                    speed = code == "ss" ? 0.85 : code == "fs" ? 1.2 : 1.5;
                    skills = code == "ss" ? ratings.SlowerSong : code == "fs" ? ratings.FasterSong : ratings.SuperFastSong;
                    continue;
                }
                if (ratings.ModifierValues == null || !ratings.ModifierValues.TryGetValue(code, out var delta)) return null;
                multiplier += delta;
            }
        }
        if (skills is not { Stars: > 0, Acc: > 0, Pass: >= 0, Tech: >= 0, PredictedAcc: >= 0 and <= 1 }
            || (skills.SliderPercentage ?? ratings.Normal.SliderPercentage) is not double sliders
            || !(sliders >= 0 && sliders <= 1) || !(multiplier > 0)) return null;
        var profile = new BeatLeaderV4Curve.Profile(skills.Acc.Value, skills.Pass.Value, skills.Tech.Value,
            skills.PredictedAcc.Value, sliders, ratings.Notes.Value, ratings.NoteSpan.Value / speed);
        if (!BeatLeaderCurves.TryGetValue(skills, out var curve))
            curve = BeatLeaderCurves.GetValue(skills, _ => new BeatLeaderV4Curve(profile));
        return curve.MatchesReportedStars(skills.Stars.Value) ? curve.Calculate(accuracy, profile, multiplier) : null;
    }
}
