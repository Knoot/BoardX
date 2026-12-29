using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using static BoardX.Core.AccSaberProfileData;

namespace BoardX.Core;

internal sealed partial class PlayerProfileBrowser
{
    private const string AccApi = AccSaberProfileData.Api;
    private static string AccUser(string owner) => AccApi + "users/" + Uri.EscapeDataString(owner);

    internal Task<AccProfile> AccSummary(string owner, CancellationToken token) =>
        Fetch(AccUser(owner) + "?statistics=true", "profile", json => AccSaberProfileData.Profile(json, owner), token, owner, AS);

    internal Task<double?[]> AccSkills(string owner, CancellationToken token) =>
        Fetch(AccUser(owner) + "/skill", "profileSkills", json => Skills(json, owner), token, owner, AS);

    internal Task<AccThreshold> AccPlusOne(string owner, AccCategory category, CancellationToken token) =>
        Fetch(AccUser(owner) + "/categories/" + Code(category) + "/ap-to-next", "profileThreshold",
            json => Threshold(json, owner, category), token, owner, AS);

    internal Task<ProfileTrend> AccTimeline(string owner, AccCategory category, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        return Fetch(AccUser(owner) + "/statistics/historic?category=" + Code(category) + "&amount=60&unit=d",
            "profileTrend", json => AccSaberProfileData.Trend(json, owner, category, now), token, now.UtcDateTime.Date.Ticks.ToString(), AS);
    }

    internal Task<MiniEntry[]> AccRanks(PlayerProfileSnapshot player, AccCategory category, bool global, CancellationToken token)
    {
        var country = global ? null : player.Country;
        var rank = global ? player.GlobalRank : player.CountryRank;
        if (rank is not > 0 || !global && country == null) return Task.FromResult(Array.Empty<MiniEntry>());
        return Fetch(AccApi + RankPath(category, rank.Value, country), "profileRankings",
            json => AccSaberProfileData.Rankings(json, player.PlayerId, country), token, player.PlayerId, AS);
    }

    internal Task<ProfileChart> AccResolve(RankingModes modes, MapContext? current, AccMapRow? entry, CancellationToken token)
    {
        var path = entry != null ? entry.MapId : "hash/" + current!.Hash;
        var key = (entry?.Id ?? current!.Difficulty + "/" + current.Mode) + ":" + modes.BeatLeader + ":" + modes.RealmKey;
        return Fetch(AccApi + "maps/" + path, "profileChart",
            json => AccSaberProfileData.Resolve(json, modes, current, entry), token, key, AS);
    }

    internal async Task<ProfilePage> AccPage(string owner, RankingModes modes, AccCategory category, ProfileList tab, int index,
        ProfileListOptions order, ProfileChart? history, bool attempts, CancellationToken token)
    {
        var key = modes.BeatLeader + ":" + modes.RealmKey + ":" + history?.Map.Hash + ":" + history?.Map.Difficulty + ":" + history?.Map.Mode;
        if (history != null && !attempts)
        {
            var url = AccUser(owner) + "/scores/historic?mapDifficultyId=" + history.Id + "&amount=240&unit=mo";
            var page = await Fetch(url, "profileScores", json => ScoresHistory(json, owner, history), token, key, AS);
            var rows = order.OrderHistory(page).Plays;
            const int size = BeatLeaderProfileData.HistorySize;
            return new(page.Total, rows.Skip(index * size).Take(size).ToArray());
        }
        var path = ListPath(category, tab, index, order, history);
        return await Fetch(AccUser(owner) + "/" + path, "profileScores",
            json => AccSaberProfileData.Page(json, owner, modes, tab, index, history), token, key, AS);
    }

    internal async Task<ScoreOverview?> AccLinkedReplay(ProfileChart chart, AccReplay link, CancellationToken token)
    {
        var key = link.Owner + ":" + chart.Id + ":" + chart.Map.Hash + ":" + link.BaseScore + ":" + chart.Map.Modes.BeatLeader + ":" + chart.Map.Modes.RealmKey;
        if (link.BeatLeaderId != null)
        {
            try
            {
                return await Fetch(Api + "score/" + link.BeatLeaderId, "profileReplayScore",
                    json => AccSaberProfileData.LinkedReplay(json, chart, link, BL), token, key);
            }
            catch (Exception ex) when (ex is ProviderException or JsonException or System.Net.Http.HttpRequestException) { }
        }
        token.ThrowIfCancellationRequested();
        if (link.ScoreSaberId == null || chart.Map.Mode != "Standard") return null;
        return await Fetch(ScoreSaberApi + "scores/" + link.ScoreSaberId, "profileReplayScore",
            json => AccSaberProfileData.LinkedReplay(json, chart, link, SS), token, key, SS);
    }
}
