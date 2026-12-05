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
    private const int FileLimit = 1024 * 1024;
    private const int FileCount = 16;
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
    private int _mode;
    private int _dropped;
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
    internal IDisposable EnterCycle(long cycle, BoardRunMode mode)
    {
        var previous = _activity.Value;
        _activity.Value = new Activity(cycle, mode);
        return new ActivityScope(_activity, previous);
    }

    public void Record(BoardRunMode mode, string kind, string detail, RatingProvider? provider = null,
        double ms = 0, long value = 0, int count = 1, long cycle = 0)
    {
        if (mode == BoardRunMode.Off) return;
        lock (_sync)
        {
            if (_buffer.Count >= BufferSize) { ++_dropped; return; }
            _buffer.Add(new Metric(DateTimeOffset.UtcNow, mode.ToString(), kind, detail, provider?.ToString(), ms, value, count,
                cycle == 0 ? _activity.Value?.Cycle ?? 0 : cycle));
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
            + "-" + _version + "-" + _session + ".jsonl");
    }

    private void Schedule()
    {
        if (_paused || _buffer.Count == 0) return;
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
            int dropped;
            string path;
            string session;
            lock (_sync)
            {
                if (epoch != _writerEpoch) return;
                if (_paused || !_flushRequested || _buffer.Count == 0)
                {
                    _draining = false;
                    return;
                }
                batch = _buffer.ToArray();
                dropped = _dropped;
                path = _path;
                session = _session;
                _buffer.Clear();
                _dropped = 0;
                _flushRequested = false;
            }
            Write(path, session, batch, dropped);
        }
    }

    private void Write(string path, string session, Metric[] batch, int dropped)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                if (stream.Length >= FileLimit - 1024) return;
                long bytes = stream.Length;
                foreach (var metric in batch)
                {
                    var line = JsonConvert.SerializeObject(new
                    {
                        schema = 1, session, boardx = _version, game = _game,
                        utc = metric.Utc, mode = metric.Mode, kind = metric.Kind, detail = metric.Detail,
                        provider = metric.Provider, ms = metric.Ms, value = metric.Value, count = metric.Count,
                        cycle = metric.Cycle, dropped
                    });
                    bytes += Encoding.UTF8.GetByteCount(line) + 2;
                    if (bytes > FileLimit) break;
                    writer.WriteLine(line);
                    dropped = 0;
                }
                writer.Flush();
                stream.Flush(true);
            }
            var files = new DirectoryInfo(DirectoryPath).GetFiles(Pattern).OrderByDescending(file => file.Name, StringComparer.Ordinal);
            foreach (var file in files.Skip(FileCount)) file.Delete();
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        { _warning?.Invoke("BoardX diagnostics storage: " + error.GetType().Name); }
    }

    private sealed record Metric(DateTimeOffset Utc, string Mode, string Kind, string Detail, string? Provider,
        double Ms, long Value, int Count, long Cycle);
    private sealed record Activity(long Cycle, BoardRunMode Mode);

    private sealed class ActivityScope(AsyncLocal<Activity?> activity, Activity? previous) : IDisposable
    {
        public void Dispose() => activity.Value = previous;
    }
}
