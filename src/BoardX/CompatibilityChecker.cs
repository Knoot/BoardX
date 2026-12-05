using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HMUI;
using IPA.Loader;
using Zenject;

namespace BoardX;

internal sealed class CompatibilityChecker
{
    private readonly PluginMetadata? _beatLeader = PluginManager.GetPluginFromId("BeatLeader");
    internal bool BeatLeaderActive => _beatLeader != null;
    internal bool ScoreSaberActive { get; } = PluginManager.GetPluginFromId("ScoreSaber") != null;
    private bool AccSaberActive { get; } = PluginManager.GetPluginFromId("AccSaber") != null;
    internal ReplayVerification? ReplayVerification { get; private set; }

    internal string CheckReplayNavigator(DiContainer menu)
    {
        if (_beatLeader == null) return "BL replay · mod unavailable";
        try
        {
            var assembly = _beatLeader.Assembly;
            var navigator = assembly?.GetType("BeatLeader.IReplayerViewNavigator", false);
            var replay = assembly?.GetType("BeatLeader.Models.Replay.Replay", false);
            var player = assembly?.GetType("BeatLeader.Models.Player", false);
            if (navigator == null || !navigator.IsPublic || !navigator.IsInterface || replay == null || player == null)
                return "BL replay · navigator API unavailable";
            var method = navigator.GetMethod("NavigateToReplayAsync",
                new[] { typeof(FlowCoordinator), replay, player, typeof(bool) });
            if (method == null || method.ReturnType != typeof(Task))
                return "BL replay · navigator signature differs";
            if (!menu.HasBinding(navigator)) return "BL replay · menu binding unavailable";
            var instance = menu.TryResolve(navigator);
            if (!navigator.IsInstanceOfType(instance)) return "BL replay · menu navigator unavailable";
            ReplayVerification = CreateReplayVerifier(replay, instance!, method, player);
            return ReplayVerification != null
                ? "BL replay · navigator resolved, download API found"
                : "BL replay · navigator resolved, download API differs";
        }
        catch (Exception error)
        {
            return "BL replay · check failed (" + error.GetType().Name + ")";
        }
    }

    private static ReplayVerification? CreateReplayVerifier(Type replay, object navigator, MethodInfo navigate, Type player)
    {
        var assembly = replay.Assembly;
        var loader = assembly.GetType("BeatLeader.APIV2.DownloadReplayRequest", false);
        var requestDefinition = assembly.GetType("BeatLeader.WebRequests.IWebRequest`1", false);
        if (loader == null || requestDefinition == null || !requestDefinition.IsGenericTypeDefinition) return null;

        var request = requestDefinition.MakeGenericType(replay);
        var send = loader.GetMethod("SendRequest", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(string), typeof(CancellationToken) }, null);
        return send?.ReturnType == request
            && request.GetMethod("Join", Type.EmptyTypes)?.ReturnType == typeof(Task<>).MakeGenericType(request)
            && request.GetProperty("Result")?.PropertyType == replay
            && request.GetProperty("RequestStatusCode")?.PropertyType == typeof(System.Net.HttpStatusCode)
            && typeof(IDisposable).IsAssignableFrom(request)
            ? new ReplayVerification(replay, request, send!, navigator, navigate, player) : null;
    }

    internal string Describe() => "BoardX scores use REST.\n"
        + PluginStatus("BeatLeader", BeatLeaderActive) + "\n"
        + PluginStatus("ScoreSaber", ScoreSaberActive) + "\n"
        + PluginStatus("AccSaber", AccSaberActive);

    private static string PluginStatus(string name, bool active) =>
        name + (active ? " · mod active" : " · mod inactive or absent");
}
