using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using System.Net;

namespace BoardX.Tests;

public sealed class PlayMatchResolverTests
{
    private const RatingProvider Bl = RatingProvider.BeatLeader;
    private const RatingProvider Ss = RatingProvider.ScoreSaber;
    private const RatingProvider As = RatingProvider.AccSaberReloaded;
    private static readonly DateTimeOffset Time = DateTimeOffset.FromUnixTimeSeconds(1767261600);
    private static readonly MapContext Map = new("0000000000000000000000000000000000000001", "ExpertPlus", "Standard");
    private static readonly PlayMatchResolver Resolver = new();

    private static SecondaryScore Score(RatingProvider provider, string? id = null, long? basis = 90_000,
        double? seconds = 0, int? combo = 123, string? mods = "", string? bl = null, string? ss = null,
        MapContext? map = null, string player = "player", long modified = 91_000, ScorePlayDetails details = default)
    {
        var query = new SecondaryQuery(provider, map ?? Map, player);
        return new SecondaryScore(query, new PlayerIdentity(provider.ToString(), player), id ?? provider.ToString(),
            modified, .95, 0, null, mods, bl, ss, playDetails: details,
            matchFields: new PlayMatchFields(basis, seconds.HasValue ? Time.AddSeconds(seconds.Value) : null, combo));
    }

    [TestCase(10, PlayMatchStatus.Probable)]
    [TestCase(10.001, PlayMatchStatus.Unknown)]
    [TestCase(86400, PlayMatchStatus.Unknown)]
    public void PairRequiresCloseTimeWithEqualBaseAndIgnoresModifiedScore(double seconds, PlayMatchStatus expected) =>
        Assert.That(Resolver.Resolve(Score(Bl), Score(Ss, seconds: seconds, modified: 140_000)).Status, Is.EqualTo(expected));

    [TestCase(Bl)]
    [TestCase(Ss)]
    public void DirectAccSaberLinkRequiresEvidenceWithinSixtySeconds(RatingProvider provider)
    {
        var primary = Score(provider, mods: "NF");
        SecondaryScore Linked(double? seconds, long? basis = 90_000, int? combo = null) =>
            Score(As, seconds: seconds, basis: basis, combo: combo, mods: "00000000-0000-0000-0000-000000000001",
                bl: provider == Bl ? primary.ScoreId : null, ss: provider == Ss ? primary.ScoreId : null);
        Assert.That(Resolver.Resolve(primary, Linked(60)).Status, Is.EqualTo(PlayMatchStatus.Linked));
        Assert.That(Resolver.Resolve(primary, Linked(60.001)).Status, Is.EqualTo(PlayMatchStatus.Conflict));
        Assert.That(Resolver.Resolve(primary, Linked(null)).Status, Is.EqualTo(PlayMatchStatus.Unknown));
        Assert.That(Resolver.Resolve(primary, Linked(0, null)).Status, Is.EqualTo(PlayMatchStatus.Unknown));
        Assert.That(Resolver.Resolve(primary, Linked(0, 90_001)).Status, Is.EqualTo(PlayMatchStatus.Conflict));
        Assert.That(Resolver.Resolve(primary, Linked(0, combo: 124)).Status, Is.EqualTo(PlayMatchStatus.Conflict));
    }

    [Test]
    public void AccSaberBridgeRequiresBothExactLinksAndConsistentRecords()
    {
        var bl = Score(Bl);
        var ss = Score(Ss, seconds: 8);
        var asScore = Score(As, seconds: 3, bl: bl.ScoreId, ss: ss.ScoreId);
        Assert.That(Resolver.Resolve(bl, ss).Status, Is.EqualTo(PlayMatchStatus.Probable));
        Assert.That(Resolver.Resolve(bl, ss, asScore).Status, Is.EqualTo(PlayMatchStatus.Linked));
        Assert.That(Resolver.Resolve(ss, bl, asScore), Is.EqualTo(Resolver.Resolve(bl, ss, asScore)));
        Assert.That(Resolver.Resolve(bl, ss, Score(As, bl: bl.ScoreId, ss: "other")).Status, Is.EqualTo(PlayMatchStatus.Conflict));
        Assert.That(Resolver.Resolve(bl, ss, Score(As, bl: bl.ScoreId)).Status, Is.EqualTo(PlayMatchStatus.Probable));
        Assert.That(Resolver.Resolve(bl, ss, Score(As, bl: bl.ScoreId, ss: ss.ScoreId, combo: 124)).Status, Is.EqualTo(PlayMatchStatus.Conflict));
        var late = Score(Ss, seconds: 100);
        Assert.That(Resolver.Resolve(bl, late, Score(As, seconds: 50, bl: bl.ScoreId, ss: late.ScoreId)).Status,
            Is.EqualTo(PlayMatchStatus.Conflict));
    }

    [TestCase(86400, 91000, 124, PlayMatchStatus.Unknown)]
    [TestCase(86400.001, 91000, 124, PlayMatchStatus.Different)]
    [TestCase(86401, 90000, 124, PlayMatchStatus.Unknown)]
    [TestCase(86401, 91000, 123, PlayMatchStatus.Unknown)]
    public void DifferentRequiresThreeIndependentDisagreements(double seconds, long basis, int combo, PlayMatchStatus expected) =>
        Assert.That(Resolver.Resolve(Score(Bl), Score(Ss, seconds: seconds, basis: basis, combo: combo)).Status, Is.EqualTo(expected));

    [Test]
    public void MissingEvidenceDoesNotCreateConflictsAndZeroIsARealCounter()
    {
        Assert.That(Resolver.Resolve(Score(Bl), Score(Ss, basis: null)).Status, Is.EqualTo(PlayMatchStatus.Unknown));
        Assert.That(Resolver.Resolve(Score(Bl), Score(Ss, seconds: null)).Status, Is.EqualTo(PlayMatchStatus.Unknown));
        Assert.That(Resolver.Resolve(Score(Bl), Score(Ss, combo: null)).Status, Is.EqualTo(PlayMatchStatus.Unknown));
        Assert.That(Resolver.Resolve(Score(Bl, combo: null, details: new(0, null, null, null, null, null)),
            Score(Ss, combo: null, details: new(0, null, null, null, null, null))).Status, Is.EqualTo(PlayMatchStatus.Probable));
        Assert.That(Resolver.Resolve(Score(Bl), Score(Ss, combo: 124)).Status, Is.EqualTo(PlayMatchStatus.Conflict));
    }

    [TestCase(" NF, OP, nf ", "op,NF", PlayMatchStatus.Probable)]
    [TestCase("NF,UNKNOWN", "NF", PlayMatchStatus.Conflict)]
    [TestCase("NF", "", PlayMatchStatus.Conflict)]
    [TestCase("NF", null, PlayMatchStatus.Probable)]
    public void ModifierSetsRespectUnknownCodesAndMissingLists(string? first, string? second, PlayMatchStatus expected) =>
        Assert.That(Resolver.Resolve(Score(Bl, mods: first), Score(Ss, mods: second)).Status, Is.EqualTo(expected));

    [Test]
    public void AccSaberUuidsDoNotCountAsComparableModifierCodes() =>
        Assert.That(Resolver.Resolve(Score(Bl, mods: "NF"), Score(As, mods: "00000000-0000-0000-0000-000000000001")).Status,
            Is.EqualTo(PlayMatchStatus.Probable));

    [Test]
    public void ContextAndExactIdentityAreRequired()
    {
        var primary = Score(Bl);
        foreach (var other in new[]
        {
            Score(Ss, player: "other"),
            Score(Ss, map: new MapContext(new string('b', 40), Map.Difficulty, Map.Mode)),
            Score(Ss, map: new MapContext(Map.Hash, "Hard", Map.Mode)),
            Score(Ss, map: new MapContext(Map.Hash, Map.Difficulty, "OneSaber"))
        })
            Assert.That(Resolver.Resolve(primary, other).Status, Is.EqualTo(PlayMatchStatus.Unknown));
    }

    [TestCase(PlayMatchStatus.Confirmed, "0.00")]
    [TestCase(PlayMatchStatus.Linked, "0.00")]
    [TestCase(PlayMatchStatus.Probable, "0.00")]
    [TestCase(PlayMatchStatus.Different, "0.00*")]
    [TestCase(PlayMatchStatus.Unknown, "0.00*")]
    [TestCase(PlayMatchStatus.Conflict, "0.00*")]
    public void DisplayKeepsActualZeroAndProviderColor(PlayMatchStatus match, string text)
    {
        var cell = new SecondaryCell(As, SecondaryStatus.Available, "", Score(As), matchResult: new(match, null));
        Assert.That(ScoreDisplay.Points(cell), Is.EqualTo((text, (RatingProvider?)As)));
    }

    [Test]
    public void ParsersPreserveProviderEvidenceAndDoNotSubstitutePlayTime()
    {
        var blJson = Fixture("bl-score.json");
        blJson["baseScore"] = 0;
        blJson["maxCombo"] = 0;
        var player = blJson.Value<string>("playerId")!;
        var bl = new SecondaryQuery(Bl, Map, player);
        Assert.That(RestSecondaryProvider.Parse(bl, blJson.ToString()).MatchFields.PublishedAt, Is.Null);
        blJson["timepost"] = "1767261601";
        var blScore = RestSecondaryProvider.Parse(bl, blJson.ToString());
        Assert.That(blScore.MatchFields, Is.EqualTo(new PlayMatchFields(0, Time.AddSeconds(1), 0)));
        Assert.That(blScore.Timeset, Is.EqualTo("1767261600"));
        Assert.That(blScore.WithPoints(null).MatchFields, Is.EqualTo(blScore.MatchFields));

        var ssJson = (JObject)Fixture("ss-page.json")["data"]![0]!;
        ssJson["unmodifiedScore"] = 12345;
        ssJson["createdAt"] = "2026-01-01T13:00:00+03:00";
        ssJson["maxCombo"] = "unknown";
        var ss = ScoreSaberProvider.ParseScore(ssJson);
        Assert.That(ss.MatchFields, Is.EqualTo(new PlayMatchFields(12345, Time, null)));

        var asJson = Fixture("as-score.json");
        asJson["scoreNoMods"] = 90_000;
        asJson["misses"] = 0;
        asJson["bombHits"] = 2;
        asJson["blScoreId"] = JToken.Parse("9007199254740993");
        asJson["ssScoreId"] = new JObject();
        var acc = RestSecondaryProvider.Parse(new SecondaryQuery(As, Map, player), asJson.ToString());
        Assert.That(acc.MatchFields, Is.EqualTo(new PlayMatchFields(90_000, Time, null)));
        Assert.That(acc.PlayDetails.MissedNotes, Is.Zero);
        Assert.That(acc.PlayDetails.BombCuts, Is.EqualTo(2));
        Assert.That(acc.PlayDetails.WallsHit, Is.Null);
        Assert.That(acc.BeatLeaderScoreId, Is.EqualTo("9007199254740993"));
        Assert.That(acc.ScoreSaberScoreId, Is.Null);
    }

    [TestCase("null", null)]
    [TestCase("[]", "")]
    [TestCase("[\"NF\"]", "NF")]
    [TestCase(null, null)]
    public void ProviderParsersPreserveModifierListPresence(string? json, string? expected)
    {
        var ss = (JObject)Fixture("ss-page.json")["data"]![0]!;
        var acc = Fixture("as-score.json");
        if (json == null)
        {
            ss.Remove("mods");
            acc.Remove("modifierIds");
        }
        else
        {
            ss["mods"] = JToken.Parse(json);
            acc["modifierIds"] = JToken.Parse(json);
        }

        Assert.That(ScoreSaberProvider.ParseScore(ss).Modifiers, Is.EqualTo(expected));
        Assert.That(RestSecondaryProvider.Parse(new SecondaryQuery(As, Map, "76561198000000001"), acc.ToString())
            .Modifiers, Is.EqualTo(expected));
    }

    [TestCase("[\"NF\", 1]")]
    [TestCase("[null]")]
    [TestCase("[{}]")]
    [TestCase("[[]]")]
    [TestCase("\"NF\"")]
    public void ProviderParsersRejectMalformedModifierLists(string json)
    {
        var ss = (JObject)Fixture("ss-page.json")["data"]![0]!;
        var acc = Fixture("as-score.json");
        ss["mods"] = JToken.Parse(json);
        acc["modifierIds"] = JToken.Parse(json);

        Assert.Throws<Newtonsoft.Json.JsonException>(() => ScoreSaberProvider.ParseScore(ss));
        Assert.Throws<Newtonsoft.Json.JsonException>(() =>
            RestSecondaryProvider.Parse(new SecondaryQuery(As, Map, "76561198000000001"), acc.ToString()));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void EnrichmentReclassifiesWhenThirdScoreArrivesAndUsesNoExtraLookups(bool ssFirst) => CoreTests.OwnerThread.Run(async () =>
    {
        var provider = new PendingScores();
        var enricher = new SecondaryEnricher(provider);
        var ratings = new[] { Ss, As }.ToDictionary(rating => rating, rating => Task.FromResult<RatingMapMetadata?>(
            new RatingMapMetadata(RatingMapKey.For(rating, Map), MapRanking.Ranked, "Ranked", null, false, Time)));
        var snapshots = new List<EnrichmentSnapshot>();
        var firstPublished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = Page(Bl.ToString(), 90_000);
        var running = enricher.EnrichAsync(page, snapshot =>
        {
            snapshots.Add(snapshot);
            var row = snapshot.Rows[0];
            if ((ssFirst ? row.OtherRating : row.AccSaber).Status == SecondaryStatus.Available)
                firstPublished.TrySetResult(true);
        }, false, CancellationToken.None, PointsColumns.All, null, ratings);

        await provider.BothStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        provider.Complete(ssFirst ? Ss : As);
        await firstPublished.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var interim = snapshots.Last().Rows[0];
        Assert.That(ssFirst ? interim.OtherRating.PlayMatch : interim.AccSaber.PlayMatch,
            Is.EqualTo(ssFirst ? PlayMatchStatus.Probable : PlayMatchStatus.Linked));
        provider.Complete(ssFirst ? As : Ss);
        await running;
        var final = snapshots.Last().Rows[0];
        Assert.That(final.OtherRating.PlayMatch, Is.EqualTo(PlayMatchStatus.Linked));
        Assert.That(final.AccSaber.PlayMatch, Is.EqualTo(PlayMatchStatus.Linked));
        Assert.That(snapshots.All(snapshot => ReferenceEquals(snapshot.Page, page)), Is.True);
        Assert.That(provider.Calls, Is.EqualTo(2));

        EnrichmentSnapshot? cached = null;
        var otherPlay = Page("new-primary-id", 89_999);
        await enricher.EnrichAsync(otherPlay, snapshot => cached = snapshot, false, CancellationToken.None,
            PointsColumns.ScoreSaber);
        Assert.That(cached!.Rows[0].OtherRating.PlayMatch, Is.EqualTo(PlayMatchStatus.Unknown));
        Assert.That(cached.Rows[0].OtherRating.Score, Is.SameAs(final.OtherRating.Score));
        Assert.That(cached.Rows[0].AccSaber.Status, Is.EqualTo(SecondaryStatus.Hidden));
        Assert.That(provider.Calls, Is.EqualTo(2));
    });

    [Test]
    public void RestEnrichmentUsesOnlyExistingProviderRequests() => CoreTests.OwnerThread.Run(async () =>
    {
        var ss = (JObject)Fixture("ss-page.json")["data"]![0]!;
        ss["createdAt"] = Time.ToString("O");
        ss["maxCombo"] = 123;
        var acc = Fixture("as-score.json");
        acc["userId"] = 76561198000000011L;
        acc["timeSet"] = Time.ToString("O");
        acc["scoreNoMods"] = ss["unmodifiedScore"]!.DeepClone();
        acc["maxCombo"] = 123;
        using var handler = new MatchTransport(ss.ToString(), acc.ToString());
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var enricher = new SecondaryEnricher(new RestSecondaryProvider(transport, checkScoreSaberMetadata: false));
        var row = new ScoreRow(new PlayerIdentity("BeatLeader", "76561198000000011"), "20900001", "Player", 1,
            2_215_218, .97, 1, null, "", matchFields: new PlayMatchFields(2_215_218, Time, 123));
        var page = new LeaderboardPage(new LeaderboardQuery(Bl, Map), new[] { row }, 1, Time);
        EnrichmentSnapshot? result = null;
        await enricher.EnrichAsync(page, next => result = next, false, CancellationToken.None);
        Assert.That(result!.Rows[0].OtherRating.PlayMatch, Is.EqualTo(PlayMatchStatus.Linked));
        Assert.That(result.Rows[0].AccSaber.PlayMatch, Is.EqualTo(PlayMatchStatus.Linked));
        Assert.That(handler.Calls, Is.EqualTo(2));
        await enricher.EnrichAsync(page, next => result = next, false, CancellationToken.None);
        Assert.That(result!.Rows[0].OtherRating.PlayMatch, Is.EqualTo(PlayMatchStatus.Linked));
        Assert.That(handler.Calls, Is.EqualTo(2));
    });

    private sealed class MatchTransport(string ss, string acc) : HttpMessageHandler
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            var json = request.RequestUri!.Host switch
            {
                "scoresaber.com" => ss,
                "api.accsaber.com" => acc,
                _ => throw new InvalidOperationException("Unexpected request for play matching.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Test]
    public void OffPageYouUsesItsOwnPrimaryPlayFields() => CoreTests.OwnerThread.Run(async () =>
    {
        var session = new LeaderboardSession(new EmptyPageProvider(),
            personal: new PersonalScoreLoader(new Local(), new Personal()),
            enricher: new SecondaryEnricher(new ImmediateScores()));
        await session.ShowAsync(new LeaderboardQuery(Bl, Map));
        Assert.That(session.Personal!.FromPage, Is.False);
        Assert.That(session.Personal.Score!.MatchFields.BaseScore, Is.EqualTo(90_000));
        Assert.That(session.Personal.Secondary!.OtherRating.PlayMatch, Is.EqualTo(PlayMatchStatus.Linked));
    });

    private static LeaderboardPage Page(string scoreId, long basis)
    {
        var row = new ScoreRow(new PlayerIdentity("BeatLeader", "player"), scoreId, "Player", 1, 91_000,
            .95, 1, null, "", matchFields: new PlayMatchFields(basis, Time, 123));
        return new LeaderboardPage(new LeaderboardQuery(Bl, Map), new[] { row }, 1, Time);
    }

    private sealed class PendingScores : ISecondaryScoreProvider
    {
        public int Calls;
        public readonly TaskCompletionSource<bool> BothStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<SecondaryScore?> _ss = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<SecondaryScore?> _as = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token)
        {
            if (++Calls == 2) BothStarted.SetResult(true);
            return (query.Provider == Ss ? _ss : _as).Task;
        }

        public void Complete(RatingProvider provider) => (provider == Ss ? _ss : _as).SetResult(Secondary(provider));
    }

    private static SecondaryScore Secondary(RatingProvider provider) => provider == As
        ? Score(As, bl: Bl.ToString(), ss: Ss.ToString()) : Score(Ss);

    private sealed class ImmediateScores : ISecondaryScoreProvider
    {
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) =>
            Task.FromResult<SecondaryScore?>(Secondary(query.Provider));
    }

    private sealed class EmptyPageProvider : ILeaderboardProvider
    {
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token) =>
            Task.FromResult(new LeaderboardPage(query, Array.Empty<ScoreRow>(), 0, Time));
    }

    private sealed class Local : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken token) =>
            Task.FromResult<PlayerIdentity?>(new PlayerIdentity("Platform", "player"));
    }

    private sealed class Personal : IPersonalScoreProvider
    {
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) =>
            Task.FromResult<SecondaryScore?>(Score(Bl));
    }

    private static JObject Fixture(string name) => JObject.Parse(File.ReadAllText(Path.Combine(
        TestContext.CurrentContext.TestDirectory, "Fixtures", name)));
}
