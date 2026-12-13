using System;
using BoardX.Core;
using HMUI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed class ScoreAnalyticsPlot : MaskableGraphic, IPointerEnterHandler, IPointerExitHandler
{
    private ScoreAnalytics? _data;
    private PointerEventData? _pointer;
    private float _last = float.NaN;
    private bool _vrPointer;
    private readonly CurvedCanvasSettingsHelper _curve = new();
    internal double Minimum { get; private set; } = 0;
    internal double Maximum { get; private set; } = 1;
    internal bool HasData { get; private set; }
    internal Action<double?, double?>? Readout;
    internal RectTransform? Cursor;

    internal void Assign(ScoreAnalytics? data)
    {
        if (ReferenceEquals(_data, data)) return;
        _data = data;
        var low = 1d;
        var high = 0d;
        if (data != null)
            foreach (var point in data.Graph)
                if (point is { } value)
                {
                    low = Math.Min(low, value);
                    high = Math.Max(high, value);
                }
        HasData = high >= low;
        Minimum = HasData ? Math.Max(0, low - .01) : 0;
        Maximum = HasData ? Math.Min(1, high + .01) : 1;
        _last = float.NaN;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        var points = _data?.Graph;
        if (points == null || points.Length == 0) return;
        var rect = rectTransform.rect;
        if (rect.width <= 0 || rect.height <= 0) return;
        var radius = Curvature;
        Vector2 At(int i, double value) => new(rect.xMin + rect.width * i / Math.Max(1, points.Length - 1),
            rect.yMin + rect.height * (float)((value - Minimum) / (Maximum - Minimum)));
        for (var i = 0; i < points.Length; i++)
        {
            if (points[i] is not { } sample) continue;
            var to = At(i, sample);
            if (i > 0 && points[i - 1] is { } previous)
            {
                var from = At(i - 1, previous);
                var delta = to - from;
                Segment(from, to, new Vector2(-delta.y, delta.x).normalized * .15f);
            }
            else if (i + 1 == points.Length || points[i + 1] == null)
                Segment(to - new Vector2(.2f, 0), to + new Vector2(.2f, 0), new Vector2(0, .2f));
        }

        void Segment(Vector2 from, Vector2 to, Vector2 normal)
        {
            // Match ImageView's subdivision budget for wide quads on a curved canvas.
            var steps = radius > .0001f ? Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(to.x - from.x) / 10)) : 1;
            for (var i = 0; i < steps; i++)
                Quad(Vector2.Lerp(from, to, i / (float)steps), Vector2.Lerp(from, to, (i + 1) / (float)steps), normal);
        }

        void Quad(Vector2 from, Vector2 to, Vector2 normal)
        {
            var index = mesh.currentVertCount;
            Vertex(from - normal);
            Vertex(from + normal);
            Vertex(to + normal);
            Vertex(to - normal);
            mesh.AddTriangle(index, index + 1, index + 2);
            mesh.AddTriangle(index, index + 2, index + 3);
        }

        void Vertex(Vector2 point)
        {
            point.x = Mathf.Clamp(point.x, rect.xMin, rect.xMax);
            point.y = Mathf.Clamp(point.y, rect.yMin, rect.yMax);
            var uv0 = new Vector4(.5f, .5f, 0, 0);
            var uv1 = new Vector4((point.x - rect.xMin) / rect.width, (point.y - rect.yMin) / rect.height, 0, 0);
            // The curved UI shader reads TEXCOORD2.x, as supplied by HMUI.ImageView.
            mesh.AddVert(point, color, uv0, uv1, new Vector4(radius, 0, 0, 0), Vector4.zero, Vector3.zero, Vector4.zero);
        }
    }

    private float Curvature => canvas != null ? _curve.GetCurvedCanvasSettings(canvas)?.radius ?? 0 : 0;

    public void OnPointerEnter(PointerEventData eventData)
    {
        _pointer = eventData;
        _vrPointer = eventData.pointerCurrentRaycast.module?.GetType().FullName == "VRUIControls.VRGraphicRaycaster";
    }
    public void OnPointerExit(PointerEventData eventData) => ClearPointer();

    protected override void OnDisable()
    {
        ClearPointer();
        base.OnDisable();
    }

    private void ClearPointer()
    {
        if (_pointer == null) return;
        _pointer = null;
        _last = float.NaN;
        if (Cursor != null) Cursor.gameObject.SetActive(false);
        Readout?.Invoke(null, null);
    }

    private void Update()
    {
        if (_pointer == null || _data == null || rectTransform.rect.width <= 0) return;
        var hit = _pointer.pointerCurrentRaycast;
        if (hit.gameObject == null) return;
        var world = hit.worldPosition;
        var radius = _vrPointer ? Curvature : 0;
        if (Mathf.Abs(radius) >= .1f && canvas != null)
        {
            var root = canvas.rootCanvas.transform;
            var curved = root.InverseTransformPoint(world);
            curved.x = radius * Mathf.Atan2(curved.x / radius, 1 + curved.z / radius);
            world = root.TransformPoint(curved);
        }
        var local = rectTransform.InverseTransformPoint(world);
        var u = Mathf.Clamp01((local.x - rectTransform.rect.xMin) / rectTransform.rect.width);
        if (_last == u) return;
        _last = u;
        var sample = _data.At(u);
        if (Cursor != null)
        {
            Cursor.gameObject.SetActive(sample.Accuracy.HasValue);
            Cursor.anchoredPosition = new Vector2(rectTransform.rect.width * (_data.Graph.Length == 1 ? 0 : u), 0);
        }
        Readout?.Invoke(sample.Time, sample.Accuracy);
    }
}

internal sealed class ScoreDetailsOutsideClick : MonoBehaviour, IPointerClickHandler
{
    internal RectTransform? Table;
    internal Action? Close;

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Left || Table == null) return;
        var hit = eventData.pointerCurrentRaycast;
        if (hit.gameObject == gameObject && Table.rect.Contains(Table.InverseTransformPoint(hit.worldPosition))) Close?.Invoke();
    }
}
