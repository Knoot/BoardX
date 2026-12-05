using System.Net;
using BoardX.Core;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class DiagnosticsTests
{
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
            for (var i = 0; i < 20; i++) File.WriteAllText(Path.Combine(diagnostics, $"boardx-20000101-{i:D2}.jsonl"), "{}");
            var journal = new DiagnosticJournal(diagnostics, "0.11.0", "1.40.8");
            journal.PauseWrites(true);
            for (var i = 0; i < 600; i++) journal.Record(BoardRunMode.Shadow, "selection", "newMap");
            journal.Flush();
            await journal.FinishAsync();
            Assert.That(Directory.GetFiles(diagnostics, "boardx-*"), Has.Length.EqualTo(20));

            journal.PauseWrites(false);
            await journal.FinishAsync();
            var files = Directory.GetFiles(diagnostics, "boardx-*");
            Assert.That(files, Has.Length.EqualTo(16));
            var lines = File.ReadAllLines(files.Single(file => file.Contains("-0.11.0-"))).Select(JObject.Parse).ToArray();
            Assert.That(lines, Has.Length.EqualTo(512));
            Assert.That(lines[0].Value<int>("dropped"), Is.EqualTo(88));
            Assert.That(lines[0].Value<string>("mode"), Is.EqualTo("Shadow"));
            Assert.That(lines[0].Value<string>("game"), Is.EqualTo("1.40.8"));
            Assert.That(lines[0].Value<int>("schema"), Is.EqualTo(1));
            Assert.That(lines.Select(line => line.Value<string>("session")).Distinct().Count(), Is.EqualTo(1));

            await journal.ClearAsync();
            Assert.That(Directory.GetFiles(diagnostics), Is.EqualTo(new[] { unrelated }));
            Assert.That(File.Exists(settings), Is.True);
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
            var active = transport.GetAsync(RatingProvider.BeatLeader, url, first.Token, kind: "personalFallback");
            await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var waiting = transport.GetAsync(RatingProvider.ScoreSaber, url, queued.Token);
            queued.Cancel();
            Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);
            first.Cancel();
            Assert.CatchAsync<OperationCanceledException>(async () => await active);
            journal.Mode = BoardRunMode.Normal;
            await transport.GetAsync(RatingProvider.ScoreSaber, url, CancellationToken.None);
            await journal.FinishAsync();

            var path = Directory.GetFiles(dir).Single();
            var content = File.ReadAllText(path);
            Assert.That(content, Does.Not.Contain("private-player-id").And.Not.Contain("private-body"));
            var records = File.ReadAllLines(path).Select(JObject.Parse).ToArray();
            Assert.That(records.Where(row => row.Value<string>("kind") == "httpCancelled").Select(row => row.Value<string>("detail")),
                Is.EquivalentTo(new[] { "primary:queued", "personalFallback:sent" }));
            Assert.That(records.Count(row => row.Value<string>("kind") == "http"), Is.EqualTo(2));
            Assert.That(records.Single(row => row.Value<string>("kind") == "http" && row.Value<string>("mode") == "Normal")
                .Value<int>("value"), Is.EqualTo("private-body".Length));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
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
