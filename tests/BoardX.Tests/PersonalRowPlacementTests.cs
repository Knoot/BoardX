using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class PersonalRowPlacementTests
{
    private static readonly MapContext Map = new(new string('a', 40), "ExpertPlus", "Standard");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static ScoreRow Row(RatingProvider provider, int rank, string player = "other", string score = "other-score") =>
        new(new PlayerIdentity(provider.ToString(), player), score, "Same Name", rank, 95000, .95, null, null, null);

    private static LeaderboardPage Page(RatingProvider provider = RatingProvider.BeatLeader,
        LeaderboardScope scope = LeaderboardScope.Global, int number = 2, params ScoreRow[] rows) =>
        new(new LeaderboardQuery(provider, Map, number, scope), rows, 25, Now);

    private static PersonalScoreSnapshot Personal(LeaderboardPage page, int? rank = null,
        PersonalStatus status = PersonalStatus.Available, ScopeRankSource source = ScopeRankSource.CachedBlock) =>
        new(page, status, "test", score: new SecondaryScore(new SecondaryQuery(page.Query.Provider, Map, "own"),
            new PlayerIdentity(page.Provider, "own"), "own-score", 95000, .95, null, null, null, rank: 1),
            scopeRank: rank.HasValue ? new ScopeRank(rank.Value, source, Now) : null);

    [TestCase(RatingProvider.BeatLeader, LeaderboardScope.Global)]
    [TestCase(RatingProvider.BeatLeader, LeaderboardScope.Country)]
    [TestCase(RatingProvider.BeatLeader, LeaderboardScope.Following)]
    [TestCase(RatingProvider.ScoreSaber, LeaderboardScope.Global)]
    [TestCase(RatingProvider.ScoreSaber, LeaderboardScope.Country)]
    [TestCase(RatingProvider.ScoreSaber, LeaderboardScope.Following)]
    public void PlacementUsesConfirmedRankForEverySelection(RatingProvider provider, LeaderboardScope scope)
    {
        var page = Page(provider, scope, 2, Row(provider, 11), Row(provider, 12));
        Assert.That(PersonalRowState.Resolve(page, Personal(page, 10)), Is.EqualTo(new PersonalRowState(PersonalRowPlacement.Above, Rank: 10)));
        Assert.That(PersonalRowState.Resolve(page, Personal(page, 13)), Is.EqualTo(new PersonalRowState(PersonalRowPlacement.Below, Rank: 13)));
        Assert.That(PersonalRowState.Resolve(page, Personal(page)), Is.EqualTo(new PersonalRowState(PersonalRowPlacement.Below)));
    }

    [Test]
    public void ExactPlayerAndScoreIdsOverrideRankAndPreventDuplicate()
    {
        var provider = RatingProvider.BeatLeader;
        var page = Page(provider, LeaderboardScope.Global, 2, Row(provider, 11, "own", "different-score"),
            Row(provider, 12, "other", "own-score"), Row(provider, 13, "own", "own-score"));
        var personal = Personal(page, 1);
        var state = PersonalRowState.Resolve(page, personal);
        Assert.That(state, Is.EqualTo(new PersonalRowState(PersonalRowPlacement.OnPage, 2)));
        Assert.That(state.Separate, Is.False);
        Assert.That(ScoreOverview.Select(page, personal, state.PageRow)?.ScoreId, Is.EqualTo("own-score"));
        Assert.That(ScoreOverview.Select(page, personal, -1)?.ScoreId, Is.EqualTo("own-score"));
    }

    [Test]
    public void DifferentIdsAndEqualScoreDoNotMarkPageRow()
    {
        var provider = RatingProvider.BeatLeader;
        var page = Page(provider, LeaderboardScope.Global, 2, Row(provider, 11, "own", "different-score"),
            Row(provider, 12, "other", "own-score"));
        Assert.That(PersonalRowState.Resolve(page, Personal(page, 11)), Is.EqualTo(new PersonalRowState(PersonalRowPlacement.Below, Rank: 11)));
    }

    [TestCase(PersonalStatus.Loading)]
    [TestCase(PersonalStatus.NotFound)]
    [TestCase(PersonalStatus.NoIdentity)]
    [TestCase(PersonalStatus.IdentityMismatch)]
    [TestCase(PersonalStatus.Unsupported)]
    [TestCase(PersonalStatus.Error)]
    public void UnavailableResultsAreHidden(PersonalStatus status)
    {
        var page = Page();
        Assert.That(PersonalRowState.Resolve(page, Personal(page, 1, status)), Is.EqualTo(new PersonalRowState(PersonalRowPlacement.Hidden)));
    }

    [Test]
    public void LateSnapshotAndMissingScoreAreHidden()
    {
        var page = Page();
        var previous = Page();
        Assert.That(PersonalRowState.Resolve(page, null).Placement, Is.EqualTo(PersonalRowPlacement.Hidden));
        Assert.That(PersonalRowState.Resolve(page, Personal(previous, 1)).Placement, Is.EqualTo(PersonalRowPlacement.Hidden));
        Assert.That(PersonalRowState.Resolve(page, new PersonalScoreSnapshot(page, PersonalStatus.Available, "missing")).Placement,
            Is.EqualTo(PersonalRowPlacement.Hidden));
    }

    [Test]
    public void EmptyPageUsesRequestedOffsetAndPartialPageUsesActualRanks()
    {
        var empty = Page();
        Assert.That(PersonalRowState.Resolve(empty, Personal(empty, 10)).Placement, Is.EqualTo(PersonalRowPlacement.Above));
        Assert.That(PersonalRowState.Resolve(empty, Personal(empty, 11)).Placement, Is.EqualTo(PersonalRowPlacement.Below));
        Assert.That(PersonalRowState.Resolve(empty, Personal(empty)).Rank, Is.Null);
        var partial = Page(RatingProvider.BeatLeader, LeaderboardScope.Country, 2, Row(RatingProvider.BeatLeader, 13));
        Assert.That(PersonalRowState.Resolve(partial, Personal(partial, 12)).Placement, Is.EqualTo(PersonalRowPlacement.Above));
        Assert.That(PersonalRowState.Resolve(partial, Personal(partial, 14)).Placement, Is.EqualTo(PersonalRowPlacement.Below));
    }

    [Test]
    public void ScoreSaberFriendsUsesVisualRanksInsteadOfGlobalRowRanks()
    {
        var provider = RatingProvider.ScoreSaber;
        var rows = new[] { Row(provider, 300), Row(provider, 600) };
        var page = Page(provider, LeaderboardScope.Following, 2, rows);
        page.Friends = new ScoreSaberFriends.Selection(2, 12, 10, rows, true, rows, 10, null);
        Assert.That(PersonalRowState.Resolve(page, Personal(page, 10)).Placement, Is.EqualTo(PersonalRowPlacement.Above));
        Assert.That(PersonalRowState.Resolve(page, Personal(page, 13)).Placement, Is.EqualTo(PersonalRowPlacement.Below));
        Assert.That(PersonalRowState.Resolve(page, Personal(page, 1, source: ScopeRankSource.PersonalApi)),
            Is.EqualTo(new PersonalRowState(PersonalRowPlacement.Below)));
    }

    [Test]
    public void LatePersonalResultAndRankChangesRecomputePlacement()
    {
        var page = Page(RatingProvider.BeatLeader, LeaderboardScope.Country, 2, Row(RatingProvider.BeatLeader, 11));
        Assert.That(PersonalRowState.Resolve(page, null).Placement, Is.EqualTo(PersonalRowPlacement.Hidden));
        Assert.That(PersonalRowState.Resolve(page, Personal(page)).Placement, Is.EqualTo(PersonalRowPlacement.Below));
        Assert.That(PersonalRowState.Resolve(page, Personal(page, 7)).Placement, Is.EqualTo(PersonalRowPlacement.Above));
        Assert.That(PersonalRowState.Resolve(page, Personal(page, 15)).Placement, Is.EqualTo(PersonalRowPlacement.Below));
        Assert.That(PersonalRowState.Resolve(page, Personal(page)).Rank, Is.Null);
    }
}
