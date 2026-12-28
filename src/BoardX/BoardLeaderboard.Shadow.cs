using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;

namespace BoardX;

internal sealed partial class BoardLeaderboard
{
    private BeatLeaderObserver? _beatLeaderObserver;
    private LeaderboardCoreSwitchObserver? _switchObserver;
    private bool _switchObserverChecked;
    private CancellationTokenSource? _handoffCancellation;
    private readonly ShadowHandoffTransition _handoffTransition = new();
    private ShadowNavigation? _shadowNavigation;
    private Task<LeaderboardQuery?>? _shadowResolution;
    private CancellationTokenSource? _shadowCancellation;
    private LeaderboardQuery? _shadowQuery;
    private Task? _shadowLoad;
    private int _shadowEpoch;
    private RatingProvider? _runtimeProvider;
    private LeaderboardScope? _runtimeScope;
    private bool _handoffPending;
    private bool _shadowScheduled;
    private (ShadowNavigation Navigation, bool Reopened)? _normalExitNavigation;

    private sealed class Handoff(LeaderboardQuery source, long started, long requests, double? retainedMs)
    {
        internal LeaderboardQuery Source = source;
        internal double? RetainedMs = retainedMs;
        internal LeaderboardQuery? Target;
        internal long Started = started;
        internal long Requests = requests;
        internal long Id;
        internal bool Finished;
        internal double? PrimaryMs;
    }

    private Handoff? _handoff;

    private void UpdateHandoffObserver()
    {
        if (!AcceptSelection || !_activeSettings.HandoffEnabled)
        {
            Cleanup(() => _switchObserver?.Dispose());
            _switchObserver = null;
            _switchObserverChecked = false;
            if (!_activeSettings.HandoffEnabled && _handoffTransition.OriginalHidden)
                StopShadowNavigation("handoffDisabled");
            if (_handoff is { } handoff && !_activeSettings.HandoffEnabled)
            {
                var wasPending = _handoffPending;
                _journal.Record(BoardRunMode.Normal, "handoff", "rejected", handoff.Source.Provider,
                    data: new { reason = "handoffDisabled", contextHandoff = false });
                _journal.Flush();
                ClearHandoff();
                if (AcceptSelection && _view?.Visible == true)
                {
                    if (wasPending) RestoreIndependentContext();
                    else if (_shadowNavigation == null) ResetShadowNavigation();
                }
            }
            return;
        }
        if (_switchObserverChecked) return;
        _switchObserverChecked = true;
        AttachSwitchObserver();
    }

    private void AttachSwitchObserver()
    {
        var observer = new LeaderboardCoreSwitchObserver(this, OnLeaderboardCoreDestination);
        try
        {
            if (observer.Attach()) _switchObserver = observer;
            else
            {
                observer.Dispose();
                _logger.Debug("BoardX handoff: LeaderboardCore selection hook unavailable");
            }
        }
        catch (Exception error)
        {
            observer.Dispose();
            _logger.Warn("BoardX handoff selection hook: " + error.GetType().Name);
        }
    }

    private void OnLeaderboardCoreDestination(string callback, LeaderboardDestination destination, bool confirmed)
    {
        if (!AcceptSelection || !_activeSettings.HandoffEnabled) return;
        var visible = _view?.Visible == true;
        var navigation = _shadowNavigation;
        var source = navigation?.Query.Provider;
        var decision = !visible && navigation?.Query.Map.Equals(_map) == true
            ? _handoffTransition.OnDestination(destination, confirmed, source)
            : DestinationDecision.Retain;
        _journal.Record(BoardRunMode.Shadow, "navigation", confirmed ? "destinationConfirmed" : "destinationPredicted",
            source, value: navigation?.Query.PageNumber ?? 0,
            data: new { callback, destination = destination.ToString(), decision = decision.ToString(),
                epoch = _shadowEpoch, boardVisible = visible, scope = navigation?.Query.Scope,
                elapsedMs = _handoffTransition.ElapsedMs(DateTimeOffset.UtcNow) });
        if (confirmed && destination != LeaderboardDestination.BoardX)
        {
            if (destination != LeaderboardDestination.BeatLeader)
            {
                _beatLeaderObserver?.EndSelection();
                _normalExitNavigation = null;
            }
            if (destination != LeaderboardDestination.ScoreSaber) _scoreSaberObserver?.EndSelection();
        }
        if (decision == DestinationDecision.Intermediate && source is { } original)
            OnOriginalHidden(original); // Anchor Grace even if the original hide callback was absent.
        if (decision == DestinationDecision.Arm && navigation != null)
            _journal.Record(BoardRunMode.Shadow, "behavior", "handoffDestinationSelected", source,
                value: navigation.Query.PageNumber, data: new { scope = navigation.Query.Scope });
    }

    private void AttachBeatLeaderObserver()
    {
        var observer = new BeatLeaderObserver(ObserveBeatLeader, reason =>
        {
            if (reason == "originalHidden") OnOriginalHidden(RatingProvider.BeatLeader);
            else if (CanObserve)
                StopShadowNavigation(reason);
        }) { Modes = _modes };
        try
        {
            observer.Attach();
        }
        catch (Exception error)
        {
            observer.Dispose();
            if (_compatibility.BeatLeaderActive)
                _logger.Debug($"BoardX BeatLeader observer ({observer.ApiVariant ?? "API unresolved"}): navigation unavailable, comparator skipped. {error.Message}");
            return;
        }

        _beatLeaderObserver = observer;
        _logger.Debug($"BoardX BeatLeader observer ({observer.ApiVariant}): navigation attached");
        try
        {
            observer.AttachComparator(ObserveBeatLeaderPublication);
            _logger.Debug($"BoardX BeatLeader observer ({observer.ApiVariant}): comparator attached");
        }
        catch (Exception error)
        {
            _logger.Debug($"BoardX BeatLeader observer ({observer.ApiVariant}): comparator unavailable. {error.Message}");
        }
    }

    private void ObserveBeatLeader(ShadowNavigation? navigation, bool reopened)
    {
        if (!AcceptSelection || !_activeSettings.ShadowMode || _providerMenuReturn != null) return;
        if (_view?.Visible == true)
        {
            _normalExitNavigation = navigation == null ? null : (navigation, reopened);
            return;
        }
        if (navigation == null)
        {
            StopShadowNavigation("unsupportedOriginalContext");
            return;
        }
        AcceptShadowNavigation(navigation, reopened);
    }

    private void AcceptPendingOriginal()
    {
        var pending = _normalExitNavigation;
        _normalExitNavigation = null;
        if (pending is { } intent && CanObserve && intent.Navigation.Query.Map.Equals(_map) && _shadowNavigation == null)
            AcceptShadowNavigation(intent.Navigation, intent.Reopened);
    }

    private void ObserveBeatLeaderPublication(ShadowNavigation navigation, IReadOnlyList<SnapshotRow> rows)
    {
        if (!CanObserve || _shadowNavigation != navigation || rows.Count == 0) return;
        _ = CompareBeatLeaderPublicationAsync(navigation, rows, DateTimeOffset.UtcNow, _shadowEpoch);
    }

    private async Task CompareBeatLeaderPublicationAsync(ShadowNavigation navigation, IReadOnlyList<SnapshotRow> rows, DateTimeOffset publishedAt, int epoch)
    {
        await Task.Yield();
        var load = _shadowLoad;
        if (load != null) await load;
        if (!CanObserve || _shadowEpoch != epoch || _shadowNavigation != navigation || _shadowQuery is not { } query) return;
        var first = rows[0].Position;
        var last = rows[rows.Count - 1].Position;
        var snapshot = _observed = new ShadowSnapshot(query, first, last, null, rows, publishedAt);
        _journal.Record(BoardRunMode.Shadow, "behavior", "originalPublished", query.Provider,
            value: query.PageNumber, data: new { scope = query.Scope, first, last });
        _ = CompareShadowAsync(snapshot);
    }

    private void AcceptShadowNavigation(ShadowNavigation navigation, bool reopened, bool published = false)
    {
        var previous = _shadowNavigation;
        if (_handoffTransition.Intermediate && previous != null && previous != navigation)
            _journal.Record(BoardRunMode.Shadow, "navigation", "retainedContextReplaced", navigation.Query.Provider,
                value: navigation.Query.PageNumber, data: new { scope = navigation.Query.Scope, epoch = _shadowEpoch,
                    elapsedMs = _handoffTransition.ElapsedMs(DateTimeOffset.UtcNow) });
        var action = published ? "originalPublished" : reopened ? "originalReopened" : previous == null ? "originalOpened"
            : previous == navigation ? "originalRepeatedRequest"
            : !previous.Query.SameSelection(navigation.Query) || previous.Owner != navigation.Owner
                ? "originalContextChanged" : "originalPageChanged";
        _journal.Record(BoardRunMode.Shadow, "behavior", action, navigation.Query.Provider,
            value: navigation.Query.PageNumber, data: new { scope = navigation.Query.Scope, contextHandoff = _activeSettings.HandoffEnabled,
                publication = published ? "published" : "requested", originalPage = navigation.OriginalPage ?? navigation.Query.PageNumber,
                paginationCompatible = navigation.PaginationCompatible });
        if (previous != navigation)
        {
            ResetShadowNavigation();
            if (navigation.Query.Provider == RatingProvider.BeatLeader) _observed = null;
            _shadowNavigation = navigation;
        }
        else
        {
            ++_shadowEpoch; // A reopen invalidates the pending close of the same context.
            _handoffTransition.Reset();
        }
        ScheduleShadowNavigation();
    }

    private void ScheduleShadowNavigation()
    {
        if (_shadowScheduled) return;
        _shadowScheduled = true;
        _ = RunScheduledNavigationAsync();
    }

    private async Task RunScheduledNavigationAsync()
    {
        // Never start REST work inside the original mod's Harmony callback.
        await Task.Yield();
        _shadowScheduled = false;
        if (!CanObserve || _shadowNavigation == null || _handoffTransition.OriginalHidden) return;
        if (_shadowNavigation.Query.Map.Equals(_map)) StartShadowNavigation();
        else _session.Hide("shadowMapPending");
    }

    private void StartShadowNavigation()
    {
        if (!CanObserve || _shadowNavigation is not { } navigation || !navigation.Query.Map.Equals(_map)) return;
        if (navigation.Query.IsScoreSaberFriends && !_activeSettings.HandoffEnabled) return;
        if (_shadowQuery != null)
        {
            _journal.Mode = BoardRunMode.Shadow;
            _shadowLoad = ObserveLoadAsync(_session.ShowAsync(_shadowQuery));
            return;
        }
        if (_shadowResolution != null) return;
        _journal.Mode = BoardRunMode.Shadow;
        var owner = _shadowCancellation = new CancellationTokenSource();
        _shadowResolution = _scopeResolver.ResolveObservedAsync(navigation, owner.Token);
        if (!_shadowResolution.IsCompleted) _session.SuspendSelection(navigation.Query.Map);
        _shadowLoad = RunShadowAsync(navigation, _shadowResolution, owner.Token);
    }

    private async Task RunShadowAsync(ShadowNavigation navigation, Task<LeaderboardQuery?> resolution, CancellationToken token)
    {
        try
        {
            var query = await resolution;
            if (token.IsCancellationRequested || _shadowNavigation != navigation || !CanObserve
                || _handoffTransition.OriginalHidden || !navigation.Query.Map.Equals(_map)) return;
            if (query == null)
            {
                StopShadowNavigation("selectionOwnerOrCountryUnavailable", keepNavigation: true);
                return;
            }
            _shadowQuery = query;
            UpdateShadowAvatars();
            await ObserveLoadAsync(_session.ShowAsync(query));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (_shadowNavigation == navigation && !token.IsCancellationRequested)
                StopShadowNavigation("shadowResolutionFailed", keepNavigation: true);
            _logger.Debug("BoardX shadow scope: " + error.GetType().Name);
        }
    }

    private void OnOriginalHidden(RatingProvider provider)
    {
        if (provider == RatingProvider.BeatLeader) _normalExitNavigation = null;
        if (_shadowNavigation?.Query.Provider != provider) return;
        if (!_handoffTransition.OnOriginalHidden(DateTimeOffset.UtcNow)) return;
        var epoch = ++_shadowEpoch;
        _journal.Record(BoardRunMode.Shadow, "navigation", "originalHidden", provider,
            data: new { epoch, retained = true });
        _ = CloseOriginalAsync(epoch);
    }

    private async Task CloseOriginalAsync(int epoch)
    {
        // LeaderboardCore may activate the destination on a later frame.
        await Task.Delay(ShadowHandoffTransition.Grace);
        if (_shadowEpoch == epoch && _view?.Visible != true && _registered && _menuActive)
            StopShadowNavigation("transitionExpired");
    }

    private void ResetShadowNavigation()
    {
        ClearShadowAvatars();
        ++_shadowEpoch;
        _handoffTransition.Reset();
        _shadowCancellation?.Cancel();
        _shadowCancellation?.Dispose();
        _shadowCancellation = null;
        _shadowNavigation = null;
        _shadowResolution = null;
        _shadowQuery = null;
        _shadowLoad = null;
        _normalExitNavigation = null;
        ClearHandoff();
    }

    private void ClearHandoff()
    {
        if (_handoff is { Finished: false } pending)
            _journal.Record(BoardRunMode.Normal, "handoff", "cancelRequested", pending.Source.Provider, operation: pending.Id);
        _handoffCancellation?.Cancel();
        _handoffCancellation?.Dispose();
        _handoffCancellation = null;
        _handoffPending = false;
        _handoff = null;
    }

    private void StopShadowNavigation(string reason, bool keepNavigation = false)
    {
        var navigation = _shadowNavigation;
        ResetShadowNavigation();
        if (keepNavigation) _shadowNavigation = navigation;
        _observed = null;
        _session.Hide(reason);
        _journal.Record(BoardRunMode.Shadow, "behavior", reason, navigation?.Query.Provider);
        _journal.Flush();
        if (_view?.Visible != true) _journal.Mode = BoardRunMode.Off;
    }

    private bool BeginHandoff()
    {
        if (!_activeSettings.HandoffEnabled) return false;
        if (_shadowNavigation is not { } navigation)
        {
            _journal.Record(BoardRunMode.Normal, "navigation", "unavailable", data: new { reason = "noObservedContext" });
            _journal.Record(BoardRunMode.Normal, "handoff", "rejected", data: new { reason = "noObservedContext" });
            return false;
        }
        if (!_handoffTransition.CanTransfer(DateTimeOffset.UtcNow))
        {
            _journal.Record(BoardRunMode.Normal, "handoff", "rejected", navigation.Query.Provider, data: new { reason = "handoffActivationTimeout" });
            StopShadowNavigation("handoffActivationTimeout");
            return false;
        }
        if (_map is not { } map || !navigation.Query.Map.Equals(map))
        {
            _journal.Record(BoardRunMode.Normal, "handoff", "rejected", navigation.Query.Provider,
                data: new { reason = "mapChanged", sourceScope = navigation.Query.Scope, sourcePage = navigation.Query.PageNumber });
            ResetShadowNavigation();
            return false;
        }
        var retainedMs = _handoffTransition.Intermediate
            ? _handoffTransition.ElapsedMs(DateTimeOffset.UtcNow) : (double?)null;
        ++_shadowEpoch;
        _handoffTransition.Reset();
        _restoreIndependentPage = false;
        _handoffPending = true;
        var handoff = _handoff = new Handoff(navigation.Query, Stopwatch.GetTimestamp(), _transport.NormalRequestsSent, retainedMs) { Id = _journal.NextId() };
        var hint = navigation.Inherit(_settings.PrimaryLeaderboard, map);
        _journal.Record(BoardRunMode.Normal, "handoff", "attempted", hint.Provider, operation: handoff.Id, data: new
        {
            sourceProvider = navigation.Query.ProviderName, targetProvider = hint.ProviderName,
            sourceScope = navigation.Query.Scope, targetScope = hint.Scope,
            sourcePage = navigation.OriginalPage ?? navigation.Query.PageNumber, targetPage = hint.PageNumber,
            paginationCompatible = navigation.PaginationCompatible, observed = true, retainedMs
        });
        var owner = _shadowCancellation ??= new CancellationTokenSource();
        _shadowResolution ??= _scopeResolver.ResolveObservedAsync(navigation, owner.Token);
        var handoffCancellation = _handoffCancellation = new CancellationTokenSource();
        _ = CompleteHandoffAsync(handoff, hint, _shadowResolution, handoffCancellation.Token);
        return true;
    }

    private async Task CompleteHandoffAsync(Handoff handoff, LeaderboardQuery hint, Task<LeaderboardQuery?> resolution, CancellationToken token)
    {
        try
        {
            LeaderboardQuery? source;
            var resolutionFailed = false;
            try { source = await resolution; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception) { source = null; resolutionFailed = true; }
            if (!StillHandoff(handoff, token)) return;
            if (source == null && !resolutionFailed && handoff.Source.PlayerId != null
                && handoff.Source.Selection != LeaderboardScope.Global)
            {
                RejectHandoff(handoff, "selectionOwnerOrCountryUnavailable");
                return;
            }
            source ??= handoff.Source;
            var compatible = source.Provider == hint.Provider;
            if (!ShadowNavigation.CanTransferScope(source, hint))
            {
                RejectHandoff(handoff, "incompatibleSocialScope");
                return;
            }
            LeaderboardQuery target;
            try
            {
                target = compatible && source.Selection == LeaderboardScope.Global ? source
                    : await _scopeResolver.ResolveAsync(compatible ? source : hint, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                // Keep the established destination; its provider reports the unavailable owner/country.
                target = hint.WithPage(1);
            }
            if (!StillHandoff(handoff, token)) return;
            if (compatible && handoff.Source.PlayerId is { } originalOwner && target.PlayerId is { } targetOwner
                && originalOwner != targetOwner)
            {
                RejectHandoff(handoff, "selectionOwnerChanged");
                return;
            }
            if (source.IsScoreSaberFriends && !source.SameSelection(target))
            {
                target = target.WithPage(1);
            }
            if (source.Selection == LeaderboardScope.Country && !source.SameSelection(target)) target = target.WithPage(1);
            if (target.Selection == LeaderboardScope.Country && target.Country == null) target = target.WithPage(1);
            handoff.Target = target;
            if (handoff.RetainedMs is { } elapsedMs)
                _journal.Record(BoardRunMode.Normal, "navigation", "retainedContextInherited", handoff.Source.Provider,
                    value: target.PageNumber, data: new { scope = target.Scope, epoch = _shadowEpoch, elapsedMs,
                        targetProvider = target.ProviderName });
            var ready = _session.HasFreshPage(target);
            var inFlight = _session.HasActiveLoad(target);
            var previousYou = _session.Personal;
            var reusedYou = (ready || inFlight) && previousYou != null && _session.CanUsePersonal(previousYou);
            var reusedSecondary = (ready || inFlight) && _session.Enrichment is { } enrichment && _session.CanUsePage(enrichment.Page);
            var reusedImages = _shadowAvatars.Count > 0 && compatible;
            var age = ready ? Math.Max(0, (DateTimeOffset.UtcNow - _session.State.Page!.RetrievedAt).TotalMilliseconds) : (double?)null;
            _runtimeProvider = target.Provider;
            _runtimeScope = target.Selection;
            _pageNumber = target.PageNumber;
            _query = target;
            _handoffPending = false;
            _journal.Record(BoardRunMode.Normal, "navigation", compatible ? "inherited" : "partiallyInherited", target.Provider,
                data: new { sourceScope = source.Scope, targetScope = target.Scope, sourcePage = source.PageNumber,
                    targetPage = target.PageNumber, data = ready || inFlight ? "reused" : "loadRequired" });
            _shadowNavigation = null;
            _observed = null;
            _view!.SetQuery(target, target.Provider);
            if (target.Provider == source.Provider && source.PlayerId is { } profileOwner)
            {
                _view.SetProfile(RatingProvider.BeatLeader, _profiles.Peek(RatingProvider.BeatLeader, profileOwner));
                _view.SetProfile(RatingProvider.ScoreSaber, _profiles.Peek(RatingProvider.ScoreSaber, profileOwner));
            }
            if (reusedImages)
                _journal.Record(BoardRunMode.Normal, "avatars", "handoff");
            RecordHandoffPrimary(_session.State);
            UpdatePanel();
            if (ready && _session.State.Page is { } reusedPage) _session.RecordHandoffDisplay(reusedPage);
            await _session.ShowAsync(target);
            if (!StillHandoff(handoff, token) || !_query!.Equals(target)) return;
            if (_session.State.Page is { } page && target.Equals(page.Query) && Math.Max(1, page.TotalPages) < target.PageNumber)
            {
                target = target.WithPage(Math.Max(1, page.TotalPages));
                _query = handoff.Target = target;
                _pageNumber = target.PageNumber;
                handoff.PrimaryMs = null;
                _view.SetQuery(target, target.Provider);
                UpdatePanel();
                await _session.ShowAsync(target);
                if (!StillHandoff(handoff, token) || !_query!.Equals(target)) return;
            }
            var published = _session.State.Page is { } visible && visible.Query.Equals(target) && _session.CanUsePage(visible);
            reusedYou = reusedYou && _session.CanUsePersonal(previousYou!);
            _journal.Record(BoardRunMode.Normal, "dataHandoff", !published ? "loadFailed"
                : ready || inFlight ? "reused" : "loaded", target.Provider);
            _journal.Record(BoardRunMode.Normal, "handoff", !published ? "rejected" : compatible ? "completed" : "partiallyReused",
                target.Provider, operation: handoff.Id, data: new
                {
                    sourceProvider = source.ProviderName, targetProvider = target.ProviderName,
                    sourceScope = source.Scope, targetScope = target.Scope, sourcePage = source.PageNumber, targetPage = target.PageNumber,
                    compatible, ready, inFlight, reusedYou, reusedSecondary, cacheAgeMs = age, reusedImages,
                    reuse = ready || inFlight ? compatible ? "full" : "partial" : reusedImages ? "partial" : "independent", totalMs = DiagnosticJournal.Milliseconds(handoff.Started),
                    reason = published ? compatible ? "compatible" : "providerChanged" : _session.State.Status.ToString(),
                    newHttp = _transport.NormalRequestsSent - handoff.Requests, primaryMs = handoff.PrimaryMs
                });
            handoff.Finished = true;
            _journal.Flush();
            ResetShadowNavigation();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (StillHandoff(handoff, token)) RejectHandoff(handoff, error.GetType().Name);
        }
        finally
        {
            if (!handoff.Finished && token.IsCancellationRequested)
                _journal.Record(BoardRunMode.Normal, "handoff", "cancelled", handoff.Source.Provider,
                    DiagnosticJournal.Milliseconds(handoff.Started), operation: handoff.Id);
        }
    }

    private bool StillHandoff(Handoff handoff, CancellationToken token) =>
        !token.IsCancellationRequested && ReferenceEquals(_handoff, handoff) && _view?.Visible == true
        && _activeSettings.HandoffEnabled && AcceptSelection && handoff.Source.Map.Equals(_map);

    private void RejectHandoff(Handoff handoff, string reason)
    {
        handoff.Finished = true;
        _journal.Record(BoardRunMode.Normal, "handoff", "rejected", handoff.Source.Provider, operation: handoff.Id, data: new { reason });
        RestoreIndependentContext(reason);
    }

    private void RecordHandoffPrimary(LeaderboardState state)
    {
        if (_handoff is { PrimaryMs: null, Target: { } target } handoff && target.Equals(state.Page?.Query))
            handoff.PrimaryMs = DiagnosticJournal.Milliseconds(handoff.Started);
    }
}
