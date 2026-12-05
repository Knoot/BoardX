using System;
using System.Collections.Generic;
using System.Linq;

namespace BoardX.Core;

public sealed record SnapshotRow(string PlayerId, string? ScoreId, int Position);

public sealed record ShadowSnapshot(LeaderboardQuery Query, int Start, int End, int? Total,
    IReadOnlyList<SnapshotRow> Rows, DateTimeOffset PublishedAt);

public sealed record SnapshotComparison(int BoardCount, int OriginalCount, int Matched, int OnlyBoard, int OnlyOriginal,
    double Overlap, int ScoreChanges, int PositionChanges, int SameScorePositionChanges, double MeanPositionChange,
    long MaxPositionChange, int? TotalDelta, int Unchanged, int MissingScoreIds, int First, int Last);

public static class SnapshotComparator
{
    public static SnapshotComparison? Compare(ShadowSnapshot original, LeaderboardPage board)
    {
        if (!original.Query.SameSelection(board.Query) || original.Rows.Count > 100 || board.Rows.Count > 10
            || original.Start < 1 || original.End < original.Start || original.End - (long)original.Start >= 100) return null;
        var start = (board.PageNumber - 1L) * board.Query.PageSize + 1;
        var end = start + board.Query.PageSize - 1;
        if (board.Total < end) end = board.Total;
        var first = Math.Max(start, original.Start);
        var last = Math.Min(end, original.End);
        if (first > last || last > int.MaxValue) return null;
        var a = original.Rows.Where(row => row.Position >= first && row.Position <= last).ToArray();
        var b = board.Rows.Where(row => row.Rank >= first && row.Rank <= last).ToArray();
        if (a.Length != last - first + 1 || b.Length != last - first + 1
            || a.Select(row => row.Position).Distinct().Count() != a.Length || b.Select(row => row.Rank).Distinct().Count() != b.Length
            || a.Select(row => row.PlayerId).Distinct(StringComparer.Ordinal).Count() != a.Length
            || b.Select(row => row.Player.ProfileId).Distinct(StringComparer.Ordinal).Count() != b.Length) return null;
        var originalById = a.ToDictionary(row => row.PlayerId, StringComparer.Ordinal);
        var matched = 0; var scores = 0; var positions = 0; var sameScoreMoves = 0; var unchanged = 0; var missing = 0;
        long displacement = 0; long maxDisplacement = 0;
        foreach (var row in b)
        {
            if (!originalById.TryGetValue(row.Player.ProfileId, out var prior)) continue;
            matched++;
            var delta = Math.Abs((long)prior.Position - row.Rank);
            var known = !string.IsNullOrEmpty(prior.ScoreId) && !string.IsNullOrEmpty(row.ScoreId);
            if (!known) missing++;
            else if (prior.ScoreId != row.ScoreId) scores++;
            else if (delta == 0) unchanged++;
            else sameScoreMoves++;
            if (delta == 0) continue;
            positions++;
            displacement += delta;
            maxDisplacement = Math.Max(maxDisplacement, delta);
        }
        return new SnapshotComparison(b.Length, a.Length, matched, b.Length - matched, a.Length - matched,
            100d * matched / (a.Length + b.Length - matched), scores, positions, sameScoreMoves,
            positions == 0 ? 0 : (double)displacement / positions, maxDisplacement,
            original.Total is int total ? total - board.Total : null, unchanged, missing, (int)first, (int)last);
    }
}
