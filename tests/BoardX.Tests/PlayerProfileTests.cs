using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

[TestFixture]
public sealed class PlayerProfileTests
{
    private const string Id = "76561198000000001";
    private const string Bl = """{"id":"76561198000000001","name":"Test","country":"US","rank":101,"countryRank":11,"pp":1200.25}""";
    private const string Ss = """{"id":76561198000000001,"name":"Test","country":"GB","stats":{"rank":202,"countryRank":22,"totalPP":2300.50,"realmId":7,"realmName":"Standard"}}""";
    private const string As = """{"userId":"76561198000000001","categoryId":"example","ranking":303,"countryRanking":33,"ap":3400.75,"updatedAt":"2026-11-01T12:00:00Z"}""";

    [TestCase(RatingProvider.BeatLeader, Bl, 101, 11, 1200.25, "General", null)]
    [TestCase(RatingProvider.ScoreSaber, Ss, 202, 22, 2300.50, "Standard", "7")]
    [TestCase(RatingProvider.AccSaberReloaded, As, 303, 33, 3400.75, "Overall", "example")]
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
                Assert.That(actual.UpdatedAt, Is.EqualTo(DateTimeOffset.Parse("2026-11-01T12:00:00Z")));
        });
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

    [Test]
    public async Task ExpiredProfileStillResolvesCountryAndRefreshPreservesLastGoodData()
    {
        var time = DateTimeOffset.UtcNow;
        var calls = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            Assert.That(request.RequestUri!.Query, Is.EqualTo("?stats=false"));
            return Task.FromResult(++calls == 1 ? Response(Bl) : Response("", HttpStatusCode.TooManyRequests));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => time);
        profiles.SetAccount(Id);
        var original = await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Open, default);
        await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Refresh, default);
        Assert.That(calls, Is.EqualTo(1));
        time = time.AddMinutes(6);
        var stale = await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Country, default);
        Assert.That(stale.Country, Is.EqualTo("US"));
        Assert.That(stale.State, Is.EqualTo(PlayerProfileState.Stale));
        Assert.That(calls, Is.EqualTo(1));
        var refreshed = await profiles.GetAsync(RatingProvider.BeatLeader, Id, PlayerProfileRequest.Open, default);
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
            return Task.FromResult(Response(request.RequestUri!.Host == "scoresaber.com" ? Ss : Bl));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var profiles = new PlayerProfileService(transport, clock: () => time);
        var resolver = new ScopeResolver(profiles, new Local());
        var map = new MapContext(new string('A', 40), "Expert", "Standard");
        var national = new LeaderboardQuery(RatingProvider.BeatLeader, map, 1, LeaderboardScope.Country);
        var nationalSs = new LeaderboardQuery(RatingProvider.ScoreSaber, map, 1, LeaderboardScope.Country);
        Assert.That((await resolver.ResolveAsync(national, default)).Country, Is.EqualTo("US"));
        Assert.That((await resolver.ResolveAsync(nationalSs, default)).Country, Is.EqualTo("GB"));
        time = time.AddMinutes(9);
        Assert.That((await resolver.ResolveAsync(national, default)).Country, Is.EqualTo("US"));
        Assert.That((await resolver.ResolveAsync(nationalSs, default)).Country, Is.EqualTo("GB"));
        Assert.That(calls, Is.EqualTo(2));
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

    private static HttpResponseMessage Response(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => send(request, token);
    }
}
