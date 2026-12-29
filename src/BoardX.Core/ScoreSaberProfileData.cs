using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static BoardX.Core.BeatLeaderProfileData;

namespace BoardX.Core;

internal sealed record ScoreSaberSummary(PlayerProfileSnapshot Profile, ProfileTrend Trend, double? PlusOne);

internal static class ScoreSaberProfileData
{
    private const RatingProvider SS = RatingProvider.ScoreSaber;

    internal static ScoreSaberSummary Summary(string json, string owner, RankingModes modes, DateTimeOffset now)
    {
        var root = ScoreJson.Read(json);
        if (root["player"] is not JObject player || ScoreJson.Id(player["id"]) != owner
            || player["stats"] is not JObject stats || stats.Value<int?>("realmId") != modes.ScoreSaber)
            throw new JsonException("Unexpected ScoreSaber profile.");
        var profile = PlayerProfileService.Parse(SS, owner, player, now, modes);
        var start = now.UtcDateTime.Date.AddDays(1 - Days);
        var pp = new double?[Days];
        var ranks = new double?[Days];
        if (root["history"] is JArray history)
            foreach (var row in history.OfType<JObject>())
            {
                if (ScoreDisplay.IsoTimestamp(ScoreJson.ReadString(row["createdAt"])) is not { } time
                    || row.Value<bool?>("estimated") == true) continue;
                var i = (time.UtcDateTime.Date - start).Days;
                if (i < 0 || i >= Days) continue;
                pp[i] = ScoreJson.FiniteNumber(row["totalPP"]);
                if (row.Value<int?>("rank") is > 0 and int rank) ranks[i] = rank;
            }
        return new(profile, new(start, pp, ranks), ScoreJson.FiniteNumber(stats["plusOnePP"]));
    }

    internal static string RankingsPath(RankingModes modes, int rank, string? country)
    {
        if (rank < 1) throw new ArgumentOutOfRangeException(nameof(rank));
        // Pick a small page with two neighbours on either side when possible.
        var size = 5;
        while (size < 15 && rank > 2 && ((rank - 1) % size < 2 || (rank - 1) % size >= size - 2)) size++;
        var page = (rank - 1) / size + 1;
        var sort = country == null ? "rank" : "countryRank&countries=" + Uri.EscapeDataString(country);
        return FormattableString.Invariant($"players?{modes.RealmParameter}&page={page}&limit={size}&sort={sort}&sortDirection=asc");
    }

    internal static MiniEntry[] Rankings(JObject root, RankingModes modes, string owner, int globalRank,
        string? country = null, ISet<string>? members = null)
    {
        if (root["data"] is not JArray data) throw new JsonException("Missing ScoreSaber rankings.");
        var rows = new List<MiniEntry>();
        foreach (var player in data.OfType<JObject>())
        {
            var id = ScoreJson.Id(player["id"]);
            if (members != null && !members.Contains(id) || country != null && ScoreJson.Country(player["country"]) != country)
                throw new JsonException("Wrong ScoreSaber ranking scope.");
            if (player["stats"] is not JObject stats || stats.Value<int?>("realmId") != modes.ScoreSaber
                || stats.Value<int?>("rank") is not (> 0 and int rank)
                || ScoreJson.FiniteNumber(stats["totalPP"]) is not double pp) continue;
            var place = country == null ? rank : stats.Value<int?>("countryRank");
            if (place > 0) rows.Add(new(id, ScoreJson.ReadString(player["name"]) ?? "?", place.Value, pp));
        }
        rows.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        var center = rows.FindIndex(row => row.Id == owner);
        if (center < 0 && members != null) center = rows.Count(row => row.Rank < globalRank);
        return rows.Skip(Math.Max(0, Math.Min(center - 2, rows.Count - 5))).Take(5).ToArray();
    }

    internal static string ScoresPath(string owner, RankingModes modes, ProfileList tab, int page,
        ProfileListOptions options, ProfileChart? history)
    {
        if (page < 1 || tab == ProfileList.Ranked || tab == ProfileList.Current && history == null)
            throw new ArgumentOutOfRangeException();
        var sort = options.Sort switch
        {
            ProfileSort.PP => "top",
            ProfileSort.Accuracy => "accuracy",
            _ => options.Ascending ? "oldest" : "recent"
        };
        var limit = history == null ? PageSize : HistorySize;
        var best = history == null && tab == ProfileList.All ? "true" : "all";
        var path = FormattableString.Invariant($"players/{Uri.EscapeDataString(owner)}/scores?{modes.RealmParameter}&page={page}&limit={limit}&personalBest={best}&sort={sort}");
        if (history != null) path += "&leaderboardId=" + Uri.EscapeDataString(history.Id);
        else if (!string.IsNullOrWhiteSpace(options.Search)) path += "&search=" + Uri.EscapeDataString(options.Search!);
        if (options.ReplaysOnly) path += "&hasReplay=true";
        return path;
    }

    internal static ProfileChart Chart(JObject board, RankingModes modes, MapContext? expected = null)
    {
        if (board["map"] is not JObject song || board["difficulty"] is not JObject difficulty)
            throw new JsonException("Missing ScoreSaber map.");
        var level = difficulty.Value<int?>("difficulty") switch
        {
            1 => "Easy", 3 => "Normal", 5 => "Hard", 7 => "Expert", 9 => "ExpertPlus",
            _ => throw new JsonException("Invalid ScoreSaber difficulty.")
        };
        var map = new MapContext(song.Value<string>("hash")!, level, "Standard", modes);
        var metadata = ScoreSaberRankingStatus.ParseMetadata(map, board);
        var id = ScoreJson.Id(board["id"]);
        if (metadata.LeaderboardId == null || expected != null && !map.Equals(expected)
            || difficulty["id"] != null && ScoreJson.Id(difficulty["id"]) != id)
            throw new JsonException("Unexpected ScoreSaber difficulty.");
        var cover = "https://cdn.scoresaber.com/covers/" + map.Hash.ToUpperInvariant() + ".png";
        var ranking = metadata.Ranking switch
        {
            RankingStatus.Ranked => MapRanking.Ranked, RankingStatus.Unranked => MapRanking.Unranked, _ => MapRanking.Unknown
        };
        return new(id, map, song.Value<string>("songName") ?? "Unknown map", song.Value<string>("songAuthorName") ?? "",
            string.Equals(song.Value<string>("coverUrl"), cover, StringComparison.OrdinalIgnoreCase) ? cover : null,
            ranking, metadata.Stars);
    }

    internal static ProfilePage Page(string json, string owner, RankingModes modes, ProfileList tab, int page,
        ProfileChart? history)
    {
        var root = ScoreJson.Read(json);
        var limit = history == null ? PageSize : HistorySize;
        if (root["metadata"] is not JObject meta || meta.Value<int?>("page") != page
            || meta.Value<int?>("itemsPerPage") != limit || meta.Value<int?>("totalItems") is not int total
            || root["data"] is not JArray rows || rows.Count > limit || total < rows.Count)
            throw new JsonException("Invalid ScoreSaber profile page.");
        var plays = new List<ProfilePlay>();
        var attempts = history != null || tab == ProfileList.Attempts;
        foreach (var item in rows)
        {
            if (item["score"] is not JObject score || ScoreJson.Id(score["player"]?["id"]) != owner
                || item["leaderboard"] is not JObject board)
                throw new JsonException("Unexpected ScoreSaber result.");
            var chart = Chart(board, modes, history?.Map);
            if (history != null && chart.Id != history.Id) throw new JsonException("Wrong leaderboard.");
            var outcome = score.Value<string>("playOutcome") switch
            {
                "CLEAR" => "Cleared", "FAIL" => "Failed", "RESTART" => "Restart", "QUIT" => "Quit", _ => "Attempt"
            };
            var timestamp = ScoreJson.ReadString(score["createdAt"]);
            var accuracy = ScoreJson.FiniteNumber(score["accuracy"]);
            if (accuracy > 1) accuracy = null;
            var pp = chart.Ranking == MapRanking.Ranked && outcome == "Cleared" ? ScoreJson.FiniteNumber(score["pp"]) : null;
            ScoreOverview? replay = null;
            if (history != null && score["hasReplay"]?.Type == JTokenType.Boolean && score.Value<bool>("hasReplay")
                && score["id"] != null && ReplayRules.TryScoreId(ScoreJson.Id(score["id"]), out _)
                && score.Value<long?>("modifiedScore") is >= 0 and long value && accuracy.HasValue)
                replay = new(SS, owner, ScoreJson.ReadString(score["player"]?["name"]), null, value, accuracy.Value, pp,
                    timestamp, ScoreJson.ModifierList(score["mods"]), ScoreJson.PlayDetails(score, SS),
                    ScoreJson.Id(score["id"]), chart.Map, null, true, null);
            plays.Add(new(chart, ScoreDisplay.IsoTimestamp(timestamp), accuracy, pp, attempts ? outcome : null,
                ScoreJson.FiniteNumber(score["playOutcomeTime"]), replay, null, null));
        }
        return new(total, plays.ToArray());
    }
}
