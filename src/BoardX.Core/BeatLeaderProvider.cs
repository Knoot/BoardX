using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

public interface ILeaderboardProvider
{
    Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken);
}

public sealed class ProviderException : Exception
{
    public int? StatusCode { get; }
    public TimeSpan? RetryAfter { get; }
    public bool Unsupported { get; }
    public bool Unranked { get; }
    public ProviderException(string message, int? statusCode = null, TimeSpan? retryAfter = null, bool unsupported = false, bool unranked = false) : base(message)
    { StatusCode = statusCode; RetryAfter = retryAfter; Unsupported = unsupported; Unranked = unranked; }
}

public sealed class BeatLeaderProvider : ILeaderboardProvider
{
    private readonly LeaderboardHttpTransport _transport;
    private readonly string _blockPurpose;
    private readonly bool _loadStars;
    private readonly Dictionary<MapContext, (double? Stars, int? Status, DateTimeOffset RetrievedAt)> _stars = new();
    private int _metadataGeneration;
    internal Func<string?>? CurrentOwner { get; init; }
    internal Func<string, bool>? BotsHidden { get; init; }

    internal void ClearMetadata(MapContext map)
    {
        lock (_stars)
        {
            ++_metadataGeneration;
            _stars.Remove(map);
        }
    }
    public BeatLeaderProvider(LeaderboardHttpTransport transport, bool loadStars = false, string blockPurpose = "primaryBlock")
    { _transport = transport; _loadStars = loadStars; _blockPurpose = blockPurpose; }
    public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken) =>
        LoadAsync(query, cancellationToken, null);

    internal async Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken,
        IProgress<LeaderboardPage>? scoresReady)
    {
        if (query.Provider != RatingProvider.BeatLeader) throw new ArgumentException("Expected a BeatLeader query.", nameof(query));
        if (query.Selection != LeaderboardScope.Global && (query.PlayerId == null ||
            query.Selection == LeaderboardScope.Country && query.Country == null))
            throw new ProviderException("BeatLeader: country or local profile unavailable.", unsupported: true);
        var scope = query.Selection == LeaderboardScope.Following ? "friends" : query.Scope;
        var owner = CurrentOwner?.Invoke();
        // For Global, a nonempty player can change the bot filter. Only opt in with the same filter as player="".
        var player = query.PlayerId ?? (query.Selection == LeaderboardScope.Global && owner != null
            && BotsHidden?.Invoke(owner) == true ? owner : null);
        var url = "https://api.beatleader.com/v3/scores/" + query.Map.Hash + "/" + Uri.EscapeDataString(query.Map.Difficulty)
            + "/" + Uri.EscapeDataString(query.Map.Mode) + "/general/" + scope + "/page?player="
            + Uri.EscapeDataString(player ?? "") + "&page="
            + query.PageNumber.ToString(CultureInfo.InvariantCulture) + "&count=" + query.PageSize.ToString(CultureInfo.InvariantCulture);
        var kind = query.PageSize == 100 ? _blockPurpose : "primary";
        var json = await _transport.GetAsync(query.Provider, url, cancellationToken, kind: kind, page: query.PageNumber, pageSize: query.PageSize).ConfigureAwait(false);
        var candidateOwner = owner == player ? owner : null;
        var page = await Task.Run(() => _transport.Parse(query.Provider, kind, () => Parse(query, json, candidateOwner),
            value => value.Rows.Count, query.PageNumber, query.PageSize, json), cancellationToken).ConfigureAwait(false);
        if (!_loadStars) return page;
        cancellationToken.ThrowIfCancellationRequested();
        var map = query.Map;
        int generation;
        lock (_stars)
        {
            if (_stars.TryGetValue(map, out var cached) && DateTimeOffset.UtcNow - cached.RetrievedAt < TimeSpan.FromMinutes(2))
                return WithMetadata(page, cached.Stars, cached.Status);
            generation = _metadataGeneration;
        }
        scoresReady?.Report(page);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var metadataJson = await _transport.GetAsync(query.Provider, "https://api.beatleader.com/leaderboard/"
                + map.Hash + "/" + Uri.EscapeDataString(map.Difficulty) + "/" + Uri.EscapeDataString(map.Mode), budget.Token).ConfigureAwait(false);
            var (stars, status) = ParseMetadata(map, metadataJson);
            if (!stars.HasValue && !status.HasValue) return page;
            lock (_stars)
            {
                budget.Token.ThrowIfCancellationRequested();
                if (generation == _metadataGeneration)
                {
                    if (_stars.Count >= 32 && !_stars.ContainsKey(map))
                    {
                        MapContext? oldest = null;
                        foreach (var entry in _stars)
                            if (oldest == null || entry.Value.RetrievedAt < _stars[oldest].RetrievedAt) oldest = entry.Key;
                        if (oldest != null) _stars.Remove(oldest);
                    }
                    _stars[map] = (stars, status, DateTimeOffset.UtcNow);
                }
            }
            return WithMetadata(page, stars, status);
        }
        catch (Exception error) when (error is ProviderException || error is System.Net.Http.HttpRequestException
            || error is JsonException || error is OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return page;
        }
    }

    private static LeaderboardPage WithMetadata(LeaderboardPage page, double? stars, int? status) =>
        new LeaderboardPage(page.Query, new List<ScoreRow>(page.Rows), page.Total, page.RetrievedAt, beatLeaderStars: stars, beatLeaderStatus: status) { DiagnosticRequest = page.DiagnosticRequest,
            DiagnosticBytes = page.DiagnosticBytes, DiagnosticHttpMs = page.DiagnosticHttpMs, DiagnosticParseMs = page.DiagnosticParseMs,
            EmbeddedPersonal = page.EmbeddedPersonal };

    public static (double? Stars, int? Status) ParseMetadata(MapContext map, string json)
    {
        var difficulty = FindDifficulty(map, ScoreJson.Read(json));
        if (difficulty == null) return default;
        var (stars, status) = ReadDifficulty(difficulty);
        return (stars > 0 ? stars : null, status);
    }

    internal static JObject? FindDifficulty(MapContext map, JObject root)
    {
        var difficulty = root["difficulty"] as JObject;
        var song = root["song"] as JObject;
        if (!StringComparer.OrdinalIgnoreCase.Equals(song?.Value<string>("hash"), map.Hash)
            || difficulty?.Value<string>("difficultyName") != map.Difficulty
            || difficulty?.Value<string>("modeName") != map.Mode) return null;
        return difficulty;
    }

    internal static (double? Stars, int? Status) ReadDifficulty(JObject difficulty)
    {

        var statusToken = difficulty["status"];
        int? status = statusToken?.Type == JTokenType.Integer
            && int.TryParse(statusToken.ToString(Formatting.None), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var code) ? code : null;

        return (ScoreJson.FiniteNumber(difficulty["stars"]), status);
    }
    public static LeaderboardPage Parse(LeaderboardQuery query, string json) => Parse(query, json, null, out _);

    private LeaderboardPage Parse(LeaderboardQuery query, string json, string? owner)
    {
        var page = Parse(query, json, owner, out var outcome);
        if (owner != null) _transport.RecordEmbedded(query, outcome);
        return page;
    }

    internal static LeaderboardPage Parse(LeaderboardQuery query, string json, string? owner, out string outcome)
    {
        if (query.Provider != RatingProvider.BeatLeader) throw new ArgumentException("Expected a BeatLeader query.", nameof(query));
        var root = ScoreJson.Read(json);
        var data = root["data"] as JArray ?? throw new JsonException("Missing data array.");
        var metadata = root["metadata"] as JObject ?? throw new JsonException("Missing metadata.");
        if (metadata.Value<int?>("page") != query.PageNumber || metadata.Value<int?>("itemsPerPage") != query.PageSize || data.Count > query.PageSize)
            throw new JsonException("Unexpected pagination.");
        var total = metadata.Value<int?>("total") ?? throw new JsonException("Missing total.");
        if (total < data.Count) throw new JsonException("Invalid total.");
        var rows = new List<ScoreRow>(data.Count);
        foreach (var token in data)
        {
            var row = ParseScore(token);
            if (query.Selection == LeaderboardScope.Country && !StringComparer.OrdinalIgnoreCase.Equals(
                (token["player"] as JObject)?.Value<string>("country"), query.Country))
                throw new JsonException("BeatLeader returned scores from a different country.");
            rows.Add(row);
        }
        var page = new LeaderboardPage(query, rows, total, DateTimeOffset.UtcNow);
        outcome = "candidateNotRequested";
        if (owner != null)
        {
            var (score, reason) = ParseSelection(page, data, root["selection"], owner);
            outcome = reason;
            if (score != null) page.EmbeddedPersonal = new(query, score, page.RetrievedAt);
        }
        return page;
    }

    private static ScoreRow ParseScore(JToken token)
    {
        var player = token["player"] as JObject ?? throw new JsonException("Missing player.");
        var id = ScoreJson.Id(token["playerId"]);
        if (id != ScoreJson.Id(player["id"])) throw new JsonException("Conflicting player IDs.");
        var accuracy = token.Value<double?>("accuracy") ?? throw new JsonException("Missing accuracy.");
        var rank = token.Value<int?>("rank") ?? throw new JsonException("Missing rank.");
        var score = token.Value<long?>("modifiedScore") ?? throw new JsonException("Missing score.");
        double? pp = token.Value<bool?>("withPp") == true ? token.Value<double?>("pp") : null;
        ScoreJson.Validate(rank, score, accuracy, pp);
        var replay = ReplayUri(token["replay"], out var replayError);
        return new ScoreRow(new PlayerIdentity("BeatLeader", id, player.Value<string>("platform")), ScoreJson.Id(token["id"]),
            ScoreJson.ReadString(player["name"]) ?? "?", rank, score, accuracy, pp, ScoreJson.ReadString(token["timeset"]), ScoreJson.ReadString(token["modifiers"]),
            replay, playDetails: ScoreJson.PlayDetails(token, RatingProvider.BeatLeader), profile: ScoreJson.Profile(player, RatingProvider.BeatLeader),
            matchFields: ScoreJson.MatchFields(token, RatingProvider.BeatLeader), replayLinkError: replayError);
    }

    private static (ScoreRow? Score, string Outcome) ParseSelection(LeaderboardPage page, JArray data, JToken? selection, string owner)
    {
        if (selection == null || selection.Type == JTokenType.Null) return (null, "candidateAbsent");
        if (selection is not JObject score) return (null, "candidateInvalid");
        try
        {
            if (ScoreJson.Id(score["playerId"]) != owner) return (null, "candidateOwnerMismatch");
            var row = ParseScore(score);
            if (page.Query.Selection == LeaderboardScope.Country && row.Profile?.Country != page.Query.Country
                || page.Query.Selection != LeaderboardScope.Global && page.Query.PlayerId != owner
                || score.Value<bool?>("validForGeneral") == false || score.Value<bool?>("banned") == true
                || score["player"]?.Value<bool?>("bot") == true
                || score["leaderboard"] is JObject leaderboard && FindDifficulty(page.Map, leaderboard) == null)
                return (null, "candidateScopeMismatch");
            var leaderboardId = ScoreJson.Text(score["leaderboardId"]);
            if (leaderboardId == null || !ScoreSaberFriendsSnapshot.IsId(row.ScoreId) || row.ModifiedScore <= 0
                || score["rank"]?.Type != JTokenType.Integer || score["modifiedScore"]?.Type != JTokenType.Integer
                || ScoreJson.FiniteNumber(score["accuracy"]) == null || score["withPp"]?.Type != JTokenType.Boolean
                || score.Value<bool>("withPp") && ScoreJson.FiniteNumber(score["pp"]) == null
                || row.MatchFields is not { BaseScore: > 0, PublishedAt: not null, MaxCombo: not null }
                || row.Timeset == null || row.Modifiers == null
                || score["replay"] is not { Type: JTokenType.String or JTokenType.Null }
                || row.PlayDetails is not { FullCombo: not null, BadCuts: not null, MissedNotes: not null,
                    BombCuts: not null, WallsHit: not null, Pauses: not null, Device: { HeadsetId: not null, ControllerId: not null },
                    Analytics: { Platform: not null, FcAccuracy: not null, FcPp: not null } }
                // The v3 projection may default these to zero even when Personal has real progression.
                || row.Profile is not { Name: not null, AvatarUrl: not null, Platform: not null, Country: not null,
                    GlobalRank: not null, CountryRank: not null, TotalPp: not null, Prestige: not null, Level: > 0, Experience: not null })
                return (null, "candidateIncomplete");
            foreach (var item in data)
                if (ScoreJson.Text(item["leaderboardId"]) is { } expected && expected != leaderboardId)
                    return (null, "candidateScopeMismatch");
            return (row, "candidateReady");
        }
        catch (Exception error) when (error is JsonException or FormatException or OverflowException or ArgumentException
            or InvalidOperationException or InvalidCastException)
        {
            return (null, "candidateInvalid");
        }
    }

    internal static Uri? ReplayUri(JToken? token, out string? error)
    {
        var source = ScoreJson.ReadString(token);
        error = token == null || token.Type == JTokenType.Null ? "missing"
            : source == null ? "not a string" : string.IsNullOrWhiteSpace(source) ? "empty" : null;
        if (error != null) return null;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString())
            error = "invalid absolute URL";
        else if (uri.Scheme != Uri.UriSchemeHttps) error = "HTTPS required";
        else if (uri.UserInfo.Length != 0) error = "embedded credentials";
        return error == null ? uri : null;
    }

}


