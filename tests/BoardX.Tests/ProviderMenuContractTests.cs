using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ProviderMenuContractTests
{
    [Test]
    public void BeatLeaderOpensFromLeaderboard()
    {
        var target = new BeatLeaderHub();
        var contract = ProviderMenuContract.Resolve(RatingProvider.BeatLeader,
            name => name == "BeatLeader.BeatLeaderHubFlowCoordinator" ? typeof(BeatLeaderHub) : null);
        ProviderMenuContract.Open(RatingProvider.BeatLeader, contract.Open, target);
        Assert.That(target.FromLeaderboard, Is.True);
    }

    [Test]
    public void ScoreSaberInvokesInternalMainMenuAction()
    {
        var target = new ScoreSaberNavigator();
        var contract = ProviderMenuContract.Resolve(RatingProvider.ScoreSaber,
            name => name == "ScoreSaber.Features.MainMenu.ScoreSaberMenuNavigator" ? typeof(ScoreSaberNavigator) : null);
        ProviderMenuContract.Open(RatingProvider.ScoreSaber, contract.Open, target);
        Assert.That(target.Opened, Is.True);
    }

    [TestCase(RatingProvider.BeatLeader)]
    [TestCase(RatingProvider.ScoreSaber)]
    public void MissingAndIncompatibleApiIsRejected(RatingProvider provider)
    {
        Assert.Throws<MissingMemberException>(() => ProviderMenuContract.Resolve(provider, _ => null));
        Assert.Throws<MissingMemberException>(() => ProviderMenuContract.Resolve(provider, _ => typeof(Incompatible)));
    }

    private sealed class BeatLeaderHub
    {
        internal bool FromLeaderboard;
        public void Present(bool fromLeaderboard) => FromLeaderboard = fromLeaderboard;
    }

    private sealed class ScoreSaberNavigator
    {
        internal bool Opened;
        internal void ShowMain() => Opened = true;
    }

    private sealed class Incompatible
    {
        public void Present() { }
        public static void ShowMain() { }
    }
}
