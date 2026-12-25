using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BoardX.SSAuthResearch;
using Newtonsoft.Json.Linq;

namespace BoardX.SSCountryPivotResearch;

// Same Steam/Legato intersection and ordering as the previous live probe.
internal sealed class FriendsSnapshot
{
    private readonly string[] _members;
    internal int Count => _members.Length;
    internal string Csv => string.Join(",", _members);

    internal FriendsSnapshot(string owner, string[] current, string[] original)
    {
        _members = original.Where(id => id != "0").ToArray();
        if (current.Length > 512 || original.Length > 512 || !JsonData.IsId(owner)
            || current.Any(id => !JsonData.IsId(id) || id == owner) || _members.Any(id => !JsonData.IsId(id) || id == owner)
            || current.Length != _members.Length || current.Distinct(StringComparer.Ordinal).Count() != current.Length
            || _members.Distinct(StringComparer.Ordinal).Count() != _members.Length
            || !SameMembers(current)) throw new StopTrial("friends-provider-mismatch");
    }

    private bool SameMembers(string[] other) => _members.OrderBy(id => id, StringComparer.Ordinal)
        .SequenceEqual(other.OrderBy(id => id, StringComparer.Ordinal));
    internal bool SameSet(FriendsSnapshot other) => SameMembers(other._members);
}

internal sealed class PivotTrial(PivotTransport http, Func<string?> currentOwner,
    Func<string, CancellationToken, Task<FriendsSnapshot>> readFriends, Func<Task<string>> requestProof, TimeSpan settle)
{
    private string? _owner;
    private FriendsSnapshot? _friends;
    private bool _attempted;
    internal int ProofCalls { get; private set; }
    internal bool ProofAvailable { get; private set; }
    internal bool ExchangeAccepted { get; private set; }
    internal int? FriendsCount { get; private set; }
    internal bool? FriendsStableAfter { get; private set; }
    internal bool OwnerCurrent => _owner == null || _owner == currentOwner();
    internal Dictionary<string, object> Evidence { get; } = new();

    internal void Prepare(CancellationToken token)
    {
        if (_owner != null || _attempted) throw new StopTrial("already-prepared");
        _owner = currentOwner();
        EnsureOwner(token);
    }

    internal async Task ValidateAsync(bool tableConfirmed, string name, CancellationToken token)
    {
        if (!tableConfirmed || _attempted || _owner == null) throw new StopTrial("trial-not-armed");
        _attempted = true;
        try
        {
            EnsureOwner(token);
            var initial = await readFriends(_owner, token);
            await Task.Delay(settle, token);
            EnsureOwner(token);
            var stable = await readFriends(_owner!, token);
            if (!initial.SameSet(stable)) throw new StopTrial("friends-changed-before-proof");
            EnsureOwner(token);
            ProofCalls++;
            var proof = await WaitOwnAsync(requestProof(), token);
            EnsureOwner(token);
            ProofAvailable = !string.IsNullOrWhiteSpace(proof);
            if (!ProofAvailable) throw new StopTrial("proof-unavailable");
            var beforePost = await readFriends(_owner!, token);
            if (!stable.SameSet(beforePost)) throw new StopTrial("friends-changed-before-post");
            EnsureOwner(token);
            _friends = beforePost;
            FriendsCount = beforePost.Count;
            await http.AuthenticateAsync(_owner!, name, proof, beforePost, token);
            proof = "";
            ExchangeAccepted = true;

            var ordinary = PivotEvidence.Reference(await ReadAsync(Query.Q1, token), _owner!, Evidence);
            var nine = PivotEvidence.Compare(ordinary, await ReadAsync(Query.Q2, token), 9);
            Evidence["Q2"] = nine;
            var eighteen = PivotEvidence.Compare(ordinary, await ReadAsync(Query.Q3, token), 18);
            Evidence["Q3"] = eighteen;
            Evidence["interpretation"] = PivotEvidence.Classify(nine, eighteen, ordinary.OwnerIndex + 1);
        }
        finally { http.Close(); }
    }

    private async Task<JObject> ReadAsync(Query query, CancellationToken token)
    {
        EnsureOwner(token);
        var response = await http.ScoresAsync(query, token);
        EnsureOwner(token);
        // Retain safe metadata even when parsing the rest of this response stops the matrix.
        if (response["metadata"] is JObject metadata) Evidence[query.ToString()] = new { metadata = new Metadata(metadata) };
        return response;
    }

    internal async Task CompareAsync(CancellationToken token)
    {
        if (_friends == null || !Evidence.ContainsKey("interpretation") || FriendsStableAfter.HasValue)
            throw new StopTrial("comparison-not-armed");
        EnsureOwner(token);
        var current = await readFriends(_owner!, token);
        EnsureOwner(token);
        FriendsStableAfter = _friends.SameSet(current);
        if (FriendsStableAfter == false) throw new StopTrial("friends-changed-after-post");
    }

    internal void ClearPrivateState() { _owner = null; _friends = null; }

    private void EnsureOwner(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_owner == null || !JsonData.IsId(_owner) || _owner != currentOwner()) throw new StopTrial("owner-or-menu-changed");
    }

    // This cancellation only stops waiting in the probe. Steam owns the proof task.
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
