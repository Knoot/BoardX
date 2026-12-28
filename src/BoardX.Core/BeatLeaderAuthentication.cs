using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

// Mutable state is accessed on the menu thread. The owner survives menu DI recreation.
internal sealed class BeatLeaderAuthentication : IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RatingLifetime = TimeSpan.FromMinutes(2);
    private const int RatingCapacity = 128;
    private readonly Dictionary<RatingMapKey, RatingMapMetadata> _ratings = new();
    private readonly Action<string> _log;
    private readonly Action<string>? _debug;
    private readonly Func<ProviderCooldown, BeatLeaderSessionTransport> _createTransport;
    private readonly Func<DateTimeOffset> _now;
    private readonly GameProofCoordinator _proofs;
    private readonly CancellationTokenSource _shutdown = new();
    private BeatLeaderSessionTransport? _session;
    private string? _identity;
    private string? _completedProofOwner;
    private Task? _attempt;
    private Task<string?>? _proof;
    private DateTimeOffset? _lastAttempt;
    private bool _rejected;
    private bool _disposed;
    private int _generation;
    private int _proofRequests;
    private int _signIns;
    private int _recoveries;

    internal BeatLeaderAuthentication(Action<string> log, Func<ProviderCooldown, BeatLeaderSessionTransport>? createTransport = null,
        Func<DateTimeOffset>? now = null, Action<string>? debug = null, GameProofCoordinator? proofs = null)
    {
        _log = log;
        _createTransport = createTransport ?? (cooldown => new(cooldown));
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _debug = debug;
        _proofs = proofs ?? new();
    }

    internal ProviderCooldown Cooldown { get; } = new();
    internal DiagnosticJournal? Journal { get; set; }
    internal event Action? Changed;

    internal void SetIdentity(string? identity)
    {
        if (_disposed || string.Equals(identity, _identity, StringComparison.Ordinal)) return;
        _identity = identity;
        _completedProofOwner = null;
        _rejected = false;
        _lastAttempt = null;
        Invalidate("identityChanged");
    }

    internal bool CanAttempt(bool allowRecovery) => !_disposed && !_rejected && _session == null
        && (_lastAttempt is not { } last || allowRecovery && _now() - last >= RetryInterval);

    // Steam readiness is independent of whether the BL HTTP exchange succeeded.
    internal bool HasCompletedPlatformProof(string owner) =>
        !_disposed && _completedProofOwner == owner && _identity == owner && _proof is not { IsCompleted: false };

    internal Task EnsureAsync(string identity, Func<Task<string?>> requestProof, bool allowRecovery, CancellationToken token,
        Func<CancellationToken, Task<bool>>? verifyCurrentIdentity = null)
    {
        if (_disposed || token.IsCancellationRequested || identity != _identity)
            return Task.CompletedTask;
        if (_attempt is { IsCompleted: false }) return _attempt;
        if (_proof is { IsCompleted: false }) return Task.CompletedTask;
        if (!CanAttempt(allowRecovery)) return Task.CompletedTask;
        return _attempt = AuthenticateAsync(identity, _generation, requestProof, token, verifyCurrentIdentity);
    }

    private async Task AuthenticateAsync(string identity, int generation, Func<Task<string?>> requestProof, CancellationToken token,
        Func<CancellationToken, Task<bool>>? verifyCurrentIdentity)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _shutdown.Token);
        BeatLeaderSessionTransport? candidate = null;
        try
        {
            Cooldown.ThrowIfCooling(RatingProvider.BeatLeader);
            stop.Token.ThrowIfCancellationRequested();
            if (_lastAttempt.HasValue)
            {
                _recoveries++;
                Journal?.Record(Journal.OperationMode, "auth", "retry", RatingProvider.BeatLeader);
            }
            _lastAttempt = _now();
            _completedProofOwner = null;
            string? proof;
            using (var proofLimit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                proofLimit.CancelAfter(TimeSpan.FromSeconds(22));
                var pendingProof = _proof = _proofs.RequestAsync(() =>
                {
                    if (generation != _generation) return Task.FromResult<string?>(null);
                    _proofRequests++;
                    Report("proof");
                    return requestProof();
                }, proofLimit.Token);
                try { proof = await GameProofCoordinator.WaitForProofAsync(pendingProof, proofLimit.Token); }
                finally { _ = ClearProofAsync(pendingProof); }
            }
            if (string.IsNullOrEmpty(proof) || generation != _generation) return;
            if (verifyCurrentIdentity != null && !await verifyCurrentIdentity(stop.Token)) return;
            stop.Token.ThrowIfCancellationRequested();
            if (generation != _generation) return;
            _completedProofOwner = string.IsNullOrWhiteSpace(proof) ? null : identity;
            candidate = _createTransport(Cooldown);
            candidate.Journal = () => Journal;
            var accepted = await candidate.SignInAsync(proof!, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (generation != _generation) return;
            if (!accepted)
            {
                _rejected = true;
                Report("rejected");
                return;
            }
            if (!candidate.HasCookies)
            {
                Report("noSessionCookie");
                return;
            }
            var result = await candidate.ReadIdentityAsync(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (generation != _generation) return;
            var matchesIdentity = result.Code == 200 && BeatLeaderSessionTransport.MatchesIdentity(result.Body, identity);
            if (!matchesIdentity || !candidate.HasCookies)
            {
                if (result.Code == 200 && !matchesIdentity) _completedProofOwner = null;
                _rejected = result.Code is 200 or 401 or 403;
                Report(result.Code == 200 ? "identityMismatch" : "identityHttp" + result.Code);
                return;
            }
            if (verifyCurrentIdentity != null && !await verifyCurrentIdentity(stop.Token)) return;
            stop.Token.ThrowIfCancellationRequested();
            if (generation != _generation) return;
            _signIns += candidate.SignInRequests;
            _session = candidate;
            candidate = null;
            _generation++;
            Report("identityVerified");
            Changed?.Invoke();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { Report("cancelled"); }
        catch (Exception error)
        {
            Report(error is ProviderException { StatusCode: { } status }
                ? "http" + status : error.GetType().Name);
        }
        finally
        {
            if (candidate != null)
            {
                _signIns += candidate.SignInRequests;
                candidate.Dispose();
                Report("attemptFinished");
            }
        }
    }

    private async Task ClearProofAsync(Task<string?> proof)
    {
        // Retain the slot while the game owns the operation, even after BoardX stops waiting.
        try { await proof; }
        catch { }
        finally { if (ReferenceEquals(_proof, proof)) _proof = null; }
    }

    internal bool Ready => _session != null;

    internal async Task<RatingMapMetadata?> ReadRatingsAsync(RatingMapKey key, bool refresh, CancellationToken token)
    {
        var session = _session;
        if (session == null) return null;
        token.ThrowIfCancellationRequested();
        if (!session.HasCookies)
        {
            Invalidate("sessionExpired");
            return null;
        }
        if (!refresh && _ratings.TryGetValue(key, out var cached) && _now() - cached.ConfirmedAt < RatingLifetime)
        {
            var mode = Journal?.OperationMode ?? BoardRunMode.Off;
            if (mode != BoardRunMode.Off) Journal?.Record(mode, "cache", "authenticatedMetadata:hit", key.Provider,
                value: _ratings.Count, data: new { ageMs = (_now() - cached.ConfirmedAt).TotalMilliseconds });
            return cached;
        }
        Journal?.Record(Journal.OperationMode, "cache", refresh ? "authenticatedMetadata:refresh" : "authenticatedMetadata:miss", key.Provider);
        _ratings.Remove(key);
        try
        {
            var result = await session.ReadRatingsAsync(key, token);
            if (token.IsCancellationRequested || !ReferenceEquals(session, _session)) return null;
            _debug?.Invoke($"BoardX BL metadata authenticated HTTP {result.Code} generation={_generation}");
            if (result.Code is 401 or 403)
            {
                var identity = await session.ReadIdentityAsync(token);
                if (!token.IsCancellationRequested && ReferenceEquals(session, _session)
                    && (identity.Code is 204 or 401 || identity.Code == 200
                        && !BeatLeaderSessionTransport.MatchesIdentity(identity.Body, _identity!)))
                    Invalidate("sessionExpired");
                return null;
            }
            if (!session.HasCookies)
            {
                Invalidate("sessionExpired");
                return null;
            }
            // The hash route exposes calculated non-ranked ratings publicly. Keep the
            // per-chart request as the entitlement check, then publish only native data.
            if (result.Code != 200 || RestRatingMetadataProvider.Parse(key, result.Body) is not
                { Difficulty: > 0, BeatLeader: { Status: not 3 } } access) return null;
            var native = await session.ReadNativeRatingsAsync(key, token);
            if (token.IsCancellationRequested || !ReferenceEquals(session, _session) || !session.HasCookies
                || native.Code != 200 || RestRatingMetadataProvider.ParseBeatLeaderNative(key, native.Body, access) is not { } metadata)
                return null;
            metadata = metadata with { Authenticated = true, ConfirmedAt = _now() };
            if (_debug != null && metadata.BeatLeader is { } ratings)
                _debug($"BoardX BL metadata status={ratings.Status} stars={ratings.Normal.Stars.HasValue} " +
                    $"tech={ratings.Normal.Tech.HasValue} acc={ratings.Normal.Acc.HasValue} pass={ratings.Normal.Pass.HasValue} " +
                    $"ss={ratings.SlowerSong?.Stars.HasValue == true} fs={ratings.FasterSong?.Stars.HasValue == true} " +
                    $"sf={ratings.SuperFastSong?.Stars.HasValue == true}");
            if (_ratings.Count >= RatingCapacity) _ratings.Remove(_ratings.Values.OrderBy(value => value.ConfirmedAt).First().Key);
            _ratings[key] = metadata;
            return metadata;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException
            or ProviderException or JsonException or ArgumentException or FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    internal async Task<string?> MiniRankingsAsync(PlayerProfileSnapshot player, RankingModes modes, CancellationToken token)
    {
        if (_identity != player.PlayerId || _session is not { HasCookies: true } session) return null;
        var result = await session.ReadMiniAsync(player, modes, token);
        if (!IsCurrent(session, player.PlayerId, token)) return null;
        if (result.Code == 401) Invalidate("sessionExpired");
        if (result.Code is 401 or 403) return null;
        if (result.Code != 200) throw new ProviderException("BL rankings unavailable.", result.Code);
        return result.Body;
    }

    internal async Task<bool?> GetFollowingAsync(string owner, string target, CancellationToken token)
    {
        if (_identity != owner || _session is not { HasCookies: true } session || !IsOtherPlayer(owner, target)) return null;
        var response = await session.ReadFollowingAsync(token);
        if (!IsCurrent(session, owner, token)) return null;
        if (response.Code == 401) Invalidate("sessionExpired");
        if (response.Code != 200) return null;
        var result = ScoreJson.Read(response.Body);
        if (result["id"]?.Type != JTokenType.String || result.Value<string>("id") != owner)
        {
            Invalidate("identityChanged");
            return null;
        }
        return result["friends"] is JArray friends && friends.All(friend => friend.Type == JTokenType.String)
            ? friends.Values<string>().Contains(target, StringComparer.Ordinal) : null;
    }

    internal async Task<bool?> ChangeFollowingAsync(string owner, string target, bool follow, CancellationToken token)
    {
        if (_identity != owner || _session is not { HasCookies: true } session || !IsOtherPlayer(owner, target)) return null;
        var identity = await session.ReadIdentityAsync(token);
        if (!IsCurrent(session, owner, token)) return null;
        if (identity.Code != 200 || !BeatLeaderSessionTransport.MatchesIdentity(identity.Body, owner))
        {
            if (identity.Code is 200 or 204 or 401) Invalidate("sessionExpired");
            return null;
        }

        var code = await session.SetFollowingAsync(target, follow, token);
        if (!IsCurrent(session, owner, token)) return null;
        if (code == 401) Invalidate("sessionExpired");
        if (code is >= 200 and < 300) return follow;
        if (!follow && code == 404) return await GetFollowingAsync(owner, target, token);
        return null;
    }

    private bool IsCurrent(BeatLeaderSessionTransport session, string owner, CancellationToken token) =>
        !token.IsCancellationRequested && _identity == owner && ReferenceEquals(_session, session) && session.HasCookies;

    internal static bool IsOtherPlayer(string? owner, string target) =>
        !string.IsNullOrEmpty(target) && target != owner && target.All(character => character is >= '0' and <= '9');

    private void Invalidate(string reason)
    {
        var previous = _session;
        _session = null;
        _generation++;
        _ratings.Clear();
        previous?.Dispose();
        if (previous == null) return;
        Report(reason);
        Changed?.Invoke();
    }

    private void Report(string stage) =>
        _log($"BoardX BL auth {stage} generation={_generation} proof={_proofRequests} signin={_signIns} recovery={_recoveries}");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
        _shutdown.Dispose();
        Invalidate("disposed");
        _identity = null;
        _completedProofOwner = null;
    }
}
