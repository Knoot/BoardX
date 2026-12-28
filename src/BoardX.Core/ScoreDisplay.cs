using System;
using System.Globalization;

namespace BoardX.Core;

public static class ScoreDisplay
{
    private static readonly string[] IsoDates = { "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK" };

    public static DateTimeOffset? ResultTime(RatingProvider provider, string? value)
    {
        return provider switch
        {
            RatingProvider.BeatLeader => UnixSeconds(value),
            RatingProvider.ScoreSaber => IsoTimestamp(value),
            _ => null
        };
    }

    internal static DateTimeOffset? IsoTimestamp(string? value) =>
            value != null && (value.EndsWith("Z", StringComparison.Ordinal) || value.Length >= 6 && value[value.Length - 3] == ':'
                && value[value.Length - 6] is '+' or '-')
                && DateTimeOffset.TryParseExact(value, IsoDates, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                ? parsed : null;

    internal static DateTimeOffset? UnixSeconds(string? value)
    {
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds <= 0 || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) return null;
        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    public static string RelativeTime(DateTimeOffset date, DateTimeOffset now)
    {
        date = date.ToUniversalTime();
        now = now.ToUniversalTime();
        var age = now - date;
        if (age < TimeSpan.Zero) return "\u2014";
        var months = (now.Year - date.Year) * 12 + now.Month - date.Month;
        if (date.AddMonths(months) > now) --months;
        if (months >= 12) return Unit(months / 12, "year");
        if (months > 0) return Unit(months, "month");
        if (age.Days >= 7) return Unit(age.Days / 7, "week");
        if (age.Days > 0) return Unit(age.Days, "day");
        if (age.Hours > 0) return Unit(age.Hours, "hour");
        return age.Minutes > 0 ? Unit(age.Minutes, "minute") : "Just now";
    }

    private static string Unit(int count, string unit) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + unit + (count == 1 ? "" : "s");

    public static (string Text, bool FullCombo, bool HasErrors) Mistakes(ScorePlayDetails details)
    {
        var total = (long)details.BadCuts.GetValueOrDefault() + details.MissedNotes.GetValueOrDefault()
            + details.BombCuts.GetValueOrDefault() + details.WallsHit.GetValueOrDefault();
        var complete = details.BadCuts.HasValue && details.MissedNotes.HasValue && details.BombCuts.HasValue && details.WallsHit.HasValue;
        if (total > 0) return (total.ToString(CultureInfo.InvariantCulture) + (complete ? "" : "+"), false, true);
        if (details.FullCombo == true) return ("FC", true, false);
        return (complete ? "0" : "\u2014", false, false);
    }

    public static (string Text, RatingProvider? ColorProvider) Points(RatingProvider provider, double? points) =>
        points.HasValue ? (points.Value.ToString("F2", CultureInfo.InvariantCulture), provider) : ("\u2014", null);

    public static (string Text, RatingProvider? ColorProvider) Points(SecondaryCell cell)
    {
        if (cell.Status == SecondaryStatus.Available && cell.Score?.Points is { } points)
        {
            var actual = Points(cell.Provider, points);
            return (actual.Text + PointsMatchMarker(cell), actual.ColorProvider);
        }
        if (cell.EstimatedPoints is { } estimate) return Points(cell.Provider, estimate);
        return (cell.Status switch
        {
            SecondaryStatus.Loading => "\u2026",
            SecondaryStatus.Hidden => "",
            SecondaryStatus.Error => "!",
            SecondaryStatus.IdentityMismatch => "\u2260",
            SecondaryStatus.Unsupported => "n/a",
            _ => "\u2014"
        }, null);
    }

    internal static string PointsMatchMarker(SecondaryCell cell) =>
        cell.PlayMatch is PlayMatchStatus.Confirmed or PlayMatchStatus.Linked or PlayMatchStatus.Probable ? "" : "*";

    public static string PlayMatchHint(PlayMatchStatus status) => status switch
    {
        PlayMatchStatus.Confirmed => "Same play confirmed.",
        PlayMatchStatus.Linked => "Linked through AccSaber.",
        PlayMatchStatus.Probable => "Likely the same play.",
        PlayMatchStatus.Different => "Likely a different play.",
        PlayMatchStatus.Conflict => "Conflicting play data.",
        _ => "Same play could not be established."
    };

    public static bool UseDarkBadgeText(uint rgb)
    {
        static double Linear(uint channel)
        {
            var value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        var luminance = .2126 * Linear(rgb >> 16 & 255) + .7152 * Linear(rgb >> 8 & 255) + .0722 * Linear(rgb & 255);
        return (luminance + .05) / .05 >= 1.05 / (luminance + .05);
    }
}
