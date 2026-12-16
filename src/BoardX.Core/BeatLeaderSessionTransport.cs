using System;
using System.Collections.Generic;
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
        using var response = await SendAsync(request, token, beforeSend: () => SignInRequests++);
        var code = (int)response.StatusCode;
        if (response.IsSuccessStatusCode) return true;
        if (code is 302 or 303 && response.Headers.Location is { } location
            && Uri.TryCreate(Origin, location, out var redirect) && redirect == Origin) return true;
        if (code is 408 or 429 || code >= 500) throw new ProviderException("BL signin temporarily unavailable.", code);
        return false;
    }

    internal int SignInRequests { get; private set; }

    internal Task<(int Code, string Body)> ReadIdentityAsync(CancellationToken token) => ReadAsync("user/id", token);

    internal Task<(int Code, string Body)> ReadRatingsAsync(RatingMapKey key, CancellationToken token)
    {
        if (key.Provider != RatingProvider.BeatLeader) throw new ArgumentException(nameof(key));
        var map = key.Map;
        return ReadAsync("leaderboard/" + map.Hash + "/" + Segment(map.Difficulty) + "/" + Segment(map.Mode), token);
    }

    internal Task<(int Code, string Body)> ReadNativeRatingsAsync(RatingMapKey key, CancellationToken token)
    {
        if (key.Provider != RatingProvider.BeatLeader) throw new ArgumentException(nameof(key));
        return ReadAsync(RestRatingMetadataProvider.BeatLeaderHashRoute + key.Map.Hash, token);
    }

    private static string Segment(string value) => value is "." or ".." || value.Contains('/') || value.Contains('\\') || value.Contains('%')
        ? throw new ArgumentException("Invalid path segment.") : Uri.EscapeDataString(value);

    private async Task<(int Code, string Body)> ReadAsync(string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Origin, path));
        using var response = await SendAsync(request, token);
        return ((int)response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : "");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token, Action? beforeSend = null)
    {
        token.ThrowIfCancellationRequested();
        _cooldown.ThrowIfCooling(RatingProvider.BeatLeader);
        beforeSend?.Invoke();
        var response = await _client.SendAsync(request, token).ConfigureAwait(false);
        _cooldown.Observe(RatingProvider.BeatLeader, response);
        return response;
    }

    internal static bool MatchesIdentity(string body, string identity) =>
        body.Trim() == identity || body.Trim() == JsonConvert.SerializeObject(identity);

    public void Dispose() => _client.Dispose();
}
