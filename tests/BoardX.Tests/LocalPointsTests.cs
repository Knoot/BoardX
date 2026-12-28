using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class LocalPointsTests
{
    private static readonly MapContext Map = new(new string('a', 40), "ExpertPlus", "Standard");
    private static ScoreRow Row(double accuracy, string mods = "", long? score = null) =>
        new(new("BeatLeader", "123", "steam"), "42", "Player", 1, score ?? 1, accuracy, 100, null, mods,
            matchFields: new(score, null, null));

    private static RatingMapMetadata Ss => RestRatingMetadataProvider.Parse(RatingMapKey.For(RatingProvider.ScoreSaber, Map),
        new JObject
        {
            ["map"] = new JObject { ["hash"] = Map.Hash },
            ["difficulty"] = new JObject { ["difficulty"] = 9, ["gameMode"] = "SoloStandard" },
            ["id"] = 283461, ["maxScore"] = 1024995,
            ["realm"] = new JObject { ["realmId"] = 2, ["leaderboardStatus"] = "RANKED", ["stars"] = 7.92, ["positiveModifiers"] = false }
        }.ToString())!;

    // Numerical samples from public leaderboards. Only the two local PPv3 knots and endpoints are needed.
    private const string CurveJson = """
        {"maxPP":333.507712512272,"maxScore":1024995,"curve":[[1,5.0961286],[0.982199,1.6393317],[0.982103,1.6363992],[0,0]]}
        """;
    private static PointsCurve Curve => PointsCurve.ParseScoreSaber(CurveJson, 1024995)!;

    [Test]
    public void ScoreSaberUsesBaseScoreAndRejectsIncompatibleData()
    {
        var row = Row(0.98217356, "FS,DA", 1006723);
        Assert.That(LocalPoints.Estimate(Ss, row, Curve), Is.EqualTo(546.47071).Within(0.00001));
        Assert.That(LocalPoints.Estimate(Ss, Row(.95, "SS"), Curve), Is.Zero);
        Assert.That(LocalPoints.Estimate(Ss, Row(.95, "", 100), Curve), Is.Null);
        Assert.That(LocalPoints.Estimate(Ss, row), Is.Null);
        Assert.That(LocalPoints.Estimate(Ss with { ScoreSaberRealmId = 1 }, row, Curve), Is.Null);
        Assert.That(LocalPoints.Estimate(Ss with { ScoreSaberPositiveModifiers = true }, row, Curve), Is.Null);
        Assert.That(PointsCurve.ParseScoreSaber(CurveJson, 123), Is.Null);
    }

    [TestCase("[[1,1],[1,0]]")]
    [TestCase("[[1,1],[0.5,1.1],[0,0]]")]
    [TestCase("[[0.999,1],[0,0]]")]
    [TestCase("[[1,1],[0,-1]]")]
    [TestCase("[[1,1],[0.5,null],[0,0]]")]
    [TestCase("[[1,1],[0,0,0]]")]
    public void InvalidCurveIsNotAnEstimate(string curve) =>
        Assert.That(PointsCurve.ParseScoreSaber("{\"maxPP\":20,\"maxScore\":100,\"curve\":" + curve + "}", 100), Is.Null);

    [TestCase(0.98217356, "", 646.8368)]
    [TestCase(0.97106814, "DA,SF", 629.76)]
    [TestCase(0.98056966, "BE", 613.2781)]
    [TestCase(0.41305763, "", 269.97513, "golf")]
    [TestCase(0.97106814, "DA,SF", 629.76, "sf")]
    public void BeatLeaderUsesMapAndScoreSpeed(double accuracy, string modifiers, double expected, string context = "general")
    {
        var json = """
            {"song":{"hash":"HASH"},"leaderboards":[{"id":"1","difficulty":{
                "difficultyName":"ExpertPlus","modeName":"Standard","status":3,"stars":8.031819,
                "techRating":4.9868913,"passRating":4.7992797,"accRating":9.5627775,
                "predictedAcc":0.97848386,"sliderPercentage":0.029927742,"notes":1122,"noteSpan":217.6,
                "modifierValues":{"da":0,"sf":0.72},
                "modifiersRating":{"sfPredictedAcc":0.969714,"sfPassRating":7.526837,"sfAccRating":12.577291,
                    "sfTechRating":6.2711973,"sfStars":10.796342,"sfSliderPercentage":0.029927775}
            }}]}
            """.Replace("HASH", Map.Hash);
        var map = new MapContext(Map.Hash, Map.Difficulty, Map.Mode, new(context, 2));
        var metadata = RestRatingMetadataProvider.ParseBeatLeaderNative(RatingMapKey.For(RatingProvider.BeatLeader, map), json)!;
        Assert.That(LocalPoints.Estimate(metadata, Row(accuracy, modifiers)), Is.EqualTo(expected).Within(0.002));
        Assert.That(LocalPoints.Estimate(metadata, Row(accuracy, "FS")), Is.Null);
        Assert.That(LocalPoints.Estimate(metadata with { Ranking = MapRanking.Unranked }, Row(accuracy)), Is.Null);
    }

    private static RatingMapMetadata As => new(RatingMapKey.For(RatingProvider.AccSaberReloaded, Map),
        MapRanking.Ranked, "Ranked", 10.9, false, default);

    [Test]
    public void AccSaberInterpolatesComplexity()
    {
        Assert.That(LocalPoints.Estimate(As, Row(0.9931802517)), Is.EqualTo(1155.497489).Within(0.000001));
        Assert.That(LocalPoints.Estimate(As, Row(1)), Is.EqualTo(1762.9).Within(0.000001));
        Assert.That(LocalPoints.Estimate(As with { Difficulty = null }, Row(.98)), Is.Null);
        Assert.That(LocalPoints.Estimate(As with { Ranking = MapRanking.Unranked }, Row(.98)), Is.Null);
        Assert.That(LocalPoints.Estimate(As, Row(double.NaN)), Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void EstimatesAreDisplayOnlyAndNeverOverwriteResponses(bool curveFirst) => CoreTests.OwnerThread.Run(async () =>
    {
        var page = new LeaderboardPage(new(RatingProvider.BeatLeader, Map), new[] { Row(.98217356, "", 1006723) }, 1, DateTimeOffset.UtcNow);
        var ss = new TaskCompletionSource<SecondaryScore?>();
        var acc = new TaskCompletionSource<SecondaryScore?>();
        var curve = new TaskCompletionSource<PointsCurve?>();
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var enricher = new SecondaryEnricher(new Provider(q => q.Provider == RatingProvider.ScoreSaber ? ss.Task : acc.Task));
        var requests = 0;
        var metadata = new RatingMetadataCache((key, _) => Task.FromResult<RatingMapMetadata?>(key.Provider switch
        {
            RatingProvider.ScoreSaber => Ss,
            RatingProvider.AccSaberReloaded => As,
            _ => null
        }));
        var session = new LeaderboardSession(new Primary(page), enricher: enricher, metadata: metadata)
        {
            LoadScoreSaberCurve = (_, _) => { requests++; return curve.Task; }
        };
        session.EnrichmentChanged += snapshot =>
        {
            if (snapshot.Rows[0].AccSaber.EstimatedPoints.HasValue) ready.TrySetResult(true);
            if (snapshot.Rows[0].OtherRating.EstimatedPoints != null) shown.TrySetResult(true);
        };
        var load = session.ShowAsync(page.Query);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        SecondaryRow Current() => session.Enrichment!.Rows[0];
        Assert.That(Current().AccSaber.EstimatedPoints, Is.Positive);
        Assert.That(Current().AccSaber.Score, Is.Null);
        Assert.That(enricher.CacheCount, Is.Zero);
        if (curveFirst)
        {
            curve.SetResult(Curve);
            await shown.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.That(ScoreDisplay.Points(Current().OtherRating), Is.EqualTo(("546.47", (RatingProvider?)RatingProvider.ScoreSaber)));
            Assert.That(ScoreOverview.Select(page, null, 0)!.RatingPoints(true, Current(), false).ElementAt(1).Value, Is.EqualTo("546.47"));
        }
        var query = new SecondaryQuery(RatingProvider.ScoreSaber, Map, "123");
        ss.SetResult(new(query, new("ScoreSaber", "123"), "12", 123, .96, 501.25, null, ""));
        acc.SetResult(null);
        await load.WaitAsync(TimeSpan.FromSeconds(3));
        if (!curveFirst) curve.SetResult(Curve);
        await session.DrainAsync();
        Assert.That(requests, Is.EqualTo(1));
        Assert.That(Current().OtherRating.EstimatedPoints, Is.Null);
        Assert.That(Current().OtherRating.Score?.Points, Is.EqualTo(501.25));
        Assert.That(Current().AccSaber.Status, Is.EqualTo(SecondaryStatus.NotFound));
        Assert.That(Current().AccSaber.EstimatedPoints, Is.Null);
        Assert.That(enricher.CacheCount, Is.EqualTo(1));
    });

    [Test]
    public void MatchingRoundedValueRetainsTextAndColor()
    {
        var query = new SecondaryQuery(RatingProvider.AccSaberReloaded, Map, "123");
        var loading = new SecondaryCell(query.Provider, SecondaryStatus.Loading, "")
            { EstimatedPoints = LocalPoints.Estimate(As, Row(.9931802517)) };
        var actual = new SecondaryScore(query, new("AccSaber", "123"), "1", 367432, .9931802517, 1155.497489, null, "");
        var confirmed = new SecondaryCell(query.Provider, SecondaryStatus.Available, "", actual,
            matchResult: new(PlayMatchStatus.Linked, null));
        Assert.That(ScoreDisplay.Points(loading).Text, Is.EqualTo("1155.50"));
        Assert.That(ScoreDisplay.Points(confirmed), Is.EqualTo(ScoreDisplay.Points(loading)));
        Assert.That(ScoreDisplay.Points(confirmed.WithPlayMatch(new(PlayMatchStatus.Different, null))).Text, Is.EqualTo("1155.50*"));
    }

    [Test]
    public void HiddenScoreSaberDoesNotLoadCurveAndFailedAccSaberKeepsEstimate() => CoreTests.OwnerThread.Run(async () =>
    {
        var page = new LeaderboardPage(new(RatingProvider.BeatLeader, Map), new[] { Row(.9931802517) }, 1, DateTimeOffset.UtcNow);
        var calls = 0;
        var session = new LeaderboardSession(new Primary(page), pointsColumns: PointsColumns.AccSaber,
            metadata: new RatingMetadataCache((key, _) => Task.FromResult<RatingMapMetadata?>(key.Provider switch
            {
                RatingProvider.ScoreSaber => Ss, RatingProvider.AccSaberReloaded => As, _ => null
            })),
            enricher: new SecondaryEnricher(new Provider(_ => throw new ProviderException("offline", 503))))
        {
            LoadScoreSaberCurve = (_, _) => { ++calls; return Task.FromResult<PointsCurve?>(Curve); }
        };
        await session.ShowAsync(page.Query);
        var row = session.Enrichment!.Rows[0];
        Assert.That(calls, Is.Zero);
        Assert.That(row.OtherRating.Status, Is.EqualTo(SecondaryStatus.Hidden));
        Assert.That(row.AccSaber.Status, Is.EqualTo(SecondaryStatus.Error));
        Assert.That(row.AccSaber.Score, Is.Null);
        Assert.That(ScoreDisplay.Points(row.AccSaber).Text, Is.EqualTo("1155.50"));
    });

    [Test]
    public void DisabledEstimatesLeaveServerLookupsEnabled() => CoreTests.OwnerThread.Run(async () =>
    {
        var page = new LeaderboardPage(new(RatingProvider.BeatLeader, Map), new[] { Row(.98) }, 1, DateTimeOffset.UtcNow);
        var curves = 0;
        var estimates = 0;
        var session = new LeaderboardSession(new Primary(page),
            metadata: new RatingMetadataCache((key, _) => Task.FromResult<RatingMapMetadata?>(key.Provider switch
            {
                RatingProvider.ScoreSaber => Ss, RatingProvider.AccSaberReloaded => As, _ => null
            })),
            enricher: new SecondaryEnricher(new Provider(q => Task.FromResult<SecondaryScore?>(
                new(q, new(q.Provider.ToString(), q.PlayerId), "1", 50, .95, 30, null, "")))))
        {
            LoadScoreSaberCurve = (_, _) => { ++curves; return Task.FromResult<PointsCurve?>(Curve); }
        };
        session.EnrichmentChanged += snapshot =>
        {
            if (snapshot.Rows[0].AccSaber.EstimatedPoints.HasValue || snapshot.Rows[0].OtherRating.EstimatedPoints.HasValue) estimates++;
        };
        await session.SetPointsColumnsAsync(PointsColumns.All, false);
        await session.ShowAsync(page.Query);
        Assert.That(curves, Is.Zero);
        Assert.That(estimates, Is.Zero);
        Assert.That(session.Enrichment!.Rows[0].OtherRating.Score?.Points, Is.EqualTo(30));
        Assert.That(session.Enrichment.Rows[0].AccSaber.Score?.Points, Is.EqualTo(30));
        await session.SetPointsColumnsAsync(PointsColumns.All, true);
        await session.ShowAsync(page.Query, refresh: true);
        Assert.That(curves, Is.EqualTo(1));
        Assert.That(estimates, Is.Positive);
    });

    private sealed class Primary(LeaderboardPage page) : ILeaderboardProvider
    {
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token) => Task.FromResult(page);
    }

    private sealed class Provider(Func<SecondaryQuery, Task<SecondaryScore?>> load) : ISecondaryScoreProvider
    {
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) => load(query);
    }
}
