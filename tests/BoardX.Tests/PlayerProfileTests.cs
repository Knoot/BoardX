using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using NUnit.Framework;
using Newtonsoft.Json.Linq;

namespace BoardX.Tests;

[TestFixture]
public sealed class PlayerProfileTests
{
    private const string Id = "76561198000000001";
    private const string Bl = """{"id":"76561198000000001","name":"Test","country":"US","rank":101,"countryRank":11,"pp":1200.25}""";
    private const string Ss = """{"id":76561198000000001,"name":"Test","country":"GB","stats":{"rank":202,"countryRank":22,"totalPP":2300.50,"realmId":2,"realmName":"PPv3"}}""";
    private const string OverallId = "b0000000-0000-0000-0000-000000000005";
    private const string As = """
        {"id":"76561198000000001","country":"jp","name":"Test","xpRanking":1,"xpCountryRanking":2,
         "statistics":[
           {"userId":"76561198000000001","categoryId":"other","ranking":4,"countryRanking":5,"ap":10},
           {"userId":"76561198000000001","categoryId":"b0000000-0000-0000-0000-000000000005",
            "ranking":303,"countryRanking":33,"ap":3400.75,"updatedAt":"2026-11-01T12:00:00Z"},
           {"userId":"76561198000000001","categoryId":"another","ranking":6,"countryRanking":7,"ap":20}
         ]}
        """;

    [Test]
    public void WrongRealmKeepsCountryWithoutImportingProfileMetrics()
    {
        var body = JObject.Parse(Ss);
        body["stats"]!["realmId"] = 1;
        var result = PlayerProfileService.Parse(RatingProvider.ScoreSaber, Id, body.ToString(), default);
        Assert.That(result.Country, Is.EqualTo("GB"));
        Assert.That(result.ContextId, Is.Null);
        Assert.That(result.GlobalRank, Is.Null);
        Assert.That(result.CountryRank, Is.Null);
        Assert.That(result.Total, Is.Null);
    }

    [TestCase(RatingProvider.BeatLeader, Bl, 101, 11, 1200.25, "General", null)]
    [TestCase(RatingProvider.ScoreSaber, Ss, 202, 22, 2300.50, "PPv3", "2")]
    [TestCase(RatingProvider.AccSaberReloaded, As, 303, 33, 3400.75, "Overall", OverallId)]
    public void ReadsProviderMetrics(RatingProvider provider, string json, int rank, int countryRank, double total,
        string context, string? contextId)
    {
        var actual = PlayerProfileService.Parse(provider, Id, json, DateTimeOffset.UtcNow);
        Assert.Multiple(() =>
        {
            Assert.That(actual.State, Is.EqualTo(PlayerProfileState.Available));
            Assert.That(actual.GlobalRank, Is.EqualTo(rank));
            Assert.That(actual.CountryRank, Is.EqualTo(countryRank));
            Assert.That(actual.Total, Is.EqualTo(total));
            Assert.That(actual.Context, Is.EqualTo(context));
            Assert.That(actual.ContextId, Is.EqualTo(contextId));
            if (provider == RatingProvider.AccSaberReloaded)
            {
                Assert.That(actual.UpdatedAt, Is.EqualTo(DateTimeOffset.Parse("2026-11-01T12:00:00Z")));
                Assert.That(actual.Country, Is.EqualTo("JP"));
                Assert.That(actual.Details, Is.Null);
            }
        });
    }

    [TestCase(null)]
    [TestCase("ZZ")]
    public void AccSaberKeepsCountryRankWithoutValidCountry(string? country)
    {
        var root = JObject.Parse(As);
        if (country == null) root.Remove("country");
        else root["country"] = country;
        var profile = PlayerProfileService.Parse(RatingProvider.AccSaberReloaded, Id, root.ToString(), DateTimeOffset.UtcNow);
        Assert.That(profile.Country, Is.Null);
        Assert.That(profile.CountryRank, Is.EqualTo(33));
    }

    [TestCase("missing overall")]
    [TestCase("missing metrics")]
    [TestCase("foreign statistics")]
    public void AccSaberKeepsCountryWithoutUsableOverallMetrics(string scenario)
    {
        var root = JObject.Parse(As);
        var overall = (JObject)root["statistics"]![1]!;
        if (scenario == "missing overall") overall.Remove();
        else if (scenario == "foreign statistics") overall["userId"] = "76561198000000002";
        else
        {
            overall.Remove("ranking");
            overall["countryRanking"] = JValue.CreateNull();
            overall.Remove("ap");
        }

        var profile = PlayerProfileService.Parse(RatingProvider.AccSaberReloaded, Id, root.ToString(), DateTimeOffset.UtcNow);
        Assert.Multiple(() =>
        {
            Assert.That(profile.State, Is.EqualTo(PlayerProfileState.Available));
            Assert.That(profile.Country, Is.EqualTo("JP"));
            Assert.That(profile.GlobalRank, Is.Null);
            Assert.That(profile.CountryRank, Is.Null);
            Assert.That(profile.Total, Is.Null);
            Assert.That(profile.ContextId, Is.EqualTo(scenario == "missing metrics" ? OverallId : null));
        });
    }

    [Test]
    public void BeatLeaderSkillPpUsesOptionalNumericFieldsFromGeneralProfile()
    {
        var json = JObject.Parse(Bl);
        json["techPp"] = 340.25;
        json["accPp"] = 0;
        json["passPp"] = JValue.CreateNull();
        var profile = PlayerProfileService.Parse(RatingProvider.BeatLeader, Id, json.ToString(), DateTimeOffset.UtcNow);
        Assert.That(profile.Context, Is.EqualTo("General"));
        Assert.That(profile.TechPp, Is.EqualTo(340.25));
        Assert.That(profile.AccPp, Is.Zero);
        Assert.That(profile.PassPp, Is.Null);
        json["techPp"] = "340.25";
        json["passPp"] = -1;
        profile = PlayerProfileService.Parse(RatingProvider.BeatLeader, Id, json.ToString(), DateTimeOffset.UtcNow);
        Assert.That(profile.TechPp, Is.Null);
        Assert.That(profile.PassPp, Is.Null);
    }

    [TestCase("false", true)]
    [TestCase("true", false)]
    [TestCase("null", false)]
    [TestCase("\"false\"", false)]
    public async Task BeatLeaderGlobalAdmissionUsesOnlyReadyCurrentProfile(string flag, bool allowed)
    {
        var now = DateTimeOffset.UtcNow;
        var at = now;
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = JObject.Parse(Bl);
        body["profileSettings"] = new JObject { ["showBots"] = JToken.Parse(flag) };
        var calls = 0;
        using var client = new HttpClient(new Handler(async (_, token) =>
        {
            if (++calls > 1)
            {
                entered.SetResult(true);
                await release.Task.WaitAsync(token);
            }
            return Response(body.ToString());
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => now);
        profiles.SetAccount(Id);
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer(Id), Is.False);
        Assert.That(calls, Is.Zero);
        await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Open, default);
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer(Id), Is.EqualTo(allowed));
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer("wrong"), Is.False);
        now = at.AddTicks(-1);
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer(Id), Is.False);
        now = at.AddSeconds(299);
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer(Id), Is.EqualTo(allowed));
        now = at.AddSeconds(300);
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer(Id), Is.False);
        now = at.AddSeconds(15);
        var refresh = profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Refresh, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(profiles.Peek(RatingProvider.BeatLeader, Id)?.State, Is.EqualTo(PlayerProfileState.Available));
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer(Id), Is.False);
        release.SetResult(true);
        await refresh;
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer(Id), Is.EqualTo(allowed));
        profiles.MarkAfterPlay(Id);
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer(Id), Is.False);
        profiles.SetAccount("other");
        profiles.SetAccount(Id);
        Assert.That(profiles.CanUseBeatLeaderGlobalPlayer(Id), Is.False);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public void ExactIdentityAndNullableMetrics()
    {
        var now = DateTimeOffset.UtcNow;
        var zero = PlayerProfileService.Parse(RatingProvider.BeatLeader, Id,
            """{"id":76561198000000001,"rank":0,"countryRank":null,"pp":0.0}""", now);
        var invalid = PlayerProfileService.Parse(RatingProvider.BeatLeader, Id,
            """{"id":"76561198000000001","rank":-1,"countryRank":"10","pp":"NaN"}""", now);
        var mismatch = PlayerProfileService.Parse(RatingProvider.AccSaberReloaded, Id,
            As.Replace(Id, "76561198000000002"), now);
        Assert.Multiple(() =>
        {
            Assert.That(zero.GlobalRank, Is.Zero);
            Assert.That(zero.CountryRank, Is.Null);
            Assert.That(zero.Total, Is.Zero);
            Assert.That(invalid.GlobalRank, Is.Null);
            Assert.That(invalid.CountryRank, Is.Null);
            Assert.That(invalid.Total, Is.Null);
            Assert.That(mismatch.State, Is.EqualTo(PlayerProfileState.IdentityMismatch));
        });
    }

    [TestCase(RatingProvider.ScoreSaber, Ss, "?realmId=2", "GB")]
    [TestCase(RatingProvider.BeatLeader, Bl, "?stats=false", "US")]
    [TestCase(RatingProvider.AccSaberReloaded, As, "?statistics=true", "JP")]
    public async Task ExpiredProfileStillResolvesCountryAndRefreshPreservesLastGoodData(
        RatingProvider provider, string json, string query, string country)
    {
        var time = DateTimeOffset.UtcNow;
        var calls = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            Assert.That(request.RequestUri!.Query, Is.EqualTo(query));
            return Task.FromResult(++calls == 1 ? Response(json) : Response("", HttpStatusCode.TooManyRequests));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => time);
        profiles.SetAccount(Id);
        var original = await profiles.GetAsync(provider, Id, PlayerProfileRequest.Open, default);
        await profiles.GetAsync(provider, Id, PlayerProfileRequest.Refresh, default);
        Assert.That(calls, Is.EqualTo(1));
        time = time.AddMinutes(6);
        var stale = await profiles.GetAsync(provider, Id, PlayerProfileRequest.Country, default);
        Assert.That(stale.Country, Is.EqualTo(country));
        Assert.That(stale.State, Is.EqualTo(PlayerProfileState.Stale));
        Assert.That(calls, Is.EqualTo(1));
        var refreshed = await profiles.GetAsync(provider, Id, PlayerProfileRequest.Open, default);
        Assert.That(refreshed, Is.EqualTo(original with { State = PlayerProfileState.Stale }));
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task NotFoundIsCachedAndOtherProvidersRemainIndependent()
    {
        var time = DateTimeOffset.UtcNow;
        var calls = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            calls++;
            return Task.FromResult(request.RequestUri!.Host == "scoresaber.com"
                ? Response(Ss) : Response("", HttpStatusCode.NotFound));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => time);
        profiles.SetAccount(Id);
        Assert.That((await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Open, default)).State,
            Is.EqualTo(PlayerProfileState.NotFound));
        await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Country, default);
        Assert.That((await profiles.GetAsync(RatingProvider.ScoreSaber, Id, PlayerProfileRequest.Open, default)).Country,
            Is.EqualTo("GB"));
        Assert.That(calls, Is.EqualTo(2));
        time = time.AddMinutes(2);
        await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Open, default);
        Assert.That(calls, Is.EqualTo(3));
    }

    [Test]
    public async Task CallerCancellationKeepsSharedRequestAlive()
    {
        var calls = 0;
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Handler((_, _) => { calls++; return response.Task; }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport);
        profiles.SetAccount(Id);
        using var cancelled = new CancellationTokenSource();
        var ui = profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Open, cancelled.Token);
        var scope = profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Country, default);
        cancelled.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await ui);
        response.SetResult(Response(Bl));
        Assert.That((await scope).Country, Is.EqualTo("US"));
        Assert.That(calls, Is.EqualTo(1));
        await profiles.DrainAsync();
    }

    [Test]
    public async Task OldAccountCannotPublishAfterReplacement()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Handler((_, _) => response.Task));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport);
        profiles.SetAccount(Id);
        var previous = profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Open, default);
        profiles.SetAccount("next");
        response.SetResult(Response(Bl));
        Assert.CatchAsync<OperationCanceledException>(async () => await previous);
        await profiles.DrainAsync();
        Assert.That(profiles.Peek(RatingProvider.BeatLeader, Id), Is.Null);
        Assert.That(profiles.Peek(RatingProvider.BeatLeader, "next"), Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task TimeoutAndMalformedJsonAreErrors(bool timeout)
    {
        using var client = new HttpClient(new Handler((_, _) => timeout
            ? Task.FromException<HttpResponseMessage>(new TaskCanceledException()) : Task.FromResult(Response("{"))));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport);
        profiles.SetAccount(Id);
        var snapshot = await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Open, default);
        Assert.That(snapshot.State, Is.EqualTo(PlayerProfileState.Error));
        Assert.That(snapshot.Total, Is.Null);
    }

    [Test]
    public async Task CountryUsesItsProviderSnapshotWithoutAdditionalRequestsAfterTtl()
    {
        var time = DateTimeOffset.UtcNow;
        var calls = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            calls++;
            return Task.FromResult(Response(request.RequestUri!.Host switch
            {
                "scoresaber.com" => Ss,
                "api.accsaber.com" => As,
                _ => Bl
            }));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => time);
        var resolver = new ScopeResolver(profiles, new Local());
        var map = new MapContext(new string('A', 40), "Expert", "Standard");
        var national = new LeaderboardQuery(RatingProvider.BeatLeader, map, 1, LeaderboardScope.Country);
        var nationalSs = new LeaderboardQuery(RatingProvider.ScoreSaber, map, 1, LeaderboardScope.Country);
        Assert.That((await resolver.ResolveAsync(national, default)).Country, Is.EqualTo("US"));
        Assert.That((await resolver.ResolveAsync(nationalSs, default)).Country, Is.EqualTo("GB"));
        var asProfile = await profiles.GetAsync(RatingProvider.AccSaberReloaded, Id, PlayerProfileRequest.Open, default);
        Assert.That(asProfile.Country, Is.EqualTo("JP"));
        time = time.AddMinutes(9);
        Assert.That((await resolver.ResolveAsync(national, default)).Country, Is.EqualTo("US"));
        Assert.That((await resolver.ResolveAsync(nationalSs, default)).Country, Is.EqualTo("GB"));
        Assert.That(calls, Is.EqualTo(3));
    }

    [TestCase(false, 6)]
    [TestCase(true, 4)]
    public async Task ResearchUsesBoundedSlotsAndKeepsProductionCacheSeparate(bool delayedMenu, int expected)
    {
        var origin = DateTimeOffset.UtcNow;
        var time = delayedMenu ? origin.AddSeconds(12) : origin;
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) => { calls++; return Task.FromResult(Response(Bl)); }));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var journal = new DiagnosticJournal(path, "0.17.0", "1.40.8") { Mode = BoardRunMode.Normal };
        using var transport = new LeaderboardHttpTransport(client, journal: journal);
        var profiles = new PlayerProfileService(transport, journal, () => time);
        profiles.SetAccount(Id);
        var baseline = PlayerProfileService.Parse(RatingProvider.BeatLeader, Id, Bl, origin.AddMinutes(-1));
        var probe = new ProfileUpdateLatencyProbe(profiles, journal, () => time,
            (duration, _) => { time += duration; return Task.CompletedTask; });
        try
        {
            await probe.RunAsync(Id, origin, new PlayerProfileSnapshot?[] { baseline, null, null }, () => true, default);
            Assert.That(calls, Is.EqualTo(expected));
            Assert.That(time - origin, Is.LessThan(TimeSpan.FromSeconds(120)));
            Assert.That(profiles.Peek(RatingProvider.BeatLeader, Id), Is.Null);
        }
        finally
        {
            await journal.FinishAsync();
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }

    private sealed class Local : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken token)
            => Task.FromResult<PlayerIdentity?>(new PlayerIdentity("Platform", Id, "steam", Id));
    }

    [TestCase("missing", "US")]
    [TestCase("invalid", "US")]
    [TestCase("same", "US")]
    [TestCase("changed", "GB")]
    [TestCase("404", null)]
    [TestCase("mismatch", null)]
    [TestCase("timeout", "US")]
    public async Task CountryTracksConfirmedProviderState(string change, string? expected)
    {
        var now = DateTimeOffset.UtcNow;
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) =>
        {
            if (++calls == 1) return Task.FromResult(Response(Bl));
            return change switch
            {
                "missing" => Task.FromResult(Response(Bl.Replace("\"country\":\"US\",", ""))),
                "invalid" => Task.FromResult(Response(Bl.Replace("US", "ZZ"))),
                "changed" => Task.FromResult(Response(Bl.Replace("US", "GB"))),
                "404" => Task.FromResult(Response("", HttpStatusCode.NotFound)),
                "mismatch" => Task.FromResult(Response(Bl.Replace(Id, "2"))),
                "timeout" => Task.FromException<HttpResponseMessage>(new TaskCanceledException()),
                _ => Task.FromResult(Response(Bl))
            };
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => now);
        var resolver = new ScopeResolver(profiles, new Local());
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, new MapContext(new string('A', 40), "Expert", "Standard"),
            1, LeaderboardScope.Country);
        var old = await resolver.ResolveAsync(query, default);
        Assert.That(old.Country, Is.EqualTo("US"));
        now = now.AddSeconds(10);
        await profiles.GetAsync(query.Provider, Id, PlayerProfileRequest.Refresh, default);
        Assert.That((await resolver.ResolveAsync(old, default)).Country, Is.EqualTo(expected));
        Assert.That(calls, Is.EqualTo(2));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PostPlayIsDeferredAndRefreshCanSatisfyIt(bool manual)
    {
        var now = DateTimeOffset.UtcNow;
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(Response(++calls == 1 ? Bl : Bl.Replace("101", "102")))));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => now);
        var provider = RatingProvider.BeatLeader;
        profiles.SetAccount(Id);
        await profiles.GetAsync(provider, Id, PlayerProfileRequest.Open, default);
        profiles.MarkAfterPlay(Id);
        now = now.AddSeconds(9);
        Assert.That((await profiles.GetAsync(provider, Id, PlayerProfileRequest.Open, default)).GlobalRank, Is.EqualTo(101));
        Assert.That(calls, Is.EqualTo(1));
        now = now.AddSeconds(manual ? 1 : 21);
        Assert.That((await profiles.GetAsync(provider, Id, manual ? PlayerProfileRequest.Refresh : PlayerProfileRequest.Open, default))
            .GlobalRank, Is.EqualTo(102));
        now = now.AddSeconds(30);
        await profiles.GetAsync(provider, Id, PlayerProfileRequest.Open, default);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task SentCancellationConsumesRefreshIntervalWithoutCreatingSnapshot()
    {
        var now = DateTimeOffset.UtcNow;
        var calls = 0;
        var sent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Handler(async (_, token) =>
        {
            if (++calls == 1)
            {
                sent.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            }
            return Response(Bl);
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => now);
        profiles.SetAccount(Id);
        using var cancellation = new CancellationTokenSource();
        var first = profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Refresh, cancellation.Token);
        await sent.Task;
        cancellation.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await first);
        await profiles.DrainAsync();
        Assert.That(profiles.Peek(RatingProvider.BeatLeader, Id), Is.Null);
        await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Refresh, default);
        Assert.That(calls, Is.EqualTo(1));
        now = now.AddSeconds(10);
        await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Refresh, default);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task CancelledQueuedRefreshDoesNotConsumeInterval()
    {
        var blocked = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) => ++calls == 1 ? blocked.Task : Task.FromResult(Response(Bl))));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport);
        profiles.SetAccount(Id);
        var provider = RatingProvider.BeatLeader;
        var primary = transport.GetAsync(provider, "https://example.invalid/primary", default);
        using var cancellation = new CancellationTokenSource();
        var queued = profiles.GetAsync(provider, Id, PlayerProfileRequest.Refresh, cancellation.Token);
        cancellation.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await queued);
        await profiles.DrainAsync();
        blocked.SetResult(Response("{}"));
        await primary;
        Assert.That((await profiles.GetAsync(provider, Id, PlayerProfileRequest.Refresh, default)).State,
            Is.EqualTo(PlayerProfileState.Available));
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task PostPlayRateLimitPreservesDataAndPendingWithoutExtraGet()
    {
        var now = DateTimeOffset.UtcNow;
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) =>
        {
            var reply = ++calls == 1 ? Response(Bl) : Response("", HttpStatusCode.TooManyRequests);
            if (calls > 1) reply.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return Task.FromResult(reply);
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => now);
        profiles.SetAccount(Id);
        var provider = RatingProvider.BeatLeader;
        var first = await profiles.GetAsync(provider, Id, PlayerProfileRequest.Open, default);
        profiles.MarkAfterPlay(Id);
        now = now.AddSeconds(30);
        var rejected = await profiles.GetAsync(provider, Id, PlayerProfileRequest.Open, default);
        Assert.That(rejected, Is.EqualTo(first with { State = PlayerProfileState.Stale }));
        now = now.AddSeconds(30);
        Assert.That(await profiles.GetAsync(provider, Id, PlayerProfileRequest.Open, default), Is.EqualTo(rejected));
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public void OlderIdentityResolutionCannotRestorePreviousAccount()
    {
        using var client = new HttpClient();
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport);
        profiles.SetAccount(Id);
        var revision = profiles.AccountRevision;
        profiles.SetAccount("new");
        Assert.That(profiles.TrySetAccount(Id, revision), Is.False);
        Assert.That(profiles.TrySetAccount("new", revision), Is.True);
    }

    [TestCase(false, 6)]
    [TestCase(true, 0)]
    public async Task ProbeKeepsSessionWhenFirstMeasurementIsInterrupted(bool noBaseline, int expected)
    {
        var origin = DateTimeOffset.UtcNow;
        var now = origin;
        var calls = 0;
        CancellationTokenSource? slot = null;
        using var client = new HttpClient(new Handler((_, token) =>
        {
            if (++calls == 1)
            {
                slot!.Cancel();
                return Task.FromCanceled<HttpResponseMessage>(token);
            }
            return Task.FromResult(Response(Bl));
        }));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var journal = new DiagnosticJournal(path, "0.17.1", "1.40.8") { Mode = BoardRunMode.Normal };
        using var transport = new LeaderboardHttpTransport(client, journal: journal);
        var profiles = new PlayerProfileService(transport, journal, () => now);
        profiles.SetAccount(Id);
        var probe = new ProfileUpdateLatencyProbe(profiles, journal, () => now,
            (duration, _) => { now += duration; return Task.CompletedTask; });
        try
        {
            var baseline = noBaseline ? null : PlayerProfileService.Parse(RatingProvider.BeatLeader, Id, Bl, origin.AddSeconds(-1));
            await probe.RunAsync(Id, origin, new[] { baseline, null, null }, () => true, default, current => slot = current);
            await journal.FinishAsync();
            Assert.That(calls, Is.EqualTo(expected));
            var records = Directory.GetFiles(path, "*.jsonl").SelectMany(File.ReadLines).Select(JObject.Parse).ToArray();
            var probeRecords = records.Where(record => (string?)record["kind"] == "profileLatencyProbe").ToArray();
            Assert.That(probeRecords.Select(record => (string?)record["data"]?["session"]).Distinct().Count(), Is.EqualTo(1));
            Assert.That(probeRecords.Count(record => (string?)record["detail"] == "sampleSkipped"), Is.EqualTo(noBaseline ? 0 : 1));
            var http = records.Where(record => (string?)record["kind"] == "http").ToArray();
            Assert.That(http.Length, Is.EqualTo(expected));
            if (!noBaseline)
            {
                Assert.That(http[0]["data"]?["sentAt"]?.Type, Is.Not.EqualTo(JTokenType.Null));
                Assert.That(http[0]["data"]?["receivedAt"]?.Type, Is.EqualTo(JTokenType.Null));
                Assert.That(http[1]["data"]?["receivedAt"]?.Type, Is.Not.EqualTo(JTokenType.Null));
                Assert.That((string?)http[0]["data"]?["outcome"], Is.EqualTo("cancelled"));
            }
        }
        finally
        {
            await journal.FinishAsync();
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }

    private static HttpResponseMessage Response(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => send(request, token);
    }
}
