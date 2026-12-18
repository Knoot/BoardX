using NUnit.Framework;
using BoardX.Core;

namespace BoardX.Tests;

public sealed class ReplayContractsTests
{
    [TestCase("APIV2")]
    [TestCase("API")]
    public void BeatLeaderUsesTheCompatibleNamespace(string variant)
    {
        var result = ReplayContracts.ResolveBeatLeaderDownload(name => name == $"BeatLeader.{variant}.DownloadReplayRequest"
            ? typeof(Download) : typeof(Incompatible), typeof(Request));
        Assert.That(result.Variant, Is.EqualTo(variant));
    }

    [Test]
    public void IncompatibleDownloadReportsBothContracts()
    {
        var error = Assert.Throws<MissingMemberException>(() =>
            ReplayContracts.ResolveBeatLeaderDownload(_ => typeof(Incompatible), typeof(Request)));
        Assert.That(error!.Message, Does.Contain("APIV2").And.Contain("API").And.Contain("SendRequest"));
    }

    [TestCase(typeof(OldLoader), 5)]
    [TestCase(typeof(NewLoader), 6)]
    public void ScoreSaberSupportsBothConfirmedLoadShapes(Type loader, int arguments) =>
        Assert.That(ReplayContracts.ResolveScoreSaberLoad(loader, typeof(Level), typeof(Key), typeof(Modifiers))
            .GetParameters(), Has.Length.EqualTo(arguments));

    [Test]
    public void SettingsCopyRetainsValuesWithoutSharingMutableChildrenOrEvents()
    {
        var camera = new Camera { Zoom = 12 };
        var original = new Settings
        {
            Views = new List<Camera> { camera },
            Body = new Dictionary<Type, object> { [typeof(Camera)] = camera },
            Shortcuts = new[] { 1, 2, 3 },
            OnChanged = () => throw new AssertionException("The original callback must not be retained")
        };
        var clone = (Settings)ReplaySettingsCopy.Copy(original);
        Assert.That(clone.Views, Is.Not.SameAs(original.Views));
        Assert.That(clone.Body, Is.Not.SameAs(original.Body));
        Assert.That(clone.Views[0], Is.SameAs(clone.Body[typeof(Camera)]));
        Assert.That(clone.Views[0], Is.Not.SameAs(camera));
        Assert.That(clone.Views[0].Zoom, Is.EqualTo(12));
        clone.Views[0].Zoom = 24;
        clone.Shortcuts[0] = 42;
        Assert.That(camera.Zoom, Is.EqualTo(12));
        Assert.That(original.Shortcuts[0], Is.EqualTo(1));
        Assert.That(clone.OnChanged, Is.Null);
    }

    [Test]
    public void SettingsCopyRejectsOwnedResources() =>
        Assert.Throws<InvalidOperationException>(() => ReplaySettingsCopy.Copy(new MemoryStream()));

    [TestCase("Unloaded", true)]
    [TestCase("Loaded", true)]
    [TestCase("Loading", true)]
    [TestCase("Deleted", false)]
    [TestCase("Corrupted", false)]
    public void HeaderStateMustBeUsable(string status, bool expected) =>
        Assert.That(ReplayRules.IsSaved(status), Is.EqualTo(expected));

    [TestCase(200, "Finished", true)]
    [TestCase(200, "Failed", false)]
    [TestCase(200, "Started", false)]
    [TestCase(404, "Finished", false)]
    public void IndividualRequestNeedsBothSuccessfulHttpAndFinalState(int code, string state, bool expected) =>
        Assert.That(ReplayRules.IsCompletedDownload(code, state), Is.EqualTo(expected));

    [Test]
    public void ReplaySelectionPreservesExactPrimaryIdentity()
    {
        var map = new MapContext(new string('a', 40), "Expert", "Standard");
        var uri = new Uri("https://cdn.replays.beatleader.com/test.bsor");
        var row = new ScoreRow(new PlayerIdentity("BeatLeader", "42"), "9", "User", 1, 120, .9, 0,
            "1700000000", null, uri);
        var page = new LeaderboardPage(new LeaderboardQuery(RatingProvider.BeatLeader, map), new[] { row }, 1, DateTimeOffset.UtcNow);
        var selected = ScoreOverview.Select(page, null, 0)!;
        Assert.That(selected.ScoreId, Is.EqualTo("9"));
        Assert.That(selected.ReplayUri, Is.SameAs(uri));
        Assert.That(ReplayRules.SameMapAndPlayer(selected, "42", map.Hash.ToUpperInvariant(), "Expert", "Standard"), Is.True);
        Assert.That(ReplayRules.SameMapAndPlayer(selected, "43", map.Hash, "Expert", "Standard"), Is.False);
        Assert.That(ReplayRules.SameMapAndPlayer(selected, "42", map.Hash, "Hard", "Standard"), Is.False);
    }

    [Test]
    public void RemoteBeatLeaderIdentityMismatchIsAcceptedButLocalReplayRemainsStrict()
    {
        var score = BeatLeaderResult();
        var replayPlayerId = "43";
        Assert.That(ReplayRules.MatchesLocalBeatLeader(score, replayPlayerId, score.Map.Hash, "Expert", "Standard",
            () => 1700000000), Is.False);
        Assert.That(ReplayRules.MatchesRemoteBeatLeader(score, score.Map.Hash, "Expert", "Standard",
            "1700000000", () => 1700000000), Is.True);
        Assert.That(ReplayRules.MatchesLocalBeatLeader(score, score.PlayerId, score.Map.Hash.ToUpperInvariant(), "Expert", "Standard",
            () => 1700000000), Is.True);
        Assert.That(ReplayRules.MatchesRemoteBeatLeader(score with { ReplayUri = null }, score.Map.Hash, "Expert", "Standard",
            "1700000000", () => 1700000000), Is.False);
    }

    [TestCase("hash")]
    [TestCase("difficulty")]
    [TestCase("mode")]
    [TestCase("timestamp")]
    public void BothBeatLeaderSourcesRejectOtherReplayMismatches(string field)
    {
        var score = BeatLeaderResult();
        var hash = field == "hash" ? new string('b', 40) : score.Map.Hash;
        var difficulty = field == "difficulty" ? "Hard" : score.Map.Difficulty;
        var mode = field == "mode" ? "OneSaber" : score.Map.Mode;
        long timestamp = field == "timestamp" ? 1700000001 : 1700000000;
        Assert.That(ReplayRules.MatchesLocalBeatLeader(score, score.PlayerId, hash, difficulty, mode, () => timestamp), Is.False);
        Assert.That(ReplayRules.MatchesRemoteBeatLeader(score, hash, difficulty, mode, timestamp.ToString(), () => timestamp), Is.False);
    }

    [TestCase(null, "1700000000", 1700000000L, false, true)]
    [TestCase("invalid", "1700000000", 1700000000L, false, true)]
    [TestCase("0", "1700000000", 1700000000L, false, true)]
    [TestCase("1700000000", null, null, false, true)]
    [TestCase("1700000000", "", null, false, true)]
    [TestCase("1700000000", "invalid", null, false, false)]
    [TestCase("1700000000", "1700000000", 1700000000L, true, true)]
    [TestCase("1700000000", "1700000001", 1700000001L, false, false)]
    public void BeatLeaderTimestampRulesRetainExistingSourceSpecificBehavior(string? selectedTimestamp,
        string? rawTimestamp, long? replayTimestamp, bool local, bool remote)
    {
        var score = BeatLeaderResult() with { Timeset = selectedTimestamp };
        Assert.That(ReplayRules.MatchesLocalBeatLeader(score, score.PlayerId, score.Map.Hash, "Expert", "Standard",
            () => replayTimestamp), Is.EqualTo(local));
        Assert.That(ReplayRules.MatchesRemoteBeatLeader(score, score.Map.Hash, "Expert", "Standard", rawTimestamp,
            () => replayTimestamp), Is.EqualTo(remote));
    }

    [TestCase(true, "None", true, "Replay saved")]
    [TestCase(true, "None", false, "Replay saved · Local match unavailable")]
    [TestCase(false, "AlreadyExists", true, "Replay already saved")]
    [TestCase(false, "AlreadyExists", false, "Replay Manager reports a duplicate without a matching usable file")]
    [TestCase(false, "WriteFailed", false, "Replay save failed · WriteFailed")]
    public void SavingResultIsDistinctFromStrictLocalMatch(bool saved, string error, bool localMatch, string expected) =>
        Assert.That(ReplayRules.BeatLeaderSaveStatus(saved, error, localMatch), Is.EqualTo(expected));

    private static ScoreOverview BeatLeaderResult() => new(RatingProvider.BeatLeader, "42", "User", null,
        120, .9, 0, "1700000000", null, default, "9", new MapContext(new string('a', 40), "Expert", "Standard"),
        new Uri("https://cdn.replays.beatleader.com/test.bsor"), null, null);

    private sealed class Request { }
    private sealed class Download { public static Request SendRequest(string url, CancellationToken token) => new(); }
    private sealed class Incompatible { public static object SendRequest(string url, CancellationToken token) => new(); }
    private sealed class Level { }
    private readonly struct Key { }
    private sealed class Modifiers { }
    private sealed class OldLoader { public Task Load(byte[] replay, Level level, Key key, Modifiers modifiers, string name) => Task.CompletedTask; }
    private sealed class NewLoader { public Task Load(byte[] replay, Level level, Key key, Modifiers modifiers, string id, string name) => Task.CompletedTask; }
    private sealed class Camera { internal int Zoom; }
    private sealed class Settings
    {
        internal List<Camera> Views = new();
        internal Dictionary<Type, object> Body = new();
        internal int[] Shortcuts = Array.Empty<int>();
        internal Action? OnChanged;
    }
}
