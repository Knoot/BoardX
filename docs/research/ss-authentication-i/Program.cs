using System.Text.Json;
using System.Text.Json.Serialization;
using BoardX.SSAuthResearch;

var now = DateTimeOffset.UtcNow;
var subject = "synthetic-subject";
var menu = new MenuState(MenuMode.MainMenu, 1, subject, true);
var marker = "SYNTHETIC_PRIVATE_MARKER";
var auth = JsonSerializer.Serialize(new { sessionId = marker, key = marker });
var identity = JsonSerializer.Serialize(new { syntheticSubject = subject });
var score = JsonSerializer.Serialize(new { playerScore = new { syntheticSubject = subject } });
var runId = Guid.NewGuid();
var read = Manifest(runId, Operation.ReadOwnScoreFromLeaderboard);
var verify = Manifest(runId, Operation.VerifySession);
var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };

if (args is ["blocked"])
{
    using var run = new RunOnce(() => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
    var result = await run.ExecuteAsync(read, now);
    Console.WriteLine(JsonSerializer.Serialize(result, options));
    return result.Outcome == Outcome.GateClosed ? 0 : 1;
}
if (args is not ["self-test"]) return 2;

var checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    ++checks;
}

string Manifest(Guid id, Operation operation, int age = 0) => JsonSerializer.Serialize(new
{
    runId = id, createdUtc = now.AddSeconds(-age), operation = operation.ToString()
});

MockReply Success(Stage stage) => new(200, stage switch
{
    Stage.Authenticate => auth,
    Stage.VerifyIdentity => identity,
    Stage.ReadOwnScore => score,
    _ => throw new InvalidOperationException()
});

async Task<RunResult> Scenario(string name, Outcome expected, int proofCalls, Stage[] stages,
    string? manifest = null, bool gate = true, bool ready = true, bool cooldown = false, bool proof = true,
    Func<Stage, MockReply>? reply = null, string? currentSubject = null, CancellationToken caller = default)
{
    var seen = new List<Stage>();
    var proofs = 0;
    using var run = new RunOnce(() => { ++proofs; return Task.FromResult(proof); }, stage =>
    {
        seen.Add(stage);
        return Task.FromResult((reply ?? Success)(stage));
    }, gate, menu with { OriginalsReady = ready, SyntheticSubject = currentSubject ?? subject }, cooldown);
    var result = await run.ExecuteAsync(manifest ?? read, now, caller);
    var resultJson = JsonSerializer.Serialize(result, options);
    Check(result.Outcome == expected && proofs == proofCalls && seen.SequenceEqual(stages)
        && !resultJson.Contains(marker) && !resultJson.Contains(subject), name);
    return result;
}

Stage[] throughAuth = [Stage.Authenticate];
Stage[] throughIdentity = [Stage.Authenticate, Stage.VerifyIdentity];
Stage[] throughScore = [Stage.Authenticate, Stage.VerifyIdentity, Stage.ReadOwnScore];
var verified = await Scenario("verify session", Outcome.Passed, 1, throughIdentity, verify);
Check(verified.IdentityVerified && !verified.OwnScoreVerified, "verify result flags");
var own = await Scenario("own score", Outcome.Passed, 1, throughScore);
Check(own.IdentityVerified && own.OwnScoreVerified, "own score result flags");
await Scenario("gate closed", Outcome.GateClosed, 0, [], gate: false);
await Scenario("menu unavailable", Outcome.NotReady, 0, [], ready: false);
await Scenario("no local identity", Outcome.NotReady, 0, [], currentSubject: "");
await Scenario("cooldown", Outcome.Cooldown, 0, [], cooldown: true);
await Scenario("already cancelled", Outcome.Cancelled, 0, [], caller: new CancellationToken(true));
await Scenario("proof unavailable", Outcome.ProofUnavailable, 1, [], proof: false);
await Scenario("stale", Outcome.Stale, 0, [], Manifest(runId, Operation.VerifySession, 61));
await Scenario("future", Outcome.Stale, 0, [], Manifest(runId, Operation.VerifySession, -1));
await Scenario("empty run id", Outcome.InvalidManifest, 0, [], Manifest(Guid.Empty, Operation.VerifySession));
foreach (var invalid in new[] { "{", "[1]", new string('x', 513),
    read.Replace("ReadOwnScoreFromLeaderboard", "1"), read[..^1] + ",\"url\":\"https://example.invalid\"}",
    read[..^1] + ",\"runId\":\"" + runId + "\"}", read.Replace("createdUtc", "timestamp"),
    read.Replace("\\u002B00:00", "").Replace("+00:00", "") })
    await Scenario("invalid manifest", Outcome.InvalidManifest, 0, [], invalid);

foreach (var invalid in new[] { "{", "{}", "null", "{\"sessionId\":\"x\",\"key\":null}",
    "{\"sessionId\":\"x\",\"key\":123}", "{\"sessionId\":\"x\",\"key\":\" \"}",
    "{\"sessionId\":\"x\",\"key\":\"one\",\"key\":\"two\"}", new string('x', 2 * 1024 * 1024 + 1) })
    await Scenario("invalid auth reply", Outcome.InvalidResponse, 1, throughAuth, reply: _ => new(200, invalid));

foreach (var test in new[] { (302, Outcome.Redirect), (401, Outcome.Denied), (403, Outcome.Denied),
    (429, Outcome.RateLimited), (500, Outcome.Failed) })
{
    await Scenario("auth HTTP stop", test.Item2, 1, throughAuth, reply: _ => new(test.Item1, marker));
    await Scenario("identity HTTP stop", test.Item2, 1, throughIdentity,
        reply: stage => stage == Stage.VerifyIdentity ? new(test.Item1, marker) : Success(stage));
    await Scenario("read HTTP stop", test.Item2, 1, throughScore,
        reply: stage => stage == Stage.ReadOwnScore ? new(test.Item1, marker) : Success(stage));
}
await Scenario("transport exception", Outcome.Failed, 1, throughAuth, reply: _ => throw new Exception(marker));
await Scenario("identity mismatch", Outcome.IdentityMismatch, 1, throughIdentity,
    reply: stage => stage == Stage.VerifyIdentity ? new(200, "{\"syntheticSubject\":\"different\"}") : Success(stage));
await Scenario("identity missing", Outcome.IdentityMismatch, 1, throughIdentity,
    reply: stage => stage == Stage.VerifyIdentity ? new(200, "{}") : Success(stage));
foreach (var noScore in new[] { "{}", "{\"playerScore\":null}" })
    await Scenario("no own score", Outcome.NoOwnScore, 1, throughScore,
        reply: stage => stage == Stage.ReadOwnScore ? new(200, noScore) : Success(stage));
await Scenario("score identity mismatch", Outcome.IdentityMismatch, 1, throughScore,
    reply: stage => stage == Stage.ReadOwnScore ? new(200, "{\"playerScore\":{\"syntheticSubject\":\"different\"}}") : Success(stage));

Check(Route.Allows(Route.Auth) && Route.Allows(Route.OwnScore) && Route.Allows(Route.PublicScores)
    && !Route.Auth.AttachSession && !Route.PublicScores.AttachSession && Route.OwnScore.AttachSession, "exact routes and session policy");
foreach (var invalid in new[] { Route.Auth with { Method = "GET" }, Route.PublicScores with { AttachSession = true },
    Route.OwnScore with { Url = Route.OwnScore.Url.Replace("https://", "http://") },
    Route.OwnScore with { Url = Route.OwnScore.Url.Replace("scoresaber.com", "scoresaber.com.example.invalid") },
    Route.OwnScore with { Url = Route.OwnScore.Url.Replace("scoresaber.com", "scoresaber.com:444") },
    Route.OwnScore with { Url = Route.OwnScore.Url.Replace("/9/", "/7/") },
    Route.OwnScore with { Url = Route.OwnScore.Url + "&realmId=1" },
    Route.Auth with { Url = Route.Auth.Url.Replace("/auth", "/upload") } })
    Check(!Route.Allows(invalid), "route rejected");

foreach (var nextMenu in new[] { menu with { Mode = MenuMode.Gameplay }, menu with { Mode = MenuMode.Replay },
    menu with { SyntheticSubject = "different" }, menu with { Mode = MenuMode.Closed },
    menu with { Generation = 2 }, menu with { Mode = MenuMode.Disabled }, menu with { OriginalsReady = false } })
{
    var pendingProof = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var proofs = 0;
    var requests = 0;
    using var run = new RunOnce(() => { ++proofs; return pendingProof.Task; }, stage =>
    {
        ++requests;
        return Task.FromResult(Success(stage));
    }, true, menu);
    var pending = run.ExecuteAsync(read, now);
    run.ObserveMenu(menu);
    Check((await run.ExecuteAsync(read, now)).Outcome == Outcome.Duplicate, "duplicate in flight");
    Check((await run.ExecuteAsync(Manifest(Guid.NewGuid(), Operation.VerifySession), now)).Outcome
        == Outcome.BudgetExhausted, "distinct run in flight");
    run.ObserveMenu(nextMenu);
    var stopped = await pending;
    Check(!pendingProof.Task.IsCompleted, "provider task ownership");
    pendingProof.SetResult(true);
    Check(stopped.Outcome == Outcome.Cancelled && !stopped.IdentityVerified && proofs == 1 && requests == 0, "menu transition");
    Check((await run.ExecuteAsync(verify, now)).Outcome == Outcome.Cancelled, "disposed generation");
}

var pendingReply = new TaskCompletionSource<MockReply>(TaskCreationOptions.RunContinuationsAsynchronously);
using (var run = new RunOnce(() => Task.FromResult(true), _ => pendingReply.Task, true, menu,
           timeout: TimeSpan.FromMilliseconds(30)))
{
    var stopped = await run.ExecuteAsync(read, now);
    Check(stopped.Outcome == Outcome.TimedOut && !stopped.IdentityVerified, "late auth timeout");
    pendingReply.SetResult(new(200, auth));
    Check((await run.ExecuteAsync(read, now)).Outcome == Outcome.Duplicate, "no timeout retry");
}

var pendingScore = new TaskCompletionSource<MockReply>(TaskCreationOptions.RunContinuationsAsynchronously);
using (var caller = new CancellationTokenSource())
using (var run = new RunOnce(() => Task.FromResult(true), stage => stage == Stage.ReadOwnScore
           ? pendingScore.Task : Task.FromResult(Success(stage)), true, menu))
{
    var pending = run.ExecuteAsync(read, now, caller.Token);
    caller.Cancel();
    var stopped = await pending;
    pendingScore.SetResult(new(200, score));
    Check(stopped.Outcome == Outcome.Cancelled && !stopped.IdentityVerified && !stopped.OwnScoreVerified, "late score cancelled");
}

Console.WriteLine(JsonSerializer.Serialize(new { status = "Passed", checks, transport = "Synthetic" }));
return 0;
