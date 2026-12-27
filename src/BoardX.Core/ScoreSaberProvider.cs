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
    internal const int RealmId = 2;
    internal const string RealmContext = "realm-2";
    internal static readonly string RealmParameter = "realmId=" + RealmId.ToString(CultureInfo.InvariantCulture);

    internal static string MetadataUrl(MapContext map) =>
        FormattableString.Invariant($"https://scoresaber.com/api/v2/leaderboards/hash/{map.Hash}/SoloStandard/{DifficultyValue(map)}?{RealmParameter}");

    private readonly LeaderboardHttpTransport _transport;
    private readonly string _blockPurpose;
    private readonly ScoreSaberRankingStatus _status;
    private readonly bool _loadMetadata;
    internal Func<MapContext, ScoreSaberRealmContext>? ActiveRealm { get; init; }
    internal Func<ScoreSaberReadQuery, CancellationToken, Task<LeaderboardPage?>>? CombinedScores { get; init; }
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
        var path = ScoresPath(query);
        ScoreSaberRealmContext Realm() => ActiveRealm?.Invoke(query.Map) ?? default;
        try
        {
            var kind = query.PageSize == 100 ? _blockPurpose : "primary";
            LeaderboardPage? page = null;
            if (CombinedScores != null)
            {
                if (ScoreSaberReadQuery.ForCombined(query, Realm().Realm) is { } route)
                    page = await CombinedScores(route, cancellationToken);
                else _transport.RecordEmbedded(query, "combinedContextUnavailable");
            }
            if (page == null)
            {
                ScoreSaberRealmContext realm = default;
                var json = await _transport.GetAsync(query.Provider, () =>
                {
                    realm = Realm();
                    return "https://scoresaber.com" + path;
                }, cancellationToken, kind, query.PageNumber, query.PageSize);
                page = await Task.Run(() => _transport.Parse(query.Provider, kind, () => Parse(query, json),
                    value => value.Rows.Count, query.PageNumber, query.PageSize, json), cancellationToken);
                page.ScoreSaberContext = realm;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!page.ScoreSaberContext.IsCompatibleWith(Realm()))
                throw new ProviderException("ScoreSaber realm changed during the score request. Reopen the leaderboard.");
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
                DiagnosticBytes = page.DiagnosticBytes, DiagnosticHttpMs = page.DiagnosticHttpMs, DiagnosticParseMs = page.DiagnosticParseMs,
                ScoreSaberContext = page.ScoreSaberContext, AuthenticatedScores = page.AuthenticatedScores, EmbeddedPersonal = page.EmbeddedPersonal };
        }
        catch (ProviderException ex) when (ex.StatusCode == 404)
        { throw new ProviderException("No ScoreSaber leaderboard available for this map/difficulty.", 404, unsupported: true); }
    }

    internal static string ScoresPath(LeaderboardQuery query) =>
        ScoresPath(query.Map, query.PageNumber, query.PageSize, query.Country);

    internal static string ScoresPath(MapContext map, int page, int limit, string? country = null)
    {
        var path = FormattableString.Invariant($"/api/v2/leaderboards/hash/{map.Hash}/SoloStandard/{DifficultyValue(map)}/scores?page={page}&limit={limit}&sort=score&sortDirection=desc");
        if (country != null) path += "&scope=" + Uri.EscapeDataString(country);
        return path + "&" + RealmParameter;
    }

    internal static int DifficultyValue(MapContext map)
    {
        // SoloStandard is verified against the live API. Never alias Lawless/custom modes to it.
        if (map.Mode != "Standard") throw new ProviderException("ScoreSaber: this characteristic is not supported by BoardX yet.", unsupported: true);
        return map.Difficulty switch { "Easy" => 1, "Normal" => 3, "Hard" => 5, "Expert" => 7, "ExpertPlus" => 9,
            _ => throw new ProviderException("ScoreSaber: unsupported difficulty.", unsupported: true) };
    }

    public static LeaderboardPage Parse(LeaderboardQuery query, string json) => Parse(query, ScoreJson.Read(json));

    internal static LeaderboardPage Parse(LeaderboardQuery query, JObject root)
    {
        if (query.Provider != RatingProvider.ScoreSaber) throw new ArgumentException("Expected a ScoreSaber query.", nameof(query));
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
            if (query.Selection == LeaderboardScope.Country
                && !StringComparer.OrdinalIgnoreCase.Equals(token["player"]?.Value<string>("country"), query.Country))
                throw new JsonException("ScoreSaber returned scores from a different country.");
            var scopedRank = query.Selection == LeaderboardScope.Country
                ? (int?)checked((query.PageNumber - 1) * query.PageSize + rows.Count + 1) : null;
            rows.Add(ParseScore(token, scopedRank));
        }
        return new LeaderboardPage(query, rows, total, DateTimeOffset.UtcNow);
    }

    internal static (ScoreRow? Score, string Outcome) ParseViewer(LeaderboardPage page, JToken? viewer, string owner)
    {
        if (viewer == null || viewer.Type == JTokenType.Null) return (null, "candidateAbsent");
        if (viewer is not JObject score || score["player"] is not JObject player)
            return (null, "candidateInvalid");
        try
        {
            if (ScoreJson.Id(player["id"]) != owner) return (null, "ownerMismatch");
            var row = ParseScore(score);
            if (page.Query.Selection == LeaderboardScope.Country && row.Profile?.Country != page.Query.Country)
                return (null, "candidateScopeMismatch");
            if (!ScoreSaberFriendsSnapshot.IsId(row.ScoreId) || row.ModifiedScore <= 0
                || score["rank"]?.Type != JTokenType.Integer || score["modifiedScore"]?.Type != JTokenType.Integer
                || ScoreJson.FiniteNumber(score["accuracy"]) == null || ScoreJson.FiniteNumber(score["pp"]) == null
                || row.MatchFields is not { BaseScore: > 0, PublishedAt: not null, MaxCombo: not null }
                || row.Modifiers == null || row.HasScoreSaberReplay == null
                || row.PlayDetails is not { FullCombo: not null, BadCuts: not null, MissedNotes: not null }
                || row.Profile is not { Name: not null, AvatarUrl: not null, Country: not null }
                || score["device"] is not { Type: JTokenType.Object or JTokenType.Null }
                || score["legacyHmdId"] is not { Type: JTokenType.Integer or JTokenType.Null }
                || page.Rows.Any(other => other.Player.ProfileId == owner
                    && (other.ScoreId != row.ScoreId || other.ModifiedScore != row.ModifiedScore
                        || page.Query.Selection == LeaderboardScope.Global && other.Rank != row.Rank)))
                return (null, "candidateIncomplete");
            return (row, "candidateReady");
        }
        catch (Exception error) when (error is JsonException or FormatException or OverflowException or ArgumentException
            or InvalidOperationException or InvalidCastException)
        {
            return (null, "candidateInvalid");
        }
    }
    internal static ScoreRow ParseScore(JToken token, int? scopedRank = null, bool includePp = true)
    {
        var player = token["player"] as JObject ?? throw new JsonException("Missing player.");
        var accuracy = token.Value<double?>("accuracy") ?? throw new JsonException("Missing accuracy.");
        var rank = token.Value<int?>("rank") ?? throw new JsonException("Missing rank.");
        var score = token.Value<long?>("modifiedScore") ?? throw new JsonException("Missing score.");
        var pp = includePp ? token.Value<double?>("pp") : null;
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
        : this(new BeatLeaderProvider(transport, loadStars: loadMetadata), new ScoreSaberProvider(transport, status, loadMetadata)) { }

    internal PrimaryLeaderboardProvider(BeatLeaderProvider beatLeader, ScoreSaberProvider scoreSaber)
    { _beatLeader = beatLeader; _scoreSaber = scoreSaber; }
    internal void ClearBeatLeaderMetadata(MapContext map) => _beatLeader.ClearMetadata(map);
    internal void ClearScoreSaberMetadata(MapContext map) => _scoreSaber.ClearMetadata(map);
    internal Task<LeaderboardPage> LoadBeatLeaderAsync(LeaderboardQuery query, CancellationToken token,
        IProgress<LeaderboardPage> scoresReady) => _beatLeader.LoadAsync(query, token, scoresReady);
    public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken) =>
        query.Provider == RatingProvider.BeatLeader ? _beatLeader.LoadAsync(query, cancellationToken) : _scoreSaber.LoadAsync(query, cancellationToken);
}



