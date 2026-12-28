using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

// Owner-thread API: call from Unity's main thread. Await continuations retain that context.
// Provider/HTTP work uses no Unity API. Hide invalidates even transports that ignore cancellation.
public sealed class LeaderboardSession
{
    private readonly ILeaderboardProvider _provider;
    private readonly SecondaryEnricher? _enricher;
    private readonly PersonalScoreLoader? _personal;
    private readonly RatingMetadataCache? _metadata;
    private readonly DiagnosticJournal? _journal;
    private readonly LeaderboardBlockCache? _blocks;
    private readonly PersonalNotFoundCache? _missing;
    internal ScoreSaberFriendsLoader? FriendsLoader { get; set; }
    private CancellationTokenSource? _personalCancellation;
    private Task<PersonalScoreSnapshot>? _personalLoad;
    private DiagnosticJournal.Activity? _personalActivity;
    private DateTimeOffset _personalStarted;
    private string? _publishedPersonalOwner;
    private (int Generation, string Reason)? _lastAroundYouMiss;
    private CancellationTokenSource? _personalRenewal;
    private Task _personalRenewalTask = Task.CompletedTask;
    private PersonalScoreSnapshot? _enrichedPersonal;
    private long _loadStarted;
    private BoardRunMode _loadMode;
    private DiagnosticJournal.Activity? _loadActivity;
    private readonly Dictionary<RatingProvider, DiagnosticJournal.Activity> _ratingActivities = new();
    private readonly Dictionary<RatingProvider, Task<RatingMapMetadata?>> _ratingLoads = new();
    private readonly Dictionary<RatingProvider, RatingMapMetadata> _ratings = new();
    private CancellationTokenSource? _ratingCancellation;
    private CancellationTokenSource? _beatLeaderRatingCancellation;
    private int _authenticationChange;
    internal Func<RatingMapKey, bool, CancellationToken, Task<RatingMapMetadata?>>? AuthenticatedRatings { get; set; }
    internal Func<RatingMapMetadata, CancellationToken, Task<PointsCurve?>>? LoadScoreSaberCurve { get; init; }
    private (RatingMapMetadata? Map, Task<PointsCurve?>? Load) _curve;
    internal Action? AuthenticationNeeded { get; set; }
    private MapContext? _ratingMap;
    private PointsColumns _pointsColumns;
    internal bool EstimatePoints { get; set; } = true;
    private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<LeaderboardQuery, LeaderboardPage> _cache = new Dictionary<LeaderboardQuery, LeaderboardPage>();
    private readonly HashSet<Task> _pending = new HashSet<Task>();
    private CancellationTokenSource? _cancellation;
    private LeaderboardQuery? _current;
    private Task _load = Task.CompletedTask;
    private int _generation;
    private bool _visible;
    public int CacheCount => _cache.Count;
    public int PendingCount => _pending.Count;
    public LeaderboardState State { get; private set; } = new LeaderboardState(LoadStatus.Idle, "Select a custom map.");
    public event Action<LeaderboardState>? Changed;
    public event Action<LeaderboardQuery, Exception>? RequestFailed;
    public EnrichmentSnapshot? Enrichment { get; private set; }
    public event Action<EnrichmentSnapshot>? EnrichmentChanged;
    public PersonalScoreSnapshot? Personal { get; private set; }
    public event Action<PersonalScoreSnapshot>? PersonalChanged;
    public event Action? RatingsChanged;
    public IReadOnlyDictionary<RatingProvider, RatingMapMetadata> Ratings => _ratings;
    internal Task TableLoad => _load;

    public LeaderboardSession(ILeaderboardProvider provider, Func<DateTimeOffset>? now = null, SecondaryEnricher? enricher = null,
        PersonalScoreLoader? personal = null, PointsColumns pointsColumns = PointsColumns.All, RatingMetadataCache? metadata = null,
        DiagnosticJournal? journal = null, LeaderboardBlockCache? blocks = null, PersonalNotFoundCache? missing = null)
    { _provider = provider; _now = now ?? (() => DateTimeOffset.UtcNow); _enricher = enricher; _personal = personal;
      _pointsColumns = pointsColumns; _metadata = metadata; _journal = journal; _blocks = blocks; _missing = missing; }

    public Task SetPointsColumnsAsync(PointsColumns columns) => SetPointsColumnsAsync(columns, EstimatePoints);

    internal Task SetPointsColumnsAsync(PointsColumns columns, bool estimatePoints)
    {
        if (_pointsColumns == columns && EstimatePoints == estimatePoints) return CheckDisplayedPersonal();
        EstimatePoints = estimatePoints;
        _pointsColumns = columns;
        var query = _current;
        if (!_visible || query == null) return Task.CompletedTask;
        // An unfinished primary load will use the new selection when it starts enrichment.
        if (State.MapMetadataPending || !query.Equals(State.Page?.Query)) return _load;
        if (!HasCompatibleContext(State.Page!)) return StartLoad(query, false);
        DiscardInvalidPersonal(State.Page!);
        return StartLoad(query, false, State.Page, Enrichment, Personal);
    }

    public Task ShowAsync(LeaderboardQuery? query, bool refresh = false)
    {
        if (_visible && Equals(_current, query) && !refresh)
        {
            if (State.Page is not { } page || !Equals(page.Query, query)) return _load;
            if (IsFresh(page) || !_load.IsCompleted && HasCompatibleContext(page)) return CheckDisplayedPersonal();
        }
        return StartLoad(query, refresh);
    }

    public bool CanRetainDuringScopeResolution(LeaderboardQuery query) =>
        _visible && _current is { } current && current.Provider == query.Provider && current.Map.Equals(query.Map)
        && current.Selection == query.Selection && current.Context == query.Context && current.Sort == query.Sort
        && (State.Page is not { } page || HasCompatibleContext(page));

    internal void RecordHandoffDisplay(LeaderboardPage page)
    {
        if (page.Query.IsScoreSaberFriends) FriendsLoader?.RecordVisual(page, handoff: true);
        else _blocks?.RecordVisual(page, true, handoff: true);
    }

    public bool HasActiveLoad(LeaderboardQuery query) => _visible && query.Equals(_current) && !_load.IsCompleted
        && (State.Page is not { } page || !page.Query.Equals(query) || HasCompatibleContext(page));

    public bool HasFreshPage(LeaderboardQuery query) => _visible && query.Equals(_current)
        && State.Page is { } page && query.Equals(page.Query) && IsFresh(page);

    private bool HasCompatibleContext(LeaderboardPage page) => (_personal?.HasCompatibleContext(page) ?? true)
        && (_blocks?.HasCompatibleContext(page) ?? true)
        && (!page.Query.IsScoreSaberFriends || FriendsLoader?.IsCurrent(page) == true);

    internal bool CanUsePage(LeaderboardPage page) => _visible && Equals(_current, page.Query)
        && ReferenceEquals(State.Page, page) && HasCompatibleContext(page);

    internal bool CanUsePersonal(PersonalScoreSnapshot snapshot) => snapshot.Status == PersonalStatus.Available
        && CanUsePage(snapshot.Page) && ReferenceEquals(Personal?.Score, snapshot.Score)
        && _personal?.CanReuse(snapshot.Page, snapshot) == true;

    internal (int Page, TimeSpan ValidFor)? AroundYouTarget(LeaderboardQuery? query, bool recordUnavailable = false)
    {
        if (query is not { PageSize: 10 } || Personal is not { Status: not PersonalStatus.Loading } personal
            || !query.Equals(personal.Page.Query) || !CanUsePage(personal.Page)
            || State.Status is not (LoadStatus.Ready or LoadStatus.Empty) || State.MapMetadataPending)
            return null;

        var page = personal.Page;
        var now = _now();
        var rank = personal.ScopeRank;
        var score = personal.Score;
        if (personal.Status != PersonalStatus.Available || score == null) return Unavailable("personalUnavailable");
        if (personal.FromPage) return null;
        if (rank?.OrdinaryPosition is not int position) return Unavailable("positionUnknown");
        if (string.IsNullOrEmpty(score.ScoreId) || rank.ScoreId != score.ScoreId) return Unavailable("scoreMismatch");
        if (!IsFresh(page) || !LeaderboardBlockCache.IsFresh(score.RetrievedAt, now)
            || !LeaderboardBlockCache.IsFresh(rank.RetrievedAt, now)) return Unavailable("positionExpired");
        if (!CanUsePersonal(personal)) return Unavailable("personalContextChanged");
        if (position < 1 || position > page.Total) return Unavailable("positionOutOfRange");

        var target = (position - 1) / query.PageSize + 1;
        if (target == page.PageNumber)
        {
            var index = (position - 1) % query.PageSize;
            return index < page.Rows.Count && page.Rows[index].Player.ProfileId == score.Player.ProfileId
                && page.Rows[index].ScoreId == score.ScoreId ? null : Unavailable("positionConflictsWithPage");
        }
        if (!query.IsScoreSaberFriends && _blocks?.ConflictsWithPosition(page, position, score, now) == true)
            return Unavailable("positionConflictsWithPage");

        var oldest = rank.RetrievedAt < score.RetrievedAt ? rank.RetrievedAt : score.RetrievedAt;
        if (page.RetrievedAt < oldest) oldest = page.RetrievedAt;
        var validUntil = oldest + LeaderboardBlockCache.Lifetime;
        if (page.FriendsContextConfirmedAt is { } confirmed && confirmed + RatingMetadataPolicy.Count < validUntil)
            validUntil = confirmed + RatingMetadataPolicy.Count;
        return (target, validUntil - now);

        (int, TimeSpan)? Unavailable(string reason)
        {
            if (recordUnavailable && _journal is { Mode: not BoardRunMode.Off } journal
                && _lastAroundYouMiss != (_generation, reason))
            {
                _lastAroundYouMiss = (_generation, reason);
                journal.Record(journal.Mode, "aroundYou", reason, query.Provider, cycle: _generation, data: new
                {
                    scope = query.Scope, page = query.PageNumber, total = page.Total, rows = page.Rows.Count,
                    difficulty = query.Map.Difficulty, characteristic = query.Map.Mode,
                    realm = page.ScoreSaberRealm, hideNa = query.HideNa, friendsComplete = page.Friends?.Complete,
                    personalStatus = personal.Status.ToString(), source = rank?.Source.ToString(),
                    resultRank = score?.Rank, reportedRank = rank?.Position, ordinaryPosition = rank?.OrdinaryPosition
                });
                journal.Flush();
            }
            return null;
        }
    }

    internal Task CheckDisplayedPersonal()
    {
        if (!_visible || _current == null || State.Page is not { } page || !_current.Equals(page.Query)) return _load;
        if (!HasCompatibleContext(page)) return StartLoad(_current, false);
        if (!DiscardInvalidPersonal(page)) return _personalRenewalTask.IsCompleted ? _load : Task.WhenAll(_load, _personalRenewalTask);
        return StartPersonalRenewal(page);
    }

    private Task StartPersonalRenewal(LeaderboardPage page)
    {
        _personalRenewal?.Cancel();
        var source = _personalRenewal = new CancellationTokenSource();
        var task = _personalRenewalTask = RenewPersonalAsync(page, _generation, source);
        _pending.Add(task);
        _ = ForgetAsync(task);
        return task;
    }

    private bool DiscardInvalidPersonal(LeaderboardPage page)
    {
        if (Personal is not { Status: not PersonalStatus.Loading } current || _personal == null) return false;
        var reusable = current.Status != PersonalStatus.Available || _personal.CanReuse(page, current);
        if (reusable && _publishedPersonalOwner == _personal.Owner)
        {
            var updated = current;
            if (current.ScopeRank is { } rank && !_personal.IsFresh(rank))
            {
                AroundYouTarget(page.Query, recordUnavailable: true);
                updated = updated.ForPage(page, current.FromPage, null);
            }
            if (updated.Secondary is { } secondary && _enricher != null)
            {
                var compatible = _enricher.CurrentRow(page.Map, secondary);
                if (!ReferenceEquals(compatible, secondary)) updated = updated.WithSecondary(compatible);
            }
            if (!ReferenceEquals(current, updated))
            {
                Personal = updated;
                PersonalChanged?.Invoke(Personal);
            }
            return false;
        }
        if (_personalLoad?.IsCompleted != false) CancelPersonal("contextChange");
        InvalidateDisplayedPersonal(page);
        return true;
    }

    private void InvalidateDisplayedPersonal(LeaderboardPage page)
    {
        _enrichedPersonal = null;
        Personal = new PersonalScoreSnapshot(page, PersonalStatus.Loading, "Loading your result.");
        PersonalChanged?.Invoke(Personal);
    }

    private void InvalidateChangedRealm(LeaderboardPage page)
    {
        CancelPersonal("contextChange");
        RemovePrimary(page.Query, "contextChange");
        CancelLoad("contextChange");
        Personal = null;
        Enrichment = null;
        Publish(new LeaderboardState(LoadStatus.Idle, "ScoreSaber realm changed. Reopen the leaderboard."));
    }

    private async Task RenewPersonalAsync(LeaderboardPage page, int generation, CancellationTokenSource source)
    {
        try { await LoadPersonalAsync(page, false, generation, source.Token, null); }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_personalRenewal, source)) _personalRenewal = null;
            source.Dispose();
        }
    }

    private bool IsFresh(LeaderboardPage page) => LeaderboardBlockCache.IsFresh(page.RetrievedAt, _now()) && HasCompatibleContext(page)
        && (!page.Query.IsScoreSaberFriends || _now() - page.FriendsContextConfirmedAt < RatingMetadataPolicy.Count);

    private Task StartLoad(LeaderboardQuery? query, bool refresh, LeaderboardPage? retainedPage = null,
        EnrichmentSnapshot? retainedEnrichment = null, PersonalScoreSnapshot? retainedPersonal = null)
    {
        var reason = query == null ? "selectionCleared" : refresh ? "refresh"
            : _current == null ? "selectionChanged" : !_current.Map.Equals(query.Map) ? "mapChanged"
            : _current.Provider != query.Provider ? "primaryChanged"
            : !_current.SameSelection(query) ? "scopeChanged"
            : _current.PageNumber != query.PageNumber ? "pageChanged" : "columnsChanged";
        if (reason != "pageChanged" && reason != "columnsChanged") CancelPersonal(reason);
        CancelLoad(reason);
        _visible = true;
        _current = query;
        Enrichment = null;
        Personal = null;
        if (query == null)
        {
            CancelRatings(reason: reason);
            Publish(new LeaderboardState(LoadStatus.Unsupported, "Select a published custom map (WIP and official maps are not supported in this slice)."));
            return Task.CompletedTask;
        }
        var generation = _generation;
        var cts = _cancellation = new CancellationTokenSource();
        _loadStarted = Stopwatch.GetTimestamp();
        _loadMode = _journal?.DiagnosticMode ?? BoardRunMode.Off;
        using var activity = _journal?.EnterCycle(generation, _loadMode, query.Scope);
        _loadActivity = _journal?.CurrentActivity;
        _journal?.Record(_loadMode, "cycle", "queued", query.Provider, cycle: generation);
        if (_metadata != null && retainedPage == null) StartRatings(query.Map, refresh, query.IsScoreSaberFriends);
        _load = LoadAsync(query, generation, cts, refresh, retainedPage, retainedEnrichment, retainedPersonal, reason == "pageChanged");
        _pending.Add(_load);
        _ = ForgetAsync(_load);
        return _load;
    }

    private void StartRatings(MapContext map, bool refresh, bool friends = false)
    {
        if (!map.Equals(_ratingMap) || refresh)
        {
            CancelRatings(keepDisplay: map.Equals(_ratingMap), reason: refresh ? "refresh" : "mapChanged");
            _ratingMap = map;
            _ratingCancellation = new CancellationTokenSource();
        }
        var token = _ratingCancellation!.Token;
        foreach (RatingProvider provider in Enum.GetValues(typeof(RatingProvider)))
        {
            if (_ratingLoads.TryGetValue(provider, out var active) && !active.IsCompleted) continue;
            StartRating(provider, map, refresh, friends, token);

        }
    }

    internal async Task AuthenticationChangedAsync(bool ready)
    {
        if (_ratingMap is not { } map || _ratingCancellation == null) return;
        var change = ++_authenticationChange;
        var token = _ratingCancellation.Token;
        if (!ready && _ratings.TryGetValue(RatingProvider.BeatLeader, out var value) && value.Authenticated)
        {
            _ratings.Remove(RatingProvider.BeatLeader);
            RatingsChanged?.Invoke();
        }
        // The original load can still supply ranking status to secondary enrichment.
        if (_ratingLoads.TryGetValue(RatingProvider.BeatLeader, out var active) && !active.IsCompleted)
        {
            try { await active; }
            catch (OperationCanceledException) { }
        }
        if (token.IsCancellationRequested || change != _authenticationChange || ready && CompletePublicBeatLeader(map)) return;
        StartRating(RatingProvider.BeatLeader, map, false, false, token, demand: false);
    }

    private bool CompletePublicBeatLeader(MapContext map) =>
        _ratings.TryGetValue(RatingProvider.BeatLeader, out var current) && current.Key.Map.Equals(map)
        && CompletePublicBeatLeader(current)
        && _now() - current.ConfirmedAt < RatingMetadataPolicy.Ranked;

    private static bool CompletePublicBeatLeader(RatingMapMetadata current) =>
        !current.Authenticated && current.BeatLeader is
            { Status: 3, Normal: { Stars: > 0, Tech: not null, Acc: not null, Pass: not null } };

    private void StartRating(RatingProvider provider, MapContext map, bool refresh, bool friends, CancellationToken token, bool demand = true)
    {
        using var scope = _journal?.EnterCycle(_generation, _loadMode);
        if (_journal?.CurrentActivity is { } operation) _ratingActivities[provider] = operation;
        if (provider == RatingProvider.BeatLeader)
        {
            CancelBeatLeaderRating();
            _beatLeaderRatingCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            token = _beatLeaderRatingCancellation.Token;
        }
        var activity = _journal?.CurrentActivity;
        var started = StartOperation(activity, provider, "rating");
        var task = ResolveRatingAsync(RatingMapKey.For(provider, map), refresh, friends, demand, token);
        if (started != 0) _ = ObserveOperationAsync(task, activity!, provider, "rating", started, token);
        _ratingLoads[provider] = task;
        _pending.Add(task);
        _ = ForgetAsync(task);
    }

    private async Task<RatingMapMetadata?> ResolveRatingAsync(RatingMapKey key, bool refresh, bool friends, bool demand, CancellationToken token)
    {
        void Display(RatingMapMetadata value)
        {
            if (token.IsCancellationRequested) return;
            _ratings[key.Provider] = value;
            RatingsChanged?.Invoke();
        }
        if (key.Provider == RatingProvider.BeatLeader && AuthenticatedRatings != null
            && (refresh || !CompletePublicBeatLeader(key.Map)))
        {
            if (!refresh && await _metadata!.GetFreshAsync(key, token) is { } publicEntry && CompletePublicBeatLeader(publicEntry))
            {
                Display(publicEntry);
                return publicEntry;
            }
            if (demand && _journal?.Mode == BoardRunMode.Normal) AuthenticationNeeded?.Invoke();
            var value = await AuthenticatedRatings(key, refresh, token);
            if (token.IsCancellationRequested) return null;
            if (value != null)
            {
                Display(value);
                return value;
            }
            if (_ratings.TryGetValue(key.Provider, out var previous) && previous.Authenticated)
            {
                _ratings.Remove(key.Provider);
                RatingsChanged?.Invoke();
            }
        }
        var resolved = await _metadata!.ResolveAsync(key, refresh, Display, token,
            requireRecentScoreSaberContext: friends && key.Provider == RatingProvider.ScoreSaber);
        if (!token.IsCancellationRequested && resolved != null) _ = CurveFor(resolved);
        return resolved;
    }

    // Start with the map, independently of score requests. Page changes and You share the same load.
    private Task<PointsCurve?>? CurveFor(RatingMapMetadata map)
    {
        if (!EstimatePoints || LoadScoreSaberCurve == null || _ratingCancellation == null || _current?.Provider != RatingProvider.BeatLeader
            || !_current.Map.Equals(map.Key.Map) || (_pointsColumns & PointsColumns.ScoreSaber) == 0
            || !LocalPoints.SupportsCurve(map)) return null;
        if (ReferenceEquals(_curve.Map, map)) return _curve.Load;
        var load = LoadScoreSaberCurve(map, _ratingCancellation.Token);
        _curve = (map, load);
        _pending.Add(load);
        _ = ForgetAsync(load);
        return load;
    }

    private void CancelBeatLeaderRating()
    {
        if (_beatLeaderRatingCancellation == null) return;
        _beatLeaderRatingCancellation.Cancel();
        _beatLeaderRatingCancellation.Dispose();
        _beatLeaderRatingCancellation = null;
        if (_ratingMap != null) _metadata?.CancelPending(RatingMapKey.For(RatingProvider.BeatLeader, _ratingMap));
    }

    private void CancelRatings(bool keepDisplay = false, string reason = "selectionChanged")
    {
        foreach (var entry in _ratingActivities)
        {
            entry.Value.CancellationReason = reason;
            if (_ratingLoads.TryGetValue(entry.Key, out var load) && !load.IsCompleted)
                _journal?.Record(entry.Value.Mode, "operation", "cancellationRequested", entry.Key, cycle: entry.Value.Cycle,
                    operation: entry.Value.Id, data: new { type = "rating", reason });
        }
        _ratingActivities.Clear();
        CancelBeatLeaderRating();
        _ratingCancellation?.Cancel();
        _ratingCancellation?.Dispose();
        _ratingCancellation = null;
        _metadata?.CancelPending();
        _ratingLoads.Clear();
        _curve = default;
        _ratingMap = null;
        if (keepDisplay || _ratings.Count == 0) return;
        _ratings.Clear();
        RatingsChanged?.Invoke();
    }

    private long StartOperation(DiagnosticJournal.Activity? activity, RatingProvider provider, string type)
    {
        if (activity == null || _journal == null) return 0;
        _journal.Record(activity.Mode, "operation", "started", provider, cycle: activity.Cycle, operation: activity.Id, data: new { type });
        return Stopwatch.GetTimestamp();
    }

    private async Task ObserveOperationAsync(Task task, DiagnosticJournal.Activity activity, RatingProvider provider, string type,
        long started, CancellationToken token)
    {
        try { await task; }
        catch { /* Functional callers observe the original task. */ }
        finally
        {
            var result = task.Status == TaskStatus.RanToCompletion
                ? task is Task<PersonalScoreSnapshot> personal ? personal.Result.Status.ToString()
                : task is Task<RatingMapMetadata?> rating ? rating.Result?.Ranking.ToString() ?? "noMetadata" : null
                : null;
            _journal!.Record(activity.Mode, "operation", task.IsCanceled || token.IsCancellationRequested ? "cancelled"
                : task.IsFaulted || result == PersonalStatus.Error.ToString() ? "failed" : result == "noMetadata" ? "unavailable" : "completed",
                provider, DiagnosticJournal.Milliseconds(started), cycle: activity.Cycle, operation: activity.Id,
                data: new { type, reason = activity.EffectiveCancellationReason, result });
        }
    }

    private async Task ForgetAsync(Task task)
    {
        try { await task; }
        catch { /* The caller observes failures; this continuation only tracks/drains lifetime. */ }
        finally
        {
            _pending.Remove(task);
            if (_pending.Count == 0) _journal?.Flush();
        }
    }

    private async Task LoadAsync(LeaderboardQuery query, int generation, CancellationTokenSource cts, bool refresh,
        LeaderboardPage? retainedPage, EnrichmentSnapshot? retainedEnrichment, PersonalScoreSnapshot? retainedPersonal,
        bool visualPageChanged)
    {
        var started = _loadStarted;
        var mode = _loadMode;
        _journal?.Record(mode, "cycle", "started", query.Provider, cycle: generation,
            data: new { scope = query.Scope, columns = (int)_pointsColumns, visualPage = query.PageNumber,
                visualSize = query.PageSize, primaryNetworkSize = query.IsScoreSaberFriends ? ScoreSaberFriends.NetworkPageSize
                    : _blocks == null ? query.PageSize : LeaderboardBlockCache.BlockSize,
                enrichmentNetworkSize = 100,
                strategy = query.Selection != LeaderboardScope.Global ? "cache-personal"
                    : _blocks != null && query.PageNumber > 10 ? "cache-percentile-relative100-personal" : "cache-top100-personal" });
        var primaryPublished = false;
        var activity = _journal?.CurrentActivity;
        var terminal = false;
        try
        {
            if (refresh)
            {
                if (query.IsScoreSaberFriends) FriendsLoader?.Clear();
                _missing?.Refresh(query.Map);
                RemovePrimary(query, "refresh");
                _enricher?.ClearTop(query.Map);
                _blocks?.Clear(query.Map);
                _personal?.ClearRanks(query.Map);
                if (_blocks != null)
                    foreach (var key in new List<LeaderboardQuery>(_cache.Keys))
                        if (key.Map.Equals(query.Map)) RemovePrimary(key, "refresh");
                if (_provider is PrimaryLeaderboardProvider primary)
                {
                    if (query.Provider == RatingProvider.BeatLeader) primary.ClearBeatLeaderMetadata(query.Map);
                    primary.ClearScoreSaberMetadata(query.Map);
                    _personal?.ClearScoreSaberCache(query.Map);
                    _enricher?.ClearScoreSaberCache(query.Map);
                    // Cached pages also carry the previous map metadata and SS PP applicability.
                    var related = new List<LeaderboardQuery>();
                    foreach (var key in _cache.Keys)
                        if ((key.Provider == query.Provider || key.Provider == RatingProvider.ScoreSaber)
                            && key.Map.Equals(query.Map)) related.Add(key);
                    foreach (var key in related) RemovePrimary(key, "refresh");
                }
            }
            var fromCache = _cache.TryGetValue(query, out var page) && IsFresh(page);
            if (!fromCache && retainedPage == null && page != null) RemovePrimary(query, "ttl");
            _journal?.Record(mode, "cache", retainedPage != null || fromCache ? "primary:hit" : "primary:miss", query.Provider,
                value: _cache.Count, cycle: generation, data: mode != BoardRunMode.Off && fromCache ? page?.DiagnosticCacheUsage?.Hit() : null);
            if (retainedPage != null) page = retainedPage;
            else if (!fromCache && !query.IsScoreSaberFriends && _blocks?.TryLoadVisual(query) is { } blockPage)
            {
                page = blockPage;
                fromCache = true;
            }
            else if (!fromCache)
            {
                Publish(new LeaderboardState(LoadStatus.Loading, "Loading " + query.ProviderName + "…"));
                await Task.Delay(150, cts.Token);
                if (query.IsScoreSaberFriends) (page, fromCache) = await LoadFriendsAsync(query, cts.Token);
                else if (_blocks != null) page = await _blocks.LoadVisualAsync(query, _provider, cts.Token);
                else if (query.Provider == RatingProvider.BeatLeader && _provider is PrimaryLeaderboardProvider router)
                {
                    var progress = new Progress<LeaderboardPage>(scores =>
                    {
                        if (primaryPublished || !_visible || generation != _generation || cts.IsCancellationRequested) return;
                        Publish(PageState(scores, false, mapMetadataPending: true));
                    });
                    page = await router.LoadBeatLeaderAsync(query, cts.Token, progress);
                }
                else page = await _provider.LoadAsync(query, cts.Token);
            }
            if (!_visible || generation != _generation || cts.IsCancellationRequested) return;
            if (page == null || !query.Equals(page.Query)) throw new InvalidOperationException("Provider returned a different query.");
            if (!HasCompatibleContext(page)) throw new ProviderException("ScoreSaber realm changed during the score request.");
            if (_cache.Count >= 32 && !_cache.ContainsKey(query))
            {
                LeaderboardQuery? oldest = null;
                foreach (var item in _cache)
                    if (oldest == null || item.Value.RetrievedAt < _cache[oldest].RetrievedAt) oldest = item.Key;
                if (oldest != null)
                {
                    RemovePrimary(oldest, "capacity");
                }
            }
            if (!query.IsScoreSaberFriends)
            {
                if (!_cache.TryGetValue(query, out var existing) || !ReferenceEquals(existing, page))
                {
                    RemovePrimary(query, "replaced");
                    page.DiagnosticCacheUsage = _journal?.NewCacheUsage();
                }
                _cache[query] = page;
            }
            if (!fromCache && retainedPage == null && page.Scope == "global")
                _metadata?.RecordGlobalTotal(RatingMapKey.For(query.Provider, page.Map), page.Total);
            primaryPublished = true;
            if (retainedPage == null)
            {
                Publish(PageState(page, fromCache));
                if (page.Query.IsScoreSaberFriends) FriendsLoader?.RecordVisual(page, handoff: false);
                else _blocks?.RecordVisual(page, _journal?.Mode == BoardRunMode.Normal);
            }
            _journal?.Record(mode, "ready", "primary", query.Provider, DiagnosticJournal.Milliseconds(started), page.Rows.Count, cycle: generation);
            var personalTask = _personal == null ? Task.CompletedTask : LoadPersonalAsync(page, refresh, generation, cts.Token, retainedPersonal);
            var enrichmentTask = _enricher == null || page.Rows.Count == 0 || !CanUsePage(page)
                ? Task.CompletedTask : _enricher.EnrichAsync(page, snapshot =>
                {
                    if (generation != _generation || cts.IsCancellationRequested || !CanUsePage(page)) return;
                    Enrichment = snapshot;
                    EnrichmentChanged?.Invoke(snapshot);
                }, refresh, cts.Token, _pointsColumns, retainedEnrichment?.Rows, _metadata == null ? null : _ratingLoads,
                    visualPageChanged: visualPageChanged, curveFor: CurveFor, estimatePoints: EstimatePoints);
            await Task.WhenAll(personalTask, enrichmentTask);
            if (!cts.IsCancellationRequested)
            {
                _journal?.Record(mode, "ready", "secondaryAndPersonal", query.Provider, DiagnosticJournal.Milliseconds(started),
                    Enrichment?.Rows.Count ?? 0, cycle: generation);
                _journal?.Record(mode, "cycle", "completed", query.Provider, DiagnosticJournal.Milliseconds(started), cycle: generation);
                terminal = true;
                _journal?.Record(mode, "cacheSize", "primary", value: _cache.Count, cycle: generation);
                _journal?.Record(mode, "cacheSize", "secondary", value: _enricher?.CacheCount ?? 0, cycle: generation);
                _journal?.Record(mode, "cacheSize", "top100", value: _enricher?.TopCount ?? 0, cycle: generation);
                _journal?.Record(mode, "cacheSize", "personal", value: _personal?.CacheCount ?? 0, cycle: generation);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_visible && generation == _generation && !cts.IsCancellationRequested)
            {
                terminal = true;
                if (mode != BoardRunMode.Off)
                    _journal?.Record(mode, "cycle", "failed", query.Provider, DiagnosticJournal.Milliseconds(started), cycle: generation,
                        data: new { stage = primaryPublished ? "secondaryOrPersonal" : "primary", category = ex is Newtonsoft.Json.JsonException ? "deserialize"
                            : ex is System.Net.Http.HttpRequestException ? "network" : ex is ProviderException pe && pe.StatusCode.HasValue ? "httpError"
                            : ex is ProviderException && activity?.LastHttpOutcome is "timeout" or "responseRejected" ? activity.LastHttpOutcome
                            : ex is OperationCanceledException ? "budgetOrCancellation" : "processing", reason = ex.GetType().Name,
                            request = activity?.LastRequest, lastHttpOutcome = activity?.LastHttpOutcome });
                RequestFailed?.Invoke(query, ex);
                if (!primaryPublished)
                    Publish(new LeaderboardState(ex is ProviderException error && error.Unsupported ? LoadStatus.Unsupported : LoadStatus.Error, ex is ProviderException ? ex.Message : query.ProviderName + " data unavailable. Use Refresh to retry."));
                else if (Enrichment != null)
                {
                    Enrichment = SecondaryEnricher.FailPending(Enrichment, "Secondary enrichment failed. Refresh to retry.");
                    EnrichmentChanged?.Invoke(Enrichment);
                }
            }
        }
        finally
        {
            if (!terminal && cts.IsCancellationRequested && mode != BoardRunMode.Off)
                _journal?.Record(mode, "cycle", "cancelled", query.Provider, DiagnosticJournal.Milliseconds(started), cycle: generation,
                    data: new { reason = activity?.CancellationReason ?? "caller" });
            if (ReferenceEquals(_cancellation, cts)) _cancellation = null;
            cts.Dispose();
            _journal?.Flush();
        }
    }

    private async Task<(LeaderboardPage, bool)> LoadFriendsAsync(LeaderboardQuery query, CancellationToken token)
    {
        if (FriendsLoader == null || query.FriendsFilter == null || query.Map.Mode != "Standard")
        {
            FriendsLoader?.Clear();
            throw new ProviderException("ScoreSaber Friends: Steam membership or map context unavailable.", unsupported: true);
        }
        if (!_ratingLoads.TryGetValue(RatingProvider.ScoreSaber, out var load)
            || await load is not { ScoreSaberRealmId: not null, ScoreSaberMaxScore: > 0 } metadata
            || !long.TryParse(metadata.LeaderboardId, out var leaderboardId))
        {
            FriendsLoader.Clear();
            throw new ProviderException("ScoreSaber Friends: compatible realm or MaxScore unavailable.", unsupported: true);
        }
        token.ThrowIfCancellationRequested();
        var map = new ScoreSaberMapMetadata(query.Map, metadata.Status.ToUpperInvariant(), metadata.Difficulty,
            metadata.ScoreSaberRealmId, metadata.ScoreSaberMaxScore, leaderboardId);
        var (selection, retrievedAt, cached) = await FriendsLoader.LoadAsync(query, map, query.FriendsFilter, query.HideNa, token);
        return (new LeaderboardPage(query, new List<ScoreRow>(selection.Rows), selection.Total, retrievedAt, metadata: map)
            { Friends = selection, FriendsContextConfirmedAt = metadata.ConfirmedAt, AuthenticatedScores = true }, cached);
    }

    private async Task LoadPersonalAsync(LeaderboardPage page, bool refresh, int generation, CancellationToken token,
        PersonalScoreSnapshot? retained)
    {
        bool Current() => _visible && generation == _generation && !token.IsCancellationRequested && ReferenceEquals(page, State.Page);
        if (!Current()) return;
        var result = retained;
        if (result != null && !_personal!.CanReuse(page, result)) result = null;
        for (var attempt = 0; result == null || result.Status == PersonalStatus.Loading; attempt++)
        {
            if (!Current()) return;
            if (!HasCompatibleContext(page))
            {
                InvalidateChangedRealm(page);
                return;
            }
            if (Personal is not { Status: PersonalStatus.Loading } loading || !ReferenceEquals(page, loading.Page))
                InvalidateDisplayedPersonal(page);
            var reuse = _personalLoad is { IsCompleted: false };
            if (_personalLoad?.IsCompletedSuccessfully == true)
                reuse = (_personalLoad.Result.Status == PersonalStatus.Available || LeaderboardBlockCache.IsFresh(_personalStarted, _now()))
                    && _personal!.CanReuse(page, _personalLoad.Result);
            if (reuse && page.Friends is { } friends)
                reuse = !friends.Complete && _personalLoad!.IsCompletedSuccessfully
                    && _personalLoad.Result.Page.Metadata?.MaxScore == page.Metadata?.MaxScore
                    && _personalLoad.Result.Page.Metadata?.LeaderboardId == page.Metadata?.LeaderboardId;
            if (!reuse)
            {
                CancelPersonal("ttl");
                var owner = _personalCancellation = new CancellationTokenSource();
                _personalStarted = _now();
                using var scope = _journal?.EnterCycle(generation, _loadMode);
                _personalActivity = _journal?.CurrentActivity;
                var started = StartOperation(_personalActivity, page.Query.Provider, "personal");
                _personalLoad = _personal!.LoadAsync(page, refresh, owner.Token);
                if (started != 0) _ = ObserveOperationAsync(_personalLoad, _personalActivity!, page.Query.Provider, "personal", started, owner.Token);
                _pending.Add(_personalLoad);
                _ = ForgetAsync(_personalLoad);
            }
            else _journal?.Record(_loadMode, "cache", _personalLoad!.IsCompleted ? "personal:pageReuse" : "personal:deduplicated",
                page.Query.Provider);
            var operation = _personalLoad!;
            try { result = await operation; }
            catch (OperationCanceledException) when (!Current() || !ReferenceEquals(operation, _personalLoad)) { return; }
            if (!Current() || !ReferenceEquals(operation, _personalLoad)) return;
            if (reuse || !ReferenceEquals(page, result.Page)) result = _personal!.Rebase(page, result);
            if (result.Status != PersonalStatus.Loading && _personal!.CanReuse(page, result)) break;
            var ownerChanged = !_personal!.IsCurrent(operation.Result.LocalPlayer);
            if (attempt != 0 || !reuse && !ownerChanged && HasCompatibleContext(page))
            {
                result = _personal.Unavailable(page);
                break;
            }
            CancelPersonal(ownerChanged ? "identityChanged" : "contextChange");
            result = null;
        }
        if (!Current()) return;
        if (!HasCompatibleContext(page)) { InvalidateChangedRealm(page); return; }
        if (result.Status == PersonalStatus.Available && !_personal!.CanReuse(page, result)) result = _personal.Unavailable(page);
        _publishedPersonalOwner = _personal!.Owner;
        Personal = result;
        AroundYouTarget(page.Query, recordUnavailable: true);
        if (page.Query.IsScoreSaberFriends)
            _journal?.Record(_loadMode, "friendsRank", result.ScopeRank != null ? "confirmed" : "unknown",
                RatingProvider.ScoreSaber, cycle: generation, data: new
                {
                    source = result.ScopeRank?.Source.ToString(), result = result.Status.ToString(),
                    reused = result.ScopeRank?.Source == ScopeRankSource.CachedBlock
                });
        PersonalChanged?.Invoke(result);
        if (_enricher == null || result.Status != PersonalStatus.Available || result.FromPage || result.Score == null) return;
        // Reuse the existing bounded enrichment/cache and exact-ID checks for one additional visible row.
        // This page is private to enrichment; the primary page/order is never replaced.
        var score = result.Score;
        var reusable = _enrichedPersonal;
        if (result.Secondary == null && reusable?.Secondary != null && _personal!.CanReuse(page, reusable) && reusable.Score?.ScoreId == score.ScoreId
            && reusable.Score.Player.ProfileId == score.Player.ProfileId)
            result = result.WithSecondary(_enricher.CurrentRow(page.Map, reusable.Secondary));
        var row = new ScoreRow(score.Player, score.ScoreId, "You", score.Rank ?? 0, score.Score,
            score.Accuracy, score.Points, score.Timeset, score.Modifiers,
            playDetails: score.PlayDetails, profile: score.Profile, matchFields: score.MatchFields);
        var personalPage = new LeaderboardPage(page.Query, new[] { row }, page.Total, page.RetrievedAt);
        EnrichmentSnapshot? latest = null;
        try
        {
            await _enricher.EnrichAsync(personalPage, snapshot =>
            {
                latest = snapshot;
                if (!Current() || !_personal!.CanReuse(page, result)) return;
                Personal = result.WithSecondary(snapshot.Rows[0]);
                _enrichedPersonal = Personal;
                PersonalChanged?.Invoke(Personal);
            }, refresh, token, _pointsColumns, result.Secondary == null ? null : new[] { result.Secondary },
                _metadata == null ? null : _ratingLoads, relativeRank: SecondaryEnricher.MidRank(page), curveFor: CurveFor,
                estimatePoints: EstimatePoints);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            if (!Current() || !_personal!.CanReuse(page, result)) return;
            if (latest != null)
            {
                Personal = result.WithSecondary(SecondaryEnricher.FailPending(latest, "Personal secondary data unavailable. Refresh to retry.").Rows[0]);
                PersonalChanged?.Invoke(Personal);
            }
            RequestFailed?.Invoke(page.Query, error);
        }
    }

    private static LeaderboardState PageState(LeaderboardPage page, bool cached, bool mapMetadataPending = false) =>
        new LeaderboardState(page.Rows.Count == 0 ? LoadStatus.Empty : LoadStatus.Ready,
            page.Rows.Count == 0 ? "No scores returned for this map/context." : page.Provider + " · " + page.Query.Selection + " · " + page.Context + " · Page " + page.PageNumber + "/" + page.TotalPages + (cached ? " · cached" : ""), page, cached, mapMetadataPending);

    private void Publish(LeaderboardState state) { State = state; Changed?.Invoke(state); }

    public void Hide(string reason = "hidden")
    {
        CancelLoad(reason);
        CancelRatings(reason: reason);
        CancelPersonal(reason);
        Personal = null;
    }

    public void SuspendSelection(MapContext map)
    {
        CancelLoad("scopeChanged");
        CancelPersonal("scopeChanged");
        if (!map.Equals(_ratingMap)) CancelRatings(reason: "mapChanged");
        Publish(new LeaderboardState(LoadStatus.Loading, "Resolving leaderboard scope…"));
    }

    private void CancelPersonal(string reason)
    {
        if (_personalActivity != null)
        {
            _personalActivity.CancellationReason = reason;
            if (_personalLoad?.IsCompleted == false)
                _journal?.Record(_personalActivity.Mode, "operation", "cancellationRequested", _current?.Provider,
                    cycle: _personalActivity.Cycle, operation: _personalActivity.Id, data: new { type = "personal", reason });
        }
        _personalActivity = null;
        _personalCancellation?.Cancel();
        _personalCancellation?.Dispose();
        _personalCancellation = null;
        _personalLoad = null;
        _enrichedPersonal = null;
    }

    public void InvalidatePersonalAfterPlay(MapContext map)
    {
        CancelPersonal("gameplay");
        _missing?.Refresh(map);
        _enricher?.InvalidateAfterPlay(map);
        _personal?.ClearCache();
        _blocks?.Clear(map);
        FriendsLoader?.Clear();
        Personal = null;
        foreach (var query in new List<LeaderboardQuery>(_cache.Keys))
            if (query.Map.SameDifficulty(map)) RemovePrimary(query, "gameplay");
    }

    private void CancelLoad(string reason)
    {
        if (_loadActivity != null) _loadActivity.CancellationReason = reason;
        _visible = false;
        _personalRenewal?.Cancel();
        _personalRenewal = null;
        if (_cancellation is { IsCancellationRequested: false } && _current != null)
            _journal?.Record(_loadMode, "cycleCancelled", reason, _current.Provider,
                DiagnosticJournal.Milliseconds(_loadStarted), cycle: _generation, operation: _loadActivity?.Id ?? 0);
        _loadActivity = null;
        ++_generation;
        _cancellation?.Cancel();
        _cancellation = null;
        _current = null;
    }

    public async Task DrainAsync()
    {
        try { await Task.WhenAll(new List<Task>(_pending)); }
        catch (OperationCanceledException) { }
        finally { if (_metadata != null) await _metadata.FlushAsync(); }
    }
    private void RemovePrimary(LeaderboardQuery key, string reason)
    {
        if (!_cache.TryGetValue(key, out var removed)) return;
        _cache.Remove(key);
        _journal?.CacheRemoved("primary", reason, key.Provider, removed.DiagnosticCacheUsage, _cache.Count);
    }

    public void ClearCache()
    {
        if (_journal == null) _cache.Clear();
        else foreach (var key in new List<LeaderboardQuery>(_cache.Keys)) RemovePrimary(key, "clear");
        _blocks?.Clear(); _enricher?.ClearCache(); _personal?.ClearCache(); FriendsLoader?.Clear();
    }

    public void InvalidateCountry(LeaderboardQuery selection)
    {
        if (selection.Selection != LeaderboardScope.Country || selection.PlayerId is not { } owner
            || selection.Country is not { } country) return;
        var expired = new List<LeaderboardQuery>();
        foreach (var key in _cache.Keys)
            if (key.Provider == selection.Provider && key.Selection == LeaderboardScope.Country
                && key.PlayerId == owner && key.Country == country) expired.Add(key);
        foreach (var key in expired) RemovePrimary(key, "contextChange");
        _blocks?.ClearCountry(selection.Provider, owner, country);
    }
    internal Task BeatLeaderFollowingChangedAsync(string owner)
    {
        bool Matches(LeaderboardQuery query) => query.Provider == RatingProvider.BeatLeader
            && query.Selection == LeaderboardScope.Following && query.PlayerId == owner;
        foreach (var key in new List<LeaderboardQuery>(_cache.Keys))
            if (Matches(key)) RemovePrimary(key, "contextChange");
        _blocks?.ClearBeatLeaderFollowing(owner);
        return _visible && _current is { } query && Matches(query) ? StartLoad(query, refresh: false) : Task.CompletedTask;
    }

    public void NotifyIdentityChanged()
    {
        FriendsLoader?.Clear();
        CancelPersonal("identityChanged");
        _personal?.ClearCache();
        if (State.Page is { } page && _visible) InvalidateDisplayedPersonal(page);
        else Personal = null;
        if (!_visible || _current == null) return;
        var query = _current;
        // Global rows keep the same selection across owner discovery. Let the existing load supply
        // the block, then resolve You against the current owner.
        if (query.Selection == LeaderboardScope.Global)
        {
            if (State.Status == LoadStatus.Loading || State.MapMetadataPending) return;
            if (State.Page is { } visible && IsFresh(visible))
            {
                _ = StartPersonalRenewal(visible);
                return;
            }
        }
        _ = StartLoad(query, false);
    }
}


