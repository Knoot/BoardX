using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BoardX.SSAuthResearch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.SSCountryPivotResearch;

internal static class PivotPlan
{
    internal static RequestPlan Claim(string directory, int pid, Guid module, string hash, DateTimeOffset now)
    {
        var claim = Path.Combine(directory, "claim.json");
        File.Move(Path.Combine(directory, "request.json"), claim);
        using var reader = new StreamReader(claim);
        var buffer = new char[1025];
        var count = reader.ReadBlock(buffer, 0, buffer.Length);
        if (count == buffer.Length) throw new StopTrial("request-too-large");
        return Read(new string(buffer, 0, count), pid, module, hash, now);
    }

    internal static RequestPlan Read(string json, int pid, Guid module, string hash, DateTimeOffset now)
    {
        var manifest = JsonData.Read(json);
        if ((string?)manifest["operation"] != "CountryPivotMetadata" || (string?)manifest["selection"] != "WakeUpCountry")
            throw new StopTrial("invalid-pivot-plan");
        // Reuse the proven outer manifest validation, including the exact shape and provenance checks.
        manifest["operation"] = "VerifyOwnScore";
        manifest["selection"] = "RankedStandard";
        return RequestPlan.Read(manifest.ToString(Formatting.None), pid, module, hash, now);
    }
}

internal enum Query { Auth, Q1, Q2, Q3 }

internal sealed class Metric(Query query, int? page, int? limit, string? pivot)
{
    public string Question { get; } = query.ToString();
    public int? RequestedPage { get; } = page;
    public int? RequestedLimit { get; } = limit;
    public string? Pivot { get; } = pivot;
    public int? Status { get; set; }
    public int? Rows { get; set; }
    public long Milliseconds { get; set; }
    public int Bytes { get; set; }
    public double? RetryAfterSeconds { get; set; }
}

internal sealed class PivotTransport : IDisposable
{
    internal const int MaxBytes = 2 * 1024 * 1024;
    private const string Origin = "https://scoresaber.com";
    private const string ScoresPath = "/api/v2/leaderboards/hash/8a1df046ce6737d7199676990fc19b78e067a3eb/SoloStandard/9/scores"
        + "?page=1&limit=";
    private const string Common = "&sort=score&sortDirection=desc&realmId=1&includePlayerScore=true&scope=country";
    private readonly HttpClient _http;
    private readonly TimeSpan _timeLimit;
    private int _next;
    private bool _closed;
    private Session? _session;
    internal List<Metric> Metrics { get; } = new();

    internal PivotTransport(HttpMessageHandler? testHandler = null, TimeSpan? testTimeout = null)
    {
        _http = new HttpClient(testHandler ?? CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("BoardX.SSCountryPivotResearch/0.0.1");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        _http.DefaultRequestHeaders.ConnectionClose = true;
        _timeLimit = testTimeout ?? TimeSpan.FromSeconds(10);
    }

    internal static HttpClientHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false, UseDefaultCredentials = false, UseCookies = false, UseProxy = false
    };

    internal async Task AuthenticateAsync(string owner, string name, string proof, FriendsSnapshot snapshot, CancellationToken token)
    {
        if (!JsonData.IsId(owner) || string.IsNullOrWhiteSpace(proof) || proof.Length > 8192 || name.Length > 128)
            throw new StopTrial("auth-plan-mismatch");
        try
        {
            var payload = JsonConvert.SerializeObject(new { at = 0, playerId = owner, nonce = proof, friends = snapshot.Csv, name });
            _session = new Session(await SendAsync(Query.Auth, HttpMethod.Post, "/api/v2/game/auth", payload, null, token));
        }
        catch (Exception) { Close(); throw; }
    }

    internal async Task<JObject> ScoresAsync(Query query, CancellationToken token)
    {
        var size = query switch { Query.Q1 => "100", Query.Q2 => "9", Query.Q3 => "18", _ => throw new StopTrial("request-outside-matrix") };
        var session = _session ?? throw new StopTrial("session-unavailable");
        try
        {
            return await SendAsync(query, HttpMethod.Get,
                ScoresPath + size + Common + (query == Query.Q1 ? "" : "&pivot=player"), null, session, token);
        }
        finally { if (query == Query.Q3) Close(); }
    }

    private async Task<JObject> SendAsync(Query query, HttpMethod method, string path, string? payload, Session? session,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_closed || (int)query != _next) throw new StopTrial("request-outside-matrix");
        _next++;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_timeLimit);
        using var request = new HttpRequestMessage(method, new Uri(Origin + path, UriKind.Absolute));
        if (payload != null) request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        if (session != null)
        {
            request.Headers.Add("x-session-id", session.Id);
            request.Headers.Add("x-session-key", session.Key);
        }
        var metric = query switch
        {
            Query.Q1 => new Metric(query, 1, 100, null), Query.Q2 => new Metric(query, 1, 9, "player"),
            Query.Q3 => new Metric(query, 1, 18, "player"), _ => new Metric(query, null, null, null)
        };
        Metrics.Add(metric);
        var watch = Stopwatch.StartNew();
        try
        {
            using var reply = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            metric.Status = (int)reply.StatusCode;
            if (metric.Status == 429)
                metric.RetryAfterSeconds = Math.Max(0, (reply.Headers.RetryAfter?.Delta
                    ?? reply.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(30)).TotalSeconds);
            if (metric.Status is >= 300 and < 400) throw new StopTrial("redirect-rejected");
            if (!reply.IsSuccessStatusCode) throw new StopTrial("http-refused");
            if (reply.Content.Headers.ContentLength > MaxBytes) throw new StopTrial("response-cap");
            using var stream = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var body = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false);
                if (read == 0) break;
                metric.Bytes += read;
                if (metric.Bytes > MaxBytes) throw new StopTrial("response-cap");
                body.Write(buffer, 0, read);
            }
            deadline.Token.ThrowIfCancellationRequested();
            var result = JsonData.Read(Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length));
            metric.Rows = (result["data"] as JArray)?.Count;
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { Close(); throw new StopTrial("http-timeout"); }
        catch (Exception) { Close(); throw; }
        finally { metric.Milliseconds = watch.ElapsedMilliseconds; }
    }

    internal void Close() { _closed = true; _session = null; }
    public void Dispose() { Close(); _http.Dispose(); }
}
