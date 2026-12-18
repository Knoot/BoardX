using HMUI;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal static class RoundedImageMask
{
    internal static ImageView Create(BoardStyle.Graphics graphics, RectTransform parent, Sprite sprite)
    {
        var image = graphics.Panel(parent, sprite, Color.white);
        image.gameObject.name = "BoardX rounded image mask";
        image.gameObject.AddComponent<Mask>().showMaskGraphic = false;
        return image;
    }

    internal static void LayoutSliced(ImageView mask, Vector2 size, float radius)
    {
        // HMUI's sliced mesh uses pixelsPerUnit directly, without pixelsPerUnitMultiplier.
        // Scale the mask uniformly so the shared sprite's corner has the requested radius.
        var border = mask.sprite.border.x / mask.pixelsPerUnit;
        var scale = Mathf.Min(size.x, size.y) * radius / border;
        if (scale <= 0) return;
        var rect = mask.rectTransform;
        rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.one * .5f;
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = size / scale;
        rect.localScale = Vector3.one * scale;
    }
}
