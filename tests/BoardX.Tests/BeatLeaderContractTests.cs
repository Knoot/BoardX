using BoardX;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class BeatLeaderContractTests
{
    private const string ApiV2 = "BeatLeader.APIV2.ScoresRequest";
    private const string Api = "BeatLeader.API.ScoresRequest";

    [TestCase(ApiV2, "APIV2")]
    [TestCase(Api, "API")]
    public void ResolvesSupportedNamespaceWithoutComparatorTypes(string name, string variant)
    {
        var contract = BeatLeaderContract.ResolveNavigationRequest(
            key => key == name ? typeof(ValidRequest) : null, typeof(FakeBeatmapKey));

        Assert.That(contract.Variant, Is.EqualTo(variant));
        Assert.That(contract.Page.Name, Is.EqualTo("SendPage"));
        Assert.That(contract.Seek.Name, Is.EqualTo("SendSeek"));
    }

    [Test]
    public void FallsBackWhenFirstNamespaceHasWrongSignature()
    {
        var contract = BeatLeaderContract.ResolveNavigationRequest(
            key => key == ApiV2 ? typeof(InvalidRequest) : key == Api ? typeof(ValidRequest) : null,
            typeof(FakeBeatmapKey));

        Assert.That(contract.Variant, Is.EqualTo("API"));
    }

    [Test]
    public void RejectsUnknownContractWithBothFailureReasons()
    {
        var error = Assert.Throws<MissingMemberException>(() => BeatLeaderContract.ResolveNavigationRequest(
            key => key == ApiV2 ? typeof(InvalidRequest) : null, typeof(FakeBeatmapKey)));
        Assert.That(error!.Message, Does.Contain("APIV2:").And.Contain("SendSeek").And.Contain("Missing type " + Api));
    }

    private readonly struct FakeBeatmapKey { }

    private static class ValidRequest
    {
        public static void SendPage(string userId, string mapHash, string mapDiff, string mapMode,
            string context, string scope, int page) { }

        public static void SendSeek(FakeBeatmapKey beatmapKey, string userId, string context, string scope) { }
    }

    private static class InvalidRequest
    {
        public static void SendPage(string userId, string mapHash, string mapDiff, string mapMode,
            string context, string scope, int page) { }

        public static int SendSeek(FakeBeatmapKey beatmapKey, string userId, string context, string scope) => 0;
    }
}
