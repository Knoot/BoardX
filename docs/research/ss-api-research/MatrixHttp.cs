using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BoardX.SSAuthResearch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.SSApiResearch;

internal enum Query { PersonalGee, PersonalWakeUp, Auth, Global, Country, CountryNext, Friends, CountryPivot, ExplicitCountry, Legacy }

internal static class MatrixPlan
{
    internal static RequestPlan Claim(string directory, int pid, Guid mvid, string sha, DateTimeOffset now)
    {
        var claim = Path.Combine(directory, "claim.json");
        File.Move(Path.Combine(directory, "request.json"), claim);
        using var reader = new StreamReader(claim);
        var buffer = new char[1025];
        var count = reader.ReadBlock(buffer, 0, buffer.Length);
        if (count == buffer.Length) throw new StopTrial("request-too-large");
        return Read(new string(buffer, 0, count), pid, mvid, sha, now);
    }

    internal static RequestPlan Read(string text, int pid, Guid mvid, string sha, DateTimeOffset now)
    {
        var json = JsonData.Read(text);
        if ((string?)json["operation"] != "ScopedRankMatrix" || (string?)json["selection"] != "GeeAndWakeUp")
            throw new StopTrial("invalid-matrix-plan");
        json["operation"] = "VerifyOwnScore";
        json["selection"] = "RankedStandard";
        return RequestPlan.Read(json.ToString(Formatting.None), pid, mvid, sha, now);
    }
}

internal sealed class Metric(Query query, string? map, string? scope, string? pivot, int? page, int? limit)
{
    public string Question { get; } = query.ToString();
    public string? Map { get; } = map;
    public string? Scope { get; } = scope;
    public string? Pivot { get; } = pivot;
    public int? Page { get; } = page;
    public int? Limit { get; } = limit;
    public int? Status { get; set; }
    public int? Rows { get; set; }
    public long Milliseconds { get; set; }
    public int Bytes { get; set; }
    public double? RetryAfterSeconds { get; set; }
}

internal sealed class MatrixHttp : IDisposable
{
    private const string Origin = "https://scoresaber.com";
    internal static readonly ControlMap Gee = new("bf6650ecd26f885fc78efe56fd29468796bc0b35", 5, 1, 841160, "Gee");
    internal static readonly ControlMap WakeUp = new("8a1df046ce6737d7199676990fc19b78e067a3eb", 9, 1, 283461, "WAKE UP");
    internal const int WakeUpMaxScore = 1024995;
    private readonly HttpClient _public;
    private readonly HttpClient _private;
    private readonly HashSet<Query> _spent = new();
    private bool _closed;
    private int _authorizedGets;
    internal List<Metric> Metrics { get; } = new();

    internal MatrixHttp(HttpMessageHandler? publicHandler = null, HttpMessageHandler? privateHandler = null)
    { _public = MakeClient(publicHandler); _private = MakeClient(privateHandler); }

    private static HttpClient MakeClient(HttpMessageHandler? handler)
    {
        var client = new HttpClient(handler ?? ResearchHttp.CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BoardX.SSApiResearch/0.0.2");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.ConnectionClose = true;
        return client;
    }

    internal async Task<JObject> PersonalAsync(Query query, string owner, CancellationToken token)
    {
        if (!JsonData.IsId(owner) || query is not (Query.PersonalGee or Query.PersonalWakeUp)) throw new StopTrial("public-plan-mismatch");
        var map = query == Query.PersonalGee ? Gee : WakeUp;
        return (await SendAsync(_public, new Metric(query, map.Description, null, null, null, null), query, HttpMethod.Get,
            $"/api/v2/players/{owner}/scores/hash/{map.Segment}?{map.RealmQuery}", null, null, token))!;
    }

    internal async Task<Session> AuthAsync(string owner, string name, string proof, FriendsSnapshot friends, CancellationToken token)
    {
        if (!JsonData.IsId(owner) || string.IsNullOrWhiteSpace(proof) || proof.Length > 8192 || name.Length > 128
            || !_spent.Contains(Query.PersonalGee) || !_spent.Contains(Query.PersonalWakeUp)) throw new StopTrial("auth-plan-mismatch");
        var payload = JsonConvert.SerializeObject(new { at = 0, playerId = owner, nonce = proof, friends = friends.Csv, name });
        return new Session((await SendAsync(_private, new Metric(Query.Auth, null, null, null, null, null), Query.Auth,
            HttpMethod.Post, "/api/v2/game/auth", payload, null, token))!);
    }

    internal Task<JObject?> ScoresAsync(Query query, Session session, string country, CancellationToken token)
    {
        if (!_spent.Contains(Query.Auth) || _authorizedGets >= 6
            || query is not (Query.Global or Query.Country or Query.CountryNext or Query.Friends or Query.CountryPivot or Query.ExplicitCountry)
            || query == Query.ExplicitCountry && !RankEvidence.ValidCountry(country)) throw new StopTrial("scores-plan-mismatch");
        var map = query == Query.Friends ? WakeUp : Gee;
        var page = query == Query.CountryNext ? 2 : 1;
        var size = query == Query.CountryPivot ? 10 : 100;
        var scope = query == Query.ExplicitCountry ? country : query is Query.Country or Query.CountryNext or Query.CountryPivot ? "country" : null;
        var pivot = query == Query.CountryPivot ? "player" : query == Query.Friends ? "friends" : null;
        var path = FormattableString.Invariant($"/api/v2/leaderboards/hash/{map.Segment}/scores?page={page}&limit={size}&sort=score&sortDirection=desc&{map.RealmQuery}&includePlayerScore=true");
        if (scope != null) path += "&scope=" + scope;
        if (pivot != null) path += "&pivot=" + pivot;
        // Do not persist the owner's country code in metrics.
        return SendAsync(_private, new Metric(query, map.Description, query == Query.ExplicitCountry ? "country-code" : scope,
            pivot, page, size), query, HttpMethod.Get, path, null, session, token);
    }

    internal async Task<JObject> LegacyAsync(string owner, FriendsSnapshot friends, CancellationToken token)
    {
        if (!_spent.Contains(Query.Friends) || friends.Count > 11 || !JsonData.IsId(owner)) throw new StopTrial("legacy-plan-mismatch");
        var filter = string.Join(",", (friends.Csv + "," + owner).Split(',').Where(JsonData.IsId)
            .Select(ulong.Parse).Distinct().OrderBy(id => id));
        return (await SendAsync(_public, new Metric(Query.Legacy, WakeUp.Description, "friends-filter", null, 1, 12),
            Query.Legacy, HttpMethod.Get, $"/api/v1/leaderboard/by-id/{WakeUp.Leaderboard}/scores?withMetadata=true&page=1&friends={filter}",
            null, null, token))!;
    }

    private async Task<JObject?> SendAsync(HttpClient client, Metric metric, Query query, HttpMethod method, string path,
        string? payload, Session? session, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_closed || !_spent.Add(query)) throw new StopTrial("request-budget-or-closed");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(method, new Uri(Origin + path, UriKind.Absolute));
        if (payload != null) request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        if (session != null)
        {
            request.Headers.Add("x-session-id", session.Id);
            request.Headers.Add("x-session-key", session.Key);
            _authorizedGets++;
        }
        Metrics.Add(metric);
        var elapsed = Stopwatch.StartNew();
        try
        {
            using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            metric.Status = (int)reply.StatusCode;
            if (metric.Status == 429)
                metric.RetryAfterSeconds = Math.Max(0, (reply.Headers.RetryAfter?.Delta
                    ?? reply.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(30)).TotalSeconds);
            if (query == Query.CountryPivot && metric.Status is 400 or 404) return null;
            if (metric.Status is >= 300 and < 400) throw new StopTrial("redirect-rejected");
            if (!reply.IsSuccessStatusCode) throw new StopTrial("http-refused");
            if (reply.Content.Headers.ContentLength > ResearchHttp.MaxBytes) throw new StopTrial("response-cap");
            using var source = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var count = await source.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false);
                if (count == 0) break;
                metric.Bytes += count;
                if (metric.Bytes > ResearchHttp.MaxBytes) throw new StopTrial("response-cap");
                bytes.Write(buffer, 0, count);
            }
            var json = JsonData.Read(Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length));
            metric.Rows = (json[query == Query.Legacy ? "scores" : "data"] as JArray)?.Count;
            return json;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { _closed = true; throw new StopTrial("http-timeout"); }
        catch (Exception) { _closed = true; throw; }
        finally { metric.Milliseconds = elapsed.ElapsedMilliseconds; }
    }

    public void Dispose() { _closed = true; _public.Dispose(); _private.Dispose(); }
}
