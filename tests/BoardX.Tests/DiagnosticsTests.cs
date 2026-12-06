using System.Net;
using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class DiagnosticsTests
{
    [Test]
    public void HandoffDefaultsOnForExistingConfigurationsButDoesNotEnableShadow()
    {
        Assert.That(BoardRunPolicy.DefaultContextHandoff, Is.True);
        Assert.That(BoardRunPolicy.CanHandoff(true, false, BoardRunPolicy.DefaultContextHandoff), Is.False);
    }

    [TestCase(false, false, false)]
    [TestCase(false, false, true)]
    [TestCase(false, true, false)]
    [TestCase(false, true, true)]
    [TestCase(true, false, false)]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, true, true)]
    public void HandoffPermissionAndSettingAvailabilityDoNotChangeShadowPolicy(bool enabled, bool shadow, bool handoff)
    {
        Assert.That(BoardRunPolicy.CanConfigureHandoff(enabled, shadow), Is.EqualTo(enabled && shadow));
        Assert.That(BoardRunPolicy.CanHandoff(enabled, shadow, handoff), Is.EqualTo(enabled && shadow && handoff));
        Assert.That(BoardRunPolicy.Resolve(enabled, true, false, shadow, true),
            Is.EqualTo(enabled && shadow ? BoardRunMode.Shadow : BoardRunMode.Off));
    }

    [TestCase(false, false, true, BoardRunMode.Off)]
    [TestCase(false, true, false, BoardRunMode.Off)]
    [TestCase(false, true, true, BoardRunMode.Off)]
    [TestCase(true, false, false, BoardRunMode.Off)]
    [TestCase(true, false, true, BoardRunMode.Normal)]
    [TestCase(true, true, false, BoardRunMode.Shadow)]
    [TestCase(true, true, true, BoardRunMode.Normal)]
    public void RunModeRequiresEnabledAndMenu(bool enabled, bool shadow, bool visible, BoardRunMode expected)
    {
        Assert.That(BoardRunPolicy.Resolve(enabled, true, visible, shadow, true), Is.EqualTo(expected));
        Assert.That(BoardRunPolicy.Resolve(enabled, false, visible, shadow, true), Is.EqualTo(BoardRunMode.Off));
        if (!visible) Assert.That(BoardRunPolicy.Resolve(enabled, true, false, shadow, false), Is.EqualTo(BoardRunMode.Off));
    }

    [Test]
    public async Task PausedJournalIsBoundedAndClearPreservesOtherFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var diagnostics = Path.Combine(dir, "Diagnostics");
        try
        {
            Directory.CreateDirectory(diagnostics);
            var settings = Path.Combine(dir, "settings.json");
            var unrelated = Path.Combine(diagnostics, "other.jsonl");
            File.WriteAllText(settings, "{}");
            File.WriteAllText(unrelated, "{}");
            var oldFiles = Enumerable.Range(0, 34).Select(i => $"boardx-20000101-{i:D2}.jsonl").ToArray();
            foreach (var name in oldFiles) File.WriteAllText(Path.Combine(diagnostics, name), "{}");
            var journal = new DiagnosticJournal(diagnostics, "0.11.0", "1.40.8");
            journal.PauseWrites(true);
            for (var i = 0; i < 600; i++) journal.Record(BoardRunMode.Shadow, "selection", "newMap");
            journal.Flush();
            await journal.FinishAsync();
            Assert.That(Directory.GetFiles(diagnostics, "boardx-*").Select(Path.GetFileName), Is.EquivalentTo(oldFiles));

            journal.PauseWrites(false);
            await journal.FinishAsync();
            var files = Directory.GetFiles(diagnostics, "boardx-*");
            Assert.That(files, Has.Length.EqualTo(32));
            var written = files.Single(file => file.Contains("-0.11.0-"));
            Assert.That(files.Where(file => file != written).Select(Path.GetFileName), Is.EquivalentTo(oldFiles.Skip(3)));
            var lines = File.ReadAllLines(written).Select(JObject.Parse).ToArray();
            Assert.That(lines, Has.Length.EqualTo(512));
            Assert.That(lines[0].Value<int>("dropped"), Is.EqualTo(88));
            Assert.That(lines[0].Value<string>("mode"), Is.EqualTo("Shadow"));
            Assert.That(lines[0].Value<string>("game"), Is.EqualTo("1.40.8"));
            Assert.That(lines[0].Value<int>("schema"), Is.EqualTo(4));
            Assert.That(lines.Select(line => line.Value<string>("session")).Distinct().Count(), Is.EqualTo(1));

            await journal.ClearAsync();
            Assert.That(Directory.GetFiles(diagnostics), Is.EqualTo(new[] { unrelated }));
            Assert.That(File.Exists(settings), Is.True);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public async Task JournalRotatesWithoutLosingEventsOrChangingSessionAndCycle()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var journal = new DiagnosticJournal(dir, "0.11.1", "1.40.8");
            const int maxFileBytes = 4 * 1024 * 1024;
            var detail = new string('x', 64 * 1024);
            for (var i = 1; i <= 63; ++i)
                journal.Record(BoardRunMode.Shadow, "cycle", detail, value: i, cycle: 7);
            await journal.FinishAsync();
            var firstPart = new DirectoryInfo(dir).GetFiles("*.jsonl").Single();
            Assert.That(firstPart.Length, Is.LessThanOrEqualTo(maxFileBytes));
            Assert.That(firstPart.Length, Is.GreaterThan(maxFileBytes - detail.Length));

            journal.Record(BoardRunMode.Shadow, "cycle", detail, value: 64, cycle: 7);
            journal.Record(BoardRunMode.Shadow, "cycle", detail, value: 65, cycle: 8);
            await journal.FinishAsync();
            var files = new DirectoryInfo(dir).GetFiles("*.jsonl").OrderBy(f => f.Name).ToArray();
            Assert.That(files, Has.Length.EqualTo(2));
            Assert.That(files[0].Name, Does.EndWith("-part00000001.jsonl"));
            Assert.That(files[1].Name, Does.EndWith("-part00000002.jsonl"));
            Assert.That(files.All(f => f.Length <= maxFileBytes), Is.True);
            var rows = files.SelectMany(f => File.ReadLines(f.FullName)).Select(JObject.Parse).ToArray();
            Assert.That(rows.Select(row => row.Value<int>("value")), Is.EqualTo(Enumerable.Range(1, 65)));
            Assert.That(rows.Select(row => row.Value<int>("cycle")), Is.EqualTo(Enumerable.Repeat(7, 64).Append(8)));
            Assert.That(rows.Select(row => row.Value<string>("session")).Distinct().Count(), Is.EqualTo(1));
            Assert.That(rows.Sum(row => row.Value<int>("dropped")), Is.Zero);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public async Task FailedBatchReportsLossAfterStorageRecoversEvenWithoutNewEvents()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var blocked = Path.Combine(dir, "Diagnostics");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(blocked, "");
            var journal = new DiagnosticJournal(blocked, "0.11.1", "1.40.8");
            journal.Record(BoardRunMode.Shadow, "selection", "newMap");
            journal.Record(BoardRunMode.Shadow, "selection", "newDifficulty");
            await journal.FinishAsync();
            File.Delete(blocked);
            await journal.FinishAsync();
            var loss = JObject.Parse(File.ReadLines(Directory.GetFiles(blocked).Single()).Single());
            Assert.That(loss.Value<int>("dropped"), Is.EqualTo(2));
            Assert.That(loss.Value<string>("detail"), Is.EqualTo("loss"));
            Assert.That(loss.Value<string>("mode"), Is.EqualTo("Shadow"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public async Task TransportCountsQueuedAndSentCancellationWithoutStoringUrlOrBody()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var journal = new DiagnosticJournal(dir, "0.11.0", "1.40.8") { Mode = BoardRunMode.Shadow };
            using var first = new CancellationTokenSource();
            using var queued = new CancellationTokenSource();
            using var handler = new Handler();
            using var client = new HttpClient(handler);
            using var transport = new LeaderboardHttpTransport(client, journal: journal);
            const string url = "https://example.invalid/private-player-id";
            using var activity = journal.EnterCycle(7, BoardRunMode.Shadow);
            var active = transport.GetAsync(RatingProvider.BeatLeader, url, first.Token, kind: "personalFallback");
            await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var waiting = transport.GetAsync(RatingProvider.ScoreSaber, url, queued.Token);
            journal.CurrentActivity!.CancellationReason = "pageChanged";
            queued.Cancel();
            Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);
            first.Cancel();
            Assert.CatchAsync<OperationCanceledException>(async () => await active);
            using (journal.EnterCycle(8, BoardRunMode.Normal))
                await transport.GetAsync(RatingProvider.ScoreSaber, url, CancellationToken.None, page: 2, pageSize: 10);
            await journal.FinishAsync();

            var path = Directory.GetFiles(dir).Single();
            var content = File.ReadAllText(path);
            Assert.That(content, Does.Not.Contain("private-player-id").And.Not.Contain("private-body"));
            var records = File.ReadAllLines(path).Select(JObject.Parse).ToArray();
            Assert.That(records.Where(row => row.Value<string>("kind") == "httpCancelled").Select(row => row.Value<string>("detail")),
                Is.EquivalentTo(new[] { "primary:queued", "personalFallback:sent" }));
            Assert.That(records.Count(row => row.Value<string>("kind") == "http"), Is.EqualTo(2));
            var cancelled = records.Single(row => row.Value<string>("kind") == "http" && row.Value<string>("mode") == "Shadow");
            Assert.That(cancelled["data"]!.Value<string>("outcome"), Is.EqualTo("cancelled"));
            Assert.That(cancelled["data"]!.Value<string>("reason"), Is.EqualTo("pageChanged"));
            Assert.That(cancelled.Value<int>("cycle"), Is.EqualTo(7));
            var success = records.Single(row => row.Value<string>("kind") == "http" && row.Value<string>("mode") == "Normal");
            Assert.That(success["data"]!.Value<string>("outcome"), Is.EqualTo("success"));
            Assert.That(success["data"]!.Value<int>("status"), Is.EqualTo(200));
            Assert.That(success["data"]!.Value<int>("page"), Is.EqualTo(2));
            Assert.That(success["data"]!.Value<int>("pageSize"), Is.EqualTo(10));
            Assert.That(success["data"]!.Value<double>("queueMs"), Is.GreaterThanOrEqualTo(0));
            Assert.That(records.Single(row => row.Value<string>("kind") == "http" && row.Value<string>("mode") == "Normal")
                .Value<int>("value"), Is.EqualTo("private-body".Length));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Test]
    public async Task HttpAndNetworkErrorsEachProduceOneSentRecord()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var journal = new DiagnosticJournal(dir, "0.11.2", "1.40.8") { Mode = BoardRunMode.Normal };
            using var client = new HttpClient(new FailingHandler());
            using var transport = new LeaderboardHttpTransport(client, journal: journal);
            const string url = "https://example.invalid/scores";
            Assert.ThrowsAsync<ProviderException>(async () => await transport.GetAsync(RatingProvider.BeatLeader, url, CancellationToken.None));
            Assert.ThrowsAsync<HttpRequestException>(async () => await transport.GetAsync(RatingProvider.BeatLeader, url, CancellationToken.None));
            await journal.FinishAsync();
            var sent = File.ReadLines(Directory.GetFiles(dir).Single()).Select(JObject.Parse)
                .Where(row => row.Value<string>("kind") == "http").ToArray();
            Assert.That(sent.Select(row => row["data"]!.Value<string>("outcome")), Is.EqualTo(new[] { "httpError", "networkError" }));
            Assert.That(sent.Select(row => row["data"]!.Value<int>("status")), Is.EqualTo(new[] { 503, 0 }));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        private int _calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            ++_calls == 1 ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
                : Task.FromException<HttpResponseMessage>(new HttpRequestException("Network unavailable"));
    }

    [Test]
    public void ShadowToNormalKeepsSameProductionLoadAndMenuExitCancelsIt() => CoreTests.OwnerThread.Run(async () =>
    {
        var journal = new DiagnosticJournal(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), "0.11.0", "1.40.8");
        journal.PauseWrites(true);
        var provider = new PausedPrimary();
        var session = new LeaderboardSession(provider, journal: journal);
        var query = new LeaderboardQuery(RatingProvider.BeatLeader, new MapContext(new string('a', 40), "Expert", "Standard"));
        journal.Mode = BoardRunMode.Shadow;
        var shadow = session.ShowAsync(query);
        await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        journal.Mode = BoardRunMode.Normal;
        Assert.That(session.ShowAsync(query), Is.SameAs(shadow));
        Assert.That(provider.Calls, Is.EqualTo(1));
        session.Hide("menuExit");
        await session.DrainAsync();
        Assert.That(provider.Cancelled, Is.True);
    });

    private sealed class PausedPrimary : ILeaderboardProvider
    {
        internal readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls;
        internal bool Cancelled;
        public async Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token)
        {
            ++Calls;
            Entered.TrySetResult(true);
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { Cancelled = token.IsCancellationRequested; }
            throw new InvalidOperationException();
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Entered.TrySetResult(true)) await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("private-body") };
        }
    }
}
