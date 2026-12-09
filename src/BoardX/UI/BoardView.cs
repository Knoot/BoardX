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
    private bool _visible;
    internal bool Visible => _visible;
    internal Action<bool>? VisibilityChanged;
    internal Func<bool>? CanLoad;
    internal Func<bool>? CanMaskNativeHeader;
    internal Action? OpenSettings;
    internal Action? CloseSettings;
    internal Action? Refresh;
    internal Action<int>? PageAction;
    internal Action<LeaderboardScope>? ScopeAction;
    private bool _parsed;
    private bool _renderingSnapshotCaptured;
    private Coroutine? _renderingSnapshot;
    private CancellationTokenSource? _replayCheck;
    private bool _discardReplayCheck;
    internal ReplayVerification? ReplayVerifier { get; set; }
    internal SoloFreePlayFlowCoordinator? ReplayFlow { get; set; }
    internal ScoreSaberReplay? ScoreSaberReplay { get; set; }
    internal BeatmapKey? ReplayMapKey { get; set; }

    internal void Attach(LeaderboardSession session, IPA.Logging.Logger logger)
    { _session = session; _logger = logger; session.Changed += Render; session.RequestFailed += LogFailure; session.EnrichmentChanged += RenderEnrichment; session.PersonalChanged += RenderPersonal; session.RatingsChanged += RenderRatings; }

    private void LogFailure(LeaderboardQuery query, Exception error) =>
        _logger?.Debug($"BoardX {query.ProviderName}/{query.Context} {query.Map.Hash}/{query.Map.Difficulty}/{query.Map.Mode} page={query.PageNumber}: {error.GetType().Name}: {error.Message}");

    internal void SetQuery(LeaderboardQuery? query, RatingProvider provider, bool load = true)
    {
        if (!Equals(_query, query) || _provider != provider)
        {
            _table?.CloseOverview();
            CancelReplayCheck();
        }
        _query = query; _provider = provider;
        if (_visible && load) StartLoad(false);
    }

    internal void SetPointsColumns(PointsColumns columns)
    {
        _pointsColumns = columns;
        _table?.SetPointsColumns(columns);
        if (_session != null) _ = ObserveAsync(_session.SetPointsColumnsAsync(columns));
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
            _table.OpenSettings = OpenSettings;
            _table.Refresh = Refresh;
            _table.PageAction = PageAction;
            _table.ScopeAction = ScopeAction;
            _table.SetPointsColumns(_pointsColumns);
            _table.SetScoreVisible(_scoreVisible);
            _table.SetDetailsColumns(_detailsColumns);
            _table.OverviewParent = gameObject;
            _table.CanOpenOverview = page => _visible && Equals(page.Query, _query) && CanLoad?.Invoke() != false;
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
        if (extension > .01f)
        {
            boardCanvas.offsetMax += Vector2.up * extension;
            boardCanvas.ForceUpdateRectTransforms();
            layoutParent.ForceUpdateRectTransforms();
        }
        var min = layoutParent.InverseTransformPoint(lowerLeft);
        var max = layoutParent.InverseTransformPoint(upperRight);
        var available = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        _table.SetMeasuredBounds(available, layoutParent.rect.center);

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
        if (_renderingSnapshot != null)
        {
            StopCoroutine(_renderingSnapshot);
            _renderingSnapshot = null;
        }
        ReleaseNativeHeaderMask();
        CloseSettings?.Invoke();
        _table?.CloseOverview();
        CancelReplayCheck();
        _table?.HideHint();
        if (wasVisible) VisibilityChanged?.Invoke(false);
    }
    internal void Reload()
    {
        if (!_visible) return;
        _table?.CloseOverview();
        CancelReplayCheck();
        StartLoad(true);
    }

    internal void CloseScoreOverview() => _table?.CloseOverview();

    internal void CancelReplayCheck()
    {
        _discardReplayCheck = true;
        _replayCheck?.Cancel();
        _table?.SetReplayStatus(null);
    }

    private async Task VerifyReplayAsync(LeaderboardPage page, ScoreRow row)
    {
        if (!_visible || _replayCheck != null || !Equals(page.Query, _query)) return;
        using var check = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _replayCheck = check;
        _discardReplayCheck = false;
        _table?.SetReplayStatus("Loading replay…");
        string result;
        try
        {
            string? bl = null;
            if (page.Query.Provider == RatingProvider.BeatLeader && ReplayVerifier != null && row.BeatLeaderReplayUri != null
                && (ReplayFlow != null || ScoreSaberReplay == null))
                bl = await ReplayVerifier.CheckAsync(row, page.Map, ReplayFlow, check.Token);
            check.Token.ThrowIfCancellationRequested();
            result = bl ?? (ScoreSaberReplay != null && ReplayMapKey is BeatmapKey key
                ? await ScoreSaberReplay.PlayAsync(page, row, key, check.Token) : "Replay unavailable");
        }
        catch (OperationCanceledException) { result = "Replay check timed out"; }
        catch (Exception error)
        {
            _logger?.Warn("BoardX replay: " + error.GetBaseException().GetType().Name);
            result = "Replay check failed";
        }
        finally { _replayCheck = null; }
        if (_visible && !_discardReplayCheck && Equals(page.Query, _query))
        {
            _table?.SetReplayStatus(result);
            _logger?.Info("BoardX replay: " + result);
        }
    }
    private void StartLoad(bool refresh)
    {
        if (_session == null || !_parsed || CanLoad?.Invoke() == false) return;
        _ = ObserveAsync(_session.ShowAsync(_query, refresh));
        // Re-enabling after a parent toggle may preserve the same query/state.
        _table?.Render(_session.State, _provider);
        RenderRatings();
        if (_session.Enrichment != null) _table?.RenderSecondary(_session.Enrichment);
        if (_session.Personal != null) _table?.RenderPersonal(_session.Personal);
        QueueRenderingSnapshot();
    }
    private async System.Threading.Tasks.Task ObserveAsync(System.Threading.Tasks.Task task)
    { try { await task; } catch (Exception error) { _logger?.Warn("BoardX UI: " + error.GetType().Name); } }
    private void Render(LeaderboardState state)
    {
        if (!_visible) return;
        _table?.Render(state, _provider);
        QueueRenderingSnapshot();
    }
    private void RenderEnrichment(EnrichmentSnapshot snapshot) { if (_visible) _table?.RenderSecondary(snapshot); }
    private void RenderPersonal(PersonalScoreSnapshot snapshot) { if (_visible) _table?.RenderPersonal(snapshot); }
    internal void UpdateControls(RatingProvider provider, LeaderboardScope scope, int page, PageNavigation navigation) =>
        _table?.UpdateControls(provider, scope, page, navigation);
    private void RenderRatings()
    {
        if (_visible && _session != null) _table?.RenderRatings(_query?.Map, _session.Ratings);
    }
    internal void Detach()
    {
        Hide();
        if (_session != null) { _session.Changed -= Render; _session.RequestFailed -= LogFailure; _session.EnrichmentChanged -= RenderEnrichment; _session.PersonalChanged -= RenderPersonal; _session.RatingsChanged -= RenderRatings; }
        _session = null; _query = null; _logger = null; _nativeTable = null; VisibilityChanged = null; CanLoad = null;
        CanMaskNativeHeader = null;
        OpenSettings = null; CloseSettings = null; Refresh = null; PageAction = null; ScopeAction = null;
    }
    protected override void OnDestroy() { Detach(); base.OnDestroy(); }
}

// LeaderboardCore 1.7.0 can call DeactivateGameObject on its panel during a screen toggle.
public sealed class BoardPanel : BSMLResourceViewController
{
    public override string ResourceName => "BoardX.UI.BoardPanel.bsml";
}
