using System;
using HMUI;
using UnityEngine;

namespace BoardX.UI;

internal static class BoardModalBounds
{
    // Both target HMUI versions insert their Blocker just before the modal.
    internal static RectTransform GetBlocker(ModalView modal)
    {
        var root = modal.transform;
        var index = root.GetSiblingIndex();
        if (index > 0 && root.parent.GetChild(index - 1) is RectTransform { name: "Blocker" } blocker
            && blocker.TryGetComponent<Touchable>(out _))
            return blocker;
        throw new InvalidOperationException("BoardX could not locate the HMUI modal blocker.");
    }

    internal static void Fit(RectTransform target, RectTransform table)
    {
        var parent = (RectTransform)target.parent;
        var bounds = BoardTable.RelativeRect(table, parent)!.Value;
        target.anchorMin = target.anchorMax = target.pivot = Vector2.one * .5f;
        target.sizeDelta = bounds.size;
        target.anchoredPosition = bounds.center - parent.rect.center;
    }
}
