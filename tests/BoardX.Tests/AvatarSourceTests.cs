using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class AvatarSourceTests
{
    [Test]
    public void ScoreSaberRevisionKeepsIntegerPrecisionAndUrlQuery()
    {
        const string url = "https://example.test/a.gif?variant=2&version=1";
        var json = ScoreJson.Read("""{"avatar":"https://example.test/a.gif?variant=2&version=1","avatarVersion":9007199254740993}""");
        Assert.That(AvatarSource.From(ScoreJson.Profile(json, RatingProvider.ScoreSaber)),
            Is.EqualTo(new AvatarSource(url, "9007199254740993")));
        Assert.That(AvatarSource.From(ScoreJson.Profile(json, RatingProvider.BeatLeader)),
            Is.EqualTo(new AvatarSource(url, null)));
    }

    [TestCase(PlayerProfileState.Loading)]
    [TestCase(PlayerProfileState.Error)]
    [TestCase(PlayerProfileState.IdentityMismatch)]
    public void UnavailablePrimaryCanUseWholeSecondary(PlayerProfileState state)
    {
        var bl = new PlayerProfileSnapshot(RatingProvider.BeatLeader, "example", state, default);
        var ss = new PlayerProfileSnapshot(RatingProvider.ScoreSaber, "example", PlayerProfileState.Stale, default, "SS", "DE");
        Assert.That(AvatarSource.Select(RatingProvider.BeatLeader, bl, ss), Is.SameAs(ss));
        var arrived = bl with { State = PlayerProfileState.Available };
        Assert.That(AvatarSource.Select(RatingProvider.BeatLeader, arrived, ss), Is.SameAs(arrived));
        Assert.That(AvatarSource.Select(RatingProvider.ScoreSaber, arrived, ss), Is.SameAs(ss));
    }

    [TestCase("http://example.test/avatar.png")]
    [TestCase("https://user@example.test/avatar.png")]
    [TestCase("/avatar.png")]
    public void RejectsUnsupportedSource(string url)
    {
        var profile = new ScoreProfile(null, Array.Empty<ScoreClan>()) { AvatarUrl = url };
        Assert.That(AvatarSource.From(profile), Is.Null);
    }
}
