using System;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

public sealed class ScopeResolver(PlayerProfileService profiles, ILocalPlayerSource local)
{
    internal Func<string, string?>? FriendsFilter { get; set; }
    internal Func<bool>? HideNa { get; set; }
    public ScopeResolver(LeaderboardHttpTransport transport, ILocalPlayerSource local)
        : this(new PlayerProfileService(transport), local) { }

    public async Task<LeaderboardQuery> ResolveAsync(LeaderboardQuery query, CancellationToken token)
    {
        if (query.Selection == LeaderboardScope.Global) return query;
        if (query.IsScoreSaberFriends && query.Map.Mode != "Standard") return query.WithFriends(null, false);
        var revision = profiles.AccountRevision;
        var player = await local.GetAsync(token);
        token.ThrowIfCancellationRequested();
        if (player == null || !profiles.TrySetAccount(player.ProfileId, revision))
            return query.IsScoreSaberFriends
                ? new LeaderboardQuery(query.Provider, query.Map, query.PageNumber, query.Selection)
                : WithoutCountry(query);
        return await ResolveForPlayerAsync(query, player.ProfileId, token);
    }

    public async Task<LeaderboardQuery?> ResolveObservedAsync(ShadowNavigation navigation, CancellationToken token)
    {
        var query = navigation.Query;
        if (query.Selection == LeaderboardScope.Global) return query;
        var revision = profiles.AccountRevision;
        var player = await local.GetAsync(token);
        token.ThrowIfCancellationRequested();
        if (player == null || (!query.IsScoreSaberFriends || navigation.Owner != null)
            && !StringComparer.Ordinal.Equals(player.ProfileId, navigation.Owner)
            || !profiles.TrySetAccount(player.ProfileId, revision)) return null;
        var resolved = await ResolveForPlayerAsync(query, player.ProfileId, token);
        if (resolved.IsScoreSaberFriends && (resolved.FriendsFilter == null || resolved.HideNa != query.HideNa)) return null;
        return resolved.Selection == LeaderboardScope.Country && resolved.Country == null ? null : resolved;
    }

    private async Task<LeaderboardQuery> ResolveForPlayerAsync(LeaderboardQuery query, string id, CancellationToken token)
    {
        if (query.Selection == LeaderboardScope.Following)
        {
            var resolved = new LeaderboardQuery(query.Provider, query.Map, query.PageNumber, query.Selection, playerId: id);
            return query.IsScoreSaberFriends ? resolved.WithFriends(FriendsFilter?.Invoke(id), HideNa?.Invoke() == true) : resolved;
        }
        await profiles.GetAsync(query.Provider, id, PlayerProfileRequest.Country, token);
        var country = profiles.GetCountry(query.Provider, id);
        return country == null ? WithoutCountry(query) :
            new LeaderboardQuery(query.Provider, query.Map, query.PageNumber, query.Selection, country, id);
    }

    private static LeaderboardQuery WithoutCountry(LeaderboardQuery query) => query.Selection == LeaderboardScope.Country
        && (query.Country != null || query.PlayerId != null)
        ? new LeaderboardQuery(query.Provider, query.Map, query.PageNumber, query.Selection) : query;
}
