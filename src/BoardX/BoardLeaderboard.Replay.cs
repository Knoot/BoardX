using System;
using System.Threading.Tasks;
using BoardX.Core;

namespace BoardX;

internal sealed partial class BoardLeaderboard
{
    private ReplayPageReturn? _replayReturn;
    private LeaderboardQuery? _restoredReplayPage;
    private ReplayOwner _replayReturnOwner;
    private BeatmapLevelsModel? _coverLevels;
    private string? _coverLevelId;

    private IPreviewMediaData? ResolveLocalCover(string levelId)
    {
        _coverLevels ??= _levels ?? _menu.TryResolve(typeof(BeatmapLevelsModel)) as BeatmapLevelsModel;
        var preview = _coverLevels?.GetBeatmapLevel(levelId)?.previewMediaData;
        return preview is FileSystemPreviewMediaData or StaticPreviewMediaData ? preview : null;
    }

    private BeatmapLevel? ProfileLevel(string hash)
    {
        _coverLevels ??= _levels ?? _menu.TryResolve(typeof(BeatmapLevelsModel)) as BeatmapLevelsModel;
        if (hash.Length != 40) return _coverLevels?.GetBeatmapLevel(hash);
        return _coverLevels?.GetBeatmapLevel("custom_level_" + hash.ToUpperInvariant())
            ?? _coverLevels?.GetBeatmapLevel("custom_level_" + hash);
    }

    private Action<bool>? CaptureReplayPage(ScoreOverview score, ReplayOwner owner)
    {
        if (!AcceptSelection || _view?.Visible != true) return null;
        var profile = owner == ReplayOwner.ProfileHistory ? _view.CaptureReplayProfile(score) : null;
        var page = profile?.Board ?? _session.State.Page?.Query;
        if (page == null || (profile != null ? !page.Map.Equals(_map) : !page.Equals(_query))
            || owner != ReplayOwner.ProfileHistory && (page.Provider != score.Provider || !page.Map.Equals(score.Map))) return null;
        var pending = _replayReturn = new ReplayPageReturn(page, profile);
        _replayReturnOwner = owner;
        _logger.Debug($"{owner} replay page saved: {page.Provider}/{page.Selection} {page.PageNumber}");
        return launched =>
        {
            if (!ReferenceEquals(pending, _replayReturn)) return;
            if (!pending.Complete(launched))
            {
                RejectReplayPage(launched ? "menuNotLeft" : "launchNotConfirmed");
                if (pending.LeftMenu && _menuActive && _view?.Visible == true) RestoreIndependentContext();
                return;
            }
            if (_menuActive) ReconcileMode();
        };
    }

    private void RejectReplayPage(string reason)
    {
        if (_replayReturn != null) _logger.Debug($"{_replayReturnOwner} replay page rejected: {reason}");
        _replayReturn = null;
        _view?.QueueProfileReturn(null);
        _restoredReplayPage = null;
    }

    private LeaderboardQuery ApplyReplayPage(LeaderboardQuery selection)
    {
        var pending = _replayReturn;
        var restore = pending?.Restore(selection);
        _replayReturn = null;
        _restoreIndependentPage = false;
        _runtimeProvider = selection.Provider;
        _runtimeScope = selection.Selection;
        _query = restore ?? selection;
        _pageNumber = _query.PageNumber;
        if (restore == null)
        {
            _logger.Debug($"{_replayReturnOwner} replay page rejected: selectionChanged");
            return _query;
        }
        if (_replayReturnOwner == ReplayOwner.ProfileHistory) _view?.QueueProfileReturn(pending);
        _independentPage = restore;
        _restoredReplayPage = restore;
        _logger.Debug($"{_replayReturnOwner} replay page restored: {restore.Provider}/{restore.Selection} {restore.PageNumber}");
        return restore;
    }

    private void CheckRestoredReplayPage(LeaderboardState state)
    {
        if (_restoredReplayPage is not { } restored || state.Page is not { } page || !restored.Equals(page.Query)) return;
        _restoredReplayPage = null;
        var target = ReplayPageReturn.ClampPage(restored.PageNumber, page.TotalPages);
        if (target != restored.PageNumber) _ = ClampRestoredReplayPageAsync(restored, target);
    }

    private async Task ClampRestoredReplayPageAsync(LeaderboardQuery restored, int target)
    {
        // Let the session finish publishing the current response before changing its query.
        await Task.Yield();
        if (!AcceptSelection || _view?.Visible != true || !restored.Equals(_query)) return;
        _logger.Debug($"{_replayReturnOwner} replay page clamped: {restored.PageNumber} -> {target}");
        _pageNumber = target;
        _query = _independentPage = restored.WithPage(target);
        _view.SetQuery(_query, restored.Provider);
        UpdatePanel();
    }
}
