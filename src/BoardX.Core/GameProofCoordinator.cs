using System;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

// The caller supplies the game thread. Releasing the slot depends on the game's
// task, even when a menu or a caller has stopped waiting for its result.
internal sealed class GameProofCoordinator
{
    private readonly SemaphoreSlim _slot = new(1, 1);

    internal async Task<string?> RequestAsync(Func<Task<string?>> request, CancellationToken token)
    {
        await _slot.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            return await request().ConfigureAwait(false);
        }
        finally { _slot.Release(); }
    }

    internal static async Task WaitAsync(Task pending, CancellationToken token)
    {
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => cancelled.TrySetResult(true));
        await Task.WhenAny(pending, cancelled.Task);
        token.ThrowIfCancellationRequested();
        await pending;
    }

    internal static async Task<string?> WaitForProofAsync(Task<string?> proof, CancellationToken token)
    {
        // Observe eventual game faults even if the wait is abandoned.
        _ = proof.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        await WaitAsync(proof, token);
        return await proof;
    }
}
