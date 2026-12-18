using System;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using BoardX.Images;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed class AvatarSlot
{
    private readonly RectTransform _bounds;
    private readonly Image _image, _loading;
    private readonly ImageBinding _binding;
    private readonly Graphic? _letter;
    private CancellationTokenSource? _request;
    private AvatarSource? _source;
    private bool _shown;
    private ImageService? _service;
    private readonly string _role;
    internal RectTransform Bounds => _bounds;

    internal AvatarSlot(BoardStyle.Graphics graphics, BoardIcons icons, RectTransform parent, string role, Graphic? letter = null)
    {
        _role = role;
        _bounds = (RectTransform)new GameObject("BoardX avatar slot", typeof(RectTransform))
            { layer = parent.gameObject.layer }.transform;
        _bounds.SetParent(parent, false);
        var mask = RoundedImageMask.Create(graphics, Bounds, icons.Get("avatar-mask")).rectTransform;
        Stretch(mask);
        Stretch(graphics.Panel(mask, null, BoardStyle.Alternate).rectTransform);
        var view = graphics.Panel(mask, null, Color.white);
        _image = view;
        _binding = ImageBinding.Attach(view);
        Stretch(view.rectTransform);
        _loading = graphics.Panel(Bounds, null, BoardStyle.Accent);
        _loading.rectTransform.anchorMin = _loading.rectTransform.anchorMax = new Vector2(.8f, .2f);
        _loading.rectTransform.sizeDelta = new Vector2(.65f, .65f);
        _loading.gameObject.SetActive(false);
        _letter = letter;
        Bounds.gameObject.SetActive(false);
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }

    internal void Set(ImageService? service, AvatarSource? source, bool shown)
    {
        if (_shown == shown && Equals(_source, source)) return;
        var old = _request;
        _request = null;
        old?.Cancel();
        if (old != null) _service?.ObserveAvatar(_role, "cancelled");
        if (_image.enabled) _service?.ObserveAvatar(_role, "released");
        _binding.Bind(null);
        _service = service;
        _shown = shown;
        _source = source;
        Bounds.gameObject.SetActive(shown);
        _image.enabled = false;
        if (_letter != null) _letter.enabled = shown;
        _loading.gameObject.SetActive(shown && service != null && source != null);
        if (shown && service != null && source != null)
        {
            var request = _request = new CancellationTokenSource();
            service.ObserveAvatar(_role, "loading");
            _ = Load(service, source, request);
        }
    }

    internal void Clear() => Set(null, null, false);

    internal static ImageKey Key(AvatarSource source) => new("Avatar", source.Url, source.Revision);

    private async Task Load(ImageService service, AvatarSource source, CancellationTokenSource request)
    {
        ImageLease? lease = null;
        try
        {
            lease = (await service.AcquireAsync(Key(source), request.Token)).Lease;
            if (lease == null)
            {
                if (_request == request) service.ObserveAvatar(_role, "failed");
                return;
            }
            if (request.IsCancellationRequested || _request != request || _image == null || !_image.gameObject.activeInHierarchy)
            {
                service.ObserveAvatar(_role, "stale");
                return;
            }
            _binding.Bind(lease);
            lease = null;
            _image.enabled = true;
            service.ObserveAvatar(_role, "ready");
            if (_letter != null) _letter.enabled = false;
        }
        catch (OperationCanceledException) { }
        finally
        {
            lease?.Dispose();
            if (_request == request)
            {
                _request = null;
                if (_loading != null) _loading.gameObject.SetActive(false);
            }
            request.Dispose();
        }
    }
}
