using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed class ProviderMenuButton : Button
{
    internal TMP_Text Caption = null!;
    internal Image Icon = null!;
    private Color _providerColor;
    private bool _hovered;

    internal void Configure(Color color, bool available)
    {
        _providerColor = color;
        if (!available) _hovered = false;
        interactable = available;
        targetGraphic.enabled = available;
        targetGraphic.raycastTarget = available;
        Icon.gameObject.SetActive(available);
        Paint();
    }

    public override void OnPointerEnter(PointerEventData eventData)
    {
        base.OnPointerEnter(eventData);
        _hovered = IsInteractable();
        Paint();
    }

    public override void OnPointerExit(PointerEventData eventData)
    {
        base.OnPointerExit(eventData);
        ResetHover();
    }

    protected override void OnDisable()
    {
        ResetHover();
        base.OnDisable();
    }

    internal void ResetHover()
    {
        _hovered = false;
        Paint();
    }

    private void Paint()
    {
        if (Caption == null || Icon == null || targetGraphic == null) return;
        var hovered = _hovered && IsInteractable();
        targetGraphic.color = hovered ? _providerColor : BoardStyle.Alternate;
        Caption.color = Icon.color = hovered ? BoardStyle.Background : _providerColor;
    }
}
