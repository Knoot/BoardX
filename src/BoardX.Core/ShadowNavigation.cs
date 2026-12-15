using System;

namespace BoardX.Core;

// Requested navigation is independent of whether the original mod has published a response.
public sealed record ShadowNavigation(LeaderboardQuery Query, string? Owner)
{
    internal static string? ScoreSaberFriendsRejection(MapContext? selected, MapContext? published, int page,
        bool handoffEnabled, bool observedHideNa, bool configuredHideNa)
    {
        if (!handoffEnabled) return "handoffDisabled";
        if (observedHideNa != configuredHideNa) return "friendsHideNaMismatch";
        if (published?.Mode != "Standard" || page < 1) return "invalidFriendsMapOrPage";
        return published.Equals(selected) ? null : "friendsMapChanged";
    }
    public static ShadowNavigation? FromBeatLeader(MapContext map, string? owner, string context, string scope, int page)
    {
        // BeatLeader 0.10.666 calls its General context "modifiers" on the wire.
        var general = string.Equals(context, "general", StringComparison.OrdinalIgnoreCase)
            || string.Equals(context, "modifiers", StringComparison.OrdinalIgnoreCase);
        if (!general || page < 1) return null;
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

    public static ShadowNavigation? FromBeatLeaderRequest(string hash, string difficulty, string characteristic,
        string? owner, string context, string scope, int page)
    {
        try { return FromBeatLeader(new MapContext(hash, difficulty, characteristic), owner, context, scope, page); }
        catch (ArgumentException) { return null; }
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
