using System;
using System.Collections.Generic;
using System.Linq;

namespace BoardX.FriendsResearch;

// Synthetic tests use these same comparisons; runtime identifiers never leave RAM here.
internal sealed class Row
{
    internal string Player = "";
    internal string Score = "";
    internal int Rank;
    internal long Value;
}

internal static class Comparison
{
    internal static int[] LegacyPages(int visualPage, int size = 10)
    {
        if (visualPage < 1 || size < 1) throw new ArgumentOutOfRangeException();
        var first = checked((visualPage - 1) * size);
        return Enumerable.Range(first / 12 + 1, (first + size - 1) / 12 - first / 12 + 1).ToArray();
    }

    internal static object Compare(IReadOnlyList<Row> original, IReadOnlyList<Row> legacy, int offset)
    {
        var slice = legacy.Skip(offset).Take(original.Count).ToArray();
        return new {
            originalCount = original.Count, candidateSliceCount = slice.Length,
            samePlayers = original.Select(x => x.Player).SequenceEqual(slice.Select(x => x.Player)),
            sameScores = original.Select(x => x.Score).SequenceEqual(slice.Select(x => x.Score)),
            sameValues = original.Select(x => x.Value).SequenceEqual(slice.Select(x => x.Value)),
            sameRanks = original.Select(x => x.Rank).SequenceEqual(slice.Select(x => x.Rank)),
            mismatchCount = original.Where((x,i) => i >= slice.Length || x.Player != slice[i].Player || x.Score != slice[i].Score || x.Value != slice[i].Value).Count()
        };
    }

    internal static bool Complete(IReadOnlyDictionary<int, Capture> pages, out int total)
    {
        total = 0;
        if (!pages.ContainsKey(1)) return false;
        for (var n=1; n<=12; n++)
        {
            if (!pages.TryGetValue(n, out var page)) return false;
            if (page.Rows.Count > 10 || (page.More && page.Rows.Count != 10)) return false;
            total += page.Rows.Count;
            if (!page.More) return true;
        }
        return false;
    }
}

internal sealed class Capture
{
    internal int Page;
    internal bool More;
    internal List<Row> Rows = new();
    internal Row? You;
}
