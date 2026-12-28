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
        && SameMap(selected, hash, difficulty, mode);

    internal static bool TryTimestamp(string? value, out long timestamp) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out timestamp) && timestamp > 0;

    internal static bool MatchesLocalBeatLeader(ScoreOverview selected, string? playerId, string? hash,
        string? difficulty, string? mode, Func<long?> timestamp) =>
        !selected.AttemptBaseScore.HasValue && SameMapAndPlayer(selected, playerId, hash, difficulty, mode)
        && TryTimestamp(selected.Timeset, out var expected) && timestamp() == expected;

    // /map/scorestats reports the end of a play. BSOR timestamps describe its start.
    // For this endpoint verify the selected download against the player, chart and unmodified score.
    internal static bool MatchesAttempt(ScoreOverview selected, string? playerId, string? hash,
        string? difficulty, string? mode, int baseScore, string? timestamp = null) =>
        selected.Provider == RatingProvider.BeatLeader && selected.ReplayUri != null
        && (selected.Timeset == null || selected.Timeset == timestamp)
        && selected.AttemptBaseScore == baseScore && SameMapAndPlayer(selected, playerId, hash, difficulty, mode);

    // Called only for the replay downloaded from the selected result's REST URL.
    internal static bool MatchesRemoteBeatLeader(ScoreOverview selected, string? hash, string? difficulty,
        string? mode, string? rawTimestamp, Func<long?> timestamp) =>
        selected.Provider == RatingProvider.BeatLeader && selected.ReplayUri != null
        && !selected.AttemptBaseScore.HasValue && SameMap(selected, hash, difficulty, mode)
        && (!TryTimestamp(selected.Timeset, out var expected) || string.IsNullOrEmpty(rawTimestamp) || timestamp() == expected);

    internal static string BeatLeaderSaveStatus(bool saved, string? error, bool localMatch)
    {
        if (saved) return localMatch ? "Replay saved" : "Replay saved · Local match unavailable";
        if (error == "AlreadyExists")
            return localMatch ? "Replay already saved" : "Replay Manager reports a duplicate without a matching usable file";
        return "Replay save failed" + (string.IsNullOrEmpty(error) ? "" : " · " + error);
    }

    private static bool SameMap(ScoreOverview selected, string? hash, string? difficulty, string? mode) =>
        StringComparer.OrdinalIgnoreCase.Equals(selected.Map.Hash, hash)
        && StringComparer.Ordinal.Equals(selected.Map.Difficulty, difficulty)
        && StringComparer.Ordinal.Equals(selected.Map.Mode, mode);
}
