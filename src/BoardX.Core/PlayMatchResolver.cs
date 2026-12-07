using System;
using System.Collections.Generic;

namespace BoardX.Core;

// Pure play evidence; account attribution remains the responsibility of PlayerIdentityResolver.
public sealed class PlayMatchResolver
{
    private static readonly TimeSpan ProbableWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LinkedWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DifferentWindow = TimeSpan.FromHours(24);
    private readonly PlayerIdentityResolver _identity = new();

    public PlayMatchResult Resolve(LeaderboardQuery query, ScoreRow primary, SecondaryScore secondary, SecondaryScore? third = null) =>
        Resolve(new Play(query.Provider, query.Map, primary.Player, primary.ScoreId, primary.MatchFields, primary.PlayDetails,
            primary.Modifiers, null, null), Of(secondary), third == null ? null : Of(third));

    public PlayMatchResult Resolve(SecondaryScore first, SecondaryScore second, SecondaryScore? third = null) =>
        Resolve(Of(first), Of(second), third == null ? null : Of(third));

    private PlayMatchResult Resolve(Play first, Play second, Play? third)
    {
        if (!Compatible(first, second)) return new(PlayMatchStatus.Unknown, "Incompatible player or map context.");
        var evidence = Compare(first, second);
        var firstIsAs = first.Provider == RatingProvider.AccSaberReloaded;
        var secondIsAs = second.Provider == RatingProvider.AccSaberReloaded;
        if (firstIsAs || secondIsAs)
        {
            var link = Reference(firstIsAs ? first : second, firstIsAs ? second : first);
            if (link == true)
            {
                var result = CheckLinked(evidence);
                var acc = firstIsAs ? first : second;
                var other = firstIsAs ? second : first;
                if (third is { } related && Compatible(acc, related) && Compatible(other, related) && Reference(acc, related) == true
                    && (CheckLinked(Compare(acc, related)).Status == PlayMatchStatus.Conflict
                        || CheckLinked(Compare(other, related)).Status == PlayMatchStatus.Conflict))
                    return new(PlayMatchStatus.Conflict, "AccSaber links both records but the three plays disagree.");
                return result;
            }
            if (link == false && evidence.CloseBase)
                return new(PlayMatchStatus.Conflict, "Similar play data points to a different AccSaber score link.");
        }
        else if (third is { Provider: RatingProvider.AccSaberReloaded } bridge
            && Compatible(first, bridge) && Compatible(second, bridge))
        {
            var firstLink = Reference(bridge, first);
            var secondLink = Reference(bridge, second);
            if (firstLink == true && secondLink == true)
            {
                var a = CheckLinked(evidence);
                var b = CheckLinked(Compare(first, bridge));
                var c = CheckLinked(Compare(second, bridge));
                if (a.Status == PlayMatchStatus.Conflict || b.Status == PlayMatchStatus.Conflict || c.Status == PlayMatchStatus.Conflict)
                    return new(PlayMatchStatus.Conflict, "AccSaber links both records but the three plays disagree.");
                if (a.Status == PlayMatchStatus.Linked && b.Status == PlayMatchStatus.Linked && c.Status == PlayMatchStatus.Linked)
                    return new(PlayMatchStatus.Linked, "Both AccSaber links and all three records agree.");
            }
            if (evidence.CloseBase && (firstLink == true && secondLink == false || secondLink == true && firstLink == false))
                return new(PlayMatchStatus.Conflict, "Similar play data disagrees with an AccSaber link.");
        }

        if (evidence.CloseBase && (evidence.CounterMismatch || evidence.ModifierMismatch))
            return new(PlayMatchStatus.Conflict, "Equal base score and close timestamps disagree with play details.");
        if (evidence.CloseBase && evidence.CounterMatch)
            return new(PlayMatchStatus.Probable, "Base score, timestamps and available play details agree.");
        if (evidence.BaseEqual == false && evidence.CounterMismatch && evidence.Distance > DifferentWindow)
            return new(PlayMatchStatus.Different, "Base score and counters differ more than a day apart.");
        return new(PlayMatchStatus.Unknown, "Not enough comparable evidence.");
    }

    private bool Compatible(Play first, Play second) =>
        first.Provider != second.Provider && first.Map.Equals(second.Map)
        && _identity.Match(first.Player, second.Player).Status == IdentityMatch.ExactMatch;

    private static PlayMatchResult CheckLinked(Evidence evidence)
    {
        if (evidence.BaseEqual == false || evidence.CounterMismatch || evidence.ModifierMismatch || evidence.Distance > LinkedWindow)
            return new(PlayMatchStatus.Conflict, "AccSaber link conflicts with base score, time or play details.");
        return evidence.BaseEqual == true && evidence.Distance <= LinkedWindow
            ? new(PlayMatchStatus.Linked, "AccSaber link agrees with base score, time and available counters.")
            : new(PlayMatchStatus.Unknown, "AccSaber link lacks base score or comparable timestamps.");
    }

    private static bool? Reference(Play accSaber, Play other)
    {
        var id = other.Provider == RatingProvider.BeatLeader ? accSaber.BlLink : accSaber.SsLink;
        return string.IsNullOrEmpty(id) || string.IsNullOrEmpty(other.ScoreId)
            ? null : StringComparer.Ordinal.Equals(id, other.ScoreId);
    }

    private static Evidence Compare(Play left, Play right)
    {
        var matched = false;
        var mismatched = false;
        void Count(int? first, int? second)
        {
            if (!first.HasValue || !second.HasValue) return;
            if (first == second) matched = true;
            else mismatched = true;
        }
        Count(left.Fields.MaxCombo, right.Fields.MaxCombo);
        Count(left.Details.BadCuts, right.Details.BadCuts);
        Count(left.Details.MissedNotes, right.Details.MissedNotes);
        Count(left.Details.BombCuts, right.Details.BombCuts);
        Count(left.Details.WallsHit, right.Details.WallsHit);
        Count(left.Details.Pauses, right.Details.Pauses);
        var comparableModifiers = left.Provider != RatingProvider.AccSaberReloaded && right.Provider != RatingProvider.AccSaberReloaded
            && left.Modifiers != null && right.Modifiers != null;
        return new Evidence(
            left.Fields.BaseScore.HasValue && right.Fields.BaseScore.HasValue ? left.Fields.BaseScore == right.Fields.BaseScore : null,
            left.Fields.PublishedAt is { } a && right.Fields.PublishedAt is { } b ? (a - b).Duration() : null,
            matched, mismatched, comparableModifiers && !EqualModifiers(left.Modifiers!, right.Modifiers!));
    }

    private static bool EqualModifiers(string first, string second) =>
        StringComparer.OrdinalIgnoreCase.Equals(first, second) || Codes(first).SetEquals(Codes(second));

    private static HashSet<string> Codes(string modifiers)
    {
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in modifiers.Split(','))
            if (part.Trim() is { Length: > 0 } code) codes.Add(code);
        return codes;
    }

    private static Play Of(SecondaryScore score) => new(score.Query.Provider, score.Query.Map, score.Player, score.ScoreId,
        score.MatchFields, score.PlayDetails, score.Modifiers, score.BeatLeaderScoreId, score.ScoreSaberScoreId);

    private readonly record struct Play(RatingProvider Provider, MapContext Map, PlayerIdentity Player, string ScoreId,
        PlayMatchFields Fields, ScorePlayDetails Details, string? Modifiers, string? BlLink, string? SsLink);

    private readonly record struct Evidence(bool? BaseEqual, TimeSpan? Distance, bool CounterMatch, bool CounterMismatch,
        bool ModifierMismatch)
    {
        internal bool CloseBase => BaseEqual == true && Distance <= ProbableWindow;
    }
}
