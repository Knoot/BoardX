using System;
using System.Collections.Generic;
using System.Linq;
using BoardX.SSAuthResearch;
using Newtonsoft.Json.Linq;

namespace BoardX.SSApiResearch;

internal sealed class Row(JObject source, bool legacy = false)
{
    internal JObject Source { get; } = source;
    internal string Player { get; } = JsonData.Id((source[legacy ? "leaderboardPlayerInfo" : "player"] as JObject)?["id"]);
    internal string Country { get; } = (string?)((source["player"] as JObject)?["country"]) ?? "";
    internal string Score { get; } = JsonData.Id(source["id"]);
    internal int Rank { get; } = JsonData.PositiveInt(source["rank"]);
    internal int Points { get; } = JsonData.PositiveInt(source["modifiedScore"]);
    internal bool Valid => Player.Length > 0 && Score.Length > 0 && Rank > 0 && Points > 0;
    internal bool SameScore(Row other) => Player == other.Player && Score == other.Score && Points == other.Points;
}

internal sealed class Block
{
    internal int Page { get; }
    internal int Size { get; }
    internal int Total { get; }
    internal int Pages { get; }
    internal Row[] Rows { get; }
    internal Row? Viewer { get; }
    internal bool Ties => Rows.Zip(Rows.Skip(1), (a, b) => a.Points == b.Points).Any(equal => equal);

    internal Block(JObject result, int page, int size, bool pivot = false, string? country = null, bool legacy = false)
    {
        var metadata = result["metadata"] as JObject ?? throw new StopTrial("missing-metadata");
        Page = JsonData.PositiveInt(metadata["page"]);
        Size = JsonData.PositiveInt(metadata["itemsPerPage"]);
        var total = metadata[legacy ? "total" : "totalItems"];
        if (total?.Type != JTokenType.Integer || !int.TryParse(total.ToString(), out var value) || value < 0)
            throw new StopTrial("invalid-total");
        Total = value;
        Pages = Total == 0 ? 0 : RankEvidence.PageOf(Total, size);
        if ((!pivot && Page != page) || Page < 1 || Size != size
            || !legacy && (metadata["totalPages"]?.Type != JTokenType.Integer || (int?)metadata["totalPages"] != Pages)
            || result[legacy ? "scores" : "data"] is not JArray rows || rows.Count > size || rows.Count > Total
            || !pivot && rows.Count != Math.Min(size, Math.Max(0L, Total - (page - 1L) * size)))
            throw new StopTrial("invalid-pagination");
        Rows = rows.Select(token => new Row(token as JObject ?? throw new StopTrial("invalid-row"), legacy)).ToArray();
        if (Rows.Any(row => !row.Valid || country != null && !string.Equals(row.Country, country, StringComparison.OrdinalIgnoreCase))
            || Rows.Select(r => r.Player).Distinct().Count() != Rows.Length || Rows.Select(r => r.Score).Distinct().Count() != Rows.Length
            || Rows.Zip(Rows.Skip(1), (a, b) => a.Points >= b.Points).Any(valid => !valid))
            throw new StopTrial("invalid-rows-order-or-filter");
        if (result["playerScore"] is JObject viewer) Viewer = new Row(viewer);
        else if (result["playerScore"] is { Type: not JTokenType.Null }) throw new StopTrial("invalid-viewer-shape");
    }

    internal int? Ordinal(Row reference)
    {
        var index = Array.FindIndex(Rows, row => row.Player == reference.Player);
        if (index < 0) return null;
        if (!Rows[index].SameScore(reference)) throw new StopTrial("own-row-mismatch");
        return checked((Page - 1) * Size + index + 1);
    }

    internal void VerifyViewer(Row reference, bool required)
    {
        if (Viewer == null && required) throw new StopTrial("missing-viewer");
        if (Viewer != null && (!Viewer.Valid || !Viewer.SameScore(reference))) throw new StopTrial("viewer-mismatch");
    }
}

internal static class RankEvidence
{
    internal static bool ValidCountry(string value) => value.Length == 2 && value.All(c => c is >= 'A' and <= 'Z');
    internal static int PageOf(int ordinal, int size) => (ordinal - 1) / size + 1;

    internal static string Meaning(int global, int? ordinal, int? raw)
    {
        if (!ordinal.HasValue || !raw.HasValue || ordinal == global) return "Ambiguous";
        if (raw == global) return "Global";
        return raw == ordinal ? "Scoped" : "Ambiguous";
    }

    internal static object Summary(Block block, Row reference, string scope)
    {
        var ordinal = block.Ordinal(reference);
        var visible = block.Rows.SingleOrDefault(r => r.Player == reference.Player);
        return new
        {
            scope, block.Page, block.Size, block.Total, block.Pages, rowCount = block.Rows.Length, ties = block.Ties,
            ownerInData = visible != null, globalRank = reference.Rank, viewerRank = block.Viewer?.Rank, rawOwnRowRank = visible?.Rank,
            scopedOrdinal = ordinal, page10 = ordinal.HasValue ? PageOf(ordinal.Value, 10) : (int?)null,
            block100 = ordinal.HasValue ? PageOf(ordinal.Value, 100) : (int?)null,
            rawRankMinusOrdinal = ordinal.HasValue && block.Viewer != null ? block.Viewer.Rank - ordinal : null,
            rankMeaning = scope == "global" ? "GlobalContext" : Meaning(reference.Rank, ordinal, block.Viewer?.Rank),
            playerScore = block.Viewer == null ? null : Coverage(block.Viewer, reference)
        };
    }

    private static object Coverage(Row viewer, Row reference)
    {
        var obj = viewer.Source;
        var accuracy = Numeric(obj["accuracy"]);
        var pp = Numeric(obj["pp"]);
        var mods = obj["mods"];
        var coreValid = viewer.Valid && accuracy is >= 0 and <= 1 && (obj["pp"] == null || obj["pp"]!.Type == JTokenType.Null || pp >= 0)
            && (mods == null || mods.Type == JTokenType.Null || mods is JArray array && array.All(x => x.Type == JTokenType.String));
        return new
        {
            coreValid,
            accuracyMatches = accuracy.HasValue && accuracy == Numeric(reference.Source["accuracy"]),
            ppMatches = pp == Numeric(reference.Source["pp"]),
            fields = new[] { "accuracy", "pp", "createdAt", "mods", "fullCombo", "hasReplay", "device", "legacyHmdId",
                "player", "unmodifiedScore", "maxCombo", "badCuts", "missedNotes", "personalBest" }.ToDictionary(name => name,
                name => new { viewer = Kind(obj[name]), personal = Kind(reference.Source[name]),
                    equal = name == "player" ? null : (bool?)JToken.DeepEquals(obj[name], reference.Source[name]) }),
            profile = new[] { "name", "country", "avatar", "role" }.ToDictionary(name => name, name =>
                Kind((obj["player"] as JObject)?[name]))
        };
    }

    private static string Kind(JToken? part) => part?.Type.ToString() ?? "Absent";
    private static double? Numeric(JToken? value) => value?.Type is JTokenType.Float or JTokenType.Integer
        && value.Value<double>() is var n && !double.IsNaN(n) && !double.IsInfinity(n) ? n : null;

    internal static object Pivot(Block pivot, Block first, Block? second, Row reference)
    {
        var ordinal = first.Ordinal(reference) ?? second?.Ordinal(reference);
        var ordinary = first.Rows.Concat(second?.Rows ?? Array.Empty<Row>()).ToArray();
        var expectedPage = ordinal.HasValue ? PageOf(ordinal.Value, 10) : (int?)null;
        var start = expectedPage.HasValue ? (expectedPage.Value - 1) * 10 : -1;
        var exactRows = start >= 0 && start < ordinary.Length && pivot.Rows.Length > 0 && pivot.Rows.Select(r => r.Score)
            .SequenceEqual(ordinary.Skip(start).Take(Math.Min(10, first.Total - start)).Select(r => r.Score));
        var ownerPresent = pivot.Ordinal(reference).HasValue;
        var sameTotal = pivot.Total == first.Total;
        var index = pivot.Rows.Length == 0 ? -1 : Array.FindIndex(ordinary, row => row.Score == pivot.Rows[0].Score);
        var contiguous = index >= 0 && pivot.Rows.Select(row => row.Score)
            .SequenceEqual(ordinary.Skip(index).Take(pivot.Rows.Length).Select(row => row.Score));
        return new
        {
            pivot.Page, pivot.Size, pivot.Total, pivot.Pages, rowCount = pivot.Rows.Length, ownerPresent, sameTotal,
            firstRawRank = pivot.Rows.FirstOrDefault()?.Rank, ownRawRank = pivot.Rows.SingleOrDefault(r => r.Player == reference.Player)?.Rank,
            playerScoreRank = pivot.Viewer?.Rank, expectedPage, exactRows, contiguous, startOrdinal = contiguous ? index + 1 : (int?)null,
            verdict = exactRows && ownerPresent && sameTotal && pivot.Page == expectedPage ? "AlignedOrdinaryPage"
                : exactRows && ownerPresent ? "RowsAlignedMetadataUnverified" : contiguous && ownerPresent ? "WindowNotOrdinaryPage" : "NoVerifiedDirectPage"
        };
    }

    internal static bool SameOrder(Block a, Block b) => a.Total == b.Total && a.Rows.Select(r => r.Score).SequenceEqual(b.Rows.Select(r => r.Score))
        && a.Rows.Zip(b.Rows, (x, y) => x.SameScore(y)).All(equal => equal);

    internal static object Legacy(Block v2, Block legacy, Row self, FriendsSnapshot snapshot)
    {
        var supported = !v2.Rows.Any(r => !r.Valid) && v2.Total == v2.Rows.Length && legacy.Total == legacy.Rows.Length;
        var members = new HashSet<string>(snapshot.Csv.Split(',')) { self.Player };
        var legacyByScore = legacy.Rows.ToDictionary(row => row.Score);
        var outsideSteam = v2.Rows.Count(row => !members.Contains(row.Player));
        return new
        {
            complete = supported, v2Total = v2.Total, legacyTotal = legacy.Total, outsideSteam,
            nonOwnerResults = v2.Rows.Count(row => row.Player != self.Player),
            membershipMatches = supported && v2.Rows.Select(r => r.Player).OrderBy(x => x).SequenceEqual(legacy.Rows.Select(r => r.Player).OrderBy(x => x)),
            orderAndScoresMatch = supported && SameOrder(v2, legacy),
            v2You = v2.Ordinal(self).HasValue, legacyYou = legacy.Ordinal(self).HasValue,
            commonScores = v2.Rows.Count(r => legacyByScore.ContainsKey(r.Score)),
            equalRawRank = v2.Rows.Count(r => legacyByScore.TryGetValue(r.Score, out var old) && r.Rank == old.Rank),
            equalPp = v2.Rows.Count(r => legacyByScore.TryGetValue(r.Score, out var old) && Numeric(r.Source["pp"]) == Numeric(old.Source["pp"])),
            equalReplay = v2.Rows.Count(r => legacyByScore.TryGetValue(r.Score, out var old) && JToken.DeepEquals(r.Source["hasReplay"], old.Source["hasReplay"])),
            equalAccuracyWithinEpsilon = v2.Rows.Count(r => legacyByScore.TryGetValue(r.Score, out var old) &&
                Numeric(old.Source["multiplier"]) is > 0 and var multiplier && Numeric(r.Source["accuracy"]) is double accuracy &&
                Math.Abs(accuracy - old.Points / (MatrixHttp.WakeUpMaxScore * multiplier)) <= 0.000001)
        };
    }
}
