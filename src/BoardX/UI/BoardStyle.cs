using System;
using System.Collections.Generic;
using System.IO;
using BeatSaberMarkupLanguage;
using BoardX.Core;
using HMUI;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal static class BoardStyle
{
    internal static readonly Color32 Background = new(22, 27, 34, 255);
    internal static readonly Color32 Surface = new(34, 41, 51, 255);
    internal static readonly Color32 Alternate = new(27, 33, 41, 255);
    internal static readonly Color32 Text = new(238, 242, 246, 255);
    internal static readonly Color32 Secondary = new(141, 153, 168, 255);
    internal static readonly Color32 Accent = new(69, 188, 203, 255);
    internal static readonly Color32 You = new(35, 71, 80, 255);
    internal static readonly Color32 BeatLeaderPoints = new(180, 120, 245, 255);
    internal static readonly Color32 ScoreSaberPoints = new(245, 197, 24, 255);
    internal static readonly Color32 AccSaberPoints = new(34, 197, 94, 255);
    internal static readonly Color32 FullCombo = new(60, 179, 113, 255);
    internal static readonly Color32 Mistakes = new(255, 100, 100, 255);
    internal const uint ClanFallback = 0x505B69;

    internal static Color32 Points(RatingProvider provider) => provider switch
    {
        RatingProvider.BeatLeader => BeatLeaderPoints,
        RatingProvider.ScoreSaber => ScoreSaberPoints,
        _ => AccSaberPoints
    };

    internal const float Padding = 1f;
    internal const float Gap = .35f;
    internal const float HeaderHeight = 4.5f;
    internal const float ScopeButtonHeight = 4.5f;
    internal const float InformationHeight = 3 * ScopeButtonHeight + 2 * Gap;
    internal const float ColumnHeaderHeight = 3.6f;
    internal const float YouHeight = 5.2f;
    internal const float NavigationHeight = 4.5f;
    internal const float FooterHeight = 3.6f;
    internal const float ControlWidth = 5.5f;
    internal const float ScopeWidth = 15f;
    internal const float StockStatsHeight = 8f;
    internal const float DefaultWidth = 86f;
    internal const int RowCount = 10;
    internal const float RowHeight = 5f;
    internal const float TableHeaderTop = Padding + HeaderHeight + InformationHeight + 2 * Gap;
    internal const float ContentHeight = TableHeaderTop + ColumnHeaderHeight + RowCount * RowHeight
        + YouHeight + NavigationHeight + FooterHeight + 3 * Gap + Padding;
    internal const float BodyFont = 3.4f;
    internal const float LabelFont = 2.4f;

    internal sealed class Graphics
    {
        private readonly Material _material = Utilities.ImageResources.NoGlowMat;
        private readonly Sprite _whitePixel = Utilities.ImageResources.WhitePixel;

        internal Graphics()
        {
            if (_material == null || _whitePixel == null)
                throw new InvalidOperationException("BSML UI material or white sprite is unavailable.");
        }

        internal ImageView Panel(RectTransform parent, Sprite? rounded, Color color, bool input = false)
        {
            var sliced = rounded != null && rounded.border.sqrMagnitude > 0;
            var image = new GameObject("BoardX panel", typeof(RectTransform), typeof(CanvasRenderer), typeof(ImageView))
                { layer = 5 }.GetComponent<ImageView>();
            image.rectTransform.SetParent(parent, false);
            image.material = _material;
            image.sprite = rounded ?? _whitePixel;
            image.type = sliced ? Image.Type.Sliced : Image.Type.Simple;
            image.gradient = false;
            image.color0 = Color.white;
            image.color1 = Color.white;
            image.color = color;
            image.raycastTarget = input;
            return image;
        }
    }
}

internal sealed class BoardIcons : IDisposable
{
    private readonly Dictionary<string, Sprite> _sprites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Texture2D> _textures = new(StringComparer.Ordinal);

    internal Sprite Get(string name)
    {
        if (_sprites.TryGetValue(name, out var saved)) return saved;
        var texture = Texture(name);
        var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), Vector2.one * .5f);
        _sprites.Add(name, sprite);
        return sprite;
    }

    internal Sprite ReplayMask()
    {
        const string name = "replay-mask";
        if (_sprites.TryGetValue(name, out var saved)) return saved;
        var texture = Texture(name);
        var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), Vector2.one * .5f,
            3200, 0, SpriteMeshType.FullRect, Vector4.one * 64);
        _sprites.Add(name, sprite);
        return sprite;
    }

    internal Sprite Tile(string sheet, int index, Rect topLeft)
    {
        var key = sheet + ":" + index;
        if (_sprites.TryGetValue(key, out var saved)) return saved;
        var texture = Texture(sheet);
        var rect = new Rect(topLeft.x, texture.height - topLeft.yMax, topLeft.width, topLeft.height);
        var sprite = Sprite.Create(texture, rect, Vector2.one * .5f, 100, 0, SpriteMeshType.FullRect);
        _sprites.Add(key, sprite);
        return sprite;
    }

    private Texture2D Texture(string name)
    {
        if (_textures.TryGetValue(name, out var cached)) return cached;
        using var resource = typeof(BoardIcons).Assembly.GetManifestResourceStream("BoardX.UI.Icons." + name + ".png")
            ?? throw new InvalidOperationException("Missing BoardX icon " + name);
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        if (!ImageConversion.LoadImage(texture, bytes.ToArray(), true))
        {
            UnityEngine.Object.Destroy(texture);
            throw new InvalidOperationException("Invalid BoardX icon " + name);
        }
        _textures.Add(name, texture);
        return texture;
    }

    public void Dispose()
    {
        foreach (var sprite in _sprites.Values) UnityEngine.Object.Destroy(sprite);
        foreach (var texture in _textures.Values) UnityEngine.Object.Destroy(texture);
        _sprites.Clear();
        _textures.Clear();
    }
}
