using System;
using System.IO;
using System.Net.Http;
using BoardX.Core;
using BoardX.UI;
using BeatSaberMarkupLanguage;
using HMUI;
using LeaderboardCore.Interfaces;
using LeaderboardCore.Managers;
using LeaderboardCore.Models;
using UnityEngine;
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
    private readonly PersonalScoreProvider _personalScores;
    private BoardView? _view;
    private BoardPanel? _panel;
    private bool _disposed;
    private MapContext? _map;
    private LeaderboardQuery? _query;
    private int _pageNumber = 1;
    protected override ViewController panelViewController => _panel!;
    protected override ViewController leaderboardViewController => _view!;
    protected override string leaderboardId => "";

    [Inject]
    public BoardLeaderboard(CustomLeaderboardManager manager, BoardConfig settings, IPA.Logging.Logger logger, DiContainer menu,
        [InjectOptional] IPlatformUserModel? platformUser = null, [InjectOptional] SoloFreePlayFlowCoordinator? soloFlow = null,
        [InjectOptional] BeatmapLevelsModel? levels = null)
    {
        _manager = manager; _settings = settings; _logger = logger;
        _columnSettings = new ColumnSettings(settings, columns => _view?.SetPointsColumns(columns),
            visible => _view?.SetScoreVisible(visible));
        _menu = menu;
        _soloFlow = soloFlow;
        _levels = levels;
        _transport = new LeaderboardHttpTransport(_client, message => _logger.Debug("BoardX " + message));
        var metadata = new RestRatingMetadataProvider(_transport);
        var cache = new RatingMetadataCache(metadata.LoadAsync,
            Path.Combine(IPA.Utilities.UnityGame.UserDataPath, "BoardX", "rating-metadata.json"));
        _localPlayer = new LocalPlayerSource(platformUser);
        var secondary = new RestSecondaryProvider(_transport, checkScoreSaberMetadata: false);
        _personalScores = new PersonalScoreProvider(secondary);
        _session = new LeaderboardSession(new PrimaryLeaderboardProvider(_transport, loadMetadata: false),
            enricher: new SecondaryEnricher(secondary, diagnostic: (query, cell) =>
                _logger.Debug($"BoardX secondary {query.Provider}/{query.Context}/{query.Scope} {query.Map.Hash}/{query.Map.Difficulty}/{query.Map.Mode}: {cell.Status}, cache={cell.FromCache}"),
                recordTotal: cache.RecordGlobalTotal),
            personal: new PersonalScoreLoader(_localPlayer, _personalScores), pointsColumns: _columnSettings.Selection, metadata: cache);
        _localPlayer.Changed += _session.NotifyIdentityChanged;
    }

    public void Initialize()
    {
        _view = BeatSaberUI.CreateViewController<BoardView>();
        _panel = BeatSaberUI.CreateViewController<BoardPanel>();
        _view.Attach(_session, _logger);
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
        _session.Changed += OnStateChanged;
        UpdateContext();
        _manager.Register(this);
    }

    public override bool ShowForLevel(BeatmapKey? selectedLevel) => true;

    public void OnLeaderboardSet(BeatmapKey beatmapKey)
    {
        if (_disposed) return;
        var map = ToMap(beatmapKey);
        if (_view != null) _view.ReplayMapKey = map == null ? null : beatmapKey;
        if (Equals(_map, map)) return;
        _pageNumber = 1;
        _logger.Debug("BoardX selection: " + (map == null ? "unsupported" : map.Hash + "/" + map.Difficulty + "/" + map.Mode));
        _map = map;
        UpdateContext();
    }

    private void UpdateContext()
    {
        var primary = _settings.EffectivePrimary(_compatibility.BeatLeaderActive, _compatibility.ScoreSaberActive);
        var provider = primary == "BL" ? RatingProvider.BeatLeader : RatingProvider.ScoreSaber;
        _query = _map == null ? null : new LeaderboardQuery(provider, _map, _pageNumber);
        _view?.SetQuery(_query, provider);
        UpdatePanel();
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
        _disposed = true;
        _columnSettings.Hide();
        _localPlayer.Changed -= _session.NotifyIdentityChanged;
        _localPlayer.Dispose();
        _session.Hide();
        _session.Changed -= OnStateChanged;
        _manager.Unregister(this);
        _view?.Detach();
        if (_view != null) UnityEngine.Object.Destroy(_view.gameObject);
        if (_panel != null) UnityEngine.Object.Destroy(_panel.gameObject);
        _view = null; _panel = null; _map = null; _query = null;
        _session.ClearCache();
        _ = ReleaseTransportAsync();
    }

    private async System.Threading.Tasks.Task ReleaseTransportAsync()
    {
        try { await _session.DrainAsync(); }
        catch (Exception ex) { _logger.Warn("BoardX shutdown: " + ex.GetType().Name); }
        finally { _transport.Dispose(); _client.Dispose(); }
    }
}

