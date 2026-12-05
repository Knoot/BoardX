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
    public PersonalScoreSnapshot(LeaderboardPage page, PersonalStatus status, string reason, PlayerIdentity? localPlayer = null,
        SecondaryScore? score = null, bool fromPage = false, bool fromCache = false, SecondaryRow? secondary = null)
    { Page = page; Status = status; Reason = reason; LocalPlayer = localPlayer; Score = score; FromPage = fromPage; FromCache = fromCache; Secondary = secondary; }

    internal PersonalScoreSnapshot WithSecondary(SecondaryRow secondary) => new PersonalScoreSnapshot(
        Page, Status, Reason, LocalPlayer, Score, FromPage, FromCache, secondary);

    internal PersonalScoreSnapshot ForPage(LeaderboardPage page, bool fromPage) => new(
        page, Status, fromPage ? "Your result is on this page." : FromPage ? "Your result is in the leaderboard cache." : Reason,
        LocalPlayer, Score, fromPage, FromCache, Secondary);
}

// Same owner-thread contract as LeaderboardSession. No polling, and no account-link heuristics.
public sealed class PersonalScoreLoader
{
    private readonly ILocalPlayerSource _local;
    private readonly IPersonalScoreProvider _provider;
    private readonly PlayerIdentityResolver _identity = new PlayerIdentityResolver();
    private readonly Dictionary<SecondaryQuery, SecondaryScore> _cache = new Dictionary<SecondaryQuery, SecondaryScore>();
    private readonly Func<DateTimeOffset> _now;
    private readonly DiagnosticJournal? _journal;
    private readonly LeaderboardBlockCache? _blocks;
    public int CacheCount => _cache.Count;
    public PersonalScoreLoader(ILocalPlayerSource local, IPersonalScoreProvider provider, Func<DateTimeOffset>? now = null,
        DiagnosticJournal? journal = null, LeaderboardBlockCache? blocks = null)
    { _local = local; _provider = provider; _now = now ?? (() => DateTimeOffset.UtcNow); _journal = journal; _blocks = blocks; }
    public void ClearCache() => _cache.Clear();
    internal void ClearScoreSaberCache(MapContext map)
    {
        foreach (var key in _cache.Keys.Where(key => key.Provider == RatingProvider.ScoreSaber && key.Map.Equals(map)).ToArray())
            _cache.Remove(key);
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
            foreach (var row in page.Rows)
                if (_identity.Match(local, row.Player).Status == IdentityMatch.ExactMatch)
                {
                    _journal?.Record(mode, "cache", "personal:primaryPage", query.Provider, value: _cache.Count);
                    return new PersonalScoreSnapshot(page, PersonalStatus.Available, "Your result is on this page.", local,
                        new SecondaryScore(query, row.Player, row.ScoreId, row.ModifiedScore, row.Accuracy, row.Pp, row.Timeset, row.Modifiers,
                            rank: row.Rank, retrievedAt: page.RetrievedAt, playDetails: row.PlayDetails), fromPage: true);
                }
            if (_blocks?.FindPlayer(query, page.Query.Selection == LeaderboardScope.Global) is { } indexed
                && _identity.Match(local, indexed.Player).Status == IdentityMatch.ExactMatch)
            {
                _journal?.Record(mode, "cache", "personal:sharedBlock", query.Provider);
                return FromRow(page, local, indexed, false);
            }
            if (refresh) _cache.Remove(query);
            var fromCache = _cache.TryGetValue(query, out var score) && _now() - score.RetrievedAt < TimeSpan.FromMinutes(2);
            _journal?.Record(mode, "cache", fromCache ? "personal:hit" : "personal:miss", query.Provider, value: _cache.Count);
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
                    if (oldest != null) _cache.Remove(oldest);
                }
                _cache[query] = score;
            }
            // BL raw personal score lacks withPp. Reuse the primary page's known lack of applicable PP conservatively.
            if (page.Query.Provider == RatingProvider.BeatLeader && page.Rows.Count > 0)
            {
                var hasPp = false;
                foreach (var row in page.Rows) if (row.Pp.HasValue) { hasPp = true; break; }
                if (!hasPp) score = score.WithPoints(null);
            }
            return new PersonalScoreSnapshot(page, PersonalStatus.Available, "Actual personal result.", local, score, fromCache: fromCache);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (ProviderException error)
        { return new PersonalScoreSnapshot(page, error.Unsupported ? PersonalStatus.Unsupported : PersonalStatus.Error, error.Message, local); }
        catch { return new PersonalScoreSnapshot(page, PersonalStatus.Error, "Personal result is unavailable. Refresh to retry.", local); }
    }

    internal PersonalScoreSnapshot Rebase(LeaderboardPage page, PersonalScoreSnapshot current)
    {
        if (current.LocalPlayer is not { } local) return current.ForPage(page, false);
        foreach (var row in page.Rows)
            if (_identity.Match(local, row.Player).Status == IdentityMatch.ExactMatch)
                return FromRow(page, local, row, true);
        var query = new SecondaryQuery(page.Query.Provider, page.Map, local.ProfileId);
        if (_blocks?.FindPlayer(query, page.Query.Selection == LeaderboardScope.Global) is { } indexed
            && _identity.Match(local, indexed.Player).Status == IdentityMatch.ExactMatch)
        {
            _journal?.Record(_journal.OperationMode, "cache", "personal:sharedBlock", query.Provider);
            return FromRow(page, local, indexed, false);
        }
        return current.ForPage(page, false);
    }

    private static PersonalScoreSnapshot FromRow(LeaderboardPage page, PlayerIdentity local, ScoreRow row, bool fromPage)
    {
        var query = new SecondaryQuery(page.Query.Provider, page.Map, local.ProfileId);
        var score = new SecondaryScore(query, row.Player, row.ScoreId, row.ModifiedScore, row.Accuracy, row.Pp, row.Timeset,
            row.Modifiers, rank: row.Rank, hasScoreSaberReplay: row.HasScoreSaberReplay, retrievedAt: page.RetrievedAt,
            playDetails: row.PlayDetails);
        return new PersonalScoreSnapshot(page, PersonalStatus.Available,
            fromPage ? "Your result is on this page." : "Your result is in the leaderboard cache.", local, score, fromPage);
    }
}
