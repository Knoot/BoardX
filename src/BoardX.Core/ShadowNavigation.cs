using System;

namespace BoardX.Core;

// Requested navigation is independent of whether the original mod has published a response.
public sealed record ShadowNavigation(LeaderboardQuery Query, string? Owner)
{
    public bool PaginationCompatible { get; init; } = true;
    public int? OriginalPage { get; init; }

    public static ShadowNavigation? FromScoreSaber(MapContext map, LeaderboardScope scope, int originalPage,
        bool observedHideNa, bool configuredHideNa, string? owner = null)
    {
        if (originalPage < 1 || map.Mode != "Standard") return null;
        var compatible = scope == LeaderboardScope.Following ? observedHideNa == configuredHideNa : !observedHideNa;
        // Installed SS uses v2 Limit=10. BoardX Friends network pages (12) stay inside its loader.
        var page = compatible ? originalPage : 1;
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, map, page, scope,
            playerId: scope == LeaderboardScope.Global ? null : owner);
        if (scope == LeaderboardScope.Following) query = query.WithFriends(null, configuredHideNa);
        return new ShadowNavigation(query, owner) { PaginationCompatible = compatible, OriginalPage = originalPage };
    }

    public static ShadowNavigation? FromBeatLeader(MapContext map, string? owner, string context, string scope, int page)
    {
        // BeatLeader 0.10.666 calls its General context "modifiers" on the wire.
        if (string.Equals(context, "modifiers", StringComparison.OrdinalIgnoreCase)) context = "general";
        if (!string.Equals(context, map.Modes.BeatLeader, StringComparison.OrdinalIgnoreCase) || page < 1) return null;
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
        string? owner, string context, string scope, int page, RankingModes? modes = null)
    {
        try { return FromBeatLeader(new MapContext(hash, difficulty, characteristic, modes), owner, context, scope, page); }
        catch (ArgumentException) { return null; }
    }

    public static bool CanTransferScope(LeaderboardQuery source, LeaderboardQuery target) =>
        source.Provider == target.Provider || source.Selection != LeaderboardScope.Following;

    public LeaderboardQuery Inherit(string configured, MapContext map)
    {
        var provider = configured switch
        {
            "BL" => RatingProvider.BeatLeader,
            "SS" => RatingProvider.ScoreSaber,
            _ => Query.Provider
        };
        var same = provider == Query.Provider && map.Equals(Query.Map) && PaginationCompatible;
        return new LeaderboardQuery(provider, map, same ? Query.PageNumber : 1, Query.Selection,
            same ? Query.Country : null, same ? Query.PlayerId : null);
    }
}
