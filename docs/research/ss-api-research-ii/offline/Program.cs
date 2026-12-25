using System.Net;
using BoardX.SSAuthResearch;
using BoardX.SSCountryPivotResearch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static Fixtures;

var checks = 0;
var reference = Reference(Ordinary());
Check(reference.OwnerIndex + 1 == 20 && reference.Viewer.Rank == 768, "ordinal comes from row, rank stays global");
var nine = Observe(reference, Window(9, 3, 16), 9);
var eighteen = Observe(reference, Window(18, 2, 12), 18);
Check(nine.StartOrdinal == 16 && nine.EndOrdinal == 24 && nine.OwnerIndexInWindow == 5, "limit9 range");
Check(eighteen.StartOrdinal == 12 && eighteen.EndOrdinal == 29 && eighteen.OwnerIndexInWindow == 9, "limit18 range");
Check(nine.OrdinaryPageOfOwner == 3 && eighteen.OrdinaryPageOfOwner == 2, "ordinary owner pages");
Check(nine.OrdinaryPageOfStart == 2 && eighteen.OrdinaryPageOfStart == 1, "ordinary start pages");
Check(Meaning(nine, eighteen) == "OrdinaryOwnerPageCandidate", "owner page candidate");
Check(!nine.ReusableAsAlignedBlock && !eighteen.ReusableAsAlignedBlock && nine.StartsOnOrdinaryBoundary == false,
    "centered window cannot fill aligned cache");
Check(Meaning(Observe(reference, Window(9, 2, 16), 9), Observe(reference, Window(18, 1, 12), 18)) == "WindowStartPage", "start page interpretation");
var requestNine = Observe(reference, Window(9, 1, 16), 9);
var requestEighteen = Observe(reference, Window(18, 1, 12), 18);
Check(Meaning(requestNine, requestEighteen) == "PivotRelativeOrRequestPage"
    && requestEighteen.ReturnedPageMatchesStart == true && requestEighteen.ReturnedPageMatchesRequest == true,
    "request page distinguished at limit9, ambiguous at limit18 alone");
Check(Meaning(nine, requestEighteen) == "OtherOrInconclusive", "mixed page meanings");
Check(Observe(reference, Window(9, 3, 19), 9).ReusableAsAlignedBlock
    && Observe(reference, Window(18, 2, 19), 18).ReusableAsAlignedBlock, "aligned windows with ordinary metadata");

var small = Reference(Ordinary(7, 4));
var left = Observe(small, Window(9, 1, 1, 7, 4), 9);
var right = Observe(small, Window(18, 1, 1, 7, 4), 18);
Check(left.RowCount == 7 && left.ReusableAsAlignedBlock && Meaning(left, right, 4) == "OtherOrInconclusive", "one-page ambiguity");
var shifted = Reference(Ordinary(27, 25));
var edge = Observe(shifted, Window(9, 3, 21, 27, 25), 9);
Check(edge.RowCount == 7 && edge.EndOrdinal == 27 && edge.OrdinaryPageOfOwner == 3
    && edge.StartsOnOrdinaryBoundary == false, "shifted ordinal and edge window");
var longReference = Reference(Ordinary(130, 99));
var incomplete = Observe(longReference, Window(18, 1, 93, 130, 99), 18);
Check(incomplete.OverlapRows == 8 && incomplete.StartOrdinal == null && !incomplete.Comparable, "window outside first 100");
var noOwner = Observe(reference, Window(9, 1, 1), 9);
Check(noOwner.ExactContinuousReferenceSlice && !noOwner.OwnerInData && !noOwner.ReusableAsAlignedBlock, "pivot data lacks owner");

var odd = Window(9, 8, 16);
odd["metadata"]!["itemsPerPage"] = 7;
odd["metadata"]!["totalItems"] = 9;
odd["metadata"]!["totalPages"] = null;
var different = Observe(reference, odd, 9);
Check(different.Metadata.Page == 8 && different.Metadata.ItemsPerPage == 7 && different.TotalMatchesWindow == true
    && different.TotalMatchesCountry == false && different.TotalPagesMatchOrdinary == null && !different.ReusableAsAlignedBlock,
    "unexpected metadata is observable, not forced into ordinary pagination");
Check(Meaning(different, eighteen) == "Inconclusive", "inconsistent total cannot establish page meaning");

var offset9 = Window(9, 1, 16);
var offset18 = Window(18, 1, 12);
offset9["metadata"]!["offset"] = 15;
offset18["metadata"]!["offset"] = 11;
offset9["metadata"]!["opaqueValue"] = Secret;
offset9["metadata"]!["sessionId"] = SessionId;
var candidate = JObject.FromObject(PivotEvidence.Classify(Observe(reference, offset9, 9), Observe(reference, offset18, 18), 20));
Check(candidate["positionCandidates"]!.Any(x => (string?)x["Field"] == "offset" && (string?)x["Interpretation"] == "zero-based-window-start"
    && (int?)x["ReconstructedOrdinal9"] == 20 && (int?)x["ReconstructedOrdinal18"] == 20), "independent offset reconstruction candidate");
var sanitized = JsonConvert.SerializeObject(Observe(reference, offset9, 9));
Check(!sanitized.Contains(Secret) && !sanitized.Contains(SessionId) && sanitized.Contains("opaqueValue"), "unknown metadata only shows name and type");

var churn = Window(9, 3, 16);
churn["playerScore"]!["rank"] = 769;
Check(Meaning(Observe(reference, churn, 9), eighteen) == "Inconclusive", "raw rank change weakens snapshot parity");
var conflicts = Window(9, 3, 16);
conflicts["data"]![1]!["modifiedScore"] = 998301;
Check(!Observe(reference, conflicts, 9).ExactContinuousReferenceSlice, "score change outside owner invalidates reference match");
var tieOrdinary = Ordinary();
tieOrdinary["data"]![16]!["modifiedScore"] = tieOrdinary["data"]![15]!["modifiedScore"]!.DeepClone();
var tieWindow = Window(9, 3, 16);
tieWindow["data"]![1]!["modifiedScore"] = tieWindow["data"]![0]!["modifiedScore"]!.DeepClone();
var tied = Reference(tieOrdinary);
Check(Observe(tied, tieWindow, 9).ExactContinuousReferenceSlice, "stable ties keep observed order");
var swapped = tieWindow["data"]![0]!.DeepClone();
tieWindow["data"]![0] = tieWindow["data"]![1]!.DeepClone();
tieWindow["data"]![1] = swapped;
Check(!Observe(tied, tieWindow, 9).ExactContinuousReferenceSlice, "changed tie order is not continuous parity");

Reject(() => Reference(Ordinary(130, 120)), "inconclusive-owner-outside-reference");
var wrongPage = Ordinary(); wrongPage["metadata"]!["page"] = 2;
Reject(() => Reference(wrongPage), "inconclusive-ordinary-reference");
var wrongViewer = Window(9, 3, 16); wrongViewer["playerScore"]!["player"]!["id"] = Other;
Reject(() => Observe(reference, wrongViewer, 9), "viewer-or-country-mismatch");
var wrongScore = Window(9, 3, 16);
wrongScore["playerScore"]!["id"] = 987654; wrongScore["data"]![4]!["id"] = 987654;
Reject(() => Observe(reference, wrongScore, 9), "pivot-changed-viewer-score-or-country");
var rowMismatch = Ordinary(); rowMismatch["data"]![19]!["modifiedScore"] = 998001;
Reject(() => Reference(rowMismatch), "ordinary-row-and-viewer-score-mismatch");
var wrongCountry = Window(9, 3, 16); wrongCountry["data"]![0]!["player"]!["country"] = "CA";
Reject(() => Observe(reference, wrongCountry, 9), "country-filter-order-or-duplicates");
var duplicate = Ordinary(); duplicate["data"]![1] = duplicate["data"]![0]!.DeepClone();
Reject(() => Reference(duplicate), "country-filter-order-or-duplicates");

var now = DateTimeOffset.UtcNow;
var module = Guid.NewGuid();
var hash = new string('A', 64);
var plan = new JObject { ["operation"] = "CountryPivotMetadata", ["selection"] = "WakeUpCountry", ["gameVersion"] = "1.44.1",
    ["pid"] = 40, ["researchMvid"] = module.ToString(), ["researchSha256"] = hash, ["expiresUtc"] = now.AddMinutes(10).ToString("O"),
    ["runId"] = Guid.NewGuid().ToString("N") };
Check(PivotPlan.Read(plan.ToString(), 40, module, hash, now).Until > now, "strict manifest");
Reject(() => PivotPlan.Read(plan.ToString(), 41, module, hash, now), "invalid-or-expired-request");
Reject(() => PivotPlan.Read(plan.ToString(), 40, module, hash, now.AddMinutes(12)), "invalid-or-expired-request");
Reject(() => PivotPlan.Read(plan.ToString().Replace("WakeUpCountry", "OtherMap"), 40, module, hash, now), "invalid-pivot-plan");
var invalid = (JObject)plan.DeepClone(); invalid["url"] = "https://example.invalid/";
Reject(() => PivotPlan.Read(invalid.ToString(), 40, module, hash, now), "invalid-or-expired-request");
var scratch = Directory.CreateTempSubdirectory("boardx-country-pivot-");
var manifestPath = Path.Combine(scratch.FullName, "request.json");
try
{
    File.WriteAllText(manifestPath, plan.ToString());
    PivotPlan.Claim(scratch.FullName, 40, module, hash, now);
    File.WriteAllText(manifestPath, plan.ToString());
    try { PivotPlan.Claim(scratch.FullName, 40, module, hash, now); Check(false, "duplicate claim accepted"); }
    catch (IOException) { Check(true, "duplicate claim rejected"); }
}
finally { File.Delete(manifestPath); File.Delete(Path.Combine(scratch.FullName, "claim.json")); scratch.Delete(); }

using (var handler = PivotTransport.CreateHandler())
    Check(!handler.AllowAutoRedirect && !handler.UseDefaultCredentials && !handler.UseCookies && !handler.UseProxy, "handler isolation");
using (var http = Transport())
{
    var trial = Trial(http);
    trial.Prepare(default);
    await RejectAsync(() => trial.ValidateAsync(false, "test", default), "trial-not-armed");
    Check(http.Metrics.Count == 0 && trial.ProofCalls == 0, "prepare and closed gate have no network");
    await trial.ValidateAsync(true, "test", default);
    await trial.CompareAsync(default);
    Check(trial.ProofCalls == 1 && trial.ExchangeAccepted && trial.FriendsStableAfter == true, "one proof and stable snapshot");
    Check(http.Metrics.Select(m => m.Question).SequenceEqual(new[] { "Auth", "Q1", "Q2", "Q3" }), "one POST then exactly three authorized GETs");
    await RejectAsync(() => trial.ValidateAsync(true, "test", default), "trial-not-armed");
    await RejectAsync(() => http.ScoresAsync(Query.Q3, default), "session-unavailable");
    var result = JsonConvert.SerializeObject(new { trial.Evidence, http.Metrics });
    Check(!result.Contains(Owner) && !result.Contains(Other) && !result.Contains(SessionId) && !result.Contains(Secret), "serialized result omits identity and secrets");
}

foreach (var status in new[] { 302, 400, 401, 403, 404, 429, 500 })
{
    using var http = Transport(q2Status: status);
    var trial = Trial(http);
    trial.Prepare(default);
    await RejectAsync(() => trial.ValidateAsync(true, "test", default), status == 302 ? "redirect-rejected" : "http-refused");
    await RejectAsync(() => http.ScoresAsync(Query.Q3, default), "session-unavailable");
    Check(http.Metrics.Count == 3 && http.Metrics.Last().Status == status, "HTTP failure stops before Q3");
    if (status == 429) Check(http.Metrics.Last().RetryAfterSeconds == 30, "429 fallback measured without retry");
}
using (var http = Transport(q1: Ordinary(130, 120)))
{
    var trial = Trial(http); trial.Prepare(default);
    await RejectAsync(() => trial.ValidateAsync(true, "test", default), "inconclusive-owner-outside-reference");
    Check(http.Metrics.Count == 2, "inconclusive reference spends one GET");
}
using (var http = Transport())
{
    var switched = false;
    var trial = new PivotTrial(http, () => switched ? Other : Owner,
        (_, _) => Task.FromResult(new FriendsSnapshot(Owner, [Other], [Other])),
        () => { switched = true; return Task.FromResult(Secret); }, TimeSpan.Zero);
    trial.Prepare(default);
    await RejectAsync(() => trial.ValidateAsync(true, "test", default), "owner-or-menu-changed");
    Check(trial.ProofCalls == 1 && http.Metrics.Count == 0, "changed owner cannot send POST");
}
using (var http = Transport())
{
    var snapshots = 0;
    var trial = new PivotTrial(http, () => Owner, (_, _) => Task.FromResult(++snapshots < 3
        ? new FriendsSnapshot(Owner, [Other], [Other]) : new FriendsSnapshot(Owner, [], [])),
        () => Task.FromResult(Secret), TimeSpan.Zero);
    trial.Prepare(default);
    await RejectAsync(() => trial.ValidateAsync(true, "test", default), "friends-changed-before-post");
    Check(trial.ProofCalls == 1 && http.Metrics.Count == 0, "unstable snapshot cannot send POST");
}
using (var http = Transport())
using (var cancel = new CancellationTokenSource())
{
    var pending = new TaskCompletionSource<string>();
    var trial = Trial(http, () => pending.Task); trial.Prepare(default);
    var attempt = trial.ValidateAsync(true, "test", cancel.Token);
    cancel.Cancel();
    try { await attempt; Check(false, "late proof accepted"); }
    catch (OperationCanceledException) { Check(!pending.Task.IsCompleted && http.Metrics.Count == 0, "cancel caller, no POST and game task untouched"); }
    pending.SetResult(Secret);
    await RejectAsync(() => trial.ValidateAsync(true, "test", default), "trial-not-armed");
}
using (var http = new PivotTransport(new Handler(async (_, token) =>
       { await Task.Delay(Timeout.Infinite, token); return Reply(200, "{}"); }), TimeSpan.FromMilliseconds(50)))
{
    var trial = Trial(http); trial.Prepare(default);
    await RejectAsync(() => trial.ValidateAsync(true, "test", default), "http-timeout");
    Check(http.Metrics.Count == 1, "timeout counts and stops");
}
using (var http = new PivotTransport(new Handler((_, _) => Task.FromResult(Reply(200, new string('x', PivotTransport.MaxBytes + 1))))))
{
    var trial = Trial(http); trial.Prepare(default);
    await RejectAsync(() => trial.ValidateAsync(true, "test", default), "response-cap");
    Check(http.Metrics.Count == 1, "response cap stops");
}

Console.WriteLine(JsonConvert.SerializeObject(new { result = "Passed", checks }));

void Check(bool valid, string description) { if (!valid) throw new Exception(description); checks++; }
void Reject(Action action, string reason)
{
    try { action(); Check(false, "accepted: " + reason); }
    catch (StopTrial e) { Check(e.Message == reason, reason); }
}
async Task RejectAsync(Func<Task> action, string reason)
{
    try { await action(); Check(false, "accepted: " + reason); }
    catch (StopTrial e) { Check(e.Message == reason, reason); }
}
static CountryResponse Reference(JObject json) => PivotEvidence.Reference(json, Owner, new());
static PivotObservation Observe(CountryResponse reference, JObject json, int limit) => PivotEvidence.Compare(reference, json, limit);
static string? Meaning(PivotObservation a, PivotObservation b, int position = 20) => (string?)JObject.FromObject(PivotEvidence.Classify(a, b, position))["pageMeaning"];

sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request, cancellationToken);
}

static class Fixtures
{
    internal const string Owner = "90000000000000001";
    internal const string Other = "90000000000000002";
    internal const string SessionId = "62217ef3-786a-4be7-8a7d-2508db20e719";
    internal const string Secret = "SYNTHETIC_SECRET";

    private static JObject Row(int ordinal, int owner) => new()
    {
        ["id"] = 4000 + ordinal, ["rank"] = 748 + ordinal, ["modifiedScore"] = 1000000 - 100 * ordinal,
        ["player"] = new JObject { ["id"] = ordinal == owner ? Owner : (91000000000000000L + ordinal).ToString(), ["country"] = "US" }
    };

    internal static JObject Ordinary(int total = 44, int owner = 20) => Window(100, 1, 1, total, owner);

    internal static JObject Window(int limit, int page, int start, int total = 44, int owner = 20) => new()
    {
        ["metadata"] = new JObject { ["page"] = page, ["itemsPerPage"] = limit,
            ["totalItems"] = total, ["totalPages"] = PivotEvidence.PageOf(total, limit) },
        ["data"] = new JArray(Enumerable.Range(start, Math.Min(limit, total - start + 1)).Select(i => Row(i, owner))),
        ["playerScore"] = Row(owner, owner)
    };

    internal static PivotTrial Trial(PivotTransport http, Func<Task<string>>? proof = null) => new(http, () => Owner,
        (_, _) => Task.FromResult(new FriendsSnapshot(Owner, [Other], [Other, "0"])), proof ?? (() => Task.FromResult(Secret)), TimeSpan.Zero);

    internal static PivotTransport Transport(int q2Status = 200, JObject? q1 = null) => new(new Handler(async (request, token) =>
    {
        var expected = "https://scoresaber.com";
        var common = "&sort=score&sortDirection=desc&realmId=1&includePlayerScore=true&scope=country";
        var path = "/api/v2/leaderboards/hash/8a1df046ce6737d7199676990fc19b78e067a3eb/SoloStandard/9/scores?page=1&limit=";
        var url = request.RequestUri!.AbsoluteUri;
        if (request.Headers.Contains("Cookie") || request.Headers.Authorization != null) throw new Exception("unexpected default auth");
        if (request.Method == HttpMethod.Post && url == expected + "/api/v2/game/auth" && !request.Headers.Contains("x-session-id"))
        {
            var payload = JObject.Parse(await request.Content!.ReadAsStringAsync(token));
            if (payload.Count != 5 || (string?)payload["playerId"] != Owner || (string?)payload["nonce"] != Secret
                || (string?)payload["friends"] != Other || (int?)payload["at"] != 0) throw new Exception("invalid Steam Game Auth");
            return Reply(201, new JObject { ["sessionId"] = SessionId, ["key"] = Secret }.ToString());
        }
        if (request.Method != HttpMethod.Get || request.Content != null || request.Headers.GetValues("x-session-id").Single() != SessionId
            || request.Headers.GetValues("x-session-key").Single() != Secret) throw new Exception("missing session binding");
        if (url == expected + path + "100" + common) return Reply(200, (q1 ?? Ordinary()).ToString());
        if (url == expected + path + "9" + common + "&pivot=player") return Reply(q2Status, q2Status == 200 ? Window(9, 1, 16).ToString() : Secret);
        if (url == expected + path + "18" + common + "&pivot=player") return Reply(200, Window(18, 1, 12).ToString());
        throw new Exception("request outside pinned matrix");
    }));

    internal static HttpResponseMessage Reply(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body) };
}
