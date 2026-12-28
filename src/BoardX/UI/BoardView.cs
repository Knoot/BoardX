using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.ViewControllers;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

public sealed class BoardView : BSMLResourceViewController
{
    public override string ResourceName => "BoardX.UI.BoardView.bsml";
    [UIComponent("board-root")] private RectTransform _root = null!;
    private BoardTable? _table;
    private LeaderboardTableView? _nativeTable;
    private CanvasGroup? _nativeHeaderMask;
    private LeaderboardSession? _session;
    private IPA.Logging.Logger? _logger;
    private LeaderboardQuery? _query;
    private RatingProvider _provider;
    private PointsColumns _pointsColumns;
    private bool _scoreVisible;
    private ScoreDetailsColumns _detailsColumns;
    private PrestigeSettings _prestigeOptions;
    internal PrestigeService? Prestige;
    internal void SetPrestige(PrestigeSettings options)
    {
        _prestigeOptions = options;
        _table?.SetPrestige(options);
    }
    private bool _visible;
    internal bool Visible => _visible;
    internal Action<bool>? VisibilityChanged;
    internal Func<bool>? CanLoad;
    internal ScoreAnalyticsService? ScoreAnalytics;
    internal Func<string, bool>? IsPlayerHidden;
    internal Func<string, bool, bool>? SetPlayerHidden;
    internal Func<string, bool?, CancellationToken, Task<bool?>>? FollowingAction;
    internal Images.ImageService? Images;
    internal Action<Task>? LoadStarted;
    internal void SetProfile(RatingProvider provider, PlayerProfileSnapshot? snapshot) => _table?.SetProfile(provider, snapshot);
    internal void VerifyProfileOwner(string? id) => _table?.VerifyProfileOwner(id);
    internal ProfileReplayState? CaptureReplayProfile(ScoreOverview score) => _table?.CaptureReplayProfile(score);
    internal void QueueProfileReturn(ReplayPageReturn? pending)
    {
        if (_table != null) _table.PendingProfileReturn = pending;
    }
    internal void RestoreReplayProfile(string id)
    {
        if (_visible) _table?.RestoreReplayProfile(_query, id);
    }
    internal Func<bool>? CanMaskNativeHeader;
    internal Action<RectTransform>? OpenSettings;
    internal Action<RectTransform>? ResizeSettings;
    internal Action? CloseSettings;
    internal Func<bool>? SettingsShown;
    internal Action? Refresh;
    internal Action<RatingProvider>? OpenProviderMenu;
    internal Action<int>? PageAction;
    internal Action<RankingModes>? ModesChanged;
    internal Action? AroundYou;
    internal Action<LeaderboardScope>? ScopeAction;
    private bool _parsed;
    private bool _renderingSnapshotCaptured;
    private Coroutine? _renderingSnapshot;
    private Coroutine? _aroundYouExpiry;
    private float _columnDebugCanvasExtension;
    internal ReplayTabController? Replay { get; set; }
    internal Func<BeatmapKey?>? ResolveReplayMapKey { get; set; }
    internal Func<string?>? LocalReplayPlayer;
    internal Func<string, IPreviewMediaData?>? LocalCover;
    internal Func<string?>? ResolveCoverLevel;
    internal BeatLeaderProfileBrowser? ProfileBrowser;
    internal Func<string, BeatmapLevel?>? ProfileLevel;
    internal void UpdateMyReplay() => _table?.UpdateMyReplay();
    internal void InvalidateMyReplay() => _table?.InvalidateMyReplay();

    private MapModifierObserver? _modifiers;

    internal void Attach(LeaderboardSession session, IPA.Logging.Logger logger, MapModifierObserver modifiers)
    {
        _session = session;
        _logger = logger;
        _modifiers = modifiers;
        modifiers.Changed += RenderModifiers;
        session.Changed += Render;
        session.RequestFailed += LogFailure;
        session.EnrichmentChanged += RenderEnrichment;
        session.PersonalChanged += RenderPersonal;
        session.RatingsChanged += RenderRatings;
    }

    private void RenderModifiers(MapModifierSnapshot modifiers)
    {
        if (_visible) _table?.SetMapModifiers(modifiers);
    }

    internal void InvalidateBeatLeaderRating() => _table?.SetBeatLeaderRating(null, null);

    private void LogFailure(LeaderboardQuery query, Exception error) =>
        _logger?.Debug($"BoardX {query.ProviderName}/{query.Context} {query.Map.Hash}/{query.Map.Difficulty}/{query.Map.Mode} page={query.PageNumber}: {error.GetType().Name}: {error.Message}");

    internal void SetQuery(LeaderboardQuery? query, RatingProvider provider, bool load = true)
    {
        var changed = !Equals(_query, query) || _provider != provider;
        var mapChanged = !Equals(_query?.Map, query?.Map);
        _query = query; _provider = provider;
        UpdateLeaderboardWebLink();
        if (changed)
        {
            _table?.CloseModeMenu();
            _table?.CloseOverview();
            _table?.ClearRowAvatars();
            UpdateAroundYou();

        }
        if (mapChanged)
        {
            _table?.ClosePlayerWindowForSelection();
            _table?.SetBeatLeaderRating(_visible ? query?.Map : null, null);
        }
        UpdateMyReplay();
        if (_visible && load) StartLoad(false);
    }

    internal void SetPointsColumns(PointsColumns columns, bool estimatePoints)
    {
        _pointsColumns = columns;
        if (_session != null)
        {
            var load = _session.SetPointsColumnsAsync(columns, estimatePoints);
            if (_visible && !_session.TableLoad.IsCompleted) LoadStarted?.Invoke(_session.TableLoad);
            _ = ObserveAsync(load);
        }
        _table?.SetPointsColumns(columns);
    }

    internal void SetScoreVisible(bool visible)
    {
        _scoreVisible = visible;
        _table?.SetScoreVisible(visible);
    }

    internal void SetDetailsColumns(ScoreDetailsColumns selection)
    {
        _detailsColumns = selection;
        _table?.SetDetailsColumns(selection);
    }

    protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
    {
        base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
        if (!_parsed)
        {
            _root.gameObject.SetActive(true);
            _table = _root.gameObject.AddComponent<BoardTable>();
            try { _table.Initialize(_root); }
            catch (Exception error)
            {
                _logger?.Warn("BoardX UI initialization failed: " + error.GetType().Name + " · " + error.Message);
                _root.gameObject.SetActive(false);
                Destroy(_table);
                _table = null;
                foreach (Transform child in _root) Destroy(child.gameObject);
                return;
            }
            _table.OpenSettings = () =>
            {
                _table.CloseOverview();
                OpenSettings?.Invoke(_root);
                _table.UpdateMyReplay();
            };
            _table.OpenProviderMenu = provider =>
            {
                _table.CloseOverview();
                OpenProviderMenu?.Invoke(provider);
            };
            _table.Refresh = Refresh;
            _table.LeaderboardWebLink = ResolveLeaderboardWebLink;
            _table.ColumnDebugVisibilityChanged = () => UpdateBounds();
            _table.PageAction = PageAction;
            _table.ModesChanged = ModesChanged;
            _table.AroundYou = () =>
            {
                AroundYou?.Invoke();
                UpdateAroundYou();
            };
            _table.ScopeAction = ScopeAction;
            _table.SetPointsColumns(_pointsColumns);
            _table.SetScoreVisible(_scoreVisible);
            _table.SetDetailsColumns(_detailsColumns);
            _table.OverviewParent = gameObject;
            _table.Replay = Replay;
            _table.ReplayKey = () => ResolveReplayMapKey?.Invoke();
            _table.MyReplayQuery = () => _query;
            _table.LocalReplayPlayer = LocalReplayPlayer;
            _table.LocalCover = LocalCover;
            _table.ProfileBrowser = ProfileBrowser;
            _table.ProfileLevel = ProfileLevel;
            _table.ProfileBoardVisible = () => _visible && isActiveAndEnabled;
            _table.ResolveCoverLevel = () => ResolveCoverLevel?.Invoke();
            _table.CanOpenOverview = page => _visible && SettingsShown?.Invoke() != true
                && Equals(page.Query, _query) && CanLoad?.Invoke() != false && _session?.CanUsePage(page) == true;
            _table.CanUsePersonal = snapshot => _session?.CanUsePersonal(snapshot) == true;
            _table.CheckPersonal = () =>
            {
                if (_visible && _session != null && CanLoad?.Invoke() != false) _ = ObserveAsync(_session.CheckDisplayedPersonal());
            };
            _table.ScoreAnalytics = ScoreAnalytics;
            _table.IsPlayerHidden = IsPlayerHidden;
            _table.SetPlayerHidden = SetPlayerHidden;
            _table.FollowingAction = FollowingAction;
            _table.Images = Images;
            _table.Prestige = Prestige;
            _table.SetPrestige(_prestigeOptions);
            _table.OverviewError = error => _logger?.Warn("BoardX Score Details: " + error);
            _table.OverviewDebug = message => _logger?.Debug(message);
            _parsed = true;
        }
        UpdateBounds();
        _visible = true;
        UpdateNativeHeaderMask();
        VisibilityChanged?.Invoke(true);
        StartLoad(false);
        QueueRenderingSnapshot(measureLayout: true);
    }

    private void OnEnable()
    {
        // Parent screen toggles need not invoke HMUI.DidActivate again.
        if (!_parsed || !isActivated) return;
        UpdateBounds();
        _visible = true;
        UpdateNativeHeaderMask();
        VisibilityChanged?.Invoke(true);
        StartLoad(false);
        QueueRenderingSnapshot(measureLayout: true);
    }

    private void OnTransformParentChanged()
    {
        ReleaseNativeHeaderMask();
        _nativeTable = null;
        UpdateBounds();
        UpdateNativeHeaderMask();
    }

    internal void UpdateNativeHeaderMask()
    {
        if (!_visible || !isActiveAndEnabled || CanMaskNativeHeader?.Invoke() != true)
        {
            ReleaseNativeHeaderMask();
            return;
        }
        if (_nativeHeaderMask != null) return;
        var parent = transform.parent;
        if (parent == null || parent.GetComponent<PlatformLeaderboardViewController>() == null) return;
        var header = parent.Find("HeaderPanel");
        if (header == null || header.Find("Text") == null || header.Find("BG") == null) return;

        var mask = header.gameObject.AddComponent<CanvasGroup>();
        _nativeHeaderMask = mask;
        mask.ignoreParentGroups = false;
        mask.alpha = 0f;
        mask.blocksRaycasts = false;
        mask.interactable = false;
    }

    internal void ReleaseNativeHeaderMask()
    {
        var mask = _nativeHeaderMask;
        _nativeHeaderMask = null;
        if (mask == null) return;

        // Unity destroys components at the end of the frame. Remove the effect before the next view activates.
        mask.alpha = 1f;
        mask.blocksRaycasts = true;
        mask.interactable = true;
        Destroy(mask);
    }

    private void UpdateBounds(bool logGeometry = false)
    {
        if (_table == null || _root.parent is not RectTransform layoutParent) return;
        var platform = GetComponentInParent<PlatformLeaderboardViewController>();
        if (platform == null || platform.transform is not RectTransform controller) return;
        if (_nativeTable == null) _nativeTable = platform.GetComponentInChildren<LeaderboardTableView>(true);

        var canvas = controller.GetComponentInParent<Canvas>();
        var header = controller.Find("HeaderPanel") as RectTransform;
        var navigation = controller.Find("LeaderboardNavigationButtonsPanel") as RectTransform;
        var container = controller.Find("Container") as RectTransform;
        var stats = controller.Find("LevelStatsView") as RectTransform;
        var native = _nativeTable != null ? _nativeTable.transform as RectTransform : null;
        var area = BoardTable.RelativeRect(controller, layoutParent) ?? default;
        var results = BoardTable.RelativeRect(container ?? native, layoutParent);
        var statsBounds = BoardTable.RelativeRect(stats, layoutParent);
        var laneWidth = results is { width: > 0 } measuredResults ? measuredResults.width : area.width;
        if (area.width <= 0 || transform is not RectTransform boardCanvas) return;

        // LeaderboardCore can move the vanilla results lane. Only its width is relevant.
        var width = Mathf.Min(area.width, laneWidth, BoardStyle.DefaultWidth);
        var bottom = (statsBounds is { height: > 0 } measuredStats
            ? measuredStats.yMax : area.yMin + BoardStyle.StockStatsHeight) + BoardStyle.Padding;
        var top = bottom + BoardStyle.ContentHeight;
        var left = area.center.x - width / 2;
        var right = area.center.x + width / 2;
        var navigationButtons = navigation == null ? Array.Empty<Button>() : navigation.GetComponentsInChildren<Button>();
        foreach (var button in navigationButtons)
        {
            var hitTarget = button.targetGraphic != null ? button.targetGraphic.rectTransform : button.transform as RectTransform;
            var hit = BoardTable.RelativeRect(hitTarget, layoutParent);
            if (!button.isActiveAndEnabled || hit is not { width: > 0, height: > 0 } bounds
                || bounds.yMin >= top || bounds.yMax <= bottom || bounds.xMin >= right || bounds.xMax <= left)
                continue;
            // The two LeaderboardCore arrows sit on the sides of the ranking. Leave their hit targets clear.
            if (bounds.center.x < area.center.x) left = Mathf.Max(left, bounds.xMax + BoardStyle.Gap);
            else right = Mathf.Min(right, bounds.xMin - BoardStyle.Gap);
        }

        var lowerLeft = layoutParent.TransformPoint(new Vector3(left, bottom, 0));
        var upperRight = layoutParent.TransformPoint(new Vector3(right, top, 0));
        // VRGraphicRaycaster tests its own Canvas rect before testing child hit targets.
        // Grow only BoardView's upper edge. The game screen's rect is not a clipping mask.
        var extension = boardCanvas.InverseTransformPoint(upperRight).y - boardCanvas.rect.yMax;
        var debugExtension = 0f;
        if (_table.ColumnDebugVisible && right - left > 2 * BoardStyle.Padding)
        {
            var debugRight = layoutParent.TransformPoint(new Vector3(right + BoardTable.ColumnDebugGap + BoardTable.ColumnDebugWidth, top, 0));
            debugExtension = Mathf.Max(0, _columnDebugCanvasExtension + boardCanvas.InverseTransformPoint(debugRight).x - boardCanvas.rect.xMax);
        }
        var debugDelta = debugExtension - _columnDebugCanvasExtension;
        if (extension > .01f || Mathf.Abs(debugDelta) > .01f)
        {
            _columnDebugCanvasExtension = debugExtension;
            boardCanvas.offsetMax += new Vector2(debugDelta, Mathf.Max(0, extension));
            boardCanvas.ForceUpdateRectTransforms();
            layoutParent.ForceUpdateRectTransforms();
        }
        var min = layoutParent.InverseTransformPoint(lowerLeft);
        var max = layoutParent.InverseTransformPoint(upperRight);
        var available = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        _table.SetMeasuredBounds(available, layoutParent.rect.center);
        if (_root.gameObject.activeSelf) ResizeSettings?.Invoke(_root);
        else CloseSettings?.Invoke();

        if (!logGeometry || _logger == null) return;
        _logger.Debug($"BoardX rendering layout area={available} layoutParent={layoutParent.rect} navigationLane={results}");
        BoardTable.DescribeRect("right screen", controller.parent as RectTransform, layoutParent, _logger.Debug);
        BoardTable.DescribeRect("platform", controller, layoutParent, _logger.Debug);
        BoardTable.DescribeRect("parent canvas", canvas != null ? canvas.transform as RectTransform : null, layoutParent, _logger.Debug);
        BoardTable.DescribeRect("HeaderPanel", header, layoutParent, _logger.Debug);
        BoardTable.DescribeRect("LeaderboardCore navigation", navigation, layoutParent, _logger.Debug);
        foreach (var button in navigationButtons)
            BoardTable.DescribeRect("LeaderboardCore button", button.targetGraphic != null
                ? button.targetGraphic.rectTransform : button.transform as RectTransform, layoutParent, _logger.Debug);
        foreach (var clip in _root.GetComponentsInParent<RectMask2D>())
            if (clip.isActiveAndEnabled)
                BoardTable.DescribeRect("active rect mask", clip.rectTransform, layoutParent, _logger.Debug);
        foreach (var clip in _root.GetComponentsInParent<Mask>())
            if (clip.isActiveAndEnabled)
                BoardTable.DescribeRect("active stencil mask", clip.rectTransform, layoutParent, _logger.Debug);
        BoardTable.DescribeRect("native table", native, layoutParent, _logger.Debug);
        BoardTable.DescribeRect("LevelStatsView", stats, layoutParent, _logger.Debug);
        BoardTable.DescribeRect("BoardView", transform as RectTransform, layoutParent, _logger.Debug);
    }

    private void QueueRenderingSnapshot(bool measureLayout = false)
    {
        if (_visible && isActiveAndEnabled && _renderingSnapshot == null
            && (measureLayout || (!_renderingSnapshotCaptured && _table?.HasScores == true)))
            _renderingSnapshot = StartCoroutine(CaptureRenderingSnapshot());
    }

    private IEnumerator CaptureRenderingSnapshot()
    {
        yield return new WaitForEndOfFrame();
        if (!_visible || _table == null)
        {
            _renderingSnapshot = null;
            yield break;
        }
        var capture = !_renderingSnapshotCaptured && _table?.HasScores == true;
        try { UpdateBounds(logGeometry: capture); }
        catch (Exception error) { _logger?.Debug("BoardX rendering geometry: " + error.GetType().Name); }
        if (!capture)
        {
            _renderingSnapshot = null;
            yield break;
        }
        // The measured bounds can invalidate TMP geometry. Inspect the next completed Canvas pass.
        yield return new WaitForEndOfFrame();
        _renderingSnapshot = null;
        if (!_visible || _table?.HasScores != true || _logger == null) yield break;
        _renderingSnapshotCaptured = true;
        try { _table.LogRenderingSnapshot(_logger.Debug); }
        catch (Exception error) { _logger.Debug("BoardX rendering snapshot: " + error.GetType().Name); }
    }

    protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
    { Hide(); base.DidDeactivate(removedFromHierarchy, screenSystemDisabling); }
    private void OnDisable() => Hide();
    internal void Hide()
    {
        var wasVisible = _visible;
        _visible = false;
        QueueProfileReturn(null);
        UpdateAroundYou();
        if (_renderingSnapshot != null)
        {
            StopCoroutine(_renderingSnapshot);
            _renderingSnapshot = null;
        }
        ReleaseNativeHeaderMask();
        _table?.SetMyReplayActive(false);
        _table?.ClosePlayerWindowForSelection();
        CloseSettings?.Invoke();
        _table?.CloseOverview();
        _table?.CloseModeMenu();
        _table?.CloseColumnDebug();
        _table?.SetAvatarsVisible(false);

        _table?.HideHint();
        InvalidateBeatLeaderRating();
        if (wasVisible) VisibilityChanged?.Invoke(false);
    }
    internal void Reload()
    {
        if (!_visible) return;
        InvalidateMyReplay();
        _table?.CloseOverview();

        StartLoad(true);
    }

    internal void CloseScoreOverview(bool selectionChanged = false)
    {
        if (selectionChanged) _table?.ClosePlayerWindowForSelection();
        else
        {
            QueueProfileReturn(null);
            _table?.ClosePlayerWindow();
        }
        _table?.CloseOverview();
    }
    internal void ReleaseMediaViews()
    {
        _table?.SetMyReplayActive(false);
        _table?.SetAvatarsVisible(false);
    }

    private void StartLoad(bool refresh)
    {
        if (_session == null || !_parsed || CanLoad?.Invoke() == false) return;
        var load = _session.ShowAsync(_query, refresh);
        LoadStarted?.Invoke(_session.TableLoad);
        _ = ObserveAsync(load);
        // Re-enabling after a parent toggle may preserve the same query/state.
        _table?.Render(_session.State, _provider);
        RenderRatings();
        if (_session.Enrichment != null) _table?.RenderSecondary(_session.Enrichment);
        if (_session.Personal is { } personal) _table?.RenderPersonal(personal);
        else _table?.ClearPersonal();
        UpdateAroundYou();
        _table?.SetAvatarsVisible(true);
        _table?.SetMyReplayActive(true);
        QueueRenderingSnapshot();
    }
    private async System.Threading.Tasks.Task ObserveAsync(System.Threading.Tasks.Task task)
    { try { await task; } catch (Exception error) { _logger?.Warn("BoardX UI: " + error.GetType().Name); } }
    private void Render(LeaderboardState state)
    {
        if (!_visible) return;
        _table?.Render(state, _provider);
        UpdateLeaderboardWebLink();
        QueueRenderingSnapshot();
    }
    private void RenderEnrichment(EnrichmentSnapshot snapshot) { if (_visible) _table?.RenderSecondary(snapshot); }
    private void RenderPersonal(PersonalScoreSnapshot snapshot)
    {
        if (!_visible) return;
        _table?.RenderPersonal(snapshot);
        UpdateAroundYou();
    }
    internal void UpdateControls(RatingProvider provider, LeaderboardScope scope, int page, PageNavigation navigation, bool providerMenuAvailable, RankingModes modes)
    {
        _table?.UpdateControls(provider, scope, page, navigation, providerMenuAvailable, modes);
        UpdateAroundYou();
    }
    private void UpdateAroundYou(bool recordUnavailable = false)
    {
        if (_aroundYouExpiry != null) StopCoroutine(_aroundYouExpiry);
        _aroundYouExpiry = null;
        if (_table == null) return;
        var target = _visible && isActiveAndEnabled && CanLoad?.Invoke() != false
            ? _session?.AroundYouTarget(_query, recordUnavailable)
            : null;
        _table.SetAroundYou(target.HasValue);
        if (target is { } confirmed)
            _aroundYouExpiry = StartCoroutine(ExpireAroundYou(confirmed.ValidFor));
    }
    private IEnumerator ExpireAroundYou(TimeSpan validFor)
    {
        yield return new WaitForSecondsRealtime((float)validFor.TotalSeconds);
        _aroundYouExpiry = null;
        UpdateAroundYou(recordUnavailable: true);
    }
    private void UpdateLeaderboardWebLink() =>
        _table?.SetLeaderboardWebAvailable(ResolveLeaderboardWebLink() != null);

    private Uri? ResolveLeaderboardWebLink()
    {
        if (!_visible || _query is not { } query || query.Provider != _provider || _session == null) return null;
        string? id = null;
        if (_session.Ratings.TryGetValue(query.Provider, out var metadata) && metadata.Key.Map.Equals(query.Map))
            id = metadata.LeaderboardId;

        if (query.Provider == RatingProvider.ScoreSaber)
        {
            if (id == null && _session.State.Page is { } page && page.Query.SameSelection(query)
                && page.Metadata?.LeaderboardId is { } pageId && _session.CanUsePage(page))
                id = pageId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return long.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                out var leaderboardId) && leaderboardId > 0 ? new Uri("https://scoresaber.com/leaderboard/" + id) : null;
        }

        return query.Provider == RatingProvider.BeatLeader && !string.IsNullOrWhiteSpace(id) && id is not ("." or "..")
            ? new Uri("https://beatleader.com/leaderboard/global/" + Uri.EscapeDataString(id) + "/1") : null;
    }

    private void RenderRatings()
    {
        if (!_visible || _session == null || _table == null) return;
        if (_modifiers != null) _table.SetMapModifiers(_modifiers.Current);
        _table.RenderRatings(_query?.Map, _session.Ratings);
        UpdateLeaderboardWebLink();
    }
    internal void Detach()
    {
        _table?.ClosePlayerWindow();
        Hide();
        if (_session != null) { _session.Changed -= Render; _session.RequestFailed -= LogFailure; _session.EnrichmentChanged -= RenderEnrichment; _session.PersonalChanged -= RenderPersonal; _session.RatingsChanged -= RenderRatings; }
        if (_modifiers != null) _modifiers.Changed -= RenderModifiers;
        _modifiers = null;
        _session = null; _query = null; _logger = null; _nativeTable = null; VisibilityChanged = null; CanLoad = null; LoadStarted = null;
        CanMaskNativeHeader = null;
        ProfileLevel = null; ProfileBrowser = null;
        OpenSettings = null; ResizeSettings = null; CloseSettings = null; SettingsShown = null;
        Refresh = null; PageAction = null; ModesChanged = null; AroundYou = null; ScopeAction = null; OpenProviderMenu = null;
    }
    protected override void OnDestroy() { Detach(); base.OnDestroy(); }
}

// LeaderboardCore 1.7.0 can call DeactivateGameObject on its panel during a screen toggle.
public sealed class BoardPanel : BSMLResourceViewController
{
    public override string ResourceName => "BoardX.UI.BoardPanel.bsml";
}
