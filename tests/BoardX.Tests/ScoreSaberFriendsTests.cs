using BoardX.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ScoreSaberFriendsTests
{
    private const string Owner = "76561197960265728";
    private static readonly MapContext Map = new(new string('A', 40), "Expert", "Standard");

    [Test]
    public void MembershipIncludesOwnerAndNormalizesDecimalIds()
    {
        Assert.That(ScoreSaberFriends.BuildFilter(Owner, Array.Empty<string>()), Is.EqualTo(Owner));
        Assert.That(ScoreSaberFriends.BuildFilter(Owner, new[] { "0002", "2", "0", "-1", "3e2", Owner }),
            Is.EqualTo("2," + Owner));
        Assert.That(ScoreSaberFriends.BuildFilter("0", new[] { "2" }), Is.Null);
        var ids = Enumerable.Range(0, 299).Select(i => (1000000000000000000UL + (ulong)i).ToString()).ToArray();
        Assert.That(ScoreSaberFriends.BuildFilter("12345678901234567890", ids), Has.Length.EqualTo(6000));
        Assert.That(ScoreSaberFriends.BuildFilter("12345678901234567890", ids.Append("1")), Is.Null);
    }

    [TestCase(0, 1, new[] { 1 })]
    [TestCase(1, 1, new[] { 1 })]
    [TestCase(10, 1, new[] { 1 })]
    [TestCase(12, 2, new[] { 1 })]
    [TestCase(13, 2, new[] { 1, 2 })]
    [TestCase(24, 3, new[] { 1, 2 })]
    [TestCase(25, 1, new[] { 1 })]
    [TestCase(25, 2, new[] { 1, 2 })]
    [TestCase(25, 3, new[] { 2, 3 })]
    public void ConvertsVisualPageToLegacyPages(int total, int visualPage, int[] expected)
    {
        Assert.That(ScoreSaberFriends.RequiredPages(visualPage, total, false), Is.EqualTo(expected));
    }

    [Test]
    public void MetadataUsesValidatedDefaultRealmAndRootMaxScore()
    {
        var json = new JObject
        {
            ["id"] = 42,
            ["map"] = new JObject { ["hash"] = Map.Hash },
            ["difficulty"] = new JObject { ["difficulty"] = 7, ["gameMode"] = "SoloStandard" },
            ["realm"] = new JObject { ["realmId"] = 1, ["leaderboardStatus"] = "RANKED" },
            ["legacyMaxScore"] = 100,
            ["maxScore"] = 200
        };
        var parsed = ScoreSaberRankingStatus.ParseMetadata(Map, json.ToString());
        Assert.That((parsed.RealmId, parsed.MaxScore, parsed.LeaderboardId), Is.EqualTo((1, 200L, 42L)));
        json["maxScore"] = -1;
        Assert.That(ScoreSaberRankingStatus.ParseMetadata(Map, json.ToString()).MaxScore, Is.Null);
    }

    [Test]
    public void LegacyAccuracyAndRankUseThePublishedFields()
    {
        var row = Parse(Score(), 200).Rows.Single();
        Assert.That(row.Accuracy, Is.EqualTo(.75));
        Assert.That(row.Rank, Is.EqualTo(342));
        Assert.That(row.Player.ProfileId, Is.EqualTo(Owner));
        Assert.That(row.Modifiers, Is.EqualTo("FS,NA"));
        Assert.That(row.Profile?.AvatarRevision, Is.Null);
        Assert.That(row.PlayDetails.Pauses, Is.Null);
    }

    [TestCase(0, 150, 200)]
    [TestCase(-1, 150, 200)]
    [TestCase(1, -150, 200)]
    [TestCase(1, 150, 0)]
    [TestCase(.5, 150, 200)]
    public void InvalidAccuracyRejectsThePage(double multiplier, int score, long maximum)
    {
        var input = Score();
        input["multiplier"] = multiplier;
        input["modifiedScore"] = score;
        Assert.Throws<JsonException>(() => Parse(input, maximum));
    }

    [Test]
    public void HideNaFiltersWholeSnapshotAndKeepsServerOrder()
    {
        var first = Parse(Score(), 200).Rows.Single();
        var next = new ScoreRow(new PlayerIdentity("ScoreSaber", "2"), "123", "Other", 1100, 150, .75, null, null, "NAX");
        var page = new ScoreSaberFriends.LegacyPage(1, 2, new[] { first, next });
        var selection = ScoreSaberFriends.Select(1, 2, true, new[] { page });
        Assert.That((selection.Total, selection.Offset, selection.Rows.Single()), Is.EqualTo((1, 0, next)));
        Assert.That(ScoreSaberFriends.Select(1, 2, false, new[] { page }).Rows, Is.EqualTo(new[] { first, next }));
        Assert.Throws<ProviderException>(() => ScoreSaberFriends.RequiredPages(1, 25, true));
        Assert.Throws<JsonException>(() => ScoreSaberFriends.Select(1, 2, false, new[] { page with { Total = 3 } }));
        Assert.Throws<JsonException>(() => ScoreSaberFriends.Select(1, 2, false, new[] { page with { Rows = new[] { first, first } } }));
    }

    [Test]
    public async Task LargeSelectionUsesOnlyNeededPagesAndReusesUntilExpired()
    {
        var now = DateTimeOffset.UtcNow;
        var calls = new List<int>();
        var loader = new ScoreSaberFriendsLoader((_, page, _, _) =>
        {
            calls.Add(page);
            return Task.FromResult(Response(page, 37));
        }, () => now);
        var first = await loader.LoadAsync(Query(1), Metadata(), Filter(), false, default);
        Assert.That(calls, Is.EqualTo(new[] { 1 }));
        Assert.That(first.Selection.Rows.Count, Is.EqualTo(10));
        var last = await loader.LoadAsync(Query(4), Metadata(), Filter(), false, default);
        Assert.That(calls, Is.EqualTo(new[] { 1, 3, 4 }));
        Assert.That((last.Selection.Offset, last.Selection.Rows.Count), Is.EqualTo((30, 7)));
        Assert.That((await loader.LoadAsync(Query(1), Metadata(), Filter(), false, default)).FromCache, Is.True);
        now += TimeSpan.FromMinutes(2);
        Assert.That((await loader.LoadAsync(Query(1), Metadata(), Filter(), false, default)).FromCache, Is.False);
        loader.Clear();
        Assert.That((await loader.LoadAsync(Query(1), Metadata(), Filter(), false, default)).FromCache, Is.False);
        Assert.That(calls, Is.EqualTo(new[] { 1, 3, 4, 1, 1 }));
    }

    [Test]
    public async Task MembershipAndOwnerChangesInvalidateCachedPagesAndGateRealm()
    {
        var calls = 0;
        var loader = new ScoreSaberFriendsLoader((_, page, _, _) =>
        {
            calls++;
            return Task.FromResult(Response(page, 0));
        });
        await loader.LoadAsync(Query(1), Metadata(), Filter(), false, default);
        var changed = Filter() + ",99";
        await loader.LoadAsync(Query(1), Metadata(), changed, false, default);
        await loader.LoadAsync(Query(1, "99"), Metadata(), changed, false, default);
        Assert.ThrowsAsync<ProviderException>(() => loader.LoadAsync(Query(1, "99"), Metadata(2), changed, false, default));
        Assert.That(calls, Is.EqualTo(3));
    }

    [Test]
    public async Task CancelledGenerationCannotCacheItsResponse()
    {
        var response = new TaskCompletionSource<string>();
        var calls = 0;
        var loader = new ScoreSaberFriendsLoader((_, page, _, _) =>
            ++calls == 1 ? response.Task : Task.FromResult(Response(page, 0)));
        using var cancelled = new CancellationTokenSource();
        var pending = loader.LoadAsync(Query(1), Metadata(), Filter(), false, cancelled.Token);
        cancelled.Cancel();
        response.SetResult(Response(1, 1));
        Assert.ThrowsAsync<OperationCanceledException>(async () => await pending);
        Assert.That((await loader.LoadAsync(Query(1), Metadata(), Filter(), false, default)).Selection.Total, Is.Zero);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public void LargeHideNaStopsAfterDiscoveryAndMalformedBodiesAreRedacted()
    {
        var pages = new List<int>();
        var loader = new ScoreSaberFriendsLoader((_, page, _, _) =>
        {
            pages.Add(page);
            return Task.FromResult(Response(page, 25));
        });
        Assert.That(Assert.ThrowsAsync<ProviderException>(() =>
            loader.LoadAsync(Query(1), Metadata(), Filter(), true, default))!.Unsupported, Is.True);
        Assert.That(pages, Is.EqualTo(new[] { 1 }));

        var sensitiveBody = "{\"friends\":\"" + Filter() + "\"} ignored";
        var bad = new ScoreSaberFriendsLoader((_, _, _, _) => Task.FromResult(sensitiveBody));
        var error = Assert.ThrowsAsync<ProviderException>(() => bad.LoadAsync(Query(1), Metadata(), Filter(), false, default));
        Assert.That(error!.ToString(), Does.Not.Contain(Owner).And.Not.Contain("ignored"));
    }

    [TestCase(false, false, PersonalStatus.Available, 13)]
    [TestCase(true, false, PersonalStatus.Available, null)]
    [TestCase(false, true, PersonalStatus.NotFound, null)]
    public async Task SessionReusesFriendsPageAndResolvesYouFromFullSnapshot(
        bool hideNa, bool absent, PersonalStatus status, int? position)
    {
        var calls = new List<int>();
        var metadata = new RatingMetadataCache((key, _) => Task.FromResult<RatingMapMetadata?>(
            new RatingMapMetadata(key, MapRanking.Ranked, "ranked", 1, false, default, "42",
                ScoreSaberRealmId: 1, ScoreSaberMaxScore: 200)));
        var session = new LeaderboardSession(new UnexpectedPrimary(), personal: new PersonalScoreLoader(new Local(), new UnexpectedPersonal()),
            metadata: metadata, blocks: new LeaderboardBlockCache())
        {
            FriendsLoader = new ScoreSaberFriendsLoader((_, page, _, _) =>
            {
                calls.Add(page);
                var json = JObject.Parse(Response(page, 13));
                if (page == 2 && !absent)
                    json["scores"]![0]!["leaderboardPlayerInfo"]!["id"] = Owner;
                return Task.FromResult(json.ToString());
            })
        };
        var query = Query(1).WithFriends(Filter(), hideNa);
        await session.ShowAsync(query);
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Ready));
        Assert.That(session.State.Page!.Rows[0].Rank, Is.EqualTo(342));
        Assert.That(session.State.Page!.DisplayRank(0), Is.EqualTo(1));
        Assert.That(session.Personal!.Status, Is.EqualTo(status));
        Assert.That(session.Personal.ScopeRank?.Position, Is.EqualTo(position));
        await session.ShowAsync(query);
        await session.ShowAsync(query.WithPage(2));
        Assert.That(calls, Is.EqualTo(new[] { 1, 2 }));
        Assert.That(session.Personal!.ScopeRank?.Position, Is.EqualTo(position));
        await session.ShowAsync(query, refresh: true);
        Assert.That(calls, Is.EqualTo(new[] { 1, 2, 1, 2 }));
    }

    [Test]
    public void TransportRejectsInvalidFilterWithoutEchoingIt()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        var exception = Assert.Throws<ProviderException>(() =>
            transport.GetScoreSaberFriendsAsync(42, 1, Owner + "&unexpected=1", default));
        Assert.That(exception!.ToString(), Does.Not.Contain(Owner));
    }

    private sealed class UnexpectedPrimary : ILeaderboardProvider
    {
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected global block or primary provider.");
    }

    private sealed class UnexpectedPersonal : IPersonalScoreProvider
    {
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) =>
            throw new InvalidOperationException("A complete Friends snapshot supplies You.");
    }

    private sealed class Local : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken token) =>
            Task.FromResult<PlayerIdentity?>(new PlayerIdentity("Platform", Owner, "steam", Owner));
    }

    private static LeaderboardQuery Query(int page, string owner = Owner) =>
        new(RatingProvider.ScoreSaber, Map, page, LeaderboardScope.Following, playerId: owner);

    private static ScoreSaberMapMetadata Metadata(int realm = 1) => new(Map, "RANKED", 1, realm, 200, 42);

    private static string Filter() => ScoreSaberFriends.BuildFilter(Owner, Enumerable.Range(1, 40).Select(id => id.ToString()))!;

    private static string Response(int page, int total)
    {
        var scores = new JArray();
        for (var index = (page - 1) * 12; index < Math.Min(total, page * 12); index++)
        {
            var score = Score();
            score["modifiers"] = index == 12 ? "NA" : "";
            score["id"] = index + 100;
            score["rank"] = index * 2 + 342;
            score["modifiedScore"] = 180 - index;
            score["leaderboardPlayerInfo"]!["id"] = (index + 1).ToString();
            scores.Add(score);
        }
        return new JObject
        {
            ["metadata"] = new JObject { ["page"] = page, ["itemsPerPage"] = 12, ["total"] = total },
            ["scores"] = scores
        }.ToString();
    }

    private static JObject Score() => new()
    {
        ["id"] = 122, ["rank"] = 342, ["modifiedScore"] = 150, ["baseScore"] = 152,
        ["multiplier"] = 1, ["modifiers"] = "FS, NA", ["leaderboardPlayerInfo"] = new JObject { ["id"] = Owner }
    };

    private static ScoreSaberFriends.LegacyPage Parse(JObject score, long maxScore)
    {
        var metadata = new ScoreSaberMapMetadata(Map, "RANKED", 1, 1, maxScore, 42);
        var response = new JObject
        {
            ["metadata"] = new JObject { ["page"] = 1, ["itemsPerPage"] = 12, ["total"] = 1 },
            ["scores"] = new JArray(score)
        };
        return ScoreSaberFriends.Parse(response.ToString(), 1, new HashSet<string> { Owner }, metadata);
    }
}
