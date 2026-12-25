using System.Net;
using BoardX.SSAuthResearch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

const string owner = "10000000000000001";
const string friend = "10000000000000002";
const string marker = "SYNTHETIC_PRIVATE_MARKER";
var passed = 0;

using (var handler = ResearchHttp.CreateHandler())
    Check(!handler.AllowAutoRedirect && !handler.UseDefaultCredentials && !handler.UseCookies && !handler.UseProxy,
        "handler security defaults");

var now = DateTimeOffset.UtcNow;
var module = Guid.NewGuid();
var run = Guid.NewGuid();
var moduleHash = new string('A', 64);
var plan = new JObject { ["runId"] = run.ToString("N"), ["pid"] = 42, ["gameVersion"] = "1.44.1",
    ["operation"] = "VerifyOwnScore", ["selection"] = "RankedStandard", ["researchMvid"] = module.ToString(),
    ["researchSha256"] = moduleHash, ["expiresUtc"] = now.AddMinutes(10).ToString("O") };
Check(RequestPlan.Read(plan.ToString(), 42, module, moduleHash, now).RunId == run, "manifest matches");
foreach (var altered in new[] { ("pid", new JValue(99)), ("gameVersion", new JValue("1.40.8")),
    ("expiresUtc", new JValue(now.AddSeconds(-1).ToString("O"))), ("realm", new JValue(1)),
    ("researchSha256", new JValue(marker)), ("operation", new JValue("Retry")), ("selection", new JValue("https://bad.invalid")) })
{
    var invalid = (JObject)plan.DeepClone();
    invalid[altered.Item1] = altered.Item2;
    await Reject(() => Task.FromResult(RequestPlan.Read(invalid.ToString(), 42, module, moduleHash, now)), "invalid-or-expired-request");
}

var directory = Directory.CreateTempSubdirectory("boardx-ss-claim-");
try
{
    File.WriteAllText(Path.Combine(directory.FullName, "request.json"), plan.ToString());
    Check(RequestPlan.Claim(directory.FullName, 42, module, moduleHash, now).RunId == run, "atomic claim");
    File.WriteAllText(Path.Combine(directory.FullName, "request.json"), plan.ToString());
    try { RequestPlan.Claim(directory.FullName, 42, module, moduleHash, now); Check(false, "duplicate claim accepted"); }
    catch (IOException) { Check(true, "duplicate claim"); }
}
finally { directory.Delete(true); }

await Reject(() => Task.FromResult(new ControlMap("https://bad.invalid", 9, 1, 1)), "invalid-control-map");
await Reject(() => Task.FromResult(new ControlMap(Fixtures.Map, 2, 1, 1)), "invalid-control-map");
await Reject(() => Task.FromResult(new FriendsSnapshot(owner, [friend], [owner])), "friends-provider-mismatch");
await Reject(() => Task.FromResult(new FriendsSnapshot(owner, [friend], [])), "friends-provider-mismatch");
await Reject(() => Task.FromResult(new FriendsSnapshot(owner, [friend, friend], [friend, friend])), "friends-provider-mismatch");
Check(Snapshot([friend]).Csv == friend, "original CSV");

using (var mock = new Scenario())
{
    await Reject(() => mock.Trial.ValidateAsync(false, "name", default), "trial-not-armed");
    Check(mock.Allowlist.Count == 0 && mock.Trial.ProofCalls == 0, "inactive has no send");
    await mock.Trial.PrepareAsync(default);
    await Reject(() => mock.Trial.ValidateAsync(false, "name", default), "trial-not-armed");
    Check(mock.Allowlist.Count == 2 && mock.Trial.ProofCalls == 0, "unconfirmed readiness has no auth");
    await mock.Trial.ValidateAsync(true, "name", default);
    await mock.Trial.CompareAsync(default);
    Check(mock.Trial.ExchangeAccepted && mock.Trial.ViewerRank == 23 && mock.Trial.FriendsStableAfter == true, "exact viewer and cleanup compare");
    Check(mock.Trial.ProofCalls == 1 && mock.Allowlist.Count == 4, "budget");
    await Reject(() => mock.Trial.ValidateAsync(true, "name", default), "trial-not-armed");
    var result = JsonConvert.SerializeObject(new { mock.Http.Auth, mock.Http.Viewer, mock.Trial.FriendsCount, mock.Trial.ViewerRank });
    Check(!result.Contains(marker) && !result.Contains(owner) && !result.Contains(friend) && !result.Contains(Fixtures.Session), "metric redaction");
}

foreach (var code in new[] { 302, 401, 403, 429, 500 })
{
    using var mock = new Scenario(authCode: code);
    await mock.Trial.PrepareAsync(default);
    await Reject(() => mock.Trial.ValidateAsync(true, "name", default), code == 302 ? "redirect-rejected" : "http-refused");
    Check(mock.Http.Auth?.Status == code && mock.Trial.ProofCalls == 1 && mock.Http.Viewer == null && !mock.Trial.ExchangeAccepted, "auth fail closed");
    if (code == 429) Check(mock.Http.Auth?.RetryAfterSeconds == 30, "fallback cooldown");
}
foreach (var invalid in new[] { "{}", "{\"key\":\"" + marker + "\"}", "{\"sessionId\":\"bad\",\"key\":\"x\"}" })
{
    using var mock = new Scenario(authBody: invalid);
    await mock.Trial.PrepareAsync(default);
    await Reject(() => mock.Trial.ValidateAsync(true, "name", default), "invalid-game-session");
    Check(mock.Http.Viewer == null && !mock.Trial.ExchangeAccepted, "no auth from incomplete data");
}
foreach (var field in new[] { "modifiedScore", "id", "rank", "player" })
{
    using var mock = new Scenario(viewerBody: ViewerWith(field));
    await mock.Trial.PrepareAsync(default);
    await Reject(() => mock.Trial.ValidateAsync(true, "name", default), "viewer-reference-mismatch");
    Check(mock.Trial.ExchangeAccepted && mock.Trial.ViewerRank == null, "2xx distinct from verified viewer");
}
using (var mock = new Scenario(viewerBody: "{\"playerScore\":null}"))
{
    await mock.Trial.PrepareAsync(default);
    await Reject(() => mock.Trial.ValidateAsync(true, "name", default), "player-score-absent");
}
using (var mock = new Scenario(authBody: "{invalid"))
{
    await mock.Trial.PrepareAsync(default);
    try { await mock.Trial.ValidateAsync(true, "name", default); Check(false, "malformed JSON accepted"); }
    catch (Newtonsoft.Json.JsonException) { Check(mock.Http.Viewer == null, "malformed auth closed"); }
}
using (var mock = new Scenario(viewerBody: new string('a', ResearchHttp.MaxBytes + 1)))
{
    await mock.Trial.PrepareAsync(default);
    await Reject(() => mock.Trial.ValidateAsync(true, "name", default), "response-cap");
    Check(mock.Trial.ViewerRank == null, "no over-cap viewer");
}
using (var mock = new Scenario())
{
    await mock.Trial.PrepareAsync(default);
    mock.Owner = "10000000000000003";
    await Reject(() => mock.Trial.ValidateAsync(true, "name", default), "owner-or-menu-changed");
    Check(mock.Trial.ProofCalls == 0 && mock.Http.Auth == null, "owner mismatch blocked before proof");
}
using (var mock = new Scenario())
{
    await mock.Trial.PrepareAsync(default);
    mock.Friends = [Snapshot([friend]), Snapshot([friend]), Snapshot([])];
    await Reject(() => mock.Trial.ValidateAsync(true, "name", default), "friends-changed-before-post");
    Check(mock.Trial.ProofCalls == 1 && mock.Http.Auth == null, "changed membership blocked before post");
}
using (var mock = new Scenario())
using (var cancel = new CancellationTokenSource())
{
    var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    mock.Proof = pending.Task;
    await mock.Trial.PrepareAsync(default);
    var action = mock.Trial.ValidateAsync(true, "name", cancel.Token);
    cancel.Cancel();
    try { await action; Check(false, "late proof accepted"); }
    catch (OperationCanceledException) { Check(!pending.Task.IsCompleted && mock.Http.Auth == null, "caller-only cancellation"); }
    pending.SetResult(marker);
    await Reject(() => mock.Trial.ValidateAsync(true, "name", default), "trial-not-armed");
}

Console.WriteLine(JsonConvert.SerializeObject(new { status = "passed", checks = passed }));

void Check(bool ok, string check)
{
    if (!ok) throw new InvalidOperationException(check);
    ++passed;
}

async Task Reject(Func<Task> action, string reason)
{
    try { await action(); Check(false, "expected rejection " + reason); }
    catch (StopTrial failure) { Check(failure.Message == reason && !failure.Message.Contains(marker), reason); }
}

FriendsSnapshot Snapshot(string[] current) => new(owner, current, current);
string ViewerWith(string field)
{
    var altered = JObject.Parse(Fixtures.Viewer);
    altered["playerScore"]![field] = new JValue(-1);
    return altered.ToString();
}

sealed class Scenario : IDisposable
{
    private const string OwnerId = "10000000000000001";
    private const string FriendId = "10000000000000002";
    private const string Marker = "SYNTHETIC_PRIVATE_MARKER";
    internal readonly List<string> Allowlist = [];
    internal readonly ResearchHttp Http;
    internal readonly Trial Trial;
    internal string Owner = OwnerId;
    internal Task<string> Proof = Task.FromResult(Marker);
    internal FriendsSnapshot[] Friends = [];
    private int _snapshot;

    internal Scenario(int authCode = 200, string? authBody = null, string? viewerBody = null)
    {
        var publicHandler = new Handler((request, body) => Reply(request, body, false));
        var sessionHandler = new Handler((request, body) => Reply(request, body, true));
        Http = new ResearchHttp(publicHandler, sessionHandler);
        Trial = new Trial(Http, () => Owner, (_, _) => Task.FromResult(_snapshot < Friends.Length
            ? Friends[_snapshot++] : new FriendsSnapshot(OwnerId, [FriendId], [FriendId])), () => Proof, TimeSpan.Zero);

        HttpResponseMessage Reply(HttpRequestMessage request, string? body, bool privateClient)
        {
            var url = request.RequestUri!;
            if (url.Scheme != "https" || url.Host != "scoresaber.com" || url.Port != 443
                || request.Headers.Authorization != null || request.Headers.Contains("Cookie")) throw new Exception("invalid destination or defaults");
            var path = url.PathAndQuery;
            Allowlist.Add(path);
            var hasSession = request.Headers.Contains("x-session-id") || request.Headers.Contains("x-session-key");
            if (!privateClient && request.Method == HttpMethod.Get && !hasSession && body == null)
            {
                if (path == $"/api/v2/players/{OwnerId}/scores?page=1&limit=24&sort=top&personalBest=true")
                    return Response(200, Fixtures.Listing);
                if (path == $"/api/v2/players/{OwnerId}/scores/hash/{Fixtures.Map}/SoloStandard/9?realmId=1")
                    return Response(200, Fixtures.Personal);
            }
            if (privateClient && request.Method == HttpMethod.Post && path == "/api/v2/game/auth" && !hasSession && body != null)
            {
                var payload = JObject.Parse(body);
                if (payload.Count != 5 || (string?)payload["playerId"] != OwnerId || (int?)payload["at"] != 0
                    || (string?)payload["friends"] != FriendId || (string?)payload["nonce"] != Marker || (string?)payload["name"] != "name")
                    throw new Exception("unexpected auth payload contract");
                return Response(authCode, authBody ?? Fixtures.Auth);
            }
            if (privateClient && request.Method == HttpMethod.Get && path == Fixtures.Scores && body == null
                && request.Headers.GetValues("x-session-id").Single() == Fixtures.Session
                && request.Headers.GetValues("x-session-key").Single() == Marker)
                return Response(200, viewerBody ?? Fixtures.Viewer);
            throw new Exception("request outside allowlist");
        }
    }

    public void Dispose() => Http.Dispose();
    private static HttpResponseMessage Response(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body) };
}

sealed class Handler(Func<HttpRequestMessage, string?, HttpResponseMessage> reply) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        reply(request, request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
}

static class Fixtures
{
    internal const string Map = "0000000000000000000000000000000000000001";
    internal const string Session = "17f1234c-6651-4a5b-97ed-cb297060e612";
    internal const string Personal = "{\"id\":42,\"modifiedScore\":2468,\"rank\":23,\"player\":{\"id\":\"10000000000000001\"},\"personalBest\":true}";
    internal const string Listing = "{\"data\":[{\"score\":" + Personal + ",\"leaderboard\":{\"id\":44,\"map\":{\"hash\":\"" + Map
        + "\",\"songName\":\"Public Map\"},\"difficulty\":{\"gameMode\":\"SoloStandard\",\"difficulty\":9},\"realm\":{\"realmId\":1,\"leaderboardStatus\":\"RANKED\"}}}]}";
    internal const string Viewer = "{\"playerScore\":" + Personal + ",\"data\":[],\"metadata\":{\"page\":1,\"itemsPerPage\":10}}";
    internal const string Auth = "{\"sessionId\":\"" + Session + "\",\"key\":\"SYNTHETIC_PRIVATE_MARKER\"}";
    internal const string Scores = "/api/v2/leaderboards/hash/" + Map + "/SoloStandard/9/scores?page=1&limit=10&sort=score&sortDirection=desc&realmId=1&includePlayerScore=true";
}
