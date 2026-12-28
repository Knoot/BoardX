using System.Net;
using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class BeatLeaderAuthenticationTests
{
    private static readonly RatingMapKey Key = RatingMapKey.For(RatingProvider.BeatLeader, new(new string('a', 40), "Expert", "Standard"));
    private const string Identity = "123456";
    private const string Proof = "synthetic+&proof";
    private static CancellationToken Token => CancellationToken.None;
    private static Task<string?> RequestProof() => Task.FromResult<string?>(Proof);

    [Test]
    public void SingleFlightSessionSurvivesMenuCancellationAndScopesPrivateCacheToIdentity() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.CreateAuthentication();
        var proof = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var menu = new CancellationTokenSource();
        auth.SetIdentity(Identity);
        var first = auth.EnsureAsync(Identity, () => proof.Task, false, menu.Token);
        var second = auth.EnsureAsync(Identity, () => throw new AssertionException("duplicate proof"), false, menu.Token);
        Assert.That(second, Is.SameAs(first));
        proof.SetResult(Proof);
        await first;
        Assert.That(auth.Ready, Is.True);
        Assert.That(server.Paths, Is.EqualTo(new[] { "POST /signin", "GET /user/id" }));
        Assert.That(server.Form, Is.EqualTo("provider=steamTicket&ticket=synthetic%2B%26proof&returnUrl=%2F"));
        Assert.That(server.Agents.Distinct(), Is.EqualTo(new[] { LeaderboardHttpTransport.UserAgent }));

        var map = await auth.ReadRatingsAsync(Key, false, menu.Token);
        Assert.That(map?.Difficulty, Is.EqualTo(5.36));
        Assert.That(map?.Authenticated, Is.True);
        Assert.That(map?.BeatLeader?.ModifierValues, Is.Null);
        menu.Cancel();
        auth.SetIdentity(Identity);
        await auth.EnsureAsync(Identity, () => throw new AssertionException("duplicate proof"), false, Token);
        Assert.That(await auth.ReadRatingsAsync(Key, false, Token), Is.SameAs(map));
        Assert.That(server.Paths, Has.Count.EqualTo(4));

        server.Now += TimeSpan.FromMinutes(2);
        Assert.That(await auth.ReadRatingsAsync(Key, false, Token), Is.Not.SameAs(map));
        auth.SetIdentity("654321");
        Assert.That(await auth.ReadRatingsAsync(Key, false, Token), Is.Null);
        Assert.That(server.Disposals, Is.EqualTo(1));
    });

    [TestCase(200, false, Identity, false, 1)]
    [TestCase(200, true, "1234567", false, 2)]
    [TestCase(200, true, "\"123456\"", true, 2)]
    [TestCase(403, true, Identity, false, 1)]
    [TestCase(302, true, Identity, false, 1)]
    public void ExchangeRequiresCookieIdentityAndTrustedRedirect(int status, bool cookie, string body, bool ready, int requests) =>
        CoreTests.OwnerThread.Run(async () =>
        {
            var server = new Server { SignInStatus = status, GiveCookie = cookie, UserBody = body };
            using var auth = server.CreateAuthentication();
            auth.SetIdentity(Identity);
            await auth.EnsureAsync(Identity, RequestProof, false, Token);
            Assert.That(auth.Ready, Is.EqualTo(ready));
            Assert.That(server.Paths, Has.Count.EqualTo(requests));
            if (status is 403 or 302 || body == "1234567")
            {
                server.Now += TimeSpan.FromMinutes(10);
                await auth.EnsureAsync(Identity, RequestProof, true, Token);
                Assert.That(server.Paths, Has.Count.EqualTo(requests));
            }
        });

    [Test]
    public void CancelledProofRetainsSingleFlightAndNeverSendsLateExchange() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.CreateAuthentication();
        using var menu = new CancellationTokenSource();
        var proof = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        auth.SetIdentity(Identity);
        var attempt = auth.EnsureAsync(Identity, () => proof.Task, false, menu.Token);
        menu.Cancel();
        await attempt;
        server.Now += TimeSpan.FromMinutes(2);
        await auth.EnsureAsync(Identity, () => throw new AssertionException("Overlapping proof"), true, Token);
        proof.SetResult(Proof);
        await Task.Yield();
        Assert.That(server.Paths, Is.Empty);
        await auth.EnsureAsync(Identity, RequestProof, true, Token);
        Assert.That(auth.Ready, Is.True);
    });

    [Test]
    public void ForbiddenMetadataRequiresIndependentSessionLossEvidenceAndRecoveryHonorsCooldown() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.CreateAuthentication();
        auth.SetIdentity(Identity);
        await auth.EnsureAsync(Identity, RequestProof, false, Token);
        server.RatingStatus = 403;
        Assert.That(await auth.ReadRatingsAsync(Key, false, Token), Is.Null);
        Assert.That(auth.Ready, Is.True);
        server.UserStatus = 204;
        Assert.That(await auth.ReadRatingsAsync(Key, false, Token), Is.Null);
        Assert.That(auth.Ready, Is.False);
        await auth.EnsureAsync(Identity, RequestProof, true, Token);
        Assert.That(server.Paths.Count(p => p == "POST /signin"), Is.EqualTo(1));
        server.Now += TimeSpan.FromSeconds(60);
        server.UserStatus = 200;
        await auth.EnsureAsync(Identity, RequestProof, false, Token);
        Assert.That(auth.Ready, Is.False);
        await auth.EnsureAsync(Identity, RequestProof, true, Token);
        Assert.That(auth.Ready, Is.True);
        Assert.That(server.Paths.Count(p => p == "POST /signin"), Is.EqualTo(2));
    });

    [Test]
    public void RetryAfterIsSharedWithPublicTransportAndOtherProvidersRemainAvailable() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server { SignInStatus = 429, GiveCookie = false };
        using var auth = server.CreateAuthentication();
        auth.SetIdentity(Identity);
        await auth.EnsureAsync(Identity, RequestProof, false, Token);
        using var client = new HttpClient(new Handler(server, new CookieContainer()));
        using var transport = new LeaderboardHttpTransport(client) { BeatLeaderCooldown = auth.Cooldown };
        Assert.ThrowsAsync<ProviderException>(async () => await transport.GetAsync(RatingProvider.BeatLeader,
            "https://api.beatleader.com/leaderboard/test", Token));
        Assert.DoesNotThrowAsync(async () => await transport.GetAsync(RatingProvider.ScoreSaber, "https://scoresaber.com/", Token));
        Assert.That(server.Paths, Is.EqualTo(new[] { "POST /signin", "GET /" }));
    });

    [TestCase("..")]
    [TestCase("../signin")]
    [TestCase("https://example.test")]
    [TestCase("%2e%2e")]
    public void UnsafeChartCannotChangeAuthenticatedRoute(string mode)
    {
        var server = new Server();
        using var transport = new BeatLeaderSessionTransport(new(), cookies => new Handler(server, cookies));
        var key = Key with { Map = new(Key.Map.Hash, Key.Map.Difficulty, mode) };
        Assert.Throws<ArgumentException>(() => transport.ReadRatingsAsync(key, Token));
        Assert.Throws<ArgumentException>(() => transport.ReadRatingsAsync(Key with { Provider = RatingProvider.ScoreSaber }, Token));
        Assert.That(server.Paths, Is.Empty);
    }

    [Test]
    public void RatingParserRetainsStatusSpeedMultipliersAndNullableValues()
    {
        var entry = RestRatingMetadataProvider.Parse(Key, Ratings("""
            "stars":5.36,"techRating":0,"accRating":null,"passRating":-1,
            "modifiersRating":{"ssStars":4.9,"ssAccRating":"oops","fsStars":5.7,"sfStars":6.4},
            "modifierValues":{"ss":-0.3,"fs":0.2,"sf":0.36}
            """))!;
        Assert.That(entry.Ranking, Is.EqualTo(MapRanking.Unranked));
        Assert.That(entry.LeaderboardId, Is.EqualTo("chart"));
        Assert.That(entry.BeatLeader!.Normal with { UnavailableFields = null }, Is.EqualTo(new BeatLeaderSkillRatings(5.36, 0, null, null)));
        Assert.That(entry.BeatLeader.Normal.UnavailableFields!["accRating"], Is.EqualTo(BeatLeaderRatingFieldState.Null));
        Assert.That(entry.BeatLeader.Normal.UnavailableFields!["passRating"], Is.EqualTo(BeatLeaderRatingFieldState.Invalid));
        Assert.That(entry.BeatLeader.SlowerSong?.Stars, Is.EqualTo(4.9));
        Assert.That(entry.BeatLeader.SlowerSong!.UnavailableFields!["ssTechRating"], Is.EqualTo(BeatLeaderRatingFieldState.Missing));
        Assert.That(entry.BeatLeader.FasterSong?.Stars, Is.EqualTo(5.7));
        Assert.That(entry.BeatLeader.SuperFastSong?.Stars, Is.EqualTo(6.4));
        Assert.That(entry.BeatLeader.ModifierValues!["ss"], Is.EqualTo(-0.3));
        var anonymous = RestRatingMetadataProvider.Parse(Key, Ratings("\"modifiersRating\":null"))!;
        Assert.That(anonymous.Difficulty, Is.Null);
        Assert.That(anonymous.BeatLeader!.SlowerSong, Is.Null);
    }

    [Test]
    public void PublicCacheRejectsAuthenticatedMetadata() => CoreTests.OwnerThread.Run(async () =>
    {
        var entry = RestRatingMetadataProvider.Parse(Key, Ratings("\"stars\":5.36"))! with { Authenticated = true };
        var cache = new RatingMetadataCache((_, _) => Task.FromResult<RatingMapMetadata?>(entry));
        Assert.That(await cache.ResolveAsync(Key, false, _ => Assert.Fail("Private display via public cache"), Token), Is.Null);
    });

    [Test]
    public void PrivateCacheEvictsOldestEntryAtCapacity() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.CreateAuthentication();
        auth.SetIdentity(Identity);
        await auth.EnsureAsync(Identity, RequestProof, false, Token);
        var first = await auth.ReadRatingsAsync(Key, false, Token);
        Assert.That(first?.Authenticated, Is.True);
        for (var index = 0; index < 128; index++)
        {
            server.Now += TimeSpan.FromMilliseconds(1);
            var key = Key with { Map = new(index.ToString("x40"), Key.Map.Difficulty, Key.Map.Mode) };
            Assert.That(await auth.ReadRatingsAsync(key, false, Token), Is.Not.Null);
        }
        Assert.That(await auth.ReadRatingsAsync(Key, false, Token), Is.Not.SameAs(first));
        Assert.That(server.Paths.Count(path => path.EndsWith(Key.Map.Hash + "/Expert/Standard", StringComparison.Ordinal)), Is.EqualTo(2));
    });

    [TestCase(false)]
    [TestCase(true)]
    public void NativeRatingsRequireAnEntitledMatchingChart(bool granted) => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server { NativeId = "other" };
        if (!granted) server.GrantRatings = "\"stars\":null";
        using var auth = server.CreateAuthentication();
        auth.SetIdentity(Identity);
        await auth.EnsureAsync(Identity, RequestProof, false, Token);
        Assert.That(await auth.ReadRatingsAsync(Key, false, Token), Is.Null);
        Assert.That(server.Paths.Count(path => path.StartsWith("GET /leaderboards/hash/")), Is.EqualTo(granted ? 1 : 0));
    });

    [Test]
    public void FollowingReadsTheVerifiedAccountAndUsesExplicitPostAndDelete() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.CreateAuthentication();
        auth.SetIdentity(Identity);
        await auth.EnsureAsync(Identity, RequestProof, false, Token);

        Assert.That(await auth.GetFollowingAsync(Identity, "42", Token), Is.False);
        Assert.That(await auth.ChangeFollowingAsync(Identity, "42", true, Token), Is.True);
        Assert.That(await auth.GetFollowingAsync(Identity, "42", Token), Is.True);
        Assert.That(await auth.ChangeFollowingAsync(Identity, "42", false, Token), Is.False);
        Assert.That(server.Paths.Skip(2), Is.EqualTo(new[]
        {
            "GET /user/modinterface", "GET /user/id", "POST /user/friend",
            "GET /user/modinterface", "GET /user/id", "DELETE /user/friend"
        }));
    });

    [Test]
    public void FollowingNeverWritesForSelfUnsafeTargetOrMismatchedSession() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.CreateAuthentication();
        auth.SetIdentity(Identity);
        await auth.EnsureAsync(Identity, RequestProof, false, Token);
        Assert.That(await auth.ChangeFollowingAsync(Identity, Identity, true, Token), Is.Null);
        Assert.That(await auth.ChangeFollowingAsync(Identity, "42&playerId=1", true, Token), Is.Null);
        Assert.That(await auth.ChangeFollowingAsync("999", "42", true, Token), Is.Null);
        server.UserBody = "999";
        Assert.That(await auth.ChangeFollowingAsync(Identity, "42", true, Token), Is.Null);
        Assert.That(auth.Ready, Is.False);
        Assert.That(server.Paths.Skip(2), Is.EqualTo(new[] { "GET /user/id" }));
    });

    private static string Ratings(string fields, string? hash = null) =>
        $$$"""{"id":"chart","song":{"hash":"{{{hash ?? Key.Map.Hash}}}"},"difficulty":{"id":42,"difficultyName":"Expert","modeName":"Standard","status":0,{{{fields}}}}}""";

    [Test]
    public void ShortRankingsUseTheVerifiedSessionAndOneRequest() => CoreTests.OwnerThread.Run(async () =>
    {
        var server = new Server();
        using var auth = server.CreateAuthentication();
        auth.SetIdentity(Identity);
        await auth.EnsureAsync(Identity, RequestProof, false, Token);
        var profile = new PlayerProfileSnapshot(RatingProvider.BeatLeader, Identity, PlayerProfileState.Available,
            DateTimeOffset.UtcNow, Country: "RU", GlobalRank: 4000, CountryRank: 20);
        var data = await auth.MiniRankingsAsync(profile, RankingModes.Default, Token);
        Assert.That(BeatLeaderProfileData.Rankings(data!, true).Friends, Is.Empty);
        Assert.That(await auth.MiniRankingsAsync(profile with { PlayerId = "99" }, RankingModes.Default, Token), Is.Null);
        Assert.That(server.Paths.Skip(2), Is.EqualTo(new[] { "GET /minirankings" }));
    });

    private sealed class Server
    {
        internal readonly List<string> Paths = new();
        internal readonly List<string> Agents = new();
        internal string? Form;
        internal int Disposals;
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        internal bool GiveCookie = true;
        internal bool Following;
        internal int SignInStatus = 200;
        internal int UserStatus = 200;
        internal int RatingStatus = 200;
        internal string UserBody = Identity;
        internal string GrantRatings = "\"stars\":5.36,\"modifierValues\":{\"no\":-0.2}";
        internal string NativeId = "chart";
        internal BeatLeaderAuthentication CreateAuthentication() =>
            new(_ => { }, cooldown => new(cooldown, cookies => new Handler(this, cookies)), () => Now);
    }

    private sealed class Handler(Server server, CookieContainer cookies) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            server.Paths.Add(request.Method + " " + uri.AbsolutePath);
            server.Agents.Add(request.Headers.UserAgent.ToString());
            if (uri.AbsolutePath == "/signin")
            {
                Assert.That(uri.GetLeftPart(UriPartial.Authority), Is.EqualTo("https://api.beatleader.com"));
                server.Form = await request.Content!.ReadAsStringAsync(token);
                if (server.GiveCookie) cookies.Add(uri, new Cookie("session", "synthetic", "/"));
                var result = new HttpResponseMessage((HttpStatusCode)server.SignInStatus);
                if (server.SignInStatus == 302) result.Headers.Location = new Uri("https://example.test/");
                return result;
            }
            if (uri.AbsolutePath == "/user/id")
                return new HttpResponseMessage((HttpStatusCode)server.UserStatus) { Content = new StringContent(server.UserBody) };
            if (uri.AbsolutePath == "/minirankings")
            {
                Assert.That(uri.Query, Is.EqualTo("?rank=4000&leaderboardContext=General&country=RU&countryRank=20&friends=true"));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"friends":[]}""") };
            }
            if (uri.AbsolutePath == "/user/modinterface")
            {
                var friends = server.Following ? new[] { "42" } : Array.Empty<string>();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Newtonsoft.Json.JsonConvert.SerializeObject(new { id = Identity, friends }))
                };
            }
            if (uri.AbsolutePath == "/user/friend")
            {
                Assert.That(uri.Query, Is.EqualTo("?playerId=42"));
                Assert.That(request.Method == HttpMethod.Post || request.Method == HttpMethod.Delete, Is.True);
                server.Following = request.Method == HttpMethod.Post;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (uri.AbsolutePath.StartsWith("/leaderboards/hash/", StringComparison.Ordinal))
            {
                var nativeHash = uri.AbsolutePath.Split('/')[3];
                var old = Newtonsoft.Json.Linq.JObject.Parse(Ratings("\"stars\":5.36", nativeHash));
                var chart = new Newtonsoft.Json.Linq.JObject
                {
                    ["id"] = server.NativeId,
                    ["difficulty"] = old["difficulty"]!.DeepClone()
                };
                old["leaderboards"] = new Newtonsoft.Json.Linq.JArray(chart);
                old.Remove("difficulty");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(old.ToString()) };
            }
            var hash = uri.AbsolutePath.Split('/').ElementAtOrDefault(2);
            return new HttpResponseMessage((HttpStatusCode)server.RatingStatus)
                { Content = new StringContent(Ratings(server.GrantRatings, hash)) };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) server.Disposals++;
            base.Dispose(disposing);
        }
    }
}
