using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net;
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
    private readonly object _backoffLock = new object();
    private long _normalRequests;
    public long NormalRequestsSent => Interlocked.Read(ref _normalRequests);
    private readonly DateTimeOffset[] _retryAt = new DateTimeOffset[3];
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

    internal Task<string> GetScoreSaberFriendsAsync(long leaderboardId, int page, string filter, CancellationToken token)
    {
        if (leaderboardId <= 0 || page <= 0 || !ScoreSaberFriends.IsValidFilter(filter))
            throw new ProviderException("Invalid ScoreSaber Friends request.", unsupported: true);
        var url = FormattableString.Invariant($"https://scoresaber.com/api/v1/leaderboard/by-id/{leaderboardId}/scores?withMetadata=true&page={page}&friends={filter}");
        return GetCoreAsync(RatingProvider.ScoreSaber, url, token, false, "friendsPage", page,
            ScoreSaberFriends.LegacyPageSize, null, null, null, null, true);
    }

    private async Task<string> GetCoreAsync(RatingProvider provider, string url, CancellationToken cancellationToken, bool metadata,
        string kind, int? page, int? pageSize, string? correlation, Func<bool>? canSend, Action? onSent,
        TimeSpan? queueBudget, bool friends)
    {
        if (metadata) kind = "metadata";
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        var queued = Stopwatch.GetTimestamp();
        var queuedAt = correlation == null ? (DateTimeOffset?)null : DateTimeOffset.UtcNow;
        var activity = _journal?.CurrentActivity;
        void RecordCancellation(string phase, double queueMs, double executionMs = 0) =>
            _journal?.Record(mode, "httpCancelled", kind + ":" + phase, provider, executionMs,
                data: new { queueMs, queuedAt, page, pageSize, correlation, outcome = "cancelled", reason = activity?.CancellationReason ?? "callerOrBudget" });
        var gate = metadata ? _metadataGates[(int)provider] : _providerScoreGates?[(int)provider] ?? _scoreGate;
        var entered = true;
        try
        {
            if (queueBudget is { } budget)
                entered = await gate.WaitAsync(budget < TimeSpan.Zero ? TimeSpan.Zero : budget, cancellationToken).ConfigureAwait(false);
            else await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _diagnostic?.Invoke(provider + " HTTP cancelled in queue");
            RecordCancellation("queued", DiagnosticJournal.Milliseconds(queued));
            throw;
        }
        if (!entered)
        {
            _journal?.Record(mode, "httpSuppressed", kind, provider, data: new { correlation, queuedAt, reason = "queueBudget" });
            throw new OperationCanceledException();
        }
        try
        {
            if (canSend?.Invoke() == false)
            {
                _journal?.Record(mode, "httpSuppressed", kind, provider, data: new { correlation, queuedAt, reason = "dispatchGuard" });
                throw new OperationCanceledException();
            }
            lock (_backoffLock)
                if (DateTimeOffset.UtcNow < _retryAt[(int)provider])
                {
                    _journal?.Record(mode, "httpSuppressed", kind, provider, data: new { correlation, queuedAt, reason = "providerCooldown", status = 429 });
                    throw new ProviderException(provider + " rate limit: retry later.", 429, _retryAt[(int)provider] - DateTimeOffset.UtcNow);
                }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            long sent = 0;
            long received = 0;
            var status = 0;
            var queueMs = 0d;
            var outcome = "networkError";
            DateTimeOffset? sentAt = null, receivedAt = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("BoardX/0.21.2");
                cancellationToken.ThrowIfCancellationRequested();
                onSent?.Invoke();
                sent = Stopwatch.GetTimestamp();
                if (correlation != null) sentAt = DateTimeOffset.UtcNow;
                if (mode == BoardRunMode.Normal) Interlocked.Increment(ref _normalRequests);
                queueMs = (sent - queued) * 1000d / Stopwatch.Frequency;
                var client = friends ? _friendsClient.Value : _client;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                status = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode)
                {
                    if (correlation != null) receivedAt = DateTimeOffset.UtcNow;
                    TimeSpan? retry = null;
                    if (response.StatusCode == (HttpStatusCode)429)
                    {
                        retry = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow)
                            ?? TimeSpan.FromSeconds(30);
                        if (retry < TimeSpan.Zero) retry = TimeSpan.Zero;
                        lock (_backoffLock) _retryAt[(int)provider] = DateTimeOffset.UtcNow + retry.Value;
                    }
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
                if (correlation != null) receivedAt = DateTimeOffset.UtcNow;
                buffer.Position = 0;
                using var text = new StreamReader(buffer);
                var json = await text.ReadToEndAsync().ConfigureAwait(false);
                outcome = "success";
                return json;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { outcome = "timeout"; throw new ProviderException(provider + " request timed out."); }
            catch (OperationCanceledException)
            {
                _diagnostic?.Invoke(provider + " HTTP cancelled in flight");
                outcome = "cancelled";
                RecordCancellation(sent == 0 ? "queued" : "sent", sent == 0 ? DiagnosticJournal.Milliseconds(queued) : queueMs,
                    sent == 0 ? 0 : DiagnosticJournal.Milliseconds(sent));
                throw;
            }
            catch (ProviderException error)
            {
                outcome = error.StatusCode.HasValue ? "httpError" : "responseRejected";
                throw;
            }
            catch (Exception error) when (friends && error is HttpRequestException or IOException or UriFormatException)
            {
                throw new ProviderException("ScoreSaber Friends network error.");
            }
            finally
            {
                if (sent != 0)
                {
                    _journal?.Record(mode, "http", kind, provider, DiagnosticJournal.Milliseconds(sent), received,
                        data: new { queueMs, queuedAt, sentAt, receivedAt, page, pageSize, correlation, outcome, status, reason = outcome == "cancelled" ? activity?.CancellationReason ?? "callerOrBudget" : null });
                }
            }
        }
        finally { gate.Release(); }
    }

    internal T Parse<T>(RatingProvider provider, string kind, Func<T> parse, Func<T, int?>? receivedCount = null, int? page = null, int? pageSize = null)
    {
        var started = Stopwatch.GetTimestamp();
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        int? records = null;
        try
        {
            var result = parse();
            if (mode != BoardRunMode.Off) records = receivedCount?.Invoke(result);
            return result;
        }
        finally
        {
            _journal?.Record(mode, "deserialize", kind, provider, DiagnosticJournal.Milliseconds(started),
                data: new { records, page, pageSize });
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

