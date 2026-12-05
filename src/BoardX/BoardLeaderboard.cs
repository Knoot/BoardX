using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using BoardX.Core;
using BoardX.UI;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Settings;
using HMUI;
using LeaderboardCore.Interfaces;
using LeaderboardCore.Managers;
using LeaderboardCore.Models;
using UnityEngine;
using UnityEngine.SceneManagement;
using Zenject;

namespace BoardX;

internal sealed class BoardLeaderboard : CustomLeaderboard, IInitializable, IDisposable, INotifyLeaderboardSet
{
    private readonly CustomLeaderboardManager _manager;
    private readonly BoardConfig _settings;
    private readonly ColumnSettings _columnSettings;
    private readonly IPA.Logging.Logger _logger;
    private readonly HttpClient _client = new HttpClient();
    private readonly LeaderboardHttpTransport _transport;
    private readonly LeaderboardSession _session;
    private readonly LocalPlayerSource _localPlayer;
    private readonly CompatibilityChecker _compatibility = new();
    private readonly DiContainer _menu;
    private readonly SoloFreePlayFlowCoordinator? _soloFlow;
    private readonly BeatmapLevelsModel? _levels;
    private readonly GameScenesManager? _scenes;
    private readonly PersonalScoreProvider _personalScores;
    private readonly DiagnosticJournal _journal;
    private readonly ModSettings _modSettings;
    private readonly HashSet<MapContext> _visited = new();
    private readonly HashSet<string> _visitedHashes = new(StringComparer.Ordinal);
    private StandardLevelDetailView? _detail;
    private bool _registered;
    private bool _menuActive;
    private BSMLSettings? _settingsMenu;
    private BoardView? _view;
    private BoardPanel? _panel;
    private bool _disposed;
    private MapContext? _map;
    private BeatmapKey? _replayMap;
    private LeaderboardQuery? _query;
    private int _pageNumber = 1;
    protected override ViewController panelViewController => _panel!;
    protected override ViewController leaderboardViewController => _view!;
    protected override string leaderboardId => "";

    [Inject]
    public BoardLeaderboard(CustomLeaderboardManager manager, BoardConfig settings, IPA.Logging.Logger logger, DiContainer menu,
        [InjectOptional] IPlatformUserModel? platformUser = null, [InjectOptional] SoloFreePlayFlowCoordinator? soloFlow = null,
        [InjectOptional] BeatmapLevelsModel? levels = null, [InjectOptional] GameScenesManager? scenes = null)
    {
        _manager = manager; _settings = settings; _logger = logger;
        _columnSettings = new ColumnSettings(settings, columns => _view?.SetPointsColumns(columns),
            visible => _view?.SetScoreVisible(visible));
        _menu = menu;
        _soloFlow = soloFlow;
        _levels = levels;
        _scenes = scenes;
        _journal = new DiagnosticJournal(Path.Combine(IPA.Utilities.UnityGame.UserDataPath, "BoardX", "Diagnostics"),
            typeof(BoardLeaderboard).Assembly.GetName().Version!.ToString(3), "1.40.8", _logger.Warn);
        _modSettings = new ModSettings(settings, ApplySettings, OpenDiagnosticsFolderAsync, _journal.ClearAsync, _logger.Warn);
        _transport = new LeaderboardHttpTransport(_client, journal: _journal, parallelProviders: true);
        var metadata = new RestRatingMetadataProvider(_transport);
        var cache = new RatingMetadataCache(metadata.LoadAsync,
            Path.Combine(IPA.Utilities.UnityGame.UserDataPath, "BoardX", "rating-metadata.json"), journal: _journal);
        _localPlayer = new LocalPlayerSource(platformUser);
        var blocks = new LeaderboardBlockCache(_journal);
        var missing = new PersonalNotFoundCache(_journal);
        var secondary = new RestSecondaryProvider(_transport, checkScoreSaberMetadata: false, blocks: blocks, missing: missing);
        _personalScores = new PersonalScoreProvider(secondary);
        _session = new LeaderboardSession(new PrimaryLeaderboardProvider(_transport, loadMetadata: false),
            enricher: new SecondaryEnricher(secondary, recordTotal: cache.RecordGlobalTotal, journal: _journal, getTotal: cache.GetGlobalTotal),
            personal: new PersonalScoreLoader(_localPlayer, _personalScores, journal: _journal, blocks: blocks), pointsColumns: _columnSettings.Selection, metadata: cache,
            journal: _journal, blocks: blocks, missing: missing);
    }

    public void Initialize()
    {
        _settingsMenu = BSMLSettings.Instance;
        _settingsMenu.AddSettingsMenu("BoardX", "BoardX.UI.ModSettings.bsml", _modSettings);
        ApplySettings();
    }

    private void CreateViews()
    {
        _view = BeatSaberUI.CreateViewController<BoardView>();
        _panel = BeatSaberUI.CreateViewController<BoardPanel>();
        _view.Attach(_session, _logger);
        _view.VisibilityChanged = OnVisibilityChanged;
        _view.CanLoad = () => AcceptSelection && _journal.Mode == BoardRunMode.Normal;
        _view.SetPointsColumns(_columnSettings.Selection);
        _view.SetScoreVisible(_columnSettings.Score);
        _panel.ColumnSettings = _columnSettings;
        _panel.SettingsError = message => _logger.Warn("BoardX column settings: " + message);
        _panel.Refresh = () => _view?.Reload();
        _panel.SelectPrimary = SelectPrimary;
        _panel.MovePage = MovePage;
        _panel.GoToFirstPage = GoToFirstPage;
        _panel.GoToLastPage = GoToLastPage;
        var replayCheck = _compatibility.CheckReplayNavigator(_menu);
        _view.ReplayVerifier = _compatibility.ReplayVerification;
        _view.ReplayFlow = _soloFlow;
        try
        {
            _view.ScoreSaberReplay = ScoreSaberReplay.TryCreate(_menu, _levels, _personalScores);
            _logger.Debug(_view.ScoreSaberReplay != null ? "SS replay · services resolved" : "SS replay · services unavailable");
        }
        catch (Exception error) { _logger.Debug("SS replay · " + error.GetBaseException().GetType().Name); }
        _logger.Info(replayCheck);
        _panel.IntegrationHint = _compatibility.Describe() + "\n" + replayCheck;
    }

    public override bool ShowForLevel(BeatmapKey? selectedLevel) => _registered;
    internal bool AcceptSelection => _registered && _menuActive && !_disposed;

    private void ApplySettings()
    {
        if (_disposed) return;
        if (_settings.Enabled && !_registered)
        {
            if (_view == null) CreateViews();
            _registered = true;
            _menuActive = SceneManager.GetActiveScene().name == "MainMenu" && _scenes?.isInTransition != true;
            if (_menuActive) _journal.PauseWrites(false);
            SceneManager.activeSceneChanged += OnSceneChanged;
            if (_scenes != null)
            {
                _scenes.transitionDidStartEvent += OnTransitionStarted;
                _scenes.transitionDidFinishEvent += OnTransitionFinished;
            }
            _session.Changed += OnStateChanged;
            _localPlayer.Changed += _session.NotifyIdentityChanged;
            _localPlayer.SetActive(_menuActive);
            _manager.Register(this);
            var detail = UnityEngine.Object.FindObjectOfType<StandardLevelDetailView>();
            if (detail != null && detail.isActiveAndEnabled && AcceptSelection) ObserveSelection(detail);
        }
        else if (!_settings.Enabled && _registered) DisableBoard();
        ReconcileMode();
    }

    private void DisableBoard()
    {
        if (!_registered) return;
        _registered = false;
        SceneManager.activeSceneChanged -= OnSceneChanged;
        if (_scenes != null)
        {
            _scenes.transitionDidStartEvent -= OnTransitionStarted;
            _scenes.transitionDidFinishEvent -= OnTransitionFinished;
        }
        _session.Changed -= OnStateChanged;
        _localPlayer.Changed -= _session.NotifyIdentityChanged;
        _localPlayer.SetActive(false);
        StopLoading("disabled");
        _columnSettings.Hide();
        _manager.Unregister(this);
        DestroyViews();
        _detail = null;
        _map = null;
        _replayMap = null;
        _query = null;
        _pageNumber = 1;
        _journal.Flush();
    }

    private void DestroyViews()
    {
        _view?.Detach();
        if (_view != null) UnityEngine.Object.Destroy(_view.gameObject);
        if (_panel != null) UnityEngine.Object.Destroy(_panel.gameObject);
        _view = null;
        _panel = null;
    }

    private void OnSceneChanged(Scene previous, Scene next) =>
        SetMenuActive(next.name == "MainMenu" && _scenes?.isInTransition != true);

    private void OnTransitionStarted(GameScenesManager.SceneTransitionType type, float duration) => SetMenuActive(false);

    private void OnTransitionFinished(GameScenesManager.SceneTransitionType type, ScenesTransitionSetupDataSO setup, DiContainer container) =>
        SetMenuActive(SceneManager.GetActiveScene().name == "MainMenu");

    private void SetMenuActive(bool active)
    {
        if (!_registered || _disposed || _menuActive == active) return;
        _menuActive = active;
        _journal.PauseWrites(!_menuActive);
        _localPlayer.SetActive(_menuActive);
        if (!_menuActive)
        {
            if (_map != null) _session.InvalidatePersonalAfterPlay(_map);
            _detail = null;
            _map = null;
            _replayMap = null;
            _pageNumber = 1;
            StopLoading("menuExit");
            _view?.CancelReplayCheck();
        }
        else
        {
            var detail = UnityEngine.Object.FindObjectOfType<StandardLevelDetailView>();
            if (detail != null && detail.isActiveAndEnabled) ObserveSelection(detail);
            else ReconcileMode();
        }
    }

    private void StopLoading(string reason = "hidden")
    {
        _session.Hide(reason);
        _session.ClearCache();
        _journal.Mode = BoardRunMode.Off;
    }

    internal void ObserveSelection(StandardLevelDetailView detail)
    {
        _detail = detail;
        OnLeaderboardSet(detail.beatmapKey);
        ReconcileMode();
    }

    internal void EndSelection(StandardLevelDetailView detail)
    {
        if (_detail != detail) return;
        _detail = null;
        StopLoading();
    }

    private void OnVisibilityChanged(bool visible)
    {
        if (visible)
        {
            _journal.Mode = BoardRunPolicy.Resolve(_registered, _menuActive, true, _settings.ShadowMode, false);
            if (_journal.Mode == BoardRunMode.Normal && _view != null)
            {
                _view.ReplayMapKey = _replayMap;
                _view.SetQuery(_query, CurrentProvider, load: false);
                UpdatePanel();
            }
            return;
        }
        ReconcileMode();
    }

    private void ReconcileMode()
    {
        var mode = BoardRunPolicy.Resolve(_registered, _menuActive, _view?.Visible == true,
            _settings.ShadowMode, _detail != null && _detail.isActiveAndEnabled && _map != null);
        if (mode == BoardRunMode.Off)
        {
            if (_journal.Mode != BoardRunMode.Off) StopLoading();
            return;
        }
        _journal.Mode = mode;
        if (mode == BoardRunMode.Shadow && _map != null && _query != null)
        {
            _pageNumber = 1;
            _query = new LeaderboardQuery(_query.Provider, _map);
            _ = ObserveLoadAsync(_session.ShowAsync(_query));
        }
        else if (mode == BoardRunMode.Normal)
        {
            _view?.SetQuery(_query, CurrentProvider);
            UpdatePanel();
        }
        else if (mode == BoardRunMode.Shadow)
            StopLoading();
    }

    private async Task ObserveLoadAsync(Task load)
    {
        try { await load; }
        catch (Exception error) { _logger.Warn("BoardX load: " + error.GetType().Name); }
    }

    private async Task OpenDiagnosticsFolderAsync()
    {
        await Task.Run(() => Directory.CreateDirectory(_journal.DirectoryPath));
        Process.Start(new ProcessStartInfo { FileName = _journal.DirectoryPath, UseShellExecute = true });
    }

    public void OnLeaderboardSet(BeatmapKey beatmapKey)
    {
        if (!AcceptSelection) return;
        var map = ToMap(beatmapKey);
        _replayMap = map == null ? null : beatmapKey;
        if (_view?.Visible == true) _view.ReplayMapKey = _replayMap;
        if (Equals(_map, map)) return;
        _pageNumber = 1;
        _logger.Debug("BoardX selection: " + (map == null ? "unsupported" : map.Hash + "/" + map.Difficulty + "/" + map.Mode));
        _map = map;
        var mode = BoardRunPolicy.Resolve(_registered, _menuActive, _view?.Visible == true, _settings.ShadowMode, _detail != null);
        if (map != null && mode != BoardRunMode.Off)
        {
            var repeat = _visited.Contains(map);
            var repeatHash = _visitedHashes.Contains(map.Hash);
            if (_visited.Count < 4096) _visited.Add(map);
            if (_visitedHashes.Count < 4096) _visitedHashes.Add(map.Hash);
            _journal.Record(mode, "selection", repeat ? "revisitDifficulty" : repeatHash ? "newDifficulty" : "newMap");
        }
        UpdateContext();
    }

    private RatingProvider CurrentProvider =>
        _settings.EffectivePrimary(_compatibility.BeatLeaderActive, _compatibility.ScoreSaberActive) == "BL"
            ? RatingProvider.BeatLeader : RatingProvider.ScoreSaber;

    private void UpdateContext()
    {
        _query = _map == null ? null : new LeaderboardQuery(CurrentProvider, _map, _pageNumber);
        ReconcileMode();
    }

    private void SelectPrimary(string primary)
    {
        if (_disposed || _settings.PrimaryLeaderboard == primary) return;
        _settings.PrimaryLeaderboard = primary;
        _pageNumber = 1;
        UpdateContext();
    }

    private PageNavigation Navigation => new PageNavigation(_query, _session.State.Page);

    private void MovePage(int delta) => SelectPage(delta > 0 ? Navigation.Next : Navigation.Previous);
    private void GoToFirstPage() => SelectPage(Navigation.First);
    private void GoToLastPage() => SelectPage(Navigation.Last);

    private void SelectPage(int? target)
    {
        if (_disposed || !target.HasValue) return;
        _pageNumber = target.Value;
        UpdateContext();
    }

    private void OnStateChanged(LeaderboardState state) => UpdatePanel();

    private void UpdatePanel()
    {
        if (_view?.Visible == true)
            _panel?.SetState(_settings.PrimaryLeaderboard, _query?.ProviderName ?? "", _pageNumber, Navigation);
    }

    private static MapContext? ToMap(BeatmapKey key)
    {
        // Reject WIP suffixes rather than truncating them into a published map identity.
        const string prefix = "custom_level_";
        if (key.levelId == null || !key.levelId.StartsWith(prefix, StringComparison.Ordinal)
            || key.levelId.Length != prefix.Length + 40 || key.beatmapCharacteristic == null) return null;
        try { return new MapContext(key.levelId.Substring(prefix.Length), key.difficulty.ToString(), key.beatmapCharacteristic.serializedName); }
        catch (ArgumentException) { return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        DisableBoard();
        _disposed = true;
        _settingsMenu?.RemoveSettingsMenu(_modSettings);
        _settingsMenu = null;
        _localPlayer.Dispose();
        DestroyViews();
        _map = null; _query = null;
        _session.ClearCache();
        _ = ReleaseTransportAsync();
    }

    private async System.Threading.Tasks.Task ReleaseTransportAsync()
    {
        try { await _session.DrainAsync(); await _journal.FinishAsync(); }
        catch (Exception ex) { _logger.Warn("BoardX shutdown: " + ex.GetType().Name); }
        finally { _transport.Dispose(); _client.Dispose(); }
    }
}

