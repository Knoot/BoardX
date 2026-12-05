using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

// Owner-thread service, like LeaderboardSession. One page has at most 10 rows / 20 unique lookups.
public sealed class SecondaryEnricher
{
    private readonly ISecondaryScoreProvider _provider;
    private readonly PlayerIdentityResolver _identity = new PlayerIdentityResolver();
    private readonly Dictionary<SecondaryQuery, CacheEntry> _cache = new Dictionary<SecondaryQuery, CacheEntry>();
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _budget;
    private readonly Action<SecondaryQuery, SecondaryCell>? _diagnostic;
    public int CacheCount => _cache.Count;
    public SecondaryEnricher(ISecondaryScoreProvider provider, Func<DateTimeOffset>? now = null, TimeSpan? budget = null,
        Action<SecondaryQuery, SecondaryCell>? diagnostic = null)
    { _provider = provider; _now = now ?? (() => DateTimeOffset.UtcNow); _budget = budget ?? TimeSpan.FromSeconds(30); _diagnostic = diagnostic; }
    public void ClearCache() => _cache.Clear();
    internal void ClearScoreSaberCache(MapContext map)
    {
        foreach (var key in _cache.Keys.Where(key => key.Provider == RatingProvider.ScoreSaber && key.Map.Equals(map)).ToArray())
            _cache.Remove(key);
    }

    public Task EnrichAsync(LeaderboardPage page, Action<EnrichmentSnapshot> changed, bool refresh,
        CancellationToken cancellationToken, PointsColumns columns = PointsColumns.All) =>
        EnrichAsync(page, changed, refresh, cancellationToken, columns, null);

    internal async Task EnrichAsync(LeaderboardPage page, Action<EnrichmentSnapshot> changed, bool refresh,
        CancellationToken cancellationToken, PointsColumns columns, IReadOnlyList<SecondaryRow>? retainedRows)
    {
        if (page.Rows.Count > 10) throw new ArgumentException("Secondary enrichment is limited to 10 visible rows.", nameof(page));
        var other = page.Query.Provider == RatingProvider.BeatLeader ? RatingProvider.ScoreSaber : RatingProvider.BeatLeader;
        var otherEnabled = (columns & (other == RatingProvider.ScoreSaber ? PointsColumns.ScoreSaber : PointsColumns.BeatLeader)) != 0;
        var asEnabled = (columns & PointsColumns.AccSaber) != 0;
        cancellationToken.ThrowIfCancellationRequested();
        if (!otherEnabled && !asEnabled) return;
        var rows = new SecondaryRow[page.Rows.Count];
        var otherCell = InitialCell(other, otherEnabled);
        var asCell = InitialCell(RatingProvider.AccSaberReloaded, asEnabled);
        for (var i = 0; i < rows.Length; ++i)
        {
            var retained = retainedRows?[i];
            rows[i] = new SecondaryRow(RetainCompleted(otherCell, retained?.OtherRating),
                RetainCompleted(asCell, retained?.AccSaber));
        }
        cancellationToken.ThrowIfCancellationRequested();
        changed(new EnrichmentSnapshot(page, rows));
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_budget);
        var completed = new Dictionary<SecondaryQuery, Outcome>();
        var unavailable = new Dictionary<RatingProvider, Outcome>();
        var dirty = false;
        try
        {
            for (var i = 0; i < rows.Length; ++i)
                for (var column = 0; column < 2; ++column)
                {
                    budget.Token.ThrowIfCancellationRequested();
                    var cellToLoad = column == 0 ? rows[i].OtherRating : rows[i].AccSaber;
                    if (cellToLoad.Status != SecondaryStatus.Loading) continue;
                    var provider = column == 0 ? other : RatingProvider.AccSaberReloaded;
                    var primary = page.Rows[i];
                    var query = new SecondaryQuery(provider, page.Map, primary.Player.ProfileId);
                    var lookedUp = false;
                    Outcome result;
                    if (!completed.TryGetValue(query, out result!))
                    {
                        if (refresh) _cache.Remove(query);
                        if (_cache.TryGetValue(query, out var cached) && _now() - cached.CachedAt < TimeSpan.FromMinutes(2))
                            result = new Outcome(SecondaryStatus.Available, "Cached REST result.", cached.Score, true);
                        else if (!unavailable.TryGetValue(provider, out result!))
                        {
                            if (dirty) { changed(new EnrichmentSnapshot(page, rows)); dirty = false; }
                            lookedUp = true;
                            result = await LookupAsync(query, budget.Token);
                            budget.Token.ThrowIfCancellationRequested();
                            if (result.Score != null)
                            {
                                if (!query.Equals(result.Score.Query)) throw new InvalidOperationException("Secondary provider returned a different query.");
                                Store(query, result.Score);
                            }
                        }
                        completed[query] = result;
                        if (result.StopProvider) unavailable[provider] = result;
                    }
                    budget.Token.ThrowIfCancellationRequested();
                    var cell = Match(provider, primary, result);
                    _diagnostic?.Invoke(query, cell);
                    rows[i] = column == 0 ? new SecondaryRow(cell, rows[i].AccSaber) : new SecondaryRow(rows[i].OtherRating, cell);
                    dirty = true;
                    if (lookedUp) { changed(new EnrichmentSnapshot(page, rows)); dirty = false; }
                }
            if (dirty) changed(new EnrichmentSnapshot(page, rows));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            changed(FailPending(new EnrichmentSnapshot(page, rows), "Secondary time budget exceeded. Refresh to retry."));
        }
    }

    private static SecondaryCell RetainCompleted(SecondaryCell initial, SecondaryCell? previous) =>
        initial.Status == SecondaryStatus.Loading && previous != null &&
        previous.Status != SecondaryStatus.Loading && previous.Status != SecondaryStatus.Hidden ? previous : initial;

    private async Task<Outcome> LookupAsync(SecondaryQuery query, CancellationToken token)
    {
        try
        {
            var score = await _provider.LoadAsync(query, token);
            return score == null ? new Outcome(SecondaryStatus.NotFound, "No score returned for this ID/map. Account links are not resolved.")
                : new Outcome(SecondaryStatus.Available, "Actual REST result; play correspondence unknown.", score);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (ProviderException error)
        {
            return new Outcome(error.Unranked ? SecondaryStatus.Unranked : error.Unsupported ? SecondaryStatus.Unsupported : SecondaryStatus.Error, error.Message,
                stopProvider: error.Unranked || error.StatusCode == 429 || error.StatusCode >= 500 || (!error.Unsupported && !error.StatusCode.HasValue));
        }
        catch (HttpRequestException) { return new Outcome(SecondaryStatus.Error, "Secondary network unavailable. Refresh to retry.", stopProvider: true); }
        catch { return new Outcome(SecondaryStatus.Error, "Secondary API data unavailable. Refresh to retry."); }
    }

    private SecondaryCell Match(RatingProvider provider, ScoreRow primary, Outcome outcome)
    {
        if (outcome.Score == null) return new SecondaryCell(provider, outcome.Status, outcome.Reason);
        var match = _identity.Match(primary.Player, outcome.Score.Player);
        var status = match.Status == IdentityMatch.ExactMatch
            ? (outcome.Score.Points.HasValue ? SecondaryStatus.Available : SecondaryStatus.UnknownMetric) : SecondaryStatus.IdentityMismatch;
        var reason = status == SecondaryStatus.IdentityMismatch ? match.Reason : outcome.Score.Points.HasValue
            ? "Actual " + (provider == RatingProvider.AccSaberReloaded ? "AP" : "PP") + "; account ID matches; play correspondence unknown."
            : "Score returned, but the API did not supply its points value.";
        return new SecondaryCell(provider, status, reason, outcome.Score, match, outcome.FromCache);
    }

    private void Store(SecondaryQuery query, SecondaryScore score)
    {
        if (_cache.Count >= 256 && !_cache.ContainsKey(query))
        {
            SecondaryQuery? oldest = null;
            foreach (var entry in _cache)
                if (oldest == null || entry.Value.CachedAt < _cache[oldest].CachedAt) oldest = entry.Key;
            if (oldest != null) _cache.Remove(oldest);
        }
        _cache[query] = new CacheEntry(score, _now());
    }

    private static SecondaryCell InitialCell(RatingProvider provider, bool enabled) => enabled
        ? new SecondaryCell(provider, SecondaryStatus.Loading, "Loading secondary result.")
        : new SecondaryCell(provider, SecondaryStatus.Hidden, "Points column is hidden.");
    public static EnrichmentSnapshot FailPending(EnrichmentSnapshot snapshot, string reason)
    {
        SecondaryCell Fail(SecondaryCell cell) => cell.Status == SecondaryStatus.Loading
            ? new SecondaryCell(cell.Provider, SecondaryStatus.Error, reason) : cell;
        var rows = new List<SecondaryRow>(snapshot.Rows.Count);
        foreach (var row in snapshot.Rows) rows.Add(new SecondaryRow(Fail(row.OtherRating), Fail(row.AccSaber)));
        return new EnrichmentSnapshot(snapshot.Page, rows);
    }

    private sealed class CacheEntry
    {
        internal SecondaryScore Score { get; }
        internal DateTimeOffset CachedAt { get; }
        internal CacheEntry(SecondaryScore score, DateTimeOffset cachedAt) { Score = score; CachedAt = cachedAt; }
    }
    private sealed class Outcome
    {
        internal SecondaryStatus Status { get; }
        internal string Reason { get; }
        internal SecondaryScore? Score { get; }
        internal bool FromCache { get; }
        internal bool StopProvider { get; }
        internal Outcome(SecondaryStatus status, string reason, SecondaryScore? score = null, bool fromCache = false, bool stopProvider = false)
        { Status = status; Reason = reason; Score = score; FromCache = fromCache; StopProvider = stopProvider; }
    }
}
