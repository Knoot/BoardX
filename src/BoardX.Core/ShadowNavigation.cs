using System;

namespace BoardX.Core;

// Requested navigation is independent of whether the original mod has published a response.
public sealed record ShadowNavigation(LeaderboardQuery Query, string? Owner)
{
    public static ShadowNavigation? FromBeatLeader(MapContext map, string? owner, string context, string scope, int page)
    {
        if (!string.Equals(context, "general", StringComparison.OrdinalIgnoreCase) || page < 1) return null;
        LeaderboardScope? selection = scope.ToLowerInvariant() switch
        {
            "global" => LeaderboardScope.Global,
            "country" => LeaderboardScope.Country,
            "friends" => LeaderboardScope.Following,
            _ => null
        };
        if (selection == null || selection != LeaderboardScope.Global && string.IsNullOrEmpty(owner)) return null;
        return new ShadowNavigation(new LeaderboardQuery(RatingProvider.BeatLeader, map, page, selection.Value,
            playerId: owner), owner);
    }

    public LeaderboardQuery Inherit(string configured, MapContext map)
    {
        var provider = configured switch
        {
            "BL" => RatingProvider.BeatLeader,
            "SS" => RatingProvider.ScoreSaber,
            _ => Query.Provider
        };
        var same = provider == Query.Provider && map.Equals(Query.Map);
        return new LeaderboardQuery(provider, map, same ? Query.PageNumber : 1, Query.Selection,
            same ? Query.Country : null, same ? Query.PlayerId : null);
    }
}
