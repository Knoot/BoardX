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
    internal const int LegacyPageSize = 12;
    internal const int FullSnapshotLimit = 2 * LegacyPageSize;
    internal const int FilterLimit = 6000;

    internal sealed record LegacyPage(int Number, int Total, IReadOnlyList<ScoreRow> Rows)
    {
        internal long DiagnosticRequest;
        internal long? DiagnosticBytes;
        internal double? DiagnosticHttpMs, DiagnosticParseMs;
    }
    internal sealed record Selection(int PageNumber, int Total, int Offset, IReadOnlyList<ScoreRow> Rows,
        bool Complete, IReadOnlyList<ScoreRow> KnownRows, int KnownOffset, IReadOnlyList<ScoreRow>? UnfilteredRows)
    {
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
            return Enumerable.Range(1, Math.Max(1, PageCount(total, LegacyPageSize)));
        var page = Math.Min(visualPage, PageCount(total, VisualPageSize));
        var offset = (page - 1) * VisualPageSize;
        var count = Math.Min(VisualPageSize, total - offset);
        var first = offset / LegacyPageSize + 1;
        var last = (offset + (count - 1)) / LegacyPageSize + 1;
        return Enumerable.Range(first, last - first + 1);
    }

    private static int PageCount(int total, int size) => total == 0 ? 0 : (total - 1) / size + 1;

    internal static Selection Select(int visualPage, int total, bool hideNa, IReadOnlyList<LegacyPage> pages)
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
            rows.Skip(offset - (pages[0].Number - 1) * LegacyPageSize).Take(VisualPageSize).ToArray(),
            complete, rows, (pages[0].Number - 1) * LegacyPageSize, unfiltered);
    }

    internal static LegacyPage Parse(string json, int page, ISet<string> members, ScoreSaberMapMetadata map)
    {
        var root = ScoreJson.Read(json);
        if (map.RealmId != 1 || map.MaxScore is not > 0 || root["metadata"] is not JObject metadata
            || root["scores"] is not JArray scores || Integer(metadata["page"]) != page
            || Integer(metadata["itemsPerPage"]) != LegacyPageSize || Integer(metadata["total"]) is not long count
            || count > members.Count || count < 0 || page < 1 || page > Math.Max(1, PageCount((int)count, LegacyPageSize))
            || scores.Count != Math.Min(LegacyPageSize, count - (page - 1L) * LegacyPageSize))
            throw InvalidPage();
        var rows = scores.Select(score => ParseScore(score, members, map)).ToArray();
        ValidateOrder(rows);
        return new LegacyPage(page, (int)count, rows);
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

    private static ScoreRow ParseScore(JToken score, ISet<string> members, ScoreSaberMapMetadata map)
    {
        if (score is not JObject || score["leaderboardPlayerInfo"] is not JObject player
            || Integer(score["rank"]) is not long rank || rank < 1 || rank > int.MaxValue
            || Integer(score["modifiedScore"]) is not long points || points < 0)
            throw InvalidPage();
        var id = ScoreJson.Id(player["id"]);
        var scoreId = ScoreJson.Id(score["id"]);
        if (!members.Contains(id) || !TryId(scoreId, out _)) throw InvalidPage();
        var denominator = (Number(score["multiplier"]) ?? double.NaN) * map.MaxScore!.Value;
        if (!(denominator > 0) || double.IsInfinity(denominator))
            throw new JsonException("Invalid ScoreSaber Friends accuracy denominator.");
        var accuracy = points / denominator;
        var pp = Number(score["pp"]);
        ScoreJson.Validate((int)rank, points, accuracy, pp);
        var timestamp = ScoreJson.ReadString(score["timeSet"]);
        var profile = ScoreJson.Profile(new JObject
        {
            ["country"] = ScoreJson.ReadString(player["country"]),
            ["name"] = ScoreJson.ReadString(player["name"]),
            ["avatar"] = ScoreJson.ReadString(player["profilePicture"])
        }, RatingProvider.ScoreSaber);
        var hmd = ScoreJson.Text(score["deviceHmd"]);
        var hmdId = Count(score["hmd"]);
        var left = ScoreJson.Text(score["deviceControllerLeft"]);
        var right = ScoreJson.Text(score["deviceControllerRight"]);
        var device = hmd != null || hmdId.HasValue || left != null || right != null
            ? new ScoreDevice(hmd, hmdId, null, null, left, right) : null;
        return new ScoreRow(new PlayerIdentity("ScoreSaber", id), scoreId, profile?.Name ?? "?",
            (int)rank, points, accuracy, map.Ranking == RankingStatus.Ranked ? pp : null, timestamp,
            Modifiers(score["modifiers"]), hasScoreSaberReplay: Boolean(score["hasReplay"]),
            playDetails: new ScorePlayDetails(Count(score["badCuts"]), Count(score["missedNotes"]), null,
                null, null, Boolean(score["fullCombo"]), device),
            profile: profile, matchFields: new PlayMatchFields(Integer(score["baseScore"]) is long baseScore && baseScore >= 0
                ? baseScore : null, ScoreDisplay.IsoTimestamp(timestamp), Count(score["maxCombo"])));
    }

    private static string? Modifiers(JToken? value)
    {
        if (value == null || value.Type == JTokenType.Null) return null;
        var text = ScoreJson.ReadString(value) ?? throw InvalidPage();
        if (string.IsNullOrWhiteSpace(text)) return "";
        var tokens = text.Split(',').Select(token => token.Trim()).ToArray();
        if (tokens.Any(token => token.Length == 0)) throw InvalidPage();
        return string.Join(",", tokens);
    }

    private static long? Integer(JToken? token) => token?.Type == JTokenType.Integer
        && long.TryParse(token.ToString(Formatting.None), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
            out var value) ? value : null;
    private static int? Count(JToken? token) => Integer(token) is >= 0 and <= int.MaxValue ? (int?)Integer(token) : null;
    private static double? Number(JToken? token) => token?.Type is JTokenType.Integer or JTokenType.Float
        ? token.Value<double>() : null;
    private static bool? Boolean(JToken? token) => token?.Type == JTokenType.Boolean ? token.Value<bool>() : null;
    private static JsonException InvalidPage() => new JsonException("Invalid ScoreSaber Friends page or row.");
}
