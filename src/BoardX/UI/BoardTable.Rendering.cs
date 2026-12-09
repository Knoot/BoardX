using System;
using System.Collections.Generic;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    private static readonly (string Kind, string Value)[] TypographySamples =
    {
        ("short Latin", "ShortName"),
        ("long Latin", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"),
        ("Cyrillic", "\u0416\u043C\u044B\u0445 \u041F\u043E\u0436\u0438\u043B\u043E\u0439"),
        ("CJK", "\u4E2D\u6587\u65E5\u672C\u8A9E"),
        ("emoji", "\U0001F9BE\U0001F680\U0001F600"),
        ("mixed", "\U0001F9BE\u0416\u043C\u044B\u0445 \u041F\u043E\u0436\u0438\u043B\u043E\u0439\U0001F9BE | NoPause")
    };

    internal void LogRenderingSnapshot(Action<string> log)
    {
        var fitter = _root.GetComponent<ContentSizeFitter>();
        var clip = _root.GetComponent<RectMask2D>();
        log($"BoardX rendering root={PathOf(_root)} layer={_root.gameObject.layer} bounds={_root.rect} " +
            $"scale={_root.localScale} fitter={fitter?.enabled} clipping={clip?.isActiveAndEnabled}");
        Describe("background", _backgroundSurface, log);
        Describe("rounded", _ratingSurfaces[0], log);
        Describe("flat row", _rowSurfaces[0], log);
        Describe("button", _settingsButton.targetGraphic, log);
        Describe("button icon", _settingsButton.transform.GetChild(0).GetComponent<Graphic>(), log);
        Describe("rating icon", _stars[0], log);
        var space = (RectTransform)_root.parent;
        DescribeRect("root", _root, space, log);
        DescribeRect("header", _headerSurface.rectTransform, space, log);
        DescribeRect("rating cards", _ratingSurfaces[0].rectTransform, space, log);
        DescribeRect("table header", _columnsSurface.rectTransform, space, log);
        DescribeRect("first row", _rowSurfaces[0].rectTransform, space, log);
        DescribeRect("last row", _rowSurfaces[BoardStyle.RowCount - 1].rectTransform, space, log);
        DescribeRect("You row", _ownSurface.rectTransform, space, log);
        DescribeRect("footer", _footerSurface.rectTransform, space, log);
        var playerCell = _cells[0, PlayerColumn];
        var allColumnsWidth = 2 * BoardStyle.Padding;
        var allColumnsMinimum = 2 * BoardStyle.Padding;
        for (var column = 0; column < Columns.Length; ++column)
        {
            allColumnsWidth += _columnWidths[column];
            allColumnsMinimum += _minimumWidths[column];
        }
        log($"BoardX rendering typography body={playerCell.fontSize:F2}/{BoardStyle.BodyFont:F2} " +
            $"limitedByCompactRow={playerCell.fontSize < BoardStyle.BodyFont} " +
            $"rowHeight={playerCell.rectTransform.rect.height:F2} playerWidth={playerCell.rectTransform.rect.width:F2} " +
            $"baseLineHeight={_bodyLineHeight:F2} fallbackLineHeight={_playerLineHeight:F2} " +
            $"allColumnsPreferredWidth={allColumnsWidth:F2} allColumnsMinimum={allColumnsMinimum:F2} width={_root.rect.width:F2}");
        for (var column = 0; column < _headers.Length; ++column)
        {
            DescribeText($"column {column} header", _headers[column], log);
            DescribeText($"column {column} first result", _cells[0, column], log);
            DescribeText($"column {column} You", _ownCells[column], log);
        }
        DescribeText("You status", _ownStatus, log);
        foreach (var button in _scopeButtons)
        {
            DescribeRect(button.name, (RectTransform)button.transform, space, log);
            DescribeText(button.name, button.GetComponentInChildren<TMP_Text>(), log);
        }
        foreach (var button in _navigationButtons)
            DescribeRect(button.name, (RectTransform)button.transform, space, log);
        DescribeText("page number", _pageNumber, log);

        var populated = 0;
        var truncated = 0;
        var verticallyOverflowing = 0;
        foreach (var cell in _cells)
        {
            if (!cell.isActiveAndEnabled || string.IsNullOrEmpty(cell.text)) continue;
            ++populated;
            if (cell.isTextTruncated) ++truncated;
            if (cell.preferredHeight > LayoutHeight(cell) + .01f) ++verticallyOverflowing;
        }
        log($"BoardX rendering result cells populated={populated} truncated={truncated} preferredHeightOverflow={verticallyOverflowing}");
        LogUnicodeProbes(playerCell, log);
    }

    private void LogUnicodeProbes(TMP_Text playerCell, Action<string> log)
    {
        var rect = playerCell.rectTransform.rect;
        var probe = CreateText(_root, "");
        try
        {
            LayoutCell(probe, PlayerColumn, 0, 0, rect.width + 2 * BoardStyle.Gap, rect.height, playerCell.fontSize, _playerLineHeight);
            foreach (var (kind, value) in TypographySamples)
            {
                probe.text = value;
                probe.ForceMeshUpdate();
                DescribeText("probe " + kind, probe, log);
            }

            // Replay the previous font and cell metrics against the same fixed mixed sample.
            Place(probe.rectTransform, 0, 0, 24.6f, 3.3f);
            probe.margin = Vector4.zero;
            probe.fontSize = 2.3f;
            probe.ForceMeshUpdate();
            DescribeText("probe mixed 0.12.7 geometry", probe, log);
        }
        finally
        {
            probe.gameObject.SetActive(false);
            Destroy(probe.gameObject);
        }
    }

    private static float LayoutHeight(TMP_Text text) =>
        text.rectTransform.rect.height - text.margin.y - text.margin.w;

    internal static Rect? RelativeRect(RectTransform? rect, RectTransform space)
    {
        if (rect == null) return null;
        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        var bounds = rect.rect;
        for (var i = 0; i < 4; ++i)
        {
            var corner = new Vector2((i & 1) == 0 ? bounds.xMin : bounds.xMax,
                (i & 2) == 0 ? bounds.yMin : bounds.yMax);
            var local = (Vector2)space.InverseTransformPoint(rect.TransformPoint(corner));
            min = Vector2.Min(min, local);
            max = Vector2.Max(max, local);
        }
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    internal static void DescribeRect(string role, RectTransform? rect, RectTransform space, Action<string> log)
    {
        if (rect == null)
        {
            log($"BoardX rendering geometry {role}: missing");
            return;
        }
        log($"BoardX rendering geometry {role} path={PathOf(rect)} bounds={RelativeRect(rect, space)} " +
            $"rect={rect.rect} scale={rect.localScale}/{rect.lossyScale} active={rect.gameObject.activeInHierarchy}");
    }

    internal static void DescribeText(string role, TMP_Text? text, Action<string> log)
    {
        if (text == null || !text.isActiveAndEnabled) return;
        var rect = text.rectTransform;
        var size = rect.rect.size;
        var worldWidth = rect.TransformVector(Vector3.right * size.x).magnitude;
        var worldHeight = rect.TransformVector(Vector3.up * size.y).magnitude;
        var textInfo = text.textInfo;
        var renderedSize = textInfo.characterCount > 0 ? textInfo.characterInfo[0].pointSize : 0;
        var fonts = new HashSet<string>(StringComparer.Ordinal);
        var visibleGlyphs = 0;
        var nonEllipsisGlyphs = 0;
        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        for (var i = 0; i < textInfo.characterCount; ++i)
        {
            var glyph = textInfo.characterInfo[i];
            if (glyph.fontAsset != null) fonts.Add(glyph.fontAsset.name);
            if (!glyph.isVisible) continue;
            ++visibleGlyphs;
            if (glyph.character != '\u2026') ++nonEllipsisGlyphs;
            min = Vector2.Min(min, glyph.bottomLeft);
            max = Vector2.Max(max, glyph.topRight);
        }
        var ink = visibleGlyphs > 0 ? max - min : Vector2.zero;
        var line = textInfo.lineCount > 0 ? textInfo.lineInfo[0] : default;
        log($"BoardX rendering TMP {role} size={text.fontSize:F2} glyphPointSize={renderedSize:F2} auto={text.enableAutoSizing} " +
            $"asset={text.font.name} fonts={string.Join(",", fonts)} style={text.fontStyle} weight={text.fontWeight} " +
            $"material={text.fontSharedMaterial?.name} line={line.ascender:F2}/{line.descender:F2}/{line.lineHeight:F2} " +
            $"preferred={text.preferredWidth:F2}x{text.preferredHeight:F2} rect={rect.rect} margins={text.margin} " +
            $"scale={rect.localScale}/{rect.lossyScale} worldSize={worldWidth:F3}x{worldHeight:F3} " +
            $"worldInk={rect.TransformVector(Vector3.right * ink.x).magnitude:F3}x{rect.TransformVector(Vector3.up * ink.y).magnitude:F3} " +
            $"verticalOverflow={text.preferredHeight > LayoutHeight(text) + .01f} " +
            $"horizontalOverflow={text.preferredWidth > size.x - text.margin.x - text.margin.z + .01f} " +
            $"glyphs={visibleGlyphs} nonEllipsisGlyphs={nonEllipsisGlyphs} overflowMode={text.overflowMode} " +
            $"truncated={text.isTextTruncated} populated={!string.IsNullOrEmpty(text.text)}");
    }

    private static void Describe(string role, Graphic? graphic, Action<string> log)
    {
        if (graphic == null) return;
        var rect = graphic.rectTransform;
        var canvas = graphic.canvas ?? graphic.GetComponentInParent<Canvas>();
        var image = graphic as Image;
        var sprite = image?.sprite;
        var rendered = graphic.materialForRendering;
        var mask = graphic.GetComponentInParent<RectMask2D>();
        var renderer = graphic.canvasRenderer;
        var gradient = graphic is ImageView view ? $"{view.gradient}/{view.color0}/{view.color1}" : "n/a";
        log($"BoardX rendering {role} path={PathOf(rect)} layer={graphic.gameObject.layer} " +
            $"canvas={(canvas != null ? PathOf(canvas.transform) : "none")} channels={canvas?.additionalShaderChannels} " +
            $"rect={rect.rect} local={rect.anchoredPosition3D} worldCenter={rect.TransformPoint(rect.rect.center)} scale={rect.localScale} " +
            $"anchors={rect.anchorMin}/{rect.anchorMax} pivot={rect.pivot} " +
            $"material={graphic.material?.name} renderedMaterial={rendered?.name} shader={rendered?.shader?.name} " +
            $"sprite={sprite?.name} border={sprite?.border} texture={graphic.mainTexture?.name} " +
            $"gradient={gradient} tint={graphic.color} raycast={graphic.raycastTarget} clipping={mask?.isActiveAndEnabled} " +
            $"enabled={graphic.isActiveAndEnabled} culled={renderer.cull} inheritedAlpha={renderer.GetInheritedAlpha()}");
    }

    private static string PathOf(Transform transform)
    {
        var names = new Stack<string>();
        for (var node = transform; node != null; node = node.parent) names.Push(node.name);
        return string.Join("/", names);
    }
}
