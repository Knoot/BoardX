using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

[TestFixture]
public sealed class ScoreAnalyticsTests
{
    private const string Id = "9007199254740993";
    private const RatingProvider BL = RatingProvider.BeatLeader;
    private const RatingProvider SS = RatingProvider.ScoreSaber;
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", name + "-score-analytics.json"));

    [TestCase(BL, "bl")]
    [TestCase(SS, "ss")]
    public void ResearchFixturesMatchVisualGridAndSharedMetrics(RatingProvider provider, string key)
    {
        var stats = ScoreAnalytics.Parse(provider, Fixture(key));
        double[] expected = { 108.96, 106.94, 107.14, 109.19, 105.79, 109.62, 111.92, 108.98, 109.89, 110.43, 109.86, 109.67 };
        Assert.Multiple(() =>
        {
            Assert.That(stats.Grid.Select(value => Math.Round(value!.Value, 2)), Is.EqualTo(expected));
            Assert.That(stats.Left.Before, Is.EqualTo(68.0874).Within(.001));
            Assert.That(stats.Left.Center, Is.EqualTo(9.8638).Within(.001));
            Assert.That(stats.Left.After, Is.EqualTo(29.8194).Within(.001));
            Assert.That(stats.Left.TimeDependence, Is.EqualTo(.193).Within(.002));
            Assert.That(stats.Streak, Is.EqualTo(2));
            Assert.That(stats.JumpDistance, Is.EqualTo(15.986667).Within(.001));
            Assert.That(stats.FcAccuracy, provider == SS ? Is.EqualTo(.9443924).Within(.000001) : Is.Null);
            Assert.That(stats.Left.PreSwing.HasValue, Is.EqualTo(provider == BL));
        });
    }

    [Test]
    public void PartialFieldsKeepZerosAndRejectInvalidNumbers()
    {
        var bl = ScoreAnalytics.Parse(BL, """
            {"accuracyTracker":{"leftPreswing":1.25,"leftPostswing":1.01,"leftAverageCut":[0,16,"30"],"gridAcc":[0,109,NaN]},
            "hitTracker":{"leftMiss":0,"leftBadCuts":-1,"maxCombo":100}}
            """);
        var ss = ScoreAnalytics.Parse(SS, """
            {"gridCutDetails":{"grid":[{"count":0,"avgScore":110},{"count":1,"avgScore":0},{"count":"2","avgScore":110}]},"fcAcc":0}
            """);
        Assert.Multiple(() =>
        {
            Assert.That(bl.Left.PreSwing, Is.EqualTo(1.25));
            Assert.That(bl.Left.PostSwing, Is.EqualTo(1.01));
            Assert.That(bl.Left.Before, Is.Zero);
            Assert.That(bl.Left.Center, Is.Null);
            Assert.That(bl.Left.After, Is.Null);
            Assert.That(bl.Left.Misses, Is.Zero);
            Assert.That(bl.Left.BadCuts, Is.Null);
            Assert.That(bl.Streak, Is.Null);
            Assert.That(bl.Grid[8..11], Is.EqualTo(new double?[] { null, 109, null }));
            Assert.That(ss.Grid[..3], Is.EqualTo(new double?[] { null, 0, null }));
            Assert.That(ss.FcAccuracy, Is.Zero);
            Assert.That(ss.Partial, Is.True);
        });
    }

    [Test]
    public void GraphSharesNormalizedCoordinatesAndDoesNotInterpolateAcrossGaps()
    {
        var graph = ScoreAnalytics.Parse(SS, """{"scoreGraph":[0.8,1,null,0.9],"endTime":60}""");
        Assert.That(graph.At(-1), Is.EqualTo(((double?)0, (double?).8)));
        Assert.That(graph.At(1d / 6), Is.EqualTo(((double?)10, (double?).9)));
        Assert.That(graph.At(.5), Is.EqualTo(((double?)30, (double?)null)));
        Assert.That(graph.At(2), Is.EqualTo(((double?)60, (double?).9)));
        Assert.That(ScoreAnalytics.Parse(SS, """{"scoreGraph":[0.9],"endTime":0}""").At(.5), Is.EqualTo(((double?)null, (double?).9)));
        Assert.That(ScoreAnalytics.Parse(SS, """{"scoreGraph":[]}""").At(0), Is.EqualTo(((double?)null, (double?)null)));
    }

    [TestCase(BL)]
    [TestCase(SS)]
    public void CursorSnapsToSecondsAndInterpolatesOriginalGraph(RatingProvider provider)
    {
        var graph = ScoreAnalytics.Parse(provider, provider == BL
            ? """{"scoreGraphTracker":{"graph":[0.8,1,0.9]},"winTracker":{"endTime":9}}"""
            : """{"scoreGraph":[0.8,1,0.9],"endTime":9}""");
        var sample = graph.CursorAt(.38);
        Assert.Multiple(() =>
        {
            Assert.That(sample.Position, Is.EqualTo(3d / 9).Within(1e-12));
            Assert.That(sample.Time, Is.EqualTo(3));
            Assert.That(sample.Accuracy, Is.EqualTo(.8 + .2 * 2 / 3).Within(1e-12));
            Assert.That(graph.Graph, Is.EqualTo(new double?[] { .8, 1, .9 }));
            Assert.That(graph.CursorAt(.5).Time, Is.EqualTo(5));
            Assert.That(graph.CursorAt(-1), Is.EqualTo((0d, (double?)0, (double?).8)));
            Assert.That(graph.CursorAt(2), Is.EqualTo((1d, (double?)9, (double?).9)));
        });
    }

    [TestCase(9.2)]
    [TestCase(9.8)]
    [TestCase(.4)]
    public void CursorEndsAtLastWholeSecondWithinFractionalDuration(double duration)
    {
        var graph = ScoreAnalytics.Parse(SS, """{"scoreGraph":[0.8,1]}""") with { Duration = duration };
        var second = Math.Floor(duration);
        var sample = graph.CursorAt(1);
        Assert.Multiple(() =>
        {
            Assert.That(sample.Time, Is.EqualTo(second));
            Assert.That(sample.Position, Is.EqualTo(second / duration).Within(1e-12));
            Assert.That(sample.Accuracy, Is.EqualTo(.8 + .2 * second / duration).Within(1e-12));
            Assert.That(graph.At(1).Accuracy, Is.EqualTo(1));
        });
    }

    [TestCase(0, "00:00")]
    [TestCase(59, "00:59")]
    [TestCase(60, "01:00")]
    [TestCase(3601, "60:01")]
    public void CursorTimeUsesTotalMinutesAndSeconds(double time, string expected) =>
        Assert.That(ScoreAnalytics.FormatCursorTime(time), Is.EqualTo(expected));

    [Test]
    public void ExactSecondKeepsAnIsolatedSampleDespiteFloatingPointRounding()
    {
        var graph = ScoreAnalytics.Parse(SS, """{"scoreGraph":[0.8],"endTime":49}""") with
        {
            Graph = new double?[50]
        };
        graph.Graph[1] = .9;
        Assert.That(graph.CursorAt(1d / 49).Accuracy, Is.EqualTo(.9));
        Assert.That(graph.CursorAt(2d / 49).Accuracy, Is.Null);
    }

    [Test]
    public void CursorKeepsMissingSamplesAndUnknownDuration()
    {
        var graph = ScoreAnalytics.Parse(SS, """{"scoreGraph":[0.8,null,0.9],"endTime":4}""");
        Assert.Multiple(() =>
        {
            Assert.That(graph.CursorAt(.24), Is.EqualTo((.25, (double?)1, (double?)null)));
            Assert.That(graph.CursorAt(.5), Is.EqualTo((.5, (double?)2, (double?)null)));
            Assert.That(graph.CursorAt(.76), Is.EqualTo((.75, (double?)3, (double?)null)));
            Assert.That(graph.CursorAt(1).Accuracy, Is.EqualTo(.9));
            Assert.That((graph with { Duration = null }).CursorAt(.12), Is.EqualTo((.12, (double?)null, (double?)null)));
            var undated = graph with { Graph = new double?[] { .8, 1 }, Duration = null };
            Assert.That(undated.CursorAt(.25).Position, Is.EqualTo(.25));
            Assert.That(undated.CursorAt(.25).Time, Is.Null);
            Assert.That(undated.CursorAt(.25).Accuracy, Is.EqualTo(.85).Within(1e-12));
            Assert.That((graph with { Graph = new double?[] { .9 } }).CursorAt(.5), Is.EqualTo((0d, (double?)null, (double?).9)));
            Assert.That((graph with { Graph = Array.Empty<double?>() }).CursorAt(.5), Is.EqualTo((0d, (double?)null, (double?)null)));
            Assert.That(graph.CursorAt(double.NaN), Is.EqualTo((0d, (double?)null, (double?)null)));
        });
    }

    [Test]
    public void OverviewUsesPrimaryFieldsAndNeverOtherContexts()
    {
        var score = ScoreJson.Read("""
            {"platform":"steam,1.40.8_7379,0.10.0","fcAccuracy":0.94439,"fcPp":389.54,
             "pp":339.77,"withPp":false,"accPP":0,"passPP":0,"techPP":0,
             "contextExtensions":[{"accPP":300,"passPP":20,"techPP":19}]}
            """);
        var bl = ScoreJson.PlayDetails(score, BL).Analytics!;
        Assert.Multiple(() =>
        {
            Assert.That(bl.FcAccuracy, Is.EqualTo(.94439));
            Assert.That(bl.FcPp, Is.EqualTo(389.54));
            Assert.That(bl.Platform, Is.EqualTo("steam"));
            Assert.That(bl.GameVersion, Is.EqualTo("1.40.8_7379"));
            Assert.That(bl.ModVersion, Is.EqualTo("0.10.0"));
            Assert.That(bl.AccuracyPp, Is.Null);
            Assert.That(ScoreJson.PlayDetails(score, SS).Analytics, Is.Null);
        });
        score["withPp"] = true;
        Assert.That(ScoreJson.PlayDetails(score, BL).Analytics!.AccuracyPp, Is.Null);
        score["accPP"] = 300;
        Assert.That(ScoreJson.PlayDetails(score, BL).Analytics!.AccuracyPp, Is.EqualTo(300));
    }

    [TestCase(112.75749, "98.0")]
    [TestCase(0d, "0.0")]
    [TestCase(115d, "100.0")]
    [TestCase(null, null)]
    public void GridPercentUsesUnroundedPoints(double? cut, string? expected)
    {
        Assert.That(ScoreAnalytics.GridPercentage(cut)?.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            Is.EqualTo(expected));
    }

    [TestCase(BL, 123d, 456d, false, 456d)]
    [TestCase(BL, 123d, 0d, false, null)]
    [TestCase(BL, 123d, -1d, false, null)]
    [TestCase(BL, 123d, double.NaN, false, null)]
    [TestCase(BL, 123d, double.PositiveInfinity, false, null)]
    [TestCase(BL, 123d, null, false, null)]
    [TestCase(BL, 123d, 456d, true, null)]
    [TestCase(BL, 0d, 456d, false, null)]
    [TestCase(SS, 123d, 456d, false, null)]
    public void FcPointsRequiresPositiveValuesAndApplicableBeatLeaderResult(
        RatingProvider provider, double points, double? fc, bool fullCombo, double? expected)
    {
        var analytics = new ScoreAnalyticsOverview(null, null, null, null, fc, null, null, null);
        var details = new ScorePlayDetails(0, fullCombo ? 0 : 1, null, null, null, fullCombo, analytics: analytics);
        var score = new ScoreOverview(provider, "fixture", null, null, 1, .9, points, null, null, details, Id,
            new MapContext(new string('A', 40), "Expert", "Standard"), null, null, null);
        Assert.That(score.ApplicableFcPoints, Is.EqualTo(expected));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void OverviewPointsKeepsProviderOrderAndUsesOnlyKnownFcValues(bool primaryFullCombo)
    {
        const RatingProvider acc = RatingProvider.AccSaberReloaded;
        var map = new MapContext(new string('A', 40), "Expert", "Standard");
        var primaryDetails = new ScorePlayDetails(0, primaryFullCombo ? 0 : 1, null, null, null, primaryFullCombo);
        var primary = new ScoreOverview(SS, "42", null, null, 1, .9, 120, null, null, primaryDetails, Id,
            map, null, null, null);
        var blDetails = new ScorePlayDetails(0, 1, null, null, null, false,
            analytics: new ScoreAnalyticsOverview(null, null, null, null, 205, null, null, null));
        var bl = new SecondaryScore(new SecondaryQuery(BL, map, "42"), new PlayerIdentity("BeatLeader", "42"),
            Id, 1, .9, 200, null, null, playDetails: blDetails);
        var ap = new SecondaryScore(new SecondaryQuery(acc, map, "42"), new PlayerIdentity("AccSaberReloaded", "42"),
            Id, 1, .9, 300, null, null, playDetails: new ScorePlayDetails(0, 0, 0, 0, null, null));
        var secondary = new SecondaryRow(new SecondaryCell(BL, SecondaryStatus.Available, "", bl),
            new SecondaryCell(acc, SecondaryStatus.Available, "", ap, matchResult: new(PlayMatchStatus.Linked, "")));

        Assert.That(primary.RatingPoints(true, secondary, false),
            Is.EqualTo(new (RatingProvider, string?)[] { (SS, "120.00"), (BL, "200.00*"), (acc, "300.00") }));
        Assert.That(primary.RatingPoints(true, secondary, true),
            Is.EqualTo(new (RatingProvider, string?)[] { (SS, primaryFullCombo ? "120.00" : null), (BL, "205.00*"), (acc, "300.00") }));
        Assert.That(primary.RatingPoints(false, null, false),
            Is.EqualTo(new (RatingProvider, string?)[] { (SS, null), (BL, null), (acc, null) }));
    }

    [TestCase(0, false, SS, false, false)]
    [TestCase(0, true, SS, false, true)]
    [TestCase(0, true, SS, true, false)]
    [TestCase(0, true, BL, false, false)]
    [TestCase(1, false, BL, true, true)]
    [TestCase(2, false, SS, true, true)]
    [TestCase(3, false, BL, true, true)]
    [TestCase(4, false, SS, true, true)]
    [TestCase(5, false, BL, false, false)]
    public void LoadsOnlyOnAnalyticsTabOrApplicableSsHover(int tab, bool hover, RatingProvider provider, bool fullCombo, bool expected)
    {
        var details = new ScorePlayDetails(0, fullCombo ? 0 : 1, null, null, null, fullCombo);
        var score = new ScoreOverview(provider, "fixture", null, null, 1, .9, null, null, null, details, Id,
            new MapContext(new string('A', 40), "Expert", "Standard"), null, null, null);
        Assert.That(ScoreAnalytics.NeedsLoad(tab, hover, score), Is.EqualTo(expected));
    }

    [Test]
    public async Task SharedTransportFollowsRedirectAsOneLogicalRequest()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        listener.Start();
        var origin = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
            var journal = new DiagnosticJournal(path, "test", "test") { Mode = BoardRunMode.Normal };
            using var transport = new LeaderboardHttpTransport(client, journal: journal);
            var request = transport.GetAsync(BL, origin + "/score/statistic/" + Id, timeout.Token, kind: "scoreAnalytics");
            var first = await Reply("302 Found", "Location: /snapshot?signature=fixture\r\n", "");
            var second = await Reply("200 OK", "", "{}");
            Assert.That(first, Does.StartWith("GET /score/statistic/" + Id + " "));
            Assert.That(second, Does.StartWith("GET /snapshot?signature=fixture "));
            Assert.That(await request, Is.EqualTo("{}"));
            Assert.That(transport.NormalRequestsSent, Is.EqualTo(1));
            await journal.FinishAsync();
            Assert.That(File.ReadAllText(Directory.GetFiles(path, "*.jsonl").Single()), Does.Not.Contain("signature"));
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }

        async Task<string?> Reply(string status, string headers, string body)
        {
            using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
            using var stream = socket.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(timeout.Token);
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
            var response = $"HTTP/1.1 {status}\r\n{headers}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token);
            return requestLine;
        }
    }

    [Test]
    public async Task LruUsesProviderAndExactScoreIdWithoutSuccessTtl()
    {
        var calls = new List<Uri>();
        var now = DateTimeOffset.UtcNow;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            calls.Add(request.RequestUri!);
            return Task.FromResult(Response("{}"));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var cache = new ScoreAnalyticsService(transport, null, () => now);
        await cache.GetAsync(BL, Id, default);
        await cache.GetAsync(SS, Id, default);
        Assert.That(calls.Select(uri => uri.AbsolutePath), Is.EqualTo(new[] { "/score/statistic/" + Id, "/api/v2/scores/" + Id + "/stats" }));
        now = now.AddYears(1);
        await cache.GetAsync(BL, Id, default);
        Assert.That(calls, Has.Count.EqualTo(2));
        for (var i = 0; i < 31; i++) await cache.GetAsync(BL, (i + 1).ToString(), default);
        await cache.GetAsync(BL, Id, default);
        Assert.That(calls, Has.Count.EqualTo(33));
        await cache.GetAsync(SS, Id, default);
        Assert.That(calls, Has.Count.EqualTo(34));
        cache.Clear();
        await cache.GetAsync(BL, Id, default);
        Assert.That(calls, Has.Count.EqualTo(35));
        await cache.DrainAsync();
    }

    [TestCase(404, "NotFound", 1)]
    [TestCase(429, "TemporaryError", 1)]
    [TestCase(500, "TemporaryError", 2)]
    [TestCase(200, "Invalid", 2)]
    [TestCase(0, "TemporaryError", 2)]
    public async Task ErrorPolicyDistinguishesNegativeCacheCooldownAndRetry(int status, string expected, int expectedCalls)
    {
        var calls = 0;
        var now = DateTimeOffset.UtcNow;
        using var client = new HttpClient(new Handler((_, _) =>
        {
            calls++;
            return status == 0 ? Task.FromException<HttpResponseMessage>(new TaskCanceledException()) :
                Task.FromResult(Response("{", (HttpStatusCode)status));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var cache = new ScoreAnalyticsService(transport, null, () => now);
        Assert.That((await cache.GetAsync(BL, Id, default)).State.ToString(), Is.EqualTo(expected));
        now = now.AddMilliseconds(29999);
        Assert.That((await cache.GetAsync(BL, Id, default)).State.ToString(), Is.EqualTo(expected));
        Assert.That(calls, Is.EqualTo(expectedCalls));
        if (status == 404)
        {
            now = now.AddMilliseconds(1);
            await cache.GetAsync(BL, Id, default);
            Assert.That(calls, Is.EqualTo(2));
        }
        await cache.DrainAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CancellationCancelsOnlyLastConsumerAndDiscardsLateResponse(bool secondConsumer)
    {
        var calls = 0;
        var sent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var payload = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Handler((_, _) =>
        {
            sent.TrySetResult(true);
            return ++calls == 1 ? payload.Task : Task.FromResult(Response("{}"));
        }));
        using var transport = new LeaderboardHttpTransport(client);
        var cache = new ScoreAnalyticsService(transport, null);
        using var cts = new CancellationTokenSource();
        var first = cache.GetAsync(BL, Id, cts.Token);
        await sent.Task;
        var second = secondConsumer ? cache.GetAsync(BL, Id, default) : null;
        cts.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await first);
        payload.SetResult(Response("{}"));
        if (second != null) Assert.That((await second).State, Is.EqualTo(AnalyticsState.Available));
        await cache.DrainAsync();
        Assert.That((await cache.GetAsync(BL, Id, default)).State, Is.EqualTo(AnalyticsState.Available));
        Assert.That(calls, Is.EqualTo(secondConsumer ? 1 : 2));
        await cache.DrainAsync();
    }

    [Test]
    public async Task ClearingCancelsAnActiveFlightAndRejectsItsLateResponse()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var client = new HttpClient(new Handler((_, _) =>
            ++calls == 1 ? pending.Task : Task.FromResult(Response(Fixture("bl")))));
        using var transport = new LeaderboardHttpTransport(client);
        var cache = new ScoreAnalyticsService(transport, null);
        var old = cache.GetAsync(BL, Id, default);
        cache.Clear();
        pending.SetResult(Response("{}"));
        Assert.CatchAsync<OperationCanceledException>(async () => await old);
        var result = await cache.GetAsync(BL, Id, default);
        Assert.That(result.Snapshot?.Streak, Is.EqualTo(2));
        Assert.That(calls, Is.EqualTo(2));
        await cache.DrainAsync();
    }

    private static HttpResponseMessage Response(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
