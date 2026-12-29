using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static BoardX.Core.BeatLeaderProfileData;

namespace BoardX.Core;

internal enum AccCategory { Overall, True, Standard, Tech }
internal sealed record AccProfile(PlayerProfileSnapshot[] Categories);
internal sealed record AccThreshold(double? Value);
internal sealed record AccMapRow(string Id, string MapId, string Title, string Artist, string Difficulty,
    string Mode, string? Cover, string Category, double? Complexity, DateTimeOffset? Date, string? Outcome, double? Accuracy);
internal sealed record AccReplay(string Owner, int BaseScore, string? BeatLeaderId, string? ScoreSaberId);

internal static class AccSaberProfileData
{
    internal const string Api = "https://api.accsaber.com/v1/";
    internal const RatingProvider AS = RatingProvider.AccSaberReloaded;
    private static readonly string[] Codes = { "overall", "true_acc", "standard_acc", "tech_acc" };
    internal static string Code(AccCategory category) => Codes[(int)category];
    private static string? CategoryId(JToken row) => ScoreJson.ReadString(row["categoryId"])?.ToLowerInvariant();

    internal static string? CategoryName(string? id) => id switch
    {
        "b0000000-0000-0000-0000-000000000001" => "True",
        "b0000000-0000-0000-0000-000000000002" => "Standard",
        "b0000000-0000-0000-0000-000000000003" => "Tech",
        "b0000000-0000-0000-0000-000000000005" => "Overall",
        _ => null
    };

    private static string Uuid(JToken? token) => Guid.TryParse(ScoreJson.ReadString(token), out var id) && id != Guid.Empty
        ? id.ToString() : throw new JsonException("Invalid AccSaber map ID.");

    internal static AccProfile Profile(string json, string owner)
    {
        var root = ScoreJson.Read(json);
        if (ScoreJson.Id(root["id"]) != owner || root["statistics"] is not JArray stats)
            throw new JsonException("Unexpected AccSaber profile.");
        var rows = new PlayerProfileSnapshot[Codes.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var name = ((AccCategory)i).ToString();
            var row = stats.OfType<JObject>().FirstOrDefault(s => CategoryName(CategoryId(s)) == name);
            if (row != null && ScoreJson.Id(row["userId"]) != owner) throw new JsonException("Wrong AccSaber player.");
            rows[i] = new(AS, owner, PlayerProfileState.Available, DateTimeOffset.UtcNow, root.Value<string>("userName"),
                ScoreJson.Country(root["country"]), Rank(row?["ranking"]), Rank(row?["countryRanking"]),
                ScoreJson.FiniteNumber(row?["ap"]), name, Codes[i]);
        }
        return new(rows);
    }

    private static int? Rank(JToken? value) => value?.Type == JTokenType.Integer && value.Value<int>() > 0 ? value.Value<int>() : null;

    internal static double?[] Skills(string json, string owner)
    {
        var root = ScoreJson.Read(json);
        if (ScoreJson.Id(root["userId"]) != owner || root["skills"] is not JArray skills)
            throw new JsonException("Unexpected AccSaber skill owner.");
        var result = new double?[Codes.Length];
        foreach (var row in skills)
        {
            var i = Array.IndexOf(Codes, row.Value<string>("categoryCode"));
            if (i >= 0 && ScoreJson.FiniteNumber(row["skillLevel"]) is <= 100 and double skill) result[i] = skill;
        }
        return result;
    }

    internal static AccThreshold Threshold(string json, string owner, AccCategory category)
    {
        var root = ScoreJson.Read(json);
        if (ScoreJson.Id(root["userId"]) != owner || root.Value<string>("categoryCode") != Code(category))
            throw new JsonException("Wrong AccSaber threshold.");
        return new(ScoreJson.FiniteNumber(root["rawApForOneGain"]));
    }

    // Snapshots are changes, not midnight totals. Use the last known state at each UTC boundary.
    internal static ProfileTrend Trend(string json, string owner, AccCategory category, DateTimeOffset now)
    {
        var start = now.UtcDateTime.Date.AddDays(1 - Days);
        var ap = new double?[Days];
        var ranks = new double?[Days];
        var next = 0;
        double? points = null, rank = null;
        foreach (var row in ArrayRows(json))
        {
            if (ScoreJson.Id(row["userId"]) != owner || CategoryName(CategoryId(row)) != category.ToString())
                throw new JsonException("Wrong AccSaber history.");
            if (ScoreDisplay.IsoTimestamp(row.Value<string>("createdAt")) is not { } time) continue;
            while (next < Days && start.AddDays(next) < time.UtcDateTime) Save();
            points = ScoreJson.FiniteNumber(row["ap"]);
            rank = Rank(row["ranking"]);
        }
        while (next < Days) Save();
        return new(start, ap, ranks);

        void Save() { ap[next] = points; ranks[next++] = rank; }
    }

    private static IEnumerable<JObject> ArrayRows(string json)
    {
        using var input = new System.IO.StringReader(json);
        using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 };
        if (!reader.Read() || reader.TokenType != JsonToken.StartArray) throw new JsonException("Expected AccSaber history.");
        while (reader.Read() && reader.TokenType != JsonToken.EndArray) yield return JObject.Load(reader);
        if (reader.TokenType != JsonToken.EndArray || reader.Read()) throw new JsonException("Invalid AccSaber history.");
    }

    internal static string RankPath(AccCategory category, int rank, string? country)
    {
        var size = 5;
        while (size < 15 && rank > 2 && ((rank - 1) % size < 2 || (rank - 1) % size >= size - 2)) size++;
        return FormattableString.Invariant($"leaderboards/{Code(category)}?page={(rank - 1) / size}&size={size}")
            + (country == null ? "" : "&country=" + Uri.EscapeDataString(country));
    }

    internal static MiniEntry[] Rankings(string json, string owner, string? country)
    {
        var rows = new List<MiniEntry>();
        var data = ScoreJson.Read(json)["content"] as JArray ?? throw new JsonException("Missing ranking.");
        foreach (var row in data)
        {
            if (country != null && ScoreJson.Country(row["country"]) != country) throw new JsonException("Wrong country.");
            if (Rank(row[country == null ? "ranking" : "countryRanking"]) is int rank
                && ScoreJson.FiniteNumber(row["ap"]) is double ap)
                rows.Add(new(ScoreJson.Id(row["userId"]), ScoreJson.ReadString(row["userName"]) ?? "?", rank, ap));
        }
        var center = rows.FindIndex(r => r.Id == owner);
        return rows.Skip(Math.Max(0, Math.Min(center - 2, rows.Count - 5))).Take(5).ToArray();
    }

    internal static string ListPath(AccCategory category, ProfileList tab, int index, ProfileListOptions order, ProfileChart? chart)
    {
        var plays = chart != null || tab == ProfileList.Attempts;
        var missing = tab == ProfileList.Missing;
        var path = plays ? "plays" : missing ? "missing-maps" : "scores";
        var size = chart == null ? PageSize : HistorySize;
        var sort = plays ? "endedAt" : order.Sort switch
        {
            ProfileSort.PP => "ap", ProfileSort.Accuracy => "accuracy", ProfileSort.Stars => "complexity",
            _ => missing ? "rankedAt" : "timeSet"
        };
        var query = FormattableString.Invariant($"{path}?page={index}&size={size}&sort={sort},") + (order.Ascending ? "asc" : "desc");
        if (chart != null) return query + "&mapDifficultyId=" + Uuid(chart.Id);
        if (plays) return query;
        if (category != AccCategory.Overall) query += "&categoryId=" + Code(category);
        if (!string.IsNullOrWhiteSpace(order.Search)) query += "&search=" + Uri.EscapeDataString(order.Search!);
        if (missing && order.MinStars.HasValue) query += "&complexityMin=" + ProfileListOptions.Stars(order.MinStars);
        if (missing && order.MaxStars.HasValue) query += "&complexityMax=" + ProfileListOptions.Stars(order.MaxStars);
        return query;
    }

    private static string Difficulty(JToken row) => row.Value<string>("difficulty") switch
    {
        "EASY" => "Easy", "NORMAL" => "Normal", "HARD" => "Hard", "EXPERT" => "Expert", "EXPERT_PLUS" => "ExpertPlus",
        _ => throw new JsonException("Unsupported AccSaber difficulty.")
    };

    private static string? Cover(JToken row)
    {
        var url = ScoreJson.ReadString(row["coverUrl"]);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort
            && uri.UserInfo.Length == 0 && (uri.Host == "cdn.beatsaver.com" || uri.Host.EndsWith(".cdn.beatsaver.com", StringComparison.Ordinal))
            ? url : null;
    }

    // The BeatSaver image filename is a hint for local display only. Downloads use the verified map response.
    internal static string? PreviewHash(string? cover)
    {
        if (cover == null || !Uri.TryCreate(cover, UriKind.Absolute, out var uri)) return null;
        var name = System.IO.Path.GetFileNameWithoutExtension(uri.AbsolutePath);
        return name.Length == 40 && name.All(Uri.IsHexDigit) ? name.ToLowerInvariant() : null;
    }

    private static string Outcome(JToken play) => play.Value<string>("endType") switch
    {
        "completed" => "Cleared", "failed" or "fail" => "Failed", "quit" => "Quit", "restart" or "restarted" => "Restart",
        _ => "Attempt"
    };

    internal static ProfileChart Resolve(string json, RankingModes modes, MapContext? expected, AccMapRow? entry)
    {
        var map = ScoreJson.Read(json);
        if (entry != null && Uuid(map["id"]) != entry.MapId) throw new JsonException("Wrong AccSaber map.");
        var context = expected ?? new MapContext(map.Value<string>("songHash")!, entry!.Difficulty, entry.Mode, modes);
        var metadata = RestRatingMetadataProvider.Parse(RatingMapKey.For(AS, context), json);
        if (metadata?.LeaderboardId == null || entry != null && metadata.LeaderboardId != entry.Id)
            throw new ProviderException("No matching AccSaber difficulty.", 404);
        return new(metadata.LeaderboardId, context, map.Value<string>("songName") ?? "Current map",
            map.Value<string>("songAuthor") ?? "", Cover(map), metadata.Ranking, metadata.Difficulty);
    }

    internal static ProfilePage Page(string json, string owner, RankingModes modes, ProfileList tab, int index, ProfileChart? chart)
    {
        var root = ScoreJson.Read(json);
        var size = chart == null ? PageSize : HistorySize;
        if (root.Value<int?>("number") != index || root.Value<int?>("size") != size || root["content"] is not JArray data
            || data.Count > size || root.Value<int?>("totalElements") is not int total || total < data.Count)
            throw new JsonException("Bad AccSaber page.");
        if (chart != null)
            return new(total, data.Select(row => Attempt(row, owner, chart)).ToArray());
        if (tab == ProfileList.All)
            return new(total, data.Select(row => Score(row, owner, modes, null)).ToArray());

        // The plays and missing-maps payloads omit the SHA1. Resolve it only when the user selects the map.
        var missing = tab == ProfileList.Missing;
        var entries = new List<AccMapRow>();
        foreach (var row in data)
        {
            var map = missing ? row : row["map"] ?? throw new JsonException("Missing map.");
            entries.Add(new(Uuid(map["id"]), Uuid(map["mapId"]), map.Value<string>("songName") ?? "?",
                map.Value<string>("songAuthor") ?? "", Difficulty(map), map.Value<string>("characteristic")!,
                Cover(map), CategoryName(CategoryId(map)) ?? "", ScoreJson.FiniteNumber(map["complexity"]),
                ScoreDisplay.IsoTimestamp(row.Value<string>(missing ? "rankedAt" : "endedAt")),
                missing ? null : Outcome(row), ScoreJson.FiniteNumber(row["accuracy"])));
        }
        return new(total, Array.Empty<ProfilePlay>()) { AccMaps = entries.ToArray() };
    }

    internal static ProfilePage ScoresHistory(string json, string owner, ProfileChart chart)
    {
        var rows = ArrayRows(json).Select(row => Score(row, owner, chart.Map.Modes, chart)).OrderByDescending(x => x.Date).ToArray();
        return new(rows.Length, rows);
    }

    private static ProfilePlay Score(JToken row, string owner, RankingModes modes, ProfileChart? expected)
    {
        var id = Uuid(row["mapDifficultyId"]);
        var map = new MapContext(row.Value<string>("songHash")!, Difficulty(row), row.Value<string>("characteristic")!, modes);
        if (ScoreJson.Id(row["userId"]) != owner || expected != null && (id != expected.Id || !map.Equals(expected.Map)))
            throw new JsonException("Wrong AccSaber score.");
        var chart = expected ?? new ProfileChart(id, map, row.Value<string>("songName") ?? "?", row.Value<string>("songAuthor") ?? "",
            Cover(row), MapRanking.Ranked, ScoreJson.FiniteNumber(row["complexity"]));
        var play = new ProfilePlay(chart, ScoreDisplay.IsoTimestamp(row.Value<string>("timeSet")), ScoreJson.FiniteNumber(row["accuracy"]),
            ScoreJson.FiniteNumber(row["ap"]), expected == null ? null : row.Value<bool?>("active") == true ? "Current score" : "Previous score",
            null, null, null, null);
        if (expected == null || row.Value<int?>("scoreNoMods") is not (> 0 and int raw)) return play;
        string? Id(string key) => ReplayRules.TryScoreId(row[key]?.ToString(), out _) ? row[key]!.ToString() : null;
        var bl = Id("blScoreId");
        var ss = Id("ssScoreId");
        return bl == null && ss == null ? play : play with { AccReplay = new(owner, raw, bl, ss) };
    }

    internal static ScoreOverview LinkedReplay(string json, ProfileChart chart, AccReplay link, RatingProvider provider)
    {
        var root = ScoreJson.Read(json);
        var map = chart.Map;
        if (provider == RatingProvider.BeatLeader)
        {
            var uri = BeatLeaderProvider.ReplayUri(root["replay"], out _);
            if (!BeatLeaderProfileData.TrustedReplay(uri) || ScoreJson.Id(root["id"]) != link.BeatLeaderId
                || ScoreJson.Id(root["playerId"]) != link.Owner || root.Value<int?>("baseScore") != link.BaseScore
                || !string.Equals(root["song"]?.Value<string>("hash"), map.Hash, StringComparison.OrdinalIgnoreCase)
                || root["difficulty"]?.Value<string>("difficultyName") != map.Difficulty
                || root["difficulty"]?.Value<string>("modeName") != map.Mode)
                throw new JsonException("Unverified BeatLeader replay.");
            return new ScoreOverview(provider, link.Owner, null, null, root.Value<long>("modifiedScore"),
                ScoreJson.FiniteNumber(root["accuracy"]) ?? 0, null, root.Value<string>("timeset"),
                ScoreJson.ReadString(root["modifiers"]), ScoreJson.PlayDetails(root, provider), link.BeatLeaderId!,
                map, uri, null, null) { AttemptBaseScore = link.BaseScore };
        }
        if (provider != RatingProvider.ScoreSaber || root["score"] is not JObject score || root["leaderboard"] is not JObject board
            || ScoreJson.Id(score["id"]) != link.ScoreSaberId || ScoreJson.Id(score["player"]?["id"]) != link.Owner
            || score.Value<int?>("unmodifiedScore") != link.BaseScore || score.Value<bool?>("hasReplay") != true
            || !string.Equals(board["map"]?.Value<string>("hash"), map.Hash, StringComparison.OrdinalIgnoreCase)
            || board["difficulty"]?.Value<int?>("difficulty") != ScoreSaberProvider.DifficultyValue(map)
            || board["difficulty"]?.Value<string>("gameMode") != "SoloStandard")
            throw new JsonException("Unverified ScoreSaber replay.");
        return new(provider, link.Owner, null, null, score.Value<long>("modifiedScore"), ScoreJson.FiniteNumber(score["accuracy"]) ?? 0,
            null, score.Value<string>("createdAt"), ScoreJson.ModifierList(score["mods"]), ScoreJson.PlayDetails(score, provider),
            link.ScoreSaberId!, map, null, true, null);
    }

    private static ProfilePlay Attempt(JToken row, string owner, ProfileChart chart)
    {
        var map = row["map"] ?? throw new JsonException("Missing attempt map.");
        if (Uuid(map["id"]) != chart.Id || Difficulty(map) != chart.Map.Difficulty || map.Value<string>("characteristic") != chart.Map.Mode)
            throw new JsonException("Wrong attempt difficulty.");
        var ended = row.Value<string>("endedAt");
        var date = ScoreDisplay.IsoTimestamp(ended);
        var acc = ScoreJson.FiniteNumber(row["accuracy"]);
        ScoreOverview? replay = null;
        if (date != null && row.Value<bool?>("hasReplay") == true && row.Value<int?>("scoreNoMods") is >= 0 and int raw
            && long.TryParse(owner, NumberStyles.None, CultureInfo.InvariantCulture, out var playerId) && playerId > 0)
        {
            var uri = new Uri(Api + "users/" + owner + "/plays/" + Uri.EscapeDataString(ended!) + "/replay.bsor");
            replay = new ScoreOverview(RatingProvider.BeatLeader, owner, null, null, raw, acc ?? 0, null,
                date.Value.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), null, ScoreJson.PlayDetails(row, AS),
                ended!, chart.Map, uri, null, null) { AttemptBaseScore = raw };
        }
        return new(chart, date, acc, null, Outcome(row), ScoreJson.FiniteNumber(row["finishedTime"]), replay, null, null);
    }
}
