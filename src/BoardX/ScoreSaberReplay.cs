using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using IPA.Loader;
using Zenject;

namespace BoardX;

internal sealed class ScoreSaberReplay
{
    private readonly object _api, _loader;
    private readonly MethodInfo _download, _load, _modifiers;
    private readonly PropertyInfo _gameplayModifiers;
    private readonly PropertyInfo? _apiStatus;
    private readonly BeatmapLevelsModel _levels;

    private ScoreSaberReplay(object api, object loader, MethodInfo download, MethodInfo load, MethodInfo modifiers,
        PropertyInfo gameplayModifiers, BeatmapLevelsModel levels, PropertyInfo? apiStatus)
    {
        _api = api; _loader = loader; _download = download; _load = load; _modifiers = modifiers;
        _gameplayModifiers = gameplayModifiers; _levels = levels;
        _apiStatus = apiStatus;
    }

    internal static ScoreSaberReplay Create(DiContainer menu, BeatmapLevelsModel? levels, Action<string> log)
    {
        var assembly = PluginManager.GetPluginFromId("ScoreSaber")?.Assembly
            ?? throw new InvalidOperationException("ScoreSaber not installed");
        var api = BeatLeaderContract.RequireType(assembly.GetType, "ScoreSaber.Core.Api.IScoreSaberApiClient");
        var loader = BeatLeaderContract.RequireType(assembly.GetType, "ScoreSaber.Features.Replays.ReplayLoader");
        var converter = BeatLeaderContract.RequireType(assembly.GetType, "ScoreSaber.Core.Gameplay.ScoreSaberGameplayModifiers");
        if (levels == null)
        {
            try { levels = menu.TryResolve(typeof(BeatmapLevelsModel)) as BeatmapLevelsModel; }
            catch (Exception) { throw new InvalidOperationException("SS replay: BeatmapLevelsModel binding could not be resolved"); }
            if (levels == null) throw new InvalidOperationException("SS replay: BeatmapLevelsModel unavailable");
        }
        var download = BeatLeaderContract.Method(api, "DownloadReplay", false, typeof(Task<byte[]>), typeof(int), typeof(CancellationToken));
        var load = ReplayContracts.ResolveScoreSaberLoad(loader, typeof(BeatmapLevel), typeof(BeatmapKey), typeof(GameplayModifiers));
        var map = BeatLeaderContract.RequireType(assembly.GetType, "ScoreSaber.Core.Gameplay.GameplayModifiersMap");
        var modifiers = BeatLeaderContract.Method(converter, "FromCodes", true, map, typeof(string[]), typeof(bool));
        var gameplay = BeatLeaderContract.Property(map, "GameplayModifiers", false, typeof(GameplayModifiers));
        log($"SS replay {assembly.GetName().Version}: signatures verified, Load/{load.GetParameters().Length}");
        var status = assembly.GetType("ScoreSaber.Core.Api.Generated.ApiException")?.GetProperty("StatusCode");
        var service = new ScoreSaberReplay(Resolve(api), Resolve(loader), download, load, modifiers, gameplay, levels,
            status?.PropertyType == typeof(int) ? status : null);
        log("SS replay: API client, replay loader and beatmap services resolved");
        return service;

        object Resolve(Type type)
        {
            if (!menu.HasBinding(type)) throw new InvalidOperationException("Missing SS menu binding: " + type.Name);
            try { return menu.TryResolve(type) ?? throw new InvalidOperationException(); }
            catch (Exception) { throw new InvalidOperationException("Could not resolve SS menu binding: " + type.Name); }
        }
    }

    internal async Task<string> PlayAsync(ScoreOverview score, BeatmapKey key, Action downloading, Action handoff,
        Action confirmedLaunch, CancellationToken token, Action<string, double, long>? observe = null)
    {
        var unavailable = ReplayRules.ScoreSaberUnavailable(score, BoardLeaderboard.ToMap(key)?.SameDifficulty(score.Map) == true);
        if (unavailable != null) return unavailable;
        ReplayRules.TryScoreId(score.ScoreId, out var id);
        var level = _levels.GetBeatmapLevel(key.levelId);
        if (level == null || score.Map.Mode != "Standard") return "SS replay map unavailable";
        token.ThrowIfCancellationRequested();
        byte[] bytes;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        observe?.Invoke("remoteDownloadStarted", 0, 0);
        try
        {
            var transfer = (Task<byte[]>)_download.Invoke(_api, new object[] { id, token })!;
            downloading();
            bytes = await transfer;
        }
        catch (Exception error) when (ReplayRules.IsMissingScoreSaberReplay(ApiStatus(error)))
        {
            token.ThrowIfCancellationRequested();
            return ReplayRules.MissingScoreSaberReplay;
        }
        token.ThrowIfCancellationRequested();
        observe?.Invoke("remoteDownloadFinished", DiagnosticJournal.Milliseconds(started), bytes?.Length ?? 0);
        if (bytes == null || bytes.Length == 0) return ReplayRules.MissingScoreSaberReplay;
        var codes = (score.Modifiers ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        var gameplay = _gameplayModifiers.GetValue(_modifiers.Invoke(null, new object[] { codes, false }));
        if (gameplay == null) { observe?.Invoke("modifiersIncompatible", 0, 0); return "SS replay modifiers unavailable"; }
        observe?.Invoke("mapAndModifiersCompatible", 0, 0);
        handoff();
        var args = _load.GetParameters().Length == 6
            ? new object[] { bytes, level, key, gameplay, score.PlayerId, score.Name ?? "?" }
            : new object[] { bytes, level, key, gameplay, score.Name ?? "?" };
        await (Task)_load.Invoke(_loader, args)!;
        confirmedLaunch();
        return "Replay handed to ScoreSaber";
    }

    private int? ApiStatus(Exception error)
    {
        var cause = error is TargetInvocationException { InnerException: { } inner } ? inner : error;
        return _apiStatus?.DeclaringType?.IsInstanceOfType(cause) == true ? (int?)_apiStatus.GetValue(cause) : null;
    }
}
