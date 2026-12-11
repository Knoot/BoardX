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
