using System;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    internal const float ColumnDebugWidth = 48f;
    internal const float ColumnDebugGap = 2f;
    private readonly float?[] _debugFonts = new float?[(int)Column.Count];
    private readonly float?[] _debugWidths = new float?[(int)Column.Count];
    private readonly float[] _appliedColumnWidths = new float[(int)Column.Count];
    private readonly (TMP_Text Font, TMP_Text Width)[] _debugReadouts = new (TMP_Text, TMP_Text)[(int)Column.Count];
    private Button _columnDebugButton = null!;
    private RectTransform? _columnDebugPanel;
    internal bool ColumnDebugVisible { get; private set; }
    internal Action? ColumnDebugVisibilityChanged;

    private float ColumnFont(int column) => _debugFonts[column] ?? Columns[column].FontSize;
    private float? RequestedColumnWidth(int column) => _debugWidths[column] ?? Columns[column].Width;

    private void ToggleColumnDebug()
    {
        if (ColumnDebugVisible) CloseColumnDebug();
        else
        {
            if (_columnDebugPanel == null) CreateColumnDebug();
            ColumnDebugVisible = true;
            _columnDebugButton.targetGraphic.color = BoardStyle.You;
            LayoutColumnDebug();
            ColumnDebugVisibilityChanged?.Invoke();
        }
    }

    internal void CloseColumnDebug()
    {
        if (!ColumnDebugVisible) return;
        ColumnDebugVisible = false;
        _columnDebugButton.targetGraphic.color = BoardStyle.Surface;
        LayoutColumnDebug();
        ColumnDebugVisibilityChanged?.Invoke();
    }

    private void CreateColumnDebug()
    {
        const float rowHeight = BoardStyle.BaseScopeButtonHeight;
        const float padding = BoardStyle.Padding;
        var panel = _graphics.Panel((RectTransform)_root.parent, _rounded, BoardStyle.Background);
        panel.gameObject.name = "BoardX Column Debug";
        var rect = _columnDebugPanel = panel.rectTransform;
        ColumnDebugLabel(rect, "Column debug", 2, padding, 32, rowHeight);
        ColumnDebugButton(rect, "Reset", 36, padding, 10, rowHeight, () =>
        {
            Array.Clear(_debugFonts, 0, _debugFonts.Length);
            Array.Clear(_debugWidths, 0, _debugWidths.Length);
            SetBounds(_bounds);
        });
        ColumnDebugLabel(rect, "Text size", 16, padding + rowHeight, 14, rowHeight, centered: true);
        ColumnDebugLabel(rect, "Width", 32, padding + rowHeight, 14, rowHeight, centered: true);
        for (var i = 0; i < Columns.Length; i++)
        {
            var column = i;
            var y = padding + (i + 2) * rowHeight;
            ColumnDebugLabel(rect, Columns[i].Header, 2, y, 14, rowHeight);
            ColumnDebugButton(rect, "−", 16, y, 3.5f, rowHeight, () => AdjustColumnFont(column, -.2f));
            var font = ColumnDebugLabel(rect, "", 19.5f, y, 7, rowHeight, centered: true);
            ColumnDebugButton(rect, "+", 26.5f, y, 3.5f, rowHeight, () => AdjustColumnFont(column, .2f));
            ColumnDebugButton(rect, "−", 32, y, 3.5f, rowHeight, () => AdjustColumnWidth(column, -.5f));
            var width = ColumnDebugLabel(rect, "", 35.5f, y, 7, rowHeight, centered: true);
            ColumnDebugButton(rect, "+", 42.5f, y, 3.5f, rowHeight, () => AdjustColumnWidth(column, .5f));
            _debugReadouts[i] = (font, width);
        }
    }

    private void AdjustColumnFont(int column, float delta)
    {
        _debugFonts[column] = Mathf.Clamp(ColumnFont(column) + delta, 1f, 6f);
        SetBounds(_bounds);
    }

    private void AdjustColumnWidth(int column, float delta)
    {
        var current = _debugWidths[column] ?? (_appliedColumnWidths[column] > 0
            ? _appliedColumnWidths[column] : _columnWidths[column]);
        _debugWidths[column] = Mathf.Clamp(current + delta, 1f, Mathf.Max(1f, _root.rect.width - 2 * BoardStyle.Padding));
        SetBounds(_bounds);
    }

    private void LayoutColumnDebug()
    {
        if (_columnDebugPanel == null) return;
        var visible = ColumnDebugVisible && _root.gameObject.activeSelf;
        _columnDebugPanel.gameObject.SetActive(visible);
        if (!visible) return;

        var rect = _columnDebugPanel;
        rect.anchorMin = rect.anchorMax = _root.anchorMin;
        rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = _root.anchoredPosition + new Vector2(_root.rect.width / 2 + ColumnDebugGap, _root.rect.height / 2);
        rect.sizeDelta = new Vector2(ColumnDebugWidth, 2 * BoardStyle.Padding + (Columns.Length + 2) * BoardStyle.BaseScopeButtonHeight);
        for (var i = 0; i < Columns.Length; i++)
        {
            var (font, width) = _debugReadouts[i];
            font.text = ColumnFont(i).ToString("F1", CultureInfo.InvariantCulture);
            var applied = _appliedColumnWidths[i];
            width.text = applied > 0 ? applied.ToString("F1", CultureInfo.InvariantCulture) : "Off";
            width.color = _debugWidths[i].HasValue ? BoardStyle.Accent : BoardStyle.Text;
        }
    }

    private static TMP_Text ColumnDebugLabel(RectTransform parent, string value, float x, float y, float width,
        float height, bool centered = false)
    {
        var label = CreateText(parent, value);
        if (centered) label.alignment = TextAlignmentOptions.Center;
        Place(label.rectTransform, x, y, width, height);
        FitText(label, BoardStyle.LabelFont);
        return label;
    }

    private void ColumnDebugButton(RectTransform parent, string text, float x, float y, float width, float height, Action clicked)
    {
        var surface = _graphics.Panel(parent, _rounded, BoardStyle.Surface, input: true);
        Place(surface.rectTransform, x, y + BoardStyle.Gap, width, height - 2 * BoardStyle.Gap);
        var button = surface.gameObject.AddComponent<Button>();
        button.targetGraphic = surface;
        button.transition = Selectable.Transition.None;
        button.onClick.AddListener(() => clicked());
        ColumnDebugLabel(surface.rectTransform, text, 0, 0, width, height - 2 * BoardStyle.Gap, centered: true);
    }
}
