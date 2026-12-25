using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.SSAuthResearch;

internal sealed class FriendsSnapshot
{
    private readonly string[] _members;
    internal string Csv => string.Join(",", _members);
    internal int Count => _members.Length;

    internal FriendsSnapshot(string owner, string[] current, string[] original)
    {
        _members = original.Where(id => id != "0").ToArray();
        if (current.Length > 512 || original.Length > 512 || !JsonData.IsId(owner)
            || current.Any(id => !JsonData.IsId(id) || id == owner)
            || _members.Any(id => !JsonData.IsId(id) || id == owner)
            || current.Length != _members.Length || current.Distinct(StringComparer.Ordinal).Count() != current.Length
            || _members.Distinct(StringComparer.Ordinal).Count() != _members.Length
            || !current.OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(_members.OrderBy(id => id, StringComparer.Ordinal)))
            throw new StopTrial("friends-provider-mismatch");
    }

    internal bool SameSet(FriendsSnapshot other) => _members.Length == other.Count
        && _members.OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(other._members.OrderBy(id => id, StringComparer.Ordinal));
}

internal sealed class Trial(ResearchHttp http, Func<string?> currentOwner, Func<string, CancellationToken, Task<FriendsSnapshot>> readFriends,
    Func<Task<string>> requestProof, TimeSpan settle)
{
    private string? _owner;
    private PersonalReference? _reference;
    private FriendsSnapshot? _baselineFriends;
    private bool _attempted;
    internal ControlMap? Map { get; private set; }
    internal bool ProofAvailable { get; private set; }
    internal int ProofCalls { get; private set; }
    internal bool ExchangeAccepted { get; private set; }
    internal int? PublicGlobalRank { get; private set; }
    internal int? ViewerRank { get; private set; }
    internal int? FriendsCount { get; private set; }
    internal bool? FriendsStableAfter { get; private set; }
    internal bool OwnerCurrent => _owner == null || _owner == currentOwner();

    internal async Task PrepareAsync(CancellationToken token)
    {
        if (_owner != null) throw new StopTrial("already-prepared");
        _owner = currentOwner();
        EnsureOwner(token);
        var listing = await http.ListAsync(_owner!, token);
        EnsureOwner(token);
        var map = ControlMap.Select(listing, _owner!);
        var personal = await http.PersonalAsync(_owner!, map, token);
        EnsureOwner(token);
        _reference = new PersonalReference(personal, _owner!);
        PublicGlobalRank = _reference.GlobalRank;
        Map = map;
    }

    internal async Task ValidateAsync(bool originalTablesConfirmed, string displayName, CancellationToken token)
    {
        if (!originalTablesConfirmed || _attempted || Map == null || _reference == null)
            throw new StopTrial("trial-not-armed");
        _attempted = true;
        EnsureOwner(token);
        var before = await readFriends(_owner!, token);
        await Task.Delay(settle, token);
        EnsureOwner(token);
        var settled = await readFriends(_owner!, token);
        if (!before.SameSet(settled)) throw new StopTrial("friends-changed-before-proof");
        EnsureOwner(token);
        ProofCalls++;
        var proof = await WaitOwnAsync(requestProof(), token);
        EnsureOwner(token);
        ProofAvailable = !string.IsNullOrWhiteSpace(proof);
        if (!ProofAvailable) throw new StopTrial("proof-unavailable");
        var prePost = await readFriends(_owner!, token);
        if (!settled.SameSet(prePost)) throw new StopTrial("friends-changed-before-post");
        EnsureOwner(token);
        FriendsCount = prePost.Count;
        _baselineFriends = prePost;
        var session = await http.AuthenticateAsync(_owner!, displayName, proof, prePost.Csv, token);
        proof = "";
        EnsureOwner(token);
        ExchangeAccepted = true;
        var verified = await http.ViewerAsync(session, Map, token);
        EnsureOwner(token);
        ViewerRank = _reference.Match(verified);
    }

    internal async Task CompareAsync(CancellationToken token)
    {
        if (ViewerRank == null || _baselineFriends == null || FriendsStableAfter.HasValue)
            throw new StopTrial("comparison-not-armed");
        EnsureOwner(token);
        var current = await readFriends(_owner!, token);
        EnsureOwner(token);
        FriendsStableAfter = _baselineFriends.SameSet(current);
        if (FriendsStableAfter == false) throw new StopTrial("friends-changed-after-post");
    }

    internal void ClearPrivateState()
    {
        _owner = null;
        _reference = null;
        _baselineFriends = null;
    }

    private void EnsureOwner(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_owner == null || !JsonData.IsId(_owner) || _owner != currentOwner())
            throw new StopTrial("owner-or-menu-changed");
    }

    // Cancellation abandons only the caller's wait. The game still owns the underlying task.
    internal static async Task<T> WaitOwnAsync<T>(Task<T> pending, CancellationToken token)
    {
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => cancelled.TrySetResult(true));
        _ = pending.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (await Task.WhenAny(pending, cancelled.Task) != pending) throw new OperationCanceledException(token);
        token.ThrowIfCancellationRequested();
        return await pending;
    }
}
