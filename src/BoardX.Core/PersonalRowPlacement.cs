using System;

namespace BoardX.Core;

internal enum PersonalRowPlacement { Hidden, Above, Below, OnPage }

internal readonly record struct PersonalRowState(PersonalRowPlacement Placement, int PageRow = -1, int? Rank = null)
{
    internal bool Separate => Placement is PersonalRowPlacement.Above or PersonalRowPlacement.Below;

    internal static PersonalRowState Resolve(LeaderboardPage? page, PersonalScoreSnapshot? personal)
    {
        if (page == null || personal is not { Status: PersonalStatus.Available, Score: { } score }
            || !ReferenceEquals(page, personal.Page) || score.Query.Provider != page.Query.Provider
            || !score.Query.Map.Equals(page.Map))
            return new(PersonalRowPlacement.Hidden);

        for (var i = 0; i < page.Rows.Count; ++i)
        {
            var row = page.Rows[i];
            if (row.Player.ProfileId == score.Player.ProfileId && row.ScoreId == score.ScoreId
                && !string.IsNullOrEmpty(score.ScoreId) && !string.IsNullOrEmpty(score.Player.ProfileId))
                return new(PersonalRowPlacement.OnPage, i);
        }

        var rank = personal.ScopeRank is { Position: > 0 } confirmed
            && (confirmed.Source != ScopeRankSource.PersonalApi || page.Query.Selection == LeaderboardScope.Global)
            ? (int?)confirmed.Position : null;
        if (!rank.HasValue) return new(PersonalRowPlacement.Below);

        // Empty pages still have a requested offset. Populated pages carry their actual scope ranks.
        var firstRank = page.Rows.Count == 0
            ? ((long)page.PageNumber - 1) * page.Query.PageSize + 1
            : page.DisplayRank(0);
        return new(rank.Value < firstRank ? PersonalRowPlacement.Above : PersonalRowPlacement.Below, Rank: rank);
    }
}
