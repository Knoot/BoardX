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
    private readonly LeaderboardHttpTransport? _transport;
    private readonly Dictionary<(Context Context, int Page), Entry> _pages = new();
    private readonly object _sync = new();
    private int _generation;

    internal ScoreSaberFriendsLoader(Func<long, int, string, CancellationToken, Task<string>> get,
        Func<DateTimeOffset>? now = null, DiagnosticJournal? journal = null, LeaderboardHttpTransport? transport = null)
    {
        _get = get;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _journal = journal;
        _transport = transport;
    }

    internal void Clear()
    {
        lock (_sync)
        {
            _generation++;
            if (_journal == null) _pages.Clear();
            else foreach (var key in _pages.Keys.ToArray()) Remove(key, "clear");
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
                Remove(key, "contextChange");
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
                    {
                        if (mode != BoardRunMode.Off)
                            _journal?.Record(mode, "cache", "friendsPage:hit", RatingProvider.ScoreSaber, value: _pages.Count, data: cached.Usage?.Hit());
                        if (cached.Block != null) lock (cached.Block) ++cached.Block.Reuses;
                        return cached;
                    }
                var started = mode != BoardRunMode.Off ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                var json = await _get(context.Leaderboard, number, filter, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var parseStarted = mode == BoardRunMode.Off ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                var page = _transport == null ? ScoreSaberFriends.Parse(json, number, members, map)
                    : _transport.Parse(RatingProvider.ScoreSaber, "friendsPage", () => ScoreSaberFriends.Parse(json, number, members, map),
                        parsed => parsed.Rows.Count, number, ScoreSaberFriends.LegacyPageSize, json);
                var usage = started != 0 && _journal != null ? new BlockUsage(_journal.NextId(), mode) : null;
                if (usage != null)
                {
                    for (var i = 0; i < page.Rows.Count; ++i)
                    {
                        page.Rows[i].DiagnosticFriendsBlock = usage;
                        page.Rows[i].DiagnosticFriendsIndex = i;
                    }
                    _journal!.Record(mode, "block", "created", RatingProvider.ScoreSaber, DiagnosticJournal.Milliseconds(started), value: page.Rows.Count,
                        data: new { block = usage.Id, scope = "friends", networkPage = number, requested = ScoreSaberFriends.LegacyPageSize,
                            first = (long)(number - 1) * ScoreSaberFriends.LegacyPageSize + 1,
                            last = (long)number * ScoreSaberFriends.LegacyPageSize, visualPages = (int?)null,
                            request = page.DiagnosticRequest, bodyBytes = page.DiagnosticBytes, httpMs = page.DiagnosticHttpMs,
                            deserializeMs = page.DiagnosticParseMs ?? DiagnosticJournal.Milliseconds(parseStarted) });
                }
                var entry = new Entry(page, _now()) { Usage = _journal?.NewCacheUsage(), Block = usage };
                if (parseStarted != 0 && _transport == null)
                    _journal?.Record(mode, "deserialize", "friendsPage", RatingProvider.ScoreSaber,
                        DiagnosticJournal.Milliseconds(parseStarted), data: new { records = page.Rows.Count, page = number, pageSize = ScoreSaberFriends.LegacyPageSize });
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
                foreach (var pair in fetched)
                {
                    Remove((context, pair.Key), "ttlOrRefresh");
                    _pages[(context, pair.Key)] = pair.Value;
                }
                while (_pages.Count > 32)
                    Remove(_pages.OrderBy(pair => pair.Value.ReceivedAt).First().Key, "capacity");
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
                    foreach (var key in _pages.Keys.Where(key => key.Context == context).ToArray()) Remove(key, "inconsistentSnapshot");
            _journal?.Record(mode, "cacheEvict", "friends:inconsistentSnapshot", RatingProvider.ScoreSaber);
            throw new ProviderException("ScoreSaber Friends returned inconsistent pages or invalid score metrics.");
        }
        finally
        {
            if (mode != BoardRunMode.Off) lock (_sync)
                foreach (var pair in fetched)
                    if (!_pages.TryGetValue((context, pair.Key), out var retained) || !ReferenceEquals(retained, pair.Value))
                        End(pair.Value.Block, "discarded");
        }
    }

    private bool IsFresh(Entry entry) => _now() - entry.ReceivedAt < Ttl;

    private sealed record Context(MapContext Map, string Owner, string Filter, bool HideNa, long Leaderboard,
        long MaxScore, RankingStatus Ranking);
    private sealed record Entry(ScoreSaberFriends.LegacyPage Page, DateTimeOffset ReceivedAt) { internal DiagnosticJournal.CacheUsage? Usage { get; init; }
        internal BlockUsage? Block { get; init; }
    }
    private void Remove((Context Context, int Page) key, string reason)
    {
        if (!_pages.TryGetValue(key, out var entry)) return;
        _pages.Remove(key);
        _journal?.CacheRemoved("friendsPage", reason, RatingProvider.ScoreSaber, entry.Usage, _pages.Count);
        End(entry.Block, reason);
    }

    internal sealed class BlockUsage(long id, BoardRunMode mode)
    {
        internal long Id { get; } = id;
        internal BoardRunMode Mode { get; } = mode;
        internal long Started = System.Diagnostics.Stopwatch.GetTimestamp();
        internal bool Ended;
        internal HashSet<int> VisualPages = new(), VisualRows = new(), InternalRows = new();
        internal int Displays, Reuses;
    }

    private void End(BlockUsage? block, string reason)
    {
        if (block == null || _journal == null) return;
        lock (block)
        {
            if (block.Ended) return;
            block.Ended = true;
            var mode = _journal.OperationMode;
            if (mode == BoardRunMode.Off) mode = block.Mode;
            var internalOnly = block.InternalRows.Count(index => !block.VisualRows.Contains(index));
            _journal.EndBlock(mode, RatingProvider.ScoreSaber, block.Id, reason, DiagnosticJournal.Milliseconds(block.Started),
                block.VisualPages.Count, block.Displays, block.Reuses, block.VisualRows.Count + internalOnly, internalOnly);
        }
    }

    internal void RecordVisual(LeaderboardPage page, bool handoff)
    {
        if (_journal == null || _journal.Mode != BoardRunMode.Normal) return;
        lock (_sync)
            foreach (var group in page.Rows.Where(row => row.DiagnosticFriendsBlock != null).GroupBy(row => row.DiagnosticFriendsBlock!))
            {
                var block = group.Key;
                var indices = group.Select(row => row.DiagnosticFriendsIndex).ToArray();
                lock (block)
                {
                    block.VisualPages.Add(page.PageNumber);
                    ++block.Displays;
                    foreach (var index in indices) block.VisualRows.Add(index);
                }
                _journal.Record(BoardRunMode.Normal, "block", handoff ? "handoffDisplay" : "display", RatingProvider.ScoreSaber,
                    value: indices.Length, data: new { block = block.Id, visualPage = page.PageNumber, visualSize = page.Query.PageSize, indices });
            }
    }

    internal static void RecordYou(DiagnosticJournal? journal, ScoreRow row)
    {
        if (journal == null || journal.OperationMode == BoardRunMode.Off || row.DiagnosticFriendsBlock is not { } block) return;
        // The loader's background continuation may invalidate a block concurrently.
        lock (block)
        {
            block.InternalRows.Add(row.DiagnosticFriendsIndex);
            journal.Record(journal.OperationMode, "block", "youMatch", RatingProvider.ScoreSaber,
                data: new { block = block.Id, index = row.DiagnosticFriendsIndex });
        }
    }
}
