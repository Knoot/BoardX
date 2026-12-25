using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.SSAuthResearch;

internal sealed class HttpMetric
{
    public int? Status { get; set; }
    public long Milliseconds { get; set; }
    public int Bytes { get; set; }
    public double? RetryAfterSeconds { get; set; }
}

internal sealed class ResearchHttp : IDisposable
{
    internal const int MaxBytes = 2 * 1024 * 1024;
    private const string Origin = "https://scoresaber.com";
    private readonly HttpClient _public;
    private readonly HttpClient _session;
    private DateTimeOffset _cooldownUntil;
    private bool _stopped;
    private bool _listed;
    private bool _personal;
    private bool _auth;
    private bool _viewer;

    internal List<HttpMetric> Public { get; } = new();
    internal HttpMetric? Auth { get; private set; }
    internal HttpMetric? Viewer { get; private set; }

    internal ResearchHttp(HttpMessageHandler? publicHandler = null, HttpMessageHandler? sessionHandler = null)
    {
        _public = CreateClient(publicHandler);
        _session = CreateClient(sessionHandler);
    }

    internal static HttpClientHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false, UseDefaultCredentials = false, UseCookies = false, UseProxy = false
    };

    private static HttpClient CreateClient(HttpMessageHandler? handler)
    {
        var client = new HttpClient(handler ?? CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BoardX.SSAuthResearch/0.0.2");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.ConnectionClose = true;
        return client;
    }

    internal Task<JObject> ListAsync(string owner, CancellationToken token)
    {
        if (_listed || !JsonData.IsId(owner)) throw new StopTrial("public-list-not-allowed");
        _listed = true;
        return SendAsync(_public, HttpMethod.Get, $"/api/v2/players/{owner}/scores?page=1&limit=24&sort=top&personalBest=true",
            null, null, metric => Public.Add(metric), token);
    }

    internal Task<JObject> PersonalAsync(string owner, ControlMap map, CancellationToken token)
    {
        if (!_listed || _personal || !JsonData.IsId(owner)) throw new StopTrial("personal-request-not-allowed");
        _personal = true;
        return SendAsync(_public, HttpMethod.Get, $"/api/v2/players/{owner}/scores/hash/{map.Segment}?{map.RealmQuery}",
            null, null, metric => Public.Add(metric), token);
    }

    internal async Task<Session> AuthenticateAsync(string owner, string name, string proof, string friends, CancellationToken token)
    {
        if (!_personal || _auth || !JsonData.IsId(owner) || string.IsNullOrWhiteSpace(proof)
            || proof.Length > 8192 || name.Length > 128 || friends.Length > 11000)
            throw new StopTrial("auth-request-not-allowed");
        _auth = true;
        var json = JsonConvert.SerializeObject(new { at = 0, playerId = owner, nonce = proof, friends, name });
        return new Session(await SendAsync(_session, HttpMethod.Post, "/api/v2/game/auth", json, null,
            metric => Auth = metric, token));
    }

    internal Task<JObject> ViewerAsync(Session session, ControlMap map, CancellationToken token)
    {
        if (!_auth || _viewer) throw new StopTrial("viewer-request-not-allowed");
        _viewer = true;
        return SendAsync(_session, HttpMethod.Get,
            $"/api/v2/leaderboards/hash/{map.Segment}/scores?page=1&limit=10&sort=score&sortDirection=desc&{map.RealmQuery}&includePlayerScore=true",
            null, session, metric => Viewer = metric, token);
    }

    private async Task<JObject> SendAsync(HttpClient client, HttpMethod method, string path, string? json, Session? session,
        Action<HttpMetric> observe, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_stopped || DateTimeOffset.UtcNow < _cooldownUntil) throw new StopTrial("transport-stopped-or-cooling-down");
        var time = Stopwatch.StartNew();
        var metric = new HttpMetric();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(method, new Uri(Origin + path, UriKind.Absolute));
        if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (session != null)
        {
            request.Headers.Add("x-session-id", session.Id);
            request.Headers.Add("x-session-key", session.Key);
        }
        observe(metric);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            metric.Status = status;
            if (status == 429)
            {
                var now = DateTimeOffset.UtcNow;
                var retry = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - now ?? TimeSpan.FromSeconds(30);
                if (retry < TimeSpan.Zero) retry = TimeSpan.Zero;
                _cooldownUntil = retry > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now.Add(retry);
                metric.RetryAfterSeconds = retry.TotalSeconds;
            }
            if (status is >= 300 and < 400) throw new StopTrial("redirect-rejected");
            if (!response.IsSuccessStatusCode) throw new StopTrial("http-refused");
            if (response.Content.Headers.ContentLength > MaxBytes) throw new StopTrial("response-cap");
            using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var body = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var count = await source.ReadAsync(buffer, 0, buffer.Length, limit.Token).ConfigureAwait(false);
                if (count == 0) break;
                metric.Bytes += count;
                if (metric.Bytes > MaxBytes) throw new StopTrial("response-cap");
                body.Write(buffer, 0, count);
            }
            return JsonData.Read(Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { _stopped = true; throw new StopTrial("http-timeout"); }
        catch (Exception) { _stopped = true; throw; }
        finally { metric.Milliseconds = time.ElapsedMilliseconds; }
    }

    public void Dispose() { _stopped = true; _public.Dispose(); _session.Dispose(); }
}
