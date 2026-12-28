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
    public void ConvertsVisualPageToNetworkPages(int total, int visualPage, int[] expected)
    {
        Assert.That(ScoreSaberFriends.RequiredPages(visualPage, total, false), Is.EqualTo(expected));
    }

    [Test]
    public void MetadataUsesValidatedPpv3RealmAndRootMaxScore()
    {
        var json = new JObject
        {
            ["id"] = 42,
            ["map"] = new JObject { ["hash"] = Map.Hash },
            ["difficulty"] = new JObject { ["difficulty"] = 7, ["gameMode"] = "SoloStandard" },
            ["realm"] = new JObject { ["realmId"] = 2, ["leaderboardStatus"] = "RANKED" },
            ["legacyMaxScore"] = 100,
            ["maxScore"] = 200
        };
        var parsed = ScoreSaberRankingStatus.ParseMetadata(Map, json.ToString());
        Assert.That((parsed.RealmId, parsed.MaxScore, parsed.LeaderboardId), Is.EqualTo((2, 200L, 42L)));
        json["maxScore"] = -1;
        Assert.That(ScoreSaberRankingStatus.ParseMetadata(Map, json.ToString()).MaxScore, Is.Null);
    }

    [Test]
    public void Ppv3AccuracyAndRankUseThePublishedFields()
    {
        var row = Parse(Score(), 200).Rows.Single();
        Assert.That(row.Accuracy, Is.EqualTo(.75));
        Assert.That(row.Rank, Is.EqualTo(342));
        Assert.That(row.Player.ProfileId, Is.EqualTo(Owner));
        Assert.That(row.Modifiers, Is.EqualTo("FS,NA"));
        Assert.That(row.Profile?.AvatarRevision, Is.Null);
        Assert.That(row.PlayDetails.Pauses, Is.Null);
    }

    [TestCase(null, 150, 200)]
    [TestCase(-1d, 150, 200)]
    [TestCase(1d, -150, 200)]
    [TestCase(1d, 150, 0)]
    [TestCase(1.5d, 150, 200)]
    public void InvalidAccuracyRejectsThePage(double? accuracy, int score, long maximum)
    {
        var input = Score();
        input["accuracy"] = accuracy;
        input["modifiedScore"] = score;
        Assert.Throws<JsonException>(() => Parse(input, maximum));
    }

    [Test]
    public void HideNaFiltersWholeSnapshotAndKeepsServerOrder()
    {
        var first = Parse(Score(), 200).Rows.Single();
        var next = new ScoreRow(new PlayerIdentity("ScoreSaber", "2"), "123", "Other", 1100, 150, .75, null, null, "NAX");
        var page = new ScoreSaberFriends.NetworkPage(1, 2, new[] { first, next });
        var selection = ScoreSaberFriends.Select(1, 2, true, new[] { page });
        Assert.That((selection.Total, selection.Offset, selection.Rows.Single()), Is.EqualTo((1, 0, next)));
        Assert.That(ScoreSaberFriends.Select(1, 2, false, new[] { page }).Rows, Is.EqualTo(new[] { first, next }));
        Assert.Throws<ProviderException>(() => ScoreSaberFriends.RequiredPages(1, 25, true));
        Assert.Throws<JsonException>(() => ScoreSaberFriends.Select(1, 2, false, new[] { page with { Total = 3 } }));
        Assert.Throws<JsonException>(() => ScoreSaberFriends.Select(1, 2, false, new[] { page with { Rows = new[] { first, first } } }));
    }

    [Test]
    public async Task FriendsVisualPageSpanningTwoNetworkPagesRecordsExactIndices()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var journal = new DiagnosticJournal(dir, "0.26.2", "1.40.8") { Mode = BoardRunMode.Normal };
            var loader = Loader((_, page, _, _) => Task.FromResult(Response(page, 37)), journal: journal);
            var query = Query(2);
            var loaded = await loader.LoadAsync(query, Metadata(), Filter(), false, default);
            var page = new LeaderboardPage(query, loaded.Selection.Rows.ToArray(), loaded.Selection.Total, loaded.RetrievedAt);
            loader.RecordVisual(page, handoff: false);
            loader.RecordVisual(page, handoff: true);
            loader.Clear();
            await journal.FinishAsync();
            var events = Directory.GetFiles(dir).SelectMany(File.ReadLines).Select(JObject.Parse)
                .Where(row => row.Value<string>("kind") == "block").ToArray();
            Assert.That(events.Count(row => row.Value<string>("detail") == "created"), Is.EqualTo(2));
            Assert.That(events.Where(row => row.Value<string>("detail") == "display").Select(row => row.Value<int>("value")), Is.EquivalentTo(new[] { 2, 8 }));
            Assert.That(events.Where(row => row.Value<string>("detail") == "ended").Select(row => row["data"]!.Value<int>("uniqueRecords")), Is.EquivalentTo(new[] { 2, 8 }));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public async Task LargeSelectionUsesOnlyNeededPagesAndReusesUntilExpired()
    {
        var now = DateTimeOffset.UtcNow;
        var calls = new List<int>();
        var loader = Loader((_, page, _, _) =>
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
        var loader = Loader((_, page, _, _) =>
        {
            calls++;
            return Task.FromResult(Response(page, 0));
        });
        await loader.LoadAsync(Query(1), Metadata(), Filter(), false, default);
        var changed = Filter() + ",99";
        await loader.LoadAsync(Query(1), Metadata(), changed, false, default);
        await loader.LoadAsync(Query(1, "99"), Metadata(), changed, false, default);
        Assert.ThrowsAsync<ProviderException>(() => loader.LoadAsync(Query(1, "99"), Metadata(1), changed, false, default));
        Assert.That(calls, Is.EqualTo(3));
    }

    [Test]
    public async Task CancelledGenerationCannotCacheItsResponse()
    {
        var response = new TaskCompletionSource<string>();
        var calls = 0;
        var loader = Loader((_, page, _, _) =>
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
        var loader = Loader((_, page, _, _) =>
        {
            pages.Add(page);
            return Task.FromResult(Response(page, 25));
        });
        Assert.That(Assert.ThrowsAsync<ProviderException>(() =>
            loader.LoadAsync(Query(1), Metadata(), Filter(), true, default))!.Unsupported, Is.True);
        Assert.That(pages, Is.EqualTo(new[] { 1 }));

        var sensitiveBody = "{\"friends\":\"" + Filter() + "\"} ignored";
        var bad = Loader((_, _, _, _) => Task.FromResult(sensitiveBody));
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
                ScoreSaberRealmId: 2, ScoreSaberMaxScore: 200)));
        var session = new LeaderboardSession(new UnexpectedPrimary(), personal: new PersonalScoreLoader(new Local(), new UnexpectedPersonal()),
            metadata: metadata, blocks: new LeaderboardBlockCache())
        {
            FriendsLoader = Loader((_, page, _, _) =>
            {
                calls.Add(page);
                var json = JObject.Parse(Response(page, 13));
                if (page == 2 && !absent)
                    json["data"]![0]!["player"]!["id"] = Owner;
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
        Assert.That(session.AroundYouTarget(query)?.Page, Is.EqualTo(position.HasValue ? (int?)2 : null));
        await session.ShowAsync(query);
        await session.ShowAsync(query.WithPage(2));
        Assert.That(calls, Is.EqualTo(new[] { 1, 2 }));
        Assert.That(session.Personal!.ScopeRank?.Position, Is.EqualTo(position));
        Assert.That(session.AroundYouTarget(query.WithPage(2)), Is.Null);
        await session.ShowAsync(query, refresh: true);
        Assert.That(calls, Is.EqualTo(new[] { 1, 2, 1, 2 }));
    }

    [Test]
    public void LoaderRejectsInvalidFilterWithoutEchoingIt()
    {
        var loader = Loader((_, _, _, _) => throw new AssertionException("Unexpected HTTP request"));
        var exception = Assert.ThrowsAsync<ProviderException>(() =>
            loader.LoadAsync(Query(1), Metadata(), Owner + "&unexpected=1", false, default));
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

    [Test]
    public async Task HideNaAcrossPageBoundaryPreservesNfAndRecalculatesRank()
    {
        var tokens = new[] { "", " NA ", "NF", "SS", "FS", "NF, NA", "NF, SS", "NF,NO,NB,NA" };
        var session = FriendsSession(page =>
        {
            var data = JObject.Parse(Response(page, 24));
            var rows = (JArray)data["data"]!;
            for (var i = 0; i < rows.Count; i++)
                rows[i]["mods"] = new JArray(tokens[((page - 1) * 12 + i) % tokens.Length]
                    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            return data.ToString();
        });
        var query = Query(1).WithFriends(Filter(), true);
        await session.ShowAsync(query);
        Assert.That(session.State.Page!.Total, Is.EqualTo(15));
        Assert.That(session.State.Page.Rows.Any(row => row.Modifiers == "NF"), Is.True);
        Assert.That(session.State.Page.Rows.All(row => !row.Modifiers!.Split(',').Contains("NA")), Is.True);
        await session.ShowAsync(query.WithPage(2));
        Assert.That(session.State.Page!.Rows.Count, Is.EqualTo(5));
        Assert.That(session.State.Page.DisplayRank(4), Is.EqualTo(15));
    }

    [TestCase(false, LoadStatus.Empty)]
    [TestCase(true, LoadStatus.Error)]
    public async Task HideNaDistinguishesAllExcludedFromUnknownModifiers(bool unknown, LoadStatus expected)
    {
        var session = FriendsSession(page =>
        {
            var data = JObject.Parse(ResponseWithOwner(page, 1, 1));
            var row = (JObject)data["data"]![0]!;
            if (unknown) row.Remove("mods");
            else row["mods"] = new JArray("NA");
            return data.ToString();
        });
        await session.ShowAsync(Query(1).WithFriends(Filter(), true));
        Assert.That(session.State.Status, Is.EqualTo(expected));
        if (!unknown)
        {
            Assert.That(session.Personal!.Status, Is.EqualTo(PersonalStatus.Available));
            Assert.That(session.Personal.ScopeRank, Is.Null);
        }
    }

    [Test]
    public async Task RefreshGenerationRejectsLateReplyEvenWithoutTransportCancellation()
    {
        var response = new TaskCompletionSource<string>();
        var calls = 0;
        var loader = Loader((_, page, _, _) =>
            ++calls == 1 ? response.Task : Task.FromResult(Response(page, 0)));
        var pending = loader.LoadAsync(Query(1), Metadata(), Filter(), false, default);
        loader.Clear();
        await loader.LoadAsync(Query(1), Metadata(), Filter(), false, default);
        response.SetResult(ResponseWithOwner(1, 1, 1));
        Assert.ThrowsAsync<OperationCanceledException>(async () => await pending);
        Assert.That((await loader.LoadAsync(Query(1), Metadata(), Filter(), false, default)).Selection.Total, Is.Zero);
        Assert.That(calls, Is.EqualTo(2));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(10)]
    [TestCase(11)]
    [TestCase(12)]
    [TestCase(13)]
    [TestCase(20)]
    [TestCase(24)]
    [TestCase(25)]
    [TestCase(36)]
    [TestCase(39)]
    public async Task ProductionPagesDisplayContinuousFriendsRanks(int total)
    {
        var requests = new List<int>();
        var session = FriendsSession(page =>
        {
            requests.Add(page);
            return Response(page, total);
        });
        var query = Query(1).WithFriends(Filter(), false);
        var count = Math.Max(1, (total + 9) / 10);
        for (var number = 1; number <= count; number++)
        {
            await session.ShowAsync(query.WithPage(number));
            var page = session.State.Page!;
            var offset = (number - 1) * 10;
            Assert.That(page.Total, Is.EqualTo(total));
            Assert.That(Enumerable.Range(0, page.Rows.Count).Select(page.DisplayRank),
                Is.EqualTo(Enumerable.Range(offset + 1, Math.Min(10, total - offset))));
            Assert.That(page.Rows.All(row => row.Rank > total), Is.True);
        }
        for (var number = count; number >= 1; number--)
            await session.ShowAsync(query.WithPage(number));
        Assert.That(requests, Is.EqualTo(Enumerable.Range(1, Math.Max(1, (total + 11) / 12))));
    }

    [TestCase(30, 30, 13, 15)]
    [TestCase(25, 26, 13, 22)]
    [TestCase(30, 24, 13, 3)]
    [TestCase(24, 25, 3, 13)]
    [TestCase(25, 24, 3, 13)]
    public async Task RefreshUsesOnlyCurrentSnapshotForYou(int initialTotal, int nextTotal, int initial, int next)
    {
        var total = initialTotal;
        var owner = initial;
        var session = FriendsSession(page => ResponseWithOwner(page, total, owner));
        var query = Query(1).WithFriends(Filter(), false);
        await session.ShowAsync(query.WithPage((initial - 1) / 10 + 1));
        Assert.That(session.Personal!.ScopeRank?.Position, Is.EqualTo(initial));
        total = nextTotal;
        owner = next;
        await session.ShowAsync(query, refresh: true);
        if (nextTotal > 24 && next > 12)
        {
            Assert.That(session.Personal!.ScopeRank, Is.Null);
            await session.ShowAsync(query.WithPage((next - 1) / 10 + 1));
        }
        Assert.That(session.Personal!.ScopeRank?.Position, Is.EqualTo(next));
    }

    [Test]
    public async Task InconsistentPageInvalidatesPositionWhileKeepingKnownScore()
    {
        var total = 25;
        var position = 13;
        var session = FriendsSession(page => ResponseWithOwner(page, total, position));
        var query = Query(1).WithFriends(Filter(), false);
        await session.ShowAsync(query.WithPage(2));
        Assert.That(session.Personal!.ScopeRank?.Position, Is.EqualTo(13));
        total = 26;
        position = 15;
        await session.ShowAsync(query.WithPage(3));
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Error));
        await session.ShowAsync(query);
        Assert.That(session.Personal!.ScopeRank, Is.Null);
        Assert.That(session.Personal.Score, Is.Not.Null);
        await session.ShowAsync(query.WithPage(2));
        Assert.That(session.Personal!.ScopeRank?.Position, Is.EqualTo(15));
    }

    [Test]
    public async Task RefreshClampsRestoredPageAfterTotalShrinks()
    {
        var total = 37;
        var position = 31;
        var session = FriendsSession(page => ResponseWithOwner(page, total, position));
        var query = Query(4).WithFriends(Filter(), false);
        await session.ShowAsync(query);
        Assert.That(session.State.Page!.Friends!.PageNumber, Is.EqualTo(4));
        total = 13;
        position = 12;
        await session.ShowAsync(query, refresh: true);
        Assert.That(session.State.Page!.Friends!.PageNumber, Is.EqualTo(2));
        Assert.That(session.State.Page.DisplayRank(0), Is.EqualTo(11));
        Assert.That(session.Personal!.ScopeRank?.Position, Is.EqualTo(12));
    }

    private static string ResponseWithOwner(int page, int total, int position)
    {
        var result = JObject.Parse(Response(page, total));
        var offset = position - (page - 1) * 12 - 1;
        var rows = (JArray)result["data"]!;
        if (offset >= 0 && offset < rows.Count)
            rows[offset]["player"]!["id"] = Owner;
        return result.ToString();
    }

    private static LeaderboardSession FriendsSession(Func<int, string> response)
    {
        var metadata = new RatingMetadataCache((key, _) => Task.FromResult<RatingMapMetadata?>(
            new RatingMapMetadata(key, MapRanking.Ranked, "ranked", 1, false, default, "42",
                ScoreSaberRealmId: 2, ScoreSaberMaxScore: 200)));
        return new LeaderboardSession(new UnexpectedPrimary(),
            personal: new PersonalScoreLoader(new Local(), new FriendsPersonal()),
            metadata: metadata, blocks: new LeaderboardBlockCache())
        { FriendsLoader = Loader((_, page, _, _) => Task.FromResult(response(page))) };
    }

    private sealed class FriendsPersonal : IPersonalScoreProvider
    {
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) =>
            Task.FromResult<SecondaryScore?>(new SecondaryScore(query, new PlayerIdentity("ScoreSaber", Owner),
                "900", 150, .75, null, null, null, rank: 1000));
    }

    private static ScoreSaberFriendsLoader Loader(Func<long, int, string, CancellationToken, Task<string>> get,
        Func<DateTimeOffset>? now = null, DiagnosticJournal? journal = null) =>
        new(async (_, page, members, map, token) =>
        {
            var json = await get(map.LeaderboardId!.Value, page, string.Join(",", members), token);
            return ScoreSaberFriends.Parse(ScoreJson.Read(json), page, members, map);
        }, _ => 1, now, journal);

    private static ScoreSaberMapMetadata Metadata(int realm = 2) => new(Map, "RANKED", 1, realm, 200, 42);

    private static string Filter() => ScoreSaberFriends.BuildFilter(Owner, Enumerable.Range(1, 40).Select(id => id.ToString()))!;

    private static string Response(int page, int total)
    {
        var scores = new JArray();
        for (var index = (page - 1) * 12; index < Math.Min(total, page * 12); index++)
        {
            var score = Score();
            score["mods"] = index == 12 ? new JArray("NA") : new JArray();
            score["id"] = index + 100;
            score["rank"] = index * 2 + 342;
            score["modifiedScore"] = 180 - index;
            score["player"]!["id"] = (index + 1).ToString();
            scores.Add(score);
        }
        return new JObject
        {
            ["metadata"] = new JObject { ["page"] = page, ["itemsPerPage"] = 12, ["totalItems"] = total, ["totalPages"] = (total + 11) / 12 },
            ["data"] = scores
        }.ToString();
    }

    private static JObject Score() => new()
    {
        ["id"] = 122, ["rank"] = 342, ["modifiedScore"] = 150, ["unmodifiedScore"] = 152,
        ["accuracy"] = .75, ["mods"] = new JArray("FS", "NA"), ["player"] = new JObject { ["id"] = Owner }
    };

    private static ScoreSaberFriends.NetworkPage Parse(JObject score, long maxScore)
    {
        var metadata = new ScoreSaberMapMetadata(Map, "RANKED", 1, 2, maxScore, 42);
        var response = new JObject
        {
            ["metadata"] = new JObject { ["page"] = 1, ["itemsPerPage"] = 12, ["totalItems"] = 1, ["totalPages"] = 1 },
            ["data"] = new JArray(score)
        };
        return ScoreSaberFriends.Parse(response, 1, new HashSet<string> { Owner }, metadata);
    }
}
