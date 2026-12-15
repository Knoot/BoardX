using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using BoardX.Core;
using HMUI;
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
    private readonly Action<string, LeaderboardDestination, bool> _select;
    private readonly CustomLeaderboard _board;
    private FieldInfo _currentIndex = null!;
    private FieldInfo _orderedBoards = null!;
    private PropertyInfo _leaderboardView = null!;

    internal LeaderboardCoreSwitchObserver(CustomLeaderboard board, Action<string, LeaderboardDestination, bool> select)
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
        var showDefault = navigation.GetMethod("UnYeetDefault", PrivateInstance, null, Type.EmptyTypes, null);
        var leaderboardView = typeof(CustomLeaderboard).GetProperty("leaderboardViewController", PrivateInstance);
        if (left == null || right == null || switchToIndex == null || show == null || showDefault == null
            || leaderboardView == null) return false;
        _leaderboardView = leaderboardView;
        _active?.Dispose();
        _active = this;
        Patch(left, nameof(BeforeLeft));
        Patch(right, nameof(BeforeRight));
        Patch(switchToIndex, nameof(BeforeIndexedSwitch));
        Patch(show, nameof(BeforeShow));
        Patch(show, nameof(AfterShow), postfix: true);
        Patch(showDefault, nameof(AfterShowDefault), postfix: true);
        return true;
    }

    private void Patch(MethodInfo target, string callback, bool postfix = false)
    {
        if (!_targets.Contains(target)) _targets.Add(target);
        var hook = new HarmonyMethod(typeof(LeaderboardCoreSwitchObserver), callback);
        if (postfix) _harmony.Patch(target, postfix: hook);
        else _harmony.Patch(target, prefix: hook);
    }

    private static void BeforeLeft(object __instance) => RelativeSwitch(__instance, -1);
    private static void BeforeRight(object __instance) => RelativeSwitch(__instance, 1);

    private static void RelativeSwitch(object instance, int offset)
    {
        try
        {
            if (_active is { } observer && observer._currentIndex.GetValue(instance) is int index)
                observer.SelectIndexed(instance, index + offset, offset < 0 ? "LeftButtonClick" : "RightButtonClick");
        }
        catch (Exception) { }
    }

    private static void BeforeIndexedSwitch(object __instance, int __0)
    {
        try { _active?.SelectIndexed(__instance, __0, "SwitchToIndex"); }
        catch (Exception) { }
    }

    private void SelectIndexed(object instance, int index, string callback)
    {
        if (_orderedBoards.GetValue(instance) is IList boards)
            _select(callback, index >= 1 && index <= boards.Count && boards[index - 1] is CustomLeaderboard target
                ? Destination(target) : LeaderboardDestination.Other, false);
    }

    private LeaderboardDestination Destination(CustomLeaderboard target)
    {
        if (ReferenceEquals(target, _board)) return LeaderboardDestination.BoardX;
        return target.GetType().Assembly.GetName().Name switch
        {
            "BeatLeader" => LeaderboardDestination.BeatLeader,
            "ScoreSaber" => LeaderboardDestination.ScoreSaber,
            _ => LeaderboardDestination.Other
        };
    }

    private static void BeforeShow(CustomLeaderboard __instance)
    {
        try
        {
            if (_active is { } observer && ReferenceEquals(__instance, observer._board))
                observer._select("Show", LeaderboardDestination.BoardX, false);
        }
        catch (Exception) { }
    }

    private static void AfterShow(CustomLeaderboard __instance)
    {
        try
        {
            if (_active is { } observer && observer._leaderboardView.GetValue(__instance) is ViewController view
                && view.isActiveAndEnabled && view.isActivated)
                observer._select("Show", observer.Destination(__instance), true);
        }
        catch (Exception) { }
    }

    private static void AfterShowDefault(object __instance)
    {
        try
        {
            if (_active is not { } observer) return;
            // The installed LC restores its ScoreSaber adapter alongside the default view.
            var hasScoreSaber = __instance.GetType().GetField("scoreSaberCustomLeaderboard", PrivateInstance)
                ?.GetValue(__instance) != null;
            observer._select("UnYeetDefault", hasScoreSaber ? LeaderboardDestination.ScoreSaber : LeaderboardDestination.Other, true);
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        if (ReferenceEquals(_active, this))
        {
            _active = null;
            foreach (var target in _targets) _harmony.Unpatch(target, HarmonyPatchType.All, Owner);
        }
        _targets.Clear();
    }
}
