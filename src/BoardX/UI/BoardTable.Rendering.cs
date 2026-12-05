using System;
using System.Collections.Generic;
using HMUI;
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
        Describe("text", _headers[0], log);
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
