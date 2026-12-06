using System;
using System.Collections.Generic;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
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
        DescribeRect("first row", _rowSurfaces[0].rectTransform, space, log);
        DescribeRect("last row", _rowSurfaces[9].rectTransform, space, log);
        DescribeRect("You row", _ownSurface.rectTransform, space, log);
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
            if (cell.preferredHeight > cell.rectTransform.rect.height + .01f) ++verticallyOverflowing;
        }
        log($"BoardX rendering result cells populated={populated} truncated={truncated} preferredHeightOverflow={verticallyOverflowing}");
    }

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

    private static void DescribeText(string role, TMP_Text? text, Action<string> log)
    {
        if (text == null || !text.isActiveAndEnabled) return;
        var rect = text.rectTransform;
        var size = rect.rect.size;
        var worldWidth = rect.TransformVector(Vector3.right * size.x).magnitude;
        var worldHeight = rect.TransformVector(Vector3.up * size.y).magnitude;
        var textInfo = text.textInfo;
        var renderedSize = textInfo.characterCount > 0 ? textInfo.characterInfo[0].pointSize : 0;
        log($"BoardX rendering TMP {role} size={text.fontSize:F2} glyphPointSize={renderedSize:F2} auto={text.enableAutoSizing} " +
            $"asset={text.font?.name} style={text.fontStyle} material={text.fontSharedMaterial?.name} " +
            $"preferred={text.preferredWidth:F2}x{text.preferredHeight:F2} rect={rect.rect} " +
            $"scale={rect.localScale}/{rect.lossyScale} worldSize={worldWidth:F3}x{worldHeight:F3} " +
            $"glyphBounds={text.textBounds.size} verticalOverflow={text.preferredHeight > size.y + .01f} " +
            $"overflowMode={text.overflowMode} truncated={text.isTextTruncated} populated={!string.IsNullOrEmpty(text.text)}");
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
