using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

internal enum ProfileList { All, Ranked, Attempts, Current, Missing }
internal sealed record MiniEntry(string Id, string Name, int Rank, double Pp);
internal sealed record MiniRankings(MiniEntry[] Global, MiniEntry[] Country, MiniEntry[]? Friends)
{
    internal double? ReferencePoints(string id, double? fallback) =>
        Array.Find(Global, x => x.Id == id)?.Pp ?? Array.Find(Country, x => x.Id == id)?.Pp
        ?? (Friends == null ? null : Array.Find(Friends, x => x.Id == id)?.Pp) ?? fallback;
}
internal sealed record ProfileTrend(DateTime Start, double?[] Points, double?[] Places);
internal sealed record ProfileChart(string Id, MapContext Map, string Title, string Artist, string? Cover = null,
    MapRanking Ranking = MapRanking.Unknown, double? Stars = null);
internal sealed record ProfilePlay(ProfileChart Chart, DateTimeOffset? Date, double? Accuracy,
    double? Points, string? Outcome, double? Seconds, ScoreOverview? Replay, double? FcAccuracy, double? FcPp)
{
    internal AccReplay? AccReplay { get; init; }
    internal MissingAttemptReplay? MissingReplay { get; init; }
}
internal sealed record MissingAttemptReplay(string Owner, int BaseScore, string? ScoreId, string? Modifiers, Uri? Link);
internal sealed record ProfilePage(int Total, ProfilePlay[] Plays)
{
    internal AccMapRow[]? AccMaps { get; init; }
}

internal static class BeatLeaderProfileData
{
    internal const int PageSize = 6;
    internal const int HistorySize = 5;
    internal const int Days = 30;

    internal const int CompactSize = 100;
    internal sealed record CompactPage(int Total, double[] Points);

    internal static CompactPage CompactPoints(string json, int page)
    {
        var root = ScoreJson.Read(json);
        if (root["metadata"] is not JObject meta || meta.Value<int?>("page") != page
            || meta.Value<int?>("itemsPerPage") != CompactSize || meta.Value<int?>("total") is not int total
            || total < 0 || root["data"] is not JArray rows || rows.Count != Math.Min(CompactSize, total - (page - 1) * CompactSize))
            throw new JsonException("Invalid BeatLeader compact page.");
        var points = new double[rows.Count];
        for (var i = 0; i < rows.Count; i++)
            points[i] = ScoreJson.FiniteNumber(rows[i]["score"]?["pp"]) ?? throw new JsonException("Missing score PP.");
        return new(total, points);
    }

    // Inserting a new score at index i shifts the whole tail down by one weight.
    // Its gain is x * decay^i - (1 - decay) * (total - weighted prefix).
    internal static double? PlusOne(IReadOnlyList<double> points, int count, double total)
    {
        const double decay = 0.965;
        if (points.Count == 0 || total <= 0) return null;
        double prefix = 0, weight = 1;
        for (var i = 0; i < points.Count; i++)
        {
            var pp = points[i];
            if (i > 0 && pp > points[i - 1]) throw new JsonException("Unsorted BeatLeader scores.");
            prefix += pp * weight;
            weight *= decay;
        }

        // Totals are rounded by BL. Reject a stale or unrelated total outside the possible tail.
        var maxTail = points[points.Count - 1] * weight * (1 - Math.Pow(decay, count - points.Count)) / (1 - decay);
        var tolerance = Math.Max(0.001, total * 0.00001);
        if (prefix > total + tolerance || prefix + maxTail < total - tolerance)
            throw new JsonException("BeatLeader total does not match the compact scores.");
        // With the full list there is no need to propagate rounding from the profile.
        var tail = points.Count == count ? prefix : total;
        weight = 1;
        foreach (var pp in points)
        {
            var candidate = (1 + (1 - decay) * tail) / weight;
            if (candidate >= pp) return candidate;
            tail -= pp * weight;
            weight *= decay;
        }
        // Only a complete list proves that the score would be inserted last.
        return points.Count == count ? 1 / weight : null;
    }

    internal static string MiniPath(PlayerProfileSnapshot player, RankingModes modes, bool friends) =>
        FormattableString.Invariant($"minirankings?rank={player.GlobalRank}&leaderboardContext={modes.ContextParameter}&country={Uri.EscapeDataString(player.Country ?? "")}&countryRank={player.CountryRank ?? 0}&friends={(friends ? "true" : "false")}");

    internal static MiniRankings Rankings(string json, bool authenticated)
    {
        var root = ScoreJson.Read(json);
        return new(Read("global"), Read("country"), authenticated && root["friends"] is JArray ? Read("friends") : null);

        MiniEntry[] Read(string group)
        {
            var rows = new List<MiniEntry>();
            if (root[group] is JArray list)
                foreach (var item in list)
                    if (item is JObject row && row.Value<int?>(group == "country" ? "countryRank" : "rank") is > 0 and int rank
                        && ScoreJson.FiniteNumber(row["pp"]) is double pp && row.Value<string>("name") is string name)
                        rows.Add(new(ScoreJson.Id(row["id"]), name, rank, pp));
            return rows.ToArray();
        }
    }

    // BL records the baseline at 00:00 UTC. Keep missing days empty, including today's missing baseline.
    internal static ProfileTrend Trend(string json, DateTimeOffset now)
    {
        var start = now.UtcDateTime.Date.AddDays(1 - Days);
        var pp = new double?[Days];
        var ranks = new double?[Days];
        foreach (var row in Rows(json, default))
        {
            if (Date(row["timestamp"]) is not { } day) continue;
            var i = (day.UtcDateTime.Date - start).Days;
            if (i < 0 || i >= Days) continue;
            pp[i] = ScoreJson.FiniteNumber(row["pp"]);
            if (row.Value<int?>("rank") is > 0 and int rank) ranks[i] = rank;
        }
        return new(start, pp, ranks);
    }

    internal static ProfileChart Chart(JToken board, RankingModes modes)
    {
        var song = board["song"] ?? throw new JsonException("Missing song.");
        if (board["difficulty"] is not JObject difficulty || board is not JObject leaderboard)
            throw new JsonException("Missing difficulty.");
        var map = MapContext.ProfileLevel(song.Value<string>("hash")!, difficulty.Value<string>("difficultyName")!,
            difficulty.Value<string>("modeName")!, modes, BeatLeaderProvider.ReadDifficulty(difficulty).Status);
        var metadata = RestRatingMetadataProvider.ReadBeatLeaderEntry(RatingMapKey.For(RatingProvider.BeatLeader, map),
            leaderboard, difficulty, includeRatings: true);
        var stars = BeatLeaderEffectiveRatings.Calculate(metadata, default)?.Stars;
        var cover = song.Value<string>("coverImage");
        if (!Uri.TryCreate(cover, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "cdn.beatsaver.com"
            || uri.UserInfo.Length != 0 || !uri.IsDefaultPort) cover = null;
        return new(ScoreJson.Id(board["id"]), map, song.Value<string>("name") ?? "Unknown map",
            song.Value<string>("author") ?? "", cover, metadata?.Ranking ?? MapRanking.Unknown, stars);
    }

    internal static ProfilePage Page(string json, string owner, RankingModes modes, ProfileList tab, int page)
    {
        var root = ScoreJson.Read(json);
        var meta = root["metadata"];
        if (meta?.Value<int?>("page") != page || meta.Value<int?>("itemsPerPage") != PageSize
            || meta.Value<int?>("total") is not int total || total < 0 || root["data"] is not JArray rows || rows.Count > PageSize)
            throw new JsonException("Invalid profile page.");
        var items = new List<ProfilePlay>();
        foreach (var row in rows)
        {
            if (ScoreJson.Id(row["playerId"]) != owner) throw new JsonException("Profile owner mismatch.");
            if (row["leaderboard"] is not JObject board) continue;
            ProfileChart chart;
            try { chart = Chart(board, modes); }
            catch (Exception error) when (error is ArgumentException or JsonException or FormatException or OverflowException)
            {
                // Unsupported or incomplete charts must not break navigation for all other scores on this page.
                continue;
            }
            if (row["leaderboardId"] is { Type: JTokenType.String } id && id.Value<string>() != chart.Id)
                throw new JsonException("Leaderboard mismatch.");
            items.Add(Play(row, chart, tab == ProfileList.Attempts ? Outcome(row["endType"]) : null, null));
        }
        return new(total, items.ToArray());
    }

    internal static ProfilePage History(string json, string owner, ProfileChart chart, CancellationToken token)
    {
        var items = new List<ProfilePlay>();
        foreach (var row in Rows(json, token))
        {
            if (ScoreJson.Id(row["playerId"]) != owner || ScoreJson.Id(row["leaderboardId"]) != chart.Id)
                throw new JsonException("Attempt identity mismatch.");
            var uri = BeatLeaderProvider.ReplayUri(row["replay"], out var linkError);
            var baseScore = row.Value<int?>("baseScore") ?? row.Value<int?>("score");
            ScoreOverview? replay = null;
            if (TrustedReplay(uri) && baseScore is >= 0 && AttemptScoreId(row["scoreId"], uri!) is { } scoreId)
            {
                replay = new(RatingProvider.BeatLeader, owner, null, null, row.Value<long?>("modifiedScore") ?? 0,
                    ScoreJson.FiniteNumber(row["accuracy"]) ?? 0, Positive(row["pp"]),
                    null, row.Value<string>("modifiers"),
                    ScoreJson.PlayDetails(row, RatingProvider.BeatLeader), scoreId, chart.Map, uri, null, null)
                { AttemptBaseScore = baseScore };
            }
            var play = Play(row, chart, Outcome(row["type"]), replay);
            if (play.Outcome == "Cleared" && replay == null && baseScore > 0 && play.Accuracy > 0
                && Date(row["timeset"]) != null && (linkError is "missing" or "empty" || TrustedReplay(uri)))
            {
                var knownId = row["scoreId"]?.Type is null or JTokenType.Null ? null : row["scoreId"]!.ToString();
                play = play with { MissingReplay = new(owner, baseScore.Value, knownId, ScoreJson.Text(row["modifiers"]), uri) };
            }
            items.Add(play);
        }
        items.Sort((a, b) => Nullable.Compare(b.Date, a.Date));
        return new(items.Count, items.ToArray());
    }

    private static string? AttemptScoreId(JToken? id, Uri uri)
    {
        if (id?.Type is JTokenType.Integer or JTokenType.String) return ScoreJson.Id(id);
        if (id?.Type is not (null or JTokenType.Null)) return null;

        // A superseded score can still have a direct archive URL. Its filename is not a current score ID.
        const string prefix = "https://api.beatleader.com/otherreplays/";
        const string suffix = ".bsor";
        var link = uri.OriginalString;
        return link.StartsWith(prefix, StringComparison.Ordinal) && link.EndsWith(suffix, StringComparison.Ordinal)
            && ReplayRules.TryScoreId(link.Substring(prefix.Length, link.Length - prefix.Length - suffix.Length), out _)
            ? string.Empty : null;
    }

    internal static bool TrustedReplay(Uri? uri) => uri is { IsDefaultPort: true,
        Host: "api.beatleader.com" or "cdn.replays.beatleader.com" or "replays.beatleader.com" };

    internal static SecondaryScore PersonalReplayScore(SecondaryQuery query, string leaderboardId, string json)
    {
        var root = ScoreJson.Read(json);
        if (ScoreJson.Id(root["leaderboardId"]) != leaderboardId || ScoreJson.Id(root["playerId"]) != query.PlayerId)
            throw new JsonException("Personal replay identity mismatch.");
        return RestSecondaryProvider.Parse(query, root);
    }

    internal static (ProfilePlay Play, ScoreOverview Replay)? MatchPersonalReplay(ProfilePage history, SecondaryScore score)
    {
        // Legacy scorestats.timeset is the finish time (score.timepost). The BSOR carries score.timeset.
        if (!TrustedReplay(score.BeatLeaderReplayUri) || !ReplayRules.TryScoreId(score.ScoreId, out _)
            || score.MatchFields.PublishedAt is not { } finish || ScoreDisplay.UnixSeconds(score.Timeset) is not { } start
            || start > finish || score.MatchFields.BaseScore is not (> 0 and <= int.MaxValue)) return null;
        ProfilePlay? match = null;
        foreach (var play in history.Plays)
        {
            if (play.Date != finish || play.Outcome != "Cleared") continue;
            if (match != null) return null;
            match = play;
        }
        if (match?.MissingReplay is not { } missing || !match.Chart.Map.Equals(score.Query.Map)
            || missing.Owner != score.Player.ProfileId || missing.Link != null && missing.Link != score.BeatLeaderReplayUri
            || missing.BaseScore != score.MatchFields.BaseScore || match.Accuracy is not double accuracy
            || Math.Abs(accuracy - score.Accuracy) > 0.000001
            || missing.ScoreId != null && missing.ScoreId != score.ScoreId
            || missing.Modifiers != null && missing.Modifiers != score.Modifiers) return null;
        return (match, new ScoreOverview(RatingProvider.BeatLeader, score.Player.ProfileId, null, null,
            score.Score, score.Accuracy, score.Points, score.Timeset, score.Modifiers, score.PlayDetails,
            score.ScoreId, match.Chart.Map, score.BeatLeaderReplayUri, null, null) { AttemptBaseScore = missing.BaseScore });
    }

    private static ProfilePlay Play(JToken row, ProfileChart chart, string? outcome, ScoreOverview? replay)
    {
        var accuracy = ScoreAnalytics.Number(row["accuracy"], 0, 1);
        var points = Positive(row["pp"]);
        var fc = row["fullCombo"]?.Type == JTokenType.Boolean && row.Value<bool>("fullCombo");
        var fcAccuracy = ScoreAnalytics.Number(row["fcAccuracy"], 0, 1);
        return new(chart, Date(row["timeset"]) ?? Date(row["timepost"]), accuracy, points, outcome,
            ScoreJson.FiniteNumber(row["time"]), replay, fc ? accuracy : fcAccuracy > 0 ? fcAccuracy : null,
            fc ? points : Positive(row["fcPp"]));
    }

    private static double? Positive(JToken? token) => ScoreJson.FiniteNumber(token) is > 0 and double value ? value : null;
    private static DateTimeOffset? Date(JToken? token) => ScoreDisplay.UnixSeconds(token?.ToString());
    private static string Outcome(JToken? token) => token?.ToString().ToLowerInvariant() switch
    {
        "1" or "clear" => "Cleared", "2" or "fail" => "Failed", "3" or "restart" => "Restart",
        "4" or "quit" => "Quit", "5" or "practice" => "Practice", _ => "Attempt"
    };

    // A map can have thousands of attempts. Never retain a DOM for the entire array.
    private static IEnumerable<JObject> Rows(string json, CancellationToken token)
    {
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 };
        if (!reader.Read() || reader.TokenType != JsonToken.StartArray) throw new JsonException("Expected a list.");
        while (reader.Read() && reader.TokenType != JsonToken.EndArray)
        {
            token.ThrowIfCancellationRequested();
            yield return JObject.Load(reader);
        }
        if (reader.TokenType != JsonToken.EndArray || reader.Read()) throw new JsonException("Invalid profile list.");
    }
}
