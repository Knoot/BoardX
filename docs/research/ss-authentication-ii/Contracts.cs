using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.SSAuthResearch;

internal sealed class StopTrial(string reason) : Exception(reason);

internal sealed class RequestPlan
{
    internal Guid RunId { get; }
    internal DateTimeOffset Until { get; }

    private RequestPlan(Guid runId, DateTimeOffset until) { RunId = runId; Until = until; }

    internal static RequestPlan Read(string json, int pid, Guid module, string moduleHash, DateTimeOffset now)
    {
        var root = JsonData.Read(json);
        if (root.Count != 8 || (string?)root["operation"] != "VerifyOwnScore"
            || (string?)root["selection"] != "RankedStandard"
            || (string?)root["gameVersion"] != "1.44.1" || JsonData.PositiveInt(root["pid"]) != pid
            || !Guid.TryParse((string?)root["researchMvid"], out var id) || id != module
            || !string.Equals((string?)root["researchSha256"], moduleHash, StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact((string?)root["runId"], "N", out var run) || run == Guid.Empty
            || !DateTimeOffset.TryParseExact((string?)root["expiresUtc"], "O", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var until) || until.Offset != TimeSpan.Zero
            || until <= now || until - now > TimeSpan.FromMinutes(15))
            throw new StopTrial("invalid-or-expired-request");
        return new RequestPlan(run, until);
    }

    internal static RequestPlan Claim(string directory, int pid, Guid module, string moduleHash, DateTimeOffset now)
    {
        var request = Path.Combine(directory, "request.json");
        var claim = Path.Combine(directory, "claim.json");
        File.Move(request, claim);
        using var reader = new StreamReader(claim);
        var buffer = new char[1025];
        var count = reader.ReadBlock(buffer, 0, buffer.Length);
        if (count == buffer.Length) throw new StopTrial("request-too-large");
        return Read(new string(buffer, 0, count), pid, module, moduleHash, now);
    }
}

internal static class JsonData
{
    internal static JObject Read(string json)
    {
        using var input = new StringReader(json);
        using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None, MaxDepth = 24 };
        var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (reader.Read()) throw new StopTrial("invalid-json");
        return root;
    }

    internal static string Id(JToken? value) => value?.Type is JTokenType.String or JTokenType.Integer
        && IsId(value.ToString()) ? value.ToString() : "";
    internal static bool IsId(string value) => value.Length is > 0 and <= 20 && value[0] != '0'
        && value.All(c => c >= '0' && c <= '9');

    internal static int PositiveInt(JToken? value) => value?.Type == JTokenType.Integer
        && int.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var result) ? result : 0;
}

internal sealed class ControlMap
{
    internal string Hash { get; }
    internal int Difficulty { get; }
    internal int Realm { get; }
    internal long Leaderboard { get; }
    internal string Description { get; }
    internal string Segment => FormattableString.Invariant($"{Hash}/SoloStandard/{Difficulty}");
    internal string RealmQuery => FormattableString.Invariant($"realmId={Realm}");

    internal ControlMap(string hash, int difficulty, int realm, long leaderboard, string description = "")
    {
        if (!Regex.IsMatch(hash, "\\A[0-9a-fA-F]{40}\\z", RegexOptions.CultureInvariant)
            || difficulty is not (1 or 3 or 5 or 7 or 9) || realm <= 0 || leaderboard <= 0)
            throw new StopTrial("invalid-control-map");
        Hash = hash.ToLowerInvariant(); Difficulty = difficulty; Realm = realm; Leaderboard = leaderboard;
        Description = new string(description.Where(c => char.IsLetterOrDigit(c) || " .,'-()".Contains(c)).Take(80).ToArray());
    }

    internal static ControlMap Select(JObject root, string owner)
    {
        if (root["data"] is not JArray data || data.Count > 24) throw new StopTrial("invalid-public-list");
        var entries = data.OfType<JObject>().Where(item => item["score"] is JObject score
            && JsonData.Id(score["player"]?["id"]) == owner && JsonData.PositiveInt(score["modifiedScore"]) > 0
            && (bool?)score["personalBest"] == true && (string?)item["leaderboard"]?["difficulty"]?["gameMode"] == "SoloStandard"
            && (string?)item["leaderboard"]?["realm"]?["leaderboardStatus"] == "RANKED");
        var selected = entries.OrderByDescending(item => JsonData.PositiveInt(item["score"]?["rank"]) > 10).FirstOrDefault();
        if (selected?["leaderboard"] is not JObject board) throw new StopTrial("no-ranked-own-standard-score");
        return new ControlMap((string?)board["map"]?["hash"] ?? "", JsonData.PositiveInt(board["difficulty"]?["difficulty"]),
            JsonData.PositiveInt(board["realm"]?["realmId"]), JsonData.PositiveInt(board["id"]),
            (string?)board["map"]?["songName"] ?? "");
    }
}

internal sealed class PersonalReference
{
    private readonly string _owner;
    private readonly string _score;
    private readonly int _points;
    internal int GlobalRank { get; }

    internal PersonalReference(JObject score, string owner)
    {
        _owner = owner;
        _score = JsonData.Id(score["id"]);
        _points = JsonData.PositiveInt(score["modifiedScore"]);
        GlobalRank = JsonData.PositiveInt(score["rank"]);
        if (score["player"] is not JObject player || JsonData.Id(player["id"]) != owner
            || _score.Length == 0 || _points <= 0 || GlobalRank <= 0)
            throw new StopTrial("public-reference-mismatch");
    }

    internal int Match(JObject reply)
    {
        if (reply["playerScore"] is not JObject score) throw new StopTrial("player-score-absent");
        if (reply["metadata"] is not JObject metadata || JsonData.PositiveInt(metadata["page"]) != 1
            || JsonData.PositiveInt(metadata["itemsPerPage"]) != 10 || reply["data"] is not JArray rows || rows.Count > 10)
            throw new StopTrial("viewer-page-mismatch");
        if (score["player"] is not JObject player || JsonData.Id(player["id"]) != _owner || JsonData.Id(score["id"]) != _score
            || JsonData.PositiveInt(score["modifiedScore"]) != _points || JsonData.PositiveInt(score["rank"]) <= 0)
            throw new StopTrial("viewer-reference-mismatch");
        return JsonData.PositiveInt(score["rank"]);
    }
}

internal sealed class Session
{
    internal string Id { get; }
    internal string Key { get; }

    internal Session(JObject body)
    {
        Id = body["sessionId"]?.Type == JTokenType.String ? (string)body["sessionId"]! : "";
        Key = body["key"]?.Type == JTokenType.String ? (string)body["key"]! : "";
        if (!Guid.TryParse(Id, out var id) || id == Guid.Empty || Key.Length is < 1 or > 1024
            || Key.Any(c => c < '!' || c > '~')) throw new StopTrial("invalid-game-session");
    }
}
