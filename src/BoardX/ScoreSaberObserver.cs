using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BoardX.Core;
using HarmonyLib;
using HMUI;

namespace BoardX;

// Read-only postfix on the installed version's publication callback. Never reads credentials.
internal sealed class ScoreSaberObserver : IDisposable
{
    private const string Owner = "BoardX.Shadow.ScoreSaber";
    private static Action<BeatmapKey, int, IReadOnlyList<SnapshotRow>>? _publish;
    private static Action<BeatmapKey, int, bool>? _friends;
    private static Action<string>? _incompatible;
    private static Action? _hidden;
    private static Func<bool>? _canObserve;
    private readonly Harmony _harmony = new(Owner);
    private MethodInfo? _target;
    private MethodInfo? _hideTarget;
    private static int _publication;

    internal bool Attach(Action<BeatmapKey, int, IReadOnlyList<SnapshotRow>> publish, Action<string> incompatible,
        Action hidden, Func<bool> canObserve, Action<BeatmapKey, int, bool> friends)
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "ScoreSaber");
        var controller = assembly?.GetType("ScoreSaber.Features.Leaderboards.LeaderboardPresentationController");
        var state = assembly?.GetType("ScoreSaber.Features.Leaderboards.Domain.LeaderboardScreenState");
        if (controller == null || state == null) return false;
        var target = controller.GetMethod("ShowLoadedLeaderboard", Flags, null, new[] { state }, null);
        if (target == null) return false;
        var view = assembly?.GetType("ScoreSaber.Features.Leaderboards.Adapters.LeaderboardCore.ScoreSaberLeaderboardCoreViewController");
        var hide = view?.GetMethod("DidDeactivate", Flags, null, new[] { typeof(bool), typeof(bool) }, null);
        if (hide == null) return false;
        _harmony.Patch(target, postfix: new HarmonyMethod(typeof(ScoreSaberObserver), nameof(AfterPublished)));
        _target = target;
        _harmony.Patch(hide, postfix: new HarmonyMethod(typeof(ScoreSaberObserver), nameof(AfterHidden)));
        _hideTarget = hide;
        _publish = publish;
        _friends = friends;
        _incompatible = incompatible;
        _hidden = hidden;
        _canObserve = canObserve;
        return true;
    }

    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static object? Read(object? instance, string name)
    {
        if (instance == null) return null;
        var type = instance.GetType();
        return type.GetProperty(name, Flags)?.GetValue(instance) ?? type.GetField(name, Flags)?.GetValue(instance);
    }

    private static void AfterPublished(object __instance, object __0)
    {
        var publication = ++_publication;
        if (_canObserve?.Invoke() == true && OriginalVisible(__instance)) ReadPublication(__instance, __0);
        else if (_publish != null) _ = ReadAfterActivationAsync(__instance, __0, publication);
    }

    private static bool OriginalVisible(object instance)
    {
        try
        {
            return Read(instance, "_leaderboardViewController") is ViewController view
                && view.isActiveAndEnabled && view.isActivated;
        }
        catch (Exception) { return false; }
    }

    private static async Task ReadAfterActivationAsync(object instance, object state, int publication)
    {
        // A synchronous publication can precede BoardX seeing the level-detail activation.
        await Task.Yield();
        if (publication == _publication && _canObserve?.Invoke() == true) ReadPublication(instance, state);
    }

    private static void ReadPublication(object instance, object state)
    {
        var publish = _publish;
        if (publish == null || _canObserve?.Invoke() != true) return;
        try
        {
            if (Read(instance, "_leaderboardViewController") is not ViewController view || !view.isActiveAndEnabled
                || !view.isActivated) return;
            var session = Read(instance, "_leaderboardSession");
            if (!ReferenceEquals(Read(session, "CurrentState"), state) || !Equals(Read(state, "IsLoaded"), true)) return;
            var scope = Read(session, "_scope")?.ToString();
            var loader = Read(session, "_leaderboardLoader");
            var queryService = Read(loader, "_leaderboardQueryService");
            var settings = Read(Read(queryService, "_settings"), "Current");
            var leaderboard = Read(state, "Leaderboard");
            var details = Read(leaderboard, "LeaderboardInfo");
            if (Read(details, "BeatmapKey") is not BeatmapKey key
                || Read(session, "_beatmapKey") is not BeatmapKey selected || !key.Equals(selected)
                || Read(session, "_page") is not int page || page < 1)
            { _incompatible?.Invoke("invalidPublishedMapOrPage"); return; }
            var hideNa = Read(settings, "hideNAScoresFromLeaderboard");
            if (scope == "Friends")
            {
                if (!Equals(Read(Read(details, "Leaderboard"), "RealmId"), 1))
                { _incompatible?.Invoke("friendsRealmUnavailable"); return; }
                if (hideNa is not bool hide)
                { _incompatible?.Invoke("friendsHideNaUnavailable"); return; }
                _friends?.Invoke(key, page, hide);
                return;
            }
            if (scope != "Global" || !Equals(hideNa, false))
            { _incompatible?.Invoke(scope == "Global" ? "globalHideNaUnsupported" : "unsupportedScoreSaberScope"); return; }
            if (Read(leaderboard, "Scores") is not IEnumerable scores) return;
            var rows = new List<SnapshotRow>(10);
            foreach (var item in scores)
            {
                var score = Read(item, "Score");
                if (rows.Count == 10 || Read(Read(score, "Player"), "Id") is not string player
                    || Read(score, "Rank") is not int rank || rank != (page - 1L) * 10 + rows.Count + 1)
                { _incompatible?.Invoke("invalidGlobalRanks"); return; }
                var id = Read(score, "Id") is int number && number > 0 ? number.ToString(CultureInfo.InvariantCulture) : null;
                rows.Add(new SnapshotRow(player, id, rank));
            }
            if (rows.Count > 0) publish(key, page, rows);
        }
        catch (Exception) { _incompatible?.Invoke("publicationReadFailed"); }
    }

    private static void AfterHidden()
    {
        ++_publication;
        _hidden?.Invoke();
    }

    public void Dispose()
    {
        if (_target == null) return;
        ++_publication;
        _publish = null;
        _friends = null;
        _incompatible = null;
        _hidden = null;
        _canObserve = null;
        _harmony.Unpatch(_target, HarmonyPatchType.Postfix, Owner);
        _target = null;
        if (_hideTarget != null) _harmony.Unpatch(_hideTarget, HarmonyPatchType.Postfix, Owner);
        _hideTarget = null;
    }
}
