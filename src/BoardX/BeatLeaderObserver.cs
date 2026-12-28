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
    private int _generation;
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

    internal RankingModes Modes { get; set; } = RankingModes.Default;
    internal string? ApiVariant { get; private set; }

    internal void Attach()
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "BeatLeader")
            ?? throw new MissingMemberException("BeatLeader assembly is not loaded");
        Type? Find(string name) => assembly.GetType(name);
        var (variant, page, seek) = BeatLeaderContract.ResolveNavigationRequest(Find, typeof(BeatmapKey));
        ApiVariant = variant;
        var manager = BeatLeaderContract.RequireType(Find, "BeatLeader.DataManager.LeaderboardManager");
        var state = BeatLeaderContract.RequireType(Find, "BeatLeader.LeaderboardState");
        var player = BeatLeaderContract.RequireType(Find, "BeatLeader.DataManager.ProfileManager");
        var tableType = BeatLeaderContract.RequireType(Find, "BeatLeader.Models.LeaderboardType");
        if (!tableType.IsEnum || !Enum.IsDefined(tableType, "SongDiffPlayerScores"))
            throw BeatLeaderContract.Incompatible(tableType, "SongDiffPlayerScores", "enum value");
        var visibility = BeatLeaderContract.Method(manager, "OnIsVisibleChanged", false, typeof(void), typeof(bool));
        var update = BeatLeaderContract.Method(manager, "UpdateScores", false, typeof(void));
        _type = BeatLeaderContract.Field(state, "leaderboardType", true, tableType);
        _visible = BeatLeaderContract.Property(state, "IsVisible", true, typeof(bool));
        _map = BeatLeaderContract.Field(manager, "_lastSelectedBeatmap", false, typeof(BeatmapKey));
        _page = BeatLeaderContract.Field(manager, "_lastSelectedPage", false, typeof(int));
        _context = BeatLeaderContract.Property(manager, "Context", false, typeof(string));
        _scope = BeatLeaderContract.Property(manager, "Scope", false, typeof(string));
        _owner = BeatLeaderContract.Method(player, "TryGetUserId", true, typeof(bool), typeof(string).MakeByRefType());
        if (!_owner.GetParameters()[0].IsOut)
            throw BeatLeaderContract.Incompatible(player, "TryGetUserId", "out parameter");

        _active?.Dispose();
        _active = this;
        Patch(page, nameof(AfterPage));
        Patch(seek, nameof(AfterSeek));
        Patch(visibility, nameof(AfterVisibility));
        Patch(update, nameof(AfterUpdate));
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
            var navigation = ShadowNavigation.FromBeatLeaderRequest(mapHash, mapDiff, mapMode, userId, context, scope, page, observer.Modes);
            observer.Queue(() =>
            {
                if (observer.IsVisible && observer.IsPlayerTable) observer._navigation(navigation, false);
            });
        }
        catch (Exception) { }
    }

    private static void AfterSeek()
    {
        try
        {
            if (_active is { } observer && observer.IsVisible && observer.IsPlayerTable)
                observer.Queue(() => { if (observer.IsVisible && observer.IsPlayerTable) observer._stop("aroundMe"); });
        }
        catch (Exception) { }
    }

    private static void AfterUpdate()
    {
        try
        {
            if (_active is { } observer && observer.IsVisible && !observer.IsPlayerTable)
                observer.Queue(() => { if (observer.IsVisible && !observer.IsPlayerTable) observer._stop("clanTable"); });
        }
        catch (Exception) { }
    }

    private static void AfterVisibility(object __instance, bool __0)
    {
        try
        {
            if (_active is not { } observer) return;
            if (!__0) { observer.Queue(() => observer._stop("originalHidden")); return; }
            if (!observer.IsPlayerTable) { observer.Queue(() => { if (observer.IsVisible && !observer.IsPlayerTable) observer._stop("clanTable"); }); return; }
            var args = new object?[] { null };
            if (Equals(observer._owner.Invoke(null, args), true)
                && observer._map.GetValue(__instance) is BeatmapKey key && observer._page.GetValue(__instance) is int page
                && observer._context.GetValue(__instance) is string context && observer._scope.GetValue(__instance) is string scope)
            {
                var navigation = BoardLeaderboard.ToMap(key, observer.Modes) is { } map
                    ? ShadowNavigation.FromBeatLeader(map, args[0] as string, context, scope, page) : null;
                observer.Queue(() =>
                {
                    if (observer.IsVisible && observer.IsPlayerTable) observer._navigation(navigation, true);
                });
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
            var generation = _generation;
            _pending = () => { if (!_disposed && generation == _generation) action(); };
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

    internal void EndSelection()
    {
        lock (_gate) { ++_generation; _pending = null; _requests.Clear(); _responses.Clear(); }
    }

    public void Dispose()
    {
        var ownsHooks = ReferenceEquals(_active, this);
        if (ownsHooks) _active = null;
        lock (_gate) { _disposed = true; _pending = null; _requests.Clear(); _responses.Clear(); }
        if (ownsHooks)
            foreach (var target in _targets) _harmony.Unpatch(target, HarmonyPatchType.All, Owner);
        _targets.Clear();
    }
}
