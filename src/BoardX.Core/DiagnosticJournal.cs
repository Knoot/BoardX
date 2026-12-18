using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace BoardX.Core;

public enum BoardRunMode { Off, Normal, Shadow }

public static class BoardRunPolicy
{
    public const bool DefaultContextHandoff = true;
    public static bool CanConfigureHandoff(bool enabled, bool shadow) => enabled && shadow;
    public static bool CanHandoff(bool enabled, bool shadow, bool handoff) =>
        CanConfigureHandoff(enabled, shadow) && handoff;

    public static BoardRunMode Resolve(bool enabled, bool menu, bool visible, bool shadow, bool selectingMap) =>
        !enabled || !menu ? BoardRunMode.Off
        : visible ? BoardRunMode.Normal
        : shadow && selectingMap ? BoardRunMode.Shadow : BoardRunMode.Off;
}

// Fixed-size batches carry counters only. All file operations run on a worker.
public sealed class DiagnosticJournal
{
    private const int BatchSize = 48;
    private const int BufferSize = 512;
    private const int FileLimit = 4 * 1024 * 1024;
    private const int FileCount = 32;
    private const string Pattern = "boardx-*.jsonl";
    private readonly object _sync = new();
    private readonly string _version;
    private readonly string _game;
    private readonly Action<string>? _warning;
    private readonly List<Metric> _buffer = new(BufferSize);
    private readonly AsyncLocal<Activity?> _activity = new();
    private Task _writer = Task.CompletedTask;
    private string _session = "";
    private string _path = "";
    private int _part;
    private int _mode;
    private int _observeOutsideMenu;
    private long _dropped;
    private BoardRunMode _lastMode;
    private int _writerEpoch;
    private bool _draining;
    private bool _flushRequested;
    private bool _paused;
    private long _nextId, _sequence, _context;
    private readonly Func<long> _timestamp;
    private long _summaryStarted;
    private readonly Dictionary<string, long> _totals = new(StringComparer.Ordinal);
    private long _receivedBytes, _peakImageBytes, _totalDropped;

    internal long NextId() => Interlocked.Increment(ref _nextId);
    internal CacheUsage? NewCacheUsage() => OperationMode == BoardRunMode.Off ? null : new CacheUsage(NextId(), OperationMode);
    internal sealed class CacheUsage(long id, BoardRunMode mode)
    {
        private readonly long _created = Stopwatch.GetTimestamp();
        private int _uses;
        internal BoardRunMode Mode { get; } = mode;
        internal int Uses => _uses;
        internal object Hit() { ++_uses; return Snapshot(); }
        internal object Snapshot() => new { entry = id, ageMs = Milliseconds(_created), uses = _uses };
    }

    internal void CacheRemoved(string category, string reason, RatingProvider provider, CacheUsage? usage, int count)
    {
        var mode = OperationMode == BoardRunMode.Off ? usage?.Mode ?? BoardRunMode.Off : OperationMode;
        if (mode == BoardRunMode.Off) return;
        lock (_sync)
        {
            if (usage?.Uses == 0) AddTotal("cacheUnused/" + category + "/" + provider + "/" + reason, 1);
            Record(mode, "cacheEvict", category + ":" + reason, provider, value: count, data: usage?.Snapshot());
        }
    }
    internal void EndBlock(BoardRunMode mode, RatingProvider provider, long block, string reason, double ageMs,
        int uniquePages, int displays, int reuses, int uniqueRecords, int internalOnly)
    {
        if (mode == BoardRunMode.Off) return;
        lock (_sync)
        {
            AddTotal("blocksEnded/uniquePages", uniquePages);
            AddTotal("blocksEnded/displays", displays);
            AddTotal("blocksEnded/reuses", reuses);
            AddTotal("blocksEnded/uniqueRecords", uniqueRecords);
            AddTotal("blocksEnded/internalOnly", internalOnly);
            Record(mode, "block", "ended", provider, ageMs, data: new { block, reason, uniquePages, displays, reuses, uniqueRecords, internalOnly });
        }
    }

    private void AddTotal(string key, long count)
    {
        if (_totals.TryGetValue(key, out var total)) _totals[key] = total + count;
        else if (_totals.Count < 2048) _totals.Add(key, count);
    }

    internal void ContextChanged(BoardRunMode mode, string detail)
    {
        if (mode == BoardRunMode.Off) return;
        lock (_sync)
        {
            ++_context;
            Record(mode, "context", detail);
        }
    }

    internal void ObserveImageMemory(long bytes)
    {
        lock (_sync) _peakImageBytes = Math.Max(_peakImageBytes, bytes);
    }

    internal async Task EndSessionAsync()
    {
        lock (_sync)
        {
            _paused = false;
            Schedule();
        }
        await FinishAsync().ConfigureAwait(false);
        lock (_sync)
        {
            if (_totals.Count != 0) AddSummary(true);
            Schedule();
        }
        await FinishAsync().ConfigureAwait(false);
    }

    private void AddSummary(bool final)
    {
        if (_buffer.Count >= BufferSize) return;
        _buffer.Add(new Metric(DateTimeOffset.UtcNow, _lastMode.ToString(), "sessionSummary", final ? "final" : "intermediate",
            null, 0, 0, 1, 0, new { cumulative = true, throughSequence = _sequence,
                counters = new Dictionary<string, long>(_totals), receivedBodyBytes = _receivedBytes,
                peakImageBytes = _peakImageBytes, droppedEvents = _totalDropped },
            ++_sequence, _context, 0));
        _summaryStarted = _timestamp();
    }
    public string DirectoryPath { get; }
    public BoardRunMode Mode
    {
        get => (BoardRunMode)System.Threading.Volatile.Read(ref _mode);
        set => System.Threading.Volatile.Write(ref _mode, (int)value);
    }

    public DiagnosticJournal(string directory, string version, string game, Action<string>? warning = null)
        : this(directory, version, game, warning, Stopwatch.GetTimestamp) { }

    internal DiagnosticJournal(string directory, string version, string game, Action<string>? warning, Func<long> timestamp)
    {
        _timestamp = timestamp;
        _summaryStarted = timestamp();
        DirectoryPath = directory;
        _version = version;
        _game = game;
        _warning = warning;
        BeginFile();
    }

    public static double Milliseconds(long started) => (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
    // Keep the actual run policy independent of observation of unexpected work during gameplay.
    internal void ObserveOutsideMenu(bool observe) => Volatile.Write(ref _observeOutsideMenu, observe ? 1 : 0);
    internal BoardRunMode DiagnosticMode => Mode == BoardRunMode.Off && Volatile.Read(ref _observeOutsideMenu) != 0
        ? BoardRunMode.Normal : Mode;
    internal BoardRunMode OperationMode => _activity.Value?.Mode ?? DiagnosticMode;
    internal Activity? CurrentActivity => _activity.Value;
    internal IDisposable? EnterCycle(long cycle, BoardRunMode mode, string? scope = null)
    {
        if (mode == BoardRunMode.Off) return null;
        var previous = _activity.Value;
        _activity.Value = new Activity(cycle, mode, NextId(), scope ?? previous?.Scope, previous);
        return new ActivityScope(_activity, previous);
    }

    public void Record(BoardRunMode mode, string kind, string detail, RatingProvider? provider = null,
        double ms = 0, long value = 0, int count = 1, long cycle = 0, object? data = null, long operation = 0, string? outcome = null)
    {
        if (mode == BoardRunMode.Off) return;
        lock (_sync)
        {
            _lastMode = mode;
            var activity = _activity.Value;
            var sequence = ++_sequence;
            if (kind.Length <= 48 && detail.Length <= 96)
            {
                var key = kind + "/" + detail + "/" + (provider?.ToString() ?? "-") + "/" + (activity?.Scope ?? "-");
                AddTotal(key, count);
            }
            if (kind == "http")
            {
                _receivedBytes += value;
                if (outcome != null)
                {
                    var key = "httpOutcome/" + outcome + "/" + provider + "/" + detail;
                    AddTotal(key, 1);
                }
                var bytesKey = "httpBodyBytes/" + provider + "/" + detail;
                AddTotal(bytesKey, value);
            }
            if (kind == "block" && detail is "created" or "display" or "handoffDisplay")
            {
                var key = "blockRecords/" + detail;
                AddTotal(key, value);
            }
            if (_buffer.Count >= BufferSize) { ++_dropped; ++_totalDropped; return; }
            _buffer.Add(new Metric(DateTimeOffset.UtcNow, mode.ToString(), kind, detail, provider?.ToString(), ms, value, count,
                cycle == 0 ? activity?.Cycle ?? 0 : cycle, data, sequence, _context, operation == 0 ? activity?.Id ?? 0 : operation,
                activity?.Scope));
            if ((_timestamp() - _summaryStarted) / (double)Stopwatch.Frequency >= 300) AddSummary(false);
            if (_buffer.Count >= BatchSize) Schedule();
        }
    }

    public void PauseWrites(bool paused)
    {
        lock (_sync)
        {
            _paused = paused;
            if (!paused) Schedule();
        }
    }

    public void Flush()
    {
        lock (_sync) Schedule();
    }

    public async Task FinishAsync()
    {
        Task pending;
        lock (_sync)
        {
            Schedule();
            pending = _writer;
        }
        await pending.ConfigureAwait(false);
    }

    public Task ClearAsync()
    {
        lock (_sync)
        {
            _buffer.Clear();
            _dropped = 0;
            _totals.Clear();
            _receivedBytes = _peakImageBytes = _totalDropped = _sequence = 0;
            _summaryStarted = _timestamp();
            _flushRequested = false;
            BeginFile();
            var epoch = ++_writerEpoch;
            _draining = true;
            var previous = _writer;
            return _writer = Task.Run(async () =>
            {
                try
                {
                    try { await previous.ConfigureAwait(false); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    if (Directory.Exists(DirectoryPath))
                        foreach (var file in Directory.GetFiles(DirectoryPath, Pattern, SearchOption.TopDirectoryOnly)) File.Delete(file);
                }
                finally { Drain(epoch); }
            });
        }
    }

    private void BeginFile()
    {
        _session = Guid.NewGuid().ToString("N");
        _path = Path.Combine(DirectoryPath, "boardx-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff'Z'", CultureInfo.InvariantCulture)
            + "-" + _version + "-" + _session);
        _part = 1;
    }

    private void Schedule()
    {
        if (_paused || (_buffer.Count == 0 && _dropped == 0)) return;
        _flushRequested = true;
        if (_draining) return;
        _draining = true;
        var epoch = _writerEpoch;
        _writer = Task.Run(() => Drain(epoch));
    }

    private void Drain(int epoch)
    {
        while (true)
        {
            Metric[] batch;
            long dropped;
            string path;
            string session;
            int part;
            BoardRunMode mode;
            lock (_sync)
            {
                if (epoch != _writerEpoch) return;
                if (_paused || !_flushRequested || (_buffer.Count == 0 && _dropped == 0))
                {
                    _draining = false;
                    return;
                }
                batch = _buffer.ToArray();
                dropped = _dropped;
                path = _path;
                session = _session;
                part = _part;
                mode = _lastMode;
                _buffer.Clear();
                _dropped = 0;
                _flushRequested = false;
            }
            var result = Write(path, session, part, batch, dropped, mode);
            lock (_sync)
            {
                if (epoch != _writerEpoch) return;
                _part = result.Part;
                _dropped += result.Dropped;
                _totalDropped += Math.Max(0, result.Dropped - dropped);
            }
        }
    }

    private (int Part, long Dropped) Write(string path, string session, int part, Metric[] batch, long dropped, BoardRunMode mode)
    {
        var lossOnly = batch.Length == 0;
        if (lossOnly)
            batch = new[] { new Metric(DateTimeOffset.UtcNow, mode.ToString(), "journal", "loss", null, 0, 0, 0, 0) };
        var committed = 0;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            while (committed < batch.Length)
            {
                var file = path + "-part" + part.ToString("D8", CultureInfo.InvariantCulture) + ".jsonl";
                using var stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                var checkpoint = stream.Seek(0, SeekOrigin.End);
                var next = committed;
                var remainingDrops = dropped;
                try
                {
                    while (next < batch.Length)
                    {
                        var metric = batch[next];
                        var line = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new
                        {
                            schema = 5, session, boardx = _version, game = _game,
                            utc = metric.Utc, mode = metric.Mode, kind = metric.Kind, detail = metric.Detail,
                            provider = metric.Provider, ms = metric.Ms, value = metric.Value, count = metric.Count,
                            cycle = metric.Cycle, sequence = metric.Sequence, context = metric.Context, operation = metric.Operation, scope = metric.Scope, dropped = remainingDrops, data = metric.Data
                        }) + "\n");
                        if (line.Length > FileLimit)
                        {
                            ++remainingDrops;
                            ++next;
                            continue;
                        }
                        if (stream.Position + line.Length > FileLimit) break;
                        stream.Write(line, 0, line.Length);
                        ++next;
                        remainingDrops = 0;
                    }
                    stream.Flush(true);
                }
                catch (Exception)
                {
                    try { stream.SetLength(checkpoint); }
                    catch { }
                    throw;
                }
                committed = next;
                dropped = remainingDrops;
                if (committed < batch.Length) ++part;
                TrimFiles();
            }
        }
        catch (Exception error)
        {
            try { _warning?.Invoke("BoardX diagnostics storage: " + error.GetType().Name); } catch { }
            return (part + 1, dropped + (lossOnly ? 0 : batch.Length - committed));
        }
        return (part, dropped);
    }

    private void TrimFiles()
    {
        try
        {
            var files = new DirectoryInfo(DirectoryPath).GetFiles(Pattern).OrderByDescending(file => file.Name, StringComparer.Ordinal);
            foreach (var file in files.Skip(FileCount)) file.Delete();
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        { try { _warning?.Invoke("BoardX diagnostics retention: " + error.GetType().Name); } catch { } }
    }

    private sealed record Metric(DateTimeOffset Utc, string Mode, string Kind, string Detail, string? Provider,
        double Ms, long Value, int Count, long Cycle, object? Data = null, long Sequence = 0, long Context = 0, long Operation = 0, string? Scope = null);
    internal sealed class Activity(long cycle, BoardRunMode mode, long id, string? scope, Activity? parent)
    {
        internal long Cycle { get; } = cycle;
        internal BoardRunMode Mode { get; } = mode;
        internal long Id { get; } = id;
        internal string? Scope { get; } = scope;
        internal volatile string? CancellationReason;
        internal CancellationToken BudgetToken, CallerToken;
        internal string? EffectiveCancellationReason => CancellationReason
            ?? (BudgetToken.IsCancellationRequested && !CallerToken.IsCancellationRequested ? "internalBudget" : parent?.EffectiveCancellationReason);
        internal long LastRequest;
        internal volatile string? LastHttpOutcome;
    }

    private sealed class ActivityScope(AsyncLocal<Activity?> activity, Activity? previous) : IDisposable
    {
        public void Dispose() => activity.Value = previous;
    }
}
