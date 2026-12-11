using System;
using System.Globalization;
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
    private readonly BeatmapLevelsModel _levels;

    private ScoreSaberReplay(object api, object loader, MethodInfo download, MethodInfo load, MethodInfo modifiers,
        PropertyInfo gameplayModifiers, BeatmapLevelsModel levels)
    {
        _api = api; _loader = loader; _download = download; _load = load; _modifiers = modifiers;
        _gameplayModifiers = gameplayModifiers; _levels = levels;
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
        log($"SS replay {assembly.GetName().Version}: Load/{load.GetParameters().Length}");
        return new ScoreSaberReplay(Resolve(api), Resolve(loader), download, load, modifiers, gameplay, levels);

        object Resolve(Type type)
        {
            if (!menu.HasBinding(type)) throw new InvalidOperationException("Missing SS menu binding: " + type.Name);
            try { return menu.TryResolve(type) ?? throw new InvalidOperationException(); }
            catch (Exception) { throw new InvalidOperationException("Could not resolve SS menu binding: " + type.Name); }
        }
    }

    internal async Task<string> PlayAsync(ScoreOverview score, BeatmapKey key, Action downloading, Action handoff, CancellationToken token)
    {
        if (score.Provider != RatingProvider.ScoreSaber || !score.HasScoreSaberReplay
            || !int.TryParse(score.ScoreId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            return "SS replay unavailable";
        if (BoardLeaderboard.ToMap(key)?.Equals(score.Map) != true) return "SS replay map selection changed";
        var level = _levels.GetBeatmapLevel(key.levelId);
        if (level == null || score.Map.Mode != "Standard") return "SS replay map unavailable";
        token.ThrowIfCancellationRequested();
        var transfer = (Task<byte[]>)_download.Invoke(_api, new object[] { id, token })!;
        downloading();
        var bytes = await transfer;
        token.ThrowIfCancellationRequested();
        if (bytes == null || bytes.Length == 0) return "SS replay data unavailable";
        var codes = (score.Modifiers ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        var gameplay = _gameplayModifiers.GetValue(_modifiers.Invoke(null, new object[] { codes, false }));
        if (gameplay == null) return "SS replay modifiers unavailable";
        handoff();
        var args = _load.GetParameters().Length == 6
            ? new object[] { bytes, level, key, gameplay, score.PlayerId, score.Name ?? "?" }
            : new object[] { bytes, level, key, gameplay, score.Name ?? "?" };
        await (Task)_load.Invoke(_loader, args)!;
        return "Replay handed to ScoreSaber";
    }
}
