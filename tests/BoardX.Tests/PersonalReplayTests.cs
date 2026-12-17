using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class PersonalReplayTests
{
    private static readonly MapContext Map = new(new string('a', 40), "Expert", "Standard");
    private static readonly Uri Link = new("https://cdn.replays.beatleader.com/fixture.bsor");
    private static readonly PlayerIdentity Local = new("Platform", "76561198000000001", "steam");

    [TestCase(RatingProvider.BeatLeader, true)]
    [TestCase(RatingProvider.BeatLeader, false)]
    [TestCase(RatingProvider.ScoreSaber, true)]
    [TestCase(RatingProvider.ScoreSaber, false)]
    public void UsesYouFromTheEffectivePrimary(RatingProvider provider, bool onPage)
    {
        var page = Page(provider, onPage ? 1 : 3);
        var snapshot = Snapshot(page, onPage);
        var result = PersonalReplay.Select(page.Query, page, snapshot, Local.ProfileId);
        Assert.That(result, Is.EqualTo(ScoreOverview.Select(page, snapshot, -1)));
        Assert.That(result!.Provider, Is.EqualTo(provider));
        Assert.That(result.PlayerId, Is.EqualTo(Local.ProfileId));
        Assert.That(result.ReplayUri, Is.EqualTo(provider == RatingProvider.BeatLeader ? Link : null));
        Assert.That(page.Rows.Any(row => row.Player.ProfileId == Local.ProfileId), Is.EqualTo(onPage));
    }

    [TestCase(true, true, RatingProvider.BeatLeader)]
    [TestCase(false, true, RatingProvider.ScoreSaber)]
    public void AutoUsesItsResolvedProviderWithoutLookingUpTheOtherResult(bool bl, bool ss, RatingProvider expected)
    {
        var provider = PrimarySelection.Resolve("Auto", bl, ss) == "BL" ? RatingProvider.BeatLeader : RatingProvider.ScoreSaber;
        var active = Page(provider);
        var other = Page(provider == RatingProvider.BeatLeader ? RatingProvider.ScoreSaber : RatingProvider.BeatLeader);
        Assert.That(PersonalReplay.Select(active.Query, active, Snapshot(active), Local.ProfileId)?.Provider, Is.EqualTo(expected));
        Assert.That(PersonalReplay.Select(active.Query, active, Snapshot(other), Local.ProfileId), Is.Null);
    }

    [TestCase(PersonalStatus.Loading)]
    [TestCase(PersonalStatus.NotFound)]
    [TestCase(PersonalStatus.NoIdentity)]
    [TestCase(PersonalStatus.IdentityMismatch)]
    [TestCase(PersonalStatus.Unsupported)]
    [TestCase(PersonalStatus.Error)]
    public void RefusesUnavailablePersonalStatuses(PersonalStatus status)
    {
        var page = Page(RatingProvider.BeatLeader);
        var personal = Snapshot(page, status: status);
        Assert.That(PersonalReplay.Select(page.Query, page, personal, Local.ProfileId), Is.Null);
        Assert.That(PersonalReplay.Select(page.Query, page, null, Local.ProfileId), Is.Null);
    }

    [Test]
    public void RefusesDifferentPageQueryDifficultyPrimaryOrAccount()
    {
        var page = Page(RatingProvider.BeatLeader);
        var personal = Snapshot(page);
        var next = Page(RatingProvider.BeatLeader, 2);
        var sameQueryDifferentPage = Page(RatingProvider.BeatLeader);
        Assert.That(PersonalReplay.Select(next.Query, page, personal, Local.ProfileId), Is.Null);
        Assert.That(PersonalReplay.Select(page.Query, sameQueryDifferentPage, personal, Local.ProfileId), Is.Null);
        var anotherMap = new LeaderboardQuery(page.Query.Provider, new MapContext(Map.Hash, "Hard", "Standard"));
        Assert.That(PersonalReplay.Select(anotherMap, page, personal, Local.ProfileId), Is.Null);
        Assert.That(PersonalReplay.Select(Page(RatingProvider.ScoreSaber).Query, page, personal, Local.ProfileId), Is.Null);
        Assert.That(PersonalReplay.Select(page.Query, page, personal, null), Is.Null);
        Assert.That(PersonalReplay.Select(page.Query, page, personal, Local.ProfileId + "1"), Is.Null);
        Assert.That(PersonalReplay.Select(page.Query, page, Snapshot(page, player: new("BL", Local.ProfileId, "oculus")), Local.ProfileId), Is.Null);
    }

    [TestCase(true, false, null, true)]
    [TestCase(false, true, null, true)]
    [TestCase(false, false, null, false)]
    [TestCase(true, false, "Downloader unavailable", false)]
    [TestCase(false, true, "Downloader unavailable", true)]
    public void BeatLeaderLocalReplayDoesNotRequireADownload(bool remote, bool saved, string? service, bool available)
    {
        Assert.That(ReplayRules.BeatLeaderSourceUnavailable(remote ? Link : null, saved, service) == null, Is.EqualTo(available));
        var page = Page(RatingProvider.BeatLeader);
        var score = PersonalReplay.Select(page.Query, page, Snapshot(page), Local.ProfileId)!;
        Assert.That(PersonalReplay.Unavailable(score with { ReplayUri = null }, true), Is.Null);
        Assert.That(PersonalReplay.Unavailable(score with { ScoreId = "invalid" }, true), Is.Not.Null);
    }

    [TestCase(true, true, true)]
    [TestCase(null, true, true)]
    [TestCase(false, true, false)]
    [TestCase(true, false, false)]
    [TestCase(null, null, false)]
    public void ScoreSaberRetainsReplayAvailabilityRules(bool? hasReplay, bool? mapMatches, bool available)
    {
        var page = Page(RatingProvider.ScoreSaber);
        var score = PersonalReplay.Select(page.Query, page, Snapshot(page), Local.ProfileId)! with { HasScoreSaberReplay = hasReplay };
        Assert.That(PersonalReplay.Unavailable(score, mapMatches) == null, Is.EqualTo(available));
        Assert.That(PersonalReplay.Unavailable(score with { ScoreId = "2147483648" }, true), Is.Not.Null);
    }

    [Test]
    public void SecondaryDataAndPointsDoNotReidentifyTheReplay()
    {
        var page = Page(RatingProvider.BeatLeader);
        var personal = Snapshot(page);
        var selected = PersonalReplay.Select(page.Query, page, personal, Local.ProfileId)!;
        var refreshed = new PersonalScoreSnapshot(page, PersonalStatus.Available, "", Local,
            personal.Score!.WithPoints(45), fromPage: true);
        Assert.That(PersonalReplay.SameResult(selected, PersonalReplay.Select(page.Query, page, refreshed, Local.ProfileId)), Is.True);
        Assert.That(PersonalReplay.SameResult(selected, selected with { ScoreId = "12" }), Is.False);
        Assert.That(PersonalReplay.SameResult(selected, selected with { Timeset = "202" }), Is.False);
        Assert.That(PersonalReplay.SameResult(selected, selected with { ReplayUri = null }), Is.False);
        Assert.That(PersonalReplay.SameResult(selected, selected with { Provider = RatingProvider.ScoreSaber }), Is.False);
    }

    [Test]
    public void OnlyTheOwnerCanUseTheSharedGateAndOldGenerationsCannotPublish()
    {
        var context = new ReplayContext();
        var nextMenu = new ReplayContext();
        var gate = 0;
        context.Replace(ReplayOwner.MyReplay);
        var previous = context.Revision;
        Assert.That(context.TryBegin(ReplayOwner.ScoreDetails, ref gate), Is.False);
        Assert.That(context.TryBegin(ReplayOwner.MyReplay, ref gate), Is.True);
        Assert.That(context.TryBegin(ReplayOwner.MyReplay, ref gate), Is.False);
        nextMenu.Replace(ReplayOwner.ScoreDetails);
        Assert.That(nextMenu.TryBegin(ReplayOwner.ScoreDetails, ref gate), Is.False);
        Assert.That(context.CanOpen(ReplayOwner.ScoreDetails), Is.True);
        context.Replace(ReplayOwner.ScoreDetails);
        Assert.That(context.CanOpen(ReplayOwner.MyReplay), Is.False);
        Assert.That(context.Owns(ReplayOwner.MyReplay), Is.False);
        Assert.That(context.CanPublish(previous), Is.False);
        Assert.That(context.TryBegin(ReplayOwner.ScoreDetails, ref gate), Is.False);
        Interlocked.Exchange(ref gate, 0);
        Assert.That(context.TryBegin(ReplayOwner.ScoreDetails, ref gate), Is.True);
        var active = context.Revision;
        context.Replace(ReplayOwner.None);
        Assert.That(context.CanPublish(active), Is.False);
        Assert.That(context.TryBegin(ReplayOwner.None, ref gate), Is.False);
    }

    [Test]
    public void CoverReusesTheSameSelectionAndRejectsAnEarlierVisitToTheSameMap()
    {
        var original = default(ReplayCoverSelection).Select("levelA");
        Assert.That(original.Select("levelA"), Is.EqualTo(original));
        var anotherMap = original.Select("levelB");
        var returned = anotherMap.Select("levelA");
        Assert.That(returned.LevelId, Is.EqualTo(original.LevelId));
        Assert.That(returned, Is.Not.EqualTo(original));
        var hidden = returned.Select(null);
        Assert.That(hidden.LevelId, Is.Null);
        Assert.That(hidden, Is.Not.EqualTo(returned));
    }

    private static LeaderboardPage Page(RatingProvider provider, int page = 1) =>
        new(new LeaderboardQuery(provider, Map, page),
            page == 1
                ? [new ScoreRow(Local, "11", "Fixture", 1, 1000, .9, 10, "201", null,
                    beatLeaderReplayUri: provider == RatingProvider.BeatLeader ? Link : null)]
                : [],
            50, DateTimeOffset.UtcNow);

    private static PersonalScoreSnapshot Snapshot(LeaderboardPage page, bool onPage = true,
        PersonalStatus status = PersonalStatus.Available, PlayerIdentity? player = null) =>
        new(page, status, "", Local,
            new SecondaryScore(new SecondaryQuery(page.Query.Provider, page.Map, Local.ProfileId), player ?? Local,
                "11", 1000, .9, 10, "201", null, beatLeaderReplayUri: page.Query.Provider == RatingProvider.BeatLeader ? Link : null),
            fromPage: onPage);
}
