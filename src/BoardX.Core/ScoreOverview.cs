using System;
using System.Collections.Generic;

namespace BoardX.Core;

internal sealed record ScoreOverview(RatingProvider Provider, string PlayerId, string? Name,
    ScoreProfile? Profile, long Score, double Accuracy, double? Points, string? Timeset,
    string? Modifiers, ScorePlayDetails Details, string ScoreId, MapContext Map, Uri? ReplayUri, bool? HasScoreSaberReplay, string? ReplayLinkError)
{
    internal string? Platform { get; init; }
    internal int? AttemptBaseScore { get; init; }

    internal static ScoreOverview? Select(LeaderboardPage? page, PersonalScoreSnapshot? personal, int index)
    {
        if (page == null) return null;
        var provider = page.Query.Provider;
        if (provider != RatingProvider.BeatLeader && provider != RatingProvider.ScoreSaber) return null;
        if (index >= 0 && index < page.Rows.Count)
        {
            var row = page.Rows[index];
            return new(provider, row.Player.ProfileId, row.Profile?.Name ?? row.Name, row.Profile,
                row.ModifiedScore, row.Accuracy, row.Pp, row.Timeset, row.Modifiers, row.PlayDetails, row.ScoreId, page.Map,
                row.BeatLeaderReplayUri, row.HasScoreSaberReplay, row.ReplayLinkError) { Platform = row.Player.Platform };
        }
        if (index == -1 && personal is { Status: PersonalStatus.Available, Score: { } own }
            && ReferenceEquals(personal.Page, page) && own.Query.Provider == provider && own.Query.Map.Equals(page.Map))
            return new(provider, own.Player.ProfileId, own.Profile?.Name, own.Profile,
                own.Score, own.Accuracy, own.Points, own.Timeset, own.Modifiers, own.PlayDetails, own.ScoreId, page.Map,
                own.BeatLeaderReplayUri, own.HasScoreSaberReplay, own.ReplayLinkError) { Platform = own.Player.Platform };
        return null;
    }

    internal double? ApplicablePoints(bool scoreSaberRanked) =>
        Provider != RatingProvider.ScoreSaber || scoreSaberRanked ? Points : null;

    internal bool CanShowFc => Details.FullCombo == false
        || Details.FullCombo == null && (Details.BadCuts > 0 || Details.MissedNotes > 0);

    internal double? ApplicableFcPoints => ServerFcPoints(Provider, Details, Points);

    internal IEnumerable<(RatingProvider Provider, string? Value)> RatingPoints(
        bool scoreSaberRanked, SecondaryRow? secondary, bool fullCombo)
    {
        var points = ApplicablePoints(scoreSaberRanked);
        var primary = fullCombo && Details.FullCombo != true ? ApplicableFcPoints : points;
        yield return (Provider, FormatPoints(Provider, primary));
        yield return SecondaryPoints(Provider == RatingProvider.BeatLeader ? RatingProvider.ScoreSaber : RatingProvider.BeatLeader,
            secondary?.OtherRating);
        yield return SecondaryPoints(RatingProvider.AccSaberReloaded, secondary?.AccSaber);

        (RatingProvider, string?) SecondaryPoints(RatingProvider provider, SecondaryCell? cell)
        {
            if (cell?.Provider == provider && cell.EstimatedPoints is { } estimate && (!fullCombo || Details.FullCombo == true))
                return (provider, FormatPoints(provider, estimate));
            if (cell is not { Status: SecondaryStatus.Available, Score: { Points: { } actual } score }
                || cell.Provider != provider) return (provider, null);
            if (!fullCombo) return (provider, FormatPoints(provider, actual, ScoreDisplay.PointsMatchMarker(cell)));

            var details = score.PlayDetails;
            var isFullCombo = details.FullCombo == true || provider == RatingProvider.AccSaberReloaded
                && details is { BadCuts: 0, MissedNotes: 0, BombCuts: 0, WallsHit: 0 };
            var fc = isFullCombo ? actual : ServerFcPoints(provider, details, actual);
            return (provider, FormatPoints(provider, fc, ScoreDisplay.PointsMatchMarker(cell)));
        }
    }

    private static double? ServerFcPoints(RatingProvider provider, ScorePlayDetails details, double? points) =>
        provider == RatingProvider.BeatLeader && points > 0
        && (details.FullCombo == false || details.FullCombo == null && (details.BadCuts > 0 || details.MissedNotes > 0))
        && details.Analytics?.FcPp is double value && value > 0 && !double.IsInfinity(value) ? value : null;

    private static string? FormatPoints(RatingProvider provider, double? value, string marker = "") =>
        value.HasValue ? ScoreDisplay.Points(provider, value).Text + marker : null;

    internal Uri? ProfileLink()
    {
        if (string.IsNullOrWhiteSpace(PlayerId) || PlayerId is "." or "..") return null;
        var host = Provider switch
        {
            RatingProvider.BeatLeader => "beatleader.com",
            RatingProvider.ScoreSaber => "scoresaber.com",
            _ => null
        };
        return host == null ? null : new Uri("https://" + host + "/u/" + Uri.EscapeDataString(PlayerId));
    }

    internal const string Missing = "\u2014";

    internal string Headset => Details.Device?.Headset ?? (Provider == RatingProvider.BeatLeader
        ? BeatLeaderHeadset(Details.Device?.HeadsetId) : ScoreSaberHeadset(Details.Device?.HeadsetId)) ?? Missing;

    internal string Controllers
    {
        get
        {
            if (Details.Device is not { } device) return Missing;
            if (Provider == RatingProvider.BeatLeader)
                return device.Controller ?? BeatLeaderController(device.ControllerId) ?? Missing;
            var left = device.LeftController;
            var right = device.RightController;
            if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) return left ?? Missing;
            return (left ?? Missing) + " / " + (right ?? Missing);
        }
    }

    private static string? BeatLeaderHeadset(int? id) => id switch
    {
        1 => "Oculus Rift", 2 => "HTC Vive", 4 => "HTC Vive Pro", 8 => "Windows Mixed Reality",
        16 => "Oculus Rift S", 32 => "Oculus Quest", 33 => "PICO Neo 3", 34 => "PICO Neo 2",
        35 => "HTC Vive Pro 2", 36 => "HTC Vive Elite", 37 or 256 => "Meta Quest 2",
        38 => "Pimax 8K", 39 => "Pimax 5K", 40 => "Pimax Artisan", 41 => "HP Reverb",
        42 => "Samsung WMR", 43 => "Qiyu Dream", 44 => "Disco", 45 => "Lenovo Explorer",
        46 => "Acer WMR", 47 => "HTC Vive Focus", 48 => "Arpara", 49 => "Dell Visor", 50 => "DPVR E3",
        51 => "Vive DVT", 52 => "3Glasses S20", 53 => "Hedy", 54 => "Vaporeon", 55 => "Huawei VR",
        56 => "ASUS WMR", 57 => "CloudXR", 58 => "VRidge", 59 => "Medion Mixed Reality",
        60 => "PICO Neo 4", 61 => "Meta Quest Pro", 62 => "Pimax Crystal", 63 => "DPVR E4",
        64 => "Valve Index", 65 => "Controllable", 66 => "Bigscreen Beyond", 67 => "Nolo Sonic",
        68 => "Hypereal", 69 => "Varjo Aero", 70 => "PlayStation VR2", 71 => "MeganeX", 72 => "Varjo XR-3",
        73 => "MeganeX Superlight", 74 => "Somnium VR1", 75 => "Steam Frame", 128 => "Vive Cosmos",
        512 => "Meta Quest 3", 513 => "Meta Quest 3S", _ => null
    };

    // Correlated saved SS v2 rows with the same scores on the public Resonation leaderboard.
    private static string? ScoreSaberHeadset(int? id) => id switch
    {
        1 => "Rift CV1", 16 => "Rift S", 32 => "Quest", _ => null
    };

    private static string? BeatLeaderController(int? id) => id switch
    {
        1 => "Oculus Touch", 2 => "HTC Vive", 4 => "HTC Vive Pro", 8 => "Windows Mixed Reality",
        9 => "Samsung Odyssey", 10 => "HP Motion", 16 => "Oculus Touch 2", 33 => "PICO Neo 3",
        34 => "PICO Neo 2", 35 => "HTC Vive Pro 2", 37 or 256 => "Meta Quest 2",
        44 => "Disco", 61 => "Meta Quest Pro", 62 => "Vive Tracker", 63 => "Vive Tracker 2",
        64 => "Valve Index", 65 => "Nolo", 66 => "PICO Phoenix", 67 => "Hands", 68 => "Vive Tracker 3",
        69 => "Pimax", 70 => "Huawei", 71 => "Polaris", 72 => "Tundra", 73 => "Cry", 74 => "DPVR E4",
        75 => "Gamepad", 76 => "Joy-Con", 77 => "Steam Deck", 78 => "Etee", 79 => "Meta Quest 3",
        80 => "Contact Glove", 81 => "PlayStation Sense", 82 => "Steam Frame", 128 => "Vive Cosmos", _ => null
    };
}
