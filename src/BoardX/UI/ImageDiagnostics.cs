using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Images;
using HMUI;
using UnityEngine;

namespace BoardX.UI;

// Explicit opt-in test consumer. Ordinary BoardX views never request images.
internal sealed partial class ImageDiagnostics(Func<ImageService?> service, Action<string> report)
{
    private CancellationTokenSource? _work;
    private ImageBinding[]? _views;
    internal static bool Enabled => Array.IndexOf(Environment.GetCommandLineArgs(), "--boardx-image-diagnostics") >= 0;

    internal async Task StartAsync(RectTransform parent)
    {
        Stop();
        if (await StartValidationAsync(parent)) return;
        if (service() is not { } images) { report("Image diagnostic: BoardX is disabled."); return; }
        var path = Path.Combine(IPA.Utilities.UnityGame.UserDataPath, "BoardX", "image-test-urls.txt");
        if (!File.Exists(path)) { report("Image diagnostic: image-test-urls.txt is missing."); return; }
        var work = _work = new CancellationTokenSource();
        try
        {
            var urls = await Task.Run(() =>
            {
                using var reader = File.OpenText(path);
                return new[] { reader.ReadLine(), reader.ReadLine() };
            }, work.Token);
            work.Token.ThrowIfCancellationRequested();
            _views = new ImageBinding[4];
            var graphics = new BoardStyle.Graphics();
            for (var index = 0; index < _views.Length; index++)
            {
                var panel = graphics.Panel(parent, null, Color.white);
                BoardTable.Place(panel.rectTransform, 8 + index * 12, 8, 10, 10);
                _views[index] = ImageBinding.Attach(panel);
            }
            await Task.WhenAll(Load(0), Load(1), Load(2), Load(3));

            async Task Load(int index)
            {
                if (!Uri.TryCreate(urls[index / 2], UriKind.Absolute, out var uri))
                { report("Image diagnostic: SKIP missing or invalid source."); return; }
                var result = await images.AcquireAsync(new ImageKey("diagnostic", uri.OriginalString, null), work.Token);
                if (work.IsCancellationRequested) { result.Lease?.Dispose(); return; }
                _views![index].Bind(result.Lease);
                report(result.Lease == null ? "Image diagnostic: FAIL " + result.Failure : "Image diagnostic: PASS " + result.Lease.Route);
            }
        }
        catch (OperationCanceledException) { report("Image diagnostic: SKIP cancelled."); }
        finally
        {
            if (ReferenceEquals(_work, work)) _work = null;
            work.Dispose();
        }
    }

    internal void Stop()
    {
        StopValidationView();
        _work?.Cancel();
        _work = null;
        if (_views == null) return;
        foreach (var view in _views)
        {
            if (view == null) continue;
            view.Bind(null);
            UnityEngine.Object.Destroy(view.gameObject);
        }
        _views = null;
    }
}
