using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

public interface ISecondaryScoreProvider
{
    Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken cancellationToken);
}

public sealed class RestSecondaryProvider : ISecondaryScoreProvider
{
    private readonly LeaderboardHttpTransport _transport;
    private readonly ScoreSaberRankingStatus _ssStatus;
    private readonly bool _checkScoreSaberMetadata;
    public RestSecondaryProvider(LeaderboardHttpTransport transport, ScoreSaberRankingStatus? ssStatus = null,
        bool checkScoreSaberMetadata = true)
    { _transport = transport; _ssStatus = ssStatus ?? new ScoreSaberRankingStatus(transport); _checkScoreSaberMetadata = checkScoreSaberMetadata; }

    public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken cancellationToken) => LoadAsync(query, true, cancellationToken);
    internal Task<SecondaryScore?> LoadPersonalAsync(SecondaryQuery query, CancellationToken cancellationToken) => LoadAsync(query, false, cancellationToken);

    internal async Task<SecondaryTopPage> LoadTopAsync(RatingMapMetadata metadata, CancellationToken token)
    {
        var key = metadata.Key;
        var scores = new Dictionary<string, SecondaryScore>(StringComparer.Ordinal);
        if (key.Provider == RatingProvider.AccSaberReloaded)
        {
            if (metadata.LeaderboardId == null) return new SecondaryTopPage(scores, null, 0);
            var json = await _transport.GetAsync(key.Provider, "https://api.accsaber.com/v1/maps/difficulties/"
                + metadata.LeaderboardId + "/scores?page=0&size=100&sort=score,desc", token, kind: "top100", page: 1, pageSize: 100).ConfigureAwait(false);
            return _transport.Parse(key.Provider, "top100", () => ParseAccSaberTop(key, json, scores), value => value.Received, 1, 100);
        }
        ILeaderboardProvider provider = key.Provider == RatingProvider.BeatLeader
            ? new BeatLeaderProvider(_transport) : new ScoreSaberProvider(_transport, loadMetadata: false);
        var page = await provider.LoadAsync(new LeaderboardQuery(key.Provider, key.Map, 1, 100), token).ConfigureAwait(false);
        foreach (var row in page.Rows)
        {
            var player = row.Player.ProfileId;
            if (!row.Pp.HasValue || scores.ContainsKey(player)) continue;
            var query = new SecondaryQuery(key.Provider, key.Map, player);
            scores.Add(player, new SecondaryScore(query, row.Player, row.ScoreId, row.ModifiedScore, row.Accuracy, row.Pp,
                row.Timeset, row.Modifiers, rank: row.Rank));
        }
        return new SecondaryTopPage(scores, page.Total, page.Rows.Count);
    }

    private static SecondaryTopPage ParseAccSaberTop(RatingMapKey key, string json, Dictionary<string, SecondaryScore> scores)
    {
        var root = ScoreJson.Read(json);
        var data = root["content"] as JArray ?? throw new JsonException("Missing AS score page.");
        var total = root.Value<int?>("totalElements");
        if (root.Value<int?>("number") != 0 || root.Value<int?>("size") != 100 || data.Count > 100
            || !total.HasValue || total.Value < data.Count)
            throw new JsonException("Unexpected AS score pagination.");
        foreach (var row in data)
        {
            if (row.Value<bool?>("active") != true || row.Value<bool?>("partial") != false) continue;
            var player = ScoreJson.Id(row["userId"]);
            var query = new SecondaryQuery(key.Provider, key.Map, player);
            var score = Parse(query, row.ToString(Formatting.None));
            if (score.Points.HasValue && !scores.ContainsKey(player)) scores.Add(player, score);
        }
        return new SecondaryTopPage(scores, total, data.Count);
    }

    private async Task<SecondaryScore?> LoadAsync(SecondaryQuery query, bool requirePoints, CancellationToken cancellationToken)
    {
        var url = BuildUrl(query);
        var ranking = RankingStatus.Unknown;
        try
        {
            if (_checkScoreSaberMetadata && query.Provider == RatingProvider.ScoreSaber)
            {
                try { ranking = await _ssStatus.LoadAsync(query.Map, cancellationToken).ConfigureAwait(false); }
                catch (Exception error) when (!requirePoints && (error is ProviderException || error is System.Net.Http.HttpRequestException || error is JsonException)) { }
                if (requirePoints && ranking == RankingStatus.Unranked) throw new ProviderException("ScoreSaber: unranked map; PP is not applicable.", unsupported: true, unranked: true);
                if (requirePoints && ranking != RankingStatus.Ranked) throw new ProviderException("ScoreSaber ranking status is unknown; PP is unavailable.");
            }
            var kind = requirePoints ? "personalFallback" : "primaryPersonal";
            var json = await _transport.GetAsync(query.Provider, url, cancellationToken, kind: kind).ConfigureAwait(false);
            var score = await Task.Run(() => _transport.Parse(query.Provider, kind, () => Parse(query, json), _ => 1), cancellationToken).ConfigureAwait(false);
            return _checkScoreSaberMetadata && query.Provider == RatingProvider.ScoreSaber && ranking != RankingStatus.Ranked
                ? score.WithPoints(null) : score;
        }
        catch (ProviderException ex) when (ex.StatusCode == 404) { return null; }
    }

    private static string BuildUrl(SecondaryQuery query)
    {
        var id = Uri.EscapeDataString(query.PlayerId);
        var hash = query.Map.Hash;
        var difficulty = query.Map.Difficulty;
        var mode = Uri.EscapeDataString(query.Map.Mode);
        if (query.Provider == RatingProvider.BeatLeader)
            return "https://api.beatleader.com/score/" + id + "/" + hash + "/" + difficulty + "/" + mode + "?leaderboardContext=General";
        if (query.Provider == RatingProvider.ScoreSaber)
        {
            var value = ScoreSaberProvider.DifficultyValue(query.Map);
            return "https://scoresaber.com/api/v2/players/" + id + "/scores/hash/" + hash + "/SoloStandard/" + value.ToString(CultureInfo.InvariantCulture);
        }
        // Validate the endpoint's Long argument, without rewriting the original ID or inferring its platform.
        if (!long.TryParse(query.PlayerId, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw new ProviderException("AccSaber Reloaded requires a numeric profile ID compatible with its Long endpoint.", unsupported: true);
        return "https://api.accsaber.com/v1/users/" + id + "/scores/by-hash/" + hash + "?difficulty=" + AsDifficulty(difficulty) + "&characteristic=" + mode;
    }

    internal static string AsDifficulty(string difficulty) => difficulty == "ExpertPlus" ? "EXPERT_PLUS" : difficulty.ToUpperInvariant();

    public static SecondaryScore Parse(SecondaryQuery query, string json)
    {
        var root = ScoreJson.Read(json);
        if (query.Provider == RatingProvider.ScoreSaber)
        {
            var row = ScoreSaberProvider.ParseScore(root);
            return new SecondaryScore(query, row.Player, row.ScoreId, row.ModifiedScore, row.Accuracy, row.Pp, row.Timeset,
                row.Modifiers, rank: row.Rank, hasScoreSaberReplay: row.HasScoreSaberReplay, playDetails: row.PlayDetails);
        }
        var isAs = query.Provider == RatingProvider.AccSaberReloaded;
        if (isAs)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(root.Value<string>("songHash"), query.Map.Hash)
                || root.Value<string>("difficulty") != AsDifficulty(query.Map.Difficulty)
                || root.Value<string>("characteristic") != query.Map.Mode) throw new JsonException("AS returned a different map context.");
            if (root.Value<bool?>("active") != true || root.Value<bool?>("partial") != false)
                throw new ProviderException("AccSaber result is not a complete active score.", unsupported: true);
        }
        else if (root.Value<bool?>("validForGeneral") == false || root.Value<bool?>("banned") == true)
            throw new ProviderException("BeatLeader result is not valid for General context.", unsupported: true);
        var playerId = ScoreJson.Id(root[isAs ? "userId" : "playerId"]);
        var player = root["player"] as JObject;
        if (!isAs && player?["id"] != null && ScoreJson.Id(player["id"]) != playerId) throw new JsonException("Conflicting BL player IDs.");
        var scoreId = ScoreJson.Id(root["id"]);
        if (isAs && !Guid.TryParse(scoreId, out _)) throw new JsonException("Invalid AS score UUID.");
        var score = root.Value<long?>(isAs ? "score" : "modifiedScore") ?? throw new JsonException("Missing score.");
        var accuracy = root.Value<double?>("accuracy") ?? throw new JsonException("Missing accuracy.");
        var points = root.Value<double?>(isAs ? "ap" : "pp");
        ScoreJson.Validate(1, score, accuracy, points);
        string? modifiers;
        if (isAs)
        {
            var ids = root["modifierIds"] as JArray;
            if (ids != null && ids.Any(id => id.Type != JTokenType.String)) throw new JsonException("Invalid AS modifier IDs.");
            modifiers = ids == null ? null : string.Join(",", ids.Values<string>());
        }
        else modifiers = root.Value<string>("modifiers");
        return new SecondaryScore(query, new PlayerIdentity(query.Provider.ToString(), playerId, isAs ? null : player?.Value<string>("platform")),
            scoreId, score, accuracy, points, root.Value<string>(isAs ? "timeSet" : "timeset"), modifiers,
            OptionalId(root["blScoreId"]), OptionalId(root["ssScoreId"]), root.Value<int?>("rank"),
            playDetails: isAs ? default : ScoreJson.PlayDetails(root, RatingProvider.BeatLeader));
    }

    private static string? OptionalId(JToken? value) => value == null || value.Type == JTokenType.Null ? null : ScoreJson.Id(value);
}

internal sealed record SecondaryTopPage(IReadOnlyDictionary<string, SecondaryScore> Scores, int? Total, int Received);
