using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ShadowNavigationTests
{
    private const string Owner = "local";
    private static readonly MapContext Map = new(new string('a', 40), "Expert", "Standard");

    [TestCase("Global", LeaderboardScope.Global)]
    [TestCase("country", LeaderboardScope.Country)]
    [TestCase("FRIENDS", LeaderboardScope.Following)]
    public void BeatLeaderUsesNamedScopeAndPreservesDeepPage(string scope, LeaderboardScope expected)
    {
        var navigation = ShadowNavigation.FromBeatLeader(Map, Owner, "general", scope, 7)!;
        Assert.That(navigation.Query.Selection, Is.EqualTo(expected));
        Assert.That(navigation.Query.PageNumber, Is.EqualTo(7));
        Assert.That(navigation.Query.Map, Is.EqualTo(Map));
        Assert.That(navigation.Owner, Is.EqualTo(Owner));
    }

    [TestCase("general")]
    [TestCase("modifiers")]
    public void BeatLeaderRequestArgumentsPreserveGlobalPageThree(string wireContext)
    {
        var navigation = ShadowNavigation.FromBeatLeaderRequest(Map.Hash.ToUpperInvariant(), Map.Difficulty,
            Map.Mode, Owner, wireContext, "global", 3);
        Assert.That(navigation?.Inherit("BL", Map), Is.EqualTo(new LeaderboardQuery(RatingProvider.BeatLeader, Map, 3)));
        Assert.That(ShadowNavigation.FromBeatLeaderRequest(Map.Hash + "_WIP", Map.Difficulty,
            Map.Mode, Owner, "general", "global", 3), Is.Null);
    }

    [TestCase("general", "Clan", 2)]
    [TestCase("general", "1", 2)]
    [TestCase("nopause", "Global", 2)]
    [TestCase("standard", "Global", 2)]
    [TestCase("unknown", "Global", 2)]
    [TestCase("general", "Global", 0)]
    public void UnsupportedNavigationIsNotReinterpreted(string context, string scope, int page) =>
        Assert.That(ShadowNavigation.FromBeatLeader(Map, Owner, context, scope, page), Is.Null);

    [TestCase("Auto", RatingProvider.BeatLeader, 5)]
    [TestCase("BL", RatingProvider.BeatLeader, 5)]
    [TestCase("SS", RatingProvider.ScoreSaber, 1)]
    public void HandoffUsesRuntimeScopeAndOnlyInheritsOrderWithinProvider(string configured, RatingProvider provider, int page)
    {
        var country = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 5, LeaderboardScope.Country, "US", Owner);
        var inherited = new ShadowNavigation(country, Owner).Inherit(configured, Map);
        Assert.That(inherited.Provider, Is.EqualTo(provider));
        Assert.That(inherited.PageNumber, Is.EqualTo(page));
        Assert.That(inherited.Selection, Is.EqualTo(LeaderboardScope.Country));
        Assert.That(inherited.Country, Is.EqualTo(page == 5 ? "US" : null));
        Assert.That(inherited.PlayerId, Is.EqualTo(page == 5 ? Owner : null));
        Assert.That(country.PageNumber, Is.EqualTo(5));
    }

    [Test]
    public void IncompatibleProviderKeepsFollowingExplicitlyUnsupported()
    {
        var navigation = ShadowNavigation.FromBeatLeader(Map, Owner, "general", "friends", 3)!;
        var inherited = navigation.Inherit("SS", Map);
        Assert.That(inherited.Provider, Is.EqualTo(RatingProvider.ScoreSaber));
        Assert.That(inherited.Selection, Is.EqualTo(LeaderboardScope.Following));
        Assert.That(inherited.PageNumber, Is.EqualTo(1));
    }

    [TestCase("Hard", "Standard")]
    [TestCase("Expert", "OneSaber")]
    public void ChangedDifficultyOrCharacteristicCannotReusePageOrder(string difficulty, string characteristic)
    {
        var navigation = ShadowNavigation.FromBeatLeader(Map, Owner, "general", "global", 7)!;
        var target = new MapContext(Map.Hash, difficulty, characteristic);
        Assert.That(navigation.Inherit("Auto", target).PageNumber, Is.EqualTo(1));
        Assert.That(navigation.Query.Map.Equals(target), Is.False);
    }

    [TestCase("country")]
    [TestCase("friends")]
    public async Task ForeignOwnerCannotWarmFilteredSelection(string scope)
    {
        using var client = new HttpClient(new NoRequests());
        using var transport = new LeaderboardHttpTransport(client);
        var resolver = new ScopeResolver(transport, new Local());
        var navigation = ShadowNavigation.FromBeatLeader(Map, "other", "general", scope, 2)!;
        Assert.That(await resolver.ResolveObservedAsync(navigation, CancellationToken.None), Is.Null);
        Assert.That(ShadowNavigation.FromBeatLeader(Map, null, "general", scope, 2), Is.Null);
    }

    [Test]
    public async Task FollowingResolvesTheExactLocalOwnerWithoutProfileRequest()
    {
        using var client = new HttpClient(new NoRequests());
        using var transport = new LeaderboardHttpTransport(client);
        var navigation = ShadowNavigation.FromBeatLeader(Map, Owner, "general", "friends", 3)!;
        var query = await new ScopeResolver(transport, new Local()).ResolveObservedAsync(navigation, CancellationToken.None);
        Assert.That(query?.PlayerId, Is.EqualTo(Owner));
        Assert.That(query?.PageNumber, Is.EqualTo(3));
    }

    [Test]
    public void SameSessionHandoffReusesInFlightAndReadyWorkButRefreshesAtTtl() => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var provider = new Primary(() => now);
        var blocks = new LeaderboardBlockCache(now: () => now);
        var session = new LeaderboardSession(provider, () => now, blocks: blocks);
        var shadow = ShadowNavigation.FromBeatLeader(Map, Owner, "general", "friends", 3)!;
        var active = session.ShowAsync(shadow.Query);
        await provider.Started.Task;
        var inherited = shadow.Inherit("Auto", Map);
        Assert.That(session.HasActiveLoad(inherited), Is.True);
        Assert.That(session.ShowAsync(inherited), Is.SameAs(active));
        provider.Release.SetResult(true);
        await active;
        Assert.That(session.HasFreshPage(inherited), Is.True);
        Assert.That(session.ShowAsync(inherited), Is.SameAs(active));
        Assert.That(provider.Calls, Is.EqualTo(1));
        now = now.AddMinutes(2);
        Assert.That(session.HasFreshPage(inherited), Is.False);
        await session.ShowAsync(inherited);
        Assert.That(provider.Calls, Is.EqualTo(2));
        Assert.That(session.State.Page?.Query.PageNumber, Is.EqualTo(3));
    });

    [TestCase("global", LeaderboardScope.Global, 2, "ready", false, 143)]
    [TestCase("country", LeaderboardScope.Country, 3, "active", false, 143)]
    [TestCase("friends", LeaderboardScope.Following, 1, "missing", true, 161)]
    [TestCase("friends", LeaderboardScope.Following, 3, "expired", true, 167)]
    public void IntermediateDestinationDoesNotTriggerIndependentFallback(string scope, LeaderboardScope selection,
        int page, string cache, bool hideFirst, int elapsedMs) => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var provider = new Primary(() => now);
        var session = new LeaderboardSession(provider, () => now);
        ShadowNavigation? current = ShadowNavigation.FromBeatLeader(Map, Owner, "general", scope, page)!;
        var transition = new ShadowHandoffTransition();
        if (cache is "ready" or "expired") provider.Release.SetResult(true);
        var shadowLoad = cache == "missing" ? null : session.ShowAsync(current.Query);
        if (cache is "ready" or "expired") await shadowLoad!;
        if (cache == "expired") now = now.AddMinutes(2);

        void Destination(LeaderboardDestination destination, bool confirmed)
        {
            if (transition.OnDestination(destination, confirmed, current?.Query.Provider) == DestinationDecision.Intermediate)
                transition.OnOriginalHidden(now);
        }

        if (hideFirst) transition.OnOriginalHidden(now);
        Destination(LeaderboardDestination.Other, false);
        Destination(LeaderboardDestination.BeatLeader, true);
        Destination(LeaderboardDestination.BoardX, false);
        Destination(LeaderboardDestination.ScoreSaber, false);
        Destination(LeaderboardDestination.ScoreSaber, true);
        transition.OnOriginalHidden(now);
        transition.OnOriginalHidden(now.AddMilliseconds(50));
        Destination(LeaderboardDestination.BoardX, true);
        Destination(LeaderboardDestination.BoardX, true);

        var target = current != null && transition.CanTransfer(now.AddMilliseconds(elapsedMs))
            ? current.Inherit("Auto", Map) : new LeaderboardQuery(RatingProvider.ScoreSaber, Map, 1);
        var normalLoad = session.ShowAsync(target);
        if (!provider.Release.Task.IsCompleted) provider.Release.SetResult(true);
        await normalLoad;
        if (shadowLoad != null) await shadowLoad;
        await session.DrainAsync();
        Assert.That(target.Provider, Is.EqualTo(RatingProvider.BeatLeader), "Independent fallback");
        Assert.That(target.Selection, Is.EqualTo(selection));
        Assert.That(target.PageNumber, Is.EqualTo(page));
        if (cache is "active" or "ready") Assert.That(normalLoad, Is.SameAs(shadowLoad));
        Assert.That(session.State.Page?.Query, Is.EqualTo(target));
        Assert.That(provider.Calls, Is.EqualTo(cache == "expired" ? 2 : 1));
    });

    [TestCase(100, true)]
    [TestCase(500, true)]
    [TestCase(999, true)]
    [TestCase(1000, false)]
    [TestCase(1001, false)]
    public void IntermediateAndDuplicateEventsDoNotExtendGrace(int elapsedMs, bool expected)
    {
        var transition = new ShadowHandoffTransition();
        var hiddenAt = DateTimeOffset.UnixEpoch;
        transition.OnOriginalHidden(hiddenAt);
        foreach (var confirmed in new[] { false, true, true })
        {
            if (transition.OnDestination(LeaderboardDestination.BeatLeader, confirmed, RatingProvider.ScoreSaber)
                == DestinationDecision.Intermediate)
                transition.OnOriginalHidden(hiddenAt.AddMilliseconds(20));
        }
        transition.OnDestination(LeaderboardDestination.BoardX, false, RatingProvider.ScoreSaber);
        transition.OnDestination(LeaderboardDestination.BoardX, true, RatingProvider.ScoreSaber);
        Assert.That(transition.CanTransfer(hiddenAt.AddMilliseconds(elapsedMs)), Is.EqualTo(expected));
    }

    [TestCase(RatingProvider.BeatLeader, nameof(LeaderboardDestination.ScoreSaber))]
    [TestCase(RatingProvider.ScoreSaber, nameof(LeaderboardDestination.BeatLeader))]
    [TestCase(RatingProvider.BeatLeader, nameof(LeaderboardDestination.Other))]
    [TestCase(RatingProvider.ScoreSaber, nameof(LeaderboardDestination.Other))]
    public void OnlyConfirmedDifferentDestinationMarksIntermediate(RatingProvider source, string target)
    {
        var destination = Enum.Parse<LeaderboardDestination>(target);
        var transition = new ShadowHandoffTransition();
        Assert.That(transition.OnDestination(destination, false, source), Is.EqualTo(DestinationDecision.Retain));
        Assert.That(transition.OnDestination(destination, true, source), Is.EqualTo(DestinationDecision.Intermediate));
        Assert.That(transition.OnDestination(LeaderboardDestination.BoardX, true, null), Is.EqualTo(DestinationDecision.Retain));
    }

    [Test]
    public void RapidMapChangeCannotPublishTheLateFirstMap() => CoreTests.OwnerThread.Run(async () =>
    {
        var provider = new Primary(() => DateTimeOffset.UtcNow);
        var session = new LeaderboardSession(provider);
        var first = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 3);
        var second = new LeaderboardQuery(RatingProvider.BeatLeader, new MapContext(Map.Hash, "Hard", Map.Mode), 1);
        var old = session.ShowAsync(first);
        await provider.Started.Task;
        var current = session.ShowAsync(second);
        provider.Release.SetResult(true);
        await Task.WhenAll(old, current);
        Assert.That(session.State.Page?.Query, Is.EqualTo(second));
    });

    [TestCase("global", LeaderboardScope.Global, 191)]
    [TestCase("friends", LeaderboardScope.Following, 450)]
    [TestCase("country", LeaderboardScope.Country, 364)]
    public void TransferWithoutDestinationHookSurvivesTheObservedActivationDelay(string scope, LeaderboardScope expected, int delayMs)
    {
        var navigation = ShadowNavigation.FromBeatLeader(Map, Owner, "modifiers", scope, 3)!;
        var transition = new ShadowHandoffTransition();
        var hiddenAt = DateTimeOffset.UtcNow;

        Assert.That(transition.OnOriginalHidden(hiddenAt), Is.True);
        Assert.That(transition.CanTransfer(hiddenAt.AddMilliseconds(delayMs)), Is.True);
        var handedOff = navigation.Inherit("BL", Map);
        Assert.That(handedOff.Selection, Is.EqualTo(expected));
        Assert.That(handedOff.PageNumber, Is.EqualTo(3));
    }

    [Test]
    public void DuplicateHideAndLateDestinationDoNotExtendTheTransferWindow()
    {
        var transition = new ShadowHandoffTransition();
        var hiddenAt = DateTimeOffset.UtcNow;
        Assert.That(transition.OnOriginalHidden(hiddenAt), Is.True);
        Assert.That(transition.OnOriginalHidden(hiddenAt.AddMilliseconds(400)), Is.False);
        Assert.That(transition.Arm(), Is.True);
        Assert.That(transition.Arm(), Is.False);
        transition.Disarm();

        Assert.That(transition.CanTransfer(hiddenAt.AddMilliseconds(999)), Is.True);
        Assert.That(transition.CanTransfer(hiddenAt.AddSeconds(1)), Is.False);
        transition.Reset();
        Assert.That(transition.OriginalHidden, Is.False);
    }

    [Test]
    public void IndependentPageNeverUsesAnInheritedOrder()
    {
        var ownFirst = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 1);
        var ownPage = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 2);
        var original = ShadowNavigation.FromBeatLeader(Map, Owner, "modifiers", "country", 4)!;
        var inherited = original.Inherit("Auto", Map);

        Assert.That(inherited.PageNumber, Is.EqualTo(4));
        Assert.That(PageNavigation.RestoreIndependentPage(ownFirst, ownPage), Is.EqualTo(ownPage));
        Assert.That(PageNavigation.RestoreIndependentPage(ownFirst, null), Is.EqualTo(ownFirst));
        Assert.That(PageNavigation.RestoreIndependentPage(ownFirst, inherited), Is.EqualTo(ownFirst));
    }

    [TestCase("US", Owner, 4)]
    [TestCase("US", "other", 1)]
    [TestCase("GB", Owner, 1)]
    public void IndependentCountryPageRequiresTheResolvedOwnerAndCountry(string country, string owner, int expected)
    {
        var previous = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 4, LeaderboardScope.Country, "US", Owner);
        var resolved = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 1, LeaderboardScope.Country, country, owner);
        Assert.That(PageNavigation.RestoreIndependentPage(resolved, previous).PageNumber, Is.EqualTo(expected));
    }

    [Test]
    public void IndependentMatchingQueryReusesTheWarmShadowBlockWithoutContextTransfer() => CoreTests.OwnerThread.Run(async () =>
    {
        var now = DateTimeOffset.UtcNow;
        var provider = new Primary(() => now);
        provider.Release.SetResult(true);
        var blocks = new LeaderboardBlockCache(now: () => now);
        var session = new LeaderboardSession(provider, () => now, blocks: blocks);
        var original = ShadowNavigation.FromBeatLeader(Map, Owner, "modifiers", "global", 3)!;
        await session.ShowAsync(original.Query);

        Assert.That(BoardRunPolicy.CanHandoff(true, true, false), Is.False);
        var independent = new LeaderboardQuery(RatingProvider.BeatLeader, Map, 1);
        Assert.That(session.CanRetainDuringScopeResolution(independent), Is.True);
        await session.ShowAsync(PageNavigation.RestoreIndependentPage(independent, null));
        Assert.That(session.State.Page?.PageNumber, Is.EqualTo(1));
        Assert.That(provider.Calls, Is.EqualTo(1));
    });

    private sealed class Local : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken token) =>
            Task.FromResult<PlayerIdentity?>(new PlayerIdentity("Platform", Owner));
    }

    private sealed class NoRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new AssertionException("No HTTP request expected.");
    }

    private sealed class Primary(Func<DateTimeOffset> now) : ILeaderboardProvider
    {
        internal int Calls;
        internal readonly TaskCompletionSource<bool> Started = new();
        internal readonly TaskCompletionSource<bool> Release = new();

        public async Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token)
        {
            ++Calls;
            Started.TrySetResult(true);
            await Release.Task;
            return new LeaderboardPage(query, Array.Empty<ScoreRow>(), 100, now());
        }
    }
}
