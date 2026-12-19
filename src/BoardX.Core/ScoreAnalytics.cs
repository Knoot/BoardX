using System;
using System.Linq;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

internal sealed record ScoreHand(double? Average, double? Before, double? Center, double? After,
    double? PreSwing, double? PostSwing, double? TimeDependence, int? Misses, int? BadCuts, int? Bombs)
{
    internal bool Partial => Average == null || Before == null || Center == null || After == null
        || TimeDependence == null || Misses == null || BadCuts == null || Bombs == null;
}

internal sealed record ScoreAnalytics(double? JumpDistance, double? Height, double? X, double? Y, double? Z,
    ScoreHand Left, ScoreHand Right, int? Streak, double? FcAccuracy, double?[] Grid, double?[] Graph, double? Duration)
{
    internal bool Partial => JumpDistance == null || Height == null || X == null || Y == null || Z == null
        || Left.Partial || Right.Partial || Streak == null || Grid.Any(v => v == null)
        || Duration == null || Graph.Length == 0 || Graph.Any(v => v == null);

    internal (double? Time, double? Accuracy) At(double u)
    {
        if (Graph.Length == 0 || double.IsNaN(u)) return default;
        if (Graph.Length == 1) return (null, Graph[0]);
        u = Math.Max(0, Math.Min(1, u));
        var position = u * (Graph.Length - 1);
        // A normalized coordinate may round to either side of an exact sample.
        var nearest = Math.Round(position);
        if (Math.Abs(position - nearest) < 1e-11) position = nearest;
        var i = (int)position;
        var fraction = position - i;
        var left = Graph[i];
        var value = fraction == 0 ? left : left + (Graph[i + 1] - left) * fraction;
        return (u * Duration, value);
    }

    internal (double Position, double? Time, double? Accuracy) CursorAt(double u)
    {
        if (double.IsNaN(u) || Graph.Length == 0) return (0, null, null);
        if (Graph.Length == 1) return (0, null, Graph[0]);
        u = Math.Max(0, Math.Min(1, u));
        if (Duration is not double duration || duration <= 0) return (u, null, At(u).Accuracy);
        var second = Math.Min(Math.Floor(duration), Math.Round(u * duration, MidpointRounding.AwayFromZero));
        var position = second / duration;
        return (position, second, At(position).Accuracy);
    }

    internal static string FormatCursorTime(double seconds) =>
        Math.Floor(seconds / 60).ToString("00", CultureInfo.InvariantCulture) + ":"
        + (seconds % 60).ToString("00", CultureInfo.InvariantCulture);

    internal static bool NeedsLoad(int tab, bool accuracyHovered, ScoreOverview score) =>
        tab is >= 1 and <= 4 || tab == 0 && accuracyHovered && score.Provider == RatingProvider.ScoreSaber && score.CanShowFc;

    internal static double? GridPercentage(double? averageCut) => averageCut / 115 * 100;

    internal static ScoreAnalytics Parse(RatingProvider provider, string json)
    {
        var root = ScoreJson.Read(json);
        var bl = provider == RatingProvider.BeatLeader;
        var accuracy = bl ? root["accuracyTracker"] as JObject : root;
        var hit = bl ? root["hitTracker"] as JObject : root;
        var win = bl ? root["winTracker"] as JObject : root;
        var graph = bl ? (root["scoreGraphTracker"] as JObject)?["graph"] : root["scoreGraph"];
        if (root.Count != 0 && (bl ? accuracy == null && hit == null && win == null && graph == null
            : !root.Properties().Any(property => property.Name is "fcAcc" or "accLeft" or "accRight" or "gridCutDetails"
                or "jumpDistance" or "averageHeight" or "averageHeadPosition" or "endTime" or "scoreGraph" or "max115Streak"
                or "leftAverageCut" or "rightAverageCut" or "leftMiss" or "rightMiss" or "leftBadCuts" or "rightBadCuts"
                or "leftBombs" or "rightBombs" or "leftTimeDependence" or "rightTimeDependence")))
            throw new JsonException("Unrecognized score statistics payload.");
        var grid = bl ? accuracy?["gridAcc"] as JArray : (root["gridCutDetails"] as JObject)?["grid"] as JArray;
        var position = win?["averageHeadPosition"] as JObject;
        var cells = new double?[12];
        for (var i = 0; i < cells.Length; i++)
        {
            var source = bl ? (2 - i / 4) * 4 + i % 4 : i;
            var cell = Item(grid, source);
            if (bl)
            {
                var value = Number(cell, 0, 115);
                if (value > 0) cells[i] = value;
            }
            else if (cell is JObject entry && Count(entry["count"]) > 0)
                cells[i] = Number(entry["avgScore"], 0, 115);
        }
        var series = graph is JArray values && values.Count <= 8192
            ? values.Select(value => Number(value, 0, 1)).ToArray() : Array.Empty<double?>();
        var duration = Number(win?["endTime"], 0);
        return new(Number(win?["jumpDistance"], 0), Number(win?["averageHeight"], 0),
            Number(position?["x"]), Number(position?["y"]), Number(position?["z"]),
            Hand("left", "Left"), Hand("right", "Right"), Count(hit?[bl ? "maxStreak" : "max115Streak"]),
            bl ? null : Number(accuracy?["fcAcc"], 0, 1), cells, series, duration > 0 ? duration : null);

        ScoreHand Hand(string prefix, string suffix)
        {
            var cut = accuracy?[prefix + "AverageCut"] as JArray;
            return new(Number(accuracy?["acc" + suffix], 0, 115), Number(Item(cut, 0), 0, 70),
                Number(Item(cut, 1), 0, 15), Number(Item(cut, 2), 0, 30),
                bl ? Number(accuracy?[prefix + "Preswing"], 0) : null, bl ? Number(accuracy?[prefix + "Postswing"], 0) : null,
                Number(accuracy?[prefix + "TimeDependence"]), Count(hit?[prefix + "Miss"]),
                Count(hit?[prefix + "BadCuts"]), Count(hit?[prefix + "Bombs"]));
        }
    }

    private static JToken? Item(JArray? array, int index) => array != null && index < array.Count ? array[index] : null;
    private static int? Count(JToken? token) => token?.Type == JTokenType.Integer
        ? (int?)Number(token, 0, int.MaxValue) : null;
    internal static double? Number(JToken? token, double min = double.NegativeInfinity, double max = double.PositiveInfinity)
    {
        if (token?.Type is not (JTokenType.Float or JTokenType.Integer)) return null;
        if (!double.TryParse(token.ToString(Formatting.None), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value)) return null;
        return !double.IsNaN(value) && !double.IsInfinity(value) && value >= min && value <= max ? value : null;
    }
}

internal sealed record ScoreAnalyticsOverview(string? Platform, string? GameVersion, string? ModVersion,
    double? FcAccuracy, double? FcPp, double? AccuracyPp, double? PassPp, double? TechPp)
{
    internal static ScoreAnalyticsOverview Parse(JToken score)
    {
        var platform = score["platform"]?.Type == JTokenType.String ? score.Value<string>("platform")?.Split(',') : null;
        var acc = ScoreAnalytics.Number(score["accPP"], 0);
        var pass = ScoreAnalytics.Number(score["passPP"], 0);
        var tech = ScoreAnalytics.Number(score["techPP"], 0);
        var applicable = score["withPp"]?.Type == JTokenType.Boolean && score.Value<bool>("withPp")
            && ScoreAnalytics.Number(score["pp"], 0) > 0 && acc.HasValue && pass.HasValue && tech.HasValue
            && (acc > 0 || pass > 0 || tech > 0);
        return new(Part(0), Part(1), Part(2), ScoreAnalytics.Number(score["fcAccuracy"], 0, 1),
            ScoreAnalytics.Number(score["fcPp"], 0), applicable ? acc : null, applicable ? pass : null, applicable ? tech : null);

        string? Part(int index) => platform != null && index < platform.Length && platform[index].Trim() is { Length: > 0 } value
            ? value : null;
    }
}
