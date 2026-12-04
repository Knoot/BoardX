using System;
using System.Net.Http;
using BoardX.Core;
using BoardX.UI;
using BeatSaberMarkupLanguage;
using HMUI;
using IPA.Loader;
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
    private readonly IPA.Logging.Logger _logger;
    private readonly HttpClient _client = new HttpClient();
    private readonly LeaderboardHttpTransport _transport;
    private readonly LeaderboardSession _session;
    private readonly LocalPlayerSource _localPlayer;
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
    public BoardLeaderboard(CustomLeaderboardManager manager, BoardConfig settings, IPA.Logging.Logger logger,
        [InjectOptional] IPlatformUserModel? platformUser = null)
    {
        _manager = manager; _settings = settings; _logger = logger;
        _transport = new LeaderboardHttpTransport(_client);
        var ssStatus = new ScoreSaberRankingStatus(_transport);
        _localPlayer = new LocalPlayerSource(platformUser);
        var secondary = new RestSecondaryProvider(_transport, ssStatus);
        _session = new LeaderboardSession(new PrimaryLeaderboardProvider(_transport, ssStatus),
            enricher: new SecondaryEnricher(secondary, diagnostic: (query, cell) =>
                _logger.Debug($"BoardX secondary {query.Provider}/{query.Context}/{query.Scope} {query.Map.Hash}/{query.Map.Difficulty}/{query.Map.Mode}: {cell.Status}, cache={cell.FromCache}")),
            personal: new PersonalScoreLoader(_localPlayer, new PersonalScoreProvider(secondary)));
        _localPlayer.Changed += _session.NotifyIdentityChanged;
    }

    public void Initialize()
    {
        _view = BeatSaberUI.CreateViewController<BoardView>();
        _panel = BeatSaberUI.CreateViewController<BoardPanel>();
        _view.Attach(_session, _logger);
        _panel.Refresh = () => _view?.Reload();
        _panel.SelectPrimary = SelectPrimary;
        _panel.MovePage = MovePage;
        _panel.GoToFirstPage = GoToFirstPage;
        _panel.GoToLastPage = GoToLastPage;
        _session.Changed += OnStateChanged;
        UpdateContext();
        _manager.Register(this);
    }

    public override bool ShowForLevel(BeatmapKey? selectedLevel) => true;

    public void OnLeaderboardSet(BeatmapKey beatmapKey)
    {
        if (_disposed) return;
        var map = ToMap(beatmapKey);
        if (Equals(_map, map)) return;
        _pageNumber = 1;
        _logger.Debug("BoardX selection: " + (map == null ? "unsupported" : map.Hash + "/" + map.Difficulty + "/" + map.Mode));
        _map = map;
        UpdateContext();
    }

    private void UpdateContext()
    {
        var primary = _settings.EffectivePrimary(PluginManager.GetPluginFromId("BeatLeader") != null,
            PluginManager.GetPluginFromId("ScoreSaber") != null);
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

    private void MovePage(int delta)
    {
        if (_disposed || _query == null) return;
        var page = _session.State.Page;
        if (delta > 0 && (page == null || !page.Query.Equals(_query) || _pageNumber >= page.TotalPages)) return;
        if (delta < 0 && _pageNumber == 1) return;
        _pageNumber += delta > 0 ? 1 : -1;
        UpdateContext();
    }

    private void GoToFirstPage()
    {
        if (_disposed || _query == null || _pageNumber <= 1) return;
        _pageNumber = 1;
        UpdateContext();
    }

    private void GoToLastPage()
    {
        if (_disposed || _query == null) return;
        var page = _session.State.Page;
        if (page == null || !page.Query.Equals(_query) || page.TotalPages == 0 || _pageNumber == page.TotalPages) return;
        _pageNumber = page.TotalPages;
        UpdateContext();
    }

    private void OnStateChanged(LeaderboardState state) => UpdatePanel();

    private void UpdatePanel()
    {
        var page = _session.State.Page;
        var ready = _query != null && page != null && page.Query.Equals(_query);
        _panel?.SetState(_settings.PrimaryLeaderboard, _query?.ProviderName ?? "", _pageNumber,
            ready ? page!.TotalPages : (int?)null, _query != null && _pageNumber > 1,
            ready && _pageNumber < page!.TotalPages);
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

