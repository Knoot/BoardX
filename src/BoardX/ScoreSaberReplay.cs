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
    private readonly PersonalScoreProvider _scores;

    private ScoreSaberReplay(object api, object loader, MethodInfo download, MethodInfo load, MethodInfo modifiers,
        PropertyInfo gameplayModifiers, BeatmapLevelsModel levels, PersonalScoreProvider scores)
    {
        _api = api; _loader = loader; _download = download; _load = load; _modifiers = modifiers;
        _gameplayModifiers = gameplayModifiers; _levels = levels; _scores = scores;
    }

    internal static ScoreSaberReplay? TryCreate(DiContainer menu, BeatmapLevelsModel? levels, PersonalScoreProvider scores)
    {
        var assembly = PluginManager.GetPluginFromId("ScoreSaber")?.Assembly;
        if (assembly == null || levels == null) return null;
        var api = assembly.GetType("ScoreSaber.Core.Api.IScoreSaberApiClient");
        var loader = assembly.GetType("ScoreSaber.Features.Replays.ReplayLoader");
        var converter = assembly.GetType("ScoreSaber.Core.Gameplay.ScoreSaberGameplayModifiers");
        var download = api?.GetMethod("DownloadReplay", new[] { typeof(int), typeof(CancellationToken) });
        var load = loader?.GetMethod("Load", new[] { typeof(byte[]), typeof(BeatmapLevel), typeof(BeatmapKey), typeof(GameplayModifiers), typeof(string) });
        var modifiers = converter?.GetMethod("FromCodes", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
            null, new[] { typeof(string[]), typeof(bool) }, null);
        var gameplay = modifiers?.ReturnType.GetProperty("GameplayModifiers");
        if (api == null || loader == null || download?.ReturnType != typeof(Task<byte[]>) || load?.ReturnType != typeof(Task)
            || modifiers == null || gameplay?.PropertyType != typeof(GameplayModifiers) || !menu.HasBinding(api) || !menu.HasBinding(loader))
            return null;
        var client = menu.TryResolve(api);
        var player = menu.TryResolve(loader);
        return client != null && player != null ? new ScoreSaberReplay(client, player, download!, load!, modifiers,
            gameplay, levels, scores) : null;
    }

    internal async Task<string> PlayAsync(LeaderboardPage page, ScoreRow row, BeatmapKey key, CancellationToken token)
    {
        var level = _levels.GetBeatmapLevel(key.levelId);
        if (level == null || page.Map.Mode != "Standard") return "SS replay map unavailable";
        var id = row.ScoreId;
        var modifiers = row.Modifiers;
        var available = row.HasScoreSaberReplay;
        if (page.Query.Provider != RatingProvider.ScoreSaber)
        {
            var query = new SecondaryQuery(RatingProvider.ScoreSaber, page.Map, row.Player.ProfileId);
            var score = await _scores.LoadAsync(query, token);
            if (score == null || !query.Equals(score.Query)
                || new PlayerIdentityResolver().Match(row.Player, score.Player).Status != IdentityMatch.ExactMatch)
                return "No matching SS account result";
            id = score.ScoreId;
            modifiers = score.Modifiers;
            available = score.HasScoreSaberReplay;
        }
        if (!available || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var scoreId) || scoreId <= 0)
            return "SS replay unavailable";
        token.ThrowIfCancellationRequested();
        var bytes = await (Task<byte[]>)_download.Invoke(_api, new object[] { scoreId, token })!;
        token.ThrowIfCancellationRequested();
        if (bytes == null || bytes.Length == 0) return "SS replay unavailable";
        var codes = (modifiers ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        var converted = _modifiers.Invoke(null, new object[] { codes, false });
        var gameplay = _gameplayModifiers.GetValue(converted);
        if (gameplay == null) return "SS replay modifiers unavailable";
        await (Task)_load.Invoke(_loader, new object[] { bytes, level, key, gameplay, row.Name })!;
        return "Replay handed to ScoreSaber";
    }
}
