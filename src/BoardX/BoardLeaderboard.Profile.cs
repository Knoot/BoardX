using System;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;

namespace BoardX;

internal sealed partial class BoardLeaderboard
{
    private readonly PlayerProfileService _profiles;
    private readonly BeatLeaderProfileBrowser _profileBrowser;
    private readonly PrestigeService _prestige;
    private CancellationTokenSource? _profileWork;
    private PlayerProfileRequest? _profilePending = PlayerProfileRequest.Open;
    private string? _profileOwner;
    private bool _profileReplayExit;
    private Task? _profileTable;
    private StandardLevelScenesTransitionSetupDataSO? _profileGameplaySetup;
    private bool CanLoadProfile => AcceptSelection && _view?.Visible == true;

    private void WatchProfileGameplay(StandardLevelScenesTransitionSetupDataSO? setup)
    {
        UnwatchProfileGameplay();
        if (!_registered || setup == null || _profileReplayExit || setup.practiceSettings != null || setup.gameMode != "Solo"
            || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "GameCore" || IsBeatLeaderReplay()) return;
        _profileGameplaySetup = setup;
        setup.didFinishEvent += ProfileGameplayFinished;
    }

    private static bool IsBeatLeaderReplay()
    {
        try
        {
            var launcher = IPA.Loader.PluginManager.GetPluginFromId("BeatLeader")?.Assembly
                ?.GetType("BeatLeader.Replayer.ReplayerLauncher");
            return launcher?.GetProperty("IsStartedAsReplay", System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.Static)?.GetValue(null) is true;
        }
        catch (Exception error) when (error is System.Reflection.TargetInvocationException or TypeLoadException
            or System.IO.FileNotFoundException or System.Reflection.AmbiguousMatchException) { return false; }
    }

    private void UnwatchProfileGameplay()
    {
        if (_profileGameplaySetup != null) _profileGameplaySetup.didFinishEvent -= ProfileGameplayFinished;
        _profileGameplaySetup = null;
    }

    private void ProfileGameplayFinished(StandardLevelScenesTransitionSetupDataSO setup, LevelCompletionResults result)
    {
        if (_profileGameplaySetup != setup || result.levelEndStateType != LevelCompletionResults.LevelEndStateType.Cleared) return;
        _profiles.MarkAfterPlay(_profileOwner);
        RecordProfileResearchOrigin();
    }

    private void OnProfileTableLoad(Task table)
    {
        if (ReferenceEquals(_profileTable, table) && _profileWork != null) return;
        if (!table.IsCompleted) InterruptProfileSample();
        CancelProfiles();
        if (!CanLoadProfile) return;
        _profileTable = table;
        var request = _profileWork = new CancellationTokenSource();
        _ = LoadProfileAsync(table, request);
    }

    private void CancelProfiles()
    {
        var work = _profileWork;
        _profileWork = null;
        _profileTable = null;
        work?.Cancel();
    }

    private void ClearProfileView()
    {
        _view?.VerifyProfileOwner(null);
        for (var i = 0; i < 3; i++) _view?.SetProfile((RatingProvider)i, null);
    }

    private async Task LoadProfileAsync(Task table, CancellationTokenSource work)
    {
        try
        {
            var token = work.Token;
            var revision = _profiles.AccountRevision;
            var player = await _localPlayer.GetAsync(token);
            token.ThrowIfCancellationRequested();
            if (!CanLoadProfile) return;
            var id = player?.ProfileId;
            if (!_profiles.TrySetAccount(id, revision)) return;
            if (_profileOwner != id)
            {
                _profileBrowser.Clear();
                ClearProfileResearch();
                _profileOwner = id;
                ClearProfileView();
                _profilePending ??= PlayerProfileRequest.Open;
                if (_query is { PlayerId: not null } previous && previous.PlayerId != id)
                {
                    _view?.QueueProfileReturn(null);
                    ResetShadowNavigation();
                    _session.SuspendSelection(previous.Map);
                    _session.InvalidateCountry(previous);
                    _independentPage = null;
                    _restoreIndependentPage = false;
                    _pageNumber = 1;
                    _query = new LeaderboardQuery(previous.Provider, previous.Map, 1, previous.Selection);
                    ResolveNormal();
                    return;
                }
            }
            _view?.VerifyProfileOwner(id);
            if (id == null)
            {
                _view?.QueueProfileReturn(null);
                return;
            }
            var pending = _profilePending;
            var reason = pending ?? PlayerProfileRequest.Open;
            for (var i = 0; i < 3; i++)
            {
                var provider = (RatingProvider)i;
                _view?.SetProfile(provider, _profiles.Peek(provider, id)
                    ?? (pending.HasValue ? new PlayerProfileSnapshot(provider, id, PlayerProfileState.Loading, DateTimeOffset.MinValue) : null));
            }
            await table;
            token.ThrowIfCancellationRequested();
            if (!CanLoadProfile) return;

            _view?.RestoreReplayProfile(id);
            if (pending.HasValue) await Task.WhenAll(Fetch(RatingProvider.BeatLeader),
                Fetch(RatingProvider.ScoreSaber), Fetch(RatingProvider.AccSaberReloaded));
            token.ThrowIfCancellationRequested();
            if (_profilePending == pending) _profilePending = null;
            if (_query is { Selection: LeaderboardScope.Country } query && (query.PlayerId == id || query.PlayerId == null)
                && _profiles.GetCountry(query.Provider, id) != query.Country)
            {
                var country = _profiles.GetCountry(query.Provider, id);
                ResetShadowNavigation();
                _session.SuspendSelection(query.Map);
                _session.InvalidateCountry(query);
                _query = new LeaderboardQuery(query.Provider, query.Map, 1, query.Selection, country, country == null ? null : id);
                _pageNumber = 1;
                _independentPage = null;
                _restoreIndependentPage = false;
                _view?.SetQuery(_query, query.Provider);
                UpdatePanel();
                return;
            }
            StartProfileProbe(id);

            async Task Fetch(RatingProvider provider)
            {
                var value = await _profiles.GetAsync(provider, id, reason, token);
                token.ThrowIfCancellationRequested();
                if (!CanLoadProfile || _profileOwner != id) return;
                _view?.SetProfile(provider, value);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _logger.Warn("BoardX profile: " + error.GetType().Name); }
        finally
        {
            if (ReferenceEquals(_profileWork, work)) _profileWork = null;
            work.Dispose();
        }
    }
}
