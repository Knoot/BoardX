using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using UnityEngine;
using UnityEngine.Networking;
using Object = UnityEngine.Object;

namespace BoardX.Images;

internal enum ImageFailure
{
    None, Source, Busy, NotFound, Network, InputLimit, DimensionLimit, FrameLimit, DurationLimit,
    Format, Decode, Dependency, CacheLimit
}
internal sealed record ImageResult(ImageLease? Lease, ImageFailure Failure);
internal readonly record struct ImageKey(string Identity, string Source, string? Revision);

internal sealed class ImageResource(ImagePlan plan, List<Sprite> sprites)
{
    internal readonly ImagePlan Plan = plan;
    internal readonly List<Sprite> Sprites = sprites;
    internal long Last;
    internal long Created = Stopwatch.GetTimestamp();
    internal int Reuses;
    internal int Pins, Displays, Frame;
    internal bool Revoked { get; private set; }
    internal double Elapsed;
    internal event Action? Changed;

    internal void Revoke()
    {
        Revoked = true;
        Changed?.Invoke();
        Changed = null;
    }

    internal void Advance(double seconds)
    {
        if (Displays == 0 || Plan.Ends.Length == 0) return;
        Elapsed = (Elapsed + seconds * 1000) % Plan.Ends[Plan.Ends.Length - 1];
        var index = Array.BinarySearch(Plan.Ends, (int)Elapsed + 1);
        if (index < 0) index = ~index;
        if (index == Frame) return;
        Frame = index;
        Changed?.Invoke();
    }
}

internal sealed class ImageLease(ImageResource resource, Action<ImageResource> release) : IDisposable
{
    private Action<ImageResource>? _release = release;
    private readonly int _owner = Environment.CurrentManagedThreadId;
    internal ImageResource Resource { get; } = resource;
    internal ImageRoute Route => Resource.Plan.Route;
    public void Dispose()
    {
        if (_owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Image lease requires the Unity thread.");
        var callback = _release;
        _release = null;
        callback?.Invoke(Resource);
    }
}

// API, Unity resources, reservations and scheduler are owned by the Unity thread.
internal sealed class ImageService : IDisposable
{
    private static readonly SemaphoreSlim Worker = new(1);
    private readonly ImageOptions _options;
    private readonly DiagnosticJournal _journal;
    private readonly SynchronizationContext _main;
    private readonly int _diagnosticPort;
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly Dictionary<ImageKey, ImageResource> _cache = new();
    private readonly Dictionary<ImageKey, double> _missing = new();
    private readonly List<Job> _jobs = new();
    // The next menu generation must observe destruction of old Unity resources before admission.
    private static readonly List<(int Bytes, Object[] Objects, long Started)> Retired = new();
    private static long _retiredBytes;
    private static Task _shutdown = Task.CompletedTask;
    private ImageBlockPool? _pool;
    private readonly byte[]?[] _scratch = new byte[]?[4];
    private byte[]? _primary;
    private readonly ImagePump _pump;
    private Job? _primaryOwner, _decoding;
    private bool _open, _disposed, _dependencyFailed;
    private CancellationTokenSource? _menuGate;
    private long _serial, _resident, _reserved;
    private double _lastTick;

    private sealed class Job(ImageKey key, Uri source)
    {
        internal readonly ImageKey Key = key;
        internal readonly List<Subscriber> Subscribers = new();
        internal readonly List<Sprite> Sprites = new();
        internal readonly CancellationTokenSource Stop = new();
        internal readonly Uri Source = source;
        internal Uri Address = source;
        internal UnityWebRequest? Request;
        internal ImageDownload? Body;
        internal Task<ImageFailure>? Worker;
        internal int Slot = -1, Redirects, UploadedBytes;
        internal bool PrimaryOnly, Ready;
        internal double Started;
        internal long DiagnosticId, QueuedAt, HttpId, HttpStarted, BodyReady;
        internal BoardRunMode DiagnosticMode;
        internal long DecodeStarted;
        internal long DecodeFinished;
        internal ImagePlan? Plan;
        internal Texture2D? IncompleteTexture;
    }

    private sealed class Subscriber(CancellationToken token)
    {
        internal readonly CancellationToken Token = token;
        internal readonly TaskCompletionSource<ImageResult> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenRegistration Registration;
    }

    internal ImageService(ImageOptions options, DiagnosticJournal journal)
    {
        _options = options;
        _journal = journal;
        _main = SynchronizationContext.Current ?? throw new InvalidOperationException("Unity synchronization context required.");
        _diagnosticPort = UI.ImageDiagnostics.Enabled &&
            int.TryParse(Environment.GetEnvironmentVariable("BOARDX_IMAGE_TEST_PORT"), out var port) ? port : -1;
        var host = new GameObject("BoardX Image Service");
        Object.DontDestroyOnLoad(host);
        _pump = host.AddComponent<ImagePump>();
        _pump.Service = this;
        _pump.enabled = false;
    }

    internal Task<ImageResult> AcquireAsync(ImageKey key, CancellationToken token)
    {
        VerifyOwner();
        if (token.IsCancellationRequested || !_open) return Task.FromCanceled<ImageResult>(new CancellationToken(true));
        if (!Uri.TryCreate(key.Source, UriKind.Absolute, out var address) || !Allowed(address)
            || string.IsNullOrWhiteSpace(key.Identity)) return Failed(ImageFailure.Source);
        if (_dependencyFailed) return Failed(ImageFailure.Dependency);
        if (_cache.TryGetValue(key, out var resource))
        {
            ++resource.Reuses;
            Record("hit", key: key, milliseconds: DiagnosticJournal.Milliseconds(resource.Created), extra: new { resource.Reuses });
            return Task.FromResult(new ImageResult(Pin(resource), ImageFailure.None));
        }
        var now = Time.realtimeSinceStartupAsDouble;
        if (_missing.TryGetValue(key, out var expires) && now < expires)
        {
            Record("negativeHit", key: key);
            return Failed(ImageFailure.NotFound);
        }
        var job = _jobs.Find(item => item.Key == key && !item.Stop.IsCancellationRequested);
        if (job == null)
        {
            if (_jobs.Count >= 128) return Failed(ImageFailure.Busy);
            _jobs.Add(job = new Job(key, address) { DiagnosticId = _journal.NextId(), QueuedAt = Stopwatch.GetTimestamp(),
                DiagnosticMode = _journal.Mode == BoardRunMode.Off ? BoardRunMode.Normal : _journal.Mode });
            Record("miss", key: key, job: job);
        }
        else Record("deduplicated", key: key, job: job);
        var subscribed = new Subscriber(token);
        job.Subscribers.Add(subscribed);
        subscribed.Registration = token.Register(() => _main.Post(_ => CancelSubscriber(job, subscribed), null));
        return subscribed.Result.Task;
    }

    private static Task<ImageResult> Failed(ImageFailure error) => Task.FromResult(new ImageResult(null, error));
    private bool Allowed(Uri? address) => address is { IsAbsoluteUri: true } && address.UserInfo.Length == 0
        && (address.Scheme == "https" || address.Scheme == "http" && address.IsLoopback && address.Port == _diagnosticPort);

    internal (long Resident, long Reserved, long Retired, int Leases, int Resources, int Jobs) Inspect()
    {
        VerifyOwner();
        return (_resident, _reserved, _retiredBytes, _cache.Values.Sum(value => value.Pins), _cache.Count, _jobs.Count);
    }

    internal ImageOptions Options => _options;
    internal void ObserveAvatar(string role, string outcome) =>
        _journal.Record(_journal.Mode, "avatars", outcome, data: new { role });
    internal void FlushDiagnostics() => _journal.Flush();

    internal ImageService CreateValidationGeneration(ImageOptions options)
    {
        VerifyOwner();
        if (_diagnosticPort < 0) throw new InvalidOperationException("Image validation is not active.");
        var generation = new ImageService(options, _journal);
        generation.SetMenu(true);
        return generation;
    }

    private ImageLease Pin(ImageResource resource)
    {
        resource.Last = ++_serial;
        resource.Pins++;
        return new(resource, image =>
        {
            image.Pins--;
            if (_open) Trim();
        });
    }

    private void CancelSubscriber(Job job, Subscriber subscriber)
    {
        if (!job.Subscribers.Remove(subscriber)) return;
        subscriber.Registration.Dispose();
        subscriber.Result.TrySetCanceled();
        if (job.Subscribers.Count == 0) Cancel(job);
    }

    internal void SetMenu(bool open)
    {
        VerifyOwner();
        if (_disposed || _open == open) return;
        _open = open;
        if (open) _menuGate = new CancellationTokenSource();
        else
        {
            _menuGate?.Cancel();
            _menuGate?.Dispose();
            _menuGate = null;
        }
        if (_pump != null) _pump.enabled = open;
        _lastTick = Time.realtimeSinceStartupAsDouble;
        Record(open ? "menu" : "paused");
        if (!open)
            foreach (var job in _jobs.ToArray()) Cancel(job, "menuSuspended");
    }

    private void Cancel(Job job, string reason = "subscriberCancelled")
    {
        if (!job.Stop.IsCancellationRequested) Record("cancelRequested", key: job.Key, job: job, extra: new { reason });
        job.Stop.Cancel();
        if (job.Request != null) Record("httpAborted", DiagnosticJournal.Milliseconds(job.HttpStarted), job.Key, job,
            new { request = job.HttpId, bodyBytes = job.Body?.Length });
        job.Request?.Abort();
        if (job.Worker == null) Complete(job, ImageFailure.None);
        else CompleteSubscribers(job, null, ImageFailure.None);
    }

    internal void Tick()
    {
        if (!_open) return;
        CollectRetired();
        if (!_shutdown.IsCompleted) return;
        Trim();
        var now = Time.realtimeSinceStartupAsDouble;
        foreach (var entry in _cache.Values) entry.Advance(now - _lastTick);
        _lastTick = now;
        if (_jobs.Count == 0) return;
        for (var i = _jobs.Count - 1; i >= 0; i--)
        {
            var job = _jobs[i];
            if (job.Worker?.IsCompleted == true) Complete(job, job.Worker.GetAwaiter().GetResult());
            else if (!job.Stop.IsCancellationRequested && job.Key.Identity == "Prestige"
                && job.Subscribers.All(subscriber => subscriber.Token.IsCancellationRequested)) Cancel(job);
            else if (job.Request is { } request && (request.isDone || now - job.Started >= 15))
                EndHttp(job, now);
        }
        if (_decoding == null)
        {
            var next = _primaryOwner is { Ready: true } primary ? primary :
                _primaryOwner == null ? _jobs.Find(job => job.Ready) : null;
            if (next != null) StartWorker(next);
        }
        for (var slot = 0; slot < _scratch.Length; slot++)
        {
            if (_jobs.Any(job => job.Slot == slot)) continue;
            var direct = _primaryOwner == null;
            var job = _jobs.Find(item => item.Slot < 0 && item.Worker == null && !item.Ready &&
                (direct || !item.PrimaryOnly));
            if (job != null)
            {
                if (direct) _primaryOwner = job;
                job.Started = now;
                StartHttp(job, slot);
            }
        }
    }

    private void StartHttp(Job job, int slot)
    {
        try
        {
            job.Slot = slot;
            var buffer = _primaryOwner == job ? _primary ??= new byte[ImageInput.MaxInput] : null;
            job.Body = new ImageDownload(_scratch[slot] ??= new byte[ImageOptions.Chunk], buffer,
                _pool ??= new ImageBlockPool(_options.PoolBytes));
            job.Request = new UnityWebRequest(job.Address.AbsoluteUri, "GET", job.Body, null)
                { redirectLimit = 0, timeout = 15, disposeDownloadHandlerOnDispose = false };
            job.Request.SetRequestHeader("User-Agent", LeaderboardHttpTransport.UserAgent);
            job.HttpId = _journal.NextId();
            job.HttpStarted = Stopwatch.GetTimestamp();
            job.Request.SendWebRequest();
            Record("http", key: job.Key, job: job, extra: new { request = job.HttpId, queueMs = DiagnosticJournal.Milliseconds(job.QueuedAt) });
        }
        catch (Exception) { Complete(job, ImageFailure.Network); }
    }

    private void EndHttp(Job job, double now)
    {
        var request = job.Request!;
        var status = request.responseCode;
        Record("httpFinished", DiagnosticJournal.Milliseconds(job.HttpStarted), job.Key, job,
            new { request = job.HttpId, status, bodyBytes = job.Body?.Length, redirect = status is 301 or 302 or 303 or 307 or 308 });
        if (status is 301 or 302 or 303 or 307 or 308) Record("retry", key: job.Key, job: job, extra: new { reason = "redirect" });
        if (now - job.Started >= 15) { request.Abort(); Complete(job, ImageFailure.Network); return; }
        if (status is 301 or 302 or 303 or 307 or 308)
        {
            var location = request.GetResponseHeader("Location");
            if (++job.Redirects > 3 || string.IsNullOrWhiteSpace(location)
                || !Uri.TryCreate(job.Address, location, out var next) || !Allowed(next))
            { Complete(job, ImageFailure.Source); return; }
            var slot = job.Slot;
            ReleaseHttp(job);
            job.Address = next;
            StartHttp(job, slot);
            return;
        }
        if (job.Body!.TooLarge) { Complete(job, ImageFailure.InputLimit); return; }
        if (status == 404) { Complete(job, ImageFailure.NotFound); return; }
        if (job.Body.NeedsPrimary && _primaryOwner != job)
        {
            ReleaseHttp(job);
            job.PrimaryOnly = true;
            job.Address = job.Source;
            job.Redirects = 0;
            Record("primaryRetry", key: job.Key, job: job, extra: new { reason = "primaryBufferRequired" });
            return;
        }
        if (request.result != UnityWebRequest.Result.Success || status < 200 || status >= 300)
        { Complete(job, ImageFailure.Network); return; }
        request.Dispose();
        job.Request = null;
        job.Slot = -1;
        job.Ready = true;
        job.BodyReady = Stopwatch.GetTimestamp();
    }

    private void ReleaseHttp(Job job)
    {
        job.Request?.Dispose();
        job.Request = null;
        job.Body?.ReturnBlocks();
        job.Body?.Dispose();
        job.Body = null;
        job.Slot = -1;
    }

    private void StartWorker(Job job)
    {
        var input = _primary ??= new byte[ImageInput.MaxInput];
        var length = job.Body!.Length;
        if (_primaryOwner != job) job.Body!.CopyTo(input);
        ReleaseHttp(job);
        _decoding = _primaryOwner = job;
        job.Ready = false;
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(job.Stop.Token, _menuGate!.Token);
        var stop = lifetime.Token;
        job.DecodeStarted = Stopwatch.GetTimestamp();
        Record("workerQueued", key: job.Key, job: job, extra: new { inputBytes = length, readyWaitMs = DiagnosticJournal.Milliseconds(job.BodyReady) });
        job.Worker = Task.Run(async () =>
        {
            using var operation = lifetime;
            var entered = false;
            try
            {
                await Worker.WaitAsync(stop).ConfigureAwait(false);
                entered = true;
                _journal.Record(job.DiagnosticMode, "images", "workerStarted", ms: DiagnosticJournal.Milliseconds(job.DecodeStarted), operation: job.DiagnosticId);
                var header = ImageInput.Inspect(input, length, () => stop.IsCancellationRequested);
                _journal.Record(job.DiagnosticMode, "images", "sourceInspected", ms: DiagnosticJournal.Milliseconds(job.DecodeStarted),
                    operation: job.DiagnosticId, data: new { width = header.Width, height = header.Height, frames = header.Frames,
                        durationMs = header.Duration, inputBytes = length, bufferBytes = input.Length, category = job.Key.Identity });
                stop.ThrowIfCancellationRequested();
                PrivateDecoder.Decode decode;
                try { decode = PrivateDecoder.Get(); }
                catch (Exception) { return ImageFailure.Dependency; }
                OnMain(stop, () => Record("codecEntry", job: job));
                decode(input, length, header.Width, header.Height, header.Frames, header.Duration, _options.Size,
                    delays => Admit(job, delays, stop),
                    (page, side, bytes) => OnMain(stop, () => Upload(job, page, side, bytes)),
                    stop.ThrowIfCancellationRequested,
                    (decodeMs, scaleMs, prepareMs, bitmapBytes, atlasBytes, width, height) =>
                        _journal.Record(job.DiagnosticMode, "images", "codecMetrics", operation: job.DiagnosticId,
                            data: new { decodeMs, scaleMs, prepareMs, bitmapBytes, atlasBytes, width, height }));
                return ImageFailure.None;
            }
            catch (OperationCanceledException) { return ImageFailure.None; }
            catch (ImageInput.Rejected error)
            {
                return error.Message switch
                {
                    "INPUT_LIMIT" => ImageFailure.InputLimit,
                    "DIMENSION_LIMIT" => ImageFailure.DimensionLimit,
                    "FRAME_LIMIT" => ImageFailure.FrameLimit,
                    "DURATION_LIMIT" => ImageFailure.DurationLimit,
                    _ => ImageFailure.Format
                };
            }
            catch (CacheFull) { return ImageFailure.CacheLimit; }
            catch (Exception error)
            {
                _journal.Record(job.DiagnosticMode, "images", "codecFailure", operation: job.DiagnosticId,
                    data: new { category = error.GetType().Name,
                        reason = error is InvalidDataException && error.Message is "Codec" or "Metadata" or "Frame timing" or "Raster allocation" or "Bitmap allocation" or "Decode"
                            ? error.Message : null });
                return ImageFailure.Decode;
            }
            finally
            {
                job.DecodeFinished = Stopwatch.GetTimestamp();
                _journal.Record(job.DiagnosticMode, "images", "workerFinished", ms: (job.DecodeFinished - job.DecodeStarted) * 1000d / Stopwatch.Frequency,
                    operation: job.DiagnosticId, data: new { cancelled = stop.IsCancellationRequested });
                if (entered) Worker.Release();
            }
        });
        Record("decode", key: job.Key, job: job);
    }

    private sealed class CacheFull : Exception { }

    private int[] Admit(Job job, int[] delays, CancellationToken stop)
    {
        var plan = ImagePlan.Create(_options, delays, job.Key.Identity != "Prestige");
        var fallback = job.Key.Identity == "Prestige" ? "category" : !_options.Animated ? "animationDisabled" : "sampling";
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            var state = 0;
            OnMain(stop, () =>
            {
                CollectRetired();
                var limit = _options.CacheBytes;
                while (_resident + _reserved + plan.Bytes > limit && EvictOne()) { }
                if (Accounted + plan.Bytes <= limit ||
                    (plan.Route != ImageRoute.Animated && Accounted + plan.Bytes <= limit * 3 / 2 && _retiredBytes == 0))
                {
                    job.Plan = plan;
                    _reserved = plan.Bytes;
                    state = 1;
                    Record(plan.Route == ImageRoute.First ? "fallback" : "reserve", key: job.Key, job: job,
                        extra: new { route = plan.Route.ToString(), width = _options.Size, height = _options.Size,
                            frames = plan.Frames.Length, sourceFrames = delays.Length, bytes = plan.Bytes,
                            reason = plan.Route == ImageRoute.First ? fallback : null });
                }
                else if (_retiredBytes == 0) state = -1;
            });
            if (state == 1) return plan.Frames;
            if (state == 0) { if (stop.WaitHandle.WaitOne(16)) stop.ThrowIfCancellationRequested(); continue; }
            if (plan.Route != ImageRoute.Animated) throw new CacheFull();
            fallback = "memoryBudget";
            plan = ImagePlan.Create(_options, delays, false);
        }
    }

    private void OnMain(CancellationToken stop, Action action)
    {
        var handoff = new ImageHandoff();
        _main.Post(_ => handoff.Dispatch(stop, () =>
        {
            if (!_open) throw new OperationCanceledException();
            action();
        }), null);
        handoff.Wait(stop);
    }

    private void Upload(Job job, IntPtr data, int side, int bytes)
    {
        var started = Stopwatch.GetTimestamp();
        var texture = new Texture2D(side, side, TextureFormat.RGBA32, false, false)
            { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        job.IncompleteTexture = texture;
        texture.LoadRawTextureData(data, bytes);
        texture.Apply(false, true);
        var sprite = Sprite.Create(texture, new Rect(0, 0, side, side), new Vector2(.5f, .5f), 100, 0, SpriteMeshType.FullRect);
        if (sprite == null) throw new InvalidDataException("Sprite allocation");
        job.Sprites.Add(sprite);
        job.IncompleteTexture = null;
        job.UploadedBytes += bytes;
        Record("upload", DiagnosticJournal.Milliseconds(started), job.Key, job, new { side, bytes });
    }

    private void Complete(Job job, ImageFailure error)
    {
        if (!_jobs.Remove(job)) return;
        ReleaseHttp(job);
        var cancelled = job.Stop.IsCancellationRequested;
        if (_primaryOwner == job) _primaryOwner = null;
        ImageResource? resource = null;
        if (_decoding == job)
        {
            Record("decodeExit", (job.DecodeFinished - job.DecodeStarted) * 1000d / Stopwatch.Frequency, job.Key, job);
            _decoding = null;
            _reserved = 0;
            if (job.IncompleteTexture is { } partial)
                Retire(partial.width * partial.height * 4, new Object[] { partial });
            if (!cancelled && error == ImageFailure.None && job.Plan is { } plan && plan.Bytes == job.UploadedBytes
                && job.Subscribers.Any(subscriber => !subscriber.Token.IsCancellationRequested))
            {
                resource = new ImageResource(plan, job.Sprites) { Last = ++_serial };
                _cache.Add(job.Key, resource);
                _resident += plan.Bytes;
                Record("commit", key: job.Key, job: job);
            }
            else if (job.Sprites.Count > 0)
                Retire(job.Sprites.Sum(sprite => sprite.texture.width * sprite.texture.height * 4), Objects(job.Sprites));
        }
        if (!cancelled && error == ImageFailure.NotFound)
        {
            if (_missing.Count >= 128) _missing.Remove(_missing.Keys.First());
            _missing[job.Key] = Time.realtimeSinceStartupAsDouble + 60;
        }
        if (error == ImageFailure.Dependency) _dependencyFailed = true;
        if (!cancelled && resource == null && error == ImageFailure.None) error = ImageFailure.Decode;
        if (error != ImageFailure.None) Record(error.ToString(), key: job.Key, job: job);
        Record(cancelled ? "cancelled" : resource != null ? "completed" : "failed",
            DiagnosticJournal.Milliseconds(job.QueuedAt), job.Key, job, new { failure = error.ToString() });
        CompleteSubscribers(job, resource, error);
        job.Stop.Dispose();
    }

    private void CompleteSubscribers(Job job, ImageResource? resource, ImageFailure error)
    {
        foreach (var subscriber in job.Subscribers)
        {
            subscriber.Registration.Dispose();
            if (subscriber.Token.IsCancellationRequested || job.Stop.IsCancellationRequested) subscriber.Result.TrySetCanceled();
            else subscriber.Result.TrySetResult(new ImageResult(resource == null ? null : Pin(resource), error));
        }
        job.Subscribers.Clear();
    }

    private long Accounted => _resident + _reserved + _retiredBytes;
    private void Trim()
    {
        while (_resident + _reserved > _options.CacheBytes && EvictOne()) { }
    }

    private bool EvictOne()
    {
        var item = _cache.Where(pair => pair.Value.Pins == 0).OrderBy(pair => pair.Value.Last).FirstOrDefault();
        if (item.Value == null) return false;
        _cache.Remove(item.Key);
        _resident -= item.Value.Plan.Bytes;
        Record("evicted", DiagnosticJournal.Milliseconds(item.Value.Created), item.Key, extra: new { item.Value.Reuses, reason = "capacity", bytes = item.Value.Plan.Bytes });
        Retire(item.Value.Plan.Bytes, Objects(item.Value.Sprites));
        return true;
    }

    private static Object[] Objects(List<Sprite> sprites) => sprites.SelectMany(sprite => new Object[] { sprite, sprite.texture }).ToArray();

    private void Retire(int bytes, Object[] objects)
    {
        _retiredBytes += bytes;
        Retired.Add((bytes, objects, Stopwatch.GetTimestamp()));
        Record("retired", extra: new { bytes });
        foreach (var item in objects) Object.Destroy(item);
    }

    private void CollectRetired()
    {
        for (var i = Retired.Count - 1; i >= 0; i--)
            if (Retired[i].Objects.All(item => item == null))
            {
                var retired = Retired[i];
                _retiredBytes -= retired.Bytes;
                Retired.RemoveAt(i);
                Record("cleanup", DiagnosticJournal.Milliseconds(retired.Started), extra: new { bytes = retired.Bytes });
            }
    }

    public void Dispose()
    {
        VerifyOwner();
        if (_disposed) return;
        SetMenu(false);
        _disposed = true;
        foreach (var resource in _cache.Values)
        {
            resource.Revoke();
            Retire(resource.Plan.Bytes, Objects(resource.Sprites));
        }
        _cache.Clear();
        _resident = 0;
        _missing.Clear();
        if (_decoding is { } job)
        {
            _shutdown = FinishDisposedAsync(job);
        }
        _pool = null;
        _primary = null;
        Array.Clear(_scratch, 0, _scratch.Length);
        if (_pump != null)
        {
            _pump.Service = null;
            Object.Destroy(_pump.gameObject);
        }
    }

    private void VerifyOwner()
    {
        if (_owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Image service requires the Unity thread.");
    }

    private async Task FinishDisposedAsync(Job job)
    {
        var result = await job.Worker!;
        Complete(job, result);
    }

    private void Record(string detail, double milliseconds = 0, ImageKey? key = null, Job? job = null, object? extra = null)
    {
        _journal.ObserveImageMemory(Accounted);
        _journal.Record(job?.DiagnosticMode ?? (_journal.Mode == BoardRunMode.Off ? BoardRunMode.Normal : _journal.Mode),
            "images", detail, ms: milliseconds, operation: job?.DiagnosticId ?? 0, data: new
            {
                resident = _resident, reserved = _reserved, retired = _retiredBytes,
                queued = _jobs.Count, activeHttp = _jobs.Count(item => item.Slot >= 0),
                category = key?.Identity ?? job?.Key.Identity, extra
            });
    }
}

internal sealed class ImagePump : MonoBehaviour
{
    internal ImageService? Service;
    private void Update() => Service?.Tick();
}
