using System;

namespace BoardX.Core;

internal enum MapRatingSpeed { Normal, Slower, Faster, SuperFast }

[Flags]
internal enum MapRatingModifiers
{
    None = 0, NoBombs = 1, NoObstacles = 2, NoArrows = 4, GhostNotes = 8,
    DisappearingArrows = 16, SmallCubes = 32, ProMode = 64, StrictAngles = 128,
    InstaFail = 256, BatteryEnergy = 512, ZenMode = 1024
}

internal readonly record struct MapModifierSnapshot(MapRatingSpeed Speed, MapRatingModifiers Active);

internal static class BeatLeaderEffectiveRatings
{
    private static readonly (MapRatingModifiers Flag, string Code)[] Coefficients =
    {
        (MapRatingModifiers.InstaFail, "if"), (MapRatingModifiers.BatteryEnergy, "be"),
        (MapRatingModifiers.NoBombs, "nb"), (MapRatingModifiers.NoObstacles, "no"),
        (MapRatingModifiers.NoArrows, "na"), (MapRatingModifiers.GhostNotes, "gn"),
        (MapRatingModifiers.DisappearingArrows, "da"), (MapRatingModifiers.SmallCubes, "sc"),
        (MapRatingModifiers.ProMode, "pm"), (MapRatingModifiers.StrictAngles, "sa"),
        (MapRatingModifiers.ZenMode, "zm")
    };

    internal static BeatLeaderSkillRatings? Calculate(RatingMapMetadata? metadata, MapModifierSnapshot modifiers)
    {
        if (metadata?.BeatLeader is not { } ratings)
            return metadata?.Difficulty is { } legacy ? new(Valid(legacy), null, null, null) : null;

        var hasSpeedRatings = ratings.SlowerSong != null || ratings.FasterSong != null || ratings.SuperFastSong != null;
        var context = metadata.Key.Map.Modes.BeatLeader;
        if (context == "standard") modifiers = default;
        var profile = context switch
        {
            "ss" => ratings.SlowerSong,
            "fs" => ratings.FasterSong,
            "sf" => ratings.SuperFastSong,
            "bfs" or "bsf" => ratings.AdditionalProfiles?.TryGetValue(context, out var extra) == true ? extra : null,
            _ => !hasSpeedRatings ? ratings.Normal : modifiers.Speed switch
            {
                MapRatingSpeed.Slower => ratings.SlowerSong,
                MapRatingSpeed.Faster => ratings.FasterSong,
                MapRatingSpeed.SuperFast => ratings.SuperFastSong,
                _ => ratings.Normal
            }
        };
        if (profile == null) return null;

        double sum = 0;
        if (hasSpeedRatings && ratings.ModifierValues is { } values)
        {
            // A server speed profile already covers the active speed. NF is excluded by BeatLeader.
            foreach (var (flag, code) in Coefficients)
                if ((modifiers.Active & flag) != 0 && values.TryGetValue(code, out var coefficient))
                    sum += coefficient;
        }

        var factor = Valid(1 + sum);
        double? Scale(double? value) => Valid(Valid(value) * factor);
        return new(Valid(profile.Stars), Scale(profile.Tech), Scale(profile.Acc), Scale(profile.Pass), profile.UnavailableFields);
    }

    internal static double? Valid(double? value) => value is >= 0 and < double.PositiveInfinity ? value : null;
}

internal static class MapSkillNormalization
{
    internal static double? Normalize(double? value) =>
        BeatLeaderEffectiveRatings.Valid(value) is { } rating ? Math.Min(1, rating / 15) : null;

    internal static SkillTriangleGeometry? FromRatings(double? tech, double? acc, double? pass) =>
        Normalize(tech) is { } a && Normalize(acc) is { } b && Normalize(pass) is { } c && (a > 0 || b > 0 || c > 0)
            ? SkillTriangleGeometry.FromNormalized(a, b, c) : null;
}

internal sealed class MapSkillHover
{
    private MapContext? _map;
    private bool _authenticated;
    private bool _hovered;
    internal bool Visible => _hovered && HasFigure;
    internal bool HasFigure { get; private set; }

    internal void Update(MapContext? map, bool authenticated, bool hasFigure)
    {
        if (!Equals(_map, map) || _authenticated && !authenticated) SetHovered(false);
        _map = map;
        _authenticated = authenticated;
        HasFigure = map != null && hasFigure;
    }

    internal void SetHovered(bool hovered) => _hovered = hovered;
}
