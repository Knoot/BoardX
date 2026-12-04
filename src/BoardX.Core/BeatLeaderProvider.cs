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
    private readonly bool _loadStars;
    private readonly Dictionary<MapContext, (double Stars, DateTimeOffset RetrievedAt)> _stars = new();
    private int _metadataGeneration;

    internal void ClearMetadata()
    {
        lock (_stars)
        {
            ++_metadataGeneration;
            _stars.Clear();
        }
    }
    public BeatLeaderProvider(LeaderboardHttpTransport transport, bool loadStars = false)
    { _transport = transport; _loadStars = loadStars; }
    public async Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken)
    {
        if (query.Provider != RatingProvider.BeatLeader) throw new ArgumentException("Expected a BeatLeader query.", nameof(query));
        var url = "https://api.beatleader.com/v3/scores/" + query.Map.Hash + "/" + Uri.EscapeDataString(query.Map.Difficulty)
            + "/" + Uri.EscapeDataString(query.Map.Mode) + "/general/global/page?player=&page="
            + query.PageNumber.ToString(CultureInfo.InvariantCulture) + "&count=10";
        var json = await _transport.GetAsync(query.Provider, url, cancellationToken).ConfigureAwait(false);
        var page = await Task.Run(() => Parse(query, json), cancellationToken).ConfigureAwait(false);
        if (!_loadStars) return page;
        cancellationToken.ThrowIfCancellationRequested();
        var map = query.Map;
        int generation;
        lock (_stars)
        {
            if (_stars.TryGetValue(map, out var cached) && DateTimeOffset.UtcNow - cached.RetrievedAt < TimeSpan.FromMinutes(2))
                return WithStars(page, cached.Stars);
            generation = _metadataGeneration;
        }
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var metadataJson = await _transport.GetAsync(query.Provider, "https://api.beatleader.com/leaderboard/"
                + map.Hash + "/" + Uri.EscapeDataString(map.Difficulty) + "/" + Uri.EscapeDataString(map.Mode), budget.Token).ConfigureAwait(false);
            var stars = ParseStars(map, metadataJson);
            if (!stars.HasValue) return page;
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
                    _stars[map] = (stars.Value, DateTimeOffset.UtcNow);
                }
            }
            return WithStars(page, stars.Value);
        }
        catch (Exception error) when (error is ProviderException || error is System.Net.Http.HttpRequestException
            || error is JsonException || error is OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return page;
        }
    }

    private static LeaderboardPage WithStars(LeaderboardPage page, double stars) =>
        new LeaderboardPage(page.Query, new List<ScoreRow>(page.Rows), page.Total, page.RetrievedAt, beatLeaderStars: stars);

    public static double? ParseStars(MapContext map, string json)
    {
        var root = ScoreJson.Read(json);
        var difficulty = root["difficulty"] as JObject;
        var song = root["song"] as JObject;
        if (!StringComparer.OrdinalIgnoreCase.Equals(song?.Value<string>("hash"), map.Hash)
            || difficulty?.Value<string>("difficultyName") != map.Difficulty
            || difficulty?.Value<string>("modeName") != map.Mode) return null;

        var token = difficulty["stars"];
        if (token?.Type != JTokenType.Integer && token?.Type != JTokenType.Float) return null;
        var stars = token.Value<double>();
        return stars > 0 && !double.IsInfinity(stars) ? stars : null;
    }
    public static LeaderboardPage Parse(LeaderboardQuery query, string json)
    {
        if (query.Provider != RatingProvider.BeatLeader) throw new ArgumentException("Expected a BeatLeader query.", nameof(query));
        var root = ScoreJson.Read(json);
        var data = root["data"] as JArray ?? throw new JsonException("Missing data array.");
        var metadata = root["metadata"] as JObject ?? throw new JsonException("Missing metadata.");
        if (metadata.Value<int?>("page") != query.PageNumber || metadata.Value<int?>("itemsPerPage") != 10 || data.Count > 10)
            throw new JsonException("Unexpected pagination.");
        var total = metadata.Value<int?>("total") ?? throw new JsonException("Missing total.");
        if (total < data.Count) throw new JsonException("Invalid total.");
        var rows = new List<ScoreRow>(data.Count);
        foreach (var token in data)
        {
            var player = token["player"] as JObject ?? throw new JsonException("Missing player.");
            var id = ScoreJson.Id(token["playerId"]);
            if (id != ScoreJson.Id(player["id"])) throw new JsonException("Conflicting player IDs.");
            var accuracy = token.Value<double?>("accuracy") ?? throw new JsonException("Missing accuracy.");
            var rank = token.Value<int?>("rank") ?? throw new JsonException("Missing rank.");
            var score = token.Value<long?>("modifiedScore") ?? throw new JsonException("Missing score.");
            double? pp = token.Value<bool?>("withPp") == true ? token.Value<double?>("pp") : null;
            ScoreJson.Validate(rank, score, accuracy, pp);
            rows.Add(new ScoreRow(new PlayerIdentity("BeatLeader", id, player.Value<string>("platform")), ScoreJson.Id(token["id"]),
                player.Value<string>("name") ?? "?", rank, score, accuracy, pp, token.Value<string>("timeset"), token.Value<string>("modifiers")));
        }
        return new LeaderboardPage(query, rows, total, DateTimeOffset.UtcNow);
    }

}


