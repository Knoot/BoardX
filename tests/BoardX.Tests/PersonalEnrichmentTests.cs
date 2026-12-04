using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class PersonalEnrichmentTests
{
    private const string Id = "local";
    private static MapContext Map() => new(new string('a', 40), "ExpertPlus", "Standard");
    private static SecondaryScore Score(SecondaryQuery q, string? id = null) => new(q,
        new PlayerIdentity(q.Provider.ToString(), id ?? q.PlayerId), "secondary", 90000, .9, 100, "time", "", rank: 51);
    private sealed class Local : ILocalPlayerSource
    {
        public Task<PlayerIdentity?> GetAsync(CancellationToken token) => Task.FromResult<PlayerIdentity?>(new("Platform", Id));
    }
    private sealed class Primary(bool onPage) : ILeaderboardProvider
    {
        public int Calls;
        public Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken token)
        {
            ++Calls;
            return Task.FromResult(new LeaderboardPage(query, new[] {
                new ScoreRow(new PlayerIdentity(query.ProviderName, onPage ? Id : "other"), "primary", "Fixture",
                    1, 95000, .95, 120, "primary time", "NF") }, 100, DateTimeOffset.UtcNow));
        }
    }
    private sealed class Personal : IPersonalScoreProvider
    {
        public int Calls;
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token)
        { ++Calls; return Task.FromResult<SecondaryScore?>(Score(query)); }
    }
    private sealed class Secondary : ISecondaryScoreProvider
    {
        public int Calls;
        public Func<SecondaryQuery, Task<SecondaryScore?>> Load = q => Task.FromResult<SecondaryScore?>(Score(q));
        public Task<SecondaryScore?> LoadAsync(SecondaryQuery query, CancellationToken token) { ++Calls; return Load(query); }
    }

    [TestCase(RatingProvider.BeatLeader, false)]
    [TestCase(RatingProvider.ScoreSaber, false)]
    [TestCase(RatingProvider.BeatLeader, true)]
    [TestCase(RatingProvider.ScoreSaber, true)]
    public void OffPageGetsTwoSecondaryLookupsWhileOnPageReusesVisibleRow(RatingProvider provider, bool onPage) => CoreTests.OwnerThread.Run(async () =>
    {
        var primary = new Primary(onPage); var personal = new Personal(); var secondary = new Secondary();
        var session = new LeaderboardSession(primary, enricher: new SecondaryEnricher(secondary), personal: new PersonalScoreLoader(new Local(), personal));
        var query = new LeaderboardQuery(provider, Map());
        await session.ShowAsync(query);
        var own = session.Personal!;
        Assert.That(session.State.Page!.Rows.Single().ScoreId, Is.EqualTo("primary"));
        Assert.That(session.State.Page.Rows.Single().Rank, Is.EqualTo(1));
        Assert.That(session.State.Page.Rows.Single().Pp, Is.EqualTo(120));
        Assert.That(own.FromPage, Is.EqualTo(onPage));
        Assert.That(personal.Calls, Is.EqualTo(onPage ? 0 : 1));
        Assert.That(secondary.Calls, Is.EqualTo(onPage ? 2 : 4));
        var row = onPage ? session.Enrichment!.Rows.Single() : own.Secondary!;
        Assert.That(row.OtherRating.Provider, Is.EqualTo(provider == RatingProvider.BeatLeader ? RatingProvider.ScoreSaber : RatingProvider.BeatLeader));
        Assert.That(row.OtherRating.Status, Is.EqualTo(SecondaryStatus.Available));
        Assert.That(row.AccSaber.Status, Is.EqualTo(SecondaryStatus.Available));
        Assert.That(row.AccSaber.PlayMatch, Is.EqualTo(PlayMatchStatus.Unknown));
        if (!onPage) Assert.That(own.Score!.Rank, Is.EqualTo(51));
        await session.ShowAsync(query, refresh: true);
        Assert.That(primary.Calls, Is.EqualTo(2));
        Assert.That(personal.Calls, Is.EqualTo(onPage ? 0 : 2));
        Assert.That(secondary.Calls, Is.EqualTo(onPage ? 4 : 8));
        session.Hide(); await session.DrainAsync();
    });

    [TestCase("missing", SecondaryStatus.NotFound)]
    [TestCase("mismatch", SecondaryStatus.IdentityMismatch)]
    [TestCase("unranked", SecondaryStatus.Unranked)]
    [TestCase("outage", SecondaryStatus.Error)]
    [TestCase("wrong-query", SecondaryStatus.Error)]
    public void SecondaryFailureDoesNotReplacePersonalOrPrimaryResult(string kind, SecondaryStatus status) => CoreTests.OwnerThread.Run(async () =>
    {
        var secondary = new Secondary { Load = q => q.PlayerId != Id ? Task.FromResult<SecondaryScore?>(Score(q)) : kind switch
        {
            "missing" => Task.FromResult<SecondaryScore?>(null),
            "mismatch" => Task.FromResult<SecondaryScore?>(Score(q, "linked-different")),
            "unranked" => Task.FromException<SecondaryScore?>(new ProviderException("unranked", unsupported: true, unranked: true)),
            "wrong-query" => Task.FromResult<SecondaryScore?>(Score(new SecondaryQuery(q.Provider, Map(), "wrong"))),
            _ => Task.FromException<SecondaryScore?>(new ProviderException("outage", 503))
        } };
        var session = new LeaderboardSession(new Primary(false), enricher: new SecondaryEnricher(secondary),
            personal: new PersonalScoreLoader(new Local(), new Personal()));
        await session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map()));
        Assert.That(session.State.Status, Is.EqualTo(LoadStatus.Ready));
        Assert.That(session.Personal!.Status, Is.EqualTo(PersonalStatus.Available));
        Assert.That(session.Personal.Score!.Accuracy, Is.EqualTo(.9));
        Assert.That(session.Personal.Secondary!.OtherRating.Status, Is.EqualTo(status));
        Assert.That(session.Personal.Secondary.AccSaber.Status, Is.EqualTo(status));
        Assert.That(session.Enrichment!.Rows.Single().OtherRating.Status, Is.EqualTo(SecondaryStatus.Available));
        Assert.That(session.Enrichment.Rows.Single().AccSaber.Status, Is.EqualTo(SecondaryStatus.Available));
        session.Hide();
    });

    [Test]
    public void HideRejectsLateOffPageEnrichmentWithoutCachingOrNotifications() => CoreTests.OwnerThread.Run(async () =>
    {
        var started = new TaskCompletionSource<SecondaryQuery>(); var response = new TaskCompletionSource<SecondaryScore?>();
        var secondary = new Secondary { Load = q =>
        {
            if (q.PlayerId != Id) return Task.FromResult<SecondaryScore?>(Score(q));
            started.SetResult(q); return response.Task;
        } };
        var enricher = new SecondaryEnricher(secondary);
        var session = new LeaderboardSession(new Primary(false), enricher: enricher, personal: new PersonalScoreLoader(new Local(), new Personal()));
        var load = session.ShowAsync(new LeaderboardQuery(RatingProvider.BeatLeader, Map()));
        var query = await started.Task;
        session.Hide(); session.ClearCache();
        var late = 0;
        session.PersonalChanged += _ => ++late;
        response.SetResult(Score(query));
        await load; await session.DrainAsync();
        Assert.That(late, Is.Zero);
        Assert.That(enricher.CacheCount, Is.Zero);
        Assert.That(session.PendingCount, Is.Zero);
    });
}
