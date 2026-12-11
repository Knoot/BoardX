using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using HMUI;
using Zenject;

namespace BoardX;

// The menu owner outlives individual openings of Score Details.
internal sealed class ReplayTabController(BoardConfig config, DiContainer menu, BeatmapLevelsModel? levels,
    FlowCoordinator? flow, Action<string> log, Func<ScoreOverview, Action<bool>?> capturePage) : IDisposable
{
    private static int _operationGate;
    private static event Action? OperationReleased;
    private ReplayVerification? _bl;
    private ScoreSaberReplay? _ss;
    private string? _blError, _ssError;
    private ScoreOverview? _score;
    private BeatmapKey? _key;
    private Func<bool>? _current;
    private IDisposable? _indexEvents, _headerEvent;
    private object? _header;
    private SynchronizationContext? _main;
    private Operation? _operation;
    private int _revision;
    private bool _indexing;

    internal event Action? Changed;
    internal string Status { get; private set; } = "";
    internal bool BeatLeader => _score?.Provider == RatingProvider.BeatLeader;
    internal bool Busy => Volatile.Read(ref _operationGate) != 0;
    internal bool Saved => _header != null;
    internal bool Indexing => _indexing || _bl?.IsIndexing == true;
    internal bool CanCancelWatch => CanCancel(false);
    internal bool CanCancelSave => CanCancel(true);
    internal string? SettingsError => _bl == null ? _blError : null;
    internal string? WatchError => BeatLeader
        ? _blError ?? _bl?.WatchError ?? (_bl?.IsPlaying == true ? "BeatLeader replay already active" : null)
            ?? (_score?.ReplayUri == null && !Saved ? _bl?.DownloadError ?? "Replay unavailable" : null)
            ?? (!Saved ? _bl?.DownloadError : null)
        : _ssError ?? ReplayRules.ScoreSaberUnavailable(_score, ScoreSaberMapMatches);
    private bool? ScoreSaberMapMatches => _key is { } key && _score != null
        ? BoardLeaderboard.ToMap(key)?.Equals(_score.Map) == true : null;
    internal string? SaveError => _blError ?? _bl?.ManagerError
        ?? (Saved ? (flow == null ? "Replay Manager navigator unavailable" : null)
            : _bl?.DownloadError ?? (_score?.ReplayUri == null ? "Replay unavailable" : null));

    private sealed class Operation(bool save, int revision)
    {
        internal readonly bool Save = save;
        internal readonly int Revision = revision;
        internal readonly CancellationTokenSource Cancellation = new();
        internal bool HandedOff;
        internal bool DownloadStarted;
        internal string? Progress;
        internal int ProgressPosted;
    }

    private bool CanCancel(bool save) => _operation is { HandedOff: false, DownloadStarted: true } op && op.Save == save
        && op.Revision == _revision && !op.Cancellation.IsCancellationRequested;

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

    internal void Open(ScoreOverview score, BeatmapKey? key, Func<bool> current)
    {
        Close();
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
            InitializeSettings();
            if (_bl is { ManagerError: null } bl)
            {
                var revision = _revision;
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
            log($"SS replay availability: validScoreId={ReplayRules.TryScoreId(score.ScoreId, out _)}; hasReplay={availability}; "
                + $"BeatmapKey={(_key == null ? "missing" : ScoreSaberMapMatches == true ? "matching" : "mismatch")}; "
                + $"services={(_ss == null ? _ssError : "resolved")}; watch={WatchError ?? "available"}");
        }
        Changed?.Invoke();
    }

    private void LogBeatLeaderAvailability()
    {
        if (_score == null) return;
        log($"BL replay availability: sourceLink={(_score.ReplayUri != null || _score.ReplayLinkError is not (null or "missing"))}; "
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
        if (revision != _revision) return;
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
                var revision = _revision;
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
            if (revision == _revision && _score != null) apply();
        }, null);
    }

    private void OnOperationReleased() => Post(_revision, () =>
    {
        if (Status == "Waiting for replay operation") Status = "";
        Changed?.Invoke();
    });

    internal void Close()
    {
        OperationReleased -= OnOperationReleased;
        _revision++;
        _score = null;
        _current = null;
        _key = null;
        _header = null;
        _indexing = false;
        _indexEvents?.Dispose();
        _headerEvent?.Dispose();
        _indexEvents = _headerEvent = null;
        if (_operation is { HandedOff: false } operation && !operation.Cancellation.IsCancellationRequested)
            operation.Cancellation.Cancel();
    }

    public void Dispose()
    {
        Close();
        _bl?.Dispose();
        Changed = null;
    }

    internal async Task Act(bool save)
    {
        if (CanCancel(save))
        {
            var cancelling = _operation!;
            Publish("Cancelling");
            cancelling.Cancellation.Cancel();
            return;
        }
        var score = _score;
        if (score == null || _current?.Invoke() != true || Busy || (BeatLeader && Indexing)) return;
        if (!BeatLeader && !save && _ss == null) ResolveScoreSaber();
        if ((save ? SaveError : WatchError) is { } unavailable)
        {
            Publish(unavailable);
            return;
        }
        if (Interlocked.CompareExchange(ref _operationGate, 1, 0) != 0) return;
        var operation = new Operation(save, _revision);
        _operation = operation;
        var options = Options;
        var token = operation.Cancellation.Token;
        var outcome = "Replay operation failed";
        Action<bool>? completeReturn = null;
        var launched = false;
        try
        {
            log(save ? "BL replay save/open accepted" : score.Provider + " replay watch accepted");
            if (save && Saved)
            {
                Handoff();
                _bl!.Open(score, menu, flow!);
                outcome = "Opened in Replay Manager";
            }
            else
            {
                Publish("Loading replay");
                outcome = save
                    ? await _bl!.SaveAsync(score, Progress, Handoff, token)
                    : score.Provider == RatingProvider.BeatLeader
                        ? await _bl!.WatchAsync(score, options, Progress, Handoff, () => launched = true, log, token)
                        : await _ss!.PlayAsync(score, _key!.Value, () => Progress("Downloading replay"), Handoff, () => launched = true, token);
            }
        }
        catch (OperationCanceledException) { outcome = "Replay operation cancelled"; }
        catch (Exception error)
        {
            outcome = error is ReplayUnavailableException ? error.Message : "Replay service failed";
            log("Replay error: " + error.GetBaseException().GetType().Name);
        }
        finally
        {
            _operation = null;
            operation.Cancellation.Dispose();
            Interlocked.Exchange(ref _operationGate, 0);
            completeReturn?.Invoke(launched);
            OperationReleased?.Invoke();
            log(outcome);
            if (operation.Revision == _revision && _score != null)
            {
                Publish(outcome);
                if (BeatLeader) Recheck();
            }
            else if (_score != null) { Status = ""; Changed?.Invoke(); }
        }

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
                    operation.DownloadStarted = latest.StartsWith("Downloading", StringComparison.Ordinal);
                    Publish(latest);
                }
            });
        }
        void Handoff()
        {
            token.ThrowIfCancellationRequested();
            if (operation.Revision != _revision || _current?.Invoke() != true) throw new OperationCanceledException();
            operation.HandedOff = true;
            if (!save) completeReturn = capturePage(score);
            var status = save && !Saved ? "Saving replay" : "Handing off to replay service";
            log(status);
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

internal sealed class ReplayUnavailableException(string? message) : InvalidOperationException(message ?? "Replay service unavailable");
