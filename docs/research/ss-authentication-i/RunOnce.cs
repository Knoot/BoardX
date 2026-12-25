using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace BoardX.SSAuthResearch;

internal enum Operation { VerifySession, ReadOwnScoreFromLeaderboard }
internal enum Stage { Authenticate, VerifyIdentity, ReadOwnScore }
internal enum MenuMode { MainMenu, Gameplay, Replay, Closed, Disabled }
internal enum Outcome
{
    Passed, InvalidManifest, Stale, Duplicate, BudgetExhausted, GateClosed, NotReady, Cooldown,
    ProofUnavailable, Redirect, Denied, RateLimited, InvalidResponse, IdentityMismatch,
    NoOwnScore, Cancelled, TimedOut, Failed
}

internal sealed record RunRequest(Guid RunId, DateTimeOffset CreatedUtc, Operation Operation)
{
    internal static RunRequest? Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > 512) return null;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3
            || !root.TryGetProperty("runId", out var id) || id.ValueKind != JsonValueKind.String
            || !id.TryGetGuid(out var runId) || runId == Guid.Empty
            || !root.TryGetProperty("createdUtc", out var created) || created.ValueKind != JsonValueKind.String
            || !(created.GetString()!.EndsWith('Z') || created.GetString()!.EndsWith("+00:00", StringComparison.Ordinal))
            || !created.TryGetDateTimeOffset(out var timestamp) || timestamp.Offset != TimeSpan.Zero
            || !root.TryGetProperty("operation", out var operation) || operation.ValueKind != JsonValueKind.String)
            return null;
        return operation.GetString() switch
        {
            nameof(Operation.VerifySession) => new(runId, timestamp, Operation.VerifySession),
            nameof(Operation.ReadOwnScoreFromLeaderboard) => new(runId, timestamp, Operation.ReadOwnScoreFromLeaderboard),
            _ => null
        };
    }
}

// SS origin and the one control-map route are used only to test the proposed request policy.
// Identity remains a synthetic operation until ScoreSaber supplies a session-bound contract.
internal sealed record Route(string Method, string Url, bool AttachSession)
{
    private const string Origin = "https://scoresaber.com";
    private const string ControlScores = Origin + "/api/v2/leaderboards/hash/"
        + "9102a2152ed870745006858ea037818f6a1eae81/SoloStandard/9/scores?page=1&limit=1";
    internal static Route Auth { get; } = new("POST", Origin + "/api/v2/game/auth", false);
    internal static Route PublicScores { get; } = new("GET", ControlScores, false);
    internal static Route OwnScore { get; } = new("GET", ControlScores + "&includePlayerScore=true", true);
    internal static bool Allows(Route route) => route == Auth || route == PublicScores || route == OwnScore;
}

internal sealed record MockReply(int Status, string Body);
internal sealed record RunResult(Outcome Outcome, long ElapsedMs, bool IdentityVerified, bool OwnScoreVerified);
internal sealed record MenuState(MenuMode Mode, int Generation, string? SyntheticSubject, bool OriginalsReady);

// An executable model with synthetic inputs. This project has no game or network dependencies.
internal sealed class RunOnce(Func<Task<bool>> mockProof, Func<Stage, Task<MockReply>> mockTransport,
    bool gateOpen = false, MenuState? menu = null, bool coolingDown = false, TimeSpan? timeout = null) : IDisposable
{
    private const int ResponseCap = 2 * 1024 * 1024;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _lifetime = new();
    private Guid? _claimed;
    private bool _closed;

    internal async Task<RunResult> ExecuteAsync(string manifest, DateTimeOffset now, CancellationToken caller = default)
    {
        var started = Stopwatch.StartNew();
        var identityVerified = false;
        var ownScoreVerified = false;
        RunResult Result(Outcome outcome) => new(outcome, started.ElapsedMilliseconds,
            outcome == Outcome.Passed && identityVerified, outcome == Outcome.Passed && ownScoreVerified);

        CancellationTokenSource? deadline = null;
        try
        {
            var request = RunRequest.Parse(manifest);
            if (request == null) return Result(Outcome.InvalidManifest);
            if (request.CreatedUtc > now || now - request.CreatedUtc > TimeSpan.FromSeconds(60))
                return Result(Outcome.Stale);

            lock (_lock)
            {
                if (_closed || caller.IsCancellationRequested) return Result(Outcome.Cancelled);
                if (_claimed.HasValue)
                    return Result(_claimed == request.RunId ? Outcome.Duplicate : Outcome.BudgetExhausted);
                _claimed = request.RunId; // Consume the only slot even if this attempt is denied.
                if (!gateOpen) return Result(Outcome.GateClosed);
                if (menu is not { Mode: MenuMode.MainMenu, OriginalsReady: true }
                    || string.IsNullOrWhiteSpace(menu.SyntheticSubject)) return Result(Outcome.NotReady);
                if (coolingDown) return Result(Outcome.Cooldown);
                deadline = CancellationTokenSource.CreateLinkedTokenSource(caller, _lifetime.Token);
                deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
            }

            var token = deadline.Token;
            if (!await Start(mockProof, token).WaitAsync(token)) return Result(Outcome.ProofUnavailable);

            using (var auth = await ReadAsync(Stage.Authenticate, token))
            {
                if (!TryString(auth.RootElement, "sessionId", out _) || !TryString(auth.RootElement, "key", out _))
                    return Result(Outcome.InvalidResponse);
            }
            using (var identity = await ReadAsync(Stage.VerifyIdentity, token))
            {
                if (!TryString(identity.RootElement, "syntheticSubject", out var subject) || subject != menu.SyntheticSubject)
                    return Result(Outcome.IdentityMismatch);
                identityVerified = true;
            }
            if (request.Operation == Operation.ReadOwnScoreFromLeaderboard)
            {
                using var score = await ReadAsync(Stage.ReadOwnScore, token);
                if (score.RootElement.ValueKind != JsonValueKind.Object
                    || !score.RootElement.TryGetProperty("playerScore", out var playerScore))
                    return Result(Outcome.NoOwnScore);
                if (playerScore.ValueKind == JsonValueKind.Null) return Result(Outcome.NoOwnScore);
                if (!TryString(playerScore, "syntheticSubject", out var subject) || subject != menu.SyntheticSubject)
                    return Result(Outcome.IdentityMismatch);
                ownScoreVerified = true;
            }
            lock (_lock)
            {
                token.ThrowIfCancellationRequested();
                return Result(Outcome.Passed);
            }
        }
        catch (JsonException) { return Result(deadline == null ? Outcome.InvalidManifest : Outcome.InvalidResponse); }
        catch (MockFailure failure) { return Result(failure.Outcome); }
        catch (OperationCanceledException)
        {
            lock (_lock)
                return Result(_closed || caller.IsCancellationRequested ? Outcome.Cancelled : Outcome.TimedOut);
        }
        catch (Exception) { return Result(Outcome.Failed); }
        finally { deadline?.Dispose(); }
    }

    private Task<T> Start<T>(Func<Task<T>> action, CancellationToken token)
    {
        lock (_lock)
        {
            token.ThrowIfCancellationRequested();
            var task = action();
            // The run may stop waiting while the provider's task is still in flight.
            _ = task.ContinueWith(faulted => { _ = faulted.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }

    private async Task<JsonDocument> ReadAsync(Stage stage, CancellationToken token)
    {
        var reply = await Start(() => mockTransport(stage), token).WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (reply.Status is >= 300 and < 400) throw new MockFailure(Outcome.Redirect);
        if (reply.Status is 401 or 403) throw new MockFailure(Outcome.Denied);
        if (reply.Status == 429) throw new MockFailure(Outcome.RateLimited);
        if (reply.Status != 200) throw new MockFailure(Outcome.Failed);
        if (Encoding.UTF8.GetByteCount(reply.Body) > ResponseCap) throw new MockFailure(Outcome.InvalidResponse);
        return JsonDocument.Parse(reply.Body);
    }

    private static bool TryString(JsonElement value, string name, out string? text)
    {
        text = null;
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count(property => property.NameEquals(name)) != 1
            || !value.TryGetProperty(name, out var field)
            || field.ValueKind != JsonValueKind.String) return false;
        text = field.GetString();
        return !string.IsNullOrWhiteSpace(text);
    }

    internal void ObserveMenu(MenuState state)
    {
        if (state != menu) Dispose();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }

    private sealed class MockFailure(Outcome outcome) : Exception
    {
        internal Outcome Outcome { get; } = outcome;
    }
}
