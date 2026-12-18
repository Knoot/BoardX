using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

internal sealed class PrestigeService(LeaderboardHttpTransport transport, DiagnosticJournal? journal = null,
    Func<DateTimeOffset>? clock = null)
{
    private const string Api = "https://api.beatleader.com";
    private readonly Cache<Dictionary<int, string>> _catalog = new(1, TimeSpan.FromHours(24), clock, journal, "prestigeCatalog", keepStale: true);
    private readonly Cache<ProfilePrestige> _profiles = new(128, TimeSpan.FromMinutes(5), clock, journal, "prestigeProfile");
    private sealed record ProfilePrestige(int Value, string? Platform);

    internal Task DrainAsync() => Task.WhenAll(_catalog.DrainAsync(), _profiles.DrainAsync());

    internal async Task<string?> GetIconAsync(int value, CancellationToken token)
    {
        if (PrestigeProgress.ValidPrestige(value) == null) return null;
        var levels = await _catalog.GetAsync("", async stop =>
        {
            var json = await transport.GetAsync(RatingProvider.BeatLeader, Api + "/experience/levels",
                stop, kind: "prestigeCatalog").ConfigureAwait(false);
            return transport.Parse(RatingProvider.BeatLeader, "prestigeCatalog", () => ParseCatalog(json), response: json);
        }, token, (outcome, data) => Record("prestigeCatalog", outcome, data)).ConfigureAwait(false);
        return levels != null && levels.TryGetValue(value, out var url) ? url : null;
    }

    internal async Task<int?> GetDetailsAsync(ScoreOverview score, PlayerProfileSnapshot? local,
        SecondaryScore? contextual, PrestigeSettings settings, CancellationToken token)
    {
        if (!settings.DetailsVisible) return null;
        token.ThrowIfCancellationRequested();
        if (ExistingPrestige(score, local, contextual) is int known) return known;
        var id = score.PlayerId;
        var steamRequired = score.Provider == RatingProvider.ScoreSaber;
        if (steamRequired ? !SteamCandidate(score)
            : score.Provider != RatingProvider.BeatLeader || string.IsNullOrWhiteSpace(id) || id is "." or "..") return null;
        var profile = await _profiles.GetAsync(id, async stop =>
        {
            var json = await transport.GetAsync(RatingProvider.BeatLeader,
                Api + "/player/" + Uri.EscapeDataString(id) + "?stats=false", stop, kind: "prestigeProfile").ConfigureAwait(false);
            var parsed = transport.Parse(RatingProvider.BeatLeader, "prestigeProfile",
                () => PlayerProfileService.Parse(RatingProvider.BeatLeader, id, json, DateTimeOffset.UtcNow), response: json);
            if (parsed.State == PlayerProfileState.IdentityMismatch) Record("prestigeProfile", "identityMismatch");
            if (PrestigeProgress.ValidPrestige(parsed.Details?.Prestige) is not int value) return null;
            return new ProfilePrestige(value, parsed.Details?.Platform);
        }, token, (outcome, data) => Record("prestigeProfile", outcome, data)).ConfigureAwait(false);
        if (profile != null && steamRequired && profile.Platform != "steam")
        {
            Record("prestigeProfile", "identityMismatch");
            return null;
        }
        return profile?.Value;
    }

    internal static int? ExistingPrestige(ScoreOverview score, PlayerProfileSnapshot? local, SecondaryScore? contextual)
    {
        var bl = score.Provider == RatingProvider.BeatLeader;
        if (bl && PrestigeProgress.ValidPrestige(score.Profile?.Prestige) is int ownScore) return ownScore;
        if (!bl && !SteamCandidate(score)) return null;
        if (local is { Provider: RatingProvider.BeatLeader, State: PlayerProfileState.Available or PlayerProfileState.Stale }
            && local.PlayerId == score.PlayerId && (bl || local.Details?.Platform == "steam")
            && PrestigeProgress.ValidPrestige(local.Details?.Prestige) is int ownProfile) return ownProfile;
        if (contextual?.Query.Provider == RatingProvider.BeatLeader && contextual.Player.ProfileId == score.PlayerId
            && (bl || contextual.Player.Platform == "steam")) return PrestigeProgress.ValidPrestige(contextual.Profile?.Prestige);
        return null;
    }

    private static bool SteamCandidate(ScoreOverview score)
    {
        // Public universe, individual account, desktop instance, nonzero account number.
        const ulong individual = 76561197960265728UL;
        return score.Provider == RatingProvider.ScoreSaber && score.Platform is null or "steam"
            && score.PlayerId.Length == 17 && ulong.TryParse(score.PlayerId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            && id > individual && id <= individual + uint.MaxValue;
    }

    internal static Dictionary<int, string> ParseCatalog(string json)
    {
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 16 };
        var entries = JArray.Load(reader);
        if (reader.Read()) throw new JsonException("Unexpected trailing prestige catalog content.");
        var icons = new Dictionary<int, string>();
        var seen = new HashSet<int>();
        foreach (var entry in entries.OfType<JObject>())
        {
            if (PrestigeProgress.ValidPrestige(ScoreJson.Count(entry["level"])) is not int level) continue;
            if (!seen.Add(level))
            {
                icons.Remove(level);
                continue;
            }
            if (Uri.TryCreate(ScoreJson.ReadString(entry["bigIcon"]), UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
                && uri.Host == "cdn.assets.beatleader.com" && uri.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                icons.Add(level, uri.AbsoluteUri);
        }
        if (seen.Count == 0) throw new JsonException("No valid prestige levels.");
        return icons;
    }

    private void Record(string kind, string outcome, object? data = null) =>
        journal?.Record(journal.OperationMode, kind, outcome, RatingProvider.BeatLeader, data: data);

    private sealed class Cache<T>(int capacity, TimeSpan ttl, Func<DateTimeOffset>? clock, DiagnosticJournal? journal, string category, bool keepStale = false) where T : class
    {
        private static readonly TimeSpan Retry = TimeSpan.FromMinutes(2);
        private readonly object _sync = new();
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Flight> _active = new(StringComparer.Ordinal);
        private readonly HashSet<Task> _operations = new();
        private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;
        private sealed record Entry(T? Value, DateTimeOffset Expires, DateTimeOffset Updated, DiagnosticJournal.CacheUsage? Usage);
        private sealed class Flight
        {
            internal readonly CancellationTokenSource Stop = new();
            internal readonly TaskCompletionSource<T?> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal int Users;
        }

        internal async Task<T?> GetAsync(string key, Func<CancellationToken, Task<T?>> fetch, CancellationToken token, Action<string, object?> observe)
        {
            token.ThrowIfCancellationRequested();
            Flight flight;
            lock (_sync)
            {
                _entries.TryGetValue(key, out var previous);
                if (previous != null && previous.Expires > Now)
                {
                    observe(previous.Value == null ? "negativeHit" : "hit", journal?.OperationMode != BoardRunMode.Off ? previous.Usage?.Hit() : null);
                    return previous.Value;
                }
                if (!_active.TryGetValue(key, out flight!))
                {
                    observe("miss", null);
                    _active.Add(key, flight = new Flight { Users = 1 });
                    var operation = FetchAsync(key, flight, previous?.Value, fetch, observe);
                    _operations.Add(operation);
                    _ = RemoveAsync(operation);
                }
                else
                {
                    flight.Users++;
                    observe("deduplicated", null);
                }
            }

            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var released = false;
            using var registration = token.Register(() => { Release(); cancelled.TrySetResult(true); });
            try
            {
                await Task.WhenAny(flight.Result.Task, cancelled.Task).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return await flight.Result.Task.ConfigureAwait(false);
            }
            finally { Release(); }

            void Release()
            {
                lock (_sync)
                {
                    if (released) return;
                    released = true;
                    if (--flight.Users != 0 || !_active.TryGetValue(key, out var current) || current != flight) return;
                    _active.Remove(key);
                    flight.Stop.Cancel();
                }
            }
        }

        private async Task FetchAsync(string key, Flight flight, T? previous, Func<CancellationToken, Task<T?>> fetch, Action<string, object?> observe)
        {
            try
            {
                T? result;
                var lifetime = ttl;
                try
                {
                    result = await Task.Run(() => fetch(flight.Stop.Token), flight.Stop.Token).ConfigureAwait(false);
                    observe(result == null ? "missing" : "available", null);
                    if (result == null) lifetime = Retry;
                }
                catch (Exception error) when (error is ProviderException or HttpRequestException or IOException or JsonException)
                {
                    result = keepStale ? previous : null;
                    lifetime = Retry;
                    observe(result == null ? "error" : "stale", null);
                }
                lock (_sync)
                {
                    if (!_active.TryGetValue(key, out var current) || current != flight) throw new OperationCanceledException();
                    var now = Now;
                    if (_entries.TryGetValue(key, out var expired)) journal?.CacheRemoved(category, "ttl", RatingProvider.BeatLeader, expired.Usage, _entries.Count);
                    _entries[key] = new Entry(result, now + lifetime, now, journal?.NewCacheUsage());
                    if (_entries.Count > capacity)
                    {
                        var oldest = _entries.OrderBy(pair => pair.Value.Updated).First();
                        _entries.Remove(oldest.Key);
                        journal?.CacheRemoved(category, "capacity", RatingProvider.BeatLeader, oldest.Value.Usage, _entries.Count);
                    }
                    _active.Remove(key);
                    flight.Result.TrySetResult(result);
                }
            }
            catch (OperationCanceledException) { observe("cancelled", null); flight.Result.TrySetCanceled(); }
            catch (Exception error) { flight.Result.TrySetException(error); }
            finally
            {
                lock (_sync)
                {
                    if (_active.TryGetValue(key, out var current) && current == flight) _active.Remove(key);
                    flight.Stop.Dispose();
                }
            }
        }

        private async Task RemoveAsync(Task operation)
        {
            await operation.ConfigureAwait(false);
            lock (_sync) _operations.Remove(operation);
        }

        internal Task DrainAsync()
        {
            lock (_sync) return Task.WhenAll(_operations);
        }
    }
}
