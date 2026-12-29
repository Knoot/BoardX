using System.Net;
using System.Net.Http.Headers;
using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ScoreSaberAuthenticationTests
{
    private const string Owner = "76561198000001001";
    private const string OtherOwner = "76561198000001002";
    private const string Friend = "76561198000001003";
    private const string AnotherFriend = "76561198000001004";
    private const string Proof = "synthetic-proof-marker";
    private const string Name = "synthetic-name-marker";
    private const string SessionId = "00000001-0000-0000-0000-000000000001";
    private const string Key = "synthetic-session-key-marker";
    private const string ScoreId = "7001";
    private const int Points = 900;
    private static readonly MapContext Map = new(new string('a', 40), "Hard", "Standard");
    private static readonly ScoreSaberReadQuery Query = new(Map, 2, 1, 10, LeaderboardScope.Global);
    private static readonly ScoreSaberScoreReference Reference = new(Map, 2, Owner, ScoreId, Points);
    private static readonly CancellationToken Token = CancellationToken.None;

    [TestCase("success")]
    [TestCase("foreignMember")]
    [TestCase("ownerChanged")]
    [TestCase("unauthorized")]
    [TestCase("friendsChanged")]
    public void ProfileFriendsAreScopedToTheGameSession(string scenario) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        using var client = new HttpClient(server.Handler());
        using var transport = new LeaderboardHttpTransport(client) { ScoreSaberCooldown = auth.Cooldown };
        var changed = false;
        var menu = server.Open(auth, friends: owner => changed ? Snapshot(owner, AnotherFriend) : Snapshot(owner, AnotherFriend, Friend));
        var player = new PlayerProfileSnapshot(RatingProvider.ScoreSaber, Owner, PlayerProfileState.Available,
            server.Now, GlobalRank: 10);
        Task<MiniEntry[]?> Load() => auth.ReadProfileFriendsAsync(menu, player, Map.Modes, transport, Token);
        Assert.That(await Load(), Is.Null);
        await auth.StartAsync(menu);
        if (scenario == "friendsChanged")
        {
            changed = true;
            Assert.That(await Load(), Is.Null);
            Assert.That(server.Requests, Has.Count.EqualTo(1));
            return;
        }
        server.ViewerBody = JObject.FromObject(new
        {
            metadata = new { page = 1, itemsPerPage = 100, totalItems = 1 },
            data = new[] { new { id = scenario == "foreignMember" ? OtherOwner : Friend, name = "Test",
                stats = new { realmId = 2, rank = 11, totalPP = 200 } } }
        });
        if (scenario == "ownerChanged") server.Intercept = (_, _) => { server.Identity = OtherOwner; return null; };
        if (scenario == "unauthorized") server.ViewerStatus = 401;
        if (scenario == "success") Assert.That((await Load())!.Single().Id, Is.EqualTo(Friend));
        else if (scenario == "foreignMember")
            await Assert.ThatAsync(async () => await Load(), Throws.TypeOf<ProviderException>());
        else Assert.That(await Load(), Is.Null);
        var request = server.Requests.Last();
        Assert.That(request.Uri.AbsoluteUri, Is.EqualTo("https://scoresaber.com/api/v2/players?realmId=2&pivot=friends&sort=rank&sortDirection=asc&page=1&limit=100"));
        Assert.That((request.Session, request.Key), Is.EqualTo((SessionId, Key)));
    });

    [TestCase("success")]
    [TestCase("foreignMember")]
    [TestCase("ownerChanged")]
    [TestCase("unauthorized")]
    public void FriendsUsesPpv3AndOnlyThePostedMembership(string scenario) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        using var client = new HttpClient(server.Handler());
        using var transport = new LeaderboardHttpTransport(client) { ScoreSaberCooldown = auth.Cooldown };
        var menu = server.Open(auth);
        var filter = ScoreSaberFriends.BuildFilter(Owner, new[] { Friend, AnotherFriend })!;
        var query = new LeaderboardQuery(RatingProvider.ScoreSaber, Map, 1, LeaderboardScope.Following,
            playerId: Owner).WithFriends(filter, false);
        var map = new ScoreSaberMapMetadata(Map, "RANKED", 4, 2, 1000, 42);
        var loader = new ScoreSaberFriendsLoader((q, page, members, metadata, token) =>
            auth.ReadFriendsAsync(menu, q, page, members, metadata, transport, token),
            q => auth.FriendsGeneration(menu, q));
        Assert.That(auth.FriendsGeneration(menu, query), Is.Null);
        await auth.StartAsync(menu);
        Assert.That(auth.FriendsGeneration(menu, query.WithFriends(Owner, false)), Is.Null);
        server.ViewerBody = new JObject
        {
            ["metadata"] = new JObject { ["page"] = 1, ["itemsPerPage"] = 12, ["totalPages"] = 1, ["totalItems"] = 1 },
            ["data"] = new JArray(new JObject
            {
                ["player"] = new JObject { ["id"] = scenario == "foreignMember" ? OtherOwner : Friend },
                ["id"] = ScoreId, ["modifiedScore"] = Points, ["rank"] = 15, ["pp"] = 412.5, ["accuracy"] = .9
            })
        };
        if (scenario == "ownerChanged") server.Intercept = (_, _) => { server.Identity = OtherOwner; return null; };
        if (scenario == "unauthorized") server.ViewerStatus = 401;
        if (scenario == "success")
        {
            var result = await loader.LoadAsync(query, map, filter, false, Token);
            Assert.That(result.Selection.Rows.Single().Pp, Is.EqualTo(412.5));
            Assert.That((await loader.LoadAsync(query, map, filter, false, Token)).FromCache, Is.True);
            server.Identity = OtherOwner;
            await Assert.ThatAsync(async () => await loader.LoadAsync(query, map, filter, false, Token),
                Throws.TypeOf<ProviderException>());
        }
        else
            await Assert.ThatAsync(async () => await loader.LoadAsync(query, map, filter, false, Token),
                Throws.TypeOf<ProviderException>());
        if (scenario != "foreignMember") Assert.That(auth.FriendsGeneration(menu, query), Is.Null);
        Assert.That(server.Requests, Has.Count.EqualTo(2));
        var request = server.Requests.Last();
        Assert.That(request.Uri.AbsoluteUri, Is.EqualTo($"https://scoresaber.com/api/v2/leaderboards/hash/{Map.Hash}/SoloStandard/5/scores?page=1&limit=12&sort=score&sortDirection=desc&realmId=2&pivot=friends"));
        Assert.That((request.Session, request.Key), Is.EqualTo((SessionId, Key)));
        Assert.That(server.Logs.Any(log => log.Contains("identityVerified")), Is.False);
    });

    [Test]
    public void BackgroundExchangeDoesNotReadScoresAndSameOwnerSurvivesRestart() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        var pending = NewSignal<string?>();
        var called = NewSignal<bool>();
        var original = server.Open(auth, () => { called.SetResult(true); return pending.Task; });
        var startup = auth.StartAsync(original);
        await called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var duplicate = auth.StartAsync(original);
        Assert.That(await server.PublicPage(auth), Is.Not.Null);
        Assert.That(server.Requests.Select(request => request.Method), Is.EqualTo(new[] { "GET" }));
        pending.SetResult(Proof);
        await Task.WhenAll(startup, duplicate);
        auth.CloseMenu(original);
        var restarted = server.Open(auth);
        await auth.StartAsync(restarted);
        Assert.That(await auth.ReadViewerAsync(original, Query, Reference, false, Token), Is.Null);
        Assert.That(await auth.ReadViewerAsync(restarted, Query, null, true, Token), Is.Null);
        Assert.That(server.Proofs, Is.EqualTo(1));
        Assert.That(server.Requests.Select(request => request.Method), Is.EqualTo(new[] { "GET", "POST" }));
        Assert.That(server.Logs.Any(log => log.Contains("identityVerified")), Is.False);
        var viewer = await auth.ReadViewerAsync(restarted, Query, Reference, false, Token);
        Assert.That(viewer?.Id, Is.EqualTo(ScoreId));
        Assert.That(server.Logs.Count(log => log.Contains("identityVerified")), Is.EqualTo(1));
        Assert.That(server.Logs.Any(log => log.Contains("sessionReused")), Is.True);
        var post = server.Requests[1];
        Assert.That(post.Uri, Is.EqualTo(new Uri("https://scoresaber.com/api/v2/game/auth")));
        Assert.That(post.ContentType, Is.EqualTo("application/json"));
        Assert.That(post.Session, Is.Null);
        Assert.That(post.Key, Is.Null);
        Assert.That(JToken.DeepEquals(JObject.Parse(post.Body!), new JObject
        {
            ["at"] = 0, ["playerId"] = Owner, ["nonce"] = Proof, ["friends"] = AnotherFriend + "," + Friend, ["name"] = Name
        }), Is.True);
        var get = server.Requests[2];
        Assert.That(get.Uri.AbsoluteUri, Is.EqualTo("https://scoresaber.com/api/v2/leaderboards/hash/" + Map.Hash
            + "/SoloStandard/5/scores?page=1&limit=10&sort=score&sortDirection=desc&realmId=2&includePlayerScore=true"));
        Assert.That(get.Session, Is.EqualTo(SessionId));
        Assert.That(get.Key, Is.EqualTo(Key));
        Assert.That(server.Requests[0].Session, Is.Null);
        Assert.That(server.Requests[0].Key, Is.Null);
    });

    [TestCase(null)]
    [TestCase("invalid")]
    [TestCase("076561198000001001")]
    public void NoExactLocalOwnerMeansNoProofOrExchange(string? identity) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server { Identity = identity };
        using var auth = server.Create();
        var menu = server.Open(auth);
        await auth.StartAsync(menu);
        Assert.That(server.Proofs, Is.Zero);
        Assert.That(server.Requests, Is.Empty);
    });

    [Test]
    public void FriendsSnapshotPreservesSteamOrderAndRejectsInvalidOrIncompleteReadouts()
    {
        Assert.That(Snapshot(Owner, AnotherFriend, Friend)?.Csv, Is.EqualTo(AnotherFriend + "," + Friend));
        Assert.That(Snapshot(Owner)?.Csv, Is.Empty);
        Assert.That(Snapshot(Owner, Owner), Is.Null);
        Assert.That(Snapshot(Owner, Friend, Friend), Is.Null);
        Assert.That(Snapshot(Owner, "0"), Is.Null);
        Assert.That(Snapshot(Owner, "18446744073709551616"), Is.Null);
        Assert.That(Snapshot(Owner, Friend, null), Is.Null);
        Assert.That(ScoreSaberFriendsSnapshot.Read(Owner, () => -1, _ => Friend), Is.Null);
        Assert.That(ScoreSaberFriendsSnapshot.Read(Owner, () => 513, _ => Friend), Is.Null);
        var count = 1;
        Assert.That(ScoreSaberFriendsSnapshot.Read(Owner, () => count++, _ => Friend), Is.Null);
        var index = 0;
        Assert.That(ScoreSaberFriendsSnapshot.Read(Owner, () => 1, _ => index++ == 0 ? Friend : AnotherFriend), Is.Null);
        Assert.That(ScoreSaberFriends.BuildFilter(Owner, Array.Empty<string>()), Is.EqualTo(Owner));
    }

    [TestCase("before")]
    [TestCase("changed")]
    [TestCase("after")]
    [TestCase("owner")]
    [TestCase("snapshot-owner")]
    public void InvalidOrChangedInputStopsBeforeExchange(string failure) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        var other = Snapshot(Owner, AnotherFriend);
        var reads = 0;
        var menu = server.Open(auth, proof: () =>
        {
            if (failure == "owner") server.Identity = OtherOwner;
            return Task.FromResult<string?>(Proof);
        }, friends: owner => ++reads == 1 && failure != "before" ? Snapshot(failure == "snapshot-owner" ? OtherOwner : owner, Friend)
            : failure == "changed" ? other : null);
        await auth.StartAsync(menu);
        Assert.That(server.Proofs, Is.EqualTo(failure is "before" or "snapshot-owner" ? 0 : 1));
        Assert.That(server.Requests, Is.Empty);
        Assert.That(await server.PublicPage(auth), Is.Not.Null);
    });

    [Test]
    public void EmptySnapshotIsSentOnlyWhenBothReadsConfirmIt() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        var menu = server.Open(auth, friends: owner => Snapshot(owner));
        await auth.StartAsync(menu);
        Assert.That(JObject.Parse(server.Requests.Single().Body!).Value<string>("friends"), Is.Empty);
    });

    [TestCase(200, false)]
    [TestCase(302, false)]
    [TestCase(400, false)]
    [TestCase(401, false)]
    [TestCase(403, false)]
    [TestCase(404, false)]
    [TestCase(429, false)]
    [TestCase(500, false)]
    [TestCase(201, true)]
    public async Task TransportRequires201AndUsesOnlyExpectedOrigin(int status, bool accepted)
    {
        var server = new Server { ExchangeStatus = status };
        using var transport = new ScoreSaberSessionTransport(new(), server.Handler());
        var exchange = transport.ExchangeAsync(Owner, Name, Proof, Snapshot(Owner, Friend)!, null, () => { }, Token);
        if (accepted) Assert.That((await exchange).Id, Is.EqualTo(SessionId));
        else Assert.That(Assert.ThrowsAsync<ProviderException>(async () => await exchange)?.StatusCode, Is.EqualTo(status));
        Assert.That(server.Requests.Single().Uri.Host, Is.EqualTo("scoresaber.com"));
        using var handler = ScoreSaberSessionTransport.CreateHandler();
        Assert.That(handler.AllowAutoRedirect || handler.UseCookies || handler.UseDefaultCredentials || handler.UseProxy, Is.False);
    }

    [TestCase("{")]
    [TestCase("{}")]
    [TestCase("""{"sessionId":15,"key":"hello"}""")]
    [TestCase("""{"sessionId":"00000001-0000-0000-0000-000000000001","key":""}""")]
    [TestCase("""{"sessionId":"00000001-0000-0000-0000-000000000001","key":"a\r\nb"}""")]
    [TestCase("""{"sessionId":"00000001-0000-0000-0000-000000000001","key":"a","key":"b"}""")]
    public void MalformedSessionCannotAuthorizeRead(string payload) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server { ExchangeBody = payload };
        using var auth = server.Create();
        var menu = server.Open(auth);
        await auth.StartAsync(menu);
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, false, Token), Is.Null);
        Assert.That(server.Requests.Select(x => x.Method), Is.EqualTo(new[] { "POST" }));
        Assert.That(server.Logs.Any(log => log.Contains("exchangeAccepted")), Is.False);
    });

    [TestCase(true)]
    [TestCase(false)]
    public void OversizedResponseIsRejectedWithOrWithoutContentLength(bool advertised)
    {
        const int maxBytes = 2 * 1024 * 1024;
        using var content = advertised
            ? (HttpContent)new ByteArrayContent(new byte[maxBytes + 1])
            : new StreamContent(new RepeatingStream(maxBytes + 1));
        using var transport = new ScoreSaberSessionTransport(new(), new Handler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created) { Content = content })));
        var error = Assert.ThrowsAsync<ProviderException>(async () =>
            await transport.ExchangeAsync(Owner, Name, Proof, Snapshot(Owner)!, null, () => { }, Token));
        Assert.That(error?.Message, Is.EqualTo("Invalid ScoreSaber session response."));
    }

    [Test]
    public void TimeoutAppliesToResponseBodyAndSuppressesSensitiveExceptionText()
    {
        using var transport = new ScoreSaberSessionTransport(new(), new Handler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StreamContent(new RepeatingStream(1, waitForCancellation: true))
            })), TimeSpan.FromMilliseconds(30));
        var error = Assert.ThrowsAsync<ProviderException>(async () =>
            await transport.ExchangeAsync(Owner, Name, Proof, Snapshot(Owner)!, null, () => { }, Token));
        Assert.That(error?.Message, Is.EqualTo("ScoreSaber session request timed out."));
        Assert.That(error?.InnerException, Is.Null);
    }

    [Test]
    public void CountersAndJournalExcludeSensitiveData() => CoreTests.OwnerThread.Run(async () =>
    {
        var folder = Path.Combine(TestContext.CurrentContext.WorkDirectory, "ss-auth-" + Guid.NewGuid().ToString("N"));
        try
        {
            var journal = new DiagnosticJournal(folder, "0.27.0", "1.44.1") { Mode = BoardRunMode.Normal };
            var server = new Server();
            using var auth = server.Create();
            var menu = server.Open(auth, journal: journal);
            await auth.StartAsync(menu);
            await auth.ReadViewerAsync(menu, Query, Reference, false, Token);
            server.Intercept = (_, _) => throw new HttpRequestException(Key + Proof);
            await auth.ReadViewerAsync(menu, Query, Reference, false, Token);
            await journal.FinishAsync();
            var events = string.Join("\n", Directory.GetFiles(folder, "*.jsonl").Select(File.ReadAllText));
            Assert.That(events, Does.Contain("ssGameAuth").And.Contain("ssGuardedScores").And.Contain("identityVerified"));
            var logs = string.Join("\n", server.Logs) + events;
            foreach (var secret in new[] { Key, Proof, Name, SessionId, Owner, Friend, AnotherFriend, "x-session-" })
                Assert.That(logs, Does.Not.Contain(secret));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    });

    [TestCase("null")]
    [TestCase("missing")]
    [TestCase("different-score")]
    [TestCase("different-points")]
    [TestCase("linked-owner")]
    [TestCase("linked-string")]
    public void GuardDoesNotPublishUnconfirmedViewer(string shape) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        if (shape == "null") server.ViewerBody["playerScore"] = JValue.CreateNull();
        else if (shape == "missing") server.ViewerBody.Remove("playerScore");
        else if (shape == "different-score") server.ViewerBody["playerScore"]!["id"] = "7002";
        else if (shape == "different-points") server.ViewerBody["playerScore"]!["modifiedScore"] = Points + 1;
        else server.ViewerBody["playerScore"]!["player"]!["id"] = shape == "linked-owner" ? OtherOwner : "linked-profile";
        using var auth = server.Create();
        var menu = server.Open(auth);
        await auth.StartAsync(menu);
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, false, Token), Is.Null);
        Assert.That(server.Logs.Any(log => log.Contains("identityVerified")), Is.False);
        server.ViewerBody = Viewer();
        server.Now += TimeSpan.FromMinutes(5);
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, true, Token) != null, Is.EqualTo(!shape.StartsWith("linked-", StringComparison.Ordinal)));
        Assert.That(server.Proofs, Is.EqualTo(1));
    });

    [Test]
    public void ForbiddenReadDoesNotSpendRecoveryAndUnauthorizedWaitsForDemandAndInterval() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        var menu = server.Open(auth);
        await auth.StartAsync(menu);
        server.ViewerStatus = 403;
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, true, Token), Is.Null);
        server.ViewerStatus = 200;
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, false, Token), Is.Not.Null);
        server.ViewerStatus = 401;
        Assert.That(await auth.ReadViewerAsync(menu, Query, null, true, Token), Is.Null);
        server.ViewerStatus = 200;
        server.Now += TimeSpan.FromSeconds(59);
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, true, Token), Is.Null);
        server.Now += TimeSpan.FromSeconds(1);
        await auth.StartAsync(menu);
        Assert.That(server.Proofs, Is.EqualTo(1));
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, true, Token), Is.Not.Null);
        Assert.That(server.Proofs, Is.EqualTo(2));
        Assert.That(server.Requests.Select(r => r.Method), Is.EqualTo(new[] { "POST", "GET", "GET", "GET", "POST", "GET" }));
    });

    [TestCase(true)]
    [TestCase(false)]
    public void PublicAndPrivateShareCooldownInBothDirections(bool privateFirst) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server { ExchangeStatus = 429, PublicStatus = 429 };
        using var auth = server.Create();
        var menu = server.Open(auth);
        if (privateFirst)
        {
            await auth.StartAsync(menu);
            Assert.That(Assert.ThrowsAsync<ProviderException>(() => server.PublicPage(auth))?.RetryAfter,
                Is.GreaterThan(TimeSpan.FromSeconds(60)));
        }
        else
        {
            Assert.ThrowsAsync<ProviderException>(() => server.PublicPage(auth));
            await auth.StartAsync(menu);
        }
        server.Now += TimeSpan.FromMinutes(10);
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, true, Token), Is.Null);
        Assert.That(server.Proofs, Is.EqualTo(privateFirst ? 1 : 0));
        Assert.That(server.Requests, Has.Count.EqualTo(1));
        Assert.That(await server.OtherProvider(auth, RatingProvider.BeatLeader), Is.Not.Empty);
        Assert.That(await server.OtherProvider(auth, RatingProvider.AccSaberReloaded), Is.Not.Empty);
    });

    [Test]
    public void ExchangeRefusalStaysBlockedForOwnerEvenAfterMenuRestart() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server { ExchangeStatus = 403 };
        using var auth = server.Create();
        var menu = server.Open(auth);
        await auth.StartAsync(menu);
        server.Now += TimeSpan.FromMinutes(5);
        server.ExchangeStatus = 201;
        menu = server.Open(auth);
        await auth.StartAsync(menu);
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, true, Token), Is.Null);
        Assert.That(await server.PublicPage(auth), Is.Not.Null);
        Assert.That(server.Requests.Select(r => r.Method), Is.EqualTo(new[] { "POST", "GET" }));
    });

    [TestCase(false)]
    [TestCase(true)]
    public void CancelledOrTimedOutSteamTaskKeepsSlotAcrossMenuReplacement(bool timeout) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        var proofs = new GameProofCoordinator();
        using var auth = server.Create(proofs, timeout ? TimeSpan.FromMilliseconds(35) : null);
        var pending = NewSignal<string?>();
        var entered = NewSignal<bool>();
        var first = server.Open(auth, () => { entered.SetResult(true); return pending.Task; });
        var startup = auth.StartAsync(first);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (!timeout) auth.CloseMenu(first);
        await startup.WaitAsync(TimeSpan.FromSeconds(5));
        var blProofs = 0;
        using var bl = new BeatLeaderAuthentication(_ => { }, proofs: proofs);
        using var blMenu = new CancellationTokenSource();
        bl.SetIdentity(Owner);
        var queued = bl.EnsureAsync(Owner, () => { blProofs++; return Task.FromResult<string?>(null); }, false, blMenu.Token);
        var next = server.Open(auth);
        await auth.StartAsync(next);
        Assert.That(blProofs, Is.Zero);
        Assert.That(queued.IsCompleted, Is.False);
        pending.SetResult(Proof);
        await queued.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(blProofs, Is.EqualTo(1));
        Assert.That(server.Proofs, Is.EqualTo(1));
        Assert.That(server.Requests, Is.Empty);
    });

    [Test]
    public void BeatLeaderGoesFirstAndCallerCancellationDoesNotCancelSharedExchange() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        var proofs = new GameProofCoordinator();
        using var bl = new BeatLeaderAuthentication(_ => { }, proofs: proofs);
        using var auth = server.Create(proofs);
        using var caller = new CancellationTokenSource();
        var blProof = NewSignal<string?>();
        var ssProof = NewSignal<string?>();
        var ssEntered = NewSignal<bool>();
        bl.SetIdentity(Owner);
        var loginBl = bl.EnsureAsync(Owner, () => blProof.Task, false, Token);
        var menu = server.Open(auth, () => { ssEntered.SetResult(true); return ssProof.Task; });
        var loginSs = auth.StartAsync(menu);
        await Task.Yield();
        Assert.That(server.Proofs, Is.Zero);
        blProof.SetResult(null);
        await loginBl;
        await ssEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var wait = auth.ReadViewerAsync(menu, Query, Reference, true, caller.Token);
        caller.Cancel();
        Assert.That(await wait, Is.Null);
        ssProof.SetResult(Proof);
        await loginSs;
        Assert.That(server.Proofs, Is.EqualTo(1));
        Assert.That(server.Requests.Select(r => r.Method), Is.EqualTo(new[] { "POST" }));
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, false, Token), Is.Not.Null);
    });

    [TestCase(503, true)]
    [TestCase(200, false)]
    public void LegacyStartupWaitsForBeatLeaderExchangeThenSettles(int httpStatus, bool canOpenSs) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        var proofs = new GameProofCoordinator();
        var blProof = NewSignal<string?>();
        var exchangeSent = NewSignal<bool>();
        var exchangeReply = NewSignal<HttpResponseMessage>();
        using var bl = new BeatLeaderAuthentication(_ => { }, cooldown => new BeatLeaderSessionTransport(cooldown, cookies =>
            new Handler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == "/signin")
                {
                    cookies.Add(new Uri("https://api.beatleader.com/"), new Cookie("bl", "synthetic"));
                    exchangeSent.SetResult(true);
                    return exchangeReply.Task;
                }
                return Task.FromResult(Reply(200, OtherOwner));
            })), proofs: proofs);
        using var auth = server.Create(proofs);
        var settleStarted = NewSignal<bool>();
        var settled = NewSignal<bool>();
        bl.SetIdentity(Owner);
        async Task<string?> StartBeatLeaderAsync()
        {
            await bl.EnsureAsync(Owner, () => blProof.Task, false, Token);
            return bl.HasCompletedPlatformProof(Owner) ? Owner : null;
        }
        var blStartup = StartBeatLeaderAsync();
        var gate = new LegacyScoreSaberStartup(blStartup, bl.HasCompletedPlatformProof, async ct =>
        {
            settleStarted.SetResult(true);
            await settled.Task.WaitAsync(ct);
        });
        var menu = server.Open(auth, legacy: gate);
        var start = auth.StartAsync(menu);
        Assert.That(await server.PublicPage(auth), Is.Not.Null);
        Assert.That(server.Proofs, Is.Zero);
        blProof.SetResult("bl-proof-marker");
        await exchangeSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(settleStarted.Task.IsCompleted, Is.False);
        Assert.That(server.Proofs, Is.Zero);
        exchangeReply.SetResult(Reply(httpStatus, ""));
        if (canOpenSs)
        {
            await settleStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(server.Proofs, Is.Zero);
            settled.SetResult(true);
        }
        await start.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(bl.Ready, Is.False);
        Assert.That(settleStarted.Task.IsCompleted, Is.EqualTo(canOpenSs));
        Assert.That(server.Proofs, Is.EqualTo(canOpenSs ? 1 : 0));
        Assert.That(server.Requests.Count(request => request.Method == "POST"), Is.EqualTo(canOpenSs ? 1 : 0));
        Assert.That(server.Requests.All(request => request.Session == null), Is.True);
    });

    [TestCase("while-bl")]
    [TestCase("while-settling")]
    [TestCase("new-owner")]
    [TestCase("unsafe-bl")]
    public void LegacyStartupCancelsOrRejectsAnInvalidInitialContext(string change) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        var initial = NewSignal<string?>();
        var duringSettle = NewSignal<bool>();
        var settle = NewSignal<bool>();
        var legacy = new LegacyScoreSaberStartup(initial.Task, owner => server.Identity == owner, async ct =>
        {
            duringSettle.SetResult(true);
            await settle.Task.WaitAsync(ct);
        });
        var menu = server.Open(auth, legacy: legacy);
        var attempt = auth.StartAsync(menu);
        if (change == "while-bl")
        {
            await Task.Yield();
            auth.CloseMenu(menu);
        }
        initial.SetResult(change == "unsafe-bl" ? null : Owner);
        if (change is "while-settling" or "new-owner")
        {
            await duringSettle.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (change == "while-settling") auth.CloseMenu(menu);
            else server.Identity = OtherOwner;
        }
        settle.TrySetResult(true);
        await attempt.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(server.Proofs, Is.Zero);
        Assert.That(server.Requests, Is.Empty);
        Assert.That(await server.PublicPage(auth), Is.Not.Null);
    });

    [Test]
    public void LegacyStartupCannotUseACompletedWaitingTaskWhileGameProofIsUnresolved() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        var proofs = new GameProofCoordinator();
        var underlying = NewSignal<string?>();
        using var bl = new BeatLeaderAuthentication(_ => { }, proofs: proofs);
        using var auth = server.Create(proofs);
        using var menuStop = new CancellationTokenSource();
        bl.SetIdentity(Owner);
        async Task<string?> StartBeatLeaderAsync()
        {
            await bl.EnsureAsync(Owner, () => underlying.Task, false, menuStop.Token);
            return bl.HasCompletedPlatformProof(Owner) ? Owner : null;
        }
        var initial = StartBeatLeaderAsync();
        menuStop.Cancel();
        Assert.That(await initial, Is.Null);
        var queued = proofs.RequestAsync(() => Task.FromResult<string?>("next-proof"), Token);
        Assert.That(queued.IsCompleted, Is.False);
        var legacy = new LegacyScoreSaberStartup(initial, bl.HasCompletedPlatformProof, _ => Task.CompletedTask);
        var menu = server.Open(auth, legacy: legacy);
        await auth.StartAsync(menu);
        Assert.That(server.Requests, Is.Empty);
        underlying.SetResult("late-proof");
        Assert.That(await queued, Is.EqualTo("next-proof"));
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, true, Token), Is.Null);
        Assert.That(server.Proofs, Is.Zero);
    });

    [Test]
    public void LegacyDemandSharesStartAndReadySessionSkipsTheNextMenusGate() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        var ready = NewSignal<bool>();
        var entered = NewSignal<bool>();
        var settled = 0;
        var legacy = new LegacyScoreSaberStartup(Task.FromResult<string?>(Owner), _ => true, async ct =>
        {
            settled++;
            entered.TrySetResult(true);
            await ready.Task.WaitAsync(ct);
        });
        var old = server.Open(auth, legacy: legacy);
        var start = auth.StartAsync(old);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var caller = new CancellationTokenSource();
        var demand = auth.ReadViewerAsync(old, Query, Reference, true, caller.Token);
        caller.Cancel();
        Assert.That(await demand, Is.Null);
        ready.SetResult(true);
        await start;
        var restarted = server.Open(auth, legacy: new LegacyScoreSaberStartup(NewSignal<string?>().Task, _ => false));
        await auth.StartAsync(restarted).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(settled, Is.EqualTo(1));
        Assert.That(server.Proofs, Is.EqualTo(1));
        Assert.That(server.Requests.Select(request => request.Method), Is.EqualTo(new[] { "POST" }));
        Assert.That(await auth.ReadViewerAsync(restarted, Query, Reference, false, Token), Is.Not.Null);
    });

    [TestCase(true)]
    [TestCase(false)]
    public void LegacySlotRechecksReadinessAndFriendsAfterSettling(bool staysReady) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        var coordinator = new GameProofCoordinator();
        using var auth = server.Create(coordinator);
        var occupied = NewSignal<string?>();
        var previous = coordinator.RequestAsync(() => occupied.Task, Token);
        var didSettle = NewSignal<bool>();
        var ready = true;
        var friendReads = 0;
        var legacy = new LegacyScoreSaberStartup(Task.FromResult<string?>(Owner), _ => ready, _ =>
        {
            didSettle.SetResult(true);
            return Task.CompletedTask;
        });
        var menu = server.Open(auth, friends: owner => ++friendReads == 1 ? Snapshot(owner, Friend) : Snapshot(owner, AnotherFriend),
            legacy: legacy);
        var startup = auth.StartAsync(menu);
        await didSettle.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(friendReads, Is.Zero);
        ready = staysReady;
        occupied.SetResult("older-proof");
        await previous;
        await startup;
        Assert.That(server.Proofs, Is.EqualTo(staysReady ? 1 : 0));
        Assert.That(friendReads, Is.EqualTo(staysReady ? 2 : 0));
        Assert.That(server.Requests, Is.Empty);
    });

    [Test]
    public void BeatLeaderCookieAndScoreSaberHeadersStayInSeparateSessions() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        var proofs = new GameProofCoordinator();
        var routes = new List<string>();
        using var bl = new BeatLeaderAuthentication(_ => { }, cooldown => new BeatLeaderSessionTransport(cooldown, cookies =>
            new Handler((request, _) =>
            {
                Assert.That(request.RequestUri?.Host, Is.EqualTo("api.beatleader.com"));
                Assert.That(request.Headers.Contains("x-session-id") || request.Headers.Contains("x-session-key"), Is.False);
                var route = request.RequestUri!.AbsolutePath;
                routes.Add(route);
                if (route == "/signin")
                    cookies.Add(new Uri("https://api.beatleader.com/"), new Cookie("bl-test", "bl-cookie-marker"));
                return Task.FromResult(Reply(200, route == "/user/id" ? Owner : ""));
            })), proofs: proofs);
        using var auth = server.Create(proofs);
        bl.SetIdentity(Owner);
        await bl.EnsureAsync(Owner, () => Task.FromResult<string?>("bl-proof-marker"), false, Token);
        var menu = server.Open(auth);
        await auth.StartAsync(menu);
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, false, Token), Is.Not.Null);
        Assert.That(bl.Ready, Is.True);
        Assert.That(routes, Is.EqualTo(new[] { "/signin", "/user/id" }));
        Assert.That(server.Requests[0].Body, Does.Not.Contain("bl-proof-marker").And.Not.Contain("bl-cookie-marker"));
        Assert.That(server.Requests[1].Key, Is.EqualTo(Key));
    });

    [Test]
    public void ChangedOwnerAfterMenuRestartNeedsOwnExchangeAndReference() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        var old = server.Open(auth);
        await auth.StartAsync(old);
        Assert.That(await auth.ReadViewerAsync(old, Query, Reference, false, Token), Is.Not.Null);
        auth.CloseMenu(old);
        server.Identity = OtherOwner;
        server.ViewerBody["playerScore"]!["player"]!["id"] = OtherOwner;
        const string newKey = "synthetic-second-key";
        server.ExchangeBody = new JObject { ["sessionId"] = SessionId, ["key"] = newKey }.ToString();
        var next = server.Open(auth);
        await auth.StartAsync(next);
        Assert.That(await auth.ReadViewerAsync(next, Query, Reference, false, Token), Is.Null);
        Assert.That(await auth.ReadViewerAsync(next, Query, null, false, Token), Is.Null);
        Assert.That(await auth.ReadViewerAsync(next, Query, new ScoreSaberScoreReference(Map, 2, OtherOwner, ScoreId, Points),
            false, Token), Is.Not.Null);
        Assert.That(server.Requests.Select(r => r.Method), Is.EqualTo(new[] { "POST", "GET", "POST", "GET" }));
        Assert.That(server.Requests[3].Key, Is.EqualTo(newKey));
    });

    [TestCase("closed")]
    [TestCase("restarted")]
    [TestCase("account")]
    [TestCase("disposed")]
    public void LateExchangeCannotPublishAfterContextEnds(string end) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        var sent = NewSignal<bool>();
        var reply = NewSignal<HttpResponseMessage>();
        server.Intercept = (request, _) =>
        {
            if (request.Method != HttpMethod.Post) return null;
            sent.SetResult(true);
            return reply.Task;
        };
        using var auth = server.Create();
        var menu = server.Open(auth);
        var startup = auth.StartAsync(menu);
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (end == "disposed") auth.Dispose();
        else if (end == "closed") auth.CloseMenu(menu);
        else if (end == "restarted") await auth.StartAsync(server.Open(auth));
        else server.Identity = OtherOwner;
        reply.SetResult(Reply(201, server.ExchangeBody));
        await startup;
        Assert.That(server.Logs.Any(log => log.Contains("exchangeAccepted")), Is.False);
        Assert.That(await auth.ReadViewerAsync(menu, Query, Reference, false, Token), Is.Null);
        Assert.That(server.Requests, Has.Count.EqualTo(1));
    });

    [TestCase(false)]
    [TestCase(true)]
    public void LateReadDoesNotReturnPrivateDataAfterMenuClosesOrOwnerChanges(bool switchOwner) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.Create();
        var menu = server.Open(auth);
        await auth.StartAsync(menu);
        var response = NewSignal<HttpResponseMessage>();
        server.Intercept = (_, _) => response.Task;
        var viewer = auth.ReadViewerAsync(menu, Query, Reference, false, Token);
        if (switchOwner) server.Identity = OtherOwner;
        else auth.CloseMenu(menu);
        response.SetResult(Reply(200, server.ViewerBody.ToString()));
        Assert.That(await viewer, Is.Null);
        Assert.That(server.Logs.Any(log => log.Contains("identityVerified")), Is.False);
    });

    [Test]
    public void InvalidReadRoutesFailBeforeARequestCanBeConstructed()
    {
        Assert.Throws<ArgumentException>(() => new MapContext(new string('a', 39) + "?", "Hard", "Standard"));
        Assert.Throws<ArgumentException>(() => new MapContext(Map.Hash, "5?x", "Standard"));
        Assert.Throws<ProviderException>(() => new ScoreSaberReadQuery(new MapContext(Map.Hash, "Hard", "Standard?x"), 2, 1, 10, LeaderboardScope.Global));
        Assert.Throws<ProviderException>(() => new ScoreSaberReadQuery(Map, 1, 1, 10, LeaderboardScope.Global));
        Assert.Throws<ProviderException>(() => new ScoreSaberReadQuery(Map, 2, 0, 10, LeaderboardScope.Global));
        Assert.Throws<ProviderException>(() => new ScoreSaberReadQuery(Map, 2, 1, 101, LeaderboardScope.Global));
        Assert.Throws<ProviderException>(() => new ScoreSaberReadQuery(Map, 2, 1, 10, LeaderboardScope.Following));
        var country = new ScoreSaberReadQuery(Map, 2, 2, 100, LeaderboardScope.Country);
        Assert.That(country.Path, Does.EndWith("page=2&limit=100&sort=score&sortDirection=desc&realmId=2&includePlayerScore=true&scope=country"));
    }

    private static ScoreSaberFriendsSnapshot? Snapshot(string owner, params string?[] friends) =>
        ScoreSaberFriendsSnapshot.Read(owner, () => friends.Length, index => friends[index]);

    private static TaskCompletionSource<T> NewSignal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static JObject Viewer() => new()
    {
        ["data"] = new JArray(),
        ["metadata"] = new JObject { ["page"] = 1, ["itemsPerPage"] = 10, ["totalItems"] = 0, ["totalPages"] = 0 },
        ["playerScore"] = new JObject
        {
            ["id"] = ScoreId, ["player"] = new JObject { ["id"] = Owner }, ["modifiedScore"] = Points, ["rank"] = 158
        }
    };

    private static HttpResponseMessage Reply(int status, string body)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        if (status == 302) response.Headers.Location = new Uri("https://example.invalid/redirect");
        if (status == 429) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
        return response;
    }

    private sealed record Seen(string Method, Uri Uri, string? ContentType, string? Body, string? Session, string? Key);

    private sealed class Server
    {
        internal string? Identity = Owner;
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        internal int ExchangeStatus = 201, ViewerStatus = 200, PublicStatus = 200, Proofs;
        internal string ExchangeBody = new JObject { ["sessionId"] = SessionId, ["key"] = Key }.ToString();
        internal JObject ViewerBody = Viewer();
        internal readonly List<Seen> Requests = new();
        internal readonly List<string> Logs = new();
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Intercept;

        internal ScoreSaberAuthentication Create(GameProofCoordinator? proofs = null, TimeSpan? timeout = null) =>
            new(proofs ?? new(), Logs.Add, cooldown => new(cooldown, Handler()), () => Now, timeout);

        internal ScoreSaberAuthentication.Menu Open(ScoreSaberAuthentication auth, Func<Task<string?>>? proof = null,
            Func<string, ScoreSaberFriendsSnapshot?>? friends = null, DiagnosticJournal? journal = null,
            LegacyScoreSaberStartup? legacy = null) =>
            auth.OpenMenu(() => Identity, friends ?? (owner => Snapshot(owner, AnotherFriend, Friend)), _ => Name,
                _ => { Proofs++; return proof?.Invoke() ?? Task.FromResult<string?>(Proof); }, journal, legacy)!;

        internal HttpMessageHandler Handler() => new Handler(async (request, token) =>
        {
            var uri = request.RequestUri!;
            static string? Header(HttpRequestMessage request, string header) =>
                request.Headers.TryGetValues(header, out var values) ? values.Single() : null;
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(token);
            Requests.Add(new Seen(request.Method.Method, uri, request.Content?.Headers.ContentType?.MediaType,
                body, Header(request, "x-session-id"), Header(request, "x-session-key")));
            if (Intercept?.Invoke(request, token) is { } pending) return await pending;
            if (request.Method == HttpMethod.Post) return Reply(ExchangeStatus, ExchangeBody);
            if (request.Headers.Contains("x-session-id")) return Reply(ViewerStatus, ViewerBody.ToString());
            return Reply(uri.Host == "scoresaber.com" ? PublicStatus : 200, """{"data":[],"metadata":{"page":1,"itemsPerPage":10,"totalItems":0,"totalPages":0}}""");
        });

        internal async Task<LeaderboardPage> PublicPage(ScoreSaberAuthentication auth)
        {
            using var client = new HttpClient(Handler());
            using var transport = new LeaderboardHttpTransport(client) { ScoreSaberCooldown = auth.Cooldown };
            return await new ScoreSaberProvider(transport, loadMetadata: false)
                .LoadAsync(new LeaderboardQuery(RatingProvider.ScoreSaber, Map), Token).ConfigureAwait(false);
        }

        internal async Task<string> OtherProvider(ScoreSaberAuthentication auth, RatingProvider provider)
        {
            using var client = new HttpClient(Handler());
            using var transport = new LeaderboardHttpTransport(client) { ScoreSaberCooldown = auth.Cooldown };
            return await transport.GetAsync(provider, "https://example.invalid/public", Token);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private sealed class RepeatingStream(int remaining, bool waitForCancellation = false) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var size = Math.Min(remaining, count);
            Array.Clear(buffer, offset, size);
            remaining -= size;
            return size;
        }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            if (waitForCancellation) await Task.Delay(Timeout.Infinite, token);
            return Read(buffer, offset, count);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
