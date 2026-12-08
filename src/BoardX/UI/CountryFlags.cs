using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BoardX.UI;

// Owned by BoardTable and used only from Unity UI callbacks.
internal sealed class CountryFlags : IDisposable
{
    private static readonly System.Reflection.Assembly Assembly = typeof(CountryFlags).Assembly;
    private readonly CountryFlagCatalog _catalog = new(Assembly.GetManifestResourceNames());
    private readonly Dictionary<string, Flag?> _flags = new(StringComparer.Ordinal);

    internal sealed class Flag(Sprite sprite, string name, int width, int height)
    {
        internal readonly Sprite Sprite = sprite;
        internal readonly string Name = name;
        internal readonly int Width = width;
        internal readonly int Height = height;
    }

    internal Flag? Get(string code)
    {
        if (_flags.TryGetValue(code, out var cached)) return cached;
        if (_catalog.Resource(code) is not { } resource) return null;
        _flags.Add(code, null);
        using var stream = Assembly.GetManifestResourceStream(resource);
        if (stream == null) return null;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        Sprite? sprite = null;
        try
        {
            if (!ImageConversion.LoadImage(texture, bytes.ToArray(), true)) return null;
            sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                new Vector2(.5f, .5f), 100, 0, SpriteMeshType.FullRect);
            if (sprite == null) return null;
            return _flags[code] = new Flag(sprite, CountryName(code), texture.width, texture.height);
        }
        catch (UnityException)
        {
            return null;
        }
        finally
        {
            if (_flags[code] == null)
            {
                if (sprite != null) Object.Destroy(sprite);
                Object.Destroy(texture);
            }
        }
    }

    private static string CountryName(string code)
    {
        if (code == "EH") return "Western Sahara";
        if (code == "XK") return "Kosovo";
        try { return new RegionInfo(code).EnglishName; }
        catch (ArgumentException) { return code; }
    }

    public void Dispose()
    {
        foreach (var flag in _flags.Values)
        {
            if (flag == null) continue;
            var texture = flag.Sprite.texture;
            Object.Destroy(flag.Sprite);
            Object.Destroy(texture);
        }
        _flags.Clear();
    }
}
