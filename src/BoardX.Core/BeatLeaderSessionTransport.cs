using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace BoardX.Core;

internal sealed class BeatLeaderSessionTransport : IDisposable
{
    private static readonly Uri Origin = new("https://api.beatleader.com/");
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _client;
    private readonly ProviderCooldown _cooldown;
    internal Func<DiagnosticJournal?>? Journal { get; set; }

    internal BeatLeaderSessionTransport(ProviderCooldown cooldown, Func<CookieContainer, HttpMessageHandler>? createHandler = null)
    {
        _cooldown = cooldown;
        _client = new HttpClient(createHandler?.Invoke(_cookies) ?? new HttpClientHandler
        {
            CookieContainer = _cookies, AllowAutoRedirect = false, UseDefaultCredentials = false, UseProxy = false
        }) { Timeout = TimeSpan.FromSeconds(7), MaxResponseContentBufferSize = 1024 * 1024 };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(LeaderboardHttpTransport.UserAgent);
    }

    internal bool HasCookies => _cookies.GetCookies(Origin).Count > 0;

    internal async Task<bool> SignInAsync(string proof, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Origin, "signin"))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["provider"] = "steamTicket", ["ticket"] = proof, ["returnUrl"] = "/"
            })
        };
        using var response = await SendAsync(request, token, "authSignIn", beforeSend: () => SignInRequests++);
        var code = (int)response.StatusCode;
        if (response.IsSuccessStatusCode) return true;
        if (code is 302 or 303 && response.Headers.Location is { } location
            && Uri.TryCreate(Origin, location, out var redirect) && redirect == Origin) return true;
        if (code is 408 or 429 || code >= 500) throw new ProviderException("BL signin temporarily unavailable.", code);
        return false;
    }

    internal int SignInRequests { get; private set; }

    internal Task<(int Code, string Body)> ReadIdentityAsync(CancellationToken token) => ReadAsync("user/id", token, "authIdentity");

    internal Task<(int Code, string Body)> ReadRatingsAsync(RatingMapKey key, CancellationToken token)
    {
        if (key.Provider != RatingProvider.BeatLeader) throw new ArgumentException(nameof(key));
        var map = key.Map;
        return ReadAsync("leaderboard/" + map.Hash + "/" + Segment(map.Difficulty) + "/" + Segment(map.Mode), token, "authRatings");
    }

    internal Task<(int Code, string Body)> ReadNativeRatingsAsync(RatingMapKey key, CancellationToken token)
    {
        if (key.Provider != RatingProvider.BeatLeader) throw new ArgumentException(nameof(key));
        return ReadAsync(RestRatingMetadataProvider.BeatLeaderHashRoute + key.Map.Hash, token, "authNativeRatings");
    }

    internal Task<(int Code, string Body)> ReadMiniAsync(PlayerProfileSnapshot player, RankingModes modes, CancellationToken token) =>
        ReadAsync(BeatLeaderProfileData.MiniPath(player, modes, true), token, "profileRankings");

    internal Task<(int Code, string Body)> ReadFollowingAsync(CancellationToken token) =>
        ReadAsync("user/modinterface", token, "authFollowing");

    internal async Task<int> SetFollowingAsync(string target, bool follow, CancellationToken token)
    {
        using var request = new HttpRequestMessage(follow ? HttpMethod.Post : HttpMethod.Delete,
            new Uri(Origin, "user/friend?playerId=" + Uri.EscapeDataString(target)));
        using var response = await SendAsync(request, token, follow ? "authFollow" : "authUnfollow");
        return (int)response.StatusCode;
    }

    private static string Segment(string value) => value is "." or ".." || value.Contains('/') || value.Contains('\\') || value.Contains('%')
        ? throw new ArgumentException("Invalid path segment.") : Uri.EscapeDataString(value);

    private async Task<(int Code, string Body)> ReadAsync(string path, CancellationToken token, string kind)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Origin, path));
        using var response = await SendAsync(request, token, kind);
        return ((int)response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : "");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token, string kind, Action? beforeSend = null)
    {
        token.ThrowIfCancellationRequested();
        _cooldown.ThrowIfCooling(RatingProvider.BeatLeader);
        beforeSend?.Invoke();
        var journal = Journal?.Invoke();
        var mode = journal?.OperationMode ?? BoardRunMode.Off;
        if (mode == BoardRunMode.Off)
        {
            var result = await _client.SendAsync(request, token).ConfigureAwait(false);
            _cooldown.Observe(RatingProvider.BeatLeader, result);
            return result;
        }
        var id = journal!.NextId();
        var started = Stopwatch.GetTimestamp();
        var status = 0;
        long? contentLength = null;
        var outcome = "processingError";
        journal.Record(mode, "httpLifecycle", "started", RatingProvider.BeatLeader, data: new { request = id, kind });
        try
        {
            var response = await _client.SendAsync(request, token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            contentLength = response.Content?.Headers.ContentLength;
            outcome = response.IsSuccessStatusCode || kind == "authSignIn" && status is 302 or 303 ? "success" : "httpError";
            _cooldown.Observe(RatingProvider.BeatLeader, response);
            return response;
        }
        catch (OperationCanceledException) { outcome = token.IsCancellationRequested ? "cancelled" : "timeout"; throw; }
        catch (Exception error) when (error is HttpRequestException or IOException) { outcome = "networkError"; throw; }
        finally
        {
            journal.Record(mode, "http", kind, RatingProvider.BeatLeader, DiagnosticJournal.Milliseconds(started),
                data: new { request = id, status, outcome, contentLength, bodyBytesKnown = false }, outcome: outcome);
        }
    }

    internal static bool MatchesIdentity(string body, string identity) =>
        body.Trim() == identity || body.Trim() == JsonConvert.SerializeObject(identity);

    public void Dispose() => _client.Dispose();
}
