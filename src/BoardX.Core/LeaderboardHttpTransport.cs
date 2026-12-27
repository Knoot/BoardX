using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

public sealed class LeaderboardHttpTransport : IDisposable
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private readonly HttpClient _client;
    private readonly Lazy<HttpClient> _friendsClient = new(() => new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
    }));
    private readonly Action<string>? _diagnostic;
    private readonly DiagnosticJournal? _journal;
    private readonly SemaphoreSlim _scoreGate = new SemaphoreSlim(1, 1);
    private readonly SemaphoreSlim[]? _providerScoreGates;
    private readonly SemaphoreSlim[] _metadataGates = { new SemaphoreSlim(1, 1), new SemaphoreSlim(1, 1), new SemaphoreSlim(1, 1) };
    internal static readonly string UserAgent = "BoardX/" + typeof(LeaderboardHttpTransport).Assembly.GetName().Version!.ToString(3);
    private readonly ProviderCooldown _cooldown = new();
    internal ProviderCooldown? BeatLeaderCooldown { get; set; }
    internal ProviderCooldown? ScoreSaberCooldown { get; set; }
    private long _normalRequests;
    private int _waiting, _active;
    private readonly object _diagnosticState = new();
    private readonly ConditionalWeakTable<string, ResponseMetric> _responses = new();
    private sealed record ResponseMetric(long Request, long Bytes, double Ms);
    private void Transition(BoardRunMode mode, RatingProvider provider, string kind, long request, string detail, int waiting, int active)
    {
        if (mode == BoardRunMode.Off) return;
        lock (_diagnosticState)
        {
            _waiting += waiting;
            _active += active;
            _journal?.Record(mode, "httpLifecycle", detail, provider, data: new { request, kind, waiting = _waiting, active = _active });
        }
    }
    public long NormalRequestsSent => Interlocked.Read(ref _normalRequests);
    internal void CountNormalSend(BoardRunMode mode)
    {
        if (mode == BoardRunMode.Normal) Interlocked.Increment(ref _normalRequests);
    }
    // The caller owns the client; one client is reused for the entire menu scope.
    public LeaderboardHttpTransport(HttpClient client, Action<string>? diagnostic = null, DiagnosticJournal? journal = null,
        bool parallelProviders = false)
    {
        _client = client; _diagnostic = diagnostic; _journal = journal;
        if (parallelProviders) _providerScoreGates = new[] { new SemaphoreSlim(1, 1), new SemaphoreSlim(1, 1), new SemaphoreSlim(1, 1) };
    }

    public Task<string> GetAsync(RatingProvider provider, string url, CancellationToken cancellationToken, bool metadata = false,
        string kind = "primary", int? page = null, int? pageSize = null, string? correlation = null,
        Func<bool>? canSend = null, Action? onSent = null, TimeSpan? queueBudget = null) =>
        GetCoreAsync(provider, url, cancellationToken, metadata, kind, page, pageSize, correlation,
            canSend, onSent, queueBudget, false);

    internal Task<string> GetAsync(RatingProvider provider, Func<string> dispatchUrl, CancellationToken token,
        string kind, int? page = null, int? pageSize = null, Func<bool>? canSend = null) =>
        GetCoreAsync(provider, "", token, false, kind, page, pageSize, null, canSend, null, null, false, dispatchUrl);

    internal Task<string> GetScoreSaberFriendsAsync(long leaderboardId, int page, string filter, CancellationToken token)
    {
        if (leaderboardId <= 0 || page <= 0 || !ScoreSaberFriends.IsValidFilter(filter))
            throw new ProviderException("Invalid ScoreSaber Friends request.", unsupported: true);
        var url = FormattableString.Invariant($"https://scoresaber.com/api/v1/leaderboard/by-id/{leaderboardId}/scores?withMetadata=true&page={page}&friends={filter}");
        return GetCoreAsync(RatingProvider.ScoreSaber, url, token, false, "friendsPage", page,
            ScoreSaberFriends.LegacyPageSize, null, null, null, null, true);
    }

    internal async Task<T> WithScoreSaberScoresGateAsync<T>(Func<Task<T>> load, CancellationToken token)
    {
        var gate = _providerScoreGates?[(int)RatingProvider.ScoreSaber] ?? _scoreGate;
        await gate.WaitAsync(token);
        try { return await load(); }
        finally { gate.Release(); }
    }

    internal void RecordEmbedded(LeaderboardQuery query, string outcome) =>
        _journal?.Record(_journal.OperationMode, "youCandidate", outcome, query.Provider,
            data: new { scope = query.Scope, networkPage = query.PageNumber });

    private async Task<string> GetCoreAsync(RatingProvider provider, string url, CancellationToken cancellationToken, bool metadata,
        string kind, int? page, int? pageSize, string? correlation, Func<bool>? canSend, Action? onSent,
        TimeSpan? queueBudget, bool friends, Func<string>? dispatchUrl = null)
    {
        if (metadata) kind = "metadata";
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        var queued = Stopwatch.GetTimestamp();
        var enabled = mode != BoardRunMode.Off;
        var requestId = enabled ? _journal!.NextId() : 0;
        var queuedAt = enabled ? (DateTimeOffset?)DateTimeOffset.UtcNow : null;
        var activity = _journal?.CurrentActivity;
        void RecordCancellation(string phase, double queueMs, double executionMs = 0)
        {
            if (!enabled) return;
            _journal?.Record(mode, "httpCancelled", kind + ":" + phase, provider, executionMs,
                data: new { request = requestId, queueMs, queuedAt, page, pageSize, correlation, outcome = "cancelled", reason = activity?.EffectiveCancellationReason ?? "callerOrBudget" });
        }
        var terminal = false;
        Transition(mode, provider, kind, requestId, "queued", 1, 0);
        void FinishTransition(string detail, int waiting, int active)
        {
            if (!enabled) return;
            lock (_diagnosticState)
            {
                terminal = true;
                Transition(mode, provider, kind, requestId, detail, waiting, active);
            }
        }
        using var registration = enabled ? cancellationToken.Register(() =>
        {
            lock (_diagnosticState)
                if (!terminal)
                    _journal!.Record(mode, "httpLifecycle", "cancellationRequested", provider, cycle: activity?.Cycle ?? 0,
                        operation: activity?.Id ?? 0, data: new { request = requestId, kind, reason = activity?.EffectiveCancellationReason ?? "callerOrBudget" });
        }) : default;
        var gate = metadata ? _metadataGates[(int)provider] : _providerScoreGates?[(int)provider] ?? _scoreGate;
        var cooldown = (provider switch
        {
            RatingProvider.BeatLeader => BeatLeaderCooldown,
            RatingProvider.ScoreSaber => ScoreSaberCooldown,
            _ => null
        }) ?? _cooldown;
        var entered = true;
        try
        {
            if (queueBudget is { } budget)
                entered = await gate.WaitAsync(budget < TimeSpan.Zero ? TimeSpan.Zero : budget, cancellationToken).ConfigureAwait(false);
            else await gate.WaitAsync(cancellationToken).ConfigureAwait(dispatchUrl != null);
        }
        catch (OperationCanceledException)
        {
            _diagnostic?.Invoke(provider + " HTTP cancelled in queue");
            FinishTransition("cancelledBeforeSend", -1, 0);
            RecordCancellation("queued", DiagnosticJournal.Milliseconds(queued));
            throw;
        }
        if (!entered)
        {
            FinishTransition("suppressed", -1, 0);
            if (enabled) _journal?.Record(mode, "httpSuppressed", kind, provider, data: new { request = requestId, correlation, queuedAt, reason = "queueBudget" });
            throw new OperationCanceledException();
        }
        Transition(mode, provider, kind, requestId, "dequeued", -1, 0);
        try
        {
            if (canSend?.Invoke() == false)
            {
                FinishTransition("suppressed", 0, 0);
                if (enabled) _journal?.Record(mode, "httpSuppressed", kind, provider, data: new { request = requestId, correlation, queuedAt, reason = "dispatchGuard" });
                throw new OperationCanceledException();
            }
            try { cooldown.ThrowIfCooling(provider); }
            catch (ProviderException)
            {
                FinishTransition("suppressed", 0, 0);
                if (enabled) _journal?.Record(mode, "httpSuppressed", kind, provider, data: new { request = requestId, correlation, queuedAt, reason = "providerCooldown", status = 429 });
                throw;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            long sent = 0;
            long received = 0;
            var status = 0;
            var queueMs = 0d;
            var outcome = "processingError";
            DateTimeOffset? sentAt = null, headersAt = null, receivedAt = null;
            double? retryAfterMs = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(HttpMethod.Get, dispatchUrl?.Invoke() ?? url);
                request.Headers.UserAgent.ParseAdd(UserAgent);
                cancellationToken.ThrowIfCancellationRequested();
                onSent?.Invoke();
                sent = Stopwatch.GetTimestamp();
                if (enabled) sentAt = DateTimeOffset.UtcNow;
                Transition(mode, provider, kind, requestId, "started", 0, 1);
                CountNormalSend(mode);
                queueMs = (sent - queued) * 1000d / Stopwatch.Frequency;
                var client = friends ? _friendsClient.Value : _client;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                status = (int)response.StatusCode;
                if (enabled) headersAt = DateTimeOffset.UtcNow;
                if (!response.IsSuccessStatusCode)
                {
                    if (enabled) receivedAt = DateTimeOffset.UtcNow;
                    var retry = cooldown.Observe(provider, response);
                    retryAfterMs = retry?.TotalMilliseconds;
                    throw new ProviderException(provider + " HTTP " + (int)response.StatusCode + ".", (int)response.StatusCode, retry);
                }
                if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new ProviderException(provider + " response is too large.");
                using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var block = new byte[8192];
                int read;
                while ((read = await input.ReadAsync(block, 0, block.Length, timeout.Token).ConfigureAwait(false)) != 0)
                {
                    received += read;
                    if (buffer.Length + read > MaxResponseBytes) throw new ProviderException(provider + " response is too large.");
                    buffer.Write(block, 0, read);
                }
                timeout.Token.ThrowIfCancellationRequested();
                if (enabled) receivedAt = DateTimeOffset.UtcNow;
                buffer.Position = 0;
                using var text = new StreamReader(buffer);
                var json = await text.ReadToEndAsync().ConfigureAwait(false);
                outcome = "success";
                if (enabled && json.Length != 0)
                    _responses.GetValue(json, _ => new ResponseMetric(requestId, received, DiagnosticJournal.Milliseconds(sent)));
                return json;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { outcome = "timeout"; throw new ProviderException(provider + " request timed out."); }
            catch (OperationCanceledException)
            {
                _diagnostic?.Invoke(provider + " HTTP cancelled in flight");
                outcome = activity?.EffectiveCancellationReason == "internalBudget" ? "budgetExceeded" : "cancelled";
                if (sent == 0) FinishTransition("cancelledBeforeSend", 0, 0);
                RecordCancellation(sent == 0 ? "queued" : "sent", sent == 0 ? DiagnosticJournal.Milliseconds(queued) : queueMs,
                    sent == 0 ? 0 : DiagnosticJournal.Milliseconds(sent));
                throw;
            }
            catch (ProviderException error)
            {
                outcome = error.StatusCode.HasValue ? "httpError" : "responseRejected";
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or IOException || friends && error is UriFormatException)
            {
                outcome = "networkError";
                if (friends) throw new ProviderException("ScoreSaber Friends network error.");
                throw;
            }
            finally
            {
                if (sent != 0 && enabled)
                {
                    FinishTransition("finished", 0, -1);
                    if (activity != null)
                    {
                        Interlocked.Exchange(ref activity.LastRequest, requestId);
                        activity.LastHttpOutcome = outcome;
                    }
                    _journal?.Record(mode, "http", kind, provider, DiagnosticJournal.Milliseconds(sent), received,
                        data: new { request = requestId, queueMs, queuedAt, sentAt, headersAt, receivedAt, page, pageSize, correlation, outcome, status, retryAfterMs, reason = outcome is "cancelled" or "budgetExceeded" ? activity?.EffectiveCancellationReason ?? "callerOrBudget" : null }, outcome: outcome);
                }
            }
        }
        finally { gate.Release(); }
    }

    internal T Parse<T>(RatingProvider provider, string kind, Func<T> parse, Func<T, int?>? receivedCount = null, int? page = null, int? pageSize = null, string? response = null)
    {
        var started = Stopwatch.GetTimestamp();
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        if (mode == BoardRunMode.Off) return parse();
        ResponseMetric? metric = null;
        if (response != null) _responses.TryGetValue(response, out metric);
        int? records = null;
        var outcome = "success";
        try
        {
            var result = parse();
            records = receivedCount?.Invoke(result);
            if (result is LeaderboardPage leaderboard)
            {
                leaderboard.DiagnosticRequest = metric?.Request ?? 0;
                leaderboard.DiagnosticBytes = metric?.Bytes;
                leaderboard.DiagnosticHttpMs = metric?.Ms;
                leaderboard.DiagnosticParseMs = DiagnosticJournal.Milliseconds(started);
            }
            else if (result is SecondaryTopPage top)
            {
                top.DiagnosticRequest = metric?.Request ?? 0;
                top.DiagnosticBytes = metric?.Bytes;
                top.DiagnosticHttpMs = metric?.Ms;
                top.DiagnosticParseMs = DiagnosticJournal.Milliseconds(started);
            }
            else if (result is ScoreSaberFriends.LegacyPage friends)
            {
                friends.DiagnosticRequest = metric?.Request ?? 0;
                friends.DiagnosticBytes = metric?.Bytes;
                friends.DiagnosticHttpMs = metric?.Ms;
                friends.DiagnosticParseMs = DiagnosticJournal.Milliseconds(started);
            }
            return result;
        }
        catch (Exception error)
        {
            outcome = error is Newtonsoft.Json.JsonException or FormatException ? "deserializeError" : "processingError";
            if (_journal?.CurrentActivity is { } activity)
            {
                Interlocked.Exchange(ref activity.LastRequest, metric?.Request ?? 0);
                activity.LastHttpOutcome = outcome;
            }
            throw;
        }
        finally
        {
            _journal?.Record(mode, "deserialize", kind, provider, DiagnosticJournal.Milliseconds(started),
                data: new { request = metric?.Request, outcome, records, page, pageSize });
        }
    }

    public void Dispose()
    {
        if (_friendsClient.IsValueCreated) _friendsClient.Value.Dispose();
        _scoreGate.Dispose();
        if (_providerScoreGates != null)
            foreach (var gate in _providerScoreGates) gate.Dispose();
        foreach (var gate in _metadataGates) gate.Dispose();
    }
}

