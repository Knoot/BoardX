using System;

namespace BoardX.Core;

internal static class ReplayRules
{
    internal static bool IsSaved(string? status) => status is "Unloaded" or "Loading" or "Loaded";

    internal static bool IsCompletedDownload(int status, string? state) =>
        status is >= 200 and < 300 && state == "Finished";

    internal static bool SameMapAndPlayer(ScoreOverview selected, string? playerId, string? hash, string? difficulty, string? mode) =>
        StringComparer.Ordinal.Equals(selected.PlayerId, playerId)
        && StringComparer.OrdinalIgnoreCase.Equals(selected.Map.Hash, hash)
        && StringComparer.Ordinal.Equals(selected.Map.Difficulty, difficulty)
        && StringComparer.Ordinal.Equals(selected.Map.Mode, mode);
}
