using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

public interface ILocalPlayerSource
{
    Task<PlayerIdentity?> GetAsync(CancellationToken cancellationToken);
}

public interface IPersonalScoreProvider
{
    Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken cancellationToken);
}

public sealed class PersonalScoreProvider : IPersonalScoreProvider
{
    private readonly RestSecondaryProvider _provider;
    public PersonalScoreProvider(RestSecondaryProvider provider) => _provider = provider;
    public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) => _provider.LoadPersonalAsync(query, token);
}

public enum PersonalStatus { Loading, Available, NoIdentity, NotFound, IdentityMismatch, Unsupported, Error }
public enum ScopeRankSource { VisualPage, CachedBlock, PersonalApi }

public sealed class ScopeRank
{
    public int Position { get; }
    public ScopeRankSource Source { get; }
    public DateTimeOffset RetrievedAt { get; }

    internal ScopeRank(int position, ScopeRankSource source, DateTimeOffset retrievedAt)
    { Position = position; Source = source; RetrievedAt = retrievedAt; }
}

public sealed class PersonalScoreSnapshot
{
    public LeaderboardPage Page { get; }
    public PersonalStatus Status { get; }
    public PlayerIdentity? LocalPlayer { get; }
    public SecondaryScore? Score { get; }
    public string Reason { get; }
    public bool FromPage { get; }
    public bool FromCache { get; }
    public SecondaryRow? Secondary { get; }
    public ScopeRank? ScopeRank { get; }
    public PersonalScoreSnapshot(LeaderboardPage page, PersonalStatus status, string reason, PlayerIdentity? localPlayer = null,
        SecondaryScore? score = null, bool fromPage = false, bool fromCache = false, SecondaryRow? secondary = null, ScopeRank? scopeRank = null)
    { Page = page; Status = status; Reason = reason; LocalPlayer = localPlayer; Score = score; FromPage = fromPage; FromCache = fromCache; Secondary = secondary; ScopeRank = scopeRank; }

    internal PersonalScoreSnapshot WithSecondary(SecondaryRow secondary) => new PersonalScoreSnapshot(
        Page, Status, Reason, LocalPlayer, Score, FromPage, FromCache, secondary, ScopeRank);

    internal PersonalScoreSnapshot ForPage(LeaderboardPage page, bool fromPage, ScopeRank? scopeRank) => new(
        page, Status, fromPage ? "Your result is on this page." : FromPage ? "Your result is in the leaderboard cache." : Reason,
        LocalPlayer, Score, fromPage, FromCache, Secondary, scopeRank);
}

// Same owner-thread contract as LeaderboardSession. No polling, and no account-link heuristics.
public sealed class PersonalScoreLoader
{
    private readonly ILocalPlayerSource _local;
    private readonly IPersonalScoreProvider _provider;
    private readonly PlayerIdentityResolver _identity = new PlayerIdentityResolver();
    private readonly Dictionary<SecondaryQuery, SecondaryScore> _cache = new Dictionary<SecondaryQuery, SecondaryScore>();
    private readonly Dictionary<(LeaderboardQuery Selection, string Player, string? Platform), ScopeRank> _ranks = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly DiagnosticJournal? _journal;
    private readonly LeaderboardBlockCache? _blocks;
    public int CacheCount => _cache.Count;
    public PersonalScoreLoader(ILocalPlayerSource local, IPersonalScoreProvider provider, Func<DateTimeOffset>? now = null,
        DiagnosticJournal? journal = null, LeaderboardBlockCache? blocks = null)
    { _local = local; _provider = provider; _now = now ?? (() => DateTimeOffset.UtcNow); _journal = journal; _blocks = blocks; }
    public void ClearCache()
    {
        if (_journal == null) _cache.Clear();
        else foreach (var key in _cache.Keys.ToArray()) RemovePersonal(key, "clear");
        _ranks.Clear();
    }

    private void RemovePersonal(SecondaryQuery key, string reason)
    {
        if (!_cache.TryGetValue(key, out var removed)) return;
        _cache.Remove(key);
        _journal?.CacheRemoved("personal", reason, key.Provider, removed.DiagnosticCacheUsage, _cache.Count);
    }

    internal void ClearRanks(MapContext map)
    {
        foreach (var key in _ranks.Keys.Where(key => key.Selection.Map.Equals(map)).ToArray()) _ranks.Remove(key);
    }
    internal void ClearScoreSaberCache(MapContext map)
    {
        foreach (var key in _cache.Keys.Where(key => key.Provider == RatingProvider.ScoreSaber && key.Map.Equals(map)).ToArray())
            RemovePersonal(key, "refresh");
    }

    public async Task<PersonalScoreSnapshot> LoadAsync(LeaderboardPage page, bool refresh, CancellationToken token)
    {
        PlayerIdentity? local = null;
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        try
        {
            local = await _local.GetAsync(token);
            token.ThrowIfCancellationRequested();
            if (local == null || string.IsNullOrEmpty(local.ProfileId))
                return new PersonalScoreSnapshot(page, PersonalStatus.NoIdentity, "A reliable local player ID is unavailable.");
            var query = new SecondaryQuery(page.Query.Provider, page.Map, local.ProfileId);
            if (refresh) ClearRanks(page.Map);
            var known = FindScore(page, local);
            if (known != null) return known;
            if (refresh) RemovePersonal(query, "refresh");
            var fromCache = _cache.TryGetValue(query, out var score) && _now() - score.RetrievedAt < TimeSpan.FromMinutes(2);
            _journal?.Record(mode, "cache", fromCache ? "personal:hit" : "personal:miss", query.Provider, value: _cache.Count, data: fromCache && mode != BoardRunMode.Off ? score?.DiagnosticCacheUsage?.Hit() : null);
            if (!fromCache) score = await _provider.LoadAsync(query, token);
            token.ThrowIfCancellationRequested();
            if (score == null) return new PersonalScoreSnapshot(page, PersonalStatus.NotFound,
                "No result returned for your platform ID. Linked provider IDs may differ.", local);
            if (!query.Equals(score.Query)) throw new InvalidOperationException("Personal provider returned a different query.");
            if (_identity.Match(local, score.Player).Status != IdentityMatch.ExactMatch)
                return new PersonalScoreSnapshot(page, PersonalStatus.IdentityMismatch, "Provider profile ID does not match your platform ID.", local);
            if (!fromCache)
            {
                if (_cache.Count >= 32 && !_cache.ContainsKey(query))
                {
                    SecondaryQuery? oldest = null;
                    foreach (var entry in _cache) if (oldest == null || entry.Value.RetrievedAt < _cache[oldest].RetrievedAt) oldest = entry.Key;
                    if (oldest != null) RemovePersonal(oldest, "capacity");
                }
                RemovePersonal(query, "ttl");
                score.DiagnosticCacheUsage = _journal?.NewCacheUsage();
                _cache[query] = score;
            }
            // BL raw personal score lacks withPp. Reuse the primary page's known lack of applicable PP conservatively.
            if (page.Query.Provider == RatingProvider.BeatLeader && page.Rows.Count > 0)
            {
                var hasPp = false;
                foreach (var row in page.Rows) if (row.Pp.HasValue) { hasPp = true; break; }
                if (!hasPp) score = score.WithPoints(null);
            }
            var rank = RememberRank(page, local, null, GlobalApiRank(page, score));
            return new PersonalScoreSnapshot(page, PersonalStatus.Available, "Actual personal result.", local, score,
                fromCache: fromCache, scopeRank: rank);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (ProviderException error)
        { return new PersonalScoreSnapshot(page, error.Unsupported ? PersonalStatus.Unsupported : PersonalStatus.Error, error.Message, local); }
        catch { return new PersonalScoreSnapshot(page, PersonalStatus.Error, "Personal result is unavailable. Refresh to retry.", local); }
    }

    internal PersonalScoreSnapshot Rebase(LeaderboardPage page, PersonalScoreSnapshot current)
    {
        if (current.LocalPlayer is not { } local) return current.ForPage(page, false, null);
        var known = FindScore(page, local);
        if (known != null) return known;
        return current.ForPage(page, false, RememberRank(page, local, null, null));
    }

    private PersonalScoreSnapshot? FindScore(LeaderboardPage page, PlayerIdentity local)
    {
        if (page.Friends is { } friends)
        {
            if (page.Query.PlayerId != local.ProfileId)
                return new PersonalScoreSnapshot(page, PersonalStatus.IdentityMismatch, "ScoreSaber Friends owner changed.", local);
            for (var index = 0; index < friends.KnownRows.Count; index++)
            {
                var row = friends.KnownRows[index];
                if (_identity.Match(local, row.Player).Status != IdentityMatch.ExactMatch) continue;
                var position = friends.KnownOffset + index + 1;
                var visible = position > friends.Offset && position <= friends.Offset + page.Rows.Count;
                var rank = _now() - page.RetrievedAt < LeaderboardBlockCache.Lifetime
                    ? new ScopeRank(position, visible ? ScopeRankSource.VisualPage : ScopeRankSource.CachedBlock, page.RetrievedAt)
                    : null;
                ScoreSaberFriendsLoader.RecordYou(_journal, row);
                return CreateFromRow(page, local, row, visible, page.RetrievedAt,
                    rank);
            }
            if (friends.CachedOwner is { } cached && _now() - cached.At < LeaderboardBlockCache.Lifetime)
            {
                ScoreSaberFriendsLoader.RecordYou(_journal, cached.Row);
                return CreateFromRow(page, local, cached.Row, false, cached.At,
                    new ScopeRank(cached.Position, ScopeRankSource.CachedBlock, cached.At));
            }
            if (friends.Complete)
            {
                var excluded = friends.UnfilteredRows?.FirstOrDefault(row => row.Player.ProfileId == local.ProfileId);
                if (excluded != null) ScoreSaberFriendsLoader.RecordYou(_journal, excluded);
                return excluded == null
                    ? new PersonalScoreSnapshot(page, PersonalStatus.NotFound, "No result in the complete Friends selection.", local)
                    : CreateFromRow(page, local, excluded, false, page.RetrievedAt, null);
            }
        }
        var query = new SecondaryQuery(page.Query.Provider, page.Map, local.ProfileId);
        foreach (var row in page.Rows)
            if (_identity.Match(local, row.Player).Status == IdentityMatch.ExactMatch)
            {
                _journal?.Record(_journal.OperationMode, "cache", "personal:primaryPage", query.Provider, value: _cache.Count);
                _blocks?.ConfirmRow(row, "youMatch");
                return FromRow(page, local, row, ScopeRankSource.VisualPage, page.RetrievedAt);
            }

        if (_blocks?.FindPlayerInSelection(page.Query, local.ProfileId) is { } compatible
            && _identity.Match(local, compatible.Row.Player).Status == IdentityMatch.ExactMatch)
        {
            _journal?.Record(_journal.OperationMode, "cache", "personal:sharedBlock", query.Provider);
            _blocks?.ConfirmRow(compatible.Row, "youMatch");
            return FromRow(page, local, compatible.Row, ScopeRankSource.CachedBlock, compatible.RetrievedAt);
        }

        if (_blocks?.FindPlayer(query, page.Query.Selection == LeaderboardScope.Global, "youCandidate") is { } indexed
            && _identity.Match(local, indexed.Player).Status == IdentityMatch.ExactMatch)
        {
            _journal?.Record(_journal.OperationMode, "cache", "personal:sharedBlock", query.Provider);
            _blocks?.ConfirmRow(indexed, "youMatch");
            return CreateFromRow(page, local, indexed, false, null, RememberRank(page, local, null, null));
        }
        return null;
    }

    private PersonalScoreSnapshot FromRow(LeaderboardPage page, PlayerIdentity local, ScoreRow row,
        ScopeRankSource source, DateTimeOffset retrievedAt)
    {
        var rank = row.Rank > 0 ? new ScopeRank(row.Rank, source, retrievedAt) : null;
        return CreateFromRow(page, local, row, source == ScopeRankSource.VisualPage, retrievedAt, RememberRank(page, local, rank, null));
    }

    private ScopeRank? RememberRank(LeaderboardPage page, PlayerIdentity local, ScopeRank? rowRank, ScopeRank? apiRank)
    {
        var selection = page.Query;
        if (selection.IsScoreSaberFriends) return null;
        var key = (selection.WithPage(1), local.ProfileId, local.Platform);
        _ranks.TryGetValue(key, out var saved);
        if (saved != null && !IsFresh(saved)) { _ranks.Remove(key); saved = null; }
        if (rowRank != null && !IsFresh(rowRank)) rowRank = null;
        var latest = rowRank != null && (saved == null || rowRank.RetrievedAt >= saved.RetrievedAt) ? rowRank : saved;
        if (latest == null && apiRank != null && IsFresh(apiRank)) latest = apiRank;
        if (latest != null && !ReferenceEquals(latest, saved))
        {
            if (_ranks.Count >= 32 && !_ranks.ContainsKey(key))
                _ranks.Remove(_ranks.OrderBy(entry => entry.Value.RetrievedAt).First().Key);
            _ranks[key] = latest;
        }
        return latest;
    }

    private bool IsFresh(ScopeRank rank) => _now() - rank.RetrievedAt < LeaderboardBlockCache.Lifetime;

    private static ScopeRank? GlobalApiRank(LeaderboardPage page, SecondaryScore score) =>
        page.Query.Selection == LeaderboardScope.Global && score.Rank is > 0
            ? new ScopeRank(score.Rank.Value, ScopeRankSource.PersonalApi, score.RetrievedAt) : null;

    private static PersonalScoreSnapshot CreateFromRow(LeaderboardPage page, PlayerIdentity local, ScoreRow row,
        bool fromPage, DateTimeOffset? retrievedAt, ScopeRank? scopeRank)
    {
        var query = new SecondaryQuery(page.Query.Provider, page.Map, local.ProfileId);
        var score = new SecondaryScore(query, row.Player, row.ScoreId, row.ModifiedScore, row.Accuracy, row.Pp, row.Timeset,
            row.Modifiers, rank: row.Rank, hasScoreSaberReplay: row.HasScoreSaberReplay, retrievedAt: retrievedAt ?? page.RetrievedAt,
            playDetails: row.PlayDetails, profile: row.Profile, matchFields: row.MatchFields,
            beatLeaderReplayUri: row.BeatLeaderReplayUri, replayLinkError: row.ReplayLinkError);
        return new PersonalScoreSnapshot(page, PersonalStatus.Available,
            fromPage ? "Your result is on this page." : "Your result is in the leaderboard cache.", local, score, fromPage, scopeRank: scopeRank);
    }
}
