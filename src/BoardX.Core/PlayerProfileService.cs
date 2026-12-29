using System;
using System.Globalization;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

public enum PlayerProfileState { Loading, Available, NotFound, IdentityMismatch, Unsupported, Error, Stale }
public enum PlayerProfileRequest { Open, Country, Refresh, AfterPlay }

public sealed record PlayerProfileSnapshot(RatingProvider Provider, string PlayerId,
    PlayerProfileState State, DateTimeOffset RetrievedAt, string? Name = null, string? Country = null,
    int? GlobalRank = null, int? CountryRank = null, double? Total = null, string? Context = null,
    string? ContextId = null, DateTimeOffset? UpdatedAt = null, ScoreProfile? Details = null,
    double? TechPp = null, double? AccPp = null, double? PassPp = null)
{
    internal bool? BeatLeaderShowBots { get; init; }
}

public sealed class PlayerProfileService(LeaderboardHttpTransport transport, DiagnosticJournal? journal = null,
    Func<DateTimeOffset>? clock = null)
{
    // AccSaber's public /v1/categories/overall maps the Overall code to this ID.
    private const string AccSaberOverallCategoryId = "b0000000-0000-0000-0000-000000000005";
    private static readonly TimeSpan PositiveTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan NegativeTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ManualInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PostPlayInterval = TimeSpan.FromSeconds(30);
    private readonly object _gate = new();
    private Entry[] _entries = { new(), new(), new() };
    private RankingModes _modes = RankingModes.Default;
    private string? _account;

    internal void SetModes(RankingModes modes)
    {
        lock (_gate)
        {
            if (_modes == modes) return;
            if (_modes.BeatLeader != modes.BeatLeader) Reset(RatingProvider.BeatLeader);
            if (_modes.ScoreSaber != modes.ScoreSaber) Reset(RatingProvider.ScoreSaber);
            _modes = modes;
            ++_accountRevision;
        }

        void Reset(RatingProvider provider)
        {
            var previous = _entries[(int)provider];
            _entries[(int)provider] = new Entry { Country = previous.Country };
            previous.Active?.Source.Cancel();
        }
    }
    private long _accountRevision;
    private readonly HashSet<Task> _operations = new();

    private sealed class Entry
    {
        internal PlayerProfileSnapshot? Snapshot;
        internal DiagnosticJournal.CacheUsage? Usage;
        internal DateTimeOffset LastRequest;
        internal string? Country;
        internal long PendingPlay;
        internal Flight? Active;
    }

    private sealed class Flight
    {
        internal readonly CancellationTokenSource Source = new();
        internal readonly TaskCompletionSource<PlayerProfileSnapshot> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<bool> Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Consumers;
    }

    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    public void SetAccount(string? id)
    {
        lock (_gate)
        {
            if (_account == id && id != null) return;
            _accountRevision++;
            _account = id;
            var old = _entries;
            _entries = new Entry[] { new(), new(), new() };
            foreach (var entry in old)
            {
                if (entry.Snapshot is { } snapshot) journal?.CacheRemoved("profile", "contextChange", snapshot.Provider, entry.Usage, 0);
                entry.Active?.Source.Cancel();
            }
        }
    }

    public long AccountRevision { get { lock (_gate) return _accountRevision; } }

    public bool TrySetAccount(string? id, long revision)
    {
        lock (_gate)
        {
            if (revision != _accountRevision) return revision + 1 == _accountRevision && id != null && _account == id;
            if (_account != id) SetAccount(id);
            return true;
        }
    }

    public void MarkAfterPlay(string? id)
    {
        lock (_gate)
            if (id != null && _account == id)
                foreach (var entry in _entries) entry.PendingPlay++;
    }

    public string? GetCountry(RatingProvider provider, string id)
    {
        lock (_gate) return _account == id ? _entries[(int)provider].Country : null;
    }

    public PlayerProfileSnapshot? Peek(RatingProvider provider, string id)
    {
        lock (_gate)
        {
            if (_account != id) return null;
            var snapshot = _entries[(int)provider].Snapshot;
            return snapshot?.State == PlayerProfileState.Available && Now - snapshot.RetrievedAt >= PositiveTtl
                ? snapshot with { State = PlayerProfileState.Stale } : snapshot;
        }
    }

    internal bool CanUseBeatLeaderGlobalPlayer(string id)
    {
        lock (_gate)
        {
            var entry = _entries[(int)RatingProvider.BeatLeader];
            if (_account != id || entry.Active != null || entry.PendingPlay != 0 || entry.Snapshot is not
                { Provider: RatingProvider.BeatLeader, Context: "General", State: PlayerProfileState.Available,
                    BeatLeaderShowBots: false } snapshot || snapshot.PlayerId != id
                || snapshot.Details?.Platform is not (null or "steam")) return false;
            var age = Now - snapshot.RetrievedAt;
            return age >= TimeSpan.Zero && age < PositiveTtl;
        }
    }

    public async Task<PlayerProfileSnapshot> GetAsync(RatingProvider provider, string id, PlayerProfileRequest request,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Entry entry;
        Flight flight;
        bool start;
        var mode = journal?.OperationMode ?? BoardRunMode.Off;
        lock (_gate)
        {
            if (_account != id) throw new OperationCanceledException();
            entry = _entries[(int)provider];
            var saved = Peek(provider, id);
            if (request == PlayerProfileRequest.Open && entry.PendingPlay != 0)
                request = PlayerProfileRequest.AfterPlay;
            var negative = saved?.State is PlayerProfileState.NotFound or PlayerProfileState.IdentityMismatch;
            if ((negative && Now - saved!.RetrievedAt < NegativeTtl)
                || request == PlayerProfileRequest.Country && entry.Country != null
                || request is PlayerProfileRequest.Open or PlayerProfileRequest.Country && saved?.State == PlayerProfileState.Available
                || entry.Active == null && (request == PlayerProfileRequest.Refresh && Now - entry.LastRequest < ManualInterval
                    || request == PlayerProfileRequest.AfterPlay && Now - entry.LastRequest < PostPlayInterval))
            {
                journal?.Record(mode, "profile", request is PlayerProfileRequest.Refresh or PlayerProfileRequest.AfterPlay
                    ? "refreshSuppressed" : negative ? "negativeHit" : saved?.State == PlayerProfileState.Stale ? "staleHit" : "cacheHit", provider, data: mode != BoardRunMode.Off ? entry.Usage?.Hit() : null);
                return saved ?? new(provider, id, PlayerProfileState.Error, Now);
            }
            start = entry.Active == null;
            flight = entry.Active ??= new Flight();
            if (start) _operations.Add(flight.Finished.Task);
            flight.Consumers++;
        }
        if (start) _ = FetchAsync(provider, id, entry, flight, mode);
        else journal?.Record(mode, "profile", "deduplicated", provider);

        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => cancelled.TrySetResult(true));
        try
        {
            await Task.WhenAny(flight.Result.Task, cancelled.Task).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var result = await flight.Result.Task.ConfigureAwait(false);
            lock (_gate)
            {
                if (!ReferenceEquals(entry, _entries[(int)provider])) throw new OperationCanceledException();
                return result;
            }
        }
        finally
        {
            lock (_gate)
                if (--flight.Consumers == 0 && ReferenceEquals(entry.Active, flight))
                {
                    entry.Active = null;
                    flight.Source.Cancel();
                }
        }
    }

    private async Task FetchAsync(RatingProvider provider, string id, Entry entry, Flight flight, BoardRunMode mode)
    {
        var token = flight.Source.Token;
        try
        {
            journal?.Record(mode, "profile", "cacheMiss", provider);
            var playAtSend = 0L;
            var snapshot = await DownloadAsync(provider, id, "playerProfile", token, onSent: () =>
            {
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    entry.LastRequest = Now;
                    playAtSend = entry.PendingPlay;
                }
            }).ConfigureAwait(false);
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(entry.Active, flight)) throw new OperationCanceledException();
                var old = entry.Snapshot;
                var oldCountry = entry.Country;
                if (snapshot.State is PlayerProfileState.NotFound or PlayerProfileState.IdentityMismatch)
                    entry.Country = null;
                else if (snapshot.Country != null)
                    entry.Country = snapshot.Country;
                if (snapshot.State is PlayerProfileState.Available or PlayerProfileState.NotFound or PlayerProfileState.IdentityMismatch
                    && entry.PendingPlay == playAtSend)
                    entry.PendingPlay = 0;
                if (snapshot.State == PlayerProfileState.Error &&
                    old?.State is PlayerProfileState.Available or PlayerProfileState.Stale)
                    snapshot = old with { State = PlayerProfileState.Stale };
                if (old != null && snapshot.State != PlayerProfileState.Stale) journal?.CacheRemoved("profile", "refresh", provider, entry.Usage, 1);
                if (snapshot.State != PlayerProfileState.Stale) entry.Usage = journal?.NewCacheUsage();
                entry.Snapshot = snapshot;
                entry.Active = null;
                journal?.Record(mode, "profile", snapshot.State == PlayerProfileState.Available ? "refreshed" : snapshot.State.ToString(), provider);
                if (oldCountry != entry.Country)
                    journal?.Record(mode, "profile", "countryChanged", provider);
                flight.Result.TrySetResult(snapshot);
            }
        }
        catch (OperationCanceledException)
        {
            journal?.Record(mode, "profile", "cancelled", provider);
            flight.Result.TrySetCanceled();
        }
        catch (Exception error)
        {
            flight.Result.TrySetException(error);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(entry.Active, flight)) entry.Active = null;
                flight.Source.Dispose();
                _operations.Remove(flight.Finished.Task);
                flight.Finished.TrySetResult(true);
            }
        }
    }

    public Task DrainAsync()
    {
        lock (_gate) return Task.WhenAll(_operations);
    }

    internal async Task<PlayerProfileSnapshot> DownloadAsync(RatingProvider provider, string id, string kind,
        CancellationToken token, string? correlation = null, Func<bool>? canSend = null, Action? onSent = null,
        TimeSpan? queueBudget = null)
    {
        RankingModes modes;
        lock (_gate) modes = _modes;
        var key = Uri.EscapeDataString(id);
        var url = provider switch
        {
            RatingProvider.BeatLeader => "https://api.beatleader.com/player/" + key + "?stats=false"
                + (modes.BeatLeader == "general" ? "" : "&leaderboardContext=" + modes.ContextParameter),
            RatingProvider.ScoreSaber => "https://scoresaber.com/api/v2/players/" + key + "/basic?" + modes.RealmParameter,
            RatingProvider.AccSaberReloaded => "https://api.accsaber.com/v1/users/" + key + "?statistics=true",
            _ => null
        };
        if (url == null) return new(provider, id, PlayerProfileState.Unsupported, Now);
        try
        {
            var json = await transport.GetAsync(provider, url, token, kind: kind, correlation: correlation,
                canSend: canSend, onSent: onSent, queueBudget: queueBudget).ConfigureAwait(false);
            var result = transport.Parse(provider, kind, () => Parse(provider, id, json, default, modes), response: json);
            return result with { RetrievedAt = Now };
        }
        catch (ProviderException error) when (error.StatusCode == 404)
        { return new(provider, id, PlayerProfileState.NotFound, Now); }
        catch (JsonException)
        {
            journal?.Record(journal.OperationMode, "profile", "parseFailure", provider);
            return new(provider, id, PlayerProfileState.Error, Now);
        }
        catch (Exception error) when (error is ProviderException or HttpRequestException or System.IO.IOException)
        { return new(provider, id, PlayerProfileState.Error, Now); }
    }

    internal static PlayerProfileSnapshot Parse(RatingProvider provider, string id, string json, DateTimeOffset now, RankingModes? modes = null)
        => Parse(provider, id, ScoreJson.Read(json), now, modes ?? RankingModes.Default);

    internal static PlayerProfileSnapshot Parse(RatingProvider provider, string id, JObject root, DateTimeOffset now, RankingModes modes)
    {
        if (ScoreJson.Id(root["id"]) != id)
            return new(provider, id, PlayerProfileState.IdentityMismatch, now);

        if (provider == RatingProvider.AccSaberReloaded)
        {
            JObject? overall = null;
            if (root["statistics"] is JArray categories)
                foreach (var category in categories)
                    if (category is JObject stats && Text(stats["categoryId"]) == AccSaberOverallCategoryId
                        && Identifier(stats["userId"]) == id)
                    {
                        overall = stats;
                        break;
                    }

            return new(provider, id, PlayerProfileState.Available, now, Country: ScoreJson.Country(root["country"]),
                GlobalRank: Rank(overall?["ranking"]), CountryRank: Rank(overall?["countryRanking"]),
                Total: Total(overall?["ap"]), Context: "Overall", ContextId: Text(overall?["categoryId"]),
                UpdatedAt: ScoreDisplay.IsoTimestamp(Text(overall?["updatedAt"])));
        }

        var ss = provider == RatingProvider.ScoreSaber;
        var metrics = ss ? root["stats"] as JObject : root;
        if (ss && metrics != null && Identifier(metrics["realmId"]) != modes.ScoreSaber.ToString(CultureInfo.InvariantCulture))
            metrics = null;
        var details = ScoreJson.Profile(root, provider);
        return new(provider, id, PlayerProfileState.Available, now, details?.Name, details?.Country,
            Rank(metrics?["rank"]), Rank(metrics?["countryRank"]), Total(metrics?[ss ? "totalPP" : "pp"]),
            ss ? Text(metrics?["realmName"]) : modes.ContextName, Identifier(metrics?["realmId"]),
            ScoreDisplay.IsoTimestamp(Text(root["updatedAt"])), details,
            ss ? null : ScoreJson.FiniteNumber(root["techPp"]),
            ss ? null : ScoreJson.FiniteNumber(root["accPp"]),
            ss ? null : ScoreJson.FiniteNumber(root["passPp"]))
        {
            BeatLeaderShowBots = !ss && root["profileSettings"] is JObject settings
                && settings["showBots"] is { Type: JTokenType.Boolean } enabled ? enabled.Value<bool>() : null
        };
    }

    private static string? Text(JToken? value) => value?.Type == JTokenType.String ? value.Value<string>() : null;
    private static string? Identifier(JToken? value) =>
        value?.Type is JTokenType.String or JTokenType.Integer ? ScoreJson.Id(value) : null;
    private static int? Rank(JToken? value) =>
        value?.Type == JTokenType.Integer && int.TryParse(value.ToString(Formatting.None), NumberStyles.None,
            CultureInfo.InvariantCulture, out var rank) ? rank : null;
    private static double? Total(JToken? value) =>
        value?.Type is JTokenType.Float or JTokenType.Integer
        && double.TryParse(value.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out var total)
        && total >= 0 && !double.IsInfinity(total) ? total : null;
}
