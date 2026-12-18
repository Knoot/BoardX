using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

public sealed class ScoreSaberProvider : ILeaderboardProvider
{
    private readonly LeaderboardHttpTransport _transport;
    private readonly string _blockPurpose;
    private readonly ScoreSaberRankingStatus _status;
    private readonly bool _loadMetadata;
    public ScoreSaberProvider(LeaderboardHttpTransport transport, ScoreSaberRankingStatus? status = null, bool loadMetadata = true, string blockPurpose = "primaryBlock")
    { _transport = transport; _status = status ?? new ScoreSaberRankingStatus(transport); _loadMetadata = loadMetadata; _blockPurpose = blockPurpose; }
    internal void ClearMetadata(MapContext map) => _status.ClearCache(map);

    public async Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken)
    {
        if (query.Provider != RatingProvider.ScoreSaber) throw new ArgumentException("Expected a ScoreSaber query.", nameof(query));
        if (query.Selection == LeaderboardScope.Following)
            throw new ProviderException("ScoreSaber Friends requires a resolved Steam selection.", unsupported: true);
        if (query.Selection == LeaderboardScope.Country && query.Country == null)
            throw new ProviderException("ScoreSaber: local profile country unavailable.", unsupported: true);
        var difficulty = DifficultyValue(query.Map);
        var url = "https://scoresaber.com/api/v2/leaderboards/hash/" + query.Map.Hash + "/SoloStandard/"
            + difficulty.ToString(CultureInfo.InvariantCulture) + "/scores?page=" + query.PageNumber.ToString(CultureInfo.InvariantCulture)
            + "&limit=" + query.PageSize.ToString(CultureInfo.InvariantCulture) + "&sort=score&sortDirection=desc";
        if (query.Selection == LeaderboardScope.Country) url += "&scope=" + Uri.EscapeDataString(query.Country!);
        try
        {
            var kind = query.PageSize == 100 ? _blockPurpose : "primary";
            var json = await _transport.GetAsync(query.Provider, url, cancellationToken, kind: kind, page: query.PageNumber, pageSize: query.PageSize).ConfigureAwait(false);
            var page = await Task.Run(() => _transport.Parse(query.Provider, kind, () => Parse(query, json), value => value.Rows.Count, query.PageNumber, query.PageSize, json), cancellationToken).ConfigureAwait(false);
            if (!_loadMetadata) return page;
            ScoreSaberMapMetadata? metadata;
            try { metadata = await _status.LoadMetadataAsync(query.Map, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is ProviderException || ex is System.Net.Http.HttpRequestException || ex is JsonException)
            { metadata = null; }
            var status = metadata?.Ranking ?? RankingStatus.Unknown;
            var rows = new List<ScoreRow>(page.Rows.Count);
            foreach (var row in page.Rows)
                rows.Add(new ScoreRow(row.Player, row.ScoreId, row.Name, row.Rank, row.ModifiedScore, row.Accuracy,
                    status == RankingStatus.Ranked ? row.Pp : null, row.Timeset, row.Modifiers,
                    hasScoreSaberReplay: row.HasScoreSaberReplay, playDetails: row.PlayDetails, profile: row.Profile, matchFields: row.MatchFields));
            return new LeaderboardPage(query, rows, page.Total, page.RetrievedAt, status, metadata) { DiagnosticRequest = page.DiagnosticRequest,
                DiagnosticBytes = page.DiagnosticBytes, DiagnosticHttpMs = page.DiagnosticHttpMs, DiagnosticParseMs = page.DiagnosticParseMs };
        }
        catch (ProviderException ex) when (ex.StatusCode == 404)
        { throw new ProviderException("No ScoreSaber leaderboard available for this map/difficulty.", 404, unsupported: true); }
    }

    internal static int DifficultyValue(MapContext map)
    {
        // SoloStandard is verified against the live API. Never alias Lawless/custom modes to it.
        if (map.Mode != "Standard") throw new ProviderException("ScoreSaber: this characteristic is not supported by BoardX yet.", unsupported: true);
        return map.Difficulty switch { "Easy" => 1, "Normal" => 3, "Hard" => 5, "Expert" => 7, "ExpertPlus" => 9,
            _ => throw new ProviderException("ScoreSaber: unsupported difficulty.", unsupported: true) };
    }

    public static LeaderboardPage Parse(LeaderboardQuery query, string json)
    {
        if (query.Provider != RatingProvider.ScoreSaber) throw new ArgumentException("Expected a ScoreSaber query.", nameof(query));
        var root = ScoreJson.Read(json);
        var data = root["data"] as JArray ?? throw new JsonException("Missing data array.");
        var metadata = root["metadata"] as JObject ?? throw new JsonException("Missing metadata.");
        if (metadata.Value<int?>("page") != query.PageNumber || metadata.Value<int?>("itemsPerPage") != query.PageSize || data.Count > query.PageSize)
            throw new JsonException("Unexpected pagination.");
        var total = metadata.Value<int?>("totalItems") ?? throw new JsonException("Missing totalItems.");
        var totalPages = total == 0 ? 0 : (total - 1) / query.PageSize + 1;
        if (total < data.Count || metadata.Value<int?>("totalPages") != totalPages) throw new JsonException("Invalid pagination totals.");
        var rows = new List<ScoreRow>(data.Count);
        foreach (var token in data)
        {
        {
            if (query.Selection == LeaderboardScope.Country
                && !StringComparer.OrdinalIgnoreCase.Equals(token["player"]?.Value<string>("country"), query.Country))
                throw new JsonException("ScoreSaber returned scores from a different country.");
            var scopedRank = query.Selection == LeaderboardScope.Country
                ? (int?)checked((query.PageNumber - 1) * query.PageSize + rows.Count + 1) : null;
            rows.Add(ParseScore(token, scopedRank));
        }
        }
        return new LeaderboardPage(query, rows, total, DateTimeOffset.UtcNow);
    }
    internal static ScoreRow ParseScore(JToken token, int? scopedRank = null)
    {
        var player = token["player"] as JObject ?? throw new JsonException("Missing player.");
        var accuracy = token.Value<double?>("accuracy") ?? throw new JsonException("Missing accuracy.");
        var rank = token.Value<int?>("rank") ?? throw new JsonException("Missing rank.");
        var score = token.Value<long?>("modifiedScore") ?? throw new JsonException("Missing score.");
        var pp = token.Value<double?>("pp");
        ScoreJson.Validate(rank, score, accuracy, pp);
        return new ScoreRow(new PlayerIdentity("ScoreSaber", ScoreJson.Id(player["id"])), ScoreJson.Id(token["id"]),
            ScoreJson.ReadString(player["name"]) ?? "?", scopedRank ?? rank, score, accuracy, pp, ScoreJson.ReadString(token["createdAt"]),
            ScoreJson.ModifierList(token["mods"]),
            hasScoreSaberReplay: token["hasReplay"]?.Type == JTokenType.Boolean ? token.Value<bool>("hasReplay") : null,
            playDetails: ScoreJson.PlayDetails(token, RatingProvider.ScoreSaber), profile: ScoreJson.Profile(player, RatingProvider.ScoreSaber), matchFields: ScoreJson.MatchFields(token, RatingProvider.ScoreSaber));
    }

}

public sealed class PrimaryLeaderboardProvider : ILeaderboardProvider
{
    private readonly BeatLeaderProvider _beatLeader;
    private readonly ScoreSaberProvider _scoreSaber;
    public PrimaryLeaderboardProvider(LeaderboardHttpTransport transport, ScoreSaberRankingStatus? status = null, bool loadMetadata = true)
    { _beatLeader = new BeatLeaderProvider(transport, loadStars: loadMetadata); _scoreSaber = new ScoreSaberProvider(transport, status, loadMetadata); }
    internal void ClearBeatLeaderMetadata(MapContext map) => _beatLeader.ClearMetadata(map);
    internal void ClearScoreSaberMetadata(MapContext map) => _scoreSaber.ClearMetadata(map);
    internal Task<LeaderboardPage> LoadBeatLeaderAsync(LeaderboardQuery query, CancellationToken token,
        IProgress<LeaderboardPage> scoresReady) => _beatLeader.LoadAsync(query, token, scoresReady);
    public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken) =>
        query.Provider == RatingProvider.BeatLeader ? _beatLeader.LoadAsync(query, cancellationToken) : _scoreSaber.LoadAsync(query, cancellationToken);
}



