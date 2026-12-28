using System.Globalization;
using System.Threading;

namespace BoardX.Core;

internal enum ReplayOwner { None, ScoreDetails, MyReplay, ProfileHistory }

internal readonly record struct ReplayCoverSelection(string? LevelId, int Revision)
{
    internal ReplayCoverSelection Select(string? levelId) => LevelId == levelId
        ? this : new ReplayCoverSelection(levelId, Revision + 1);
}

internal sealed class ReplayContext
{
    internal ReplayOwner Owner { get; private set; }
    internal int Revision { get; private set; }
    internal bool Owns(ReplayOwner owner) => owner != ReplayOwner.None && Owner == owner;
    internal bool CanOpen(ReplayOwner owner) => owner != ReplayOwner.None
        && (owner != ReplayOwner.MyReplay || !Owns(ReplayOwner.ScoreDetails) && !Owns(ReplayOwner.ProfileHistory));
    internal bool CanPublish(int revision) => revision == Revision && Owner != ReplayOwner.None;

    internal void Replace(ReplayOwner owner)
    {
        Owner = owner;
        Revision++;
    }

    internal bool TryBegin(ReplayOwner owner, ref int operationGate) =>
        Owns(owner) && Interlocked.CompareExchange(ref operationGate, 1, 0) == 0;
}

internal static class PersonalReplay
{
    internal static ScoreOverview? Select(LeaderboardQuery? query, LeaderboardPage? page, PersonalScoreSnapshot? personal,
        string? localId)
    {
        if (query == null || page == null || !page.Query.Equals(query)
            || personal is not { LocalPlayer: { } local, Score: { } result } || local.ProfileId != localId
            || string.IsNullOrEmpty(localId) || ScoreOverview.Select(page, personal, -1) is not { } score
            || score.PlayerId != localId || result.Query.PlayerId != localId
            || local.Platform is { } localPlatform && score.Platform is { } platform && platform != localPlatform)
            return null;
        return score;
    }

    internal static bool SameResult(ScoreOverview? first, ScoreOverview? second) =>
        first != null && second != null && first.Provider == second.Provider && first.Map.Equals(second.Map)
        && first.PlayerId == second.PlayerId && first.ScoreId == second.ScoreId && first.Timeset == second.Timeset
        && first.ReplayUri?.OriginalString == second.ReplayUri?.OriginalString
        && first.HasScoreSaberReplay == second.HasScoreSaberReplay && first.Modifiers == second.Modifiers;

    internal static string? Unavailable(ScoreOverview score, bool? mapMatches)
    {
        if (score.Provider == RatingProvider.ScoreSaber)
            return ReplayRules.ScoreSaberUnavailable(score, mapMatches)
                ?? (score.Map.Mode == "Standard" ? null : "SS replay map unavailable");
        if (score.Provider != RatingProvider.BeatLeader
            || !long.TryParse(score.ScoreId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            return "Invalid BL ScoreId";
        return mapMatches == true ? null : "Selected map does not match your result";
    }
}
