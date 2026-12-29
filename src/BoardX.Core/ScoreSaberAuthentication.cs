using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

internal sealed class ScoreSaberScoreReference(MapContext map, int realm, string owner, string scoreId, long modifiedScore)
{
    internal bool AppliesTo(ScoreSaberReadQuery query, string identity) =>
        map.Equals(query.Map) && realm == query.Realm && owner == identity
        && ScoreSaberFriendsSnapshot.IsId(scoreId) && modifiedScore > 0;

    internal bool Matches(ScoreSaberViewerScore score) => score.Id == scoreId && score.ModifiedScore == modifiedScore;
}

// Process owner, used on the menu thread. A menu lease supplies the platform and
// cancellation only for its lifetime. Session keys are never returned to callers.
internal sealed class ScoreSaberAuthentication : IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(60);
    private readonly GameProofCoordinator _proofs;
    private readonly Action<string> _log;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _proofTimeout;
    private readonly Lazy<ScoreSaberSessionTransport> _transport;
    private readonly Dictionary<string, AttemptPolicy> _history = new(StringComparer.Ordinal);
    private CancellationTokenSource _identityLifetime = new();
    private Menu? _menu;
    private string? _identity;
    private ScoreSaberGameSession? _session;
    private string? _friendsFilter;
    private bool _identityConfirmed;
    private bool _disposed;
    private int _generation, _proofCalls, _posts, _reads, _recoveries;

    private sealed class AttemptPolicy
    {
        internal DateTimeOffset? LastAttempt;
        internal bool Rejected;
    }

    internal sealed class Menu(Func<string?> owner, Func<string, ScoreSaberFriendsSnapshot?> friends,
        Func<string, string?> name, Func<string, Task<string?>> proof, DiagnosticJournal? journal,
        LegacyScoreSaberStartup? legacyStartup)
    {
        internal readonly CancellationTokenSource Lifetime = new();
        internal readonly Func<string?> Owner = owner;
        internal readonly Func<string, ScoreSaberFriendsSnapshot?> Friends = friends;
        internal readonly Func<string, string?> Name = name;
        internal readonly Func<string, Task<string?>> Proof = proof;
        internal readonly DiagnosticJournal? Journal = journal;
        internal readonly LegacyScoreSaberStartup? LegacyStartup = legacyStartup;
        internal Task? Attempt;
        internal int AttemptGeneration;
    }

    internal ScoreSaberAuthentication(GameProofCoordinator proofs, Action<string> log,
        Func<ProviderCooldown, ScoreSaberSessionTransport>? createTransport = null, Func<DateTimeOffset>? now = null,
        TimeSpan? proofTimeout = null)
    {
        _proofs = proofs;
        _log = log;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _proofTimeout = proofTimeout ?? TimeSpan.FromSeconds(22);
        _transport = new(() => createTransport?.Invoke(Cooldown) ?? new(Cooldown));
    }

    internal ProviderCooldown Cooldown { get; } = new();

    internal Menu? OpenMenu(Func<string?> owner, Func<string, ScoreSaberFriendsSnapshot?> friends, Func<string, string?> name,
        Func<string, Task<string?>> proof, DiagnosticJournal? journal = null, LegacyScoreSaberStartup? legacyStartup = null)
    {
        if (_disposed) return null;
        CloseMenu(_menu);
        return _menu = new Menu(owner, friends, name, proof, journal, legacyStartup);
    }

    internal sealed class CombinedRead(ScoreSaberAuthentication authentication, Menu menu, int generation, string owner,
        ScoreSaberRealmContext context, Func<ScoreSaberRealmContext> activeRealm)
    {
        private bool _rejected;

        internal bool CanUse => Current && authentication._identityConfirmed;
        internal bool Current
        {
            get
            {
                // Once confirmation is lost, this particular private response cannot be restored.
                if (_rejected) return false;
                if (context != activeRealm() || authentication.CurrentOwner(menu) != owner
                    || authentication._generation != generation || authentication._session == null) _rejected = true;
                return !_rejected;
            }
        }

        internal void ObserveReference(ScoreRow candidate, string scoreId, long modifiedScore)
        {
            if (_rejected || !Current || !ScoreSaberFriendsSnapshot.IsId(scoreId) || modifiedScore <= 0) return;
            if (candidate.ScoreId != scoreId || candidate.ModifiedScore != modifiedScore)
            {
                _rejected = true;
                authentication.Report(menu, "scoreMismatch");
            }
            else if (!authentication._identityConfirmed)
            {
                authentication._identityConfirmed = true;
                authentication.Report(menu, "identityVerified");
            }
        }
    }

    internal async Task<LeaderboardPage?> ReadCombinedAsync(Menu menu, ScoreSaberReadQuery query,
        LeaderboardHttpTransport publicTransport, Func<ScoreSaberRealmContext> activeRealm, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var context = activeRealm();
        if (query.Ordinary is not { } ordinary || CurrentOwner(menu) is not { } owner || _session is not { } session
            || context.Realm != query.Realm
            || (ordinary.Selection == LeaderboardScope.Country && ordinary.PlayerId != owner))
        {
            RecordCombined(menu, "combinedUnavailable");
            return null;
        }
        var generation = _generation;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, menu.Lifetime.Token, _identityLifetime.Token);
        bool Current() => !stop.IsCancellationRequested && CurrentOwner(menu) == owner && _generation == generation;
        try
        {
            var result = await publicTransport.WithScoreSaberScoresGateAsync<(LeaderboardPage Page, ScoreRow? Score, string Outcome)?>(async () =>
            {
                if (!Current() || activeRealm() != context) return null;
                return await _transport.Value.ReadCombinedAsync(query, session, owner, menu.Journal,
                    () =>
                    {
                        publicTransport.CountNormalSend(menu.Journal?.OperationMode ?? BoardRunMode.Off);
                        _reads++;
                        RecordCombined(menu, "combinedSent");
                    }, stop.Token);
            }, stop.Token);
            token.ThrowIfCancellationRequested();
            var confirmed = activeRealm();
            if (result == null || !context.IsCompatibleWith(confirmed))
            {
                RecordCombined(menu, "combinedContextChanged");
                return null;
            }
            var (page, score, outcome) = result.Value;
            page.AuthenticatedScores = true;
            page.ScoreSaberContext = context;
            if (Current() && confirmed == context)
            {
                if (outcome == "ownerMismatch")
                {
                    _history[owner].Rejected = true;
                    Invalidate(menu, "viewerMismatch");
                }
                else if (score != null)
                {
                    page.EmbeddedPersonal = new(ordinary, score, page.RetrievedAt,
                        new CombinedRead(this, menu, generation, owner, context, activeRealm));
                    RecordCombined(menu, _identityConfirmed ? "candidateReady" : "candidateQuarantined");
                }
                else RecordCombined(menu, outcome);
            }
            else RecordCombined(menu, confirmed != context ? "candidateRealmExpired" : "candidateStale");
            return page;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            RecordCombined(menu, "candidateStale");
            return null;
        }
        catch (ProviderException error) when (error.StatusCode != 429)
        {
            if (Current())
            {
                if (error.StatusCode is 401 or 403) Invalidate(menu, "sessionUnauthorized");
                RecordCombined(menu, "combinedPublicFallback", error.StatusCode);
            }
            return null;
        }
        catch (Exception error) when (error is Newtonsoft.Json.JsonException or FormatException or OverflowException
            or ArgumentException or InvalidOperationException or InvalidCastException)
        {
            if (Current()) RecordCombined(menu, "combinedInvalidOrdinary");
            return null;
        }
    }

    internal async Task<MiniEntry[]?> ReadProfileFriendsAsync(Menu? menu, PlayerProfileSnapshot player,
        RankingModes modes, LeaderboardHttpTransport transport, CancellationToken token)
    {
        if (menu == null || player.Provider != RatingProvider.ScoreSaber || CurrentOwner(menu) != player.PlayerId
            || _session is not { } session || _friendsFilter is not { } filter) return null;
        var generation = _generation;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, menu.Lifetime.Token, _identityLifetime.Token);
        bool Current() => !stop.IsCancellationRequested && CurrentOwner(menu) == player.PlayerId
            && generation == _generation && _friendsFilter == filter;
        var members = new HashSet<string>(filter.Split(','));
        if (members.Count == 1) return Array.Empty<MiniEntry>();
        try
        {
            var rows = await transport.WithScoreSaberScoresGateAsync(async () =>
            {
                if (!Current() || menu.Friends(player.PlayerId)?.Filter != filter) return null;
                return await _transport.Value.ReadProfileFriendsAsync(session, player, modes, members, menu.Journal, () =>
                {
                    transport.CountNormalSend(menu.Journal?.OperationMode ?? BoardRunMode.Off);
                    _reads++;
                }, stop.Token);
            }, stop.Token);
            return Current() ? rows : null;
        }
        catch (ProviderException error) when (error.StatusCode is 401 or 403)
        {
            if (Current()) Invalidate(menu, "sessionUnauthorized");
            return null;
        }
    }

    internal int? FriendsGeneration(Menu? menu, LeaderboardQuery query) =>
        menu != null && query.IsScoreSaberFriends && query.PlayerId != null && query.FriendsFilter != null
        && CurrentOwner(menu) == query.PlayerId && _session != null && _friendsFilter == query.FriendsFilter
            ? _generation : null;

    internal async Task<ScoreSaberFriends.NetworkPage> ReadFriendsAsync(Menu? menu, LeaderboardQuery query,
        int page, ISet<string> members, ScoreSaberMapMetadata map, LeaderboardHttpTransport transport, CancellationToken token)
    {
        if (menu == null || FriendsGeneration(menu, query) is not int generation || _session is not { } session
            || !map.Map.Equals(query.Map) || !map.SupportsFriends || page < 1
            || !members.SetEquals(query.FriendsFilter!.Split(',')))
            throw new ProviderException("ScoreSaber Friends session unavailable.", unsupported: true);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, menu.Lifetime.Token, _identityLifetime.Token);
        void CheckCurrent()
        {
            stop.Token.ThrowIfCancellationRequested();
            if (FriendsGeneration(menu, query) != generation)
                throw new ProviderException("ScoreSaber Friends session changed.");
        }
        try
        {
            var result = await transport.WithScoreSaberScoresGateAsync(async () =>
            {
                CheckCurrent();
                return await _transport.Value.ReadFriendsAsync(session, map, page, members, menu.Journal, () =>
                {
                    transport.CountNormalSend(menu.Journal?.OperationMode ?? BoardRunMode.Off);
                    _reads++;
                }, stop.Token);
            }, stop.Token);
            CheckCurrent();
            return result;
        }
        catch (ProviderException error) when (error.StatusCode is 401 or 403)
        {
            if (FriendsGeneration(menu, query) == generation) Invalidate(menu, "sessionUnauthorized");
            throw;
        }
    }

    private void RecordCombined(Menu menu, string stage, int? status = null) =>
        menu.Journal?.Record(menu.Journal.OperationMode, "youCandidate", stage, RatingProvider.ScoreSaber,
            data: new { generation = _generation, read = _reads, status });

    internal void CloseMenu(Menu? menu)
    {
        if (menu == null || !ReferenceEquals(menu, _menu)) return;
        _menu = null;
        menu.Lifetime.Cancel();
        menu.Lifetime.Dispose();
    }

    internal async Task StartAsync(Menu menu)
    {
        // Give the ordinary menu/BL startup path the first turn on Unity's thread.
        await Task.Yield();
        if (CurrentOwner(menu) is { } owner)
        {
            if (_session != null) Report(menu, "sessionReused");
            else await EnsureAsync(menu, owner, allowRecovery: false);
        }
    }

    private bool IsCurrent(Menu menu) => !_disposed && ReferenceEquals(menu, _menu);

    private string? CurrentOwner(Menu menu)
    {
        if (!IsCurrent(menu)) return null;
        string? owner = null;
        try { owner = menu.Owner(); }
        catch (Exception) { Report(menu, "platformUnavailable"); }
        if (!ScoreSaberFriendsSnapshot.IsId(owner)) owner = null;
        if (owner == _identity) return owner;
        _identity = owner;
        Invalidate(menu, "ownerChanged");
        return owner;
    }

    private Task EnsureAsync(Menu menu, string owner, bool allowRecovery)
    {
        if (!IsCurrent(menu) || _session != null || owner != _identity) return Task.CompletedTask;
        if (menu.AttemptGeneration == _generation && menu.Attempt is { IsCompleted: false } pending) return pending;
        if (!_history.TryGetValue(owner, out var policy)) _history.Add(owner, policy = new AttemptPolicy());
        if (policy.Rejected || policy.LastAttempt is { } last && (!allowRecovery || _now() - last < RetryInterval))
            return Task.CompletedTask;
        try { Cooldown.ThrowIfCooling(RatingProvider.ScoreSaber); }
        catch (ProviderException) { return Task.CompletedTask; }
        menu.AttemptGeneration = _generation;
        return menu.Attempt = AuthenticateAsync(menu, owner, _generation, policy);
    }

    private async Task AuthenticateAsync(Menu menu, string owner, int generation, AttemptPolicy policy)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(menu.Lifetime.Token, _identityLifetime.Token);
        bool Current() => !stop.IsCancellationRequested && CurrentOwner(menu) == owner && generation == _generation;
        try
        {
            if (menu.LegacyStartup is { } legacy)
            {
                if (!await legacy.WaitAsync(owner, stop.Token) || !Current())
                {
                    if (IsCurrent(menu)) Report(menu, "legacyPlatformNotReady");
                    return;
                }
                Report(menu, "legacyReady");
            }
            ScoreSaberFriendsSnapshot? before = null;
            string? proof;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                limit.CancelAfter(_proofTimeout);
                var pending = _proofs.RequestAsync(() =>
                {
                    if (!Current()) return Task.FromResult<string?>(null);
                    if (menu.LegacyStartup?.CanRequestProof(owner) == false)
                    {
                        Report(menu, "legacyPlatformNotReady");
                        return Task.FromResult<string?>(null);
                    }
                    Cooldown.ThrowIfCooling(RatingProvider.ScoreSaber);
                    if (policy.LastAttempt.HasValue) { _recoveries++; Report(menu, "recovery"); }
                    policy.LastAttempt = _now();
                    if (!ValidName(menu.Name(owner)))
                    {
                        Report(menu, "nameUnavailable");
                        return Task.FromResult<string?>(null);
                    }
                    before = menu.Friends(owner);
                    if (before?.IsFor(owner) != true || !Current())
                    {
                        Report(menu, "friendsUnavailable");
                        return Task.FromResult<string?>(null);
                    }
                    _proofCalls++;
                    Report(menu, "proof");
                    return menu.Proof(owner);
                }, limit.Token);
                proof = await GameProofCoordinator.WaitForProofAsync(pending, limit.Token);
            }
            if (!Current() || before == null) return;
            if (string.IsNullOrWhiteSpace(proof)) { Report(menu, "proofUnavailable"); return; }
            var after = menu.Friends(owner);
            if (after == null || !before.Matches(after)) { Report(menu, "friendsChanged"); return; }
            var name = menu.Name(owner);
            if (!Current()) return;
            if (!ValidName(name)) { Report(menu, "nameUnavailable"); return; }
            var session = await _transport.Value.ExchangeAsync(owner, name!, proof!, after, menu.Journal,
                () => { _posts++; Report(menu, "exchangeSent"); }, stop.Token);
            if (!Current()) return;
            _session = session;
            _friendsFilter = after.Filter;
            Report(menu, "exchangeAccepted");
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent(menu)) Report(menu, stop.IsCancellationRequested ? "cancelled" : "proofTimeout");
        }
        catch (ProviderException error)
        {
            if (!Current()) return;
            if (error.StatusCode is >= 300 and < 500 and not (408 or 429)) policy.Rejected = true;
            Report(menu, "exchangeFailed", error.StatusCode);
        }
        catch (Exception) { if (IsCurrent(menu)) Report(menu, "platformFailed"); }
    }

    private static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name!.Length <= 128;

    // No production startup caller. A consumer may demand recovery, and can
    // cancel its wait without cancelling an exchange shared by other consumers.
    internal async Task<ScoreSaberViewerScore?> ReadViewerAsync(Menu menu, ScoreSaberReadQuery query,
        ScoreSaberScoreReference? reference, bool allowRecovery, CancellationToken token)
    {
        if (query.Ordinary != null || token.IsCancellationRequested || CurrentOwner(menu) is not { } owner) return null;
        if (reference != null && !reference.AppliesTo(query, owner)) return null;
        var generation = _generation;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, menu.Lifetime.Token, _identityLifetime.Token);
        bool Current() => !stop.IsCancellationRequested && CurrentOwner(menu) == owner && generation == _generation;
        try
        {
            // Require a matched independent score to promote an unverified exchange.
            if (!_identityConfirmed && reference == null) return null;
            if (_session == null && allowRecovery)
                await GameProofCoordinator.WaitAsync(EnsureAsync(menu, owner, allowRecovery: true), stop.Token);
            if (!Current() || _session is not { } session) return null;
            var result = await _transport.Value.ReadViewerAsync(query, session, owner, menu.Journal,
                () => { _reads++; Report(menu, "viewerSent"); }, stop.Token);
            if (!Current()) return null;
            if (result.OwnerMismatch)
            {
                _history[owner].Rejected = true;
                Invalidate(menu, "viewerMismatch");
                return null;
            }
            if (result.Score == null) { Report(menu, "viewerAbsent"); return null; }
            if (reference != null && !reference.Matches(result.Score)) { Report(menu, "scoreMismatch"); return null; }
            if (!_identityConfirmed)
            {
                _identityConfirmed = true;
                Report(menu, "identityVerified");
            }
            return result.Score;
        }
        catch (ProviderException error)
        {
            if (!Current()) return null;
            if (error.StatusCode == 401) Invalidate(menu, "sessionUnauthorized");
            else Report(menu, "viewerFailed", error.StatusCode);
            return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception) { if (IsCurrent(menu)) Report(menu, "viewerFailed"); return null; }
    }

    private void Invalidate(Menu? menu, string reason)
    {
        _session = null;
        _friendsFilter = null;
        _identityConfirmed = false;
        _generation++;
        var previous = _identityLifetime;
        _identityLifetime = new CancellationTokenSource();
        previous.Cancel();
        previous.Dispose();
        Report(menu, reason);
    }

    private void Report(Menu? menu, string stage, int? status = null)
    {
        _log($"BoardX SS auth {stage} generation={_generation} proof={_proofCalls} post={_posts} read={_reads} recovery={_recoveries} status={status}");
        var journal = menu?.Journal;
        journal?.Record(journal.OperationMode, "auth", stage, RatingProvider.ScoreSaber,
            data: new { generation = _generation, proof = _proofCalls, post = _posts, read = _reads, recovery = _recoveries, status });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseMenu(_menu);
        Invalidate(null, "disposed");
        _identityLifetime.Dispose();
        _identity = null;
        _history.Clear();
        if (_transport.IsValueCreated) _transport.Value.Dispose();
    }
}
