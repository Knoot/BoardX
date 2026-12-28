using System;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using HMUI;
using IPA.Loader;
using Zenject;
using static BoardX.BeatLeaderContract;

namespace BoardX;

internal sealed class ReplayVerification : IDisposable
{
    private readonly Assembly _assembly;
    private readonly Action<string> _debug;
    private readonly Type _replay, _info, _hashProvider, _replayInfo, _settings, _ui, _player;
    private readonly FieldInfo _replayInfoField;
    private readonly DownloadContract? _download;
    private readonly ManagerContract? _manager;
    private readonly LaunchContract? _launch;
    private IDisposable? _finishObserver;
    private bool _disposed;
    internal string? DownloadError { get; }
    internal string? ManagerError { get; }
    internal string? WatchError { get; }
    internal bool IsPlaying => _launch?.Active.GetValue(null) is true;

    internal ReplayVerification(Action<string> log)
    {
        _debug = log;
        _assembly = PluginManager.GetPluginFromId("BeatLeader")?.Assembly
            ?? throw new ReplayUnavailableException("BeatLeader not installed");
        log("BL replay " + _assembly.GetName().Version);
        _replay = Need("Models.Replay.Replay");
        _info = Need("Models.Replay.ReplayInfo");
        _hashProvider = Need("Models.IReplayHashProvider");
        _replayInfo = Need("Models.IReplayInfo");
        _settings = Need("Models.ReplayerSettings");
        _ui = Need("Models.ReplayerUISettings");
        _player = Need("Models.Player");
        _replayInfoField = Field(_replay, "info", false, _info);
        _download = Bind(ResolveDownload, out var downloadError);
        DownloadError = downloadError;
        _manager = Bind(ResolveManager, out var managerError);
        ManagerError = managerError;
        _launch = Bind(ResolveLaunch, out var watchError);
        WatchError = watchError;
        log($"BL replay: download={_download?.Variant ?? DownloadError}; manager={ManagerError ?? "available"}; watch={WatchError ?? "available"}");

        static T? Bind<T>(Func<T> resolve, out string? diagnostic) where T : class
        {
            try { var result = resolve(); diagnostic = null; return result; }
            catch (Exception error) { diagnostic = error.Message; return null; }
        }
    }

    private Type Need(string name) => RequireType(_assembly.GetType, "BeatLeader." + name);
    private object? UserSettings => Property(_settings, "UserSettings", true, _settings).GetValue(null);
    private object Ui(object settings) => Property(_settings, "UISettings", false, _ui).GetValue(settings)
        ?? throw new ReplayUnavailableException("BL replay UI settings unavailable");

    internal ReplayOptions Import()
    {
        var settings = UserSettings ?? throw new ReplayUnavailableException("BL user replay settings unavailable");
        bool Get(Type type, string name, object instance) => (bool)Property(type, name, false, typeof(bool)).GetValue(instance)!;
        return new ReplayOptions(!Get(_ui, "ShowUIOnPause", Ui(settings)), Get(_settings, "LoadPlayerEnvironment", settings),
            Get(_settings, "LoadPlayerJumpDistance", settings), Get(_settings, "IgnoreModifiers", settings));
    }

    private object CreateSettings(ReplayOptions options)
    {
        var source = UserSettings ?? Property(_settings, "DefaultSettings", true, _settings).GetValue(null)
            ?? throw new ReplayUnavailableException("BL replay settings unavailable");
        var clone = ReplaySettingsCopy.Copy(source);
        var cameras = Property(_settings, "CameraSettings", false, Need("Models.ReplayerCameraSettings")).GetValue(clone);
        if (cameras != null)
        {
            CopyDefaultViews("VRCameraViews", "DefaultVRViews");
            CopyDefaultViews("FpfcCameraViews", "DefaultFpfcViews");
        }
        Property(_ui, "ShowUIOnPause", false, typeof(bool)).SetValue(Ui(clone), !options.EnableUi);
        Property(_settings, "LoadPlayerEnvironment", false, typeof(bool)).SetValue(clone, options.Environment);
        Property(_settings, "LoadPlayerJumpDistance", false, typeof(bool)).SetValue(clone, options.JumpDistance);
        Property(_settings, "IgnoreModifiers", false, typeof(bool)).SetValue(clone, options.IgnoreModifiers);
        return clone;

        void CopyDefaultViews(string property, string field)
        {
            var cameraType = cameras!.GetType();
            var list = Property(cameraType, property, false, typeof(System.Collections.Generic.List<>).MakeGenericType(Need("Models.ICameraView")));
            if (list.GetValue(cameras) != null) return;
            var stock = Field(cameraType, field, true).GetValue(null) ?? throw new ReplayUnavailableException("BL camera defaults unavailable");
            var materialized = Activator.CreateInstance(list.PropertyType, new[] { stock })!;
            list.SetValue(cameras, ReplaySettingsCopy.Copy(materialized));
        }
    }

    private DownloadContract ResolveDownload()
    {
        var request = Need("WebRequests.IWebRequest`1").MakeGenericType(_replay);
        if (!typeof(IDisposable).IsAssignableFrom(request)) throw new MissingMemberException("BL replay request is not disposable");
        var (variant, send) = ReplayContracts.ResolveBeatLeaderDownload(_assembly.GetType, request);
        var state = Need("WebRequests.RequestState");
        Property(request, "FailReason", false, typeof(string));
        Property(request, "UploadProgress", false, typeof(float));
        Property(request, "OverallProgress", false, typeof(float));
        return new DownloadContract(variant, send, Method(request, "Join", false, typeof(Task<>).MakeGenericType(request)),
            Method(request, "Cancel", false, typeof(void)), Property(request, "Result", false, _replay),
            Property(request, "RequestStatusCode", false, typeof(HttpStatusCode)),
            Property(request, "RequestState", false, state),
            Property(request, "DownloadProgress", false, typeof(float)),
            Event(request, "StateChangedEvent", request, state, typeof(string)),
            Event(request, "ProgressChangedEvent", request, typeof(float), typeof(float), typeof(float)));
    }

    private ManagerContract ResolveManager()
    {
        var manager = Need("Utils.ReplayManager");
        var header = Need("Models.IReplayHeader");
        var saveResult = Need("Models.ReplaySavingResult");
        return new ManagerContract(Property(manager, "IsLoading", true, typeof(bool)),
            Method(manager, "StartLoadingIfNeverLoaded", true, typeof(bool)),
            Method(manager, "WaitForLoadingAsync", true, typeof(Task)),
            Method(manager, "FindReplayByHash", true, header, _hashProvider),
            Method(header, "LoadReplayAsync", false, typeof(Task<>).MakeGenericType(_replay), typeof(CancellationToken)),
            Method(manager, "SaveAnyReplayAsync", true, typeof(Task<>).MakeGenericType(saveResult), _replay,
                Need("Models.PlayEndData"), typeof(CancellationToken)),
            Property(header, "ReplayInfo", false, _replayInfo),
            Property(header, "FileStatus", false, Need("Models.FileStatus")),
            Field(saveResult, "Header", false, header), Field(saveResult, "Error", false, Need("Models.ReplaySavingError")),
            Property(saveResult, "Ok", false, typeof(bool)),
            Method(Need("IReplayerViewNavigator"), "NavigateToReplayManager", false, typeof(void), typeof(FlowCoordinator), header));
    }

    private LaunchContract ResolveLaunch()
    {
        var loader = Need("Replayer.ReplayerMenuLoader");
        var launcher = Need("Replayer.ReplayerLauncher");
        var data = Need("Models.ReplayLaunchData");
        var optional = typeof(Nullable<>).MakeGenericType(Need("Models.AbstractReplay.BattleRoyaleReplayData"));
        return new LaunchContract(Property(loader, "Instance", true, loader),
            Method(loader, "CanLaunchReplay", false, typeof(Task<bool>), _info),
            Method(loader, "StartReplayAsync", false, typeof(Task<bool>), _replay, Need("Models.IPlayer"), optional,
                _settings, typeof(Action), typeof(CancellationToken)),
            Property(launcher, "IsStartedAsReplay", true, typeof(bool)), Property(launcher, "LaunchData", true, data),
            Property(data, "Settings", false, _settings), Event(launcher, "ReplayWasStartedEvent", data),
            Event(launcher, "ReplayWasFinishedEvent", data));
    }

    internal bool IsIndexing => _manager?.Loading.GetValue(null) is true;

    internal async Task IndexAsync()
    {
        if (_manager is not { } manager) return;
        manager.Start.Invoke(null, null);
        await (Task)manager.Wait.Invoke(null, null)!;
    }

    internal IDisposable ObserveIndex(Action changed)
    {
        var manager = Need("Utils.ReplayManager");
        var header = Need("Models.IReplayHeader");
        return new Subscriptions(new[] { Event(manager, "ReplayAddedEvent", header), Event(manager, "ReplayDeletedEvent", header),
            Event(manager, "AllReplaysDeletedEvent"), Event(manager, "LoadingStartedEvent"),
            Event(manager, "LoadingFinishedEvent", typeof(bool)) }, changed);
    }

    internal IDisposable ObserveHeader(object header, Action changed) =>
        new Subscription(Event(Need("Models.IReplayHeader"), "StatusChangedEvent", Need("Models.FileStatus")), header, _ => changed());

    internal object? Find(ScoreOverview score)
    {
        if (score.AttemptBaseScore.HasValue || _manager is not { } manager || !ReplayRules.TryTimestamp(score.Timeset, out _)) return null;
        var search = Activator.CreateInstance(Need("Models.Score"))!;
        Field(search.GetType(), "originalPlayer", false, _player).SetValue(search, Player(score));
        Field(search.GetType(), "timeSet", false, typeof(string)).SetValue(search, score.Timeset);
        var header = manager.Find.Invoke(null, new[] { search });
        return ValidHeader(score, header) ? header : null;
    }

    private bool ValidHeader(ScoreOverview score, object? header) => _manager is { } manager && header != null
        && ReplayRules.IsSaved(manager.FileStatus.GetValue(header)?.ToString())
        && Matches(score, manager.Info.GetValue(header), remote: false);

    private bool Matches(ScoreOverview score, object? info, bool remote)
    {
        if (info == null) return false;
        string? Get(Type type, string name) => Property(type, name, false, typeof(string)).GetValue(info) as string;
        var playerId = Get(_hashProvider, "PlayerID");
        var hash = Get(_replayInfo, "SongHash");
        var difficulty = Get(_replayInfo, "SongDifficulty");
        var mode = Get(_replayInfo, "SongMode");
        if (!remote)
            return ReplayRules.MatchesLocalBeatLeader(score, playerId, hash, difficulty, mode, ReadTimestamp);

        var rawTimestamp = Field(_info, "timestamp", false, typeof(string)).GetValue(info) as string;
        if (score.AttemptBaseScore.HasValue)
            return Field(_info, "score", false, typeof(int)).GetValue(info) is int value
                && ReplayRules.MatchesAttempt(score, playerId, hash, difficulty, mode, value, rawTimestamp);

        var matches = ReplayRules.MatchesRemoteBeatLeader(score, hash, difficulty, mode, rawTimestamp, ReadTimestamp);
        if (!StringComparer.Ordinal.Equals(score.PlayerId, playerId))
            _debug("BL remote replay: Player ID mismatch (REST/BSOR); validation " + (matches ? "accepted" : "rejected"));
        return matches;

        long? ReadTimestamp()
        {
            try { return (long)Property(_hashProvider, "Timestamp", false, typeof(long)).GetValue(info)!; }
            catch (TargetInvocationException error) when (error.InnerException is FormatException or OverflowException or ArgumentNullException)
            { return null; }
        }
    }

    private object Player(ScoreOverview score)
    {
        var player = Activator.CreateInstance(_player)!;
        Field(_player, "id", false, typeof(string)).SetValue(player, score.PlayerId);
        Field(_player, "name", false, typeof(string)).SetValue(player, score.Name ?? "?");
        return player;
    }

    private async Task<object> Download(ScoreOverview score, Action<string> progress, CancellationToken token, Action<string, double, long>? observe = null)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        observe?.Invoke("remoteDownloadStarted", 0, 0);
        var contract = _download ?? throw new ReplayUnavailableException(DownloadError);
        var uri = score.ReplayUri ?? throw new ReplayUnavailableException("BL replay unavailable");
        token.ThrowIfCancellationRequested();
        var request = contract.Send.Invoke(null, new object[] { uri.OriginalString, CancellationToken.None })!;
        using var owned = (IDisposable)request;
        void Report()
        {
            try
            {
                var percent = (float)contract.Progress.GetValue(request)!;
                if (contract.State.GetValue(request)?.ToString() == "Started")
                    progress(percent >= 0 && percent <= 1 ? $"Downloading {percent:P0}" : "Downloading replay");
            }
            catch (Exception) { }
        }
        using var cancellation = token.Register(() =>
        {
            try { contract.Cancel.Invoke(request, null); } catch (Exception) { }
        });
        var completion = (Task)contract.Join.Invoke(request, null)!;
        try
        {
            using var state = new Subscription(contract.StateEvent, request, _ => Report());
            using var updates = new Subscription(contract.ProgressEvent, request, _ => Report());
            Report();
            await completion;
        }
        catch
        {
            // Even a failed hook must not dispose a request while its internal task is still running.
            if (!completion.IsCompleted) await completion;
            throw;
        }
        token.ThrowIfCancellationRequested();
        observe?.Invoke("remoteDownloadFinished", DiagnosticJournal.Milliseconds(started), 0);
        progress("Checking replay");
        var status = contract.Status.GetValue(request) as HttpStatusCode?;
        if (status == null || !ReplayRules.IsCompletedDownload((int)status, contract.State.GetValue(request)?.ToString()))
            throw new ReplayUnavailableException("BL replay download failed", missing: status is HttpStatusCode.NotFound or HttpStatusCode.Gone);
        var replay = contract.Result.GetValue(request) ?? throw new ReplayUnavailableException("BL replay response was empty");
        if (!Matches(score, _replayInfoField.GetValue(replay), remote: true))
        {
            observe?.Invoke("identityRejected", 0, 0);
            throw new ReplayUnavailableException("BL replay does not match the selected result");
        }
        observe?.Invoke("identityCompatible", 0, 0);
        return replay;
    }

    internal async Task<string> WatchAsync(ScoreOverview score, ReplayOptions options,
        Action<string> progress, Action handoff, Action confirmedLaunch, Action<string> log, CancellationToken token, Action<string, double, long>? observe = null)
    {
        var launch = _launch ?? throw new ReplayUnavailableException(WatchError);
        if (IsPlaying) return "BeatLeader replay already active";
        object settings;
        try { settings = CreateSettings(options); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or TargetInvocationException)
        {
            throw new ReplayUnavailableException("BL replay settings could not be copied safely");
        }
        try { await IndexAsync(); }
        catch (Exception) { log("BL local index unavailable during watch"); }
        token.ThrowIfCancellationRequested();
        object? replay = null;
        if (Find(score) is { } header && _manager is { } manager
            && manager.FileStatus.GetValue(header)?.ToString() is "Unloaded" or "Loaded")
        {
            progress("Loading saved replay");
            var localStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            observe?.Invoke("localLoadStarted", 0, 0);
            try
            {
                // In some BL builds cancellation can interrupt the header while it owns its semaphore.
                replay = await Result(manager.Load.Invoke(header, new object[] { CancellationToken.None })!);
                if (replay != null && !Matches(score, _replayInfoField.GetValue(replay), remote: false))
                { observe?.Invoke("identityRejected", 0, 0); replay = null; }
                if (replay != null) observe?.Invoke("identityCompatible", DiagnosticJournal.Milliseconds(localStarted), 0);
            }
            catch (Exception) { replay = null; }
        }
        token.ThrowIfCancellationRequested();
        replay ??= await Download(score, progress, token, observe);
        token.ThrowIfCancellationRequested();
        var loader = launch.Instance.GetValue(null) ?? throw new ReplayUnavailableException("BL menu loader unavailable");
        if (!await (Task<bool>)launch.CanLaunch.Invoke(loader, new[] { _replayInfoField.GetValue(replay) })!)
            { observe?.Invoke("mapIncompatible", 0, 0); return "BeatLeader cannot launch this replay map"; }
        observe?.Invoke("mapCompatible", 0, 0);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool Own(object? data) => data != null && ReferenceEquals(launch.Settings.GetValue(data), settings);
        using var start = new Subscription(launch.Started, null, data => { if (Own(data)) started.TrySetResult(true); });
        handoff();
        Interlocked.Exchange(ref _finishObserver, null)?.Dispose();
        var finish = new Subscription(launch.Finished, null, data =>
        {
            if (!Own(data)) return;
            log("BL replay returned");
            Interlocked.Exchange(ref _finishObserver, null)?.Dispose();
        });
        _finishObserver = finish;
        bool confirmed = false;
        try
        {
            await (Task<bool>)launch.Start.Invoke(loader, new[] { replay, Player(score), null, settings, null, CancellationToken.None })!;
            if (!started.Task.IsCompleted && !(IsPlaying && Own(launch.Data.GetValue(null))))
                await Task.WhenAny(started.Task, Task.Delay(TimeSpan.FromSeconds(1)));
            confirmed = started.Task.IsCompleted || IsPlaying && Own(launch.Data.GetValue(null));
        }
        finally
        {
            if ((!confirmed || _disposed) && ReferenceEquals(Interlocked.CompareExchange(ref _finishObserver, null, finish), finish))
                finish.Dispose();
        }
        if (!confirmed) return "BeatLeader replay launch not confirmed";
        confirmedLaunch();
        if (int.TryParse(score.ScoreId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            try
            {
                foreach (var space in new[] { _download?.Variant ?? "APIV2", "API", "APIV2" }.Distinct())
                {
                    var counter = _assembly.GetType("BeatLeader." + space + ".SendViewReplayRequest");
                    if (counter == null) continue;
                    Method(counter, "Send", true, typeof(void), typeof(int)).Invoke(null, new object[] { id });
                    break;
                }
            }
            catch (Exception) { log("BL replay view tracking unavailable"); }
        }
        return "BeatLeader replay started";
    }

    internal async Task<string> SaveAsync(ScoreOverview score, Action<string> progress, Action writing, CancellationToken token, Action<string, double, long>? observe = null)
    {
        var manager = _manager ?? throw new ReplayUnavailableException(ManagerError);
        await IndexAsync();
        token.ThrowIfCancellationRequested();
        if (Find(score) != null) return "Replay already saved";
        var replay = await Download(score, progress, token, observe);
        token.ThrowIfCancellationRequested();
        writing();
        var result = await Result(manager.Save.Invoke(null, new[] { replay, null, CancellationToken.None })!);
        if (result == null) return "Replay save returned no result";
        var saved = manager.Ok.GetValue(result) is true;
        var error = manager.Error.GetValue(result)?.ToString();
        var localMatch = saved ? ValidHeader(score, manager.Header.GetValue(result)) && Find(score) != null
            : error == "AlreadyExists" && Find(score) != null;
        return ReplayRules.BeatLeaderSaveStatus(saved, error, localMatch);
    }

    internal void Open(ScoreOverview score, DiContainer menu, FlowCoordinator flow)
    {
        var manager = _manager ?? throw new ReplayUnavailableException(ManagerError);
        var header = Find(score) ?? throw new ReplayUnavailableException("Saved replay no longer available");
        var navigator = menu.TryResolve(Need("IReplayerViewNavigator")) ?? throw new ReplayUnavailableException("BL navigator unavailable");
        manager.Navigate.Invoke(navigator, new[] { (object)flow, header });
    }

    private static async Task<object?> Result(object task)
    {
        await (Task)task;
        return task.GetType().GetProperty("Result")!.GetValue(task);
    }

    private static EventInfo Event(Type type, string name, params Type[] signature)
    {
        var @event = type.GetEvent(name) ?? throw new MissingMemberException(type.FullName, name);
        Method(@event.EventHandlerType!, "Invoke", false, typeof(void), signature);
        return @event;
    }

    public void Dispose()
    {
        _disposed = true;
        Interlocked.Exchange(ref _finishObserver, null)?.Dispose();
    }

    private sealed class Subscription : IDisposable
    {
        private readonly EventInfo _event;
        private readonly object? _target;
        private readonly Delegate _handler;
        internal Subscription(EventInfo @event, object? target, Action<object?> callback)
        {
            _event = @event;
            _target = target;
            var type = @event.EventHandlerType!;
            var parameters = type.GetMethod("Invoke")!.GetParameters().Select(p => Expression.Parameter(p.ParameterType)).ToArray();
            Expression argument = parameters.Length == 0 ? Expression.Constant(null, typeof(object)) : Expression.Convert(parameters[0], typeof(object));
            _handler = Expression.Lambda(type, Expression.Invoke(Expression.Constant(callback), argument), parameters).Compile();
            _event.AddEventHandler(target, _handler);
        }
        public void Dispose() => _event.RemoveEventHandler(_target, _handler);
    }

    private sealed class Subscriptions : IDisposable
    {
        private readonly System.Collections.Generic.List<IDisposable> _owned = new();
        internal Subscriptions(System.Collections.Generic.IEnumerable<EventInfo> events, Action changed)
        {
            try { foreach (var @event in events) _owned.Add(new Subscription(@event, null, _ => changed())); }
            catch { Dispose(); throw; }
        }
        public void Dispose() { foreach (var subscription in _owned) subscription.Dispose(); _owned.Clear(); }
    }

    private sealed record DownloadContract(string Variant, MethodInfo Send, MethodInfo Join, MethodInfo Cancel, PropertyInfo Result,
        PropertyInfo Status, PropertyInfo State, PropertyInfo Progress, EventInfo StateEvent, EventInfo ProgressEvent);
    private sealed record ManagerContract(PropertyInfo Loading, MethodInfo Start, MethodInfo Wait, MethodInfo Find, MethodInfo Load,
        MethodInfo Save, PropertyInfo Info, PropertyInfo FileStatus, FieldInfo Header, FieldInfo Error, PropertyInfo Ok, MethodInfo Navigate);
    private sealed record LaunchContract(PropertyInfo Instance, MethodInfo CanLaunch, MethodInfo Start, PropertyInfo Active,
        PropertyInfo Data, PropertyInfo Settings, EventInfo Started, EventInfo Finished);
}
