using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using LeaderboardCore.Models;

namespace BoardX;

// Read the destination before LeaderboardCore hides the outgoing leaderboard.
internal sealed class LeaderboardCoreSwitchObserver : IDisposable
{
    private const string Owner = "BoardX.Shadow.LeaderboardCoreSwitch";
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static LeaderboardCoreSwitchObserver? _active;
    private readonly Harmony _harmony = new(Owner);
    private readonly List<MethodInfo> _targets = new();
    private readonly Action<bool> _select;
    private readonly CustomLeaderboard _board;
    private FieldInfo _currentIndex = null!;
    private FieldInfo _orderedBoards = null!;

    internal LeaderboardCoreSwitchObserver(CustomLeaderboard board, Action<bool> select)
    {
        _board = board;
        _select = select;
    }

    internal bool Attach()
    {
        var navigation = typeof(CustomLeaderboard).Assembly.GetType(
            "LeaderboardCore.UI.ViewControllers.LeaderboardNavigationButtonsController");
        if (navigation?.GetField("currentIndex", PrivateInstance) is not { } index || index.FieldType != typeof(int)
            || navigation.GetField("orderedCustomLeaderboards", PrivateInstance) is not { } ordered
            || !typeof(IList).IsAssignableFrom(ordered.FieldType)) return false;
        _currentIndex = index;
        _orderedBoards = ordered;
        var left = navigation.GetMethod("LeftButtonClick", PrivateInstance, null, Type.EmptyTypes, null);
        var right = navigation.GetMethod("RightButtonClick", PrivateInstance, null, new[] { typeof(CustomLeaderboard) }, null);
        var switchToIndex = navigation.GetMethod("SwitchToIndex", PrivateInstance, null,
            new[] { typeof(int), typeof(CustomLeaderboard) }, null);
        var show = typeof(CustomLeaderboard).GetMethod("Show", PrivateInstance, null,
            new[] { typeof(BeatSaberMarkupLanguage.FloatingScreen.FloatingScreen), typeof(UnityEngine.Vector3),
                typeof(PlatformLeaderboardViewController) }, null);
        if (left == null || right == null || switchToIndex == null || show == null) return false;
        _active?.Dispose();
        _active = this;
        Patch(left, nameof(BeforeLeft));
        Patch(right, nameof(BeforeRight));
        Patch(switchToIndex, nameof(BeforeIndexedSwitch));
        Patch(show, nameof(BeforeShow));
        return true;
    }

    private void Patch(MethodInfo target, string prefix)
    {
        _targets.Add(target);
        _harmony.Patch(target, prefix: new HarmonyMethod(typeof(LeaderboardCoreSwitchObserver), prefix));
    }

    private static void BeforeLeft(object __instance) => RelativeSwitch(__instance, -1);
    private static void BeforeRight(object __instance) => RelativeSwitch(__instance, 1);

    private static void RelativeSwitch(object instance, int offset)
    {
        try
        {
            if (_active is { } observer && observer._currentIndex.GetValue(instance) is int index)
                observer.SelectIndexed(instance, index + offset);
        }
        catch (Exception) { }
    }

    private static void BeforeIndexedSwitch(object __instance, int __0)
    {
        try { _active?.SelectIndexed(__instance, __0); }
        catch (Exception) { }
    }

    private void SelectIndexed(object instance, int index)
    {
        if (_orderedBoards.GetValue(instance) is IList boards)
            _select(index >= 1 && index <= boards.Count && ReferenceEquals(boards[index - 1], _board));
    }

    private static void BeforeShow(CustomLeaderboard __instance)
    {
        try { if (_active is { } observer) observer._select(ReferenceEquals(__instance, observer._board)); }
        catch (Exception) { }
    }

    public void Dispose()
    {
        if (ReferenceEquals(_active, this))
        {
            _active = null;
            foreach (var target in _targets) _harmony.Unpatch(target, HarmonyPatchType.Prefix, Owner);
        }
        _targets.Clear();
    }
}
