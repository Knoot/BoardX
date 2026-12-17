using System.Net;
using System.Net.Http;
using BoardX.Core;
using Newtonsoft.Json;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class PrestigeTests
{
    private const string Steam = "76561198000000001";
    private const string Icon = "https://cdn.assets.beatleader.com/xp_prestiege_p0full.png";
    private const string Catalog = """[{"id":1,"level":0,"smallIcon":"https://cdn.assets.beatleader.com/xp_prestiege_p0min.png","bigIcon":"https://cdn.assets.beatleader.com/xp_prestiege_p0full.png","color":"#838383","prestigeAnimationLink":"https://cdn.assets.beatleader.com/prestige_animation_0_to_1.json"}]""";
    private static readonly PrestigeSettings Enabled = new(true, true, true);

    [Test]
    public void PreviousConfigurationGetsEnabledDefaultsAndKeepsSavedChoices()
    {
        var config = JsonConvert.DeserializeObject<BoardConfig>("""{"ShowAvatar":false,"ShowScore":true,"PrimaryLeaderboard":"SS"}""")!;
        Assert.That(config.Prestige, Is.EqualTo(Enabled));
        Assert.That((config.ShowAvatar, config.ShowScore, config.PrimaryLeaderboard), Is.EqualTo((false, true, "SS")));
        config.ShowExperienceBar = false;
        config.ShowPrestige = false;
        var saved = JsonConvert.DeserializeObject<BoardConfig>(JsonConvert.SerializeObject(config))!;
        Assert.That(saved.Prestige, Is.EqualTo(new PrestigeSettings(false, false, true)));
        saved.ShowPrestige = true;
        Assert.That(saved.Prestige.ExperienceVisible, Is.False);
        Assert.That(saved.Prestige.DetailsVisible, Is.True);
    }

    [TestCase("""{"prestige":0,"level":0,"experience":0}""", 0, 0, 0)]
    [TestCase("""{"prestige":2,"level":47,"experience":2500}""", 2, 47, 2500)]
    [TestCase("""{}""", null, null, null)]
    [TestCase("""{"prestige":null,"level":null,"experience":null}""", null, null, null)]
    [TestCase("""{"prestige":"0","level":0.0,"experience":false}""", null, null, null)]
    [TestCase("""{"prestige":-1,"level":-1,"experience":-1}""", null, null, null)]
    [TestCase("""{"prestige":11,"level":101,"experience":2147483648}""", null, null, null)]
    public void ProgressionParsing(string json, int? prestige, int? level, int? xp)
    {
        var profile = ScoreJson.Profile(ScoreJson.Read(json), RatingProvider.BeatLeader);
        Assert.That((profile?.Prestige, profile?.Level, profile?.Experience), Is.EqualTo((prestige, level, xp)));
    }

    [TestCase(0, 0, 0, 500, 1, 0f)]
    [TestCase(2, 47, 2500, 4104, 48, .6091618f)]
    [TestCase(2, 47, 4104, 4104, 48, 1f)]
    [TestCase(2, 47, 9000, 4104, 48, 1f)]
    [TestCase(0, 99, 5449, 5450, 100, .9998165f)]
    [TestCase(0, 100, 0, 5500, 100, 1f)]
    [TestCase(10, 100, 0, 34055, 100, 1f)]
    [TestCase(5, 12, 0, 2737, 13, 0f)]
    [TestCase(7, 12, 3941, 3941, 13, 1f)]
    [TestCase(9, 36, 0, 11867, 37, 0f)]
    [TestCase(10, 59, 0, 21361, 60, 0f)]
    public void ExperienceMatchesClientThreshold(int prestige, int level, int xp, int required, int next, float fill)
    {
        var progress = PrestigeProgress.From(new ScoreProfile(null, []) { Prestige = prestige, Level = level, Experience = xp });
        Assert.That(progress, Is.Not.Null);
        Assert.That(progress!.Value.Required, Is.EqualTo(required));
        Assert.That(progress.Value.NextLevel, Is.EqualTo(next));
        Assert.That(progress.Value.Fill, Is.EqualTo(fill).Within(.00001));
        Assert.That(progress.Value.Remaining, Is.EqualTo(Math.Max(0, required - xp)));
    }

    [Test]
    public void OwnProfileFixturePreservesProgressionAndChecksId()
    {
        var json = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "prestige-live-player.json"));
        var good = PlayerProfileService.Parse(RatingProvider.BeatLeader, Steam, json, DateTimeOffset.UtcNow);
        var other = PlayerProfileService.Parse(RatingProvider.BeatLeader, Steam + "1", json, DateTimeOffset.UtcNow);
        Assert.That((good.Details?.Prestige, good.Details?.Level, good.Details?.Experience), Is.EqualTo((10, 79, 6953)));
        Assert.That(other.State, Is.EqualTo(PlayerProfileState.IdentityMismatch));
        Assert.That(other.Details, Is.Null);
        Assert.That(PrestigeProgress.From(good.Details! with { Experience = null }), Is.Null);
    }

    [TestCase(false, false, false)]
    [TestCase(false, false, true)]
    [TestCase(false, true, false)]
    [TestCase(false, true, true)]
    [TestCase(true, false, false)]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, true, true)]
    public void GlobalControlsBothConsumers(bool global, bool experience, bool details)
    {
        var settings = new PrestigeSettings(global, experience, details);
        Assert.That(settings.ExperienceVisible, Is.EqualTo(global && experience));
        Assert.That(settings.DetailsVisible, Is.EqualTo(global && details));
        Assert.That(settings with { ShowPrestige = true }, Is.EqualTo(new PrestigeSettings(true, experience, details)));
    }

    [Test]
    public async Task DetailsUsesKnownDataAndGatesAdditionalRequests()
    {
        using var handler = new Handler((_, _) => throw new InvalidOperationException("Unexpected HTTP"));
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var service = new PrestigeService(transport);
        var local = new PlayerProfileSnapshot(RatingProvider.BeatLeader, Steam, PlayerProfileState.Stale, DateTimeOffset.UtcNow,
            Details: new ScoreProfile(null, []) { Prestige = 3, Platform = "steam" });
        var bl = Score(RatingProvider.BeatLeader) with { Profile = new ScoreProfile(null, []) { Prestige = 0 } };
        var ss = Score(RatingProvider.ScoreSaber);
        Assert.That(await service.GetDetailsAsync(bl, local, null, Enabled, default), Is.Zero);
        Assert.That(await service.GetDetailsAsync(ss, local, null, Enabled, default), Is.EqualTo(3));
        var other = new SecondaryScore(new SecondaryQuery(RatingProvider.BeatLeader, ss.Map, Steam),
            new PlayerIdentity("BeatLeader", Steam, "steam"), "2", 1, .5, null, null, null,
            profile: new ScoreProfile(null, []) { Prestige = 5 });
        Assert.That(await service.GetDetailsAsync(ss, local, other, Enabled, default), Is.EqualTo(3));
        Assert.That(await service.GetDetailsAsync(ss, null, other, Enabled, default), Is.EqualTo(5));
        Assert.That(await service.GetDetailsAsync(ss with { PlayerId = "12345678901234567" }, null, null, Enabled, default), Is.Null);
        Assert.That(await service.GetDetailsAsync(ss with { Platform = "oculus" }, local, null, Enabled, default), Is.Null);
        Assert.That(await service.GetDetailsAsync(ss, null, null, Enabled with { ShowPrestige = false }, default), Is.Null);
        Assert.That(await service.GetDetailsAsync(ss, null, null, Enabled with { ShowDetails = false }, default), Is.Null);
        Assert.That(handler.Requests, Is.Zero);
    }

    [TestCase(Steam, "steam", 0)]
    [TestCase(Steam, "oculus", null)]
    [TestCase(Steam, null, null)]
    [TestCase("76561198000000002", "steam", null)]
    public async Task ForeignProfileChecksIdentityAndCachesResult(string id, string? platform, int? value)
    {
        var time = DateTimeOffset.UtcNow;
        using var handler = new Handler((request, _) =>
        {
            Assert.That(request.RequestUri!.AbsolutePath, Is.EqualTo("/player/" + Steam));
            Assert.That(request.RequestUri.Query, Is.EqualTo("?stats=false"));
            return Task.FromResult(Response($$"""{"id":"{{id}}","platform":{{JsonConvert.SerializeObject(platform)}},"prestige":0}"""));
        });
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var service = new PrestigeService(transport, clock: () => time);
        var score = Score(RatingProvider.ScoreSaber);
        Assert.That(await service.GetDetailsAsync(score, null, null, Enabled, default), Is.EqualTo(value));
        Assert.That(await service.GetDetailsAsync(score, null, null, Enabled, default), Is.EqualTo(value));
        Assert.That(handler.Requests, Is.EqualTo(1));
        time += TimeSpan.FromMinutes(6);
        Assert.That(await service.GetDetailsAsync(score, null, null, Enabled, default), Is.EqualTo(value));
        Assert.That(handler.Requests, Is.EqualTo(2));
    }

    [Test]
    public async Task CatalogCoalescesConsumersAndRetainsLastGoodCatalogAfterError()
    {
        var time = DateTimeOffset.UtcNow;
        var block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestVersion = 0;
        using var handler = new Handler(async (request, token) =>
        {
            Assert.That(request.RequestUri!.AbsolutePath, Is.EqualTo("/experience/levels"));
            await block.Task.WaitAsync(token);
            return Response(requestVersion++ == 0 ? Catalog : "invalid");
        });
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var service = new PrestigeService(transport, clock: () => time);
        using var abandoned = new CancellationTokenSource();
        var first = service.GetIconAsync(0, abandoned.Token);
        var second = service.GetIconAsync(0, default);
        abandoned.Cancel();
        block.SetResult();
        Assert.That(async () => await first, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(await second, Is.EqualTo(Icon));
        Assert.That(await service.GetIconAsync(1, default), Is.Null);
        Assert.That(await service.GetIconAsync(11, default), Is.Null);
        Assert.That(handler.Requests, Is.EqualTo(1));
        time += TimeSpan.FromHours(25);
        Assert.That(await service.GetIconAsync(0, default), Is.EqualTo(Icon));
        Assert.That(await service.GetIconAsync(0, default), Is.EqualTo(Icon));
        Assert.That(handler.Requests, Is.EqualTo(2));
    }

    [Test]
    public async Task LastConsumerCancelsAndLateResponseCannotPopulateCache()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revision = 0;
        using var handler = new Handler(async (_, token) =>
        {
            if (Interlocked.Increment(ref revision) == 1)
            {
                using var registration = token.Register(() => stopped.TrySetResult());
                started.TrySetResult();
                await release.Task;
                return Response(Catalog);
            }
            return Response(Catalog.Replace("p0full", "p0new"));
        });
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var service = new PrestigeService(transport);
        using var owner = new CancellationTokenSource();
        var request = service.GetIconAsync(0, owner.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        owner.Cancel();
        try { await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { release.TrySetResult(); }
        Assert.That(async () => await request, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(await service.GetIconAsync(0, default), Is.EqualTo(Icon.Replace("p0full", "p0new")));
        Assert.That(handler.Requests, Is.EqualTo(2));
    }

    [Test]
    public void CatalogRejectsAmbiguousLevelsAndInvalidUrls()
    {
        var json = Catalog.TrimEnd(']') + """
            ,{"level":1,"bigIcon":"https://cdn.assets.beatleader.com/a.png"}
            ,{"level":1,"bigIcon":"https://cdn.assets.beatleader.com/b.png"}
            ,{"level":2,"bigIcon":"http://cdn.assets.beatleader.com/c.png"}
            ,{"level":3,"bigIcon":"https://other.example/c.png"}
            ,{"level":4,"smallIcon":"https://cdn.assets.beatleader.com/d.png"}
            ,{"level":5,"bigIcon":"https://cdn.assets.beatleader.com/e.gif"}
            ,{"level":6,"bigIcon":"https://cdn.assets.beatleader.com:444/f.png"}
            ,{"level":7,"bigIcon":"https://user@cdn.assets.beatleader.com/g.png"}
            ,{"level":8,"bigIcon":"invalid","smallIcon":"https://cdn.assets.beatleader.com/h.png"}]
            """;
        Assert.That(PrestigeService.ParseCatalog(json), Is.EqualTo(new Dictionary<int, string> { [0] = Icon }));
    }

    [Test]
    public async Task CatalogRefreshHidesLevelWhenOnlySmallIconRemains()
    {
        var now = DateTimeOffset.UtcNow;
        var json = Catalog;
        using var handler = new Handler((_, _) => Task.FromResult(Response(json)));
        using var client = new HttpClient(handler);
        using var transport = new LeaderboardHttpTransport(client);
        var service = new PrestigeService(transport, clock: () => now);
        Assert.That(await service.GetIconAsync(0, default), Is.EqualTo(Icon));
        now += TimeSpan.FromHours(25);
        json = """[{"level":0,"smallIcon":"https://cdn.assets.beatleader.com/xp_prestiege_p0min.png"}]""";
        Assert.That(await service.GetIconAsync(0, default), Is.Null);
        Assert.That(await service.GetIconAsync(0, default), Is.Null);
        Assert.That(handler.Requests, Is.EqualTo(2));
    }

    private static ScoreOverview Score(RatingProvider provider) =>
        new(provider, Steam, null, null, 1, .5, null, null, null, default, "1", new MapContext(new string('a', 40), "Expert", "Standard"),
            null, null, null);

    private static HttpResponseMessage Response(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        private int _requests;
        internal int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref _requests);
            return send(request, token);
        }
    }
}
