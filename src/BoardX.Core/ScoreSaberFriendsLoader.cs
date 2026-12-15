using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace BoardX.Core;

internal sealed class ScoreSaberFriendsLoader
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(2);
    private readonly Func<long, int, string, CancellationToken, Task<string>> _get;
    private readonly Func<DateTimeOffset> _now;
    private readonly DiagnosticJournal? _journal;
    private readonly Dictionary<(Context Context, int Page), Entry> _pages = new();
    private readonly object _sync = new();
    private int _generation;

    internal ScoreSaberFriendsLoader(Func<long, int, string, CancellationToken, Task<string>> get,
        Func<DateTimeOffset>? now = null, DiagnosticJournal? journal = null)
    {
        _get = get;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _journal = journal;
    }

    internal void Clear()
    {
        lock (_sync)
        {
            _generation++;
            _pages.Clear();
        }
    }

    internal async Task<(ScoreSaberFriends.Selection Selection, DateTimeOffset RetrievedAt, bool FromCache)> LoadAsync(
        LeaderboardQuery query, ScoreSaberMapMetadata map,
        string filter, bool hideNa, CancellationToken token)
    {
        if (query.Provider != RatingProvider.ScoreSaber || query.Selection != LeaderboardScope.Following
            || query.PlayerId == null || query.PageSize != ScoreSaberFriends.VisualPageSize || query.Sort != "score-desc"
            || query.Map.Mode != "Standard" || !query.Map.Equals(map.Map) || map.RealmId != 1
            || map.LeaderboardId is not > 0 || map.MaxScore is not > 0 || string.IsNullOrEmpty(filter)
            || filter.Length > ScoreSaberFriends.FilterLimit)
            throw new ProviderException("ScoreSaber Friends context unavailable.", unsupported: true);
        var members = new HashSet<string>(filter.Split(','), StringComparer.Ordinal);
        if (!members.Contains(query.PlayerId))
            throw new ProviderException("ScoreSaber Friends owner unavailable.", unsupported: true);
        var context = new Context(query.Map, query.PlayerId, filter, hideNa, map.LeaderboardId.Value, map.MaxScore.Value, map.Ranking);
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        _journal?.Record(mode, "friendsMembership", "available", RatingProvider.ScoreSaber,
            data: new { members = members.Count, filterLength = filter.Length });
        var fetched = new Dictionary<int, Entry>();
        int generation;
        int? total;
        lock (_sync)
        {
            foreach (var key in _pages.Keys.Where(key => key.Context.Owner != context.Owner
                || key.Context.Filter != context.Filter || (key.Context.Map.Equals(context.Map)
                    && (key.Context.Leaderboard != context.Leaderboard || key.Context.MaxScore != context.MaxScore))).ToArray())
                _pages.Remove(key);
            generation = ++_generation;
            total = _pages.Where(pair => pair.Key.Context == context && IsFresh(pair.Value))
                .Select(pair => (int?)pair.Value.Page.Total).FirstOrDefault();
        }
        try
        {
            async Task<Entry> Read(int number)
            {
                token.ThrowIfCancellationRequested();
                if (fetched.TryGetValue(number, out var current)) return current;
                lock (_sync)
                    if (_pages.TryGetValue((context, number), out var cached) && IsFresh(cached))
                        return cached;
                var json = await _get(context.Leaderboard, number, filter, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var page = ScoreSaberFriends.Parse(json, number, members, map);
                var entry = new Entry(page, _now());
                fetched.Add(number, entry);
                return entry;
            }

            total ??= (await Read(1).ConfigureAwait(false)).Page.Total;
            var pages = new List<Entry>();
            foreach (var number in ScoreSaberFriends.RequiredPages(query.PageNumber, total.Value, hideNa))
                pages.Add(await Read(number).ConfigureAwait(false));
            var result = ScoreSaberFriends.Select(query.PageNumber, total.Value, hideNa, pages.Select(entry => entry.Page).ToArray());
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (generation != _generation) throw new OperationCanceledException();
                var combined = _pages.Where(pair => pair.Key.Context == context && IsFresh(pair.Value)
                        && !fetched.ContainsKey(pair.Key.Page)).Select(pair => pair.Value)
                    .Concat(fetched.Values).OrderBy(entry => entry.Page.Number).ToArray();
                if (combined.Any(entry => entry.Page.Total != total.Value))
                    throw new JsonException("ScoreSaber Friends total changed.");
                ScoreSaberFriends.ValidateOrder(combined.SelectMany(entry => entry.Page.Rows));
                foreach (var pair in fetched) _pages[(context, pair.Key)] = pair.Value;
                while (_pages.Count > 32)
                    _pages.Remove(_pages.OrderBy(pair => pair.Value.ReceivedAt).First().Key);
                if (!result.Complete)
                {
                    foreach (var entry in combined)
                    {
                        if (!_pages.ContainsKey((context, entry.Page.Number))) continue;
                        for (var index = 0; index < entry.Page.Rows.Count; index++)
                        {
                            var row = entry.Page.Rows[index];
                            if (row.Player.ProfileId != context.Owner) continue;
                            result = result with { CachedOwner = (row,
                                (entry.Page.Number - 1) * ScoreSaberFriends.LegacyPageSize + index + 1, entry.ReceivedAt) };
                            break;
                        }
                    }
                }
            }
            _journal?.Record(mode, "cache", fetched.Count == 0 ? "friends:hit" : "friends:miss", RatingProvider.ScoreSaber,
                data: new { page = query.PageNumber, requests = fetched.Count, total = result.Total });
            return (result, pages.Min(entry => entry.ReceivedAt), fetched.Count == 0);
        }
        catch (Exception error) when (error is JsonException or InvalidCastException or FormatException or OverflowException)
        {
            lock (_sync)
                if (generation == _generation)
                    foreach (var key in _pages.Keys.Where(key => key.Context == context).ToArray()) _pages.Remove(key);
            _journal?.Record(mode, "cacheEvict", "friends:inconsistentSnapshot", RatingProvider.ScoreSaber);
            throw new ProviderException("ScoreSaber Friends returned inconsistent pages or invalid score metrics.");
        }
    }

    private bool IsFresh(Entry entry) => _now() - entry.ReceivedAt < Ttl;

    private sealed record Context(MapContext Map, string Owner, string Filter, bool HideNa, long Leaderboard,
        long MaxScore, RankingStatus Ranking);
    private sealed record Entry(ScoreSaberFriends.LegacyPage Page, DateTimeOffset ReceivedAt);
}
