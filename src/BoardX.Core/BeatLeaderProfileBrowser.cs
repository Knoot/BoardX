using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using static BoardX.Core.BeatLeaderProfileData;

namespace BoardX.Core;

// The menu thread owns this short-lived cache. Only decoded profile data is retained.
internal sealed class BeatLeaderProfileBrowser(LeaderboardHttpTransport transport, BeatLeaderAuthentication auth,
    PlayerProfileService profiles, Func<RatingMapKey, bool, CancellationToken, Task<RatingMapMetadata?>>? readRatings = null)
{
    private const RatingProvider BL = RatingProvider.BeatLeader;
    private const string Api = "https://api.beatleader.com/";
    private readonly Dictionary<string, (DateTimeOffset Time, object Data)> _cache = new();
    private int _revision;
    private readonly HashSet<Task> _pending = new();

    internal async Task DrainAsync()
    {
        try { await Task.WhenAll(_pending.ToArray()); }
        catch (Exception) { /* Each caller handles cancellation and its own panel error. */ }
    }

    internal void Clear()
    {
        _revision++;
        _cache.Clear();
    }

    internal Task<PlayerProfileSnapshot> Profile(string id, CancellationToken token) =>
        profiles.GetAsync(BL, id, PlayerProfileRequest.Open, token);

    internal async Task<MiniRankings> Mini(PlayerProfileSnapshot player, RankingModes modes, CancellationToken token)
    {
        var publicPath = MiniPath(player, modes, false);
        var key = player.PlayerId + ":" + publicPath + ":" + auth.Ready;
        return await Cached(key, async () =>
        {
            var json = await auth.MiniRankingsAsync(player, modes, token);
            var signedIn = json != null;
            json ??= await transport.GetAsync(BL, Api + publicPath, token, kind: "profileRankings");
            return await Task.Run(() => Rankings(json, signedIn), token);
        }, token);
    }

    internal Task<ProfileTrend> Timeline(string id, RankingModes modes, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        var path = FormattableString.Invariant($"player/{Uri.EscapeDataString(id)}/history/compact?count={Days}&leaderboardContext={modes.ContextParameter}");
        return Fetch(path, "profileTrend", json => Trend(json, now), token, now.UtcDateTime.Date.Ticks.ToString());
    }

    internal Task<ProfilePage> Scores(string id, RankingModes modes, ProfileList tab, int page, CancellationToken token,
        ProfileListOptions options = default)
    {
        if (page < 1 || tab == ProfileList.Current) throw new ArgumentOutOfRangeException();
        var type = tab == ProfileList.Attempts ? "scoresstats" : "scores";
        var path = FormattableString.Invariant($"player/{Uri.EscapeDataString(id)}/{type}?page={page}&count={PageSize}") + options.Parameters(tab);
        if (tab != ProfileList.Attempts) path += "&leaderboardContext=" + modes.ContextParameter;
        if (tab == ProfileList.Ranked) path += "&type=ranked";
        return Fetch(path, "profileScores", json => Page(json, id, modes, tab, page), token, modes.BeatLeader);
    }

    internal async Task<double?> UnrankedStars(ProfileChart chart, CancellationToken token)
    {
        if (chart.Ranking != MapRanking.Unranked || chart.Stars > 0 || chart.Map.BuiltIn || !auth.Ready || readRatings == null)
            return null;
        var key = RatingMapKey.For(BL, chart.Map);
        var metadata = await readRatings(key, false, token);
        token.ThrowIfCancellationRequested();
        return metadata is { Ranking: MapRanking.Unranked, Authenticated: true } && metadata.Key == key
            && metadata.LeaderboardId == chart.Id ? BeatLeaderEffectiveRatings.Calculate(metadata, default)?.Stars : null;
    }

    internal Task<ProfileChart> Resolve(MapContext map, CancellationToken token)
    {
        if (map.Mode is "." or ".." || map.Mode.IndexOfAny(new[] {'/', '\\', '%'}) >= 0)
            throw new ArgumentException("Invalid characteristic.");
        return Fetch("leaderboard/" + map.Hash + "/" + map.Difficulty + "/" + Uri.EscapeDataString(map.Mode),
            "profileChart", json =>
            {
                var chart = Chart(ScoreJson.Read(json), map.Modes);
                if (!map.SameDifficulty(chart.Map)) throw new JsonException("Wrong difficulty.");
                return chart;
            }, token, map.Modes.BeatLeader);
    }

    internal Task<ProfilePage> Attempts(string id, ProfileChart chart, CancellationToken token)
    {
        var path = "map/scorestats?playerId=" + Uri.EscapeDataString(id) + "&leaderboardId=" + Uri.EscapeDataString(chart.Id);
        var map = chart.Map;
        return Fetch(path, "profileAttempts", json => History(json, id, chart, token), token,
            map.Hash + "/" + map.Mode + "/" + map.Difficulty + "/" + map.Modes.BeatLeader);
    }

    internal async Task<(ProfilePlay Play, ScoreOverview Replay)?> FindAttemptReplay(
        ProfilePage history, CancellationToken token)
    {
        var candidate = Array.Find(history.Plays, play => play.MissingReplay != null);
        if (candidate?.MissingReplay is not { } missing) return null;
        var chart = candidate.Chart;
        var map = chart.Map;
        if (map.Mode is "." or ".." || map.Mode.IndexOfAny(new[] {'/', '\\', '%'}) >= 0) return null;
        var query = new SecondaryQuery(BL, map, missing.Owner);
        var url = RestSecondaryProvider.BuildUrl(query);
        const string kind = "profileReplayScore";
        var score = await Cached(chart.Id + ":" + url, async () =>
        {
            var json = await transport.GetAsync(BL, url, token, kind: kind);
            return await Task.Run(() => transport.Parse(BL, kind,
                () => PersonalReplayScore(query, chart.Id, json), response: json), token);
        }, token);
        return MatchPersonalReplay(history, score);
    }

    private Task<T> Fetch<T>(string path, string kind, Func<string, T> parse, CancellationToken token, string scope)
        where T : class => Cached(scope + ":" + path, async () =>
        {
            var json = await transport.GetAsync(BL, Api + path, token, kind: kind);
            return await Task.Run(() => transport.Parse(BL, kind, () => parse(json), response: json), token);
        }, token);

    private async Task<T> Cached<T>(string key, Func<Task<T>> load, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        var revision = _revision;
        if (_cache.TryGetValue(key, out var hit) && DateTimeOffset.UtcNow - hit.Time < TimeSpan.FromMinutes(2))
            return (T)hit.Data;
        var request = load();
        _pending.Add(request);
        T result;
        try { result = await request; }
        finally { _pending.Remove(request); }
        token.ThrowIfCancellationRequested();
        if (revision != _revision) throw new OperationCanceledException();
        if (result is ProfilePage { Plays.Length: > 500 }) return result;
        if (_cache.Count >= 16) _cache.Remove(_cache.OrderBy(pair => pair.Value.Time).First().Key);
        _cache[key] = (DateTimeOffset.UtcNow, result);
        return result;
    }
}
