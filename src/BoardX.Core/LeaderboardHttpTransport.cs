using System;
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
    private readonly SemaphoreSlim _scoreGate = new SemaphoreSlim(1, 1);
    private readonly SemaphoreSlim[] _metadataGates = { new SemaphoreSlim(1, 1), new SemaphoreSlim(1, 1), new SemaphoreSlim(1, 1) };
    private readonly object _backoffLock = new object();
    private readonly DateTimeOffset[] _retryAt = new DateTimeOffset[3];
    // The caller owns the client; one client is reused for the entire menu scope.
    public LeaderboardHttpTransport(HttpClient client, Action<string>? diagnostic = null)
    { _client = client; _diagnostic = diagnostic; }

    public async Task<string> GetAsync(RatingProvider provider, string url, CancellationToken cancellationToken, bool metadata = false)
    {
        var gate = metadata ? _metadataGates[(int)provider] : _scoreGate;
        try { await gate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _diagnostic?.Invoke(provider + " HTTP cancelled in queue");
            throw;
        }
        try
        {
            lock (_backoffLock)
                if (DateTimeOffset.UtcNow < _retryAt[(int)provider])
                    throw new ProviderException(provider + " rate limit: retry later.", 429, _retryAt[(int)provider] - DateTimeOffset.UtcNow);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("BoardX/0.10.0");
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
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
                throw;
            }
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        _scoreGate.Dispose();
        foreach (var gate in _metadataGates) gate.Dispose();
    }
}

