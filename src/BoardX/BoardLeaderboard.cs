using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
#if BS_1_44_1
using GamePlatform = OculusStudios.Platform.Core.IPlatform;
#else
using GamePlatform = IPlatformUserModel;
#endif

namespace BoardX;

internal sealed partial class BoardLeaderboard : CustomLeaderboard, IInitializable, IDisposable, INotifyLeaderboardSet
{
    private readonly CustomLeaderboardManager _manager;
    private readonly BoardConfig _settings;
    private readonly ColumnSettings _columnSettings;
    private readonly IPA.Logging.Logger _logger;
    private readonly HttpClient _client = new(new HttpClientHandler { UseCookies = false });
    private readonly LeaderboardHttpTransport _transport;
    private readonly ScoreAnalyticsService _scoreAnalytics;
    private readonly LeaderboardSession _session;
    private readonly LocalPlayerSource _localPlayer;
    private readonly CompatibilityChecker _compatibility = new();
    private readonly DiContainer _menu;
    private ReplayTabController? _replayTab;
    private readonly SoloFreePlayFlowCoordinator? _soloFlow;
    private readonly BeatmapLevelsModel? _levels;
    private readonly GameScenesManager? _scenes;
    private readonly PersonalScoreProvider _personalScores;
    private readonly ScopeResolver _scopeResolver;
    private ScoreSaberObserver? _scoreSaberObserver;
    private bool _observerChecked;
    private ShadowSnapshot? _observed;
    private System.Threading.CancellationTokenSource? _scopeResolution;
    private readonly DiagnosticJournal _journal;
    private readonly ProviderMenus _providerMenus;
    private LeaderboardQuery? _providerMenuReturn;
    private readonly ModSettings _modSettings;
    private readonly HashSet<MapContext> _visited = new();
    private readonly HashSet<string> _visitedHashes = new(StringComparer.Ordinal);
    private StandardLevelDetailView? _detail;
    private bool _registered;
    private bool _menuActive;
    private BSMLSettings? _settingsMenu;
    private BoardView? _view;
    private readonly MapModifierObserver _mapModifierObserver;
    private BoardPanel? _panel;
    private bool _disposed;
    private RankingModes _modes;
    private MapContext? _map;
    private BeatmapKey? _replayMap;
    private LeaderboardQuery? _query;
    private int _pageNumber = 1;
    private LeaderboardQuery? _independentPage;
    private bool _restoreIndependentPage;
    private readonly ActiveModSettings _activeSettings;
    private readonly bool _friendsHideNa;
    private readonly HashSet<string> _hiddenBeatLeaderPlayers;
    private Images.ImageService? _images;
    private readonly ImageDiagnostics _imageDiagnostics;
    private (bool Enabled, bool Shadow, bool Handoff)? _appliedSettings;
    protected override ViewController panelViewController => _panel!;
    protected override ViewController leaderboardViewController => _view!;
    protected override string leaderboardId => "";

    [Inject]
    public BoardLeaderboard(CustomLeaderboardManager manager, BoardConfig settings, IPA.Logging.Logger logger, DiContainer menu,
        BeatLeaderAuthentication authentication, ScoreSaberAuthentication scoreSaberAuthentication,
        [InjectOptional] PlayerDataModel? playerData = null, [InjectOptional] GamePlatform? platformUser = null, [InjectOptional] SoloFreePlayFlowCoordinator? soloFlow = null,
        [InjectOptional] BeatmapLevelsModel? levels = null, [InjectOptional] GameScenesManager? scenes = null)
    {
        _manager = manager; _settings = settings; _logger = logger;
        _modes = settings.Modes;
        _authentication = authentication;
        _scoreSaberAuthentication = scoreSaberAuthentication;
        _mapModifierObserver = new MapModifierObserver(playerData);
        _authPlatform = platformUser;
        _activeSettings = new(settings.Enabled, settings.ShadowMode, settings.ContextHandoff, settings.ProfileLatencyResearch, settings.ImageOptions);
        _friendsHideNa = settings.ScoreSaberFriendsHideNa;
        _hiddenBeatLeaderPlayers = new HashSet<string>((settings.HiddenBeatLeaderPlayers ?? "")
            .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        _columnSettings = new ColumnSettings(settings, columns => _view?.SetPointsColumns(columns, settings.EstimatePoints),
            visible => _view?.SetScoreVisible(visible), details => { _view?.SetDetailsColumns(details); UpdateShadowAvatars(); },
            SelectPrimary, prestige => _view?.SetPrestige(prestige));
        _menu = menu;
        _soloFlow = soloFlow;
        _levels = levels;
        _scenes = scenes;
        _journal = new DiagnosticJournal(Path.Combine(IPA.Utilities.UnityGame.UserDataPath, "BoardX", "Diagnostics"),
            typeof(BoardLeaderboard).Assembly.GetName().Version!.ToString(3), UnityEngine.Application.version.Split('_')[0], _logger.Warn);
        _providerMenus = new ProviderMenus(_menu, _soloFlow, _journal, _logger);
        _authentication.Journal = _journal;
        _imageDiagnostics = new ImageDiagnostics(() => _images, _logger.Info);
        _modSettings = new ModSettings(settings, OpenDiagnosticsFolderAsync, _journal.ClearAsync, _logger.Warn, _imageDiagnostics);
        _transport = new LeaderboardHttpTransport(_client, journal: _journal, parallelProviders: true)
        {
            BeatLeaderCooldown = authentication.Cooldown,
            ScoreSaberCooldown = _scoreSaberAuthentication.Cooldown
        };
        _prestige = new PrestigeService(_transport, _journal);
        var metadata = new RestRatingMetadataProvider(_transport);
        var cache = new RatingMetadataCache(metadata.LoadAsync,
            Path.Combine(IPA.Utilities.UnityGame.UserDataPath, "BoardX", "rating-metadata.json"), journal: _journal);
        _localPlayer = new LocalPlayerSource(platformUser);
        _profiles = new PlayerProfileService(_transport, _journal);
        _profiles.SetModes(_modes);
        _profileBrowser = new PlayerProfileBrowser(_transport, authentication, _profiles, ReadAuthenticatedRatingsAsync)
        {
            ReadFriends = (player, modes, token) => _scoreSaberAuthentication.ReadProfileFriendsAsync(
                _scoreSaberAuthMenu, player, modes, _transport, token)
        };
        _scoreAnalytics = new ScoreAnalyticsService(_transport, _journal);
        var steamFriends = new SteamFriendsSource(reason =>
            _journal.Record(_journal.OperationMode, "scopeUnavailable", reason, RatingProvider.ScoreSaber));
        _scopeResolver = new ScopeResolver(_profiles, _localPlayer)
        {
            FriendsFilter = steamFriends.ReadFilter,
            HideNa = () => _friendsHideNa
        };
        var blocks = new LeaderboardBlockCache(_journal) { ActiveScoreSaberRealm = cache.GetScoreSaberRealmContext };
        var missing = new PersonalNotFoundCache(_journal);
        var secondary = new RestSecondaryProvider(_transport, checkScoreSaberMetadata: false, blocks: blocks, missing: missing)
            { ActiveScoreSaberRealm = cache.GetScoreSaberRealmContext };
        _personalScores = new PersonalScoreProvider(secondary);
        var beatLeader = new BeatLeaderProvider(_transport)
        {
            CurrentOwner = () => _localPlayer.CurrentProfileId,
            BotsHidden = _profiles.CanUseBeatLeaderGlobalPlayer,
            AccountRevision = () => _profiles.AccountRevision
        };
        var scoreSaber = new ScoreSaberProvider(_transport, loadMetadata: false)
        {
            ActiveRealm = cache.GetScoreSaberRealmContext,
            CombinedScores = (query, token) => _scoreSaberAuthMenu is { } menu
                ? _scoreSaberAuthentication.ReadCombinedAsync(menu, query, _transport,
                    () => cache.GetScoreSaberRealmContext(query.Map), token)
                : Task.FromResult<LeaderboardPage?>(null)
        };
        var primary = new PrimaryLeaderboardProvider(beatLeader, scoreSaber);
        var personal = new PersonalScoreLoader(_localPlayer, _personalScores, journal: _journal, blocks: blocks)
        {
            ActiveScoreSaberRealm = cache.GetScoreSaberRealmContext,
            CurrentOwner = () => _localPlayer.CurrentProfileId
        };
        _session = new LeaderboardSession(primary,
            enricher: new SecondaryEnricher(secondary, recordTotal: cache.RecordGlobalTotal, journal: _journal, getTotal: cache.GetGlobalTotal),
            personal: personal, pointsColumns: _columnSettings.Selection, metadata: cache,
            journal: _journal, blocks: blocks, missing: missing)
        {
            FriendsLoader = new ScoreSaberFriendsLoader((query, page, members, map, token) =>
                _scoreSaberAuthentication.ReadFriendsAsync(_scoreSaberAuthMenu, query, page, members, map, _transport, token),
                query => _scoreSaberAuthentication.FriendsGeneration(_scoreSaberAuthMenu, query), journal: _journal),
            AuthenticatedRatings = ReadAuthenticatedRatingsAsync,
            EstimatePoints = settings.EstimatePoints,
            LoadScoreSaberCurve = metadata.LoadScoreSaberCurveAsync,
            AuthenticationNeeded = () => StartAuthentication(recover: true)
        };
    }

    public void Initialize()
    {
        _mapModifierObserver.Start();
        _settingsMenu = BSMLSettings.Instance;
        _settingsMenu.AddSettingsMenu("BoardX", "BoardX.UI.ModSettings.bsml", _modSettings);
        ApplySettings();
    }

    private void CreateViews()
    {
        _view = BeatSaberUI.CreateViewController<BoardView>();
        _panel = BeatSaberUI.CreateViewController<BoardPanel>();
        _view.Attach(_session, _logger, _mapModifierObserver);
        _view.ScoreAnalytics = _scoreAnalytics;
        _view.IsPlayerHidden = _hiddenBeatLeaderPlayers.Contains;
        _view.SetPlayerHidden = SetBeatLeaderPlayerHidden;
        _view.FollowingAction = BeatLeaderFollowingAsync;
        _view.Prestige = _prestige;
        _view.SetPrestige(_columnSettings.Prestige);
        _view.VisibilityChanged = OnVisibilityChanged;
        _view.LoadStarted = OnProfileTableLoad;
        _view.CanLoad = () => AcceptSelection && _journal.Mode == BoardRunMode.Normal && _scopeResolution == null
            && !_handoffPending && _replayReturn == null;
        _view.CanMaskNativeHeader = () => AcceptSelection;
        _view.SetPointsColumns(_columnSettings.Selection, _columnSettings.EstimatePoints);
        _view.SetScoreVisible(_columnSettings.Score);
        _view.SetDetailsColumns(_columnSettings.Details);
        var view = _view;
        view.OpenSettings = table =>
        {
            _logger.Debug("BoardX settings button clicked");
            _columnSettings.Show(view.gameObject, table, message => _logger.Warn("BoardX settings: " + message));
        };
        view.ResizeSettings = _columnSettings.UpdateBounds;
        view.CloseSettings = _columnSettings.Hide;
        _columnSettings.Closed = () => _view?.UpdateMyReplay();
        view.SettingsShown = () => _columnSettings.IsShown;
        view.Refresh = () =>
        {
            _profileBrowser.Clear();
            _profilePending = PlayerProfileRequest.Refresh;
            ResolveNormal(refresh: true);
        };
        view.OpenProviderMenu = OpenProviderMenu;
        view.ScopeAction = SelectScope;
        view.ModesChanged = SelectModes;
        view.AroundYou = GoAroundYou;
        view.PageAction = action =>
        {
            switch (action)
            {
                case 0: GoToFirstPage(); break;
                case 1: MovePage(-1); break;
                case 2: MovePage(1); break;
                case 3: GoToLastPage(); break;
            }
        };
        _view.Replay = _replayTab ??= new ReplayTabController(_settings, _menu, _levels, _soloFlow, _logger.Debug, CaptureReplayPage, _journal);
        _view.ResolveReplayMapKey = () => _replayMap;
        _view.LocalReplayPlayer = () => _localPlayer.CurrentProfileId;
        _view.LocalCover = ResolveLocalCover;
        _view.ProfileBrowser = _profileBrowser;
        _view.ProfileLevel = ProfileLevel;
        _view.ResolveCoverLevel = () => _coverLevelId;
    }

    public override bool ShowForLevel(BeatmapKey? selectedLevel) => _registered;
    internal bool AcceptSelection => _registered && _menuActive && !_disposed;

    private void ApplySettings()
    {
        if (_disposed) return;
        if (!_activeSettings.ProfileLatencyResearch) ClearProfileResearch();
        var previous = _appliedSettings;
        var current = (_activeSettings.Enabled, Shadow: _activeSettings.ShadowMode, Handoff: _activeSettings.ContextHandoff);
        _appliedSettings = current;
        var handoffOnly = previous is { } old && old.Enabled == current.Enabled
            && old.Shadow == current.Shadow && old.Handoff != current.Handoff;
        if (_activeSettings.Enabled && !_registered)
        {
            if (_view == null) CreateViews();
            _images = new Images.ImageService(_activeSettings.Images, _journal);
            _view!.Images = _images;
            _registered = true;
            _menuActive = SceneManager.GetActiveScene().name == "MainMenu" && _scenes?.isInTransition != true;
            _journal.ObserveOutsideMenu(!_menuActive);
            _journal.ContextChanged(BoardRunMode.Normal, _menuActive ? "menuEntered" : "outsideMenu");
            _images.SetMenu(_menuActive);
            if (_menuActive) _journal.PauseWrites(false);
            SceneManager.activeSceneChanged += OnSceneChanged;
            if (_scenes != null)
            {
                _scenes.transitionDidStartEvent += OnTransitionStarted;
                _scenes.transitionDidFinishEvent += OnTransitionFinished;
            }
            _session.Changed += OnStateChanged;
            _session.PersonalChanged += OnAvatarPersonalChanged;
#if !BS_1_44_1
            _localPlayer.Changed += OnLocalIdentityChanged;
#endif
            _localPlayer.SetActive(_menuActive);
            _authentication.Changed += OnAuthenticationChanged;
            if (_menuActive) OpenAuthenticationMenu();
            _manager.Register(this);
            var detail = UnityEngine.Object.FindObjectOfType<StandardLevelDetailView>();
            if (detail != null && detail.isActiveAndEnabled && AcceptSelection) ObserveSelection(detail);
        }
        else if (!_activeSettings.Enabled && _registered) DisableBoard();
        UpdateShadowObserver();
        if (previous != current) RecordHandoffSetting(previous?.Shadow == true);
        if (!handoffOnly) ReconcileMode();
    }

    private void RecordHandoffSetting(bool previousShadow = false)
    {
        if (!AcceptSelection) return;
        var mode = _view?.Visible == true ? BoardRunMode.Normal
            : _activeSettings.ShadowMode || previousShadow ? BoardRunMode.Shadow : BoardRunMode.Off;
        _journal.Record(mode, "settings", "contextHandoff",
            data: new { configured = _activeSettings.ContextHandoff, effective = _activeSettings.HandoffEnabled });
        _journal.Flush();
    }

    private void Cleanup(Action release)
    {
        try { release(); }
        catch (Exception error) { _logger.Warn("BoardX cleanup: " + error.GetType().Name); }
    }

    private void DisableBoard()
    {
        if (!_registered) return;
        _registered = false;
        _providerMenuReturn = null;
        _authentication.Changed -= OnAuthenticationChanged;
        Cleanup(CloseAuthenticationMenu);
        Cleanup(_imageDiagnostics.Stop);
        var images = _images;
        _images = null;
        if (images != null) Cleanup(images.Dispose);
        Cleanup(_scoreAnalytics.Clear);
        Cleanup(CancelProfiles);
        Cleanup(ClearProfileResearch);
        Cleanup(UnwatchProfileGameplay);
        Cleanup(UnwatchDiagnosticGameplay);
        Cleanup(() => _profiles.SetAccount(null));
        _profileOwner = null;
        Cleanup(() => RejectReplayPage("disabled"));
        Cleanup(UpdateShadowObserver);
        SceneManager.activeSceneChanged -= OnSceneChanged;
        if (_scenes != null)
        {
            _scenes.transitionDidStartEvent -= OnTransitionStarted;
            _scenes.transitionDidFinishEvent -= OnTransitionFinished;
        }
        _session.Changed -= OnStateChanged;
        _session.PersonalChanged -= OnAvatarPersonalChanged;
#if !BS_1_44_1
        _localPlayer.Changed -= OnLocalIdentityChanged;
#endif
        Cleanup(() => _localPlayer.SetActive(false));
        Cleanup(() => StopLoading("disabled"));
        _journal.ObserveOutsideMenu(false);
        Cleanup(() => _view?.ReleaseNativeHeaderMask());
        Cleanup(() => _manager.Unregister(this));
        Cleanup(DestroyViews);
        _detail = null;
        _map = null;
        _replayMap = null;
        _coverLevelId = null;
        _query = null;
        _runtimeScope = null;
        _runtimeProvider = null;
        _pageNumber = 1;
        Cleanup(_journal.Flush);
    }

    private void DestroyViews()
    {
        _view?.Detach();
        _columnSettings.Dispose();
        if (_view != null) UnityEngine.Object.Destroy(_view.gameObject);
        if (_panel != null) UnityEngine.Object.Destroy(_panel.gameObject);
        _view = null;
        _panel = null;
    }

    private void OnSceneChanged(Scene previous, Scene next)
    {
        if (next.name == "GameCore")
            _journal.ContextChanged(BoardRunMode.Normal, "mapSceneEntered");
        if (previous.name == "GameCore")
        {
            if (_diagnosticGameplay != null)
            {
                _journal.Record(BoardRunMode.Normal, "context", "mapInterrupted", data: new { reason = "sceneExitWithoutFinish" });
                UnwatchDiagnosticGameplay();
            }
            _journal.ContextChanged(BoardRunMode.Normal, "mapSceneExited");
        }
        SetMenuActive(next.name == "MainMenu" && _scenes?.isInTransition != true);
    }

    private void OnTransitionStarted(GameScenesManager.SceneTransitionType type, float duration) => SetMenuActive(false);

    private void OnTransitionFinished(GameScenesManager.SceneTransitionType type, ScenesTransitionSetupDataSO setup, DiContainer container)
    {
        WatchProfileGameplay(setup as StandardLevelScenesTransitionSetupDataSO);
        WatchDiagnosticGameplay(setup as StandardLevelScenesTransitionSetupDataSO);
        SetMenuActive(SceneManager.GetActiveScene().name == "MainMenu");
    }

    private StandardLevelScenesTransitionSetupDataSO? _diagnosticGameplay;
    private void WatchDiagnosticGameplay(StandardLevelScenesTransitionSetupDataSO? setup)
    {
        UnwatchDiagnosticGameplay();
        if (!_registered || setup == null || SceneManager.GetActiveScene().name != "GameCore") return;
        _diagnosticGameplay = setup;
        _journal.ContextChanged(BoardRunMode.Normal, "mapStarted");
        setup.didFinishEvent += DiagnosticGameplayFinished;
    }

    private void DiagnosticGameplayFinished(StandardLevelScenesTransitionSetupDataSO setup, LevelCompletionResults result)
    {
        if (_diagnosticGameplay != setup) return;
        _journal.Record(BoardRunMode.Normal, "context", "mapFinished", data: new { result = result.levelEndStateType.ToString() });
        UnwatchDiagnosticGameplay();
    }

    private void UnwatchDiagnosticGameplay()
    {
        if (_diagnosticGameplay != null) _diagnosticGameplay.didFinishEvent -= DiagnosticGameplayFinished;
        _diagnosticGameplay = null;
    }

    private void SetMenuActive(bool active)
    {
        if (!_registered || _disposed || _menuActive == active) return;
        _menuActive = active;
        _journal.ObserveOutsideMenu(!active);
        _journal.ContextChanged(BoardRunMode.Normal, active ? "menuEntered" : "menuExited");
        _journal.Record(BoardRunMode.Normal, "context", active ? "servicesResumed" : "servicesSuspended");
        _images?.SetMenu(active);
        if (!active)
        {
            _view?.ReleaseMediaViews();
            ClearShadowAvatars();
        }
        _imageDiagnostics.RecordValidationMenu(active, _replayReturn != null);
        if (!active) _imageDiagnostics.Stop();
        _view?.UpdateNativeHeaderMask();
        UpdateShadowObserver();
        _journal.PauseWrites(!_menuActive);
        _localPlayer.SetActive(_menuActive);
        if (_menuActive) OpenAuthenticationMenu();
        else CloseAuthenticationMenu();
        if (!_menuActive)
        {
            _providerMenuReturn = null;
            CaptureProfileBaseline(_replayReturn != null);
            _replayReturn?.ExitMenu();
            _restoredReplayPage = null;
            _view?.CloseScoreOverview();
            _view?.InvalidateBeatLeaderRating();
            _profileBrowser.Clear();
            if (_map != null) _session.InvalidatePersonalAfterPlay(_map);
            _detail = null;
            _map = null;
            _replayMap = null;
            _coverLevelId = null;
            _pageNumber = 1;
            StopLoading("menuExit");
            _replayTab?.Close();
        }
        else
        {
            _profilePending ??= PlayerProfileRequest.Open;
            RecordHandoffSetting();
            var detail = UnityEngine.Object.FindObjectOfType<StandardLevelDetailView>();
            if (detail != null && detail.isActiveAndEnabled) ObserveSelection(detail);
            else ReconcileMode();
        }
    }

    private void StopLoading(string reason = "hidden")
    {
        CancelProfiles();
        if (_menuActive) ClearProfileResearch();
        else CancelProfileResearch();
        ResetShadowNavigation();
        _observed = null;
        _scopeResolution?.Cancel();
        _scopeResolution = null;
        _session.Hide(reason);
        _session.ClearCache();
        _journal.Mode = BoardRunMode.Off;
    }

    internal void ObserveSelection(StandardLevelDetailView detail)
    {
        _detail = detail;
        OnLeaderboardSet(detail.beatmapKey);
        ReconcileMode();
        _scoreSaberObserver?.SelectionActivated();
    }

    internal void EndSelection(StandardLevelDetailView detail)
    {
        if (_detail != detail) return;
        _detail = null;
        _coverLevelId = null;
        _view?.InvalidateMyReplay();
        _beatLeaderObserver?.EndSelection();
        _scoreSaberObserver?.EndSelection();
        StopLoading();
    }

    private bool _normalVisible;

    private void OnVisibilityChanged(bool visible)
    {
        if (_normalVisible == visible) return;
        _normalVisible = visible;
        if (visible)
        {
            _profilePending ??= PlayerProfileRequest.Open;
            _journal.Mode = BoardRunPolicy.Resolve(_registered, _menuActive, true, _activeSettings.ShadowMode, false);
            if (_journal.Mode == BoardRunMode.Normal && _view != null)
            {
                if (RestoreProviderMenuContext() || _replayReturn != null || _restoredReplayPage?.Equals(_query) == true)
                    ReconcileMode();
                else if (!BeginHandoff()) RestoreIndependentContext(_activeSettings.HandoffEnabled ? "navigationUnavailable" : "handoffDisabled");
                UpdatePanel();
            }
            return;
        }
        if (_soloFlow?.childFlowCoordinator == null) _providerMenuReturn = null;
        CancelProfiles();
        if (_menuActive) ClearProfileResearch();
        else CancelProfileResearch();
        _scopeResolution?.Cancel();
        _scopeResolution = null;
        if (_handoff != null)
        {
            var nextOriginal = _normalExitNavigation;
            ResetShadowNavigation();
            _normalExitNavigation = nextOriginal;
        }
        if (_shadowNavigation == null) _session.Hide("normalHidden");
        ReconcileMode();
        AcceptPendingOriginal();
        _scoreSaberObserver?.SelectionActivated();
    }

    private void ReconcileMode()
    {
        var mode = BoardRunPolicy.Resolve(_registered, _menuActive, _view?.Visible == true,
            _activeSettings.ShadowMode, _providerMenuReturn == null && _detail != null && _detail.isActiveAndEnabled && _map != null);
        if (mode == BoardRunMode.Off)
        {
            if (_journal.Mode != BoardRunMode.Off) StopLoading();
            return;
        }
        _journal.Mode = mode;
        if (mode == BoardRunMode.Normal)
        {
            if (!_handoffPending) ResolveNormal();
            UpdatePanel();
        }
        else if (mode == BoardRunMode.Shadow)
        {
            if (_shadowNavigation?.Query.Map.Equals(_map) == true) ScheduleShadowNavigation();
            else if (_shadowResolution != null) StopShadowNavigation("mapChanged", keepNavigation: true);
        }
    }

    private bool CanObserve => AcceptSelection && _activeSettings.ShadowMode && _view?.Visible != true
        && _providerMenuReturn == null && _detail != null && _detail.isActiveAndEnabled;

    private void UpdateShadowObserver()
    {
        UpdateHandoffObserver();
        if (!_registered || !_menuActive || !_activeSettings.ShadowMode)
        {
            Cleanup(() => _beatLeaderObserver?.Dispose());
            _beatLeaderObserver = null;
            Cleanup(() => _scoreSaberObserver?.Dispose());
            _scoreSaberObserver = null;
            _observerChecked = false;
            if (_shadowNavigation != null || _handoffPending)
            {
                if (_view?.Visible == true) ResetShadowNavigation();
                else StopShadowNavigation("observerDisabled");
            }
            _observed = null;
            return;
        }
        if (_observerChecked) return;
        _observerChecked = true;
        AttachBeatLeaderObserver();
        var observer = new ScoreSaberObserver { RequestedRealm = _modes.ScoreSaber };
        try
        {
            if (observer.Attach(ObserveScoreSaber, reason =>
            {
                if (!CanObserve) return;
                StopShadowNavigation("unsupportedShadowContext");
                _journal.Record(BoardRunMode.Shadow, "behavior", "unsupportedOriginalContext", RatingProvider.ScoreSaber,
                    data: new { reason });
                _journal.Flush();
            }, () =>
            {
                OnOriginalHidden(RatingProvider.ScoreSaber);
            }, () => CanObserve, reason =>
            {
                _journal.Record(BoardRunMode.Shadow, "observer", "publicationSkipped", RatingProvider.ScoreSaber,
                    data: new { reason, registered = _registered, menuActive = _menuActive,
                        detailActive = _detail != null && _detail.isActiveAndEnabled, boardVisible = _view?.Visible == true });
            }))
            {
                _scoreSaberObserver = observer;
                _logger.Debug("BoardX ScoreSaber observer: publication and hide hooks attached");
            }
            else
            {
                observer.Dispose();
                _logger.Warn("BoardX ScoreSaber observer: publication or hide contract unavailable");
            }
        }
        catch (Exception error)
        {
            observer.Dispose();
            _logger.Warn("BoardX ScoreSaber observer: " + error.GetType().Name);
        }
    }

    private void ObserveScoreSaber(BeatmapKey key, int originalPage, LeaderboardScope scope, bool hideNa, string? owner,
        IReadOnlyList<SnapshotRow>? rows)
    {
        if (!CanObserve || ToMap(key, _modes) is not { } map || !map.Equals(_map))
        {
            _journal.Record(BoardRunMode.Shadow, "observer", "publicationSkipped", RatingProvider.ScoreSaber,
                data: new { reason = "selectionOrMapChanged" });
            return;
        }
        var navigation = ShadowNavigation.FromScoreSaber(map, scope, originalPage, hideNa, _friendsHideNa, owner);
        if (navigation == null) { StopShadowNavigation("invalidScoreSaberContext"); return; }
        if (rows == null)
        {
            AcceptShadowNavigation(navigation, false, published: true);
            return;
        }
        if (!navigation.PaginationCompatible || scope != LeaderboardScope.Global || rows.Count == 0) return;
        var query = navigation.Query;
        var previous = _observed;
        if (previous != null && previous.Query.Equals(query) && previous.Rows.SequenceEqual(rows)) return;
        var snapshot = _observed = new ShadowSnapshot(query, rows[0].Position, rows[^1].Position, null, rows, DateTimeOffset.UtcNow);
        _ = CompareShadowAsync(snapshot);
    }
    private async Task CompareShadowAsync(ShadowSnapshot snapshot)
    {
        await Task.Yield();
        var load = _shadowLoad;
        if (load == null) return;
        await load;
        if (!CanObserve || !ReferenceEquals(snapshot, _observed)) return;
        var state = _session.State;
        if (state.Page is not { } page || !page.Query.Equals(snapshot.Query)) return;
        var comparison = SnapshotComparator.Compare(snapshot, page);
        _journal.Record(BoardRunMode.Shadow, "comparison",
            comparison == null ? "notComparable" : state.FromCache ? "dataFreshness" : "originalSourceUnknown",
            snapshot.Query.Provider, data: new
            {
                scope = snapshot.Query.Scope, page = snapshot.Query.PageNumber,
                cacheAgeMs = Math.Max(0, (DateTimeOffset.UtcNow - page.RetrievedAt).TotalMilliseconds),
                originalPublicationOffsetMs = (snapshot.PublishedAt - page.RetrievedAt).TotalMilliseconds,
                boardSource = state.FromCache ? "cache" : "network",
                originalSource = "unknown", originalTiming = "publicationOnly", comparison
            });
        _journal.Flush();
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
        var map = ToMap(beatmapKey, _modes);
        if (_replayReturn is { } replay && (map != null || !string.IsNullOrEmpty(beatmapKey.levelId))
            && !replay.Selection.Map.Equals(map))
            RejectReplayPage("mapChanged");
        if (_restoredReplayPage is { } restored && !restored.Map.Equals(map))
            _restoredReplayPage = null;
        _replayMap = map == null ? null : beatmapKey;
        _coverLevelId = beatmapKey.levelId;
        _view?.UpdateMyReplay();
        if (Equals(_map, map)) return;
        if (_providerMenuReturn is { } previous && !previous.Map.Equals(map)) _providerMenuReturn = null;
        _pageNumber = 1;
        _restoreIndependentPage = false;
        _logger.Debug("BoardX selection: " + (map == null ? "unsupported" : map.Hash + "/" + map.Difficulty + "/" + map.Mode));
        if (_handoffPending || _shadowNavigation?.Query.Map.Equals(_map) == true)
            StopShadowNavigation("mapChanged");
        _map = map;
        var mode = BoardRunPolicy.Resolve(_registered, _menuActive, _view?.Visible == true, _activeSettings.ShadowMode, _detail != null);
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

    private RatingProvider CurrentProvider => _runtimeProvider ??
        (_settings.EffectivePrimary(_compatibility.BeatLeaderActive, _compatibility.ScoreSaberActive) == "BL"
            ? RatingProvider.BeatLeader : RatingProvider.ScoreSaber);

    private LeaderboardScope SelectedScope => _runtimeScope ?? SavedScope;

    private LeaderboardScope SavedScope => Enum.TryParse<LeaderboardScope>(_settings.SelectedScope, out var scope)
        && scope is LeaderboardScope.Country or LeaderboardScope.Following ? scope : LeaderboardScope.Global;

    private void RestoreIndependentContext(string reason = "independentContext")
    {
        _journal.Record(BoardRunMode.Normal, "navigation", "independentFallback", data: new { reason });
        ResetShadowNavigation(); // The production session and its caches can still serve this request.
        _runtimeProvider = null;
        _runtimeScope = null;
        _pageNumber = 1;
        _restoreIndependentPage = true;
        UpdateContext();
    }

    private LeaderboardQuery? ApplyIndependentPage(LeaderboardQuery? selection)
    {
        if (!_restoreIndependentPage) return selection;
        _restoreIndependentPage = false;
        _query = selection == null ? null : PageNavigation.RestoreIndependentPage(selection, _independentPage);
        _pageNumber = _query?.PageNumber ?? 1;
        return _query;
    }

    private void UpdateContext()
    {
        _query = _map == null ? null : new LeaderboardQuery(CurrentProvider, _map, _pageNumber, SelectedScope);
        ReconcileMode();
    }

    private void SelectScope(LeaderboardScope scope)
    {
        if (!AcceptSelection || scope == SelectedScope && scope == SavedScope) return;
        _providerMenuReturn = null;
        RejectReplayPage("scopeChanged");
        if (_handoff != null) ResetShadowNavigation();
        _restoreIndependentPage = false;
        _independentPage = null;
        _settings.SelectedScope = scope.ToString();
        _runtimeScope = scope;
        _pageNumber = 1;
        UpdateContext();
    }

    private void ResolveNormal(bool refresh = false)
    {
        if (refresh && _handoff != null) ResetShadowNavigation();
        _ = ResolveNormalAsync(refresh);
    }

    private async Task ResolveNormalAsync(bool refresh)
    {
        _scopeResolution?.Cancel();
        _scopeResolution = null;
        var query = _query;
        if (!AcceptSelection || _view?.Visible != true) return;
        var replay = _replayReturn;
        if (replay != null)
        {
            if (!replay.Confirmed || _map == null) return;
            if (!replay.Selection.Map.Equals(_map))
            {
                RejectReplayPage("mapChanged");
                RestoreIndependentContext();
                return;
            }
            ResetShadowNavigation();
            query = new LeaderboardQuery(replay.Selection.Provider, _map, 1, replay.Selection.Selection);
        }
        if (refresh || !Equals(query, _session.State.Page?.Query))
        {
            _view.InvalidateMyReplay();
            _view.CloseScoreOverview(selectionChanged: true);
        }
        if (query == null || query.Selection == LeaderboardScope.Global
            || !refresh && !query.IsScoreSaberFriends && query.PlayerId != null
                && (query.Selection == LeaderboardScope.Following || query.Country != null))
        {
            query = replay != null && query != null ? ApplyReplayPage(query) : ApplyIndependentPage(query);
            _view.SetQuery(query, CurrentProvider, load: !refresh);
            if (refresh) _view.Reload();
            return;
        }
        using var request = new System.Threading.CancellationTokenSource();
        _scopeResolution = request;
        try
        {
            var resolution = _scopeResolver.ResolveAsync(query, request.Token);
            if (!resolution.IsCompleted)
            {
                CancelProfiles();
                InterruptProfileSample();
                if (!_restoreIndependentPage || !_session.CanRetainDuringScopeResolution(query))
                    _session.SuspendSelection(query.Map);
            }
            var resolved = await resolution;
            if (!ReferenceEquals(_scopeResolution, request) || request.IsCancellationRequested || _view?.Visible != true) return;
            _scopeResolution = null;
            resolved = replay != null ? ApplyReplayPage(resolved) : ApplyIndependentPage(resolved)!;
            _query = resolved;
            _view.SetQuery(resolved, resolved.Provider, load: !refresh);
            if (refresh) _view.Reload();
            UpdatePanel();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) { _logger.Warn("BoardX scope: " + error.GetType().Name); }
        finally { if (ReferenceEquals(_scopeResolution, request)) _scopeResolution = null; }
    }

    private void SelectModes(RankingModes modes)
    {
        if (_disposed || _modes == modes) return;
        _providerMenuReturn = null;
        RejectReplayPage("contextChanged");
        ResetShadowNavigation();
        _observed = null;
        _restoreIndependentPage = false;
        _independentPage = null;
        _pageNumber = 1;
        CancelProfiles();
        InterruptProfileSample();
        _profiles.SetModes(modes);
        _view?.SetProfile(_modes.ScoreSaber != modes.ScoreSaber ? RatingProvider.ScoreSaber : RatingProvider.BeatLeader, null);
        _profilePending = PlayerProfileRequest.Open;
        _modes = modes;
        _settings.BeatLeaderContext = modes.BeatLeader;
        _settings.ScoreSaberRealm = modes.ScoreSaber;
        if (_beatLeaderObserver != null) _beatLeaderObserver.Modes = modes;
        if (_scoreSaberObserver != null) _scoreSaberObserver.RequestedRealm = modes.ScoreSaber;
        if (_map != null) _map = new MapContext(_map.Hash, _map.Difficulty, _map.Mode, modes);
        UpdateContext();
    }

    private void SelectPrimary(string primary)
    {
        if (_disposed || _settings.PrimaryLeaderboard == primary) return;
        _providerMenuReturn = null;
        RejectReplayPage("providerChanged");
        if (_handoff != null) ResetShadowNavigation();
        _settings.PrimaryLeaderboard = primary;
        _restoreIndependentPage = false;
        _independentPage = null;
        _runtimeProvider = null;
        _pageNumber = 1;
        UpdateContext();
    }

    private PageNavigation Navigation => new PageNavigation(_query, _session.State.Page);

    private void MovePage(int delta) => SelectPage(delta > 0 ? Navigation.Next : Navigation.Previous);
    private void GoToFirstPage() => SelectPage(Navigation.First);
    private void GoToLastPage() => SelectPage(Navigation.Last);

    private void GoAroundYou()
    {
        if (_view is not { Visible: true } view || view.CanLoad?.Invoke() != true || _columnSettings.IsShown
            || _query is not { } selection) return;
        if (_session.AroundYouTarget(selection, recordUnavailable: true) is { } target)
            SelectPage(target.Page, selection);
    }

    private void SelectPage(int? target, LeaderboardQuery? resolvedSelection = null)
    {
        if (_disposed || !target.HasValue) return;
        _providerMenuReturn = null;
        RejectReplayPage("manualPageChanged");
        if (_handoff != null) ResetShadowNavigation();
        _restoreIndependentPage = false;
        _pageNumber = target.Value;
        if (_query is { } selection)
            _independentPage = selection.WithPage(_pageNumber);
        if (resolvedSelection == null) UpdateContext();
        else
        {
            _query = resolvedSelection.WithPage(_pageNumber);
            _view?.SetQuery(_query, resolvedSelection.Provider);
            UpdatePanel();
        }
    }

    private void OnLocalIdentityChanged()
    {
        _profileBrowser.Clear();
        _providerMenuReturn = null;
        _view?.InvalidateMyReplay();
        _view?.CloseScoreOverview();
        _view?.InvalidateBeatLeaderRating();
        CloseAuthenticationMenu();
        if (AcceptSelection) OpenAuthenticationMenu();
        CancelProfiles();
        ClearProfileResearch();
        _profiles.SetAccount(null);
        _profileOwner = null;
        ClearProfileView();
        _profilePending = PlayerProfileRequest.Open;
        if (_view?.Visible != true && _shadowNavigation != null)
            StopShadowNavigation("identityChanged");
        else if (_view?.Visible == true && (_handoffPending || SelectedScope != LeaderboardScope.Global))
        {
            ResetShadowNavigation();
            if (_map != null) _session.SuspendSelection(_map);
            _session.NotifyIdentityChanged();
            UpdateContext();
            return;
        }
        _session.NotifyIdentityChanged();
        if (_view?.Visible == true) OnProfileTableLoad(_session.DrainAsync());
    }

    private void OnStateChanged(LeaderboardState state)
    {
        UpdateShadowAvatars();
        CheckRestoredReplayPage(state);
        RecordHandoffPrimary(state);
        if (_handoff == null && _view?.Visible == true && state.Page is { Friends: { } friends } page
            && page.Query.Equals(_query) && friends.PageNumber != page.Query.PageNumber)
            _ = ClampFriendsPageAsync(page.Query, friends.PageNumber);
        UpdatePanel();
    }

    private async Task ClampFriendsPageAsync(LeaderboardQuery previous, int page)
    {
        await Task.Yield();
        if (!AcceptSelection || _view?.Visible != true || !previous.Equals(_query)) return;
        _pageNumber = page;
        _query = _independentPage = previous.WithPage(page);
        _view.SetQuery(_query, previous.Provider);
        UpdatePanel();
    }

    private void UpdatePanel()
    {
        if (_view?.Visible == true)
            _view.UpdateControls(CurrentProvider, SelectedScope, _pageNumber, Navigation, _providerMenus.Available(CurrentProvider), _modes);
    }

    private void OpenProviderMenu(RatingProvider provider)
    {
        if (!AcceptSelection || _view?.Visible != true || provider != CurrentProvider || _columnSettings.IsShown) return;
        var captured = false;
        if (!_providerMenus.Open(provider, () =>
            {
                _providerMenuReturn = _query;
                captured = true;
            }) && captured && _soloFlow?.childFlowCoordinator == null)
            _providerMenuReturn = null;
        UpdatePanel();
    }

    private bool RestoreProviderMenuContext()
    {
        var saved = _providerMenuReturn;
        _providerMenuReturn = null;
        if (saved == null || !saved.Map.Equals(_map)) return false;
        ResetShadowNavigation();
        _runtimeProvider = saved.Provider;
        _runtimeScope = saved.Selection;
        _pageNumber = saved.PageNumber;
        _query = saved;
        _restoreIndependentPage = false;
        _journal.Record(BoardRunMode.Normal, "providerMenu", "contextRestored", saved.Provider,
            data: new { scope = saved.Selection, page = saved.PageNumber });
        return true;
    }

    internal static MapContext? ToMap(BeatmapKey key, RankingModes? modes = null)
    {
        // Reject WIP suffixes rather than truncating them into a published map identity.
        const string prefix = "custom_level_";
        if (key.levelId == null || !key.levelId.StartsWith(prefix, StringComparison.Ordinal)
            || key.levelId.Length != prefix.Length + 40 || key.beatmapCharacteristic == null) return null;
        try { return new MapContext(key.levelId.Substring(prefix.Length), key.difficulty.ToString(), key.beatmapCharacteristic.serializedName, modes); }
        catch (ArgumentException) { return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Cleanup(DisableBoard);
        if (ReferenceEquals(_authentication.Journal, _journal)) _authentication.Journal = null;
        Cleanup(() => _replayTab?.Dispose());
        Cleanup(() => _settingsMenu?.RemoveSettingsMenu(_modSettings));
        _settingsMenu = null;
        Cleanup(_localPlayer.Dispose);
        Cleanup(DestroyViews);
        Cleanup(_mapModifierObserver.Dispose);
        _map = null; _query = null;
        Cleanup(_session.ClearCache);
        _ = ReleaseTransportAsync();
    }

    private async System.Threading.Tasks.Task ReleaseTransportAsync()
    {
        try
        {
            await _profileProbeTask;
            await _profileBrowser.DrainAsync();
            await _profiles.DrainAsync();
            await _scoreAnalytics.DrainAsync();
            await _prestige.DrainAsync();
            await _session.DrainAsync();
            await _journal.EndSessionAsync();
        }
        catch (Exception ex) { _logger.Warn("BoardX shutdown: " + ex.GetType().Name); }
        finally { _transport.Dispose(); _client.Dispose(); }
    }
}

