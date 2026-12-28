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
    internal Task<SecondaryScore?> LoadAsync(SecondaryQuery query, Func<bool> current, CancellationToken token) =>
        _provider.LoadPersonalAsync(query, token, current);
}

public enum PersonalStatus { Loading, Available, NoIdentity, NotFound, IdentityMismatch, Unsupported, Error }
public enum ScopeRankSource { VisualPage, CachedBlock, PersonalApi, EmbeddedScore }

public sealed class ScopeRank
{
    public int Position { get; }
    public ScopeRankSource Source { get; }
    public DateTimeOffset RetrievedAt { get; }
    internal int? OrdinaryPosition { get; }
    internal string? ScoreId { get; }

    internal ScopeRank(int position, ScopeRankSource source, DateTimeOffset retrievedAt, int? ordinaryPosition = null, string? scoreId = null)
    { Position = position; Source = source; RetrievedAt = retrievedAt; OrdinaryPosition = ordinaryPosition; ScoreId = scoreId; }
}

public sealed class PersonalScoreSnapshot
{
    internal EmbeddedPersonalScore? EmbeddedPersonal { get; init; }
    internal ScoreSaberRealmContext SourceRealm { get; init; }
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
    { Page = page; Status = status; Reason = reason; LocalPlayer = localPlayer; Score = score; FromPage = fromPage; FromCache = fromCache; Secondary = secondary; ScopeRank = scopeRank;
      SourceRealm = page.ScoreSaberContext; }

    internal PersonalScoreSnapshot WithSecondary(SecondaryRow? secondary) => new PersonalScoreSnapshot(
        Page, Status, Reason, LocalPlayer, Score, FromPage, FromCache, secondary, ScopeRank)
        { EmbeddedPersonal = EmbeddedPersonal, SourceRealm = SourceRealm };

    internal PersonalScoreSnapshot ForPage(LeaderboardPage page, bool fromPage, ScopeRank? scopeRank) => new(
        page, Status, fromPage ? "Your result is on this page." : FromPage ? "Your result is in the leaderboard cache." : Reason,
        LocalPlayer, Score, fromPage, FromCache, Secondary, scopeRank) { EmbeddedPersonal = EmbeddedPersonal, SourceRealm = SourceRealm };
}

// Same owner-thread contract as LeaderboardSession. No polling, and no account-link heuristics.
public sealed class PersonalScoreLoader
{
    private readonly ILocalPlayerSource _local;
    private readonly IPersonalScoreProvider _provider;
    private readonly PlayerIdentityResolver _identity = new PlayerIdentityResolver();
    private readonly Dictionary<SecondaryQuery, CachedPersonal> _cache = new();
    private readonly Dictionary<(LeaderboardQuery Selection, string Player, string? Platform, long RealmRevision), ScopeRank> _ranks = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly DiagnosticJournal? _journal;
    private readonly LeaderboardBlockCache? _blocks;
    private sealed record CachedPersonal(SecondaryScore Score, ScoreSaberRealmContext Realm);
    internal Func<MapContext, ScoreSaberRealmContext>? ActiveScoreSaberRealm { get; init; }
    internal Func<string?>? CurrentOwner { get; init; }
    internal string? Owner => CurrentOwner?.Invoke();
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
        _journal?.CacheRemoved("personal", reason, key.Provider, removed.Score.DiagnosticCacheUsage, _cache.Count);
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
            if (!HasCompatibleContext(page) || !IsCurrent(local)) return Unavailable(page, local);
            if (local == null || string.IsNullOrEmpty(local.ProfileId))
                return new PersonalScoreSnapshot(page, PersonalStatus.NoIdentity, "A reliable local player ID is unavailable.");
            if (page.Query.PlayerId is { } owner && owner != local.ProfileId)
                return new PersonalScoreSnapshot(page, PersonalStatus.IdentityMismatch, "Leaderboard owner changed.", local);
            var query = new SecondaryQuery(page.Query.Provider, page.Map, local.ProfileId);
            if (refresh) ClearRanks(page.Map);
            var known = FindScore(page, local);
            if (refresh) RemovePersonal(query, "refresh");
            var realm = PublicRealm(page);
            var cached = GetCached(query, page, realm);
            CheckCachedReference(page, local, cached);
            if (known != null) return known;
            var fromCache = cached != null;
            var score = cached?.Score;
            _journal?.Record(mode, "cache", fromCache ? "personal:hit" : "personal:miss", query.Provider, value: _cache.Count, data: fromCache && mode != BoardRunMode.Off ? score?.DiagnosticCacheUsage?.Hit() : null);
            if (!fromCache)
            {
                if (FromEmbedded(page, local) is { } embedded) return embedded;
                score = _provider is PersonalScoreProvider rest
                    ? await rest.LoadAsync(query, () => IsCurrent(local) && HasCompatibleContext(page)
                        && realm.IsCompatibleWith(PublicRealm(page)), token)
                    : await _provider.LoadAsync(query, token);
            }
            token.ThrowIfCancellationRequested();
            var current = PublicRealm(page);
            if (!IsCurrent(local) || !HasCompatibleContext(page) || !realm.IsCompatibleWith(current)) return Unavailable(page, local);
            if (fromCache) realm = cached!.Realm;
            else if (realm != current) realm = new(null, realm.Revision);
            if (score == null) return new PersonalScoreSnapshot(page, PersonalStatus.NotFound,
                "No result returned for your platform ID. Linked provider IDs may differ.", local) { SourceRealm = realm };
            if (!query.Equals(score.Query)) throw new InvalidOperationException("Personal provider returned a different query.");
            if (_identity.Match(local, score.Player).Status != IdentityMatch.ExactMatch)
                return new PersonalScoreSnapshot(page, PersonalStatus.IdentityMismatch, "Provider profile ID does not match your platform ID.", local);
            if (!LeaderboardBlockCache.IsFresh(score.RetrievedAt, _now())) return Unavailable(page, local);
            if (!fromCache)
            {
                if (realm.Realm == page.Map.Modes.ScoreSaber && CompatiblePublicPersonal(page, score)
                    && page.EmbeddedPersonal is { ScoreSaber: { } read } viewer && CanConsider(page, local, viewer))
                    read.ObserveReference(viewer.Row, score.ScoreId, score.Score);
                if (_cache.Count >= 32 && !_cache.ContainsKey(query))
                {
                    SecondaryQuery? oldest = null;
                    foreach (var entry in _cache) if (oldest == null || entry.Value.Score.RetrievedAt < _cache[oldest].Score.RetrievedAt) oldest = entry.Key;
                    if (oldest != null) RemovePersonal(oldest, "capacity");
                }
                RemovePersonal(query, "ttl");
                score.DiagnosticCacheUsage = _journal?.NewCacheUsage();
                _cache[query] = new CachedPersonal(score, realm);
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
                fromCache: fromCache, scopeRank: rank) { SourceRealm = realm };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (ProviderException error)
        { return new PersonalScoreSnapshot(page, error.Unsupported ? PersonalStatus.Unsupported : PersonalStatus.Error, error.Message, local); }
        catch { return new PersonalScoreSnapshot(page, PersonalStatus.Error, "Personal result is unavailable. Refresh to retry.", local); }
    }

    internal PersonalScoreSnapshot Rebase(LeaderboardPage page, PersonalScoreSnapshot current)
    {
        if (current.LocalPlayer is not { } local) return current.ForPage(page, false, null);
        if (!CanReuse(page, current))
            return new PersonalScoreSnapshot(page, PersonalStatus.Loading, "Loading your result.");
        var known = FindScore(page, local);
        if (page.EmbeddedPersonal?.ScoreSaber != null)
            CheckCachedReference(page, local, GetCached(new SecondaryQuery(page.Query.Provider, page.Map, local.ProfileId), page, PublicRealm(page)));
        if (known != null) return known;
        if (!CanReuse(page, current))
            return new PersonalScoreSnapshot(page, PersonalStatus.Loading, "Loading your result.");
        if (current.Status != PersonalStatus.Available && FromEmbedded(page, local) is { } embedded)
            return embedded;
        var rank = RememberRank(page, local, null, null) ?? EmbeddedRank(page, current.EmbeddedPersonal);
        return current.ForPage(page, false, rank);
    }

    internal bool CanReuse(LeaderboardPage page, PersonalScoreSnapshot snapshot) =>
        (snapshot.EmbeddedPersonal?.ScoreSaber?.Current ?? true)
        && snapshot.Page.Query.SameSelection(page.Query) && HasCompatibleContext(page) && IsCurrent(snapshot.LocalPlayer)
        && (page.Query.Provider != RatingProvider.ScoreSaber || page.Query.IsScoreSaberFriends
            || snapshot.SourceRealm.IsCompatibleWith(PublicRealm(page)) && snapshot.SourceRealm.IsCompatibleWith(page.ScoreSaberContext))
        && (snapshot.Status != PersonalStatus.Available || snapshot.Score is { } score
            && LeaderboardBlockCache.IsFresh(score.RetrievedAt, _now()))
        && (snapshot.EmbeddedPersonal is not { } candidate || snapshot.LocalPlayer is { } local
            && CanConsider(page, local, candidate) && candidate.ScoreSaber?.CanUse != false);

    internal bool IsCurrent(PlayerIdentity? player) => CurrentOwner == null || player?.ProfileId == CurrentOwner();

    internal bool HasCompatibleContext(LeaderboardPage page) => page.Query.Provider != RatingProvider.ScoreSaber
        || page.Query.IsScoreSaberFriends || ActiveScoreSaberRealm == null || page.ScoreSaberContext.IsCompatibleWith(PublicRealm(page));

    internal PersonalScoreSnapshot Unavailable(LeaderboardPage page, PlayerIdentity? player = null) =>
        new(page, PersonalStatus.Error, "Personal result is unavailable. Refresh to retry.", player);

    private ScoreSaberRealmContext PublicRealm(LeaderboardPage page) =>
        page.Query.Provider == RatingProvider.ScoreSaber ? ActiveScoreSaberRealm?.Invoke(page.Map) ?? default : default;

    private CachedPersonal? GetCached(SecondaryQuery query, LeaderboardPage page, ScoreSaberRealmContext realm) =>
        _cache.TryGetValue(query, out var saved) && LeaderboardBlockCache.IsFresh(saved.Score.RetrievedAt, _now())
        && saved.Realm.IsCompatibleWith(realm) && (page.Query.IsScoreSaberFriends
            || saved.Realm.IsCompatibleWith(page.ScoreSaberContext)) ? saved : null;

    private void CheckCachedReference(LeaderboardPage page, PlayerIdentity local, CachedPersonal? cached)
    {
        if (page.EmbeddedPersonal is not { ScoreSaber: { } proof } candidate || !CanConsider(page, local, candidate)) return;
        // Authenticated envelopes are excluded from the public block reference, including their ordinary rows.
        var row = _blocks?.FindPublicScoreSaberReference(page.Query, local.ProfileId, page.Map.Modes.ScoreSaber);
        var personal = cached != null && cached.Realm.Realm == page.Map.Modes.ScoreSaber && CompatiblePublicPersonal(page, cached.Score) ? cached.Score : null;
        if (row != null && (row.ScoreId != candidate.Row.ScoreId || row.ModifiedScore != candidate.Row.ModifiedScore))
            proof.ObserveReference(candidate.Row, row.ScoreId, row.ModifiedScore);
        else if (personal != null)
            proof.ObserveReference(candidate.Row, personal.ScoreId, personal.Score);
        else if (row != null)
            proof.ObserveReference(candidate.Row, row.ScoreId, row.ModifiedScore);
    }

    private bool CanConsider(LeaderboardPage page, PlayerIdentity local, EmbeddedPersonalScore candidate) =>
        (candidate.ScoreSaber?.Current ?? true) && candidate.AppliesTo(page, local.ProfileId, _now()) && IsCurrent(local)
        && _identity.Match(local, candidate.Row.Player).Status == IdentityMatch.ExactMatch
        && HasCompatibleContext(page);

    private static bool CompatiblePublicPersonal(LeaderboardPage page, SecondaryScore score) =>
        page.Query.Selection == LeaderboardScope.Global
        || page.Query.Selection == LeaderboardScope.Country && score.Profile?.Country == page.Query.Country;

    private PersonalScoreSnapshot? FromEmbedded(LeaderboardPage page, PlayerIdentity local)
    {
        if (page.EmbeddedPersonal is not { } candidate || !CanConsider(page, local, candidate)
            || candidate.ScoreSaber?.CanUse == false) return null;
        var rank = RememberRank(page, local, null, null) ?? EmbeddedRank(page, candidate);
        var score = RestSecondaryProvider.ConvertRow(new SecondaryQuery(page.Query.Provider, page.Map, local.ProfileId),
            candidate.Row, candidate.RetrievedAt, includeRank: candidate.ScoreSaber != null || page.Query.Selection == LeaderboardScope.Global);
        if (candidate.ScoreSaber != null && page.Ranking is RankingStatus.Unknown or RankingStatus.Unranked)
            score = score.WithPoints(null);
        _journal?.Record(_journal.OperationMode, "youCandidate", "accepted", page.Query.Provider,
            data: new { scope = page.Scope, networkPage = candidate.Selection.PageNumber });
        return new PersonalScoreSnapshot(page, PersonalStatus.Available, "Your result was included with the leaderboard.", local, score,
            scopeRank: rank) { EmbeddedPersonal = candidate };
    }

    private static ScopeRank? EmbeddedRank(LeaderboardPage page, EmbeddedPersonalScore? candidate) =>
        page.Query.Selection == LeaderboardScope.Global && candidate != null
            ? new ScopeRank(candidate.Row.Rank, ScopeRankSource.EmbeddedScore, candidate.RetrievedAt,
                candidate.Row.Rank, candidate.Row.ScoreId) : null;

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
                var rank = LeaderboardBlockCache.IsFresh(page.RetrievedAt, _now())
                    ? new ScopeRank(position, visible ? ScopeRankSource.VisualPage : ScopeRankSource.CachedBlock, page.RetrievedAt,
                        position, row.ScoreId)
                    : null;
                ScoreSaberFriendsLoader.RecordYou(_journal, row);
                return CreateFromRow(page, local, row, visible, page.RetrievedAt,
                    rank);
            }
            if (friends.CachedOwner is { } cached && LeaderboardBlockCache.IsFresh(cached.At, _now()))
            {
                ScoreSaberFriendsLoader.RecordYou(_journal, cached.Row);
                return CreateFromRow(page, local, cached.Row, false, cached.At,
                    new ScopeRank(cached.Position, ScopeRankSource.CachedBlock, cached.At, cached.Position, cached.Row.ScoreId));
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
        for (var index = 0; index < page.Rows.Count; index++)
        {
            var row = page.Rows[index];
            if (LeaderboardBlockCache.IsFresh(page.RetrievedAt, _now()) && _identity.Match(local, row.Player).Status == IdentityMatch.ExactMatch)
            {
                _journal?.Record(_journal.OperationMode, "cache", "personal:primaryPage", query.Provider, value: _cache.Count);
                _blocks?.ConfirmRow(row, "youMatch");
                return FromRow(page, local, row, page, index);
            }
        }

        if (_blocks?.FindPlayerInSelection(page.Query, local.ProfileId) is { } compatible
            && _identity.Match(local, compatible.Row.Player).Status == IdentityMatch.ExactMatch
            && compatible.Page.ScoreSaberContext.IsCompatibleWith(page.ScoreSaberContext))
        {
            _journal?.Record(_journal.OperationMode, "cache", "personal:sharedBlock", query.Provider);
            _blocks?.ConfirmRow(compatible.Row, "youMatch");
            return FromRow(page, local, compatible.Row, compatible.Page, compatible.Index);
        }

        if (_blocks?.FindPlayerWithOrigin(query, page.Query.Selection == LeaderboardScope.Global, "youCandidate") is { } indexed
            && _identity.Match(local, indexed.Row.Player).Status == IdentityMatch.ExactMatch
            && indexed.Page.ScoreSaberContext.IsCompatibleWith(page.ScoreSaberContext))
        {
            _journal?.Record(_journal.OperationMode, "cache", "personal:sharedBlock", query.Provider);
            _blocks?.ConfirmRow(indexed.Row, "youMatch");
            return CreateFromRow(page, local, indexed.Row, false, indexed.Page.RetrievedAt,
                RememberRank(page, local, null, null), indexed.Page.ScoreSaberContext);
        }
        return null;
    }

    private PersonalScoreSnapshot FromRow(LeaderboardPage page, PlayerIdentity local, ScoreRow row, LeaderboardPage origin, int index)
    {
        var visible = ReferenceEquals(page, origin);
        var position = (long)(origin.PageNumber - 1) * origin.Query.PageSize + index + 1;
        var rank = row.Rank > 0 ? new ScopeRank(row.Rank, visible ? ScopeRankSource.VisualPage : ScopeRankSource.CachedBlock,
            origin.RetrievedAt, position <= origin.Total ? (int)position : null, row.ScoreId) : null;
        return CreateFromRow(page, local, row, visible, origin.RetrievedAt, RememberRank(page, local, rank, null), origin.ScoreSaberContext);
    }

    private ScopeRank? RememberRank(LeaderboardPage page, PlayerIdentity local, ScopeRank? rowRank, ScopeRank? apiRank)
    {
        var selection = page.Query;
        if (selection.IsScoreSaberFriends) return null;
        var key = (selection.WithPage(1), local.ProfileId, local.Platform, page.ScoreSaberContext.Revision);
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

    internal bool IsFresh(ScopeRank rank) => LeaderboardBlockCache.IsFresh(rank.RetrievedAt, _now());

    private static ScopeRank? GlobalApiRank(LeaderboardPage page, SecondaryScore score) =>
        page.Query.Selection == LeaderboardScope.Global && score.Rank is > 0
            ? new ScopeRank(score.Rank.Value, ScopeRankSource.PersonalApi, score.RetrievedAt, score.Rank.Value, score.ScoreId) : null;

    private static PersonalScoreSnapshot CreateFromRow(LeaderboardPage page, PlayerIdentity local, ScoreRow row,
        bool fromPage, DateTimeOffset retrievedAt, ScopeRank? scopeRank, ScoreSaberRealmContext? sourceRealm = null)
    {
        var query = new SecondaryQuery(page.Query.Provider, page.Map, local.ProfileId);
        var score = RestSecondaryProvider.ConvertRow(query, row, retrievedAt);
        return new PersonalScoreSnapshot(page, PersonalStatus.Available,
            fromPage ? "Your result is on this page." : "Your result is in the leaderboard cache.", local, score, fromPage, scopeRank: scopeRank)
            { SourceRealm = sourceRealm ?? page.ScoreSaberContext };
    }
}
