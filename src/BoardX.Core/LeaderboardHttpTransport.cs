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
    private readonly Action<string>? _diagnostic;
    private readonly DiagnosticJournal? _journal;
    private readonly SemaphoreSlim _scoreGate = new SemaphoreSlim(1, 1);
    private readonly SemaphoreSlim[] _metadataGates = { new SemaphoreSlim(1, 1), new SemaphoreSlim(1, 1), new SemaphoreSlim(1, 1) };
    private readonly object _backoffLock = new object();
    private readonly DateTimeOffset[] _retryAt = new DateTimeOffset[3];
    // The caller owns the client; one client is reused for the entire menu scope.
    public LeaderboardHttpTransport(HttpClient client, Action<string>? diagnostic = null, DiagnosticJournal? journal = null)
    { _client = client; _diagnostic = diagnostic; _journal = journal; }

    public async Task<string> GetAsync(RatingProvider provider, string url, CancellationToken cancellationToken, bool metadata = false,
        string kind = "primary")
    {
        if (metadata) kind = "metadata";
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        var queued = Stopwatch.GetTimestamp();
        var gate = metadata ? _metadataGates[(int)provider] : _scoreGate;
        try { await gate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _diagnostic?.Invoke(provider + " HTTP cancelled in queue");
            _journal?.Record(mode, "httpCancelled", kind + ":queued", provider, DiagnosticJournal.Milliseconds(queued));
            throw;
        }
        try
        {
            lock (_backoffLock)
                if (DateTimeOffset.UtcNow < _retryAt[(int)provider])
                    throw new ProviderException(provider + " rate limit: retry later.", 429, _retryAt[(int)provider] - DateTimeOffset.UtcNow);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            long sent = 0;
            long received = 0;
            var status = 0;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("BoardX/0.11.0");
                cancellationToken.ThrowIfCancellationRequested();
                sent = Stopwatch.GetTimestamp();
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                status = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode)
                {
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
                buffer.Position = 0;
                using var text = new StreamReader(buffer);
                var json = await text.ReadToEndAsync().ConfigureAwait(false);
                return json;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new ProviderException(provider + " request timed out."); }
            catch (OperationCanceledException)
            {
                _diagnostic?.Invoke(provider + " HTTP cancelled in flight");
                _journal?.Record(mode, "httpCancelled", kind + (sent == 0 ? ":queued" : ":sent"), provider,
                    DiagnosticJournal.Milliseconds(sent == 0 ? queued : sent));
                throw;
            }
            finally
            {
                if (sent != 0)
                {
                    _journal?.Record(mode, "http", kind, provider, DiagnosticJournal.Milliseconds(sent), received);
                    _journal?.Record(mode, "httpStatus", kind, provider, value: status);
                }
            }
        }
        finally { gate.Release(); }
    }

    internal T Parse<T>(RatingProvider provider, string kind, Func<T> parse)
    {
        var started = Stopwatch.GetTimestamp();
        var mode = _journal?.OperationMode ?? BoardRunMode.Off;
        try { return parse(); }
        finally { _journal?.Record(mode, "deserialize", kind, provider, DiagnosticJournal.Milliseconds(started)); }
    }

    public void Dispose()
    {
        _scoreGate.Dispose();
        foreach (var gate in _metadataGates) gate.Dispose();
    }
}

