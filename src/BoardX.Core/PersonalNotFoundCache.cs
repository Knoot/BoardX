using System;
using System.Collections.Generic;
using System.Linq;

namespace BoardX.Core;

// Stores only endpoint-confirmed absence. Exact IDs and provider context are part of the key.
public sealed class PersonalNotFoundCache
{
    private const int Capacity = 256;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly Dictionary<SecondaryQuery, (DateTimeOffset At, DiagnosticJournal.CacheUsage? Usage, ScoreSaberRealmContext Realm)> _entries = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly DiagnosticJournal? _journal;

    public PersonalNotFoundCache(DiagnosticJournal? journal = null, Func<DateTimeOffset>? now = null)
    { _journal = journal; _now = now ?? (() => DateTimeOffset.UtcNow); }

    internal bool Contains(SecondaryQuery key, bool recordMiss = true, ScoreSaberRealmContext realm = default)
    {
        lock (_entries)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                if (entry.At <= _now() && _now() - entry.At < Lifetime && entry.Realm.IsCompatibleWith(realm))
                {
                    if (_journal != null && _journal.OperationMode != BoardRunMode.Off)
                    {
                        _journal.Record(_journal.OperationMode, "cache", "negative:hit", key.Provider, value: _entries.Count,
                            data: entry.Usage?.Hit());
                    }
                    return true;
                }
                Remove(key, "ttl");
            }
            if (recordMiss) Record("cache", "negative:miss", key.Provider);
            return false;
        }
    }

    internal void Store(SecondaryQuery key, ScoreSaberRealmContext realm = default)
    {
        lock (_entries)
        {
            if (_entries.Count >= Capacity && !_entries.ContainsKey(key))
            {
                var oldest = _entries.OrderBy(pair => pair.Value.At).First().Key;
                Remove(oldest, "capacity");
            }
            if (_entries.ContainsKey(key)) Remove(key, "replaced");
            _entries[key] = (_now(), _journal?.NewCacheUsage(), realm);
        }
    }

    internal void Refresh(MapContext map)
    {
        lock (_entries)
            foreach (var key in _entries.Keys.Where(key => key.Map.SameDifficulty(map)).ToArray())
            {
                Remove(key, "refresh");
            }
    }

    private void Remove(SecondaryQuery key, string reason)
    {
        var entry = _entries[key];
        _entries.Remove(key);
        _journal?.CacheRemoved("negative", reason, key.Provider, entry.Usage, _entries.Count);
    }

    private void Record(string kind, string detail, RatingProvider provider) =>
        _journal?.Record(_journal.OperationMode, kind, detail, provider, value: _entries.Count);
}
