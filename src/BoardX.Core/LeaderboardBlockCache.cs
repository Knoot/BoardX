using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

// Owner-thread. A completed block owns its index, so eviction cannot leave stale player entries.
public sealed class LeaderboardBlockCache
{
    internal const int BlockSize = 100;
    private const int Capacity = 16;
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly Dictionary<LeaderboardQuery, Block> _blocks = new();
    private readonly Dictionary<LeaderboardQuery, (Task<Block> Load, CancellationToken Token)> _pending = new();
    private readonly DiagnosticJournal? _journal;
    private readonly Func<DateTimeOffset> _now;

    public LeaderboardBlockCache(DiagnosticJournal? journal = null, Func<DateTimeOffset>? now = null)
    { _journal = journal; _now = now ?? (() => DateTimeOffset.UtcNow); }

    public int Count => _blocks.Count;
    internal static int BlockNumber(int rank) => (rank - 1) / BlockSize + 1;

    internal async Task<LeaderboardPage> LoadVisualAsync(LeaderboardQuery query, ILeaderboardProvider provider, CancellationToken token)
    {
        var block = await LoadAsync(ForVisual(query), provider, token);
        return Slice(query, block.Page);
    }

    internal LeaderboardPage? TryLoadVisual(LeaderboardQuery query)
    {
        var block = GetFresh(ForVisual(query));
        if (block == null) return null;
        Record("cache", "block:visualReuse", query.Provider);
        return Slice(query, block.Page);
    }

    private static LeaderboardQuery ForVisual(LeaderboardQuery query) =>
        new(query.Provider, query.Map, (int)(VisualOffset(query) / BlockSize + 1), query.Selection, query.Country, query.PlayerId, BlockSize);

    private static long VisualOffset(LeaderboardQuery query) => (long)(query.PageNumber - 1) * query.PageSize;

    private static LeaderboardPage Slice(LeaderboardQuery query, LeaderboardPage page)
    {
        var offset = VisualOffset(query);
        return new LeaderboardPage(query, page.Rows.Skip((int)(offset % BlockSize)).Take(query.PageSize).ToArray(),
            page.Total, page.RetrievedAt, page.Ranking, page.Metadata, page.BeatLeaderStars, page.BeatLeaderStatus);
    }

    internal async Task<Block> LoadAsync(LeaderboardQuery query, ILeaderboardProvider provider, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (GetFresh(query) is { } cached)
        {
            Record("cache", "block:hit", query.Provider);
            return cached;
        }
        if (!_pending.TryGetValue(query, out var operation) || operation.Token.IsCancellationRequested)
        {
            Record("cache", "block:miss", query.Provider);
            operation = (FetchAsync(query, provider, token), token);
            _pending[query] = operation;
        }
        else Record("cache", "block:deduplicated", query.Provider);
        try
        {
            var block = await operation.Load;
            token.ThrowIfCancellationRequested();
            return block;
        }
        finally
        {
            if (_pending.TryGetValue(query, out var current) && ReferenceEquals(current.Load, operation.Load))
                _pending.Remove(query);
        }
    }

    internal ScoreRow? FindPlayer(SecondaryQuery query, bool requireGlobalPosition = false)
    {
        ScoreRow? row = null;
        var latest = DateTimeOffset.MinValue;
        foreach (var key in _blocks.Keys.Where(key => key.Provider == query.Provider && key.Map.Equals(query.Map)
            && key.Context == query.Context && (!requireGlobalPosition || key.Selection == LeaderboardScope.Global)).ToArray())
        {
            var block = GetFresh(key);
            if (block != null && block.Page.RetrievedAt >= latest && block.Players.TryGetValue(query.PlayerId, out var candidate))
            {
                row = candidate;
                latest = block.Page.RetrievedAt;
            }
        }
        Record("cache", row == null ? "blockPlayer:miss" : "blockPlayer:hit", query.Provider);
        return row;
    }

    internal (ScoreRow Row, DateTimeOffset RetrievedAt)? FindPlayerInSelection(LeaderboardQuery selection, string playerId)
    {
        (ScoreRow Row, DateTimeOffset RetrievedAt)? match = null;
        foreach (var key in _blocks.Keys.Where(selection.SameSelection).ToArray())
        {
            var block = GetFresh(key);
            if (block == null || !block.Players.TryGetValue(playerId, out var candidate)) continue;
            if (match == null || block.Page.RetrievedAt > match.Value.RetrievedAt)
                match = (candidate, block.Page.RetrievedAt);
        }
        return match;
    }

    public void Clear(MapContext? map = null)
    {
        foreach (var key in _blocks.Keys.Where(key => map == null || key.Map.Equals(map)).ToArray())
        {
            _blocks.Remove(key);
            Record("cacheEvict", map == null ? "block:clear" : "block:refresh", key.Provider);
        }
        foreach (var key in _pending.Keys.Where(key => map == null || key.Map.Equals(map)).ToArray()) _pending.Remove(key);
    }

    internal void ClearCountry(RatingProvider provider, string owner, string country)
    {
        bool Matches(LeaderboardQuery query) => query.Provider == provider && query.Selection == LeaderboardScope.Country
            && query.PlayerId == owner && query.Country == country;
        foreach (var key in _blocks.Keys.Where(Matches).ToArray()) _blocks.Remove(key);
        foreach (var key in _pending.Keys.Where(Matches).ToArray()) _pending.Remove(key);
    }

    private Block? GetFresh(LeaderboardQuery key)
    {
        if (!_blocks.TryGetValue(key, out var block)) return null;
        if (_now() - block.Page.RetrievedAt < Lifetime) return block;
        _blocks.Remove(key);
        Record("cacheEvict", "block:ttl", key.Provider);
        return null;
    }

    private async Task<Block> FetchAsync(LeaderboardQuery query, ILeaderboardProvider provider, CancellationToken token)
    {
        var page = await provider.LoadAsync(query, token);
        token.ThrowIfCancellationRequested();
        if (!query.Equals(page.Query) || page.Rows.Count > BlockSize) throw new InvalidOperationException("Provider returned a different block.");
        if (_blocks.Count >= Capacity && !_blocks.ContainsKey(query))
        {
            var oldest = _blocks.OrderBy(pair => pair.Value.Page.RetrievedAt).First().Key;
            _blocks.Remove(oldest);
            Record("cacheEvict", "block:capacity", oldest.Provider);
        }
        var block = new Block(page);
        _blocks[query] = block;
        Record("cacheSize", "block", query.Provider);
        return block;
    }

    private void Record(string kind, string detail, RatingProvider provider) =>
        _journal?.Record(_journal.OperationMode, kind, detail, provider, value: _blocks.Count);

    internal sealed class Block
    {
        internal LeaderboardPage Page { get; }
        internal Dictionary<string, ScoreRow> Players { get; } = new(StringComparer.Ordinal);
        internal Block(LeaderboardPage page)
        {
            Page = page;
            foreach (var row in page.Rows)
                if (!Players.ContainsKey(row.Player.ProfileId)) Players.Add(row.Player.ProfileId, row);
        }
    }
}
