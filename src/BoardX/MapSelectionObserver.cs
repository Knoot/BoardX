using System;
using SiraUtil.Affinity;

namespace BoardX;

// Read-only vanilla notification: original leaderboard clients may bypass PlatformLeaderboard.SetData.
internal sealed class MapSelectionObserver : IAffinity
{
    private readonly BoardLeaderboard _board;
    private readonly IPA.Logging.Logger _logger;
    private bool _loggedFailure;
    public MapSelectionObserver(BoardLeaderboard board, IPA.Logging.Logger logger) { _board = board; _logger = logger; }

    [AffinityPostfix]
    [AffinityPatch(typeof(StandardLevelDetailView), "OnEnable")]
    private void AfterEnable(StandardLevelDetailView __instance) => AfterRefresh(__instance);

    [AffinityPostfix]
    [AffinityPatch(typeof(StandardLevelDetailView), nameof(StandardLevelDetailView.RefreshContent))]
    private void AfterRefresh(StandardLevelDetailView __instance)
    {
        if (!_board.AcceptSelection || !__instance.isActiveAndEnabled) return;
        try { _board.ObserveSelection(__instance); }
        catch (Exception error)
        {
            if (_loggedFailure) return;
            _loggedFailure = true;
            _logger.Warn("BoardX selection observer failed: " + error.GetType().Name);
        }
    }

    [AffinityPostfix]
    [AffinityPatch(typeof(StandardLevelDetailView), "OnDisable")]
    private void AfterDisable(StandardLevelDetailView __instance)
    {
        if (_board.AcceptSelection) _board.EndSelection(__instance);
    }
}
