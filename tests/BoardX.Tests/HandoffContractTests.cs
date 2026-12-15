using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class HandoffContractTests
{
    private static readonly MapContext Map = new(new string('a', 40), "Expert", "Standard");

    [TestCaseSource(nameof(ScopeModes))]
    public void AllSixScopesResolveRuntimeProviderAndPage(string original, LeaderboardScope scope, string mode)
    {
        var navigation = original == "SS" ? ShadowNavigation.FromScoreSaber(Map, scope, 3, false, false)!
            : ShadowNavigation.FromBeatLeader(Map, "local", "modifiers",
                scope == LeaderboardScope.Following ? "friends" : scope.ToString(), 3)!;
        var target = navigation.Inherit(mode, Map);
        var expectedProvider = mode == "Auto" ? navigation.Query.Provider
            : mode == "BL" ? RatingProvider.BeatLeader : RatingProvider.ScoreSaber;
        Assert.That(target.Provider, Is.EqualTo(expectedProvider));
        Assert.That(target.Selection, Is.EqualTo(scope));
        Assert.That(target.PageNumber, Is.EqualTo(expectedProvider != navigation.Query.Provider ? 1 : 3));
        Assert.That(ShadowNavigation.CanTransferScope(navigation.Query, target),
            Is.EqualTo(expectedProvider == navigation.Query.Provider || scope != LeaderboardScope.Following));
        Assert.That(target.Selection, Is.EqualTo(navigation.Query.Selection));
    }

    public static IEnumerable<object[]> ScopeModes()
    {
        foreach (var original in new[] { "BL", "SS" })
        foreach (var scope in new[] { LeaderboardScope.Global, LeaderboardScope.Country, LeaderboardScope.Following })
        foreach (var mode in new[] { "Auto", "BL", "SS" }) yield return new object[] { original, scope, mode };
    }

    [TestCase(false, false, 4)]
    [TestCase(true, true, 4)]
    [TestCase(true, false, 1)]
    [TestCase(false, true, 1)]
    public void FriendsFilterMismatchRetainsNavigationAndUsesBoardSetting(bool original, bool configured, int page)
    {
        var navigation = ShadowNavigation.FromScoreSaber(Map, LeaderboardScope.Following, 4, original, configured)!;
        Assert.That(navigation.Query.PageNumber, Is.EqualTo(page));
        Assert.That(navigation.Query.HideNa, Is.EqualTo(configured));
        Assert.That(navigation.Inherit("Auto", Map).Provider, Is.EqualTo(RatingProvider.ScoreSaber));
        Assert.That(navigation.Inherit("Auto", Map).Selection, Is.EqualTo(LeaderboardScope.Following));
        Assert.That(navigation.PaginationCompatible, Is.EqualTo(original == configured));
    }

    [TestCase(LeaderboardScope.Global)]
    [TestCase(LeaderboardScope.Country)]
    public void UnsupportedGlobalCountryFilterOnlyResetsPagination(LeaderboardScope scope)
    {
        var navigation = ShadowNavigation.FromScoreSaber(Map, scope, 3, true, false)!;
        Assert.That(navigation.Inherit("Auto", Map).Selection, Is.EqualTo(scope));
        Assert.That(navigation.Query.PageNumber, Is.EqualTo(1));
        Assert.That(navigation.PaginationCompatible, Is.False);
    }

    [TestCase(1, 1)]
    [TestCase(2, 2)]
    [TestCase(5, 5)]
    [TestCase(6, 6)]
    [TestCase(10, 10)]
    public void OriginalV2PageDoesNotBecomeALegacyRestPage(int original, int visual)
    {
        var navigation = ShadowNavigation.FromScoreSaber(Map, LeaderboardScope.Following, original, false, false)!;
        Assert.That(navigation.Query.PageNumber, Is.EqualTo(visual));
    }

    [Test]
    public async Task MissingMembershipKeepsTheTargetFriendsUnavailableInsteadOfFallback()
    {
        using var client = new HttpClient(new NoRequests());
        using var transport = new LeaderboardHttpTransport(client);
        var resolver = new ScopeResolver(transport, new Local());
        var navigation = ShadowNavigation.FromScoreSaber(Map, LeaderboardScope.Following, 3, false, false)!;
        var resolved = await resolver.ResolveObservedAsync(navigation, CancellationToken.None);
        Assert.That(resolved, Is.Not.Null);
        Assert.That(resolved!.Provider, Is.EqualTo(RatingProvider.ScoreSaber));
        Assert.That(resolved.IsScoreSaberFriends, Is.True);
        Assert.That(resolved.FriendsFilter, Is.Null);
    }

    [TestCase(LeaderboardScope.Country)]
    [TestCase(LeaderboardScope.Following)]
    public async Task ForeignScoreSaberOwnerCannotWarmOrTransferFilteredSelection(LeaderboardScope scope)
    {
        using var client = new HttpClient(new NoRequests());
        using var transport = new LeaderboardHttpTransport(client);
        var navigation = ShadowNavigation.FromScoreSaber(Map, scope, 3, false, false, "foreign")!;
        Assert.That(await new ScopeResolver(transport, new Local()).ResolveObservedAsync(navigation, CancellationToken.None), Is.Null);
    }

    private sealed class Local : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken token) =>
            Task.FromResult<PlayerIdentity?>(new PlayerIdentity("Platform", "local"));
    }
    private sealed class NoRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            throw new AssertionException("No HTTP expected for navigation.");
    }
}
