using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

internal sealed class ScoreSaberReadQuery
{
    internal ScoreSaberReadQuery(MapContext map, int realm, int page, int limit, LeaderboardScope scope)
    {
        if (realm != map.Modes.ScoreSaber || page < 1 || limit is not (10 or 100)
            || scope is not (LeaderboardScope.Global or LeaderboardScope.Country))
            throw new ProviderException("Unsupported ScoreSaber session read.", unsupported: true);
        Map = map;
        Realm = realm;
        Page = page;
        Limit = limit;
        Path = ScoreSaberProvider.ScoresPath(map, page, limit) + "&includePlayerScore=true";
        if (scope == LeaderboardScope.Country) Path += "&scope=country";
    }

    internal MapContext Map { get; }
    internal int Realm { get; }
    internal int Page { get; }
    internal int Limit { get; }
    internal string Path { get; }

    private ScoreSaberReadQuery(LeaderboardQuery ordinary)
    {
        Ordinary = ordinary;
        Map = ordinary.Map;
        Realm = Map.Modes.ScoreSaber;
        Page = ordinary.PageNumber;
        Limit = ordinary.PageSize;
        Path = ScoreSaberProvider.ScoresPath(ordinary) + "&includePlayerScore=true";
    }

    internal LeaderboardQuery? Ordinary { get; }

    internal static ScoreSaberReadQuery? ForCombined(LeaderboardQuery query, int? activeRealm) =>
        activeRealm == query.Map.Modes.ScoreSaber && query.Provider == RatingProvider.ScoreSaber && query.Map.Mode == "Standard"
        && (query.Selection == LeaderboardScope.Global || query.Selection == LeaderboardScope.Country
            && query.Country is { Length: 2 } code && code.All(c => c is >= 'A' and <= 'Z') && query.PlayerId != null)
            ? new ScoreSaberReadQuery(query) : null;
}

internal sealed class ScoreSaberGameSession(string id, string key)
{
    internal string Id { get; } = id;
    internal string Key { get; } = key;
}

internal sealed class ScoreSaberViewerScore(string id, long modifiedScore, long globalRank)
{
    internal string Id { get; } = id;
    internal long ModifiedScore { get; } = modifiedScore;
    internal long GlobalRank { get; } = globalRank;
}

internal sealed class ScoreSaberSessionTransport : IDisposable
{
    private const string Origin = "https://scoresaber.com";
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly HttpClient _client;
    private readonly ProviderCooldown _cooldown;
    private readonly TimeSpan _timeout;

    internal ScoreSaberSessionTransport(ProviderCooldown cooldown, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _cooldown = cooldown;
        _timeout = timeout ?? TimeSpan.FromSeconds(10);
        _client = new HttpClient(handler ?? CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(LeaderboardHttpTransport.UserAgent);
        _client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    internal static HttpClientHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false, UseProxy = false
    };

    internal async Task<ScoreSaberGameSession> ExchangeAsync(string owner, string name, string proof, ScoreSaberFriendsSnapshot friends,
        DiagnosticJournal? journal, Action sent, CancellationToken token)
    {
        var csv = friends.Csv;
        if (!ScoreSaberFriendsSnapshot.IsId(owner) || !friends.IsFor(owner) || string.IsNullOrWhiteSpace(name) || name.Length > 128
            || string.IsNullOrWhiteSpace(proof) || proof.Length > 8192 || csv.Length > 11000)
            throw new ProviderException("Invalid ScoreSaber exchange input.");
        var payload = new JObject { ["at"] = 0, ["playerId"] = owner, ["nonce"] = proof, ["friends"] = csv, ["name"] = name };
        using var request = new HttpRequestMessage(HttpMethod.Post, Origin + "/api/v2/game/auth")
        {
            Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json")
        };
        var root = await SendAsync(request, "ssGameAuth", 201, journal, token, sent).ConfigureAwait(false);
        var id = root["sessionId"] is JValue { Type: JTokenType.String, Value: string sessionId } ? sessionId : "";
        var key = root["key"] is JValue { Type: JTokenType.String, Value: string sessionKey } ? sessionKey : "";
        if (id.Length != 36 || !Guid.TryParseExact(id, "D", out var guid) || guid == Guid.Empty || key.Length is < 1 or > 1024
            || key.Any(c => c < '!' || c > '~'))
            throw InvalidResponse();
        return new ScoreSaberGameSession(id, key);
    }

    internal async Task<(bool OwnerMismatch, ScoreSaberViewerScore? Score)> ReadViewerAsync(ScoreSaberReadQuery query,
        ScoreSaberGameSession session, string owner, DiagnosticJournal? journal, Action sent, CancellationToken token)
    {
        using var request = ScoresRequest(query.Path, session);
        var root = await SendAsync(request, "ssGuardedScores", 200, journal, token, sent).ConfigureAwait(false);
        var viewer = root["playerScore"];
        if (viewer is JObject score)
        {
            if (score["player"] is not JObject player || player["id"] is not { Type: JTokenType.String or JTokenType.Integer } playerId
                || string.IsNullOrWhiteSpace(playerId.ToString()))
                throw InvalidResponse();
            if (playerId.ToString() != owner) return (true, null);
        }
        else if (viewer is { Type: not JTokenType.Null }) throw InvalidResponse();

        if (root["metadata"] is not JObject metadata || ReadPositiveInt(metadata["page"]) != query.Page
            || ReadPositiveInt(metadata["itemsPerPage"]) != query.Limit || root["data"] is not JArray rows || rows.Count > query.Limit)
            throw InvalidResponse();
        if (viewer is not JObject own) return (false, null);
        var id = ReadId(own["id"]);
        var points = ReadPositiveInt(own["modifiedScore"]);
        var rank = ReadPositiveInt(own["rank"]);
        if (id == null || points == 0 || rank == 0) throw InvalidResponse();
        return (false, new ScoreSaberViewerScore(id, points, rank));
    }

    internal async Task<(LeaderboardPage Page, ScoreRow? Score, string Outcome)> ReadCombinedAsync(
        ScoreSaberReadQuery query, ScoreSaberGameSession session, string owner,
        DiagnosticJournal? journal, Action sent, CancellationToken token)
    {
        var ordinary = query.Ordinary ?? throw new ArgumentException("Expected a combined scores route.", nameof(query));
        using var request = ScoresRequest(query.Path, session);
        const string kind = "ssCombinedScores";
        var mode = journal?.OperationMode ?? BoardRunMode.Off;
        long requestId = 0;
        int? bytes = null;
        double? httpMs = null;
        var root = await SendAsync(request, kind, 200, journal, token, sent, ordinary,
            (id, size, elapsed) => { requestId = id; bytes = size; httpMs = elapsed; }).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var start = Stopwatch.GetTimestamp();
            LeaderboardPage? page = null;
            try
            {
                page = ScoreSaberProvider.Parse(ordinary, root);
                var (score, outcome) = ScoreSaberProvider.ParseViewer(page, root["playerScore"], owner);
                if (mode != BoardRunMode.Off)
                {
                    page.DiagnosticRequest = requestId;
                    page.DiagnosticBytes = bytes;
                    page.DiagnosticHttpMs = httpMs;
                    page.DiagnosticParseMs = DiagnosticJournal.Milliseconds(start);
                }
                return (page, score, outcome);
            }
            finally
            {
                journal?.Record(mode, "deserialize", kind, RatingProvider.ScoreSaber,
                    page?.DiagnosticParseMs ?? DiagnosticJournal.Milliseconds(start), data: new
                    {
                        request = requestId, page = query.Page, pageSize = query.Limit, records = page?.Rows.Count,
                        outcome = page == null ? "deserializeError" : "success"
                    });
            }
        }, token).ConfigureAwait(false);
    }

    internal async Task<MiniEntry[]> ReadProfileFriendsAsync(ScoreSaberGameSession session, PlayerProfileSnapshot player,
        RankingModes modes, ISet<string> members, DiagnosticJournal? journal, Action sent, CancellationToken token)
    {
        const int limit = 100;
        var entries = new JArray();
        var remaining = new HashSet<string>(members);
        for (var page = 1; (page - 1) * limit < members.Count; page++)
        {
            var path = FormattableString.Invariant($"/api/v2/players?{modes.RealmParameter}&pivot=friends&sort=rank&sortDirection=asc&page={page}&limit={limit}");
            using var request = ScoresRequest(path, session);
            var root = await SendAsync(request, "profileFriends", 200, journal, token, sent).ConfigureAwait(false);
            if (root["metadata"] is not JObject meta || meta.Value<int?>("page") != page
                || meta.Value<int?>("itemsPerPage") != limit || meta.Value<int?>("totalItems") is not int total
                || total > members.Count || root["data"] is not JArray data || data.Count > limit)
                throw InvalidResponse();
            foreach (var entry in data)
            {
                if (!remaining.Remove(ScoreJson.Id(entry["id"]))) throw InvalidResponse();
                entries.Add(entry);
            }
            if (page * limit >= total || entries.Count >= 5 && player.GlobalRank > 0
                && entries.Count(row => row["stats"]?.Value<int?>("rank") > player.GlobalRank) >= 2) break;
        }
        return ScoreSaberProfileData.Rankings(new JObject { ["data"] = entries }, modes,
            player.PlayerId, player.GlobalRank ?? 0, members: members);
    }

    internal async Task<ScoreSaberFriends.NetworkPage> ReadFriendsAsync(ScoreSaberGameSession session,
        ScoreSaberMapMetadata map, int page, ISet<string> members, DiagnosticJournal? journal, Action sent, CancellationToken token)
    {
        // Use the session's Steam snapshot. Never put the friend list in a URL.
        const int limit = ScoreSaberFriends.NetworkPageSize;
        var path = ScoreSaberProvider.ScoresPath(map.Map, page, limit) + "&pivot=friends";
        using var request = ScoresRequest(path, session);
        long requestId = 0;
        double elapsed = 0;
        int bytes = 0;
        var root = await SendAsync(request, "friendsPage", 200, journal, token, sent,
            friendsPage: page, measured: (id, size, ms) => { requestId = id; bytes = size; elapsed = ms; }).ConfigureAwait(false);
        var started = Stopwatch.GetTimestamp();
        ScoreSaberFriends.NetworkPage? result = null;
        try
        {
            result = ScoreSaberFriends.Parse(root, page, members, map);
            result.DiagnosticRequest = requestId;
            result.DiagnosticBytes = bytes;
            result.DiagnosticHttpMs = elapsed;
            result.DiagnosticParseMs = DiagnosticJournal.Milliseconds(started);
            return result;
        }
        finally
        {
            journal?.Record(journal.OperationMode, "deserialize", "friendsPage", RatingProvider.ScoreSaber,
                result?.DiagnosticParseMs ?? DiagnosticJournal.Milliseconds(started),
                data: new { request = requestId, records = result?.Rows.Count, page, pageSize = limit,
                    outcome = result == null ? "deserializeError" : "success" });
        }
    }

    private static HttpRequestMessage ScoresRequest(string path, ScoreSaberGameSession session)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Origin + path);
        request.Headers.Add("x-session-id", session.Id);
        request.Headers.Add("x-session-key", session.Key);
        return request;
    }

    private async Task<JObject> SendAsync(HttpRequestMessage request, string kind, int expectedStatus, DiagnosticJournal? journal,
        CancellationToken token, Action sent, LeaderboardQuery? ordinary = null, Action<long, int, double>? measured = null,
        int? friendsPage = null)
    {
        token.ThrowIfCancellationRequested();
        _cooldown.ThrowIfCooling(RatingProvider.ScoreSaber);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_timeout);
        var mode = journal?.OperationMode ?? BoardRunMode.Off;
        var requestId = mode == BoardRunMode.Off ? 0 : journal!.NextId();
        var start = Stopwatch.GetTimestamp();
        var status = 0;
        var bytes = 0;
        var complete = false;
        var outcome = "processingError";
        double? retryAfterMs = null;
        var sentAt = mode == BoardRunMode.Off ? (DateTimeOffset?)null : DateTimeOffset.UtcNow;
        DateTimeOffset? headersAt = null, receivedAt = null;
        try
        {
            journal?.Record(mode, "httpLifecycle", "started", RatingProvider.ScoreSaber, data: new { request = requestId, kind });
            sent();
            using var reply = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (sentAt != null) headersAt = DateTimeOffset.UtcNow;
            status = (int)reply.StatusCode;
            var retryAfter = _cooldown.Observe(RatingProvider.ScoreSaber, reply);
            retryAfterMs = retryAfter?.TotalMilliseconds;
            if (status != expectedStatus)
            {
                outcome = "httpError";
                throw new ProviderException("Unexpected ScoreSaber session HTTP status.", status, retryAfter);
            }
            if (reply.Content.Headers.ContentLength > MaxResponseBytes) throw InvalidResponse();
            using var source = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var body = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var count = await source.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false);
                if (count == 0) break;
                bytes += count;
                if (bytes > MaxResponseBytes) throw InvalidResponse();
                body.Write(buffer, 0, count);
            }
            deadline.Token.ThrowIfCancellationRequested();
            complete = true;
            if (sentAt != null)
            {
                receivedAt = DateTimeOffset.UtcNow;
                measured?.Invoke(requestId, bytes, DiagnosticJournal.Milliseconds(start));
            }
            using var input = new StringReader(StrictUtf8.GetString(body.GetBuffer(), 0, bytes));
            using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None, MaxDepth = 24 };
            var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw InvalidResponse();
            outcome = "success";
            return root;
        }
        catch (OperationCanceledException)
        {
            outcome = token.IsCancellationRequested ? "cancelled" : "timeout";
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            throw new ProviderException("ScoreSaber session request timed out.");
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            outcome = "networkError";
            throw new ProviderException("ScoreSaber session network failure.");
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            throw InvalidResponse();
        }
        finally
        {
            journal?.Record(mode, "httpLifecycle", "finished", RatingProvider.ScoreSaber, data: new { request = requestId, kind });
            if ((ordinary != null || friendsPage != null) && journal?.CurrentActivity is { } activity)
            {
                Interlocked.Exchange(ref activity.LastRequest, requestId);
                activity.LastHttpOutcome = outcome;
            }
            journal?.Record(mode, "http", kind, RatingProvider.ScoreSaber, DiagnosticJournal.Milliseconds(start), bytes,
                data: new { request = requestId, status, outcome, bodyBytesKnown = complete, retryAfterMs, sentAt, headersAt, receivedAt,
                    page = ordinary?.PageNumber ?? friendsPage, pageSize = friendsPage != null ? ScoreSaberFriends.NetworkPageSize : ordinary?.PageSize,
                    scope = friendsPage != null ? "friends" : ordinary?.Scope }, outcome: outcome);
        }
    }

    private static string? ReadId(JToken? value) => value?.Type is JTokenType.String or JTokenType.Integer
        && ScoreSaberFriendsSnapshot.IsId(value.ToString()) ? value.ToString() : null;

    private static long ReadPositiveInt(JToken? value) => value?.Type == JTokenType.Integer
        && long.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static ProviderException InvalidResponse() => new("Invalid ScoreSaber session response.");

    public void Dispose() => _client.Dispose();
}
