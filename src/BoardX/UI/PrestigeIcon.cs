using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using BeatSaberMarkupLanguage;
using BoardX.Core;
using BoardX.Images;
using HMUI;

namespace BoardX.UI;

internal sealed class PrestigeIcon
{
    private readonly ImageView _view;
    private readonly ImageBinding _binding;
    private readonly HoverHint _hint;
    private CancellationTokenSource? _request;
    private string _suffix = "";
    private int? _value;

    internal PrestigeIcon(ImageView view)
    {
        _view = view;
        _binding = ImageBinding.Attach(view);
        _hint = BeatSaberUI.DiContainer.InstantiateComponent<HoverHint>(view.gameObject);
        view.preserveAspect = true;
        Clear();
    }

    internal void SetSuffix(string suffix)
    {
        _suffix = suffix;
        if (_value is int value) _hint.text = "BeatLeader Prestige " + value.ToString(CultureInfo.InvariantCulture) + suffix;
    }

    internal void Set(PrestigeService? prestige, ImageService? images,
        Func<CancellationToken, Task<int?>> resolve, Func<bool> current, Action<string>? failed = null)
    {
        Clear();
        if (prestige == null || images == null) return;
        var request = _request = new CancellationTokenSource();
        _ = LoadAsync(prestige, images, resolve, current, request, failed);
    }

    internal void Clear()
    {
        var request = _request;
        _request = null;
        request?.Cancel();
        _value = null;
        if (_view == null) return;
        HideHint();
        _hint.enabled = false;
        _hint.text = "";
        _binding.Bind(null);
        _view.enabled = _view.raycastTarget = false;
    }

    internal void HideHint()
    {
        if (_hint != null && _hint.enabled) BeatSaberUI.HoverHintController.HideHintInstant(_hint);
    }

    private async Task LoadAsync(PrestigeService prestige, ImageService images,
        Func<CancellationToken, Task<int?>> resolve, Func<bool> current, CancellationTokenSource request, Action<string>? failed)
    {
        ImageLease? lease = null;
        try
        {
            var token = request.Token;
            if (await resolve(token) is not int value || !IsCurrent()) return;
            var url = await prestige.GetIconAsync(value, token);
            if (url == null || !IsCurrent()) return;
            var image = await images.AcquireAsync(new ImageKey("Prestige", url, null), token);
            lease = image.Lease;
            if (lease == null || lease.Route == ImageRoute.Animated || !IsCurrent()) return;
            _binding.Bind(lease);
            lease = null;
            _value = value;
            SetSuffix(_suffix);
            _hint.enabled = _view.enabled = _view.raycastTarget = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { failed?.Invoke("Prestige: " + error.GetType().Name); }
        finally
        {
            lease?.Dispose();
            if (_request == request) _request = null;
            request.Dispose();
        }

        bool IsCurrent() => _request == request && !request.IsCancellationRequested
            && _view != null && _view.gameObject.activeInHierarchy && current();
    }
}
