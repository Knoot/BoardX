using System.Net;
using BoardX.SSApiResearch;
using BoardX.SSAuthResearch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

const string Owner = "90000000000000001";
const string A = "90000000000000002";
const string B = "90000000000000003";
const string Marker = "SYNTHETIC_SECRET";
const string SessionId = "62217ef3-786a-4be7-8a7d-2508db20e719";
var self = Score(Owner, 41, 600000, 158);
var a = Score(A, 42, 700000, 90);
var b = Score(B, 43, 400000, 260);
var friends = new FriendsSnapshot(Owner, [A, B], [A, B, "0"]);
var checks = 0;

foreach (var (ordinal, visual, block) in new[] { (1, 1, 1), (10, 1, 1), (11, 2, 1), (100, 10, 1), (101, 11, 2) })
    Check(RankEvidence.PageOf(ordinal, 10) == visual && RankEvidence.PageOf(ordinal, 100) == block, "page boundaries");
Check(RankEvidence.Meaning(158, 2, 158) == "Global" && RankEvidence.Meaning(158, 2, 2) == "Scoped", "different ranks");
Check(RankEvidence.Meaning(2, 2, 2) == "Ambiguous" && RankEvidence.Meaning(158, null, 158) == "Ambiguous", "ambiguous ranks");
var scoped = new Block(Page(1, 100, 3, [a, self, b], self), 1, 100, country: "US");
Check(scoped.Ordinal(new(self)) == 2 && scoped.Rows[1].Rank == 158, "raw and ordinal");
Check((string?)JObject.FromObject(RankEvidence.Pivot(new Block(Page(1, 10, 3, [a, self, b], self), 1, 10, pivot: true),
    scoped, null, new(self)))["verdict"] == "AlignedOrdinaryPage", "aligned pivot");
Check((string?)JObject.FromObject(RankEvidence.Pivot(new Block(Page(1, 10, 3, [self, b], self), 1, 10, pivot: true),
    scoped, null, new(self)))["verdict"] == "WindowNotOrdinaryPage", "centered window");
Check(new Block(Page(1, 100, 1, [b], null), 1, 100).Ordinal(new(self)) == null, "own row absent");
Check(new Block(Page(1, 100, 2, [a, Score(B, 43, 700000, 90)], self), 1, 100).Ties, "ties flagged");
await Reject(() => Task.FromResult(new Block(Page(1, 100, 3, [a, b], self), 1, 100)), "invalid-pagination");
await Reject(() => Task.FromResult(new Block(Page(1, 100, 3, [a, b, self], self), 1, 100)), "invalid-rows-order-or-filter");
await Reject(() => Task.FromResult(new Block(Page(1, 100, 2, [a, a], self), 1, 100)), "invalid-rows-order-or-filter");
await Reject(() => Task.FromResult(new Block(Page(1, 100, 3, [a, self, b], self), 1, 100, country: "CA")), "invalid-rows-order-or-filter");
await Reject(() => Task.FromResult(new Block(Page(1, 100, 1, [self], null), 1, 100)).ContinueWith(task =>
    task.Result.VerifyViewer(new(self), true), TaskContinuationOptions.ExecuteSynchronously), "missing-viewer");
await Reject(() => Task.Run(() => scoped.VerifyViewer(new(a), true)), "viewer-mismatch");

var now = DateTimeOffset.UtcNow;
var module = Guid.NewGuid();
var hash = new string('A', 64);
var manifest = new JObject { ["operation"] = "ScopedRankMatrix", ["selection"] = "GeeAndWakeUp", ["gameVersion"] = "1.44.1",
    ["pid"] = 45, ["researchMvid"] = module.ToString(), ["researchSha256"] = hash, ["expiresUtc"] = now.AddMinutes(10).ToString("O"),
    ["runId"] = Guid.NewGuid().ToString("N") };
Check(MatrixPlan.Read(manifest.ToString(), 45, module, hash, now).Until > now, "strict manifest");
await Reject(() => Task.FromResult(MatrixPlan.Read(manifest.ToString(), 45, module, hash, now.AddMinutes(11))), "invalid-or-expired-request");
await Reject(() => Task.FromResult(MatrixPlan.Read(manifest.ToString().Replace("GeeAndWakeUp", "OtherMap"), 45, module, hash, now)), "invalid-matrix-plan");
var directory = Directory.CreateTempSubdirectory("boardx-ss-matrix-");
var path = Path.Combine(directory.FullName, "request.json");
try
{
    File.WriteAllText(path, manifest.ToString());
    MatrixPlan.Claim(directory.FullName, 45, module, hash, now);
    File.WriteAllText(path, manifest.ToString());
    try { MatrixPlan.Claim(directory.FullName, 45, module, hash, now); Check(false, "duplicate accepted"); }
    catch (IOException) { Check(true, "duplicate refused"); }
}
finally { File.Delete(path); File.Delete(Path.Combine(directory.FullName, "claim.json")); directory.Delete(); }

using (var http = Http())
{
    var trial = new MatrixTrial(http, () => Owner, (_, _) => Task.FromResult(friends), () => Task.FromResult(Marker), TimeSpan.Zero);
    await Reject(() => trial.ValidateAsync(false, "Synthetic", default), "trial-not-armed");
    Check(http.Metrics.Count == 0 && trial.ProofCalls == 0, "closed preflight sends nothing");
    await trial.PrepareAsync(default);
    await trial.ValidateAsync(true, "Synthetic", default);
    await trial.CompareAsync(default);
    var result = JsonConvert.SerializeObject(new { trial.Evidence, http.Metrics });
    Check(trial.ProofCalls == 1 && trial.ExchangeAccepted && trial.FriendsStableAfter == true, "one session and after check");
    Check(http.Metrics.Count == 10 && trial.Evidence.ContainsKey("Q2block2") && trial.Evidence.ContainsKey("Q4"), "all six auth slots");
    Check(!result.Contains(Owner) && !result.Contains(A) && !result.Contains(B) && !result.Contains(SessionId)
        && !result.Contains(Marker), "result contains aggregates only");
    await Reject(() => trial.ValidateAsync(true, "Synthetic", default), "trial-not-armed");
    await Reject(() => http.ScoresAsync(Query.Global, new Session(JObject.Parse(AuthBody())), "US", default), "scores-plan-mismatch");
}
foreach (var (status, reason) in new[] { (302, "redirect-rejected"), (401, "http-refused"), (403, "http-refused"), (429, "http-refused") })
{
    using var http = Http(status);
    var trial = new MatrixTrial(http, () => Owner, (_, _) => Task.FromResult(friends), () => Task.FromResult(Marker), TimeSpan.Zero);
    await trial.PrepareAsync(default);
    await Reject(() => trial.ValidateAsync(true, "Synthetic", default), reason);
    Check(http.Metrics.Count == 3 && !trial.ExchangeAccepted, "failed auth ends matrix");
    await Reject(() => http.ScoresAsync(Query.Global, new Session(JObject.Parse(AuthBody())), "US", default), "request-budget-or-closed");
    if (status == 429) Check(http.Metrics.Last().RetryAfterSeconds == 30, "Retry-After fallback");
}
using (var http = Http())
using (var cancel = new CancellationTokenSource())
{
    var late = new TaskCompletionSource<string>();
    var trial = new MatrixTrial(http, () => Owner, (_, _) => Task.FromResult(friends), () => late.Task, TimeSpan.Zero);
    await trial.PrepareAsync(default);
    var pending = trial.ValidateAsync(true, "Synthetic", cancel.Token);
    cancel.Cancel();
    try { await pending; Check(false, "cancel ignored"); }
    catch (OperationCanceledException) { Check(!late.Task.IsCompleted && http.Metrics.Count == 2, "no POST on cancelled shared task"); }
    late.SetResult(Marker);
}
using (var http = new MatrixHttp(new Stub((_, _) => Task.FromResult(Reply(200, new string('x', ResearchHttp.MaxBytes + 1)))), new Stub((_, _) => throw new Exception("unexpected auth"))))
    await Reject(() => http.PersonalAsync(Query.PersonalGee, Owner, default), "response-cap");
using (var http = new MatrixHttp(new Stub(async (_, token) =>
       { await Task.Delay(Timeout.Infinite, token); return Reply(200, "{}"); }), new Stub((_, _) => throw new Exception("unexpected auth"))))
{
    await Reject(() => http.PersonalAsync(Query.PersonalGee, Owner, default), "http-timeout");
    await Reject(() => http.PersonalAsync(Query.PersonalWakeUp, Owner, default), "request-budget-or-closed");
    Check(http.Metrics.Count == 1, "timed-out client has no retry");
}

Console.WriteLine(JsonConvert.SerializeObject(new { result = "Passed", checks }));

MatrixHttp Http(int status = 201) => new(new Stub((r, t) => Route(r, false, status, t)), new Stub((r, t) => Route(r, true, status, t)));

async Task<HttpResponseMessage> Route(HttpRequestMessage request, bool privateClient, int auth, CancellationToken token)
{
    var uri = request.RequestUri!;
    if (uri.Scheme != "https" || uri.Host != "scoresaber.com" || uri.Port != 443 || request.Headers.Contains("Cookie"))
        throw new Exception("unsafe route");
    if (!privateClient && request.Method == HttpMethod.Get && !request.Headers.Contains("x-session-key"))
    {
        if (uri.AbsolutePath.Contains("/players/" + Owner + "/scores/hash/") && uri.Query == "?realmId=1") return Reply(200, self.ToString());
        if (uri.AbsolutePath == "/api/v1/leaderboard/by-id/283461/scores" && uri.Query.Contains("friends=" + Owner + "," + A + "," + B))
        {
            var legacy = new JObject { ["scores"] = new JArray(new[] { a, self, b }.Select(row =>
            {
                var old = (JObject)row.DeepClone(); old["leaderboardPlayerInfo"] = old["player"]!.DeepClone(); old["multiplier"] = 1;
                return old;
            })), ["metadata"] = new JObject { ["page"] = 1, ["itemsPerPage"] = 12, ["total"] = 3 } };
            return Reply(200, legacy.ToString());
        }
    }
    if (privateClient && request.Method == HttpMethod.Post && uri.PathAndQuery == "/api/v2/game/auth"
        && !request.Headers.Contains("x-session-id"))
    {
        var payload = JObject.Parse(await request.Content!.ReadAsStringAsync(token));
        if (payload.Count != 5 || (string?)payload["nonce"] != Marker || (string?)payload["friends"] != A + "," + B)
            throw new Exception("wrong auth input");
        return Reply(auth, AuthBody());
    }
    if (!privateClient || request.Method != HttpMethod.Get || !uri.AbsolutePath.EndsWith("/scores")
        || !uri.Query.Contains("realmId=1&includePlayerScore=true") || request.Headers.GetValues("x-session-id").Single() != SessionId
        || request.Headers.GetValues("x-session-key").Single() != Marker) throw new Exception("wrong viewer route");
    if (uri.Query.Contains("pivot=friends"))
    {
        if (!uri.AbsolutePath.Contains(MatrixHttp.WakeUp.Hash)) throw new Exception("wrong friends map");
        return Reply(200, Page(1, 100, 3, [a, self, b], self).ToString());
    }
    if (!uri.AbsolutePath.Contains(MatrixHttp.Gee.Hash)) throw new Exception("wrong country map");
    var first = Enumerable.Range(1, 100).Select(i => Score((91000000000000000L + i).ToString(), i + 500, 900000 - i, i)).ToArray();
    if (uri.Query.Contains("pivot=player")) return Reply(404, Marker);
    if (uri.Query.Contains("page=2")) return Reply(200, Page(2, 100, 102, [self, b], self).ToString());
    return Reply(200, Page(1, 100, uri.Query.Contains("scope=") ? 102 : 300, first, self).ToString());
}

void Check(bool yes, string label) { if (!yes) throw new Exception(label); checks++; }
async Task Reject(Func<Task> action, string reason)
{
    try { await action(); Check(false, "accepted: " + reason); }
    catch (StopTrial stopped) { Check(stopped.Message == reason, reason); }
}
string AuthBody() => new JObject { ["sessionId"] = SessionId, ["key"] = Marker }.ToString();
static JObject Score(string player, int id, int points, int rank) => new()
{
    ["id"] = id, ["modifiedScore"] = points, ["rank"] = rank, ["accuracy"] = 0.8, ["pp"] = 22,
    ["player"] = new JObject { ["id"] = player, ["country"] = "US" }, ["hasReplay"] = true
};
static JObject Page(int page, int size, int total, JObject[] rows, JObject? viewer) => new()
{
    ["data"] = new JArray(rows.Select(r => r.DeepClone())), ["playerScore"] = viewer?.DeepClone(),
    ["metadata"] = new JObject { ["page"] = page, ["itemsPerPage"] = size, ["totalItems"] = total,
        ["totalPages"] = total == 0 ? 0 : RankEvidence.PageOf(total, size) }
};
static HttpResponseMessage Reply(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body) };

sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request, cancellationToken);
}
