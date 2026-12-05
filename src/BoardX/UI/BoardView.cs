using System;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.ViewControllers;
using TMPro;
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
    private bool _visible;
    internal bool Visible => _visible;
    internal Action<bool>? VisibilityChanged;
    internal Func<bool>? CanLoad;
    internal Func<bool>? CanMaskNativeHeader;
    private bool _parsed;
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
        if (!Equals(_query, query)) CancelReplayCheck();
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

    protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
    {
        base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
        if (!_parsed)
        {
            _table = _root.gameObject.AddComponent<BoardTable>();
            _table.Initialize(_root);
            _table.SetPointsColumns(_pointsColumns);
            _table.SetScoreVisible(_scoreVisible);
            if (ReplayVerifier != null || ScoreSaberReplay != null) _table.VerifyReplay = (page, row) => _ = VerifyReplayAsync(page, row);
            _table.CanStartReplay = ReplayFlow != null;
            _table.HasBeatLeaderReplay = ReplayVerifier != null;
            _table.HasScoreSaberReplay = ScoreSaberReplay != null;
            _parsed = true;
        }
        UpdateBounds();
        _visible = true;
        UpdateNativeHeaderMask();
        VisibilityChanged?.Invoke(true);
        StartLoad(false);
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

    private void UpdateBounds()
    {
        if (_table == null) return;
        if (_nativeTable == null)
        {
            var platform = GetComponentInParent<PlatformLeaderboardViewController>();
            if (platform != null) _nativeTable = platform.GetComponentInChildren<LeaderboardTableView>(true);
            if (_nativeTable != null)
                _logger?.Debug("BoardX native table bounds: " + ((RectTransform)_nativeTable.transform).rect.size);
        }
        if (_nativeTable != null) _table.SetBounds(((RectTransform)_nativeTable.transform).rect.size);
    }

    protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
    { Hide(); base.DidDeactivate(removedFromHierarchy, screenSystemDisabling); }
    private void OnDisable() => Hide();
    internal void Hide()
    {
        var wasVisible = _visible;
        _visible = false;
        ReleaseNativeHeaderMask();
        CancelReplayCheck();
        _table?.HideHint();
        if (wasVisible) VisibilityChanged?.Invoke(false);
    }
    internal void Reload() { if (_visible) { CancelReplayCheck(); StartLoad(true); } }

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
    }
    private async System.Threading.Tasks.Task ObserveAsync(System.Threading.Tasks.Task task)
    { try { await task; } catch (Exception error) { _logger?.Warn("BoardX UI: " + error.GetType().Name); } }
    private void Render(LeaderboardState state) { if (_visible) _table?.Render(state, _provider); }
    private void RenderEnrichment(EnrichmentSnapshot snapshot) { if (_visible) _table?.RenderSecondary(snapshot); }
    private void RenderPersonal(PersonalScoreSnapshot snapshot) { if (_visible) _table?.RenderPersonal(snapshot); }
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
    }
    protected override void OnDestroy() { Detach(); base.OnDestroy(); }
}

public sealed class BoardPanel : BSMLResourceViewController
{
    public override string ResourceName => "BoardX.UI.BoardPanel.bsml";
    internal Action? Refresh;
    internal Action<string>? SelectPrimary;
    internal Action<int>? MovePage;
    internal Action<LeaderboardScope>? SelectScope;
    internal Action? GoToFirstPage;
    internal Action? GoToLastPage;
    internal ColumnSettings? ColumnSettings { get; set; }
    internal Action<string>? SettingsError { get; set; }
    internal string IntegrationHint { get; set; } = "";
    private bool _integrationHintInstalled;
    [UIComponent("selection")] private TMP_Text _selection = null!;
    [UIComponent("pagination")] private TMP_Text _pagination = null!;
    [UIComponent("previous")] private Button _previous = null!;
    [UIComponent("first")] private Button _first = null!;
    [UIComponent("last")] private Button _last = null!;
    [UIComponent("next")] private Button _next = null!;
    private string _selectionText = "";
    private string _paginationText = "";
    private PageNavigation _navigation;

    internal void SetState(string configured, string provider, int page, PageNavigation navigation, LeaderboardScope scope)
    {
        _selectionText = "BoardX · " + (configured == "BL" || configured == "SS" ? configured : "Auto")
            + (provider == "BeatLeader" ? " (BL)" : provider == "ScoreSaber" ? " (SS)" : "") + " · " + scope;
        var totalPages = navigation.TotalPages;
        _paginationText = totalPages == 0 ? "No pages" : "Page " + page + (totalPages.HasValue ? " / " + totalPages.Value : "");
        _navigation = navigation;
        ApplyState();
    }

    protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
    {
        base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
        if (!_integrationHintInstalled && _selection != null)
        {
            var hint = BeatSaberUI.DiContainer.InstantiateComponent<HMUI.HoverHint>(_selection.gameObject);
            hint.text = IntegrationHint;
            _selection.raycastTarget = true;
            _integrationHintInstalled = true;
        }
        ApplyState();
    }

    private void ApplyState()
    {
        if (_selection == null) return;
        _selection.text = _selectionText;
        _pagination.text = _paginationText;
        _previous.interactable = _navigation.Previous.HasValue;
        _first.interactable = _navigation.First.HasValue;
        _next.interactable = _navigation.Next.HasValue;
        _last.interactable = _navigation.Last.HasValue;
    }

    [UIAction("refresh")] private void RefreshPage() => Refresh?.Invoke();
    [UIAction("scope-global")] private void GlobalScope() => SelectScope?.Invoke(LeaderboardScope.Global);
    [UIAction("scope-country")] private void CountryScope() => SelectScope?.Invoke(LeaderboardScope.Country);
    [UIAction("scope-following")] private void FollowingScope() => SelectScope?.Invoke(LeaderboardScope.Following);
    [UIAction("auto")] private void SelectAuto() => SelectPrimary?.Invoke("Auto");
    [UIAction("bl")] private void SelectBeatLeader() => SelectPrimary?.Invoke("BL");
    [UIAction("ss")] private void SelectScoreSaber() => SelectPrimary?.Invoke("SS");
    [UIAction("previous")] private void PreviousPage() => MovePage?.Invoke(-1);
    [UIAction("first")] private void FirstPage() => GoToFirstPage?.Invoke();
    [UIAction("last")] private void LastPage() => GoToLastPage?.Invoke();
    [UIAction("next")] private void NextPage() => MovePage?.Invoke(1);
    [UIAction("columns")] private void OpenColumns() => ColumnSettings?.Show(gameObject, message => SettingsError?.Invoke(message));
    protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
    {
        ColumnSettings?.Hide();
        base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
    }
    private void OnDisable() => ColumnSettings?.Hide();
    protected override void OnDestroy()
    {
        ColumnSettings?.Hide();
        ColumnSettings = null;
        SettingsError = null;
        Refresh = null; SelectPrimary = null; MovePage = null; GoToFirstPage = null; GoToLastPage = null;
        base.OnDestroy();
    }
}


