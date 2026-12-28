using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

internal static class PersonalFallbackPolicy
{
    // Keep disabled until a comparable game run measures the remaining cancellations.
    internal static readonly TimeSpan PageChangeDelay = TimeSpan.Zero;
}

// Owner-thread service, like LeaderboardSession. One page has at most 10 rows / 20 unique lookups.
public sealed class SecondaryEnricher
{
    private readonly ISecondaryScoreProvider _provider;
    private readonly PlayMatchResolver _playMatch = new();
    private readonly PlayerIdentityResolver _identity = new PlayerIdentityResolver();
    private readonly Dictionary<SecondaryQuery, CacheEntry> _cache = new Dictionary<SecondaryQuery, CacheEntry>();
    private readonly Dictionary<(RatingMapKey Map, int Block, string Purpose), (DateTimeOffset Time, Task<SecondaryTopPage> Page,
        CancellationToken Token, DiagnosticJournal.CacheUsage? Usage, ScoreSaberRealmContext Realm)> _top = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _budget;
    private readonly Action<SecondaryQuery, SecondaryCell>? _diagnostic;
    private readonly Action<RatingMapKey, int>? _recordTotal;
    private readonly DiagnosticJournal? _journal;
    private readonly Func<RatingMapKey, int?>? _getTotal;
    private readonly TimeSpan _pageChangeDelay;
    public int CacheCount => _cache.Count;
    internal int TopCount => _top.Count;
    public SecondaryEnricher(ISecondaryScoreProvider provider, Func<DateTimeOffset>? now = null, TimeSpan? budget = null,
        Action<SecondaryQuery, SecondaryCell>? diagnostic = null, Action<RatingMapKey, int>? recordTotal = null,
        DiagnosticJournal? journal = null, Func<RatingMapKey, int?>? getTotal = null, TimeSpan? pageChangeDelay = null)
    { _provider = provider; _now = now ?? (() => DateTimeOffset.UtcNow); _budget = budget ?? TimeSpan.FromSeconds(30);
      _diagnostic = diagnostic; _recordTotal = recordTotal; _journal = journal; _getTotal = getTotal;
      _pageChangeDelay = pageChangeDelay ?? PersonalFallbackPolicy.PageChangeDelay; }
    public void ClearCache()
    {
        if (_journal == null) _cache.Clear();
        else foreach (var key in _cache.Keys.ToArray()) RemoveSecondary(key, "clear");
        if (_journal == null) _top.Clear();
        else foreach (var key in _top.Keys.ToArray()) RemoveTop(key, "clear");
    }
    internal void InvalidateAfterPlay(MapContext map)
    {
        foreach (var key in _cache.Keys.Where(key => key.Map.SameDifficulty(map)).ToArray()) RemoveSecondary(key, "gameplay");
        foreach (var key in _top.Keys.Where(key => key.Map.Map.SameDifficulty(map)).ToArray()) RemoveTop(key, "gameplay");
    }

    internal void ClearTop(MapContext map)
    {
        foreach (var key in _top.Keys.Where(key => key.Map.Map.Equals(map)).ToArray()) RemoveTop(key, "refresh");
    }
    internal void ClearScoreSaberCache(MapContext map)
    {
        foreach (var key in _cache.Keys.Where(key => key.Provider == RatingProvider.ScoreSaber && key.Map.Equals(map)).ToArray())
            RemoveSecondary(key, "refresh");
    }

    private ScoreSaberRealmContext Realm(RatingProvider provider, MapContext map) =>
        _provider is RestSecondaryProvider rest ? rest.Realm(provider, map) : default;

    internal SecondaryRow CurrentRow(MapContext map, SecondaryRow row)
    {
        var cell = row.OtherRating;
        if (cell.Provider != RatingProvider.ScoreSaber || cell.Status is SecondaryStatus.Hidden or SecondaryStatus.Loading
            || cell.ScoreSaberContext.IsCompatibleWith(Realm(cell.Provider, map))) return row;
        return new SecondaryRow(new SecondaryCell(cell.Provider, SecondaryStatus.Error, "ScoreSaber realm changed. Refresh to retry.")
            { ScoreSaberContext = Realm(cell.Provider, map) }, row.AccSaber.WithPlayMatch(default));
    }

    public Task EnrichAsync(LeaderboardPage page, Action<EnrichmentSnapshot> changed, bool refresh,
        CancellationToken cancellationToken, PointsColumns columns = PointsColumns.All) =>
        EnrichAsync(page, changed, refresh, cancellationToken, columns, null);

    internal async Task EnrichAsync(LeaderboardPage page, Action<EnrichmentSnapshot> changed, bool refresh,
        CancellationToken cancellationToken, PointsColumns columns, IReadOnlyList<SecondaryRow>? retainedRows,
        IReadOnlyDictionary<RatingProvider, Task<RatingMapMetadata?>>? ratings = null, RatingMapMetadata? rankedMap = null,
        int? relativeRank = null, bool visualPageChanged = false,
        Func<RatingMapMetadata, Task<PointsCurve?>?>? curveFor = null, bool estimatePoints = true)
    {
        if (page.Rows.Count > 10) throw new ArgumentException("Secondary enrichment is limited to 10 visible rows.", nameof(page));
        var other = page.Query.Provider == RatingProvider.BeatLeader ? RatingProvider.ScoreSaber : RatingProvider.BeatLeader;
        var otherEnabled = (columns & (other == RatingProvider.ScoreSaber ? PointsColumns.ScoreSaber : PointsColumns.BeatLeader)) != 0;
        var asEnabled = (columns & PointsColumns.AccSaber) != 0;
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        using var activity = _journal?.EnterCycle(_journal.CurrentActivity?.Cycle ?? 0, mode, page.Scope);
        var started = mode == BoardRunMode.Off ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        if (started != 0) _journal?.Record(mode, "enrichment", "started", page.Query.Provider, count: page.Rows.Count,
            data: new { columns = (int)columns, phase = ratings != null ? "columns" : "lookups" });
        if (ratings != null && page.Rows.Count > 0)
        {
            _journal?.Record(mode, "enrichment", otherEnabled ? "candidate" : "columnDisabled", other, count: page.Rows.Count);
            _journal?.Record(mode, "enrichment", asEnabled ? "candidate" : "columnDisabled",
                RatingProvider.AccSaberReloaded, count: page.Rows.Count);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!otherEnabled && !asEnabled) return;
        var rows = new SecondaryRow[page.Rows.Count];
        var publishedInputs = new SecondaryRow?[rows.Length];
        var matchedRows = new SecondaryRow[rows.Length];

        SecondaryRow RefreshPlayMatches(int i)
        {
            var input = CurrentRow(page.Map, rows[i]);
            if (ReferenceEquals(publishedInputs[i], input)) return matchedRows[i];
            var primary = page.Rows[i];
            var otherScore = EvidenceScore(input.OtherRating);
            var asScore = EvidenceScore(input.AccSaber);
            SecondaryCell Resolve(SecondaryCell cell, SecondaryScore? score, SecondaryScore? third) =>
                cell.WithPlayMatch(score == null ? default : _playMatch.Resolve(page.Query, primary, score, third));
            var otherResult = Resolve(input.OtherRating, otherScore, asScore);
            var asResult = Resolve(input.AccSaber, asScore, otherScore);
            var previous = matchedRows[i];
            // Reuse cells whose source and classification are unchanged so the UI can skip them.
            if (previous != null)
            {
                if (ReferenceEquals(publishedInputs[i]?.OtherRating, input.OtherRating) && previous.OtherRating.MatchResult == otherResult.MatchResult)
                    otherResult = previous.OtherRating;
                if (ReferenceEquals(publishedInputs[i]?.AccSaber, input.AccSaber) && previous.AccSaber.MatchResult == asResult.MatchResult)
                    asResult = previous.AccSaber;
            }
            publishedInputs[i] = input;
            return matchedRows[i] = new SecondaryRow(otherResult, asResult);
        }

        EnrichmentSnapshot MatchedSnapshot()
        {
            for (var i = 0; i < rows.Length; ++i) RefreshPlayMatches(i);
            return new EnrichmentSnapshot(page, matchedRows);
        }

        var otherCell = InitialCell(other, otherEnabled);
        var asCell = InitialCell(RatingProvider.AccSaberReloaded, asEnabled);
        for (var i = 0; i < rows.Length; ++i)
        {
            var retained = retainedRows?[i];
            var compatible = retained?.OtherRating is not { Provider: RatingProvider.ScoreSaber } retainedSs
                || retainedSs.ScoreSaberContext.IsCompatibleWith(Realm(other, page.Map));
            rows[i] = new SecondaryRow(RetainCompleted(otherCell, compatible ? retained?.OtherRating : null),
                RetainCompleted(asCell, retained?.AccSaber));
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (started != 0 && ratings != null)
        {
            if (otherEnabled) _journal?.Record(mode, "enrichment", "requiresMatch", other, count: rows.Count(row => row.OtherRating.Status == SecondaryStatus.Loading));
            if (asEnabled) _journal?.Record(mode, "enrichment", "requiresMatch", RatingProvider.AccSaberReloaded, count: rows.Count(row => row.AccSaber.Status == SecondaryStatus.Loading));
        }
        changed(MatchedSnapshot());
        if (ratings != null)
        {
            try
            {
                await Task.WhenAll(LoadColumnAsync(other, otherEnabled, true), LoadColumnAsync(RatingProvider.AccSaberReloaded, asEnabled, false));
            }
            finally
            {
                if (started != 0)
                    _journal?.Record(mode, "enrichment", "finished", page.Query.Provider,
                        DiagnosticJournal.Milliseconds(started), data: new { scope = page.Scope, cancelled = cancellationToken.IsCancellationRequested });
            }
            return;
        }

        async Task LoadColumnAsync(RatingProvider provider, bool enabled, bool first)
        {
            if (!enabled || rows.All(row => (first ? row.OtherRating : row.AccSaber).Status != SecondaryStatus.Loading)) return;
            var metadata = await ratings![provider];
            cancellationToken.ThrowIfCancellationRequested();
            if (metadata?.Ranking != MapRanking.Ranked)
            {
                if (metadata?.Ranking is MapRanking.Unranked or MapRanking.Unavailable)
                    _journal?.Record(mode, "rankExcluded", metadata.Ranking.ToString(), provider, count: rows.Length);
                var reason = metadata?.Ranking switch
                {
                    MapRanking.Unranked => (SecondaryStatus.Unranked, "This map does not award PP/AP."),
                    MapRanking.Unavailable => (SecondaryStatus.Unsupported, "Map unavailable from this provider."),
                    _ => (SecondaryStatus.UnknownMetric, "Ranking status unknown. Refresh to retry.")
                };
                var cell = new SecondaryCell(provider, reason.Item1, reason.Item2) { ScoreSaberContext = Realm(provider, page.Map) };
                for (var i = 0; i < rows.Length; ++i)
                    rows[i] = first ? new SecondaryRow(cell, rows[i].AccSaber) : new SecondaryRow(rows[i].OtherRating, cell);
                changed(MatchedSnapshot());
                return;
            }
            var selection = provider switch
            {
                RatingProvider.BeatLeader => PointsColumns.BeatLeader,
                RatingProvider.ScoreSaber => PointsColumns.ScoreSaber,
                _ => PointsColumns.AccSaber
            };
            SecondaryCell Cell(SecondaryRow row) => first ? row.OtherRating : row.AccSaber;
            void SetCell(int i, SecondaryCell cell) => rows[i] = first
                ? new SecondaryRow(cell, rows[i].AccSaber) : new SecondaryRow(rows[i].OtherRating, cell);

            void Estimate(PointsCurve? curve)
            {
                if (cancellationToken.IsCancellationRequested || metadata.Key != RatingMapKey.For(provider, page.Map)) return;
                var updated = false;
                for (var i = 0; i < rows.Length; ++i)
                {
                    var cell = Cell(rows[i]);
                    if (cell.Status != SecondaryStatus.Loading || cell.EstimatedPoints.HasValue
                        || LocalPoints.Estimate(metadata, page.Rows[i], curve) is not double estimate) continue;
                    SetCell(i, new SecondaryCell(provider, cell.Status, cell.Reason) { EstimatedPoints = estimate });
                    updated = true;
                }
                if (updated) changed(MatchedSnapshot());
            }

            var curveLoad = estimatePoints && provider == RatingProvider.ScoreSaber ? curveFor?.Invoke(metadata) : null;
            if (estimatePoints && (provider != RatingProvider.ScoreSaber || page.Map.Modes.ScoreSaber == 1)) Estimate(null);
            else if (curveLoad?.IsCompletedSuccessfully == true)
            {
                if (await curveLoad is { } ready) Estimate(ready);
                curveLoad = null;
            }

            var lookup = EnrichAsync(page, snapshot =>
            {
                var updated = false;
                for (var i = 0; i < rows.Length; ++i)
                {
                    var cell = Cell(snapshot.Rows[i]);
                    var previous = Cell(rows[i]);
                    if (cell.Status == SecondaryStatus.Loading || ReferenceEquals(cell, previous)) continue;
                    if (cell.Status == SecondaryStatus.Error && previous.EstimatedPoints is double estimate)
                        cell = new SecondaryCell(provider, cell.Status, cell.Reason)
                            { EstimatedPoints = estimate, ScoreSaberContext = cell.ScoreSaberContext };
                    SetCell(i, cell);
                    updated = true;
                }
                if (updated) changed(MatchedSnapshot());
            }, refresh, cancellationToken, selection, rows, rankedMap: metadata, relativeRank: relativeRank,
                visualPageChanged: visualPageChanged);
            // A late PPv3 curve can fill remaining gaps but must never delay or replace real scores.
            if (curveLoad != null && !lookup.IsCompleted && await Task.WhenAny(lookup, curveLoad) == curveLoad
                && curveLoad.IsCompletedSuccessfully && await curveLoad is { } curve)
                Estimate(curve);
            await lookup;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var diagnosticActivity = _journal?.CurrentActivity;
        if (diagnosticActivity != null)
        {
            diagnosticActivity.BudgetToken = budget.Token;
            diagnosticActivity.CallerToken = cancellationToken;
        }
        budget.CancelAfter(_budget);
        var completed = new Dictionary<SecondaryQuery, Outcome>();
        var unavailable = new Dictionary<RatingProvider, Outcome>();
        var dirty = false;
        SecondaryTopPage? top = null;
        var checkedTop = false;
        var delayApplied = false;
        var windowKind = "top100";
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
                    var realm = Realm(provider, page.Map);
                    var lookedUp = false;
                    Outcome result;
                    if (!completed.TryGetValue(query, out result!))
                    {
                        if (refresh) RemoveSecondary(query, "refresh");
                        if (_cache.TryGetValue(query, out var cached) && _now() - cached.CachedAt < TimeSpan.FromMinutes(2)
                            && cached.Score.ScoreSaberContext.IsCompatibleWith(realm))
                        {
                            _journal?.Record(mode, "cache", "secondary:hit", provider, value: _cache.Count,
                                data: mode != BoardRunMode.Off ? cached.Usage?.Hit() : null);
                            result = new Outcome(SecondaryStatus.Available, "Cached REST result.", cached.Score, true);
                        }
                        else if (_provider is RestSecondaryProvider indexed && indexed.FindInBlocks(query) is { } indexedScore
                            && _identity.Match(primary.Player, indexedScore.Player).Status == IdentityMatch.ExactMatch)
                        {
                            _journal?.Record(mode, "lookup", "sharedBlock:hit", provider);
                            indexed.ConfirmBlockScore(indexedScore, "enrichmentMatch");
                            result = new Outcome(SecondaryStatus.Available, "Loaded from shared leaderboard block.", indexedScore, true);
                        }
                        else if (_provider is RestSecondaryProvider negative && negative.HasConfirmedMiss(query))
                            {
                            _journal?.Record(mode, "lookup", "negativeCache:hit", provider);
                            result = new Outcome(SecondaryStatus.NotFound, "Cached absence for this exact provider ID.", fromCache: true);
                        }
                        else if (!unavailable.TryGetValue(provider, out result!))
                        {
                            if (cached != null) RemoveSecondary(query, "ttl");
                            _journal?.Record(mode, "cache", "secondary:miss", provider, value: _cache.Count);
                            if (dirty) { changed(MatchedSnapshot()); dirty = false; }
                            if (!checkedTop && rankedMap != null && page.Scope == "global" && _provider is RestSecondaryProvider rest)
                            {
                                checkedTop = true;
                                var relative = rest.UsesSharedBlocks && page.PageNumber > 10;
                                windowKind = relative ? "percentileRelative100" : "top100";
                                var block = relative ? PercentileBlock(relativeRank ?? MidRank(page), page.Total, _getTotal?.Invoke(rankedMap.Key)) : 1;
                                if (block is int number)
                                    top = await LoadTopAsync(rest, rankedMap, number, windowKind, cancellationToken, mode);
                                else
                                    _journal?.Record(mode, "lookup", windowKind + ":missingTotals", provider);
                            }
                            if (top != null && top.Scores.TryGetValue(query.PlayerId, out var candidate)
                                && candidate.ScoreSaberContext.IsCompatibleWith(Realm(provider, page.Map))
                                && _identity.Match(primary.Player, candidate.Player).Status == IdentityMatch.ExactMatch)
                            {
                                _journal?.Record(mode, "lookup", windowKind + ":hit", provider);
                                if (top.DiagnosticBlock != 0 && mode != BoardRunMode.Off)
                                {
                                    (top.DiagnosticUsed ??= new HashSet<int>()).Add(candidate.DiagnosticIndex);
                                    _journal?.Record(mode, "block", "enrichmentMatch", provider, data: new { block = top.DiagnosticBlock, index = candidate.DiagnosticIndex });
                                }
                                else if (_provider is RestSecondaryProvider origin) origin.ConfirmBlockScore(candidate, "enrichmentMatch");
                                result = new Outcome(SecondaryStatus.Available, "Actual REST leaderboard result; play correspondence unknown.", candidate);
                            }
                            else
                            {
                                if (checkedTop && top != null) _journal?.Record(mode, "lookup", windowKind + ":miss", provider);
                                if (visualPageChanged && !delayApplied && _pageChangeDelay > TimeSpan.Zero)
                                {
                                    delayApplied = true;
                                    try { await Task.Delay(_pageChangeDelay, budget.Token); }
                                    catch (OperationCanceledException)
                                    {
                                        _journal?.Record(mode, "lookup", "personal:debounceCancelled", provider);
                                        throw;
                                    }
                                }
                                lookedUp = true;
                                _journal?.Record(mode, "lookup", "personal:required", provider);
                                result = await LookupAsync(query, budget.Token);
                                _journal?.Record(mode, "lookup", result.Score == null ? "personal:noScore" : "personal:score", provider);
                            }
                            budget.Token.ThrowIfCancellationRequested();
                            if (result.Score != null && result.Score.ScoreSaberContext.IsCompatibleWith(Realm(provider, page.Map)))
                            {
                                if (!query.Equals(result.Score.Query)) throw new InvalidOperationException("Secondary provider returned a different query.");
                                Store(query, result.Score);
                            }
                        }
                        completed[query] = result;
                        if (result.StopProvider) unavailable[provider] = result;
                    }
                    else _journal?.Record(mode, "cache", "secondary:deduplicated", provider, value: _cache.Count);
                    budget.Token.ThrowIfCancellationRequested();
                    var cell = Match(provider, primary, result, realm);
                    _journal?.Record(mode, "secondaryResult", cell.Status.ToString(), provider);
                    rows[i] = column == 0 ? new SecondaryRow(cell, rows[i].AccSaber) : new SecondaryRow(rows[i].OtherRating, cell);
                    if (_diagnostic != null)
                    {
                        var matched = RefreshPlayMatches(i);
                        _diagnostic(query, column == 0 ? matched.OtherRating : matched.AccSaber);
                    }
                    dirty = true;
                    if (lookedUp) { changed(MatchedSnapshot()); dirty = false; }
                }
            if (dirty) changed(MatchedSnapshot());
            if (started != 0) _journal?.Record(mode, "enrichment", "lookupsCompleted", page.Query.Provider, DiagnosticJournal.Milliseconds(started));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _journal?.Record(mode, "enrichment", "budgetExceeded", page.Query.Provider);
            changed(FailPending(MatchedSnapshot(), "Secondary time budget exceeded. Refresh to retry."));
        }
        catch (OperationCanceledException)
        {
            _journal?.Record(mode, "enrichment", "cancelled", page.Query.Provider);
            throw;
        }
    }

    internal static int MidRank(LeaderboardPage page) =>
        page.Rows.Count == 0 ? 0 : page.Rows[(page.Rows.Count - 1) / 2].Rank;

    internal static int? PercentileBlock(int rank, int primaryTotal, int? secondaryTotal)
    {
        if (rank < 1 || primaryTotal < rank || secondaryTotal is not > 0) return null;
        var projected = ((long)rank * secondaryTotal.Value + primaryTotal - 1) / primaryTotal;
        return LeaderboardBlockCache.BlockNumber((int)projected);
    }

    private async Task<SecondaryTopPage?> LoadTopAsync(RestSecondaryProvider provider,
        RatingMapMetadata metadata, int block, string kind, CancellationToken token, BoardRunMode mode)
    {
        var key = (metadata.Key, block, kind);
        var realm = Realm(metadata.Key.Provider, metadata.Key.Map);
        if (!_top.TryGetValue(key, out var entry) || entry.Token.IsCancellationRequested || _now() - entry.Time >= TimeSpan.FromMinutes(2)
            || !entry.Realm.IsCompatibleWith(realm))
        {
            _journal?.Record(mode, "cache", kind + ":miss", metadata.Key.Provider, value: _top.Count);
            if (_top.Count >= 12 && !_top.ContainsKey(key))
            {
                var oldest = _top.OrderBy(item => item.Value.Time).First().Key;
                RemoveTop(oldest, "capacity");
            }
            if (_top.ContainsKey(key)) RemoveTop(key, entry.Token.IsCancellationRequested ? "cancelled" : "ttl");
            entry = (_now(), FetchTopAsync(provider, metadata, block, kind, token), token, _journal?.NewCacheUsage(), realm);
            _top[key] = entry;
        }
        else _journal?.Record(mode, "cache", kind + (entry.Page.IsCompleted ? ":hit" : ":deduplicated"), metadata.Key.Provider, value: _top.Count, data: mode != BoardRunMode.Off && entry.Page.IsCompleted ? entry.Usage?.Hit() : null);
        try
        {
            var page = await entry.Page;
            token.ThrowIfCancellationRequested();
            return entry.Realm.IsCompatibleWith(Realm(metadata.Key.Provider, metadata.Key.Map)) ? page : null;
        }
        catch (Exception error) when (error is ProviderException || error is HttpRequestException
            || error is Newtonsoft.Json.JsonException || error is FormatException || error is InvalidCastException || error is OverflowException)
        { return null; }
    }

    private void RemoveTop((RatingMapKey Map, int Block, string Purpose) key, string reason)
    {
        if (!_top.TryGetValue(key, out var entry)) return;
        _top.Remove(key);
        _journal?.CacheRemoved(key.Purpose, reason, key.Map.Provider, entry.Usage, _top.Count);
        if (entry.Page.IsCompletedSuccessfully && entry.Page.Result is { DiagnosticBlock: > 0 } block)
        {
            var mode = _journal?.OperationMode ?? BoardRunMode.Off;
            if (mode == BoardRunMode.Off) mode = block.DiagnosticMode;
            var used = block.DiagnosticUsed?.Count ?? 0;
            _journal?.EndBlock(mode, key.Map.Provider, block.DiagnosticBlock, reason, DiagnosticJournal.Milliseconds(block.DiagnosticStarted),
                0, 0, entry.Usage?.Uses ?? 0, used, used);
        }
    }

    private async Task<SecondaryTopPage> FetchTopAsync(RestSecondaryProvider provider, RatingMapMetadata metadata, int block, string kind, CancellationToken token)
    {
        var purpose = kind == "top100" ? "secondaryTop100" : "secondaryPercentileRelative100";
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        var started = mode != BoardRunMode.Off && metadata.Key.Provider == RatingProvider.AccSaberReloaded ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var page = await provider.LoadRankBlockAsync(metadata, block, purpose, token);
        token.ThrowIfCancellationRequested();
        if (page.Total is int total) _recordTotal?.Invoke(metadata.Key, total);
        if (started != 0 && page.DiagnosticRequest != 0)
        {
            page.DiagnosticBlock = _journal!.NextId();
            page.DiagnosticStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            page.DiagnosticMode = mode;
            _journal.Record(mode, "block", "created", metadata.Key.Provider, DiagnosticJournal.Milliseconds(started), value: page.Received,
                data: new { block = page.DiagnosticBlock, scope = "global", purpose, networkPage = block, requested = 100,
                    first = (long)(block - 1) * 100 + 1, last = (long)block * 100, visualPages = (int?)null,
                    request = page.DiagnosticRequest, bodyBytes = page.DiagnosticBytes, httpMs = page.DiagnosticHttpMs,
                    deserializeMs = page.DiagnosticParseMs });
        }
        return page;
    }

    private static SecondaryCell RetainCompleted(SecondaryCell initial, SecondaryCell? previous) =>
        initial.Status == SecondaryStatus.Loading && previous != null &&
        previous.Status != SecondaryStatus.Loading && previous.Status != SecondaryStatus.Hidden
        && !previous.EstimatedPoints.HasValue ? previous : initial;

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

    private static SecondaryScore? EvidenceScore(SecondaryCell cell) =>
        cell.Status is SecondaryStatus.Available or SecondaryStatus.UnknownMetric ? cell.Score : null;

    private SecondaryCell Match(RatingProvider provider, ScoreRow primary, Outcome outcome, ScoreSaberRealmContext realm)
    {
        if (outcome.Score == null) return new SecondaryCell(provider, outcome.Status, outcome.Reason) { ScoreSaberContext = realm };
        var match = _identity.Match(primary.Player, outcome.Score.Player);
        var status = match.Status == IdentityMatch.ExactMatch
            ? (outcome.Score.Points.HasValue ? SecondaryStatus.Available : SecondaryStatus.UnknownMetric) : SecondaryStatus.IdentityMismatch;
        var reason = status == SecondaryStatus.IdentityMismatch ? match.Reason : outcome.Score.Points.HasValue
            ? "Actual " + (provider == RatingProvider.AccSaberReloaded ? "AP" : "PP") + "; account ID matches."
            : "Score returned, but the API did not supply its points value.";
        return new SecondaryCell(provider, status, reason, outcome.Score, match, outcome.FromCache)
            { ScoreSaberContext = outcome.Score.ScoreSaberContext };
    }

    private void Store(SecondaryQuery query, SecondaryScore score)
    {
        if (_cache.Count >= 256 && !_cache.ContainsKey(query))
        {
            SecondaryQuery? oldest = null;
            foreach (var entry in _cache)
                if (oldest == null || entry.Value.CachedAt < _cache[oldest].CachedAt) oldest = entry.Key;
            if (oldest != null) RemoveSecondary(oldest, "capacity");
        }
        RemoveSecondary(query, "replaced");
        _cache[query] = new CacheEntry(score, _now()) { Usage = _journal?.NewCacheUsage() };
    }

    private static SecondaryCell InitialCell(RatingProvider provider, bool enabled) => enabled
        ? new SecondaryCell(provider, SecondaryStatus.Loading, "Loading secondary result.")
        : new SecondaryCell(provider, SecondaryStatus.Hidden, "Points column is hidden.");
    public static EnrichmentSnapshot FailPending(EnrichmentSnapshot snapshot, string reason)
    {
        SecondaryCell Fail(SecondaryCell cell) => cell.Status == SecondaryStatus.Loading
            ? new SecondaryCell(cell.Provider, SecondaryStatus.Error, reason) { EstimatedPoints = cell.EstimatedPoints } : cell;
        var rows = new List<SecondaryRow>(snapshot.Rows.Count);
        foreach (var row in snapshot.Rows) rows.Add(new SecondaryRow(Fail(row.OtherRating), Fail(row.AccSaber)));
        return new EnrichmentSnapshot(snapshot.Page, rows);
    }

    private void RemoveSecondary(SecondaryQuery key, string reason)
    {
        if (!_cache.TryGetValue(key, out var removed)) return;
        _cache.Remove(key);
        _journal?.CacheRemoved("secondary", reason, key.Provider, removed.Usage, _cache.Count);
    }

    private sealed class CacheEntry
    {
        internal DiagnosticJournal.CacheUsage? Usage;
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
