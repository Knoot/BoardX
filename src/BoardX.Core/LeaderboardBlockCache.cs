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
    private readonly Dictionary<LeaderboardQuery, (Task<Block> Load, CancellationToken Token, ScoreSaberRealmContext Realm)> _pending = new();
    private readonly DiagnosticJournal? _journal;
    private readonly Func<DateTimeOffset> _now;
    internal Func<MapContext, ScoreSaberRealmContext>? ActiveScoreSaberRealm { get; init; }

    public LeaderboardBlockCache(DiagnosticJournal? journal = null, Func<DateTimeOffset>? now = null)
    { _journal = journal; _now = now ?? (() => DateTimeOffset.UtcNow); }

    public int Count => _blocks.Count;
    internal static int BlockNumber(int rank) => (rank - 1) / BlockSize + 1;
    internal static bool IsFresh(DateTimeOffset retrievedAt, DateTimeOffset now) =>
        retrievedAt <= now && now - retrievedAt < Lifetime;

    internal bool HasCompatibleContext(LeaderboardPage page) => page.Query.Provider != RatingProvider.ScoreSaber
        || page.Query.IsScoreSaberFriends || ActiveScoreSaberRealm == null
        || page.ScoreSaberContext.IsCompatibleWith(ActiveScoreSaberRealm(page.Map));

    internal async Task<LeaderboardPage> LoadVisualAsync(LeaderboardQuery query, ILeaderboardProvider provider, CancellationToken token)
    {
        var block = await LoadAsync(ForVisual(query), provider, token);
        return Slice(query, block.Page);
    }

    internal LeaderboardPage? TryLoadVisual(LeaderboardQuery query)
    {
        var block = GetFresh(ForVisual(query));
        if (block == null) return null;
        RecordReuse(block, "block:visualReuse");
        return Slice(query, block.Page);
    }

    private static LeaderboardQuery ForVisual(LeaderboardQuery query) =>
        new(query.Provider, query.Map, (int)(VisualOffset(query) / BlockSize + 1), query.Selection, query.Country, query.PlayerId, BlockSize);

    private static long VisualOffset(LeaderboardQuery query) => (long)(query.PageNumber - 1) * query.PageSize;

    private static LeaderboardPage Slice(LeaderboardQuery query, LeaderboardPage page)
    {
        var offset = VisualOffset(query);
        return new LeaderboardPage(query, page.Rows.Skip((int)(offset % BlockSize)).Take(query.PageSize).ToArray(),
            page.Total, page.RetrievedAt, page.Ranking, page.Metadata, page.BeatLeaderStars, page.BeatLeaderStatus)
        {
            DiagnosticBlock = page.DiagnosticBlock, EmbeddedPersonal = page.EmbeddedPersonal,
            ScoreSaberContext = page.ScoreSaberContext, AuthenticatedScores = page.AuthenticatedScores
        };
    }

    internal async Task<Block> LoadAsync(LeaderboardQuery query, ILeaderboardProvider provider, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (GetFresh(query) is { } cached)
        {
            RecordReuse(cached, "block:hit");
            return cached;
        }
        var realm = query.Provider == RatingProvider.ScoreSaber ? ActiveScoreSaberRealm?.Invoke(query.Map) ?? default : default;
        if (!_pending.TryGetValue(query, out var operation) || operation.Token.IsCancellationRequested
            || !operation.Realm.IsCompatibleWith(realm))
        {
            Record("cache", "block:miss", query.Provider);
            operation = (FetchAsync(query, provider, token), token, realm);
            _pending[query] = operation;
        }
        else Record("cache", "block:deduplicated", query.Provider);
        try
        {
            var block = await operation.Load;
            token.ThrowIfCancellationRequested();
            if (!HasCompatibleContext(block.Page)) throw new ProviderException("ScoreSaber realm changed during the score request.");
            return block;
        }
        finally
        {
            if (_pending.TryGetValue(query, out var current) && ReferenceEquals(current.Load, operation.Load))
                _pending.Remove(query);
        }
    }

    internal ScoreRow? FindPlayer(SecondaryQuery query, bool requireGlobalPosition = false, string purpose = "enrichmentCandidate") =>
        FindPlayerWithOrigin(query, requireGlobalPosition, purpose)?.Row;

    internal (ScoreRow Row, LeaderboardPage Page)? FindPlayerWithOrigin(SecondaryQuery query, bool requireGlobalPosition, string purpose)
    {
        ScoreRow? row = null;
        var latest = DateTimeOffset.MinValue;
        Block? selected = null;
        foreach (var key in _blocks.Keys.Where(key => key.Provider == query.Provider && key.Map.Equals(query.Map)
            && key.Context == query.Context && (!requireGlobalPosition || key.Selection == LeaderboardScope.Global)).ToArray())
        {
            var block = GetFresh(key);
            if (block != null && block.Page.RetrievedAt >= latest && block.Players.TryGetValue(query.PlayerId, out var candidate))
            {
                row = candidate;
                selected = block;
                latest = block.Page.RetrievedAt;
            }
        }
        if (selected != null && row != null) Use(selected, row, purpose);
        Record("cache", row == null ? "blockPlayer:miss" : "blockPlayer:hit", query.Provider);
        return row != null && selected != null ? (row, selected.Page) : null;
    }

    internal (ScoreRow Row, LeaderboardPage Page, int Index)? FindPlayerInSelection(LeaderboardQuery selection, string playerId)
    {
        (ScoreRow Row, LeaderboardPage Page)? match = null;
        Block? selected = null;
        foreach (var key in _blocks.Keys.Where(selection.SameSelection).ToArray())
        {
            var block = GetFresh(key);
            if (block == null || !block.Players.TryGetValue(playerId, out var candidate)) continue;
            if (match == null || block.Page.RetrievedAt > match.Value.Page.RetrievedAt)
                { match = (candidate, block.Page); selected = block; }
        }
        if (selected == null || match is not { } found) return null;
        for (var index = 0; index < found.Page.Rows.Count; index++)
        {
            if (!ReferenceEquals(found.Page.Rows[index], found.Row)) continue;
            Use(selected, found.Row, "youCandidate");
            return (found.Row, found.Page, index);
        }
        return null;
    }

    internal bool ConflictsWithPosition(LeaderboardPage page, int position, SecondaryScore score, DateTimeOffset now)
    {
        var query = page.Query;
        var destination = query.WithPage((position - 1) / query.PageSize + 1);
        if (!_blocks.TryGetValue(ForVisual(destination), out var block) || !IsFresh(block.Page.RetrievedAt, now)
            || !block.Page.ScoreSaberContext.IsCompatibleWith(page.ScoreSaberContext))
            return false;
        var index = (position - 1) % BlockSize;
        return index >= block.Page.Rows.Count || block.Page.Rows[index].Player.ProfileId != score.Player.ProfileId
            || block.Page.Rows[index].ScoreId != score.ScoreId;
    }

    internal ScoreRow? FindPublicScoreSaberReference(LeaderboardQuery selection, string owner, int realm)
    {
        ScoreRow? result = null;
        var latest = DateTimeOffset.MinValue;
        foreach (var key in _blocks.Keys.Where(selection.SameSelection).ToArray())
        {
            var block = GetFresh(key);
            if (block == null || block.Page.AuthenticatedScores || block.Page.ScoreSaberRealm != realm
                || block.Page.RetrievedAt < latest || !block.Players.TryGetValue(owner, out var row)) continue;
            result = row;
            latest = block.Page.RetrievedAt;
        }
        return result;
    }

    public void Clear(MapContext? map = null)
    {
        foreach (var key in _blocks.Keys.Where(key => map == null || key.Map.SameDifficulty(map)).ToArray())
        {
            End(_blocks[key], map == null ? "clear" : "refresh");
            _blocks.Remove(key);
            Record("cacheEvict", map == null ? "block:clear" : "block:refresh", key.Provider);
        }
        foreach (var key in _pending.Keys.Where(key => map == null || key.Map.SameDifficulty(map)).ToArray()) _pending.Remove(key);
    }

    internal void ClearCountry(RatingProvider provider, string owner, string country)
    {
        bool Matches(LeaderboardQuery query) => query.Provider == provider && query.Selection == LeaderboardScope.Country
            && query.PlayerId == owner && query.Country == country;
        foreach (var key in _blocks.Keys.Where(Matches).ToArray()) { End(_blocks[key], "contextChange"); _blocks.Remove(key); }
        foreach (var key in _pending.Keys.Where(Matches).ToArray()) _pending.Remove(key);
    }

    internal void ClearBeatLeaderFollowing(string owner)
    {
        bool Matches(LeaderboardQuery query) => query.Provider == RatingProvider.BeatLeader
            && query.Selection == LeaderboardScope.Following && query.PlayerId == owner;
        foreach (var key in _blocks.Keys.Where(Matches).ToArray())
        {
            End(_blocks[key], "contextChange");
            _blocks.Remove(key);
        }
        foreach (var key in _pending.Keys.Where(Matches).ToArray()) _pending.Remove(key);
    }

    private Block? GetFresh(LeaderboardQuery key)
    {
        if (!_blocks.TryGetValue(key, out var block)) return null;
        var context = HasCompatibleContext(block.Page);
        if (context && IsFresh(block.Page.RetrievedAt, _now())) return block;
        var reason = context ? "ttl" : "contextChange";
        End(block, reason);
        _blocks.Remove(key);
        Record("cacheEvict", "block:" + reason, key.Provider);
        return null;
    }

    private async Task<Block> FetchAsync(LeaderboardQuery query, ILeaderboardProvider provider, CancellationToken token)
    {
        var started = _journal?.OperationMode != BoardRunMode.Off && _journal != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var page = await provider.LoadAsync(query, token);
        token.ThrowIfCancellationRequested();
        if (!HasCompatibleContext(page)) throw new ProviderException("ScoreSaber realm changed during the score request.");
        if (!query.Equals(page.Query) || page.Rows.Count > BlockSize) throw new InvalidOperationException("Provider returned a different block.");
        if (_blocks.Count >= Capacity && !_blocks.ContainsKey(query))
        {
            var oldest = _blocks.OrderBy(pair => pair.Value.Page.RetrievedAt).First().Key;
            End(_blocks[oldest], "capacity");
            _blocks.Remove(oldest);
            Record("cacheEvict", "block:capacity", oldest.Provider);
        }
        var block = new Block(page);
        if (_blocks.TryGetValue(query, out var replaced)) End(replaced, "replaced");
        if (started != 0 && _journal != null)
        {
            page.DiagnosticBlock = _journal.NextId();
            block.Started = System.Diagnostics.Stopwatch.GetTimestamp();
            block.DiagnosticMode = _journal.OperationMode;
            _journal.Record(_journal.OperationMode, "block", "created", query.Provider, DiagnosticJournal.Milliseconds(started),
                value: page.Rows.Count, data: new { block = page.DiagnosticBlock, scope = query.Scope, networkPage = query.PageNumber,
                    requested = query.PageSize, first = (long)(query.PageNumber - 1) * query.PageSize + 1,
                    last = (long)query.PageNumber * query.PageSize, visualPages = (page.Rows.Count + 9) / 10,
                    request = page.DiagnosticRequest, bodyBytes = page.DiagnosticBytes, httpMs = page.DiagnosticHttpMs,
                    deserializeMs = page.DiagnosticParseMs });
        }
        _blocks[query] = block;
        Record("cacheSize", "block", query.Provider);
        return block;
    }

    internal void RecordVisual(LeaderboardPage page, bool visible, bool handoff = false)
    {
        if (!visible || page.DiagnosticBlock == 0 || _journal == null) return;
        var mode = _journal.Mode;
        if (mode == BoardRunMode.Off) return;
        var id = page.DiagnosticBlock;
        if (_blocks.TryGetValue(ForVisual(page.Query), out var block) && block.Page.DiagnosticBlock == id)
        {
            block.Displayed ??= new HashSet<int>();
            block.Displayed.Add(page.PageNumber);
            ++block.Displays;
            block.VisualRows ??= new HashSet<int>();
            var first = (int)(VisualOffset(page.Query) % BlockSize);
            for (var i = 0; i < page.Rows.Count; ++i) block.VisualRows.Add(first + i);
        }
        _journal.Record(mode, "block", handoff ? "handoffDisplay" : "display", page.Query.Provider, value: page.Rows.Count,
            data: new { block = id, visualPage = page.PageNumber, visualSize = page.Query.PageSize });
    }

    private void Use(Block block, ScoreRow row, string purpose)
    {
        if (block.Page.DiagnosticBlock == 0 || _journal == null || _journal.OperationMode == BoardRunMode.Off) return;
        for (var i = 0; i < block.Page.Rows.Count; ++i)
            if (ReferenceEquals(row, block.Page.Rows[i]))
            {
                if (!purpose.EndsWith("Candidate", StringComparison.Ordinal)) (block.InternalRows ??= new HashSet<int>()).Add(i);
                _journal.Record(_journal.OperationMode, "block", purpose, block.Page.Query.Provider,
                    data: new { block = block.Page.DiagnosticBlock, index = i });
                break;
            }
    }

    internal void ConfirmRow(ScoreRow row, string purpose)
    {
        if (_journal == null || _journal.OperationMode == BoardRunMode.Off) return;
        foreach (var block in _blocks.Values)
            if (block.Players.TryGetValue(row.Player.ProfileId, out var candidate) && ReferenceEquals(candidate, row))
            {
                Use(block, row, purpose);
                return;
            }
    }

    internal void LinkScore(SecondaryScore score, ScoreRow row, Block? origin = null)
    {
        if (_journal == null || _journal.OperationMode == BoardRunMode.Off) return;
        var block = origin ?? _blocks.Values.FirstOrDefault(item => item.Players.TryGetValue(row.Player.ProfileId, out var candidate)
            && ReferenceEquals(candidate, row));
        if (block == null || block.Page.DiagnosticBlock == 0) return;
        for (var i = 0; i < block.Page.Rows.Count; ++i)
            if (ReferenceEquals(block.Page.Rows[i], row))
            {
                score.DiagnosticBlock = block.Page.DiagnosticBlock;
                score.DiagnosticIndex = i;
                return;
            }
    }

    internal void ConfirmScore(SecondaryScore score, string purpose)
    {
        if (score.DiagnosticBlock == 0 || _journal == null || _journal.OperationMode == BoardRunMode.Off) return;
        var block = _blocks.Values.FirstOrDefault(item => item.Page.DiagnosticBlock == score.DiagnosticBlock);
        if (block != null) (block.InternalRows ??= new HashSet<int>()).Add(score.DiagnosticIndex);
        _journal.Record(_journal.OperationMode, "block", purpose, score.Query.Provider,
            data: new { block = score.DiagnosticBlock, index = score.DiagnosticIndex });
    }

    internal void RecordIndex(Block block)
    {
        if (block.Page.DiagnosticBlock == 0 || _journal == null || _journal.OperationMode == BoardRunMode.Off) return;
        _journal.Record(_journal.OperationMode, "block", "enrichmentIndex", block.Page.Query.Provider,
            value: block.Page.Rows.Count(row => row.Pp.HasValue), data: new { block = block.Page.DiagnosticBlock });
    }

    private void End(Block block, string reason)
    {
        if (block.Page.DiagnosticBlock == 0 || _journal == null) return;
        var mode = _journal.OperationMode;
        if (mode == BoardRunMode.Off) mode = block.DiagnosticMode;
        var internalOnly = block.InternalRows?.Count(i => block.VisualRows?.Contains(i) != true) ?? 0;
        _journal.EndBlock(mode, block.Page.Query.Provider, block.Page.DiagnosticBlock, reason, DiagnosticJournal.Milliseconds(block.Started),
            block.Displayed?.Count ?? 0, block.Displays, block.Reuses, (block.VisualRows?.Count ?? 0) + internalOnly, internalOnly);
    }

    private void RecordReuse(Block block, string detail)
    {
        if (_journal == null || _journal.OperationMode == BoardRunMode.Off) return;
        ++block.Reuses;
        _journal.Record(_journal.OperationMode, "cache", detail, block.Page.Query.Provider, value: _blocks.Count,
            data: block.Page.DiagnosticBlock == 0 ? null : new { block = block.Page.DiagnosticBlock,
                ageMs = DiagnosticJournal.Milliseconds(block.Started), uses = block.Reuses });
    }

    private void Record(string kind, string detail, RatingProvider provider) =>
        _journal?.Record(_journal.OperationMode, kind, detail, provider, value: _blocks.Count);

    internal sealed class Block
    {
        internal LeaderboardPage Page { get; }
        internal long Started;
        internal BoardRunMode DiagnosticMode;
        internal HashSet<int>? Displayed, VisualRows, InternalRows;
        internal int Displays, Reuses;
        internal Dictionary<string, ScoreRow> Players { get; } = new(StringComparer.Ordinal);
        internal Block(LeaderboardPage page)
        {
            Page = page;
            foreach (var row in page.Rows)
                if (!Players.ContainsKey(row.Player.ProfileId)) Players.Add(row.Player.ProfileId, row);
        }
    }
}
