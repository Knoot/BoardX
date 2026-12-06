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
    private long _dropped;
    private BoardRunMode _lastMode;
    private int _writerEpoch;
    private bool _draining;
    private bool _flushRequested;
    private bool _paused;
    public string DirectoryPath { get; }
    public BoardRunMode Mode
    {
        get => (BoardRunMode)System.Threading.Volatile.Read(ref _mode);
        set => System.Threading.Volatile.Write(ref _mode, (int)value);
    }

    public DiagnosticJournal(string directory, string version, string game, Action<string>? warning = null)
    {
        DirectoryPath = directory;
        _version = version;
        _game = game;
        _warning = warning;
        BeginFile();
    }

    public static double Milliseconds(long started) => (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
    internal BoardRunMode OperationMode => _activity.Value?.Mode ?? Mode;
    internal Activity? CurrentActivity => _activity.Value;
    internal IDisposable EnterCycle(long cycle, BoardRunMode mode)
    {
        var previous = _activity.Value;
        _activity.Value = new Activity(cycle, mode);
        return new ActivityScope(_activity, previous);
    }

    public void Record(BoardRunMode mode, string kind, string detail, RatingProvider? provider = null,
        double ms = 0, long value = 0, int count = 1, long cycle = 0, object? data = null)
    {
        if (mode == BoardRunMode.Off) return;
        lock (_sync)
        {
            _lastMode = mode;
            if (_buffer.Count >= BufferSize) { ++_dropped; return; }
            _buffer.Add(new Metric(DateTimeOffset.UtcNow, mode.ToString(), kind, detail, provider?.ToString(), ms, value, count,
                cycle == 0 ? _activity.Value?.Cycle ?? 0 : cycle, data));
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
                            schema = 4, session, boardx = _version, game = _game,
                            utc = metric.Utc, mode = metric.Mode, kind = metric.Kind, detail = metric.Detail,
                            provider = metric.Provider, ms = metric.Ms, value = metric.Value, count = metric.Count,
                            cycle = metric.Cycle, dropped = remainingDrops, data = metric.Data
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
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    try { stream.SetLength(checkpoint); }
                    catch (Exception rollback) when (rollback is IOException || rollback is UnauthorizedAccessException) { }
                    throw;
                }
                committed = next;
                dropped = remainingDrops;
                if (committed < batch.Length) ++part;
                TrimFiles();
            }
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            _warning?.Invoke("BoardX diagnostics storage: " + error.GetType().Name);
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
        { _warning?.Invoke("BoardX diagnostics retention: " + error.GetType().Name); }
    }

    private sealed record Metric(DateTimeOffset Utc, string Mode, string Kind, string Detail, string? Provider,
        double Ms, long Value, int Count, long Cycle, object? Data = null);
    internal sealed class Activity(long cycle, BoardRunMode mode)
    {
        internal long Cycle { get; } = cycle;
        internal BoardRunMode Mode { get; } = mode;
        internal volatile string? CancellationReason;
    }

    private sealed class ActivityScope(AsyncLocal<Activity?> activity, Activity? previous) : IDisposable
    {
        public void Dispose() => activity.Value = previous;
    }
}
