using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.AuthResearch;

internal sealed class ResearchHttp : IDisposable
{
    private static readonly Uri Origin = new("https://api.beatleader.com/");
    private readonly HttpClient _client;
    private readonly CookieContainer _cookies = new();
    private readonly bool _authenticated;
    private int _sent;
    internal static readonly string[] Controls =
    {
        "/leaderboard/7091e07305aab0e1e85f4c292c97750d138a9e4b/Expert/Standard",
        "/leaderboard/a8587d0c94955b4d3e8bf4a699b16eb94a2b4b8a/Expert/Standard"
    };
    internal const string UserAgent = "BoardX/0.21.4 AuthResearch";
    internal bool HasCookies => _cookies.GetCookies(Origin).Count != 0;

    internal ResearchHttp(bool authenticated, HttpMessageHandler? testHandler = null)
    {
        _authenticated = authenticated;
        _client = new HttpClient(testHandler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = authenticated, CookieContainer = _cookies,
            UseDefaultCredentials = false, UseProxy = false
        }) { Timeout = TimeSpan.FromSeconds(7) };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    internal async Task<(int Code, bool ExpectedRedirect, bool Acceptable)> SignInAsync(string proof, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_authenticated || Interlocked.Exchange(ref _sent, 1) != 0) throw new InvalidOperationException();
        using var form = new FormUrlEncodedContent(new[]
        {
            new System.Collections.Generic.KeyValuePair<string, string>("provider", "steamTicket"),
            new System.Collections.Generic.KeyValuePair<string, string>("ticket", proof),
            new System.Collections.Generic.KeyValuePair<string, string>("returnUrl", "/")
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Origin, "/signin")) { Content = form };
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        var code = (int)response.StatusCode;
        var redirect = code is 302 or 303 && response.Headers.Location is { } location
            && new Uri(Origin, location) == Origin;
        return (code, redirect, response.IsSuccessStatusCode || redirect);
    }

    internal async Task<(int Code, string Body)> ReadAsync(string path, CancellationToken token)
    {
        if (!(Controls.Contains(path, StringComparer.Ordinal) || path == "/user/id" && _authenticated))
            throw new InvalidOperationException();
        using var response = await _client.GetAsync(new Uri(Origin, path), HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode) return ((int)response.StatusCode, "");
        using var input = await response.Content.ReadAsStreamAsync();
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await input.ReadAsync(buffer, 0, buffer.Length, token);
            if (read == 0) break;
            if (bytes.Length + read > 1024 * 1024) throw new InvalidDataException();
            bytes.Write(buffer, 0, read);
        }
        return ((int)response.StatusCode, Encoding.UTF8.GetString(bytes.ToArray()));
    }

    internal static bool MatchesIdentity(string body, string identity) =>
        body.Trim() == identity || body.Trim() == JsonConvert.SerializeObject(identity);

    internal static JObject? Ratings(string path, string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var json = JObject.Parse(body);
        var key = path.Split('/');
        var difficulty = json["difficulty"] as JObject;
        if (!string.Equals((string?)json["song"]?["hash"], key[2], StringComparison.OrdinalIgnoreCase)
            || (string?)difficulty?["difficultyName"] != key[3] || (string?)difficulty?["modeName"] != key[4])
            return null;
        var result = new JObject();
        foreach (var name in new[] { "status", "stars", "techRating", "accRating", "passRating" })
            result[name] = Number(difficulty?[name]);
        var modifiers = new JObject();
        var values = new JObject();
        var modifierRatings = difficulty?["modifiersRating"] as JObject;
        var modifierValues = difficulty?["modifierValues"] as JObject;
        foreach (var prefix in new[] { "ss", "fs", "sf" })
        {
            foreach (var suffix in new[] { "Stars", "TechRating", "AccRating", "PassRating" })
                modifiers[prefix + suffix] = Number(modifierRatings?[prefix + suffix]);
            values[prefix] = Number(modifierValues?[prefix]);
        }
        result["modifierRatings"] = modifiers;
        result["modifierValues"] = values;
        return result;
    }

    private static JToken Number(JToken? value)
    {
        if (value == null) return "missing";
        if (value.Type == JTokenType.Null) return JValue.CreateNull();
        if (value.Type is JTokenType.Integer or JTokenType.Float)
        {
            var number = (double)value;
            if (!double.IsNaN(number) && !double.IsInfinity(number)) return number;
        }
        return "invalid";
    }

    public void Dispose() => _client.Dispose();
}
