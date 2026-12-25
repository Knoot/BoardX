using System;

namespace BoardX.Core;

// Embedded results describe the selection that produced them and never enter the public score index.
internal sealed record EmbeddedPersonalScore(LeaderboardQuery Selection, ScoreRow Row, DateTimeOffset RetrievedAt,
    ScoreSaberAuthentication.CombinedRead? ScoreSaber = null)
{
    internal bool AppliesTo(LeaderboardPage page, string owner, DateTimeOffset now) =>
        owner == Row.Player.ProfileId && Selection.SameSelection(page.Query)
        && now - RetrievedAt < LeaderboardBlockCache.Lifetime;
}
