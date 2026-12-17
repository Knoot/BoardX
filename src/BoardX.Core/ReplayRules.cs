using System;
using System.Globalization;

namespace BoardX.Core;

internal static class ReplayRules
{
    internal const string MissingScoreSaberReplay = "No replay available for this ScoreSaber score";
    internal static bool TryScoreId(string? value, out int id) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    internal static string? ScoreSaberUnavailable(ScoreOverview? score, bool? mapMatches)
    {
        if (score?.Provider != RatingProvider.ScoreSaber || !TryScoreId(score.ScoreId, out _))
            return "Invalid SS ScoreId";
        if (score.HasScoreSaberReplay == false) return "ScoreSaber reports no replay for this score";
        if (mapMatches == null) return "SS replay: BeatmapKey unavailable";
        return mapMatches == false ? "SS replay: BeatmapKey does not match the result" : null;
    }

    internal static bool IsMissingScoreSaberReplay(int? status) => status is 404 or 410;

    internal static string? BeatLeaderSourceUnavailable(Uri? replayUri, bool saved, string? downloadError) =>
        saved ? null : downloadError ?? (replayUri == null ? "Replay unavailable" : null);

    internal static bool IsSaved(string? status) => status is "Unloaded" or "Loading" or "Loaded";

    internal static bool IsCompletedDownload(int status, string? state) =>
        status is >= 200 and < 300 && state == "Finished";

    internal static bool SameMapAndPlayer(ScoreOverview selected, string? playerId, string? hash, string? difficulty, string? mode) =>
        StringComparer.Ordinal.Equals(selected.PlayerId, playerId)
        && StringComparer.OrdinalIgnoreCase.Equals(selected.Map.Hash, hash)
        && StringComparer.Ordinal.Equals(selected.Map.Difficulty, difficulty)
        && StringComparer.Ordinal.Equals(selected.Map.Mode, mode);
}
