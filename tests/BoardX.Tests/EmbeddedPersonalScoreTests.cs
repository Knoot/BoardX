using System.Net;
using BoardX.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class EmbeddedPersonalScoreTests
{
    private const string Owner = "76561198000001001";
    private const string Other = "76561198000001002";
    private const string ScoreId = "501";
    private const string SessionId = "00000001-0000-0000-0000-000000000001";
    private const string SessionKey = "synthetic-session";
    private static readonly MapContext Map = new(new string('a', 40), "Hard", "Standard");
    private static readonly CancellationToken Token = CancellationToken.None;

    [TestCase(LeaderboardScope.Global, 158)]
    [TestCase(LeaderboardScope.Country, null)]
    public void VerifiedScoreSaberUsesOneGetAndReusesVisualSlices(LeaderboardScope scope, int? position) => OnMenu(async () =>
    {
        using var app = new Harness();
        await app.StartVerified();
        var session = app.Session();
        await session.ShowAsync(app.Query(scope: scope));
        Assert.That(session.State.Page!.Total, Is.EqualTo(220));
        Assert.That(session.State.Page.Rows.Select(row => row.Player.ProfileId), Is.EqualTo(new[] { Other }));
        Assert.That(session.Personal!.ScopeRank?.Position, Is.EqualTo(position));
        Assert.That(session.Personal.Score!.Rank, Is.EqualTo(158));
        Assert.That(session.Personal.Score.ScoreId, Is.EqualTo(ScoreId));
        Assert.That(session.Personal.Score.HasScoreSaberReplay, Is.True);
        Assert.That(session.Personal.Score.MatchFields.BaseScore, Is.EqualTo(880));
        Assert.That(session.Personal.Score.PlayDetails.Device!.Headset, Is.EqualTo("Synthetic HMD"));
        Assert.That(session.Personal.Score.Points, Is.EqualTo(42.5));
        Assert.That(app.Loader.CacheCount, Is.Zero);
        var request = app.Expect("combined").Single();
        var country = scope == LeaderboardScope.Country ? "&scope=US" : "";
        Assert.That(request.Query, Is.EqualTo("?page=1&limit=100&sort=score&sortDirection=desc" + country + "&realmId=1&includePlayerScore=true"));
        await session.ShowAsync(app.Query(2, scope));
        Assert.That(session.Personal!.Score?.ScoreId, Is.EqualTo(ScoreId));
        Assert.That(session.Personal.Page.PageNumber, Is.EqualTo(2));
        app.Expect();
        await session.ShowAsync(app.Query(2, scope), refresh: true);
        app.Expect("combined");
    });

    [Test]
    public void FreshExchangeBootstrapsFromOnlyTheNaturalPersonalRequest() => OnMenu(async () =>
    {
        using var app = new Harness();
        await app.Start();
        var first = await app.LoadYou(app.Query());
        Assert.That(first.EmbeddedPersonal, Is.Null);
        Assert.That(first.Score?.ScoreId, Is.EqualTo(ScoreId));
        app.Expect("combined", "personal");
        Assert.That(app.Verified, Is.True);
        app.Blocks.Clear();
        app.Loader.ClearCache();
        var second = await app.LoadYou(app.Query(11));
        Assert.That(second.EmbeddedPersonal, Is.Not.Null);
        app.Expect("combined");
    });

    [TestCase(false)]
    [TestCase(true)]
    public void FreshExchangeUsesAlreadyAvailableIndependentPublicEvidence(bool ordinaryBlock) => OnMenu(async () =>
    {
        using var app = new Harness { InPublicRows = ordinaryBlock };
        await app.LoadYou(app.Query());
        if (ordinaryBlock) app.Expect("public");
        else app.Expect("public", "personal");
        await app.Start();
        var result = await app.LoadYou(app.Query(11));
        Assert.That(result.Score?.ScoreId, Is.EqualTo(ScoreId));
        Assert.That(app.Verified, Is.True);
        app.Expect("combined");
    });

    [Test]
    public void ScoresFromTheCombinedEnvelopeNeverVerifyEachOther() => OnMenu(async () =>
    {
        using var app = new Harness { InCombinedRows = true };
        await app.Start();
        var result = await app.LoadYou(app.Query());
        Assert.That(result.FromPage, Is.True);
        Assert.That(result.EmbeddedPersonal, Is.Null);
        Assert.That(app.Verified, Is.False);
        app.Expect("combined");
        Assert.That(await app.Auth.ReadViewerAsync(app.Menu, app.ViewerQuery, null, true, Token), Is.Null);
        app.Expect();
    });

    [TestCase("absent")]
    [TestCase("malformed")]
    [TestCase("incomplete")]
    [TestCase("wrongCountry")]
    [TestCase("wrongOwner")]
    [TestCase("changedScore")]
    public void RejectedScoreSaberCandidateKeepsOrdinaryDataAndUsesAtMostOnePersonal(string failure) => OnMenu(async () =>
    {
        using var app = new Harness { Candidate = failure };
        await app.Start();
        var result = await app.LoadYou(app.Query(scope: LeaderboardScope.Country));
        Assert.That(result.Page.Total, Is.EqualTo(220));
        Assert.That(result.Score?.ScoreId, Is.EqualTo(ScoreId));
        Assert.That(result.EmbeddedPersonal, Is.Null);
        Assert.That(app.Verified, Is.False);
        app.Expect("combined", "personal");
        app.Loader.ClearCache();
        await app.LoadYou(app.Query(11, LeaderboardScope.Country));
        if (failure == "wrongOwner") app.Expect("public", "personal");
        else app.Expect("combined", "personal");
    });

    [Test]
    public void ConflictingCachedReferenceWinsEvenForAnAlreadyVerifiedSession() => OnMenu(async () =>
    {
        using var app = new Harness();
        await app.StartVerified();
        app.Candidate = "absent";
        await app.LoadYou(app.Query());
        app.Expect("combined", "personal");
        app.Candidate = "changedScore";
        var result = await app.LoadYou(app.Query(11));
        Assert.That(result.FromCache, Is.True);
        Assert.That(result.Score?.ScoreId, Is.EqualTo(ScoreId));
        Assert.That(result.Page.EmbeddedPersonal!.ScoreSaber!.CanUse, Is.False);
        app.Expect("combined");
        app.Loader.ClearCache();
        result = await app.LoadYou(app.Query(11));
        Assert.That(result.Score?.ScoreId, Is.EqualTo(ScoreId));
        app.Expect("personal");
    });

    [TestCase(401)]
    [TestCase(403)]
    [TestCase(302)]
    [TestCase(500)]
    [TestCase(200)]
    public void FailedCombinedOrdinaryHasOnePublicFallback(int status) => OnMenu(async () =>
    {
        using var app = new Harness { CombinedStatus = status, BadOrdinary = status == 200 };
        await app.Start();
        var result = await app.LoadYou(app.Query());
        Assert.That(result.Page.Total, Is.EqualTo(220));
        Assert.That(result.Page.AuthenticatedScores, Is.False);
        app.Expect("combined", "public", "personal");
        if (status is 401 or 403)
        {
            app.Loader.ClearCache();
            await app.LoadYou(app.Query(11));
            app.Expect("public", "personal");
        }
    });

    [Test]
    public void CombinedRateLimitBlocksOtherScoreSaberRequests() => OnMenu(async () =>
    {
        using var app = new Harness { CombinedStatus = 429 };
        await app.Start();
        var query = app.Query();
        await Assert.ThatAsync(async () => await app.LoadYou(query),
            Throws.TypeOf<ProviderException>().With.Property(nameof(ProviderException.StatusCode)).EqualTo(429)
                .And.With.Property(nameof(ProviderException.RetryAfter)).EqualTo(TimeSpan.FromSeconds(120)));
        app.Expect("combined");
        await Assert.ThatAsync(async () => await app.Transport.GetAsync(RatingProvider.ScoreSaber,
            "https://scoresaber.com/unused", Token), Throws.TypeOf<ProviderException>());
        app.Expect();
    });

    [TestCase(null)]
    [TestCase(2)]
    public void UnknownOrOtherRealmUsesPublicWithoutMetadataLookup(int? realm) => OnMenu(async () =>
    {
        using var app = new Harness { Realm = realm };
        await app.Start();
        await app.LoadYou(app.Query());
        app.Expect("public", "personal");
        Assert.That(ScoreSaberReadQuery.ForCombined(app.Query(scope: LeaderboardScope.Following), 1), Is.Null);
        Assert.That(ScoreSaberReadQuery.ForCombined(app.Query(scope: LeaderboardScope.Country, country: "country"), 1), Is.Null);
    });

    [Test]
    public void StartupCompletingDuringPublicLoadDoesNotUpgradeIt() => OnMenu(async () =>
    {
        using var app = new Harness { HoldPublic = new() };
        var pending = app.LoadYou(app.Query());
        await app.RequestEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        app.Expect("public");
        await app.Start();
        app.HoldPublic!.SetResult(true);
        Assert.That((await pending).Score?.ScoreId, Is.EqualTo(ScoreId));
        app.Expect("personal");
        Assert.That(app.Verified, Is.False);
        await app.LoadYou(app.Query(11));
        app.Expect("combined");
        Assert.That(app.Verified, Is.True);
    });

    [Test]
    public void GlobalOwnerDiscoveryKeepsTheInFlightPublicBlock() => OnMenu(async () =>
    {
        using var app = new Harness(RatingProvider.BeatLeader) { Identity = null, HoldPublic = new() };
        var session = app.Session();
        var pending = session.ShowAsync(app.Query());
        await app.RequestEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        app.Identity = Owner;
        session.NotifyIdentityChanged();
        app.HoldPublic!.SetResult(true);
        await pending;
        await session.DrainAsync();
        Assert.That(session.Personal?.Score?.ScoreId, Is.EqualTo(ScoreId));
        var requests = app.Expect("public", "personal");
        Assert.That(requests[0].Query, Does.StartWith("?player=&"));
    });

    [Test]
    public void ActiveRealmChangeDuringCombinedLoadFallsBackToPublic() => OnMenu(async () =>
    {
        using var app = new Harness { HoldCombined = new() };
        await app.Start();
        var pending = app.LoadYou(app.Query());
        await app.RequestEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        app.Realm = 2;
        app.HoldCombined!.SetResult(true);
        var result = await pending;
        Assert.That(result.Page.ScoreSaberRealm, Is.EqualTo(2));
        Assert.That(result.Page.AuthenticatedScores, Is.False);
        Assert.That(result.Page.EmbeddedPersonal, Is.Null);
        Assert.That(app.Verified, Is.False);
        app.Expect("combined", "public", "personal");
    });

    [Test]
    public void RealmAdmissionUsesOnlyAlreadyLoadedFreshMetadata() => OnMenu(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var key = RatingMapKey.For(RatingProvider.ScoreSaber, Map);
        var loads = 0;
        var cache = new RatingMetadataCache((query, _) =>
        {
            loads++;
            return Task.FromResult<RatingMapMetadata?>(new(query, MapRanking.Ranked, "ranked", 4, false, now, ScoreSaberRealmId: 1));
        }, now: () => now);
        Assert.That(cache.GetRecentScoreSaberRealm(Map), Is.Null);
        Assert.That(loads, Is.Zero);
        await cache.ResolveAsync(key, false, _ => { }, Token);
        Assert.That(cache.GetRecentScoreSaberRealm(Map), Is.EqualTo(1));
        Assert.That(cache.GetRecentScoreSaberRealm(new MapContext(Map.Hash, "Easy", Map.Mode)), Is.Null);
        now += TimeSpan.FromMinutes(2);
        Assert.That(cache.GetRecentScoreSaberRealm(Map), Is.Null);
        Assert.That(loads, Is.EqualTo(1));
    });

    [Test]
    public void CancelledCombinedRequestCannotTriggerFallbackOrPublish() => OnMenu(async () =>
    {
        using var app = new Harness { HoldCombined = new() };
        await app.Start();
        using var stop = new CancellationTokenSource();
        var pending = app.LoadYou(app.Query(), stop.Token);
        await app.RequestEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        stop.Cancel();
        await Assert.ThatAsync(async () => await pending, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(app.Blocks.Count, Is.Zero);
        Assert.That(app.Verified, Is.False);
        app.Expect("combined");
    });

    [Test]
    public void MenuClosingInvalidatesCachedCandidateAndSameOwnerReusesVerifiedSession() => OnMenu(async () =>
    {
        using var app = new Harness();
        await app.StartVerified();
        var page = await app.Blocks.LoadVisualAsync(app.Query(), app.Primary, Token);
        var result = await app.Loader.LoadAsync(page, false, Token);
        Assert.That(result.EmbeddedPersonal, Is.Not.Null);
        app.Expect("combined");
        app.Auth.CloseMenu(app.Menu);
        Assert.That(app.Loader.CanReuse(page, result), Is.False);
        await app.Start();
        Assert.That(app.Proofs, Is.EqualTo(1));
        Assert.That(app.Loader.CanReuse(page, result), Is.False);
        app.Expect();
        result = await app.LoadYou(app.Query(11));
        Assert.That(result.EmbeddedPersonal, Is.Not.Null);
        app.Expect("combined");
        app.Identity = Other;
        Assert.That(app.Loader.CanReuse(result.Page, result), Is.False);
    });

    [TestCase(LeaderboardScope.Global, 158)]
    [TestCase(LeaderboardScope.Country, null)]
    [TestCase(LeaderboardScope.Following, null)]
    public void CompleteBeatLeaderSelectionSuppliesYouWithOneRequest(LeaderboardScope scope, int? rank) => OnMenu(async () =>
    {
        using var app = new Harness(RatingProvider.BeatLeader);
        var result = await app.LoadYou(app.Query(scope: scope));
        Assert.That(result.EmbeddedPersonal, Is.Not.Null);
        Assert.That(result.Score!.Profile!.Level, Is.EqualTo(30));
        Assert.That(result.Score.Profile.Experience, Is.EqualTo(390));
        Assert.That(result.Score.BeatLeaderReplayUri?.AbsoluteUri, Is.EqualTo("https://example.org/replays/synthetic.bsor"));
        Assert.That(result.Score.PlayDetails.Device?.ControllerId, Is.EqualTo(64));
        Assert.That(result.Score.Points, Is.EqualTo(53.5));
        Assert.That(result.ScopeRank?.Position, Is.EqualTo(rank));
        Assert.That(result.Score.Rank, Is.EqualTo(rank));
        var request = app.Expect("public").Single();
        Assert.That(request.Query, Does.StartWith("?player=" + Owner + "&page=1&count=100"));
        Assert.That(request.Path, Does.Contain(scope == LeaderboardScope.Following ? "/friends/" : "/" + scope.ToString().ToLowerInvariant() + "/"));
    });

    [TestCase("absent")]
    [TestCase("malformed")]
    [TestCase("incomplete")]
    [TestCase("wrongOwner")]
    [TestCase("wrongMap")]
    [TestCase("unknownPp")]
    public void BeatLeaderInsufficientSelectionLeavesPublicBlockAndFallsBack(string failure) => OnMenu(async () =>
    {
        using var app = new Harness(RatingProvider.BeatLeader) { Candidate = failure };
        var result = await app.LoadYou(app.Query());
        Assert.That(result.Score?.ScoreId, Is.EqualTo(ScoreId));
        Assert.That(result.EmbeddedPersonal, Is.Null);
        Assert.That(result.Page.Total, Is.EqualTo(220));
        app.Expect("public", "personal");
    });

    [TestCase(null, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void BeatLeaderGlobalKeepsPublicBotFilterWithoutIdentityRequests(bool? showBots, bool includesPlayer) => OnMenu(async () =>
    {
        using var app = new Harness(RatingProvider.BeatLeader) { ShowBots = showBots };
        var result = await app.LoadYou(app.Query());
        Assert.That(result.EmbeddedPersonal != null, Is.EqualTo(includesPlayer));
        var requests = includesPlayer ? app.Expect("public") : app.Expect("public", "personal");
        Assert.That(requests[0].Query, Does.StartWith("?player=" + (includesPlayer ? Owner : "") + "&"));
        app.Identity = null;
        app.Blocks.Clear();
        app.Loader.ClearCache();
        result = await app.LoadYou(app.Query());
        Assert.That(result.Status, Is.EqualTo(PersonalStatus.NoIdentity));
        Assert.That(app.Expect("public").Single().Query, Does.StartWith("?player=&"));
    });

    [TestCase(RatingProvider.ScoreSaber)]
    [TestCase(RatingProvider.BeatLeader)]
    public void MissingEmbeddedResultIsNotNoScoreAndInBlockYouHasPriority(RatingProvider provider) => OnMenu(async () =>
    {
        using var app = new Harness(provider) { Candidate = "absent", NoPersonal = true };
        if (provider == RatingProvider.ScoreSaber) await app.StartVerified();
        var blockKind = provider == RatingProvider.ScoreSaber ? "combined" : "public";
        Assert.That((await app.LoadYou(app.Query())).Status, Is.EqualTo(PersonalStatus.NotFound));
        app.Expect(blockKind, "personal");
        app.InCombinedRows = app.InPublicRows = true;
        var result = await app.LoadYou(app.Query(11));
        Assert.That(result.Status, Is.EqualTo(PersonalStatus.Available));
        Assert.That(result.FromPage, Is.True);
        Assert.That(result.EmbeddedPersonal, Is.Null);
        app.Expect(blockKind);
    });

    private static void OnMenu(Func<Task> run) => CoreTests.OwnerThread.Run(run);

    private sealed record Request(string Kind, string Path, string Query);

    private sealed class Harness : ILocalPlayerSource, IDisposable
    {
        private readonly RatingProvider _provider;
        private readonly HttpClient _client;
        private readonly GameProofCoordinator _proofs = new();
        private readonly List<Request> _requests = new();
        private readonly List<string> _authEvents = new();
        internal readonly LeaderboardHttpTransport Transport;
        internal readonly ScoreSaberAuthentication Auth;
        internal readonly LeaderboardBlockCache Blocks = new();
        internal readonly PrimaryLeaderboardProvider Primary;
        internal readonly PersonalScoreLoader Loader;
        internal ScoreSaberAuthentication.Menu Menu { get; private set; } = null!;
        internal string? Identity = Owner;
        internal string? Candidate;
        internal int? Realm = 1;
        internal bool? ShowBots = false;
        internal int CombinedStatus = 200;
        internal int Proofs;
        internal bool BadOrdinary, InPublicRows, InCombinedRows, NoPersonal;
        internal TaskCompletionSource<bool>? HoldCombined, HoldPublic;
        internal readonly TaskCompletionSource<bool> RequestEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Verified => _authEvents.Any(log => log.Contains("identityVerified"));
        internal readonly ScoreSaberReadQuery ViewerQuery = new(Map, 1, 1, 10, LeaderboardScope.Global);

        internal Harness(RatingProvider provider = RatingProvider.ScoreSaber)
        {
            _provider = provider;
            Auth = new(_proofs, _authEvents.Add, cooldown => new(cooldown, new Handler(Reply)));
            _client = new(new Handler(Reply));
            Transport = new(_client) { ScoreSaberCooldown = Auth.Cooldown };
            Primary = new(new BeatLeaderProvider(Transport) { CurrentOwner = () => Identity, BotsHidden = _ => ShowBots == false },
                new ScoreSaberProvider(Transport, loadMetadata: false)
                {
                    ActiveRealm = _ => Realm,
                    CombinedScores = (query, token) => Menu == null ? Task.FromResult<LeaderboardPage?>(null)
                        : Auth.ReadCombinedAsync(Menu, query, Transport, () => Realm, token)
                });
            Loader = new(this, new PersonalScoreProvider(new RestSecondaryProvider(Transport, checkScoreSaberMetadata: false)), blocks: Blocks)
                { ActiveScoreSaberRealm = _ => Realm, CurrentOwner = () => Identity };
        }

        internal LeaderboardQuery Query(int page = 1, LeaderboardScope scope = LeaderboardScope.Global, string country = "US") =>
            new(_provider, Map, page, scope, country, Identity);

        public Task<PlayerIdentity?> GetAsync(CancellationToken token) =>
            Task.FromResult(Identity is { } id ? new PlayerIdentity("Platform", id, "steam", id) : null);

        internal LeaderboardSession Session() => new(Primary, personal: Loader, blocks: Blocks);

        internal async Task<PersonalScoreSnapshot> LoadYou(LeaderboardQuery query, CancellationToken token = default) =>
            await Loader.LoadAsync(await Blocks.LoadVisualAsync(query, Primary, token), false, token);

        internal async Task Start()
        {
            Menu = Auth.OpenMenu(() => Identity, owner => ScoreSaberFriendsSnapshot.Read(owner, () => 0, _ => null),
                _ => "Synthetic player", _ => { Proofs++; return Task.FromResult<string?>("synthetic-proof"); })!;
            await Auth.StartAsync(Menu);
            if (Proofs == 1 && _requests.Any(request => request.Kind == "exchange")) Expect("exchange");
        }

        internal async Task StartVerified()
        {
            await Start();
            var score = await Auth.ReadViewerAsync(Menu, ViewerQuery, new ScoreSaberScoreReference(Map, 1, Owner, ScoreId, 900), false, Token);
            Assert.That(score?.Id, Is.EqualTo(ScoreId));
            Expect("guarded");
        }

        internal Request[] Expect(params string[] expected)
        {
            var observed = _requests.ToArray();
            _requests.Clear();
            Assert.That(observed.Select(request => request.Kind), Is.EqualTo(expected));
            return observed;
        }

        private async Task<HttpResponseMessage> Reply(HttpRequestMessage message, CancellationToken token)
        {
            var uri = message.RequestUri!;
            var args = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]);
            var kind = message.Method == HttpMethod.Post ? "exchange"
                : uri.AbsolutePath.StartsWith("/api/v2/players/") || uri.AbsolutePath.StartsWith("/score/") ? "personal"
                : !args.ContainsKey("includePlayerScore") ? "public" : args["limit"] == "10" ? "guarded" : "combined";
            _requests.Add(new Request(kind, uri.AbsolutePath, uri.Query));
            Assert.That(uri.Scheme, Is.EqualTo("https"));
            Assert.That(uri.Host, Is.EqualTo(_provider == RatingProvider.ScoreSaber ? "scoresaber.com" : "api.beatleader.com"));
            if (kind is "combined" or "guarded")
            {
                Assert.That(message.Headers.GetValues("x-session-id").Single(), Is.EqualTo(SessionId));
                Assert.That(message.Headers.GetValues("x-session-key").Single(), Is.EqualTo(SessionKey));
                Assert.That(args["realmId"], Is.EqualTo("1"));
                Assert.That(args, Does.Not.ContainKey("pivot"));
            }
            else Assert.That(message.Headers.Contains("x-session-id") || message.Headers.Contains("x-session-key"), Is.False);
            if (kind == "exchange") return Response(201, new JObject { ["sessionId"] = SessionId, ["key"] = SessionKey });
            if (kind == "personal") return NoPersonal ? Response(404) : Response(200, Score(Owner));

            var hold = kind == "public" ? HoldPublic : kind == "combined" ? HoldCombined : null;
            if (hold != null)
            {
                RequestEntered.TrySetResult(true);
                await hold.Task.WaitAsync(token);
            }
            if (kind == "combined" && CombinedStatus != 200) return Response(CombinedStatus);

            var size = int.Parse(args[_provider == RatingProvider.ScoreSaber ? "limit" : "count"]);
            var ordinary = kind == "combined" ? InCombinedRows : InPublicRows;
            var envelope = new JObject
            {
                ["metadata"] = new JObject
                {
                    ["page"] = int.Parse(args["page"]), ["itemsPerPage"] = size, ["totalItems"] = 220,
                    ["totalPages"] = (220 + size - 1) / size, ["total"] = 220
                },
                ["data"] = kind == "combined" && BadOrdinary ? new JObject() : new JArray(Score(ordinary ? Owner : Other))
            };
            if (kind is "combined" or "guarded" || _provider == RatingProvider.BeatLeader)
                envelope[_provider == RatingProvider.ScoreSaber ? "playerScore" : "selection"] = kind == "guarded" ? Score(Owner) : Viewer();
            return Response(200, envelope);
        }

        private JToken Viewer()
        {
            if (Candidate == "absent") return JValue.CreateNull();
            if (Candidate == "malformed") return new JArray("not a score");
            var viewer = Score(Candidate == "wrongOwner" ? Other : Owner);
            switch (Candidate)
            {
                case "incomplete" when _provider == RatingProvider.BeatLeader:
                    viewer["player"]!["level"] = 0;
                    viewer["player"]!["experience"] = 0;
                    break;
                case "incomplete": viewer.Remove("hasReplay"); break;
                case "changedScore": viewer["id"] = "999"; break;
                case "wrongCountry": viewer["player"]!["country"] = "GB"; break;
                case "wrongMap": viewer["leaderboard"] = new JObject { ["song"] = new JObject { ["hash"] = new string('b', 40) } }; break;
                case "unknownPp": viewer.Remove("withPp"); break;
            }
            return viewer;
        }

        private JObject Score(string owner)
        {
            var score = JObject.Parse(_provider == RatingProvider.ScoreSaber ? ScoreSaberScore : BeatLeaderScore);
            score["id"] = owner == Owner ? ScoreId : "502";
            score["player"]!["id"] = owner;
            if (_provider == RatingProvider.BeatLeader) score["playerId"] = owner;
            if (owner != Owner) score["rank"] = 1;
            return score;
        }

        private static HttpResponseMessage Response(int status, JObject? body = null)
        {
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body?.ToString(Formatting.None) ?? "") };
            if (status == 429) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(120));
            if (status == 302) response.Headers.Location = new("https://example.org/other-origin");
            return response;
        }

        public void Dispose()
        {
            Auth.Dispose();
            Transport.Dispose();
            _client.Dispose();
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            reply(request, cancellationToken);
    }

    private const string ScoreSaberScore = """
        {
          "rank": 158, "modifiedScore": 900, "unmodifiedScore": 880, "accuracy": 0.91, "pp": 42.5,
          "player": {"name": "Synthetic", "country": "US", "avatar": "https://example.org/avatar.png", "avatarVersion": 4},
          "createdAt": "2026-01-01T00:00:00Z", "mods": ["FS"], "hasReplay": true,
          "fullCombo": false, "badCuts": 1, "missedNotes": 2, "maxCombo": 120, "legacyHmdId": null,
          "device": {"hmd": "Synthetic HMD", "controllerLeft": "L", "controllerRight": "R"}
        }
        """;

    private const string BeatLeaderScore = """
        {
          "rank": 158, "modifiedScore": 900, "baseScore": 880, "accuracy": 0.91, "pp": 53.5, "withPp": true,
          "player": {"name": "Synthetic", "platform": "steam", "country": "US", "avatar": "https://example.org/avatar.png",
                     "pp": 180, "rank": 9, "countryRank": 3, "level": 30, "experience": 390, "prestige": 0},
          "leaderboardId": "synthetic-map", "timeset": "1767225600", "timepost": 1767225600, "modifiers": "FS",
          "fullCombo": false, "badCuts": 1, "missedNotes": 2, "maxCombo": 120, "bombCuts": 0, "wallsHit": 0, "pauses": 0,
          "hmd": 256, "controller": 64, "platform": "steam,1.44.1,0.9.0", "fcAccuracy": 0.96, "fcPp": 57.5,
          "replay": "https://example.org/replays/synthetic.bsor"
        }
        """;
}
