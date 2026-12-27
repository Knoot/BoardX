using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

internal static class ScoreSaberFriends
{
    internal const int VisualPageSize = 10;
    internal const int NetworkPageSize = 12;
    internal const int FullSnapshotLimit = 2 * NetworkPageSize;
    internal const int FilterLimit = 6000;

    internal sealed record NetworkPage(int Number, int Total, IReadOnlyList<ScoreRow> Rows)
    {
        internal long DiagnosticRequest;
        internal long? DiagnosticBytes;
        internal double? DiagnosticHttpMs, DiagnosticParseMs;
    }
    internal sealed record Selection(int PageNumber, int Total, int Offset, IReadOnlyList<ScoreRow> Rows,
        bool Complete, IReadOnlyList<ScoreRow> KnownRows, int KnownOffset, IReadOnlyList<ScoreRow>? UnfilteredRows)
    {
        internal int Generation { get; init; }
        internal (ScoreRow Row, int Position, DateTimeOffset At)? CachedOwner { get; init; }
    }

    internal static string? BuildFilter(string owner, IEnumerable<string> friends)
    {
        if (!TryId(owner, out var ownerId)) return null;
        var ids = new SortedSet<ulong> { ownerId };
        foreach (var friend in friends)
            if (TryId(friend, out var id)) ids.Add(id);
        var filter = string.Join(",", ids.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        return filter.Length <= FilterLimit ? filter : null;
    }

    private static bool TryId(string id, out ulong parsed) =>
        ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) && parsed != 0;

    internal static bool IsValidFilter(string filter) => filter.Length is > 0 and <= FilterLimit
        && filter.Split(',').All(id => id.All(character => character is >= '0' and <= '9') && TryId(id, out _));

    internal static IEnumerable<int> RequiredPages(int visualPage, int total, bool hideNa)
    {
        if (hideNa && total > FullSnapshotLimit)
            throw new ProviderException("ScoreSaber Friends: Hide NA requires at most 24 results.", unsupported: true);
        if (total <= FullSnapshotLimit)
            return Enumerable.Range(1, Math.Max(1, PageCount(total, NetworkPageSize)));
        var page = Math.Min(visualPage, PageCount(total, VisualPageSize));
        var offset = (page - 1) * VisualPageSize;
        var count = Math.Min(VisualPageSize, total - offset);
        var first = offset / NetworkPageSize + 1;
        var last = (offset + (count - 1)) / NetworkPageSize + 1;
        return Enumerable.Range(first, last - first + 1);
    }

    private static int PageCount(int total, int size) => total == 0 ? 0 : (total - 1) / size + 1;

    internal static Selection Select(int visualPage, int total, bool hideNa, IReadOnlyList<NetworkPage> pages)
    {
        if (!RequiredPages(visualPage, total, hideNa).SequenceEqual(pages.Select(page => page.Number))
            || pages.Any(page => page.Total != total))
            throw InvalidPage();
        var rows = pages.SelectMany(page => page.Rows).ToArray();
        ValidateOrder(rows);
        var complete = total <= FullSnapshotLimit;
        var unfiltered = hideNa ? rows : null;
        if (hideNa)
        {
            if (rows.Any(row => row.Modifiers == null))
                throw new JsonException("Missing ScoreSaber Friends modifiers for Hide NA.");
            rows = rows.Where(row => !row.Modifiers!.Split(',').Contains("NA", StringComparer.Ordinal)).ToArray();
            total = rows.Length;
        }
        var number = Math.Min(visualPage, Math.Max(1, PageCount(total, VisualPageSize)));
        var offset = (number - 1) * VisualPageSize;
        return new Selection(number, total, offset,
            rows.Skip(offset - (pages[0].Number - 1) * NetworkPageSize).Take(VisualPageSize).ToArray(),
            complete, rows, (pages[0].Number - 1) * NetworkPageSize, unfiltered);
    }

    internal static NetworkPage Parse(JObject root, int page, ISet<string> members, ScoreSaberMapMetadata map)
    {
        if (!map.SupportsFriends || map.MaxScore is not > 0 || root["metadata"] is not JObject metadata
            || root["data"] is not JArray scores || Integer(metadata["page"]) != page
            || Integer(metadata["itemsPerPage"]) != NetworkPageSize || Integer(metadata["totalItems"]) is not long count
            || count > members.Count || count < 0 || Integer(metadata["totalPages"]) != PageCount((int)count, NetworkPageSize)
            || page < 1 || page > Math.Max(1, PageCount((int)count, NetworkPageSize))
            || scores.Count != Math.Min(NetworkPageSize, count - (page - 1L) * NetworkPageSize))
            throw InvalidPage();
        var rows = new List<ScoreRow>(scores.Count);
        foreach (var item in scores)
        {
            if (item is not JObject score || Integer(score["rank"]) is not (>= 1 and <= int.MaxValue)
                || Integer(score["modifiedScore"]) is not >= 0 || ScoreJson.FiniteNumber(score["accuracy"]) == null
                || score["mods"] is JArray mods && mods.Any(mod => mod.Type != JTokenType.String
                    || mod.Value<string>() is not { Length: > 0 } name || name.Trim() != name))
                throw InvalidPage();
            var row = ScoreSaberProvider.ParseScore(score, includePp: map.Ranking == RankingStatus.Ranked);
            if (!members.Contains(row.Player.ProfileId) || !TryId(row.ScoreId, out _)) throw InvalidPage();
            rows.Add(row);
        }
        ValidateOrder(rows);
        return new NetworkPage(page, (int)count, rows);
    }

    internal static void ValidateOrder(IEnumerable<ScoreRow> rows)
    {
        var players = new HashSet<string>(StringComparer.Ordinal);
        var scores = new HashSet<string>(StringComparer.Ordinal);
        long previous = long.MaxValue;
        foreach (var row in rows)
        {
            if (!players.Add(row.Player.ProfileId) || !scores.Add(row.ScoreId) || row.ModifiedScore > previous)
                throw InvalidPage();
            previous = row.ModifiedScore;
        }
    }

    private static long? Integer(JToken? token) => token?.Type == JTokenType.Integer
        && long.TryParse(token.ToString(Formatting.None), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
            out var value) ? value : null;
    private static JsonException InvalidPage() => new JsonException("Invalid ScoreSaber Friends page or row.");
}
