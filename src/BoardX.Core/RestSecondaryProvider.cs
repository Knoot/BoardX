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
    private readonly LeaderboardBlockCache? _blocks;
    private readonly PersonalNotFoundCache? _missing;
    internal Func<MapContext, ScoreSaberRealmContext>? ActiveScoreSaberRealm { get; init; }
    internal ScoreSaberRealmContext Realm(RatingProvider provider, MapContext map) => provider == RatingProvider.ScoreSaber
        ? ActiveScoreSaberRealm?.Invoke(map) ?? default : default;
    private ScoreSaberRealmContext Realm(SecondaryQuery query) => Realm(query.Provider, query.Map);
    public RestSecondaryProvider(LeaderboardHttpTransport transport, ScoreSaberRankingStatus? ssStatus = null,
        bool checkScoreSaberMetadata = true, LeaderboardBlockCache? blocks = null, PersonalNotFoundCache? missing = null)
    { _transport = transport; _ssStatus = ssStatus ?? new ScoreSaberRankingStatus(transport); _checkScoreSaberMetadata = checkScoreSaberMetadata;
      _blocks = blocks; _missing = missing; }

    internal SecondaryScore? FindInBlocks(SecondaryQuery query)
    {
        if (query.Provider == RatingProvider.AccSaberReloaded
            || _blocks?.FindPlayerWithOrigin(query, false, "enrichmentCandidate") is not { } match || !match.Row.Pp.HasValue) return null;
        var row = match.Row;
        var score = ConvertRow(query, row, match.Page.RetrievedAt);
        score.ScoreSaberContext = match.Page.ScoreSaberContext;
        _blocks.LinkScore(score, row);
        return score;
    }

    internal void ConfirmBlockScore(SecondaryScore score, string purpose) => _blocks?.ConfirmScore(score, purpose);

    internal bool UsesSharedBlocks => _blocks != null;
    internal bool HasConfirmedMiss(SecondaryQuery query) => _missing?.Contains(query, recordMiss: false, realm: Realm(query)) == true;

    internal async Task<SecondaryTopPage> LoadRelativeAsync(RatingMapMetadata metadata, string anchor, CancellationToken token)
    {
        var key = metadata.Key;
        var map = key.Map;
        var scores = new Dictionary<string, SecondaryScore>(StringComparer.Ordinal);
        if (key.Provider == RatingProvider.BeatLeader)
        {
            var url = "https://api.beatleader.com/v3/scores/" + map.Hash + "/" + Uri.EscapeDataString(map.Difficulty)
                + "/" + Uri.EscapeDataString(map.Mode) + "/" + map.Modes.BeatLeader + "/global/around?player=" + Uri.EscapeDataString(anchor) + "&page=1&count=100";
            var json = await _transport.GetAsync(key.Provider, url, token, kind: "aroundPlayer100", page: 1, pageSize: 100);
            var query = new LeaderboardQuery(key.Provider, map, 1, 100);
            var page = await Task.Run(() => _transport.Parse(key.Provider, "aroundPlayer100", () => BeatLeaderProvider.Parse(query, json),
                found => found.Rows.Count, 1, 100, json), token);
            if (page.Rows.Any(row => row.Player.ProfileId == anchor)) IndexRows(key, page.Rows, scores);
            return new SecondaryTopPage(scores, page.Total, page.Rows.Count);
        }
        if (key.Provider != RatingProvider.AccSaberReloaded || string.IsNullOrEmpty(metadata.RelativeLeaderboardId)
            || !long.TryParse(anchor, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            return new SecondaryTopPage(scores, null, 0);
        var address = "https://api.accsaber.com/v1/maps/difficulties/leaderboard/" + Uri.EscapeDataString(metadata.RelativeLeaderboardId!)
            + "/scores-around/" + Uri.EscapeDataString(anchor) + "?above=49&below=50";
        var payload = await _transport.GetAsync(key.Provider, address, token, kind: "aroundPlayer100", page: 1, pageSize: 100);
        return await Task.Run(() => _transport.Parse(key.Provider, "aroundPlayer100", () =>
        {
            var root = ScoreJson.Read(payload);
            if (root["scoresAbove"] is not JArray above || root["scoresBelow"] is not JArray below
                || above.Count + below.Count > 99) throw new JsonException("Unexpected AS relative window.");
            if (root["playerScore"] is not JObject center || ScoreJson.Id(center["userId"]) != anchor)
                return new SecondaryTopPage(scores, null, 0);
            foreach (var row in above.Concat(new[] { center }).Concat(below)) AddAccSaberRow(key, row, scores);
            return new SecondaryTopPage(scores, null, above.Count + below.Count + 1);
        }, found => found.Received, 1, 100, payload), token);
    }

    public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken cancellationToken) => LoadAsync(query, true, cancellationToken);
    internal Task<SecondaryScore?> LoadPersonalAsync(SecondaryQuery query, CancellationToken cancellationToken, Func<bool>? current = null) =>
        LoadAsync(query, false, cancellationToken, current);

    internal Task<SecondaryTopPage> LoadTopAsync(RatingMapMetadata metadata, CancellationToken token) =>
        LoadRankBlockAsync(metadata, 1, "secondaryTop100", token);

    internal async Task<SecondaryTopPage> LoadRankBlockAsync(RatingMapMetadata metadata, int blockNumber, string purpose, CancellationToken token)
    {
        var key = metadata.Key;
        var scores = new Dictionary<string, SecondaryScore>(StringComparer.Ordinal);
        if (key.Provider == RatingProvider.AccSaberReloaded)
        {
            if (metadata.LeaderboardId == null) return new SecondaryTopPage(scores, null, 0);
            var json = await _transport.GetAsync(key.Provider, "https://api.accsaber.com/v1/maps/difficulties/"
                + metadata.LeaderboardId + "/scores?page=" + (blockNumber - 1).ToString(CultureInfo.InvariantCulture) + "&size=100&sort=score,desc",
                token, kind: purpose, page: blockNumber, pageSize: 100).ConfigureAwait(false);
            return _transport.Parse(key.Provider, purpose, () => ParseAccSaberTop(key, json, scores, blockNumber), value => value.Received, blockNumber, 100, json);
        }
        ILeaderboardProvider provider = key.Provider == RatingProvider.BeatLeader
            ? new BeatLeaderProvider(_transport, blockPurpose: purpose)
            : new ScoreSaberProvider(_transport, loadMetadata: false, blockPurpose: purpose) { ActiveRealm = ActiveScoreSaberRealm };
        var queryForBlock = new LeaderboardQuery(key.Provider, key.Map, blockNumber, LeaderboardBlockCache.BlockSize);
        var shared = _blocks == null ? null : await _blocks.LoadAsync(queryForBlock, provider, token);
        var page = shared?.Page ?? await provider.LoadAsync(queryForBlock, token).ConfigureAwait(false);
        if (shared != null) _blocks!.RecordIndex(shared);
        IndexRows(key, page.Rows, scores, page.RetrievedAt, page.ScoreSaberContext);
        if (shared != null && shared.Page.DiagnosticBlock != 0)
            foreach (var row in page.Rows)
                if (scores.TryGetValue(row.Player.ProfileId, out var score) && score.ScoreId == row.ScoreId)
                    _blocks!.LinkScore(score, row, shared);
        return new SecondaryTopPage(scores, page.Total, page.Rows.Count);
    }

    private static void IndexRows(RatingMapKey key, IEnumerable<ScoreRow> rows, Dictionary<string, SecondaryScore> scores,
        DateTimeOffset? retrievedAt = null, ScoreSaberRealmContext realm = default)
    {
        foreach (var row in rows)
        {
            var player = row.Player.ProfileId;
            if (!row.Pp.HasValue || scores.ContainsKey(player)) continue;
            var query = new SecondaryQuery(key.Provider, key.Map, player);
            var score = ConvertRow(query, row, retrievedAt);
            score.ScoreSaberContext = realm;
            scores.Add(player, score);
        }
    }

    internal static SecondaryScore ConvertRow(SecondaryQuery query, ScoreRow row, DateTimeOffset? at = null, bool includeRank = true) =>
        new(query, row.Player, row.ScoreId, row.ModifiedScore, row.Accuracy, row.Pp, row.Timeset, row.Modifiers,
            rank: includeRank ? row.Rank : null, retrievedAt: at, hasScoreSaberReplay: row.HasScoreSaberReplay,
            playDetails: row.PlayDetails, profile: row.Profile, matchFields: row.MatchFields,
            beatLeaderReplayUri: row.BeatLeaderReplayUri, replayLinkError: row.ReplayLinkError);

    private static SecondaryTopPage ParseAccSaberTop(RatingMapKey key, string json, Dictionary<string, SecondaryScore> scores, int blockNumber)
    {
        var root = ScoreJson.Read(json);
        var data = root["content"] as JArray ?? throw new JsonException("Missing AS score page.");
        var total = root.Value<int?>("totalElements");
        if (root.Value<int?>("number") != blockNumber - 1 || root.Value<int?>("size") != 100 || data.Count > 100
            || !total.HasValue || total.Value < data.Count)
            throw new JsonException("Unexpected AS score pagination.");
        for (var index = 0; index < data.Count; ++index)
        {
            var row = data[index]!;
            AddAccSaberRow(key, row, scores, index);
        }
        return new SecondaryTopPage(scores, total, data.Count);
    }

    private static void AddAccSaberRow(RatingMapKey key, JToken row, Dictionary<string, SecondaryScore> scores, int sourceIndex = 0)
    {
        if (row.Value<bool?>("active") != true || row.Value<bool?>("partial") != false) return;
        var player = ScoreJson.Id(row["userId"]);
        var query = new SecondaryQuery(key.Provider, key.Map, player);
        var score = Parse(query, row as JObject ?? throw new JsonException("Invalid AS score row."));
        if (score.Points.HasValue && !scores.ContainsKey(player)) { score.DiagnosticIndex = sourceIndex; scores.Add(player, score); }
    }

    private async Task<SecondaryScore?> LoadAsync(SecondaryQuery query, bool requirePoints, CancellationToken cancellationToken,
        Func<bool>? current = null)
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
            cancellationToken.ThrowIfCancellationRequested();
            var realm = Realm(query);
            if (current?.Invoke() == false) throw new OperationCanceledException();
            if (_missing?.Contains(query, realm: realm) == true) return null;
            var kind = requirePoints ? "personalFallback" : "primaryPersonal";
            string json;
            try
            {
                json = await _transport.GetAsync(query.Provider, () => url, cancellationToken, kind,
                    canSend: () => current?.Invoke() != false && realm.IsCompatibleWith(Realm(query)));
            }
            catch (ProviderException ex) when (ex.StatusCode == 404)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (current?.Invoke() != false && realm == Realm(query)) _missing?.Store(query, realm);
                return null;
            }
            var score = await Task.Run(() => _transport.Parse(query.Provider, kind, () => Parse(query, json), _ => 1, response: json), cancellationToken);
            var confirmed = Realm(query);
            if (!realm.IsCompatibleWith(confirmed) || current?.Invoke() == false) throw new OperationCanceledException();
            score.ScoreSaberContext = realm == confirmed ? realm : new(null, realm.Revision);
            return _checkScoreSaberMetadata && query.Provider == RatingProvider.ScoreSaber && ranking != RankingStatus.Ranked
                ? score.WithPoints(null) : score;
        }
        catch (ProviderException ex) when (ex.StatusCode == 404) { return null; }
    }

    internal static string BuildUrl(SecondaryQuery query)
    {
        var id = Uri.EscapeDataString(query.PlayerId);
        var hash = query.Map.Hash;
        var difficulty = query.Map.Difficulty;
        var mode = Uri.EscapeDataString(query.Map.Mode);
        if (query.Provider == RatingProvider.BeatLeader)
            return "https://api.beatleader.com/score/" + id + "/" + hash + "/" + difficulty + "/" + mode + "?leaderboardContext=" + query.Map.Modes.ContextParameter;
        if (query.Provider == RatingProvider.ScoreSaber)
        {
            var value = ScoreSaberProvider.DifficultyValue(query.Map);
            return "https://scoresaber.com/api/v2/players/" + id + "/scores/hash/" + hash + "/SoloStandard/" + value.ToString(CultureInfo.InvariantCulture)
                + "?" + query.Map.Modes.RealmParameter;
        }
        // Validate the endpoint's Long argument, without rewriting the original ID or inferring its platform.
        if (!long.TryParse(query.PlayerId, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw new ProviderException("AccSaber Reloaded requires a numeric profile ID compatible with its Long endpoint.", unsupported: true);
        return "https://api.accsaber.com/v1/users/" + id + "/scores/by-hash/" + hash + "?difficulty=" + AsDifficulty(difficulty) + "&characteristic=" + mode;
    }

    internal static string AsDifficulty(string difficulty) => difficulty == "ExpertPlus" ? "EXPERT_PLUS" : difficulty.ToUpperInvariant();

    public static SecondaryScore Parse(SecondaryQuery query, string json) => Parse(query, ScoreJson.Read(json));

    internal static SecondaryScore Parse(SecondaryQuery query, JObject root)
    {
        if (query.Provider == RatingProvider.ScoreSaber)
            return ConvertRow(query, ScoreSaberProvider.ParseScore(root));
        var isAs = query.Provider == RatingProvider.AccSaberReloaded;
        if (isAs)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(root.Value<string>("songHash"), query.Map.Hash)
                || root.Value<string>("difficulty") != AsDifficulty(query.Map.Difficulty)
                || root.Value<string>("characteristic") != query.Map.Mode) throw new JsonException("AS returned a different map context.");
            if (root.Value<bool?>("active") != true || root.Value<bool?>("partial") != false)
                throw new ProviderException("AccSaber result is not a complete active score.", unsupported: true);
        }
        else if (root.Value<bool?>("banned") == true
            || query.Context == "general" && root.Value<bool?>("validForGeneral") == false
            || query.Context != "general" && (root["validContexts"]?.Type != JTokenType.Integer
                || (root.Value<long>("validContexts") & query.Map.Modes.ContextId) == 0))
            throw new ProviderException("BeatLeader result is not valid for the selected context.", unsupported: true);
        var playerId = ScoreJson.Id(root[isAs ? "userId" : "playerId"]);
        var player = root["player"] as JObject;
        if (!isAs && player?["id"] != null && ScoreJson.Id(player["id"]) != playerId) throw new JsonException("Conflicting BL player IDs.");
        var scoreId = ScoreJson.Id(root["id"]);
        if (isAs && !Guid.TryParse(scoreId, out _)) throw new JsonException("Invalid AS score UUID.");
        var score = root.Value<long?>(isAs ? "score" : "modifiedScore") ?? throw new JsonException("Missing score.");
        var accuracy = root.Value<double?>("accuracy") ?? throw new JsonException("Missing accuracy.");
        var points = root.Value<double?>(isAs ? "ap" : "pp");
        ScoreJson.Validate(1, score, accuracy, points);
        var modifiers = isAs ? ScoreJson.ModifierList(root["modifierIds"]) : ScoreJson.ReadString(root["modifiers"]);
        string? replayError = null;
        var replay = isAs ? null : BeatLeaderProvider.ReplayUri(root["replay"], out replayError);
        return new SecondaryScore(query, new PlayerIdentity(query.Provider.ToString(), playerId, isAs ? null : player?.Value<string>("platform")),
            scoreId, score, accuracy, points, ScoreJson.ReadString(root[isAs ? "timeSet" : "timeset"]), modifiers,
            OptionalId(root["blScoreId"]), OptionalId(root["ssScoreId"]), root.Value<int?>("rank"),
            playDetails: ScoreJson.PlayDetails(root, query.Provider),
            profile: isAs ? null : ScoreJson.Profile(player, RatingProvider.BeatLeader),
            matchFields: ScoreJson.MatchFields(root, query.Provider), beatLeaderReplayUri: replay, replayLinkError: replayError);
    }

    private static string? OptionalId(JToken? value) => value?.Type == JTokenType.Integer ? value.ToString(Formatting.None)
        : ScoreJson.ReadString(value) is { Length: > 0 } id ? id : null;
}

internal sealed record SecondaryTopPage(IReadOnlyDictionary<string, SecondaryScore> Scores, int? Total, int Received)
{
    internal long DiagnosticBlock, DiagnosticRequest, DiagnosticStarted;
    internal BoardRunMode DiagnosticMode;
    internal long? DiagnosticBytes;
    internal double? DiagnosticHttpMs, DiagnosticParseMs;
    internal HashSet<int>? DiagnosticUsed;
}
