using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using BoardX.Core;

namespace BoardX;

// Read-only hooks on the installed BL player leaderboard. The queue holds only the latest event.
internal sealed partial class BeatLeaderObserver : IDisposable
{
    private const string Owner = "BoardX.Shadow.BeatLeader";
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static volatile BeatLeaderObserver? _active;
    private readonly Harmony _harmony = new(Owner);
    private readonly List<MethodInfo> _targets = new();
    private SynchronizationContext? _main;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly Action<ShadowNavigation?, bool> _navigation;
    private readonly Action<string> _stop;
    private readonly object _gate = new();
    private Action? _pending;
    private bool _queued;
    private volatile bool _disposed;
    private FieldInfo _type = null!;
    private FieldInfo _map = null!;
    private FieldInfo _page = null!;
    private PropertyInfo _visible = null!;
    private PropertyInfo _context = null!;
    private PropertyInfo _scope = null!;
    private MethodInfo _owner = null!;

    internal BeatLeaderObserver(Action<ShadowNavigation?, bool> navigation,
        Action<string> stop)
    { _main = SynchronizationContext.Current; _navigation = navigation; _stop = stop; }

    internal bool Attach()
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "BeatLeader");
        var request = assembly?.GetType("BeatLeader.APIV2.ScoresRequest");
        var manager = assembly?.GetType("BeatLeader.DataManager.LeaderboardManager");
        var state = assembly?.GetType("BeatLeader.LeaderboardState");
        var player = assembly?.GetType("BeatLeader.DataManager.ProfileManager");
        var page = request?.GetMethod("SendPage", Any, null,
            new[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(int) }, null);
        var seek = request?.GetMethod("SendSeek", Any, null,
            new[] { typeof(BeatmapKey), typeof(string), typeof(string), typeof(string) }, null);
        var visibility = manager?.GetMethod("OnIsVisibleChanged", Any, null, new[] { typeof(bool) }, null);
        var update = manager?.GetMethod("UpdateScores", Any, null, Type.EmptyTypes, null);
        if (page is not { IsStatic: true } || seek is not { IsStatic: true } || visibility == null || update == null
            || state?.GetField("leaderboardType", Any) is not { IsStatic: true } type
            || state.GetProperty("IsVisible", Any) is not { } visible
            || manager?.GetField("_lastSelectedBeatmap", Any) is not { FieldType: var mapType } map || mapType != typeof(BeatmapKey)
            || manager.GetField("_lastSelectedPage", Any) is not { FieldType: var pageType } lastPage || pageType != typeof(int)
            || manager.GetProperty("Context", Any) is not { } context || manager.GetProperty("Scope", Any) is not { } scope
            || player?.GetMethod("TryGetUserId", Any, null, new[] { typeof(string).MakeByRefType() }, null) is not { IsStatic: true } owner)
            return false;
        _type = type; _visible = visible; _map = map; _page = lastPage; _context = context; _scope = scope; _owner = owner;
        Patch(page, nameof(AfterPage));
        Patch(seek, nameof(AfterSeek));
        Patch(visibility, nameof(AfterVisibility));
        Patch(update, nameof(AfterUpdate));
        _active = this;
        return true;
    }

    private void Patch(MethodInfo target, string callback)
    {
        _targets.Add(target);
        _harmony.Patch(target, postfix: new HarmonyMethod(typeof(BeatLeaderObserver), callback));
    }

    private bool IsPlayerTable => _type.GetValue(null)?.ToString() == "SongDiffPlayerScores";
    private bool IsVisible => Equals(_visible.GetValue(null), true);

    private static void AfterPage(string userId, string mapHash, string mapDiff, string mapMode,
        string context, string scope, int page)
    {
        try
        {
            if (_active is not { } observer || !observer.IsVisible || !observer.IsPlayerTable) return;
            var navigation = ShadowNavigation.FromBeatLeaderRequest(mapHash, mapDiff, mapMode, userId, context, scope, page);
            observer.Queue(() => observer._navigation(navigation, false));
        }
        catch (Exception) { }
    }

    private static void AfterSeek()
    {
        try
        {
            if (_active is { } observer && observer.IsVisible && observer.IsPlayerTable)
                observer.Queue(() => observer._stop("aroundMe"));
        }
        catch (Exception) { }
    }

    private static void AfterUpdate()
    {
        try
        {
            if (_active is { } observer && observer.IsVisible && !observer.IsPlayerTable)
                observer.Queue(() => observer._stop("clanTable"));
        }
        catch (Exception) { }
    }

    private static void AfterVisibility(object __instance, bool __0)
    {
        try
        {
            if (_active is not { } observer) return;
            if (!__0) { observer.Queue(() => observer._stop("originalHidden")); return; }
            if (!observer.IsPlayerTable) { observer.Queue(() => observer._stop("clanTable")); return; }
            var args = new object?[] { null };
            if (Equals(observer._owner.Invoke(null, args), true)
                && observer._map.GetValue(__instance) is BeatmapKey key && observer._page.GetValue(__instance) is int page
                && observer._context.GetValue(__instance) is string context && observer._scope.GetValue(__instance) is string scope)
            {
                var navigation = BoardLeaderboard.ToMap(key) is { } map
                    ? ShadowNavigation.FromBeatLeader(map, args[0] as string, context, scope, page) : null;
                observer.Queue(() => observer._navigation(navigation, true));
            }
        }
        catch (Exception) { }
    }

    private void Queue(Action action)
    {
        // Unity callbacks can precede BoardX's map notification within the same event.
        if (_disposed) return;
        if (Environment.CurrentManagedThreadId == _ownerThread)
        {
            _main ??= SynchronizationContext.Current;
            action();
            return;
        }
        var main = _main;
        if (main == null) return;
        lock (_gate)
        {
            if (_disposed) return;
            _pending = action;
            if (_queued) return;
            _queued = true;
        }
        main.Post(_ =>
        {
            Action? next;
            lock (_gate)
            {
                next = _disposed ? null : _pending;
                _pending = null;
                _queued = false;
            }
            try { next?.Invoke(); }
            catch (Exception) { }
        }, null);
    }

    public void Dispose()
    {
        if (ReferenceEquals(_active, this)) _active = null;
        lock (_gate) { _disposed = true; _pending = null; _requests.Clear(); _responses.Clear(); }
        foreach (var target in _targets) _harmony.Unpatch(target, HarmonyPatchType.All, Owner);
        _targets.Clear();
    }
}
