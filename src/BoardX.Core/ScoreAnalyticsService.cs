using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace BoardX.Core;

internal enum AnalyticsState { Available, NotFound, Invalid, TemporaryError }
internal sealed record AnalyticsResult(AnalyticsState State, ScoreAnalytics? Snapshot = null);

internal sealed class ScoreAnalyticsService(LeaderboardHttpTransport transport, DiagnosticJournal? journal,
    Func<DateTimeOffset>? clock = null)
{
    private readonly object _sync = new();
    private readonly Dictionary<(RatingProvider, string), LinkedListNode<Entry>> _cache = new();
    private readonly LinkedList<Entry> _lru = new();
    private readonly Dictionary<(RatingProvider, string), Flight> _active = new();
    private readonly HashSet<Task> _operations = new();
    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;
    private sealed record Entry((RatingProvider, string) Key, AnalyticsResult Result, DateTimeOffset At, DiagnosticJournal.CacheUsage? Usage);
    private sealed class Flight
    {
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly TaskCompletionSource<AnalyticsResult> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Users;
    }

    internal async Task<AnalyticsResult> GetAsync(RatingProvider provider, string scoreId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (provider is not (RatingProvider.BeatLeader or RatingProvider.ScoreSaber)
            || string.IsNullOrEmpty(scoreId) || scoreId is "." or "..") return new(AnalyticsState.Invalid);
        var key = (provider, scoreId);
        Flight flight;
        lock (_sync)
        {
            if (_cache.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                if (node.Value.Result.State != AnalyticsState.NotFound || Now - node.Value.At < TimeSpan.FromSeconds(30))
                {
                    _lru.AddFirst(node);
                    Record(provider, node.Value.Result.State == AnalyticsState.NotFound ? "negativeHit" : "hit", journal?.OperationMode != BoardRunMode.Off ? node.Value.Usage?.Hit() : null);
                    return node.Value.Result;
                }
                _cache.Remove(key);
                journal?.CacheRemoved("scoreAnalytics", "ttl", provider, node.Value.Usage, _cache.Count);
            }
            if (!_active.TryGetValue(key, out flight!))
            {
                Record(provider, "miss");
                _active.Add(key, flight = new Flight());
                flight.Users = 1;
                var task = FetchAsync(key, flight);
                _operations.Add(task);
                _ = RemoveAsync(task);
            }
            else
            {
                flight.Users++;
                Record(provider, "deduplicated");
            }
        }
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = false;
        using var registration = token.Register(() =>
        {
            Release();
            cancelled.TrySetResult(true);
        });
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
                if (--flight.Users == 0 && _active.TryGetValue(key, out var current) && current == flight)
                {
                    _active.Remove(key);
                    flight.Cancellation.Cancel();
                }
            }
        }
    }

    private async Task FetchAsync((RatingProvider Provider, string Id) key, Flight flight)
    {
        try
        {
            var token = flight.Cancellation.Token;
            var id = Uri.EscapeDataString(key.Id);
            var url = key.Provider == RatingProvider.BeatLeader ? "https://api.beatleader.com/score/statistic/" + id
                : "https://scoresaber.com/api/v2/scores/" + id + "/stats";
            AnalyticsResult result;
            try
            {
                var json = await transport.GetAsync(key.Provider, url, token, kind: "scoreAnalytics").ConfigureAwait(false);
                var snapshot = await Task.Run(() => transport.Parse(key.Provider, "scoreAnalytics",
                    () => ScoreAnalytics.Parse(key.Provider, json), response: json), token).ConfigureAwait(false);
                result = new(AnalyticsState.Available, snapshot);
            }
            catch (ProviderException error) when (error.StatusCode == 404) { result = new(AnalyticsState.NotFound); }
            catch (JsonException) { result = new(AnalyticsState.Invalid); }
            catch (Exception error) when (error is ProviderException or HttpRequestException or IOException)
            { result = new(AnalyticsState.TemporaryError); }
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (!_active.TryGetValue(key, out var current) || current != flight) throw new OperationCanceledException();
                if (result.State is AnalyticsState.Available or AnalyticsState.NotFound)
                {
                    _cache.Add(key, _lru.AddFirst(new Entry(key, result, Now, journal?.NewCacheUsage())));
                    if (_lru.Count > 32)
                    {
                        var removed = _lru.Last!.Value;
                        _cache.Remove(removed.Key);
                        _lru.RemoveLast();
                        journal?.CacheRemoved("scoreAnalytics", "capacity", removed.Key.Item1, removed.Usage, _cache.Count);
                    }
                }
                _active.Remove(key);
                Record(key.Provider, result.State.ToString());
                flight.Result.TrySetResult(result);
            }
        }
        catch (OperationCanceledException)
        {
            Record(key.Provider, "cancelled");
            flight.Result.TrySetCanceled();
        }
        catch (Exception error) { flight.Result.TrySetException(error); }
        finally
        {
            lock (_sync)
            {
                if (_active.TryGetValue(key, out var current) && current == flight) _active.Remove(key);
                flight.Cancellation.Dispose();
            }
        }
    }

    private async Task RemoveAsync(Task task)
    {
        await task.ConfigureAwait(false);
        lock (_sync) _operations.Remove(task);
    }

    internal void Clear()
    {
        lock (_sync)
        {
            if (journal != null) foreach (var entry in _lru) journal.CacheRemoved("scoreAnalytics", "clear", entry.Key.Item1, entry.Usage, 0);
            _cache.Clear();
            _lru.Clear();
            var active = new List<Flight>(_active.Values);
            _active.Clear();
            foreach (var flight in active) flight.Cancellation.Cancel();
        }
    }

    internal Task DrainAsync()
    {
        lock (_sync) return Task.WhenAll(_operations);
    }

    private void Record(RatingProvider provider, string outcome, object? data = null) =>
        journal?.Record(journal.OperationMode, "scoreAnalytics", outcome, provider, data: data);
}
