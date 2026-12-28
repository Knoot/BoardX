using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace BoardX.Core;

public enum MapRanking { Unknown, Ranked, Unranked, Unavailable }

public sealed record RatingMapKey(RatingProvider Provider, MapContext Map, string Context)
{
    internal const string BeatLeaderNativeContext = "native-hash-v2";

    public static RatingMapKey For(RatingProvider provider, MapContext map) => new RatingMapKey(provider, map,
        provider == RatingProvider.BeatLeader ? BeatLeaderNativeContext : provider == RatingProvider.ScoreSaber ? ScoreSaberProvider.RealmContext : "ranked-category-v2");
}

public sealed record RatingMapMetadata(RatingMapKey Key, MapRanking Ranking, string Status, double? Difficulty,
    bool Intermediate, DateTimeOffset ConfirmedAt, string? LeaderboardId = null,
    [property: JsonIgnore] int? GlobalTotal = null, string? RelativeLeaderboardId = null,
    int? ScoreSaberRealmId = null, long? ScoreSaberMaxScore = null, BeatLeaderMapRatings? BeatLeader = null,
    [property: JsonIgnore] bool Authenticated = false, int? BeatLeaderDifficultyId = null)
{
    public bool? ScoreSaberPositiveModifiers { get; init; }
    public string? AccSaberCategory { get; init; }
    internal int? LastScoreSaberRealm { get; init; }
    internal long ScoreSaberRealmRevision { get; init; }
    internal long ScoreSaberConfirmationRevision { get; init; }
}

internal readonly record struct ScoreSaberRealmContext(int? Realm, long Revision, long ConfirmationRevision = 0)
{
    internal bool IsCompatibleWith(ScoreSaberRealmContext current) => Revision == current.Revision
        && (Realm == null || current.Realm == null || Realm == current.Realm);
}

public enum BeatLeaderRatingFieldState { Missing, Null, Invalid }
public sealed record BeatLeaderSkillRatings(double? Stars, double? Tech, double? Acc, double? Pass,
    IReadOnlyDictionary<string, BeatLeaderRatingFieldState>? UnavailableFields = null,
    double? PredictedAcc = null, double? SliderPercentage = null);
public sealed record BeatLeaderMapRatings(int Status, BeatLeaderSkillRatings Normal,
    BeatLeaderSkillRatings? SlowerSong, BeatLeaderSkillRatings? FasterSong, BeatLeaderSkillRatings? SuperFastSong,
    IReadOnlyDictionary<string, double>? ModifierValues,
    IReadOnlyDictionary<string, BeatLeaderRatingFieldState>? UnavailableModifierValues = null,
    IReadOnlyDictionary<string, BeatLeaderSkillRatings>? AdditionalProfiles = null,
    int? Notes = null, double? NoteSpan = null);

internal static class RatingMetadataPolicy
{
    internal const int Capacity = 1024;
    internal static readonly TimeSpan Ranked = TimeSpan.FromDays(7);
    internal static readonly TimeSpan Negative = TimeSpan.FromDays(1);
    internal static readonly TimeSpan Intermediate = TimeSpan.FromHours(1);
    internal static readonly TimeSpan Count = TimeSpan.FromMinutes(2);
}

// Owner-thread cache. An operation belongs to the active map, not the page or column that awaits it.
public sealed class RatingMetadataCache
{
    private readonly Dictionary<RatingMapKey, RatingMapMetadata> _entries = new();
    private readonly HashSet<RatingMapKey> _restoredKeys = new();
    private readonly Dictionary<RatingMapKey, (int Total, DateTimeOffset At)> _totals = new();
    private readonly Dictionary<RatingMapKey, Task<RatingMapMetadata?>> _pending = new();
    private readonly Func<RatingMapKey, CancellationToken, Task<RatingMapMetadata?>> _load;
    private readonly Func<DateTimeOffset> _now;
    private readonly string? _path;
    private Task<RatingMapMetadata[]>? _disk;
    private readonly DiagnosticJournal? _journal;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<RatingMapMetadata, DiagnosticJournal.CacheUsage> _usage = new();
    private Task _save = Task.CompletedTask;
    private bool _restored;
    private long _realmRevision;

    public RatingMetadataCache(Func<RatingMapKey, CancellationToken, Task<RatingMapMetadata?>> load,
        string? path = null, Func<DateTimeOffset>? now = null, DiagnosticJournal? journal = null)
    {
        _load = load;
        _path = path;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _journal = journal;
    }

    public async Task<RatingMapMetadata?> ResolveAsync(RatingMapKey key, bool refresh,
        Action<RatingMapMetadata> display, CancellationToken token, bool requireRecentScoreSaberContext = false)
    {
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        await RestoreAsync(token);
        if (_entries.TryGetValue(key, out var cached))
        {
            display(cached);
            if (!refresh && IsFresh(cached) && (!requireRecentScoreSaberContext
                || cached.ScoreSaberRealmId.HasValue && _now() - cached.ConfirmedAt < RatingMetadataPolicy.Count))
            {
                _journal?.Record(mode, "cache", _restoredKeys.Contains(key) ? "metadata:persistentHit" : "metadata:hit",
                    key.Provider, value: _entries.Count, data: mode != BoardRunMode.Off ? Usage(cached)?.Hit() : null);
                return cached;
            }
        }
        _journal?.Record(mode, "cache", refresh ? "metadata:refresh" : cached == null ? "metadata:miss" : "metadata:stale",
            key.Provider, value: _entries.Count, data: mode != BoardRunMode.Off && cached != null ? Usage(cached)?.Hit() : null);
        if (!_pending.TryGetValue(key, out var task))
        {
            task = LoadAsync(key, token);
            _pending.Add(key, task);
        }
        else _journal?.Record(mode, "cache", "metadata:deduplicated", key.Provider, value: _entries.Count);
        RatingMapMetadata? current;
        try { current = await task; }
        finally
        {
            if (_pending.TryGetValue(key, out var pending) && ReferenceEquals(pending, task))
                _pending.Remove(key);
        }
        if (current != null && !token.IsCancellationRequested) display(current);
        return current;
    }

    internal async Task<RatingMapMetadata?> GetFreshAsync(RatingMapKey key, CancellationToken token)
    {
        await RestoreAsync(token);
        return _entries.TryGetValue(key, out var entry) && IsFresh(entry) ? entry : null;
    }

    internal int? GetRecentScoreSaberRealm(MapContext map) => GetScoreSaberRealmContext(map).Realm;

    internal ScoreSaberRealmContext GetScoreSaberRealmContext(MapContext map)
    {
        if (!_entries.TryGetValue(RatingMapKey.For(RatingProvider.ScoreSaber, map), out var entry)) return default;
        var age = _now() - entry.ConfirmedAt;
        return new(age >= TimeSpan.Zero && age < RatingMetadataPolicy.Count ? entry.ScoreSaberRealmId : null,
            entry.ScoreSaberRealmRevision, entry.ScoreSaberConfirmationRevision);
    }

    private async Task RestoreAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_restored) return;
        var saved = await (_disk ??= _path == null ? Task.FromResult(Array.Empty<RatingMapMetadata>()) : Task.Run(() => Read(_path)));
        token.ThrowIfCancellationRequested();
        if (_restored) return;
        foreach (var entry in saved)
        {
            var restored = entry with { LastScoreSaberRealm = entry.ScoreSaberRealmId };
            _entries[entry.Key] = restored;
            _ = Usage(restored);
            _restoredKeys.Add(entry.Key);
        }
        _restored = true;
    }

    private bool IsFresh(RatingMapMetadata metadata)
    {
        var ttl = metadata.Intermediate ? RatingMetadataPolicy.Intermediate
            : metadata.Ranking == MapRanking.Ranked ? RatingMetadataPolicy.Ranked : RatingMetadataPolicy.Negative;
        return metadata.ConfirmedAt <= _now() && _now() - metadata.ConfirmedAt < ttl;
    }

    internal void CancelPending() => _pending.Clear();
    internal void CancelPending(RatingMapKey key) => _pending.Remove(key);
    public Task FlushAsync() => _save;
    public int? GetGlobalTotal(RatingMapKey key) =>
        _totals.TryGetValue(key, out var total) && _now() - total.At < RatingMetadataPolicy.Count ? total.Total : null;

    public void RecordGlobalTotal(RatingMapKey key, int total)
    {
        if (total < 0) return;
        if (_totals.Count >= RatingMetadataPolicy.Capacity && !_totals.ContainsKey(key))
            _totals.Remove(_totals.OrderBy(item => item.Value.At).First().Key);
        _totals[key] = (total, _now());
    }

    private async Task<RatingMapMetadata?> LoadAsync(RatingMapKey key, CancellationToken token)
    {
        try
        {
            var result = await _load(key, token);
            token.ThrowIfCancellationRequested();
            if (result == null || result.Key != key || result.Authenticated || result.Ranking == MapRanking.Unknown) return null;
            result = result with { ConfirmedAt = _now() };
            if (_entries.Count >= RatingMetadataPolicy.Capacity && !_entries.ContainsKey(key))
            {
                var oldest = _entries.Values.OrderBy(entry => entry.ConfirmedAt).First().Key;
                var removed = _entries[oldest];
                _entries.Remove(oldest);
                _restoredKeys.Remove(oldest);
                _usage.TryGetValue(removed, out var observed);
                _journal?.CacheRemoved("metadata", "capacity", oldest.Provider, observed, _entries.Count);
            }
            if (_entries.TryGetValue(key, out var previous))
            {
                if (key.Provider == RatingProvider.ScoreSaber)
                    result = result with
                    {
                        LastScoreSaberRealm = result.ScoreSaberRealmId ?? previous.LastScoreSaberRealm,
                        ScoreSaberRealmRevision = result.ScoreSaberRealmId is int realm && previous.LastScoreSaberRealm is int last && realm != last
                            ? ++_realmRevision : previous.ScoreSaberRealmRevision,
                        ScoreSaberConfirmationRevision = previous.ScoreSaberRealmId == result.ScoreSaberRealmId
                            && _now() >= previous.ConfirmedAt && _now() - previous.ConfirmedAt < RatingMetadataPolicy.Count
                                ? previous.ScoreSaberConfirmationRevision : ++_realmRevision
                    };
                _usage.TryGetValue(previous, out var observed);
                _journal?.CacheRemoved("metadata", "refresh", key.Provider, observed, _entries.Count);
            }
            else if (key.Provider == RatingProvider.ScoreSaber)
                result = result with { LastScoreSaberRealm = result.ScoreSaberRealmId };
            if (previous != null && result.ScoreSaberRealmRevision != previous.ScoreSaberRealmRevision) _totals.Remove(key);
            if (result.GlobalTotal is int total) RecordGlobalTotal(key, total);
            _entries[key] = result;
            _ = Usage(result);
            _restoredKeys.Remove(key);
            _journal?.Record(_journal.OperationMode, "cacheSize", "metadata", key.Provider, value: _entries.Count);
            if (_path != null) _save = SaveAfterAsync(_save, _path, _entries.Values.ToArray());
            return result;
        }
        catch (Exception error) when (error is ProviderException || error is HttpRequestException ||
            error is JsonException || error is FormatException || error is InvalidCastException ||
            error is OverflowException || error is OperationCanceledException)
        { return null; }
    }

    private DiagnosticJournal.CacheUsage? Usage(RatingMapMetadata entry)
    {
        if (_usage.TryGetValue(entry, out var usage)) return usage;
        usage = _journal?.NewCacheUsage();
        if (usage != null) _usage.Add(entry, usage);
        return usage;
    }

    private static RatingMapMetadata[] Read(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 2 * 1024 * 1024) return Array.Empty<RatingMapMetadata>();
            return (JsonConvert.DeserializeObject<RatingMapMetadata[]>(File.ReadAllText(path)) ?? Array.Empty<RatingMapMetadata>())
                .Where(entry => entry?.Key?.Map != null && entry.Ranking is MapRanking.Ranked or MapRanking.Unranked or MapRanking.Unavailable)
                .Where(entry => entry.Key.Provider != RatingProvider.BeatLeader || entry.Key.Context == RatingMapKey.BeatLeaderNativeContext)
                .Where(entry => entry.Key.Provider != RatingProvider.ScoreSaber || entry.Key.Context == ScoreSaberProvider.RealmContext
                    && (entry.ScoreSaberRealmId == ScoreSaberProvider.RealmId || entry.Ranking == MapRanking.Unavailable
                        || entry.ScoreSaberRealmId == 1 && entry.Ranking == MapRanking.Unranked && entry.Status == "unranked"))
                .Where(entry => entry.Key.Provider != RatingProvider.ScoreSaber || entry.Ranking != MapRanking.Ranked
                    || entry.ScoreSaberPositiveModifiers.HasValue)
                .Take(RatingMetadataPolicy.Capacity).ToArray();
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is JsonException || error is ArgumentException)
        { return Array.Empty<RatingMapMetadata>(); }
    }

    private static async Task SaveAfterAsync(Task previous, string path, RatingMapMetadata[] entries)
    {
        await previous.ConfigureAwait(false);
        await Task.Run(() =>
        {
            try
            {
                var temp = path + ".tmp";
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.WriteAllText(temp, JsonConvert.SerializeObject(entries));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
        }).ConfigureAwait(false);
    }
}
