using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BoardX.Core;
using HarmonyLib;
using HMUI;

namespace BoardX;

// Read-only hooks on the installed version's publication and activation callbacks.
internal sealed class ScoreSaberObserver : IDisposable
{
    private const string Owner = "BoardX.Shadow.ScoreSaber";
    private static ScoreSaberObserver? _active;
    private readonly Harmony _harmony = new(Owner);
    private readonly List<MethodInfo> _targets = new();
    private Action<BeatmapKey, int, LeaderboardScope, bool, string?, IReadOnlyList<SnapshotRow>?>? _publish;
    private Action<string>? _incompatible;
    private Action? _hidden;
    private Func<bool>? _canObserve;
    private Action<string>? _diagnostic;
    private object? _presenter;
    private object? _state;
    private bool _disposed;
    internal int RequestedRealm { get; set; } = ScoreSaberProvider.Ppv3Realm;

    internal bool Attach(Action<BeatmapKey, int, LeaderboardScope, bool, string?, IReadOnlyList<SnapshotRow>?> publish,
        Action<string> incompatible, Action hidden, Func<bool> canObserve, Action<string> diagnostic)
    {
        if (_targets.Count != 0 || _disposed) return false;
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "ScoreSaber");
        var controller = assembly?.GetType("ScoreSaber.Features.Leaderboards.LeaderboardScreenCoordinator");
        var legacy = assembly?.GetType("ScoreSaber.Features.Leaderboards.LeaderboardPresentationController");
        var state = assembly?.GetType("ScoreSaber.Features.Leaderboards.Domain.LeaderboardScreenState");
        var view = assembly?.GetType("ScoreSaber.Features.Leaderboards.Adapters.LeaderboardCore.ScoreSaberLeaderboardCoreViewController");
        var target = state == null ? null : controller?.GetMethod("LeaderboardStateChanged", Flags, null, new[] { state }, null)
            ?? legacy?.GetMethod("ShowLoadedLeaderboard", Flags, null, new[] { state }, null);
        var hide = view?.GetMethod("DidDeactivate", Flags, null, new[] { typeof(bool), typeof(bool) }, null);
        var activate = view?.GetMethod("DidActivate", Flags, null, new[] { typeof(bool), typeof(bool), typeof(bool) }, null);
        if (target == null || hide == null || activate == null) return false;
        // An old menu may be disposed after the replacement has already been constructed.
        _active?.Dispose();
        _active = this;
        _publish = publish;
        _incompatible = incompatible;
        _hidden = hidden;
        _canObserve = canObserve;
        _diagnostic = diagnostic;
        Patch(target, nameof(AfterPublished));
        Patch(hide, nameof(AfterHidden));
        Patch(activate, nameof(AfterActivated));
        return true;
    }

    private void Patch(MethodInfo target, string callback)
    {
        _targets.Add(target);
        _harmony.Patch(target, postfix: new HarmonyMethod(typeof(ScoreSaberObserver), callback));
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
        if (_active is not { } observer) return;
        observer._presenter = __instance;
        observer._state = __0;
        observer.TryRead();

    }

    internal void SelectionActivated() => TryRead();

    internal void EndSelection()
    {
        _presenter = null;
        _state = null;
    }

    private static void AfterActivated(object __instance)
    {
        if (_active is { } observer && ReferenceEquals(Read(observer._presenter, "_leaderboardViewController"), __instance))
            observer.TryRead();
    }

    private void TryRead()
    {
        if (_disposed || !ReferenceEquals(_active, this) || _presenter == null || _state == null) return;
        if (_canObserve?.Invoke() != true) { _diagnostic?.Invoke("selectionInactive"); return; }
        ReadPublication(_presenter, _state);
    }

    private void ReadPublication(object instance, object state)
    {
        try
        {
            if (Read(instance, "_leaderboardViewController") is not ViewController view || !view.isActiveAndEnabled || !view.isActivated)
            { _diagnostic?.Invoke("originalInactive"); return; }
            var session = Read(instance, "_leaderboardSession");
            var scopeName = Read(session, "_scope")?.ToString();
            if (Read(state, "IsLoaded") is bool loaded)
            {
                if (!loaded || !ReferenceEquals(Read(session, "CurrentState"), state))
                { _diagnostic?.Invoke("publicationSuperseded"); return; }
            }
            else
            {
                // 3.5.7 publishes all states, including My Plays and transient loading.
                if (!ReferenceEquals(Read(session, "_state"), state))
                { _diagnostic?.Invoke("publicationSuperseded"); return; }
                if (Read(state, "ViewingPlayerPlays") is not false || Read(session, "IsViewingPlayerPlays") is not false)
                { _incompatible?.Invoke("unsupportedPlayerPlays"); return; }
                var status = Read(state, "Status")?.ToString();
                if (status == "Loading") return;
                if (status is not ("Loaded" or "Empty"))
                { _incompatible?.Invoke("unsupportedScreenState"); return; }
                if (Read(state, "Scope")?.ToString() != scopeName)
                { _diagnostic?.Invoke("publicationSuperseded"); return; }
            }
            LeaderboardScope? scope = scopeName switch
            {
                "Global" => LeaderboardScope.Global,
                "Country" => LeaderboardScope.Country,
                "Friends" => LeaderboardScope.Following,
                _ => null
            };
            var loader = Read(session, "_leaderboardLoader");
            var queryService = Read(loader, "_leaderboardQueryService");
            var settings = Read(Read(queryService, "_settings"), "Current");
            var leaderboard = Read(state, "Leaderboard");
            var details = Read(leaderboard, "LeaderboardInfo");
            if (Read(details, "BeatmapKey") is not BeatmapKey key
                || Read(session, "_beatmapKey") is not BeatmapKey selected || !key.Equals(selected)
                || Read(session, "_page") is not int page || page < 1)
            { _incompatible?.Invoke("invalidPublishedMapOrPage"); return; }
            if (scope == null) { _incompatible?.Invoke("unsupportedScoreSaberScope"); return; }
            var board = Read(details, "Leaderboard");
            var selectedRealm = Read(Read(session, "_realms"), "Id");
            var reportedRealm = Read(board, "RealmId");
            // PPv3 can return Default metadata for unranked maps. Only inherit that navigation
            // when the original UI explicitly has PPv3 selected.
            var unranked = RequestedRealm == 2 && Equals(selectedRealm, RequestedRealm) && Equals(reportedRealm, 1)
                && Read(board, "Status")?.ToString() == "Unranked";
            if (selectedRealm != null && !Equals(selectedRealm, RequestedRealm)
                || !Equals(reportedRealm, RequestedRealm) && !unranked)
            { _incompatible?.Invoke("realmUnavailable"); return; }
            if (Read(settings, "hideNAScoresFromLeaderboard") is not bool hideNa)
            { _incompatible?.Invoke("hideNaUnavailable"); return; }

            if (scope == LeaderboardScope.Country && string.Equals(Read(settings, "locationFilterMode") as string,
                "region", StringComparison.OrdinalIgnoreCase))
            { _incompatible?.Invoke("regionUnsupported"); return; }
            var gameSession = Read(queryService, "_gameSessionService");
            var activeSession = Read(gameSession, "GameSession");
            var owner = activeSession != null ? Read(activeSession, "PlayerId") as string
                : Read(Read(gameSession, "LocalPlayerInfo"), "playerId") as string;
            if (scope != LeaderboardScope.Global && string.IsNullOrEmpty(owner))
            { _incompatible?.Invoke("ownerUnavailable"); return; }

            // Navigation is established before reading optional comparator data.
            _publish?.Invoke(key, page, scope.Value, hideNa, owner, null);
            if (scope != LeaderboardScope.Global || hideNa || unranked) return;
            if (Read(leaderboard, "Scores") is not IEnumerable scores) { _diagnostic?.Invoke("scoresUnavailable"); return; }
            var rows = new List<SnapshotRow>(10);
            foreach (var item in scores)
            {
                var score = Read(item, "Score");
                if (rows.Count == 10 || Read(Read(score, "Player"), "Id") is not string player
                    || Read(score, "Rank") is not int rank || rank != (page - 1L) * 10 + rows.Count + 1)
                { _diagnostic?.Invoke("invalidGlobalRanks"); return; }
                var id = Read(score, "Id") is int number && number > 0 ? number.ToString(CultureInfo.InvariantCulture) : null;
                rows.Add(new SnapshotRow(player, id, rank));
            }
            if (rows.Count > 0) _publish?.Invoke(key, page, scope.Value, hideNa, owner, rows);
        }
        catch (Exception) { _diagnostic?.Invoke("publicationReadFailed"); }
    }

    private static void AfterHidden(object __instance)
    {
        if (_active is not { } observer) return;
        if (observer._presenter == null || !ReferenceEquals(Read(observer._presenter, "_leaderboardViewController"), __instance)) return;
        observer.EndSelection();
        observer._hidden?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        EndSelection();
        if (ReferenceEquals(_active, this))
        {
            _active = null;
            foreach (var target in _targets) _harmony.Unpatch(target, HarmonyPatchType.Postfix, Owner);
        }
        _targets.Clear();
        _publish = null;
        _hidden = null;
        _incompatible = null;
        _canObserve = null;
        _diagnostic = null;
    }
}
