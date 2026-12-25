using System;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

// Only 1.40.8 uses this prerequisite. The shared coordinator still owns the
// actual proof slot, including operations whose callers have stopped waiting.
internal sealed class LegacyScoreSaberStartup(Task<string?> initialBeatLeader, Func<string, bool> platformReady,
    Func<CancellationToken, Task>? settle = null)
{
    private string? _initialOwner;

    internal bool CanRequestProof(string owner) => _initialOwner == owner && platformReady(owner);

    internal async Task<bool> WaitAsync(string owner, CancellationToken token)
    {
        await GameProofCoordinator.WaitAsync(initialBeatLeader, token);
        _initialOwner = await initialBeatLeader;
        if (!CanRequestProof(owner)) return false;
        await (settle?.Invoke(token) ?? Task.Delay(TimeSpan.FromSeconds(2), token));
        token.ThrowIfCancellationRequested();
        return CanRequestProof(owner);
    }
}
