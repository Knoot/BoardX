using System;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;

namespace BoardX;

internal sealed partial class BoardLeaderboard
{
    // TEMPORARY RESEARCH ONLY
    // PROFILE-RES-05
    // Remove after profile update latency measurements are completed.
    // Not part of the production profile refresh policy.
    private (string Owner, PlayerProfileSnapshot?[] Data)? _profileBaseline;
    private DateTimeOffset? _profileOrigin;
    private CancellationTokenSource? _profileProbeCancellation;
    private CancellationTokenSource? _profileSampleCancellation;
    private Task _profileProbeTask = Task.CompletedTask;

    private void CaptureProfileBaseline(bool replay)
    {
        _profileReplayExit = replay;
        CancelProfileResearch();
        _profileOrigin = null;
        _profileBaseline = !_activeSettings.ProfileLatencyResearch || replay || _profileOwner is not { } owner ? null :
            (owner, new[] { _profiles.Peek(RatingProvider.BeatLeader, owner),
                _profiles.Peek(RatingProvider.ScoreSaber, owner), _profiles.Peek(RatingProvider.AccSaberReloaded, owner) });
    }

    private void RecordProfileResearchOrigin()
    {
        if (_profileBaseline != null && _activeSettings.ProfileLatencyResearch) _profileOrigin = DateTimeOffset.UtcNow;
    }

    private void CancelProfileResearch() => _profileProbeCancellation?.Cancel();
    private void InterruptProfileSample() => _profileSampleCancellation?.Cancel();

    private void ClearProfileResearch()
    {
        CancelProfileResearch();
        _profileBaseline = null;
        _profileOrigin = null;
    }

    private void StartProfileProbe(string id)
    {
        if (!_activeSettings.ProfileLatencyResearch || !CanLoadProfile || !_profileProbeTask.IsCompleted
            || _profileBaseline is not { } baseline || _profileOrigin is not { } origin) return;
        _profileBaseline = null;
        _profileOrigin = null;
        if (baseline.Owner != id || DateTimeOffset.UtcNow > origin.AddSeconds(120)) return;
        var work = _profileProbeCancellation = new CancellationTokenSource();
        _profileProbeTask = RunProfileProbeAsync(work, baseline.Data, id, origin);
    }

    private async Task RunProfileProbeAsync(CancellationTokenSource work, PlayerProfileSnapshot?[] baseline, string id,
        DateTimeOffset origin)
    {
        try
        {
            var probe = new ProfileUpdateLatencyProbe(_profiles, _journal);
            await probe.RunAsync(id, origin, baseline, () => CanLoadProfile && _profileOwner == id
                && _activeSettings.ProfileLatencyResearch && _profileTable?.IsCompleted != false && _scopeResolution == null,
                work.Token, measurement => _profileSampleCancellation = measurement);
        }
        catch (Exception error) { _logger.Warn("BoardX profile research: " + error.GetType().Name); }
        finally
        {
            if (ReferenceEquals(_profileProbeCancellation, work)) _profileProbeCancellation = null;
            work.Dispose();
        }
    }
}
