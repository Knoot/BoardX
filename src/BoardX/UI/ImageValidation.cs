using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using BoardX.Images;
using TMPro;
using UnityEngine;

namespace BoardX.UI;

internal sealed partial class ImageDiagnostics
{
    private static readonly string[] Steps =
    {
        "Inspect the static pair: correct proportions and clean edges.",
        "Inspect the GIF pair: motion must stay synchronized.",
        "Move your head: verify curvature and clipping in the masked tiles.",
        "Press Continue, close this dialog, change Image settings, press OK and reopen Image Diagnostics.",
        "Press Continue, close the dialog and settings, play a map, then reopen this dialog.",
        "Press Continue, close the dialog and settings, watch a replay, then reopen this dialog.",
        "Confirm images can load again after returning to the menu."
    };
    private const int StressCycles = 120;
    private string? _runDirectory;
    private string? _origin;
    private TMP_Text? _instruction;
    private ImageBinding[]? _validationViews;
    private CancellationTokenSource? _suite;
    private CancellationTokenSource? _transitionLoad;
    private ImageService? _validationGeneration;
    private int _step, _passed, _failed, _skipped;
    private bool _waiting;
    private readonly string _generation = Guid.NewGuid().ToString("N");

    private async Task<bool> StartValidationAsync(RectTransform parent)
    {
        _runDirectory = Environment.GetEnvironmentVariable("BOARDX_IMAGE_TEST_RESULTS");
        if (_runDirectory == null || !int.TryParse(Environment.GetEnvironmentVariable("BOARDX_IMAGE_TEST_PORT"), out var port))
            return false;
        _origin = $"http://127.0.0.1:{port}";
        if (service() is not { } images) { Record("manual", "enabled", "SKIP", "BoardX disabled"); return true; }
        _step = ReadNumber("manual-step.txt");
        _waiting = File.Exists(ResultPath("manual-wait.txt"));
        _instruction = BoardTable.CreateText(parent, "");
        BoardTable.Place(_instruction.rectTransform, 3, 3, 58, 7);
        _instruction.fontSize = 2.6f;
#if BS_1_44_1
        _instruction.textWrappingMode = TextWrappingModes.Normal;
#else
        _instruction.enableWordWrapping = true;
#endif
        _instruction.alignment = TextAlignmentOptions.Center;
        if (File.Exists(ResultPath("status.txt")) && File.ReadAllText(ResultPath("status.txt")).Trim() != "RUNNING")
        {
            Prompt("Validation finished. The launcher will assemble the ZIP.");
            return true;
        }
        if (_step == 3 && _waiting && File.ReadAllText(ResultPath("manual-wait.txt")) != _generation)
        {
            var changed = File.ReadAllText(ResultPath("previous-settings.txt")) != images.Options.ToString();
            FinishManual(changed, changed ? "new generation with updated settings" : "generation recreated but image settings unchanged");
        }
        if (_step is 4 or 5 && _waiting)
        {
            var transitioned = File.Exists(ResultPath("menu-return.txt"));
            if (transitioned)
            {
                var holdCancelled = File.Exists(ResultPath("hold-cancelled.txt"));
                FinishManual(holdCancelled, holdCancelled ? "correct transition and cancelled request observed" : "no cancellation observed");
            }
            else { Prompt("A menu exit and return is still required."); return true; }
        }
        if (_step >= Steps.Length)
        {
            await RunSuiteAsync(images);
            return true;
        }

        Prompt(Steps[_step]);
        var work = _work = new CancellationTokenSource();
        try
        {
            var graphics = new BoardStyle.Graphics();
            _validationViews = new ImageBinding[4];
            for (var i = 0; i < _validationViews.Length; i++)
            {
                var mask = graphics.Panel(parent, null, BoardStyle.Surface);
                BoardTable.Place(mask.rectTransform, 7 + i * 13, 11, 11, 10);
                mask.gameObject.AddComponent<UnityEngine.UI.RectMask2D>();
                var image = graphics.Panel(mask.rectTransform, null, Color.white);
                BoardTable.Place(image.rectTransform, .5f, 0, 10, 10.5f);
                _validationViews[i] = ImageBinding.Attach(image);
            }
            await Task.WhenAll(Show(0), Show(1), Show(2), Show(3));
            async Task Show(int index)
            {
                var result = await Get(images, index < 2 ? "visual-png" : "heavy", work.Token);
                if (work.IsCancellationRequested) { result.Lease?.Dispose(); return; }
                _validationViews![index].Bind(result.Lease);
                Record("visual", $"tile-{index}", result.Lease == null ? "FAIL" : "PASS", result.Lease?.Route.ToString() ?? result.Failure.ToString());
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_work, work)) _work = null;
            work.Dispose();
        }
        return true;
    }

    internal async Task NextValidationAsync(bool pass = true)
    {
        if (_runDirectory == null || _instruction == null || _suite != null || _step >= Steps.Length) return;
        if (pass && _step is 3 or 4 or 5)
        {
            _waiting = true;
            File.WriteAllText(ResultPath("manual-wait.txt"), _generation);
            if (_step == 3 && service() is { } configured)
                File.WriteAllText(ResultPath("previous-settings.txt"), configured.Options.ToString());
            if (File.Exists(ResultPath("menu-return.txt"))) File.Delete(ResultPath("menu-return.txt"));
            if (File.Exists(ResultPath("menu-exit.txt"))) File.Delete(ResultPath("menu-exit.txt"));
            if (File.Exists(ResultPath("hold-cancelled.txt"))) File.Delete(ResultPath("hold-cancelled.txt"));
            if (_step is 4 or 5 && service() is { } images)
            {
                _transitionLoad?.Cancel();
                var work = _transitionLoad = new CancellationTokenSource();
                _ = HoldAsync(images, work);
            }
            Prompt(Steps[_step]);
            return;
        }
        FinishManual(pass, "user confirmed");
        if (_step < Steps.Length) Prompt(Steps[_step]);
        else if (service() is { } images) await RunSuiteAsync(images);
    }

    private async Task HoldAsync(ImageService images, CancellationTokenSource work)
    {
        try { (await Get(images, "hold", work.Token, "transition-" + _step)).Lease?.Dispose(); }
        catch (OperationCanceledException)
        {
            if (!work.IsCancellationRequested)
            {
                Record("lifecycle", "hold", "PASS", "cancelled by menu gate");
                File.WriteAllText(ResultPath("hold-cancelled.txt"), "observed");
            }
        }
        finally
        {
            if (ReferenceEquals(_transitionLoad, work)) _transitionLoad = null;
            work.Dispose();
        }
    }

    internal void RecordValidationMenu(bool active, bool replay)
    {
        if (_runDirectory == null || !_waiting || _step is not (4 or 5)) return;
        Record("lifecycle", active ? "return" : "gate", "OBSERVED", "");
        if (!active && replay == (_step == 5)) File.WriteAllText(ResultPath("menu-exit.txt"), "observed");
        if (active && File.Exists(ResultPath("menu-exit.txt"))) File.WriteAllText(ResultPath("menu-return.txt"), "observed");
    }

    private void FinishManual(bool passed, string detail)
    {
        Record("manual", $"step-{_step + 1}", passed ? "PASS" : "FAIL", detail);
        _waiting = false;
        File.WriteAllText(ResultPath("manual-step.txt"), (++_step).ToString(CultureInfo.InvariantCulture));
        if (File.Exists(ResultPath("manual-wait.txt"))) File.Delete(ResultPath("manual-wait.txt"));
    }

    private async Task RunSuiteAsync(ImageService images)
    {
        if (_suite != null) return;
        var work = _suite = new CancellationTokenSource();
        var token = work.Token;
        var watch = Stopwatch.StartNew();
        var samples = new List<float>(4096);
        var gc = Enumerable.Range(0, GC.MaxGeneration + 1).Select(GC.CollectionCount).ToArray();
        _passed = _failed = _skipped = 0;
        try
        {
            Prompt("Automatic validation is running. Leave this window open.");
            await Observe(CheckSuiteAsync(images, token));
            Prompt("Stress validation is running. Leave this window open.");
            var stressStart = watch.ElapsedMilliseconds;
            for (var cycle = 0; cycle < StressCycles; cycle++)
            {
                token.ThrowIfCancellationRequested();
                var routes = (cycle % 3) switch
                {
                    0 => new[] { "png", "jpg", "png", "jpg" },
                    1 => new[] { "png", "gif", "jpg", "gif" },
                    _ => new[] { "heavy", "gif", "heavy", "gif" }
                };
                var tasks = routes.Select((route, index) => Get(images, route, token,
                    cycle % 4 == 0 ? $"warm-{index}" : $"{cycle}-{index}")).ToArray();
                var batch = Task.WhenAll(tasks);
                try { await Observe(batch); }
                catch
                {
                    foreach (var item in tasks)
                        if (item.Status == TaskStatus.RanToCompletion) item.Result.Lease?.Dispose();
                    throw;
                }
                var results = await batch;
                var ok = results.All(result => result.Lease != null || result.Failure == ImageFailure.CacheLimit);
                var bindings = _validationViews;
                if (bindings != null)
                    for (var i = 0; i < results.Length; i++) bindings[i].Bind(results[i].Lease);
                else
                    foreach (var result in results) result.Lease?.Dispose();
                if (cycle % 5 == 0)
                {
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var pending = Get(images, "hold", stop.Token, $"churn-{cycle}");
                    await Task.Yield();
                    stop.Cancel();
                    try { (await pending).Lease?.Dispose(); ok = false; }
                    catch (OperationCanceledException) { }
                }
                Check("stress", $"cycle-{cycle + 1}", ok);
                var counts = images.Inspect();
                using var process = Process.GetCurrentProcess();
                File.AppendAllText(ResultPath("memory.csv"), string.Join(",", cycle, watch.ElapsedMilliseconds, counts.Resident,
                    counts.Reserved, counts.Retired, counts.Leases, counts.Resources, counts.Jobs, GC.GetTotalMemory(false),
                    process.WorkingSet64, process.PrivateMemorySize64) + "\n");
                var pacing = (cycle + 1) * 1000 - (watch.ElapsedMilliseconds - stressStart);
                if (pacing > 0) await Observe(Task.Delay((int)pacing, token));
                if (_validationViews == bindings && bindings != null)
                    foreach (var binding in bindings) binding.Bind(null);
            }
            var manualFailed = File.ReadLines(ResultPath("scenarios.csv")).Any(line =>
                (line.Contains(",manual,", StringComparison.Ordinal) || line.Contains(",visual,", StringComparison.Ordinal))
                    && line.Contains(",FAIL,", StringComparison.Ordinal));
            var cookies = ResultPath("cookies.csv");
            if (File.Exists(cookies) && File.ReadLines(cookies).Any(line => line.EndsWith(",true", StringComparison.Ordinal)))
                Check("cookies", "engine-cookie-isolation", false);
            else
            {
                Record("cookies", "engine-cookie-isolation", "SKIP", "no fixture cookie observed; HTTPS isolation remains unverified");
                _skipped++;
            }
            var status = manualFailed || _failed > 0 ? "FAIL" : _skipped > 0 ? "INCOMPLETE" : "PASS";
            WriteSummary(status);
            Prompt("FINAL " + status);
        }
        catch (OperationCanceledException) { WriteSummary("INCOMPLETE"); }
        catch (Exception error)
        {
            Record("automatic", "unexpected", "FAIL", error.GetType().Name);
            WriteSummary("FAIL");
        }
        finally
        {
            _suite = null;
            work.Dispose();
        }

        async Task Observe(Task task)
        {
            while (!task.IsCompleted)
            {
                await Task.Yield();
                if (samples.Count < 300000) samples.Add(Time.unscaledDeltaTime * 1000);
            }
            await task;
        }

        void WriteSummary(string status)
        {
            images.FlushDiagnostics();
            samples.Sort();
            float Percentile(double p) => samples.Count == 0 ? 0 : samples[Math.Min(samples.Count - 1, (int)(p * samples.Count))];
            var counts = Enumerable.Range(0, gc.Length).Select(i => GC.CollectionCount(i) - gc[i]);
            File.WriteAllText(ResultPath("summary.json"), FormattableString.Invariant(
                $"{{\"status\":\"{status}\",\"passed\":{_passed},\"failed\":{_failed},\"skipped\":{_skipped},\"elapsedMs\":{watch.ElapsedMilliseconds},\"frameSamples\":{samples.Count},\"p50Ms\":{Percentile(.5)},\"p95Ms\":{Percentile(.95)},\"p99Ms\":{Percentile(.99)},\"maxMs\":{Percentile(1)},\"gcCollections\":[{string.Join(",", counts)}]}}"));
            File.WriteAllText(ResultPath("status.txt"), status);
        }
    }

    private async Task CheckSuiteAsync(ImageService images, CancellationToken token)
    {
        await Expect("png", ImageFailure.None);
        await Expect("jpg", ImageFailure.None);
        await Expect("gif", ImageFailure.None);
        await Expect("webp", ImageFailure.Format);
        await Expect("bad", ImageFailure.Format);
        await Expect("decode-error", ImageFailure.Decode);
        await Expect("recovery", ImageFailure.None);
        await Expect("overflow", ImageFailure.InputLimit);
        await Expect("big-header", ImageFailure.InputLimit);
        await Expect("missing", ImageFailure.NotFound);
        await Expect("missing", ImageFailure.NotFound);
        await Expect("error", ImageFailure.Network);
        await Expect("redirect", ImageFailure.None);
        await Expect("redirect-limit", ImageFailure.Source);
        await Expect("cross", ImageFailure.None);
        await Expect("cookie-set", ImageFailure.None);
        await Expect("cookie-check", ImageFailure.None);
        await Expect("cookie-cross", ImageFailure.None);
        await Expect("timeout", ImageFailure.Network);

        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var a = Get(images, "slow", cancelled.Token);
        await Task.Yield();
        var b = Get(images, "slow", token);
        cancelled.Cancel();
        var firstCancelled = false;
        try { (await a).Lease?.Dispose(); }
        catch (OperationCanceledException) { firstCancelled = true; }
        using var shared = (await b).Lease;
        using var hit = (await Get(images, "slow", token)).Lease;
        Check("automatic", "late-join-shared-cache-hit", firstCancelled && shared != null && hit != null
            && ReferenceEquals(shared.Resource, hit.Resource) && !ReferenceEquals(shared, hit));
        hit?.Dispose();
        Check("automatic", "idempotent-release", shared?.Resource.Pins == 1);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(async index =>
        {
            using var lease = (await Get(images, "padded", token, index.ToString(CultureInfo.InvariantCulture))).Lease;
            Check("automatic", $"pool-{index}", lease != null);
        }));
        for (var i = 0; i < 2; i++)
        {
            var url = Environment.GetEnvironmentVariable("BOARDX_IMAGE_PUBLIC_" + i);
            if (string.IsNullOrWhiteSpace(url)) { _skipped++; Record("automatic", $"cdn-{i}", "SKIP", "source unavailable"); continue; }
            using var lease = (await images.AcquireAsync(new ImageKey($"cdn-{i}", url!, null), token)).Lease;
            Check("automatic", $"cdn-{i}", lease != null);
        }
        await CheckGenerationsAsync(images, token);
        foreach (var name in new[] { "all-load-orders-in-unity", "gpu-process-memory", "allocator-bytes" })
        {
            _skipped++;
            Record("automatic", name, "SKIP", "no runtime assertion");
        }

        async Task Expect(string route, ImageFailure expected)
        {
            var result = await Get(images, route, token);
            using var lease = result.Lease;
            Check("automatic", route, result.Failure == expected && (lease != null) == (expected == ImageFailure.None));
        }
    }

    private async Task CheckGenerationsAsync(ImageService images, CancellationToken token)
    {
        var initial = images.Inspect();
        var options = ImageOptions.Normalize(true, 128, 20, 2, 16);
        var leases = new List<ImageLease>();
        var trial = _validationGeneration = images.CreateValidationGeneration(options);
        try
        {
            for (var i = 0; i < 30; i++)
            {
                var result = await Get(trial, "heavy", token, "pin-" + i);
                if (result.Lease is { } lease) leases.Add(lease);
            }
            var state = trial.Inspect();
            Check("automatic", "pinned-accounting", state.Leases == leases.Count && state.Reserved == 0
                && state.Resident > options.CacheBytes && state.Resident <= options.CacheBytes * 3 / 2
                && leases.Where(lease => lease.Route == ImageRoute.Animated).Sum(lease => (long)lease.Resource.Plan.Bytes) <= options.CacheBytes);
            Check("automatic", "animated-budget-fallback", leases.Any(lease => lease.Route == ImageRoute.Animated)
                && leases.Any(lease => lease.Route == ImageRoute.First));
            var retained = leases.FirstOrDefault();
            foreach (var lease in leases.Skip(1)) lease.Dispose();
            await Task.Yield();
            Check("automatic", "static-reserve-trim", trial.Inspect().Resident <= options.CacheBytes);
            trial.Dispose();
            Check("automatic", "generation-revokes-active-lease", retained?.Resource.Revoked == true);
        }
        finally
        {
            foreach (var lease in leases) lease.Dispose();
            trial.Dispose();
        }
        using var replacement = images.CreateValidationGeneration(options with { Animated = false });
        _validationGeneration = replacement;
        try
        {
            using var first = (await Get(replacement, "gif", token)).Lease;
            Check("automatic", "first-frame-with-animation-disabled", first?.Route == ImageRoute.First);
            Check("automatic", "generation-isolates-leases", images.Inspect().Leases == initial.Leases);
        }
        finally { _validationGeneration = null; }
    }

    private Task<ImageResult> Get(ImageService images, string route, CancellationToken token, string? revision = null) =>
        images.AcquireAsync(new ImageKey(route, _origin + "/" + route, revision), token);

    private void Check(string phase, string scenario, bool passed)
    {
        if (passed) _passed++;
        else _failed++;
        Record(phase, scenario, passed ? "PASS" : "FAIL", "");
    }

    private void StopValidationView()
    {
        _suite?.Cancel();
        _validationGeneration?.SetMenu(false);
        if (_validationViews != null)
            foreach (var view in _validationViews)
                if (view != null)
                {
                    view.Bind(null);
                    UnityEngine.Object.Destroy(view.transform.parent.gameObject);
                }
        _validationViews = null;
        if (_instruction != null) UnityEngine.Object.Destroy(_instruction.gameObject);
        _instruction = null;
    }

    private void Prompt(string message)
    {
        if (_instruction != null) _instruction.text = message;
        report("Image validation: " + message);
    }

    private string ResultPath(string filename) => Path.Combine(_runDirectory!, filename);
    private int ReadNumber(string filename) =>
        File.Exists(ResultPath(filename)) && int.TryParse(File.ReadAllText(ResultPath(filename)), out var value) ? value : 0;

    private void Record(string phase, string scenario, string status, string detail) =>
        File.AppendAllText(ResultPath("scenarios.csv"), $"{DateTimeOffset.UtcNow:O},{phase},{scenario},{status},{detail}\n");
}
