using System;
using System.Collections.Generic;
using System.Linq;

namespace BoardX.Core;

// Stores only endpoint-confirmed absence. Exact IDs and provider context are part of the key.
public sealed class PersonalNotFoundCache
{
    private const int Capacity = 256;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly Dictionary<SecondaryQuery, DateTimeOffset> _entries = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly DiagnosticJournal? _journal;

    public PersonalNotFoundCache(DiagnosticJournal? journal = null, Func<DateTimeOffset>? now = null)
    { _journal = journal; _now = now ?? (() => DateTimeOffset.UtcNow); }

    internal bool Contains(SecondaryQuery key, bool recordMiss = true)
    {
        lock (_entries)
        {
            if (_entries.TryGetValue(key, out var when))
            {
                if (_now() - when < Lifetime) { Record("cache", "negative:hit", key.Provider); return true; }
                _entries.Remove(key);
                Record("cacheEvict", "negative:ttl", key.Provider);
            }
            if (recordMiss) Record("cache", "negative:miss", key.Provider);
            return false;
        }
    }

    internal void Store(SecondaryQuery key)
    {
        lock (_entries)
        {
            if (_entries.Count >= Capacity && !_entries.ContainsKey(key))
            {
                var oldest = _entries.OrderBy(pair => pair.Value).First().Key;
                _entries.Remove(oldest);
                Record("cacheEvict", "negative:capacity", oldest.Provider);
            }
            _entries[key] = _now();
        }
    }

    internal void Refresh(MapContext map)
    {
        lock (_entries)
            foreach (var key in _entries.Keys.Where(key => key.Map.Equals(map)).ToArray())
            {
                _entries.Remove(key);
                Record("cacheEvict", "negative:refresh", key.Provider);
            }
    }

    private void Record(string kind, string detail, RatingProvider provider) =>
        _journal?.Record(_journal.OperationMode, kind, detail, provider, value: _entries.Count);
}
