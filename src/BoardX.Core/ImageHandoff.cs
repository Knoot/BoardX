using System;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

// A queued callback can be cancelled. Once claimed, the uploader owns the page until ACK.
internal sealed class ImageHandoff
{
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _claimed;

    internal void Wait(CancellationToken token)
    {
        using var registration = token.Register(CancelPending);
        _completion.Task.GetAwaiter().GetResult();
    }

    private void CancelPending()
    {
        if (Interlocked.CompareExchange(ref _claimed, 1, 0) == 0) _completion.TrySetCanceled();
    }

    internal void Dispatch(CancellationToken token, Action action)
    {
        if (Interlocked.CompareExchange(ref _claimed, 1, 0) != 0) return;
        try
        {
            token.ThrowIfCancellationRequested();
            action();
            _completion.SetResult(true);
        }
        catch (OperationCanceledException) { _completion.SetCanceled(); }
        catch (Exception error) { _completion.SetException(error); }
    }
}
