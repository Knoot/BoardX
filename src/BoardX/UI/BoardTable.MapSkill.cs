using System.Globalization;
using BoardX.Core;
using BeatSaberMarkupLanguage;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    private const float MapSkillWidth = 42f;
    private const float MapSkillHeight = 29f;
    private readonly MapSkillHover _mapSkillHover = new();
    private MapContext? _beatLeaderMap;
    private RatingMapMetadata? _beatLeaderMetadata;
    private MapModifierSnapshot _mapModifiers;
    private ImageView? _mapSkillPanel;
    private MapSkillMesh? _mapSkillMesh;
    private TMP_Text[]? _mapSkillLabels;

    internal void SetMapModifiers(MapModifierSnapshot modifiers)
    {
        if (_mapModifiers == modifiers) return;
        _mapModifiers = modifiers;
        RenderBeatLeaderRating();
    }

    internal void SetBeatLeaderRating(MapContext? map, RatingMapMetadata? metadata)
    {
        if (Equals(_beatLeaderMap, map) && ReferenceEquals(_beatLeaderMetadata, metadata)) return;
        _beatLeaderMap = map;
        _beatLeaderMetadata = metadata;
        RenderBeatLeaderRating();
    }

    private void RenderBeatLeaderRating()
    {
        const int bl = (int)RatingProvider.BeatLeader;
        var metadata = _beatLeaderMetadata;
        var rating = BeatLeaderEffectiveRatings.Calculate(metadata, _mapModifiers);
        var stars = rating?.Stars;
        var text = _beatLeaderMap == null ? "" : FormatMapRating(RatingProvider.BeatLeader, metadata, stars);
        if (_ratingLabels[bl].text != text)
        {
            _ratingLabels[bl].text = text;
            LayoutRatingRow();
        }

        var geometry = MapSkillNormalization.FromRatings(rating?.Tech, rating?.Acc, rating?.Pass);
        _mapSkillHover.Update(_beatLeaderMap, metadata?.Authenticated == true, geometry.HasValue);
        var hint = _ratingHints[bl];
        if (geometry.HasValue && hint != null && hint.enabled)
            BeatSaberUI.HoverHintController.HideHintInstant(hint);
        SetHint(hint, geometry.HasValue || _beatLeaderMap == null ? "" : RatingHint(RatingProvider.BeatLeader, metadata));

        if (_mapSkillHover.Visible) UpdateMapSkillPanel(rating!, geometry!.Value);
        else if (_mapSkillPanel != null)
        {
            _mapSkillPanel.gameObject.SetActive(false);
            if (!_mapSkillHover.HasFigure)
            {
                _mapSkillMesh!.Assign(null);
                foreach (var label in _mapSkillLabels!) label.text = "";
            }
        }
    }

    internal void SetMapSkillHovered(bool hovered)
    {
        _mapSkillHover.SetHovered(hovered);
        if (hovered) RenderBeatLeaderRating();
        else if (_mapSkillPanel != null) _mapSkillPanel.gameObject.SetActive(false);
    }

    private void UpdateMapSkillPanel(BeatLeaderSkillRatings rating, SkillTriangleGeometry geometry)
    {
        if (_mapSkillPanel == null)
        {
            _mapSkillPanel = _graphics.Panel(_root, null, new Color(.08f, .09f, .13f, .98f));
            _mapSkillPanel.name = "BoardX Map Skill Triangle";
            var panel = _mapSkillPanel.rectTransform;
            _mapSkillMesh = new GameObject("Map rating mesh", typeof(RectTransform)).AddComponent<MapSkillMesh>();
            _mapSkillMesh.rectTransform.SetParent(panel, false);
            Place(_mapSkillMesh.rectTransform, 0, 0, MapSkillWidth, MapSkillHeight);
            _mapSkillMesh.material = _mapSkillPanel.material;
            _mapSkillMesh.raycastTarget = false;
            _mapSkillLabels = new TMP_Text[3];
            for (var i = 0; i < _mapSkillLabels.Length; i++)
            {
                var label = _mapSkillLabels[i] = CreateText(panel, "");
                label.fontSize = 2.6f;
                label.alignment = TextAlignmentOptions.Center;
            }
            Place(_mapSkillLabels[0].rectTransform, 0, 1, 21, 4);
            Place(_mapSkillLabels[1].rectTransform, 21, 1, 21, 4);
            Place(_mapSkillLabels[2].rectTransform, 0, 24, MapSkillWidth, 4);
        }
        var card = _ratingLabels[(int)RatingProvider.BeatLeader].rectTransform;
        Place(_mapSkillPanel.rectTransform,
            Mathf.Clamp(card.anchoredPosition.x + (card.rect.width - MapSkillWidth) / 2, 0, Mathf.Max(0, _root.rect.width - MapSkillWidth)),
            -card.anchoredPosition.y + card.rect.height + 1, MapSkillWidth, MapSkillHeight);
        _mapSkillPanel.transform.SetAsLastSibling();
        _mapSkillMesh!.Assign(geometry);
        _mapSkillLabels![0].text = "Tech: " + FormatRating(rating.Tech!.Value) + "★";
        _mapSkillLabels[1].text = "Acc: " + FormatRating(rating.Acc!.Value) + "★";
        _mapSkillLabels[2].text = "Pass: " + FormatRating(rating.Pass!.Value) + "★";
        _mapSkillPanel.gameObject.SetActive(true);
    }

    private static string FormatRating(double value) => value.ToString("F2", CultureInfo.InvariantCulture);

    private static string FormatMapRating(RatingProvider provider, RatingMapMetadata? metadata, double? value) =>
        FormatMapRating(provider, metadata?.Ranking, value, metadata?.AccSaberCategory);

    private static string FormatMapRating(RatingProvider provider, MapRanking? ranking, double? value, string? category = null)
    {
        var star = ranking switch
        {
            MapRanking.Ranked => "\u2605",
            MapRanking.Unranked => "\u2606",
            _ => null
        };
        if (star == null || !value.HasValue) return "";
        var color = ColorUtility.ToHtmlStringRGB(BoardStyle.Points(provider));
        var icon = "<color=#" + color + ">" + star + "</color>";
        if (provider != RatingProvider.AccSaberReloaded || ranking != MapRanking.Ranked) category = null;
        return FormatRating(value.Value) + " " + icon + (category == null ? "" : " " + category);
    }

    private static string RatingHint(RatingProvider provider, RatingMapMetadata? metadata) =>
        provider + " · " + (provider == RatingProvider.AccSaberReloaded ? "Complexity" : "Stars")
        + (metadata == null ? "" : " · " + metadata.Status + "\nLast confirmed " + metadata.ConfirmedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
}

internal sealed class MapSkillPointer : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    internal BoardTable? Table;
    public void OnPointerEnter(PointerEventData eventData) => Table?.SetMapSkillHovered(true);
    public void OnPointerExit(PointerEventData eventData) => Table?.SetMapSkillHovered(false);
    private void OnDisable() => Table?.SetMapSkillHovered(false);
}

internal sealed class MapSkillMesh : MaskableGraphic
{
    private static readonly Color TechColor = new(1f, .20f, .22f);
    private static readonly Color AccColor = new(.23f, .42f, 1f);
    private static readonly Color PassColor = new(.15f, .90f, .39f);
    private readonly CurvedCanvasSettingsHelper _curve = new();
    private SkillTriangleGeometry? _geometry;

    internal void Assign(SkillTriangleGeometry? geometry)
    {
        if (_geometry == geometry) return;
        _geometry = geometry;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (_geometry is not { } geometry) return;
        var radius = canvas != null ? _curve.GetCurvedCanvasSettings(canvas)?.radius ?? 0 : 0;
        var center = rectTransform.rect.center + new Vector2(0, 2.5f);
        const float size = 11;
        Vector2 At(TrianglePoint point) => center + new Vector2((float)point.X, (float)point.Y) * size;

        var outline = SkillTriangleGeometry.Outline;
        Dashed(At(outline.Tech), At(outline.Acc));
        Dashed(At(outline.Acc), At(outline.Pass));
        Dashed(At(outline.Pass), At(outline.Tech));

        var a = At(geometry.Tech);
        var b = At(geometry.Acc);
        var c = At(geometry.Pass);
        var ab = (a + b) / 2;
        var bc = (b + c) / 2;
        var ca = (c + a) / 2;
        var abColor = Color.Lerp(TechColor, AccColor, .5f);
        var bcColor = Color.Lerp(AccColor, PassColor, .5f);
        var caColor = Color.Lerp(PassColor, TechColor, .5f);
        Triangle(a, ab, ca, TechColor, abColor, caColor);
        Triangle(ab, b, bc, abColor, AccColor, bcColor);
        Triangle(ca, bc, c, caColor, bcColor, PassColor);
        Triangle(ab, bc, ca, abColor, bcColor, caColor);
        var border = new Color(1, 1, 1, .7f);
        Line(a, b, .18f, border);
        Line(b, c, .18f, border);
        Line(c, a, .18f, border);

        void Dashed(Vector2 from, Vector2 to)
        {
            const int dashes = 8;
            for (var i = 0; i < dashes; i++)
                Line(Vector2.Lerp(from, to, i / (float)dashes),
                    Vector2.Lerp(from, to, (i + .56f) / dashes), .18f, Color.white);
        }

        void Line(Vector2 from, Vector2 to, float thickness, Color color)
        {
            var delta = to - from;
            var normal = new Vector2(-delta.y, delta.x).normalized * (thickness / 2);
            var steps = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(delta.x) / 10));
            for (var i = 0; i < steps; i++)
            {
                var start = Vector2.Lerp(from, to, i / (float)steps);
                var end = Vector2.Lerp(from, to, (i + 1f) / steps);
                Triangle(start - normal, start + normal, end + normal, color, color, color);
                Triangle(start - normal, end + normal, end - normal, color, color, color);
            }
        }

        void Triangle(Vector2 p, Vector2 q, Vector2 r, Color pColor, Color qColor, Color rColor)
        {
            var index = mesh.currentVertCount;
            Vertex(p, pColor);
            Vertex(q, qColor);
            Vertex(r, rColor);
            mesh.AddTriangle(index, index + 1, index + 2);
        }

        void Vertex(Vector2 position, Color color) =>
            mesh.AddVert(position, color, new Vector4(.5f, .5f, 0, 0), Vector4.zero,
                new Vector4(radius, 0, 0, 0), Vector4.zero, Vector3.zero, Vector4.zero);
    }
}
