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
    string? ContextId = null, DateTimeOffset? UpdatedAt = null, ScoreProfile? Details = null);

public sealed class PlayerProfileService(LeaderboardHttpTransport transport, DiagnosticJournal? journal = null,
    Func<DateTimeOffset>? clock = null)
{
    private static readonly TimeSpan PositiveTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan NegativeTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ManualInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PostPlayInterval = TimeSpan.FromSeconds(30);
    private readonly object _gate = new();
    private Entry[] _entries = { new(), new(), new() };
    private string? _account;
    private readonly HashSet<Task> _operations = new();

    private sealed class Entry
    {
        internal PlayerProfileSnapshot? Snapshot;
        internal DateTimeOffset LastRequest;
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
            if (_account == id) return;
            _account = id;
            var old = _entries;
            _entries = new Entry[] { new(), new(), new() };
            foreach (var entry in old) entry.Active?.Source.Cancel();
        }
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
            var negative = saved?.State is PlayerProfileState.NotFound or PlayerProfileState.IdentityMismatch;
            if (saved != null && ((negative && Now - saved.RetrievedAt < NegativeTtl)
                || request == PlayerProfileRequest.Country && saved.Country != null
                || request is PlayerProfileRequest.Open or PlayerProfileRequest.Country && saved.State == PlayerProfileState.Available
                || request == PlayerProfileRequest.Refresh && Now - entry.LastRequest < ManualInterval
                || request == PlayerProfileRequest.AfterPlay && Now - entry.LastRequest < PostPlayInterval))
            {
                journal?.Record(mode, "profile", request is PlayerProfileRequest.Refresh or PlayerProfileRequest.AfterPlay
                    ? "refreshSuppressed" : "cacheHit", provider);
                return saved;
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
            return await flight.Result.Task.ConfigureAwait(false);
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
            var snapshot = await DownloadAsync(provider, id, "playerProfile", token).ConfigureAwait(false);
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(entry.Active, flight)) throw new OperationCanceledException();
                var old = entry.Snapshot;
                entry.LastRequest = Now;
                if (snapshot.State == PlayerProfileState.Error &&
                    old?.State is PlayerProfileState.Available or PlayerProfileState.Stale)
                    snapshot = old with { State = PlayerProfileState.Stale };
                entry.Snapshot = snapshot;
                entry.Active = null;
                journal?.Record(mode, "profile", snapshot.State == PlayerProfileState.Available ? "refreshed" : snapshot.State.ToString(), provider);
                if (old?.Country != null && snapshot.Country != null && old.Country != snapshot.Country)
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

    public bool CanRefreshAfterPlay(RatingProvider provider, string id)
    {
        lock (_gate)
        {
            if (_account != id) return false;
            var entry = _entries[(int)provider];
            return Now - entry.LastRequest >= PostPlayInterval;
        }
    }

    internal async Task<PlayerProfileSnapshot> DownloadAsync(RatingProvider provider, string id, string kind,
        CancellationToken token, string? correlation = null, Func<bool>? canSend = null)
    {
        var key = Uri.EscapeDataString(id);
        var url = provider switch
        {
            RatingProvider.BeatLeader => "https://api.beatleader.com/player/" + key + "?stats=false",
            RatingProvider.ScoreSaber => "https://scoresaber.com/api/v2/players/" + key + "/basic",
            RatingProvider.AccSaberReloaded => "https://api.accsaber.com/v1/users/" + key + "/statistics?category=overall",
            _ => null
        };
        if (url == null) return new(provider, id, PlayerProfileState.Unsupported, Now);
        try
        {
            var json = await transport.GetAsync(provider, url, token, kind: kind, correlation: correlation,
                canSend: canSend).ConfigureAwait(false);
            return transport.Parse(provider, kind, () => Parse(provider, id, json, Now));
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

    internal static PlayerProfileSnapshot Parse(RatingProvider provider, string id, string json, DateTimeOffset now)
    {
        var root = ScoreJson.Read(json);
        var asr = provider == RatingProvider.AccSaberReloaded;
        var ss = provider == RatingProvider.ScoreSaber;
        if (ScoreJson.Id(root[asr ? "userId" : "id"]) != id)
            return new(provider, id, PlayerProfileState.IdentityMismatch, now);
        var stats = ss ? root["stats"] as JObject : root;
        var details = asr ? null : ScoreJson.Profile(root, provider);
        return new(provider, id, PlayerProfileState.Available, now, details?.Name, details?.Country,
            Rank(stats?[asr ? "ranking" : "rank"]), Rank(stats?[asr ? "countryRanking" : "countryRank"]),
            Total(stats?[asr ? "ap" : ss ? "totalPP" : "pp"]),
            ss ? Text(stats?["realmName"]) : asr ? "Overall" : "General",
            Identifier(stats?[asr ? "categoryId" : "realmId"]),
            ScoreDisplay.IsoTimestamp(Text(root["updatedAt"])), details);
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
