using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using HMUI;
using Zenject;

namespace BoardX;

// The menu owns one controller. Each UI can close and act only on its own context.
internal sealed class ReplayTabController(BoardConfig config, DiContainer menu, BeatmapLevelsModel? levels,
    FlowCoordinator? flow, Action<string> log, Func<ScoreOverview, ReplayOwner, Action<bool>?> capturePage, DiagnosticJournal journal) : IDisposable
{
    private static int _operationGate;
    private static event Action? OperationReleased;
    private ReplayVerification? _bl;
    private ScoreSaberReplay? _ss;
    private string? _blError, _ssError;
    private ScoreOverview? _score;
    private (ScoreOverview Score, string Reason)? _missingReplay;
    private readonly ReplayContext _context = new();
    private BeatmapKey? _key;
    private Func<bool>? _current;
    private IDisposable? _indexEvents, _headerEvent;
    private object? _header;
    private SynchronizationContext? _main;
    private Operation? _operation;
    private bool _indexing;

    internal event Action? Changed;
    internal string Status { get; private set; } = "";
    internal bool Failed { get; private set; }
    internal bool Owns(ReplayOwner owner) => _context.Owns(owner);
    internal bool BeatLeader => _score?.Provider == RatingProvider.BeatLeader;
    internal bool Busy => Volatile.Read(ref _operationGate) != 0;
    internal bool Saved => _header != null;
    internal bool Indexing => BeatLeader && (_indexing || _bl?.IsIndexing == true);
    internal bool CanCancelWatch => CanCancel(false);
    internal bool CanCancelSave => CanCancel(true);
    internal string? SettingsError => _bl == null ? _blError : null;
    internal string? WatchError => BeatLeader
        ? _blError ?? _bl?.WatchError ?? (_bl?.IsPlaying == true ? "BeatLeader replay already active" : null)
            ?? ReplayRules.BeatLeaderSourceUnavailable(_score?.ReplayUri, Saved, _bl?.DownloadError)
            ?? (!Saved ? MissingWatchError : null)
        : _ssError ?? ReplayRules.ScoreSaberUnavailable(_score, ScoreSaberMapMatches)
            ?? MissingWatchError;
    private string? MissingWatchError => Owns(ReplayOwner.MyReplay) && _missingReplay is { } missing
        && PersonalReplay.SameResult(missing.Score, _score) ? missing.Reason : null;
    private bool? ScoreSaberMapMatches => _key is { } key && _score != null
        ? BoardLeaderboard.ToMap(key)?.SameDifficulty(_score.Map) == true : null;
    internal string? SaveError => _blError ?? _bl?.ManagerError
        ?? (Saved ? (flow == null ? "Replay Manager navigator unavailable" : null)
            : _bl?.DownloadError ?? (_score?.ReplayUri == null ? "Replay unavailable" : null));

    private sealed class Operation(bool save, int revision)
    {
        internal readonly bool Save = save;
        internal readonly int Revision = revision;
        internal readonly CancellationTokenSource Cancellation = new();
        internal bool HandedOff;
        internal long Id, Started;
        internal RatingProvider Provider;
        internal ReplayOwner Owner;
        internal bool DownloadStarted;
        internal bool CancellationRequested;
        internal string? Progress;
        internal int ProgressPosted;
    }

    private bool CanCancel(bool save) => _operation is { HandedOff: false, DownloadStarted: true } op && op.Save == save
        && _context.CanPublish(op.Revision) && !op.CancellationRequested && !op.Cancellation.IsCancellationRequested;

    internal ReplayOptions Options => new(config.ReplayEnableUi, config.ReplayLoadEnvironment,
        config.ReplayLoadJumpDistance, config.ReplayIgnoreModifiers);

    internal void Toggle(int index)
    {
        if (!BeatLeader || SettingsError != null) return;
        switch (index)
        {
            case 0: config.ReplayEnableUi = !config.ReplayEnableUi; break;
            case 1: config.ReplayLoadEnvironment = !config.ReplayLoadEnvironment; break;
            case 2: config.ReplayLoadJumpDistance = !config.ReplayLoadJumpDistance; break;
            case 3: config.ReplayIgnoreModifiers = !config.ReplayIgnoreModifiers; break;
        }
        Changed?.Invoke();
    }

    internal void Open(ReplayOwner owner, ScoreOverview score, BeatmapKey? key, Func<bool> current)
    {
        if (!_context.CanOpen(owner)) return;
        if (Owns(owner) && owner == ReplayOwner.MyReplay && _key.Equals(key) && PersonalReplay.SameResult(_score, score)) return;
        Close();
        _context.Replace(owner);
        _score = score;
        _key = key;
        _current = current;
        _main = SynchronizationContext.Current;
        OperationReleased += OnOperationReleased;
        Status = Busy ? "Waiting for replay operation" : "";
        if (BeatLeader)
        {
            try { _bl ??= new ReplayVerification(log); _blError = null; }
            catch (Exception error) { _blError = error.Message; log(_blError); }
            if (owner == ReplayOwner.ScoreDetails) InitializeSettings();
            if (_bl is { ManagerError: null } bl)
            {
                var revision = _context.Revision;
                try { _indexEvents = bl.ObserveIndex(() => Post(revision, Recheck)); }
                catch (Exception error) { log("BL replay index observation: " + error.GetType().Name); }
                _ = Index(bl, revision);
            }
        }
        else ResolveScoreSaber();
        if (BeatLeader)
        {
            if (Indexing || _bl == null || _bl.ManagerError != null) LogBeatLeaderAvailability();
        }
        else
        {
            var availability = score.HasScoreSaberReplay is true ? "Available" : score.HasScoreSaberReplay is false ? "Unavailable" : "Unknown";
            log($"{_context.Owner} SS replay availability: validScoreId={ReplayRules.TryScoreId(score.ScoreId, out _)}; hasReplay={availability}; "
                + $"BeatmapKey={(_key == null ? "missing" : ScoreSaberMapMatches == true ? "matching" : "mismatch")}; "
                + $"services={(_ss == null ? _ssError : "resolved")}; watch={WatchError ?? "available"}");
        }
        if (!BeatLeader) RecordAvailability();
        Changed?.Invoke();
    }

    private void RecordAvailability()
    {
        if (_score == null) return;
        journal.Record(BoardRunMode.Normal, "replay", "availability", _score.Provider,
            data: new { owner = _context.Owner.ToString(), available = WatchError == null && !Indexing,
                reason = Indexing ? "indexing" : WatchError == null ? null : MissingWatchError != null ? "missing"
                    : BeatLeader ? Saved ? "localServiceUnavailable" : _score.ReplayUri == null ? "remoteSourceUnavailable" : "serviceUnavailable"
                    : ScoreSaberMapMatches != true ? "mapMismatch" : _score.HasScoreSaberReplay == false ? "missing" : "serviceOrScoreUnavailable",
                source = BeatLeader && Saved ? "Local" : "Remote" });
    }

    private void Record(Operation operation, string detail, object? data = null, double ms = 0, long value = 0) =>
        journal.Record(BoardRunMode.Normal, "replay", detail, operation.Provider, ms, value, operation: operation.Id,
            data: new { owner = operation.Owner.ToString(), save = operation.Save, extra = data });

    private void LogBeatLeaderAvailability()
    {
        if (_score == null) return;
        RecordAvailability();
        log($"{_context.Owner} BL replay availability: sourceLink={(_score.ReplayUri != null || _score.ReplayLinkError is not (null or "missing"))}; "
            + $"URL={(_score.ReplayUri != null ? "accepted" : _score.ReplayLinkError ?? "missing")}; "
            + $"local={(Indexing ? "indexing" : Saved ? "available" : "not found")}; watch={WatchError ?? "available"}; save={SaveError ?? "available"}");
    }

    private void ResolveScoreSaber()
    {
        try { _ss = ScoreSaberReplay.Create(menu, levels, log); _ssError = null; }
        catch (Exception error) { _ss = null; _ssError = error.Message; log(_ssError); }
    }

    private void InitializeSettings()
    {
        if (config.ReplaySettingsInitialized) return;
        var options = new ReplayOptions(true, false, true, false);
        var source = "BoardX defaults";
        try { if (_bl != null) { options = _bl.Import(); source = "BeatLeader"; } }
        catch (Exception) { }
        config.ReplayEnableUi = options.EnableUi;
        config.ReplayLoadEnvironment = options.Environment;
        config.ReplayLoadJumpDistance = options.JumpDistance;
        config.ReplayIgnoreModifiers = options.IgnoreModifiers;
        config.ReplaySettingsInitialized = true;
        log("Replay settings initialized from " + source);
    }

    private async Task Index(ReplayVerification bl, int revision)
    {
        _indexing = true;
        Changed?.Invoke();
        try { await bl.IndexAsync(); }
        catch (Exception error) { log("BL replay index: " + error.GetType().Name); }
        if (!_context.CanPublish(revision)) return;
        _indexing = false;
        Recheck();
        LogBeatLeaderAvailability();
    }

    private void Recheck()
    {
        if (_score == null || _bl == null) return;
        try
        {
            var header = Indexing ? null : _bl.Find(_score);
            if (!ReferenceEquals(_header, header))
            {
                _headerEvent?.Dispose();
                _headerEvent = null;
                _header = header;
                var revision = _context.Revision;
                if (header != null) _headerEvent = _bl.ObserveHeader(header, () => Post(revision, Recheck));
            }
        }
        catch (Exception error) { log("BL replay lookup: " + error.GetType().Name); }
        Changed?.Invoke();
    }

    private void Post(int revision, Action apply)
    {
        _main?.Post(_ =>
        {
            if (_context.CanPublish(revision)) apply();
        }, null);
    }

    private void OnOperationReleased() => Post(_context.Revision, () =>
    {
        if (Status == "Waiting for replay operation") Status = "";
        Changed?.Invoke();
    });

    internal void Close(ReplayOwner owner)
    {
        if (Owns(owner)) Close();
    }

    internal void Close()
    {
        OperationReleased -= OnOperationReleased;
        _context.Replace(ReplayOwner.None);
        _score = null;
        Failed = false;
        _current = null;
        _key = null;
        _header = null;
        _indexing = false;
        _indexEvents?.Dispose();
        _headerEvent?.Dispose();
        _indexEvents = _headerEvent = null;
        if (_operation is { HandedOff: false } operation && !operation.Cancellation.IsCancellationRequested)
            { Record(operation, "cancelRequested", new { reason = "contextClosed" }); operation.Cancellation.Cancel(); }
    }

    public void Dispose()
    {
        Close();
        _bl?.Dispose();
        Changed = null;
    }

    internal async Task Act(ReplayOwner owner, bool save)
    {
        if (!Owns(owner) || save && owner == ReplayOwner.MyReplay) return;
        if (CanCancel(save))
        {
            var cancelling = _operation!;
            cancelling.CancellationRequested = true;
            Record(cancelling, "cancelRequested", new { reason = "user" });
            Publish("Cancelling");
            log($"{owner} {_score?.Provider} replay cancellation requested");
            cancelling.Cancellation.Cancel();
            return;
        }
        var score = _score;
        if (score == null || _current?.Invoke() != true || Busy || (BeatLeader && Indexing)) return;
        if (!BeatLeader && !save && _ss == null) ResolveScoreSaber();
        if ((save ? SaveError : WatchError) is { } unavailable)
        {
            RecordAvailability();
            Publish(unavailable);
            return;
        }
        if (!_context.TryBegin(owner, ref _operationGate)) return;
        var operation = new Operation(save, _context.Revision)
        {
            Id = journal.NextId(), Started = System.Diagnostics.Stopwatch.GetTimestamp(),
            Provider = score.Provider, Owner = owner
        };
        Record(operation, "started");
        _operation = operation;
        Failed = false;
        var token = operation.Cancellation.Token;
        var outcome = "Replay operation failed";
        Action<bool>? completeReturn = null;
        var launched = false;
        var missingReplay = false;
        string? errorCategory = null;
        try
        {
            if (BeatLeader && owner != ReplayOwner.ScoreDetails) InitializeSettings();
            var options = Options;
            log($"{owner} {score.Provider} replay {(save ? "save/open" : "watch")} accepted");
            if (save && Saved)
            {
                Handoff();
                _bl!.Open(score, menu, flow!);
                outcome = "Opened in Replay Manager";
            }
            else
            {
                Publish(owner == ReplayOwner.MyReplay ? "Preparing replay" : "Loading replay");
                outcome = save
                    ? await _bl!.SaveAsync(score, Progress, Handoff, token, Observe)
                    : score.Provider == RatingProvider.BeatLeader
                        ? await _bl!.WatchAsync(score, options, Progress, Handoff, () => launched = true, log, token, Observe)
                        : await _ss!.PlayAsync(score, _key!.Value, () => Progress("Downloading replay"), Handoff, () => launched = true, token, Observe);
                missingReplay = outcome == ReplayRules.MissingScoreSaberReplay;
            }
        }
        catch (OperationCanceledException) { outcome = "Replay operation cancelled"; }
        catch (Exception error)
        {
            errorCategory = error is ReplayUnavailableException ? "unavailable" : error.GetBaseException().GetType().Name;
            outcome = error is ReplayUnavailableException ? error.Message : "Replay service failed";
            missingReplay = error is ReplayUnavailableException { Missing: true };
            log($"{owner} {score.Provider} replay error: " + error.GetBaseException().GetType().Name);
        }
        finally
        {
            var cancelled = token.IsCancellationRequested || outcome == "Replay operation cancelled";
            errorCategory ??= missingReplay ? "missingReplay" : outcome switch
            {
                "BeatLeader replay already active" => "alreadyPlaying",
                "BeatLeader cannot launch this replay map" => "mapIncompatible",
                "BeatLeader replay launch not confirmed" => "launchUnconfirmed",
                "SS replay map unavailable" => "mapUnavailable",
                "SS replay modifiers unavailable" => "modifiersUnavailable",
                _ => !cancelled && !save && !operation.HandedOff ? "unavailable" : null
            };
            Record(operation, cancelled ? "cancelled" : launched && score.Provider == RatingProvider.BeatLeader ? "launchConfirmed"
                : operation.HandedOff ? "handoffFinished" : "finished", new { handedOff = operation.HandedOff,
                    launchConfirmed = launched && score.Provider == RatingProvider.BeatLeader, missingReplay, errorCategory },
                DiagnosticJournal.Milliseconds(operation.Started));
            _operation = null;
            operation.Cancellation.Dispose();
            Interlocked.Exchange(ref _operationGate, 0);
            completeReturn?.Invoke(launched);
            OperationReleased?.Invoke();
            log($"{owner} {score.Provider}: {outcome}");
            if (_context.CanPublish(operation.Revision))
            {
                if (missingReplay && !cancelled) _missingReplay = (score, outcome);
                Failed = !save && !cancelled && !launched;
                Publish(outcome);
                if (BeatLeader) Recheck();
            }
            else if (_score != null) { Status = ""; Changed?.Invoke(); }
        }

        void Observe(string detail, double ms, long bytes) => Record(operation, detail, ms: ms, value: bytes);

        void Progress(string status)
        {
            Volatile.Write(ref operation.Progress, status);
            if (Interlocked.Exchange(ref operation.ProgressPosted, 1) != 0) return;
            Post(operation.Revision, () =>
            {
                Interlocked.Exchange(ref operation.ProgressPosted, 0);
                if (ReferenceEquals(_operation, operation) && !operation.HandedOff && !token.IsCancellationRequested
                    && Volatile.Read(ref operation.Progress) is { } latest)
                {
                    var downloading = latest.StartsWith("Downloading", StringComparison.Ordinal);
                    if (downloading && !operation.DownloadStarted) log($"{owner} {score.Provider} replay download started");
                    operation.DownloadStarted = downloading;
                    Publish(latest);
                }
            });
        }
        void Handoff()
        {
            token.ThrowIfCancellationRequested();
            if (!_context.CanPublish(operation.Revision) || _current?.Invoke() != true)
            {
                log($"{owner} {score.Provider} replay context expired");
                throw new OperationCanceledException();
            }
            operation.HandedOff = true;
            Record(operation, "handedOff");
            if (!save) completeReturn = capturePage(score, owner);
            var status = save && !Saved ? "Saving replay" : "Handing off to replay service";
            log($"{owner} {score.Provider}: {status}");
            Publish(status);
        }
    }

    private void Publish(string message)
    {
        if (Status == message) return;
        Status = message;
        Changed?.Invoke();
    }
}

internal sealed class ReplayUnavailableException(string? message, bool missing = false) : InvalidOperationException(message ?? "Replay service unavailable")
{
    internal bool Missing => missing;
}
