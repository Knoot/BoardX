using System;
using System.Runtime.CompilerServices;

namespace BoardX.Core;

internal static class LocalPoints
{
    // Approximate scale from Default leaderboard 283461. The server rounds individual PP to 3 decimals.
    private const double DefaultScale = 42.1139;

    // Each immutable speed profile belongs to one map. Share the curve across its rows and pages.
    private static readonly ConditionalWeakTable<BeatLeaderSkillRatings, BeatLeaderV4Curve> BeatLeaderCurves = new();

    internal static double? Estimate(RatingMapMetadata metadata, ScoreRow row, PointsCurve? scoreSaber = null)
    {
        if (metadata.Ranking != MapRanking.Ranked || !(row.Accuracy > 0 && row.Accuracy <= 1)) return null;
        double? estimate = metadata.Key.Provider switch
        {
            RatingProvider.BeatLeader when metadata.BeatLeader is { Status: 3 } ratings =>
                BeatLeader(ratings, row.Accuracy, row.Modifiers, metadata.Key.Map.Modes.BeatLeader),
            RatingProvider.AccSaberReloaded when metadata.Difficulty is >= 0 =>
                PointsCurve.AccSaber.Evaluate(row.Accuracy) * (metadata.Difficulty + 18) * 61,
            RatingProvider.ScoreSaber when metadata.Key.Map.Modes.ScoreSaber == 1 && metadata.ScoreSaberRealmId == 1
                && metadata.ScoreSaberPositiveModifiers == false && metadata.Difficulty > 0 && metadata.ScoreSaberMaxScore > 0 =>
                ScoreSaber(PointsCurve.ScoreSaberDefault, metadata.ScoreSaberMaxScore.Value, row) * metadata.Difficulty * DefaultScale,
            RatingProvider.ScoreSaber when scoreSaber != null && SupportsCurve(metadata) =>
                ScoreSaber(scoreSaber, metadata.ScoreSaberMaxScore!.Value, row),
            _ => null
        };
        return estimate is >= 0 and < double.PositiveInfinity ? estimate : null;
    }

    internal static bool SupportsCurve(RatingMapMetadata metadata) =>
        metadata.Key.Provider == RatingProvider.ScoreSaber && metadata.Key.Context == metadata.Key.Map.Modes.RealmKey
        && metadata.Key.Map.Modes.ScoreSaber == ScoreSaberProvider.Ppv3Realm
        && metadata.Ranking == MapRanking.Ranked && metadata.ScoreSaberRealmId == metadata.Key.Map.Modes.ScoreSaber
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

    private static double? BeatLeader(BeatLeaderMapRatings ratings, double accuracy, string? modifiers, string context)
    {
        if (context == "dnc" || context == "golf" && accuracy > 0.5) return null;
        var speedCode = "";
        bool smallCubes = false, proMode = false;
        if (ratings.Notes is not > 0 || ratings.NoteSpan is not (> 0 and < double.PositiveInfinity)) return null;
        var skills = ratings.Normal;
        double speed = 1, multiplier = 1;
        if (!string.IsNullOrEmpty(modifiers))
        {
            foreach (var mod in modifiers!.Split(','))
            {
                var code = mod.Trim().ToLowerInvariant();
                if (code is "" or "be" or "if") continue;
                if (context == "standard") return null;
                if (code == "nf") continue;
                if (code == "sc") smallCubes = true;
                if (code == "pm") proMode = true;
                if (code is "ss" or "fs" or "sf" or "bfs" or "bsf")
                {
                    if (speed != 1) return null;
                    speedCode = code;
                    speed = code == "ss" ? 0.85 : code is "fs" or "bfs" ? 1.2 : 1.5;
                    skills = code switch
                    {
                        "ss" => ratings.SlowerSong, "fs" => ratings.FasterSong, "sf" => ratings.SuperFastSong,
                        _ => ratings.AdditionalProfiles?.TryGetValue(code, out var extra) == true ? extra : null
                    };
                    continue;
                }
                if (ratings.ModifierValues == null || !ratings.ModifierValues.TryGetValue(code, out var delta)) return null;
                if (context == "golf" && delta < 0) return null;
                multiplier += delta;
            }
        }
        if (context is "ss" or "fs" or "sf" or "bfs" or "bsf" && speedCode != context
            || context == "scpm" && !(smallCubes && proMode)) return null;
        if (skills is not { Stars: > 0, Acc: > 0, Pass: >= 0, Tech: >= 0, PredictedAcc: >= 0 and <= 1 }
            || (skills.SliderPercentage ?? ratings.Normal.SliderPercentage) is not double sliders
            || !(sliders >= 0 && sliders <= 1) || !(multiplier > 0)) return null;
        var profile = new BeatLeaderV4Curve.Profile(skills.Acc.Value, skills.Pass.Value, skills.Tech.Value,
            skills.PredictedAcc.Value, sliders, ratings.Notes.Value, ratings.NoteSpan.Value / speed);
        if (!BeatLeaderCurves.TryGetValue(skills, out var curve))
            curve = BeatLeaderCurves.GetValue(skills, _ => new BeatLeaderV4Curve(profile));
        if (!curve.MatchesReportedStars(skills.Stars.Value)) return null;
        var golf = context == "golf";
        return curve.Calculate(golf ? 1 - accuracy : accuracy, profile, multiplier, golf);
    }
}
