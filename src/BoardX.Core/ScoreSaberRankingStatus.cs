using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

public enum RankingStatus { Ranked, Unranked, Unknown }

public sealed class ScoreSaberRankingStatus
{
    private readonly LeaderboardHttpTransport _transport;
    private readonly object _sync = new object();
    private readonly SemaphoreSlim _loadGate = new SemaphoreSlim(1, 1);
    private int _generation;
    private readonly Dictionary<MapContext, Entry> _cache = new Dictionary<MapContext, Entry>();
    public ScoreSaberRankingStatus(LeaderboardHttpTransport transport) => _transport = transport;
    public void ClearCache() { lock (_sync) { ++_generation; _cache.Clear(); } }
    internal void ClearCache(MapContext map) { lock (_sync) { ++_generation; _cache.Remove(map); } }

    public async Task<RankingStatus> LoadAsync(MapContext map, CancellationToken token) =>
        (await LoadMetadataAsync(map, token).ConfigureAwait(false)).Ranking;

    public async Task<ScoreSaberMapMetadata> LoadMetadataAsync(MapContext map, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_sync)
            if (_cache.TryGetValue(map, out var entry) && DateTimeOffset.UtcNow - entry.Time < TimeSpan.FromMinutes(2)) return entry.Metadata;
        // Page and off-page personal enrichment may need the same cold metadata concurrently.
        // Serialize misses, then recheck: a queued caller must not repeat a successful metadata GET.
        await _loadGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            int generation;
            lock (_sync)
            {
                if (_cache.TryGetValue(map, out var cached) && DateTimeOffset.UtcNow - cached.Time < TimeSpan.FromMinutes(2)) return cached.Metadata;
                generation = _generation;
            }
            var url = ScoreSaberProvider.MetadataUrl(map);
            var json = await _transport.GetAsync(RatingProvider.ScoreSaber, url, token).ConfigureAwait(false);
            var status = ParseMetadata(map, json);
            token.ThrowIfCancellationRequested();
            if (status.Ranking != RankingStatus.Unknown)
                lock (_sync)
                {
                    if (generation != _generation) return status;
                    if (_cache.Count >= 32 && !_cache.ContainsKey(map))
                    {
                        MapContext? oldest = null;
                        foreach (var pair in _cache) if (oldest == null || pair.Value.Time < _cache[oldest].Time) oldest = pair.Key;
                        if (oldest != null) _cache.Remove(oldest);
                    }
                    _cache[map] = new Entry(status);
                }
            return status;
        }
        finally { _loadGate.Release(); }
    }

    public static RankingStatus Parse(MapContext map, string json) => ParseMetadata(map, json).Ranking;

    public static ScoreSaberMapMetadata ParseMetadata(MapContext map, string json) => ParseMetadata(map, ScoreJson.Read(json));

    internal static ScoreSaberMapMetadata ParseMetadata(MapContext map, JObject root)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(root["map"]?.Value<string>("hash"), map.Hash)
            || root["difficulty"]?.Value<int?>("difficulty") != ScoreSaberProvider.DifficultyValue(map)
            || root["difficulty"]?.Value<string>("gameMode") != "SoloStandard") throw new JsonException("ScoreSaber metadata belongs to another map.");
        var starsToken = root["realm"]?["stars"];
        double? stars = null;
        // Optional display metadata must not invalidate a usable ranking status or primary scores.
        if (starsToken != null && (starsToken.Type == JTokenType.Integer || starsToken.Type == JTokenType.Float)
            && double.TryParse(starsToken.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0) stars = value;
        var realm = root["realm"] as JObject;
        var realmNumber = ReadInteger(realm?["realmId"], 0);
        var status = realm?.Value<string>("leaderboardStatus") ?? "";
        // The PPv3 endpoint may return Default for maps without a ranked difficulty.
        if (realmNumber != ScoreSaberProvider.RealmId && !(realmNumber == 1 && status == "UNRANKED"))
            throw new JsonException("ScoreSaber metadata belongs to another realm.");
        return new ScoreSaberMapMetadata(map, status, stars,
            realmNumber is <= int.MaxValue ? (int?)realmNumber : null,
            ReadInteger(root["maxScore"], 1), ReadInteger(root["id"], 1));
    }

    private static long? ReadInteger(JToken? token, long minimum) =>
        token?.Type == JTokenType.Integer &&
        long.TryParse(token.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        && value >= minimum ? value : null;

    private sealed class Entry
    {
        internal ScoreSaberMapMetadata Metadata { get; }
        internal DateTimeOffset Time => Metadata.RetrievedAt;
        internal Entry(ScoreSaberMapMetadata metadata) => Metadata = metadata;
    }
}
