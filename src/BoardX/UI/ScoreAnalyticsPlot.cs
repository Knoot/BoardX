using System;
using BoardX.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed class ScoreAnalyticsPlot : MaskableGraphic, IPointerEnterHandler, IPointerExitHandler
{
    private ScoreAnalytics? _data;
    private PointerEventData? _pointer;
    private float _last = float.NaN;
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
            var index = mesh.currentVertCount;
            mesh.AddVert(from - normal, color, Vector2.zero);
            mesh.AddVert(from + normal, color, Vector2.zero);
            mesh.AddVert(to + normal, color, Vector2.zero);
            mesh.AddVert(to - normal, color, Vector2.zero);
            mesh.AddTriangle(index, index + 1, index + 2);
            mesh.AddTriangle(index, index + 2, index + 3);
        }
    }

    public void OnPointerEnter(PointerEventData eventData) => _pointer = eventData;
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
        var local = rectTransform.InverseTransformPoint(hit.worldPosition);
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
