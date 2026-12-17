using HMUI;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed class SettingsScrollPane : MonoBehaviour
{
    private ScrollView _scroll = null!;
    private Canvas _viewportCanvas = null!;
    private Vector2 _viewportSize;
    private float _position;
    private int _restoreFrame;

    internal SettingsScrollPane Initialize(ScrollView scroll)
    {
        _scroll = scroll;
        var viewport = scroll.viewportTransform;
        var content = scroll.contentTransform;
        // BSML fits both axes to preferred size, including the stock 90-unit toggle rows.
        // Follow the viewport width and let BSML/HMUI measure the height for scrolling.
        content.GetComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        content.sizeDelta = new Vector2(0, content.sizeDelta.y);
        content.anchoredPosition = new Vector2(0, content.anchoredPosition.y);

        // The BSML viewport's VRGraphicRaycaster rejects hits outside its own Canvas rect.
        _viewportCanvas = viewport.GetComponent<Canvas>() ?? viewport.gameObject.AddComponent<Canvas>();
        _viewportCanvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord2;
        if (!viewport.TryGetComponent<RectMask2D>(out _)) viewport.gameObject.AddComponent<RectMask2D>();
        if (!viewport.TryGetComponent<Touchable>(out _)) viewport.gameObject.AddComponent<Touchable>();
        return this;
    }

    internal void SetSorting(Canvas modal)
    {
        _viewportCanvas.overrideSorting = true;
        _viewportCanvas.sortingLayerID = modal.sortingLayerID;
        _viewportCanvas.sortingOrder = modal.sortingOrder + 1;
    }

    private void OnEnable() => _restoreFrame = Time.frameCount + 1;

    private void LateUpdate()
    {
        var size = _scroll.viewportTransform.rect.size;
        if (size != _viewportSize)
        {
            _viewportSize = size;
            // BSML updates content size on the following frame and may reset the offset.
            _restoreFrame = Time.frameCount + 1;
        }
        if (Time.frameCount < _restoreFrame) return;
        if (_restoreFrame != 0)
        {
            _restoreFrame = 0;
            _scroll.ScrollTo(Mathf.Clamp(_position, 0, Mathf.Max(0, _scroll.scrollableSize)), false);
        }
        _position = _scroll.position;
    }
}
