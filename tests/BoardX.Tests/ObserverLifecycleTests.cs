using System.Reflection;
using BoardX;
using BoardX.Core;
using HMUI;
using NUnit.Framework;
using SiraUtil.Affinity;

namespace BoardX.Tests;

[NonParallelizable]
public sealed class ObserverLifecycleTests
{
    private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private ScoreSaberObserver _observer = null!;
    private BoardLeaderboard _board = null!;
    private MapSelectionObserver _selection = null!;
    private readonly List<LeaderboardScope> _published = new();
    private readonly List<string> _skipped = new();

    [SetUp]
    public void SetUp()
    {
        _published.Clear(); _skipped.Clear();
        _observer = new ScoreSaberObserver();
        _board = new BoardLeaderboard { Observer = _observer };
        _selection = new MapSelectionObserver(_board, new IPA.Logging.Logger());
        Set("_active", _observer);
        Set("_canObserve", (Func<bool>)(() => _board.Detail?.isActiveAndEnabled == true && _board.AcceptSelection));
        Set("_publish", (Action<BeatmapKey, int, LeaderboardScope, bool, string?, IReadOnlyList<SnapshotRow>?>)
            ((key, page, scope, hide, owner, rows) => _published.Add(scope)));
        Set("_incompatible", (Action<string>)(reason => _skipped.Add(reason)));
        Set("_diagnostic", (Action<string>)(reason => _skipped.Add(reason)));
    }

    [TearDown] public void TearDown() => _observer.Dispose();
    private void Set(string name, object value) => typeof(ScoreSaberObserver).GetField(name, Private)!.SetValue(_observer, value);
    private static void Hook(string name, params object[] args) => typeof(ScoreSaberObserver).GetMethod(name, Private)!.Invoke(null, args);
    private void Selection(string method, StandardLevelDetailView view)
    {
        var callback = typeof(MapSelectionObserver).GetMethods(Private).SingleOrDefault(m => m.GetCustomAttribute<AffinityPatch>()?.Method == method);
        callback?.Invoke(_selection, new object[] { view });
    }
    private static object Publish(string scope, ViewController? view = null, object? current = null, bool hide = false, string region = "country", string? owner = "local", object[]? scores = null)
    {
        var key = new BeatmapKey(1);
        var state = new { IsLoaded = true, Leaderboard = new { LeaderboardInfo = new { BeatmapKey = key,
            Leaderboard = new { RealmId = 2 } }, Scores = scores ?? Array.Empty<object>() } };
        var presenter = new { _leaderboardViewController = view ?? new ViewController(), _leaderboardSession = new {
            CurrentState = current ?? state, _scope = scope, _beatmapKey = key, _page = 3,
            _leaderboardLoader = new { _leaderboardQueryService = new { _settings = new {
                Current = new { hideNAScoresFromLeaderboard = hide, locationFilterMode = region } },
                _gameSessionService = new { GameSession = new { PlayerId = owner } } } } } };
        Hook("AfterPublished", presenter, state);
        return presenter;
    }

    [TestCase("Global", LeaderboardScope.Global)]
    [TestCase("Country", LeaderboardScope.Country)]
    [TestCase("Friends", LeaderboardScope.Following)]
    public void CoordinatorPublishesOnlyCurrentLoadedPpv3Leaderboard(string scope, LeaderboardScope expected)
    {
        var key = new BeatmapKey(1);
        var view = new ViewController();
        void Change(string status = "Loaded", int realm = 2, bool plays = false, bool stale = false,
            string? selected = null, int selectedRealm = 2, string ranking = "Ranked")
        {
            var state = new { Status = status, Scope = scope, ViewingPlayerPlays = plays, Leaderboard = new {
                LeaderboardInfo = new { BeatmapKey = key, Leaderboard = new { RealmId = realm, Status = ranking } },
                Scores = Array.Empty<object>() } };
            var coordinator = new { _leaderboardViewController = view, _leaderboardSession = new {
                _state = stale ? new object() : state, _scope = selected ?? scope, IsViewingPlayerPlays = plays,
                _realms = new { Id = selectedRealm },
                _beatmapKey = key, _page = 2, _leaderboardLoader = new { _leaderboardQueryService = new {
                    _settings = new { Current = new { hideNAScoresFromLeaderboard = false, locationFilterMode = "country" } },
                    _gameSessionService = new { GameSession = new { PlayerId = "local" } } } } } };
            Hook("AfterPublished", coordinator, state);
        }
        Change();
        Change("Loading");
        Selection("OnEnable", new StandardLevelDetailView());
        Change("Error");
        Change(plays: true);
        Change(realm: 1);
        Change(selectedRealm: 1);
        Change(realm: 1, selectedRealm: 1, ranking: "Unranked");
        Change(stale: true);
        Change(selected: "AroundPlayer");
        Assert.That(_published, Is.Empty);
        Assert.That(_skipped, Does.Contain("unsupportedPlayerPlays").And.Contain("realmUnavailable"));
        Change();
        Change("Empty");
        Change(realm: 1, ranking: "Unranked");
        Assert.That(_published, Is.EqualTo(new[] { expected, expected, expected }));
    }

    [Test]
    public void ReenterSameSelectionWithoutRefreshRestoresAllScoreSaberScopes()
    {
        var detail = new StandardLevelDetailView();
        Selection("RefreshContent", detail);
        Publish("Global"); Publish("Friends");
        Selection("OnDisable", detail);
        Assert.That(_board.Detail, Is.Null);
        Selection("OnEnable", detail); // The installed game does not call RefreshContent here.
        Publish("Global"); Publish("Country"); Publish("Friends");
        Assert.That(_published, Is.EqualTo(new[] { LeaderboardScope.Global, LeaderboardScope.Following,
            LeaderboardScope.Global, LeaderboardScope.Country, LeaderboardScope.Following }));
    }

    [Test]
    public void PublicationBeforeSelectionIsReplayedByActivationEvent()
    {
        Publish("Country");
        Assert.That(_published, Is.Empty);
        Selection("OnEnable", new StandardLevelDetailView());
        Assert.That(_published, Is.EqualTo(new[] { LeaderboardScope.Country }));
    }

    [Test]
    public void OriginalActivationReplaysPublicationWithoutAnArbitraryDelay()
    {
        Selection("OnEnable", new StandardLevelDetailView());
        var view = new ViewController { isActivated = false };
        Publish("Country", view);
        Assert.That(_published, Is.Empty);
        view.isActivated = true;
        Hook("AfterActivated", view);
        Assert.That(_published, Is.EqualTo(new[] { LeaderboardScope.Country }));
    }

    [Test]
    public void SupersededStateAndHiddenPublicationCannotRestoreOldProvider()
    {
        Selection("OnEnable", new StandardLevelDetailView());
        Publish("Global", current: new object());
        Assert.That(_published, Is.Empty);
        var view = new ViewController { isActivated = false };
        Publish("Friends", view);
        Hook("AfterHidden", view);
        view.isActivated = true;
        Hook("AfterActivated", view);
        _observer.SelectionActivated();
        Assert.That(_published, Is.Empty);
        Publish("Country");
        Assert.That(_published, Is.EqualTo(new[] { LeaderboardScope.Country }));
    }

    [Test]
    public void UnsupportedScopeAndHideNaDoNotPoisonLaterPublications()
    {
        Selection("OnEnable", new StandardLevelDetailView());
        Publish("AroundPlayer"); Publish("Friends", hide: true); Publish("Global", hide: true); Publish("Country", hide: true);
        Assert.That(_published, Is.EqualTo(new[] { LeaderboardScope.Following, LeaderboardScope.Global, LeaderboardScope.Country }));
    }

    [Test]
    public void RegionAndUnknownOwnerAreRejectedWithoutBlockingSupportedCountry()
    {
        Selection("OnEnable", new StandardLevelDetailView());
        Publish("Country", region: "region");
        Publish("Country", owner: null);
        Assert.That(_published, Is.Empty);
        Publish("Country");
        Assert.That(_published, Is.EqualTo(new[] { LeaderboardScope.Country }));
    }

    [Test]
    public void ComparatorFailureCannotEraseNavigationAndCountryDoesNotRequireGlobalRanks()
    {
        Selection("OnEnable", new StandardLevelDetailView());
        var nonContiguous = new object[] { new { Score = new { Rank = 5000 } } };
        Publish("Global", scores: nonContiguous);
        Assert.That(_skipped, Does.Contain("invalidGlobalRanks"));
        Publish("Country", scores: nonContiguous);
        Assert.That(_published, Is.EqualTo(new[] { LeaderboardScope.Global, LeaderboardScope.Country }));
    }

    [Test]
    public void LateDisposeOfRetiredMenuDoesNotClearTheCurrentObserver()
    {
        var retired = _observer;
        _observer = new ScoreSaberObserver();
        Set("_active", _observer);
        Set("_canObserve", (Func<bool>)(() => true));
        Set("_publish", (Action<BeatmapKey, int, LeaderboardScope, bool, string?, IReadOnlyList<SnapshotRow>?>)
            ((key, page, scope, hide, owner, rows) => _published.Add(scope)));
        retired.Dispose(); retired.Dispose();
        Publish("Country");
        Assert.That(_published, Is.EqualTo(new[] { LeaderboardScope.Country }));
    }

    [Test]
    public void DisposedObserverAndOldSelectionDisableCannotClearReplacement()
    {
        var old = new StandardLevelDetailView();
        Selection("OnEnable", old);
        var current = new StandardLevelDetailView();
        Selection("OnEnable", current);
        Selection("OnDisable", old);
        Assert.That(_board.Detail, Is.SameAs(current));
        _observer.Dispose(); _observer.Dispose();
        Publish("Global");
        Assert.That(_published, Is.Empty);
    }
}
