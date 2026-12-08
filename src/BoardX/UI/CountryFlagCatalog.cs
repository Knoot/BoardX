using System;
using System.Collections.Generic;

namespace BoardX.UI;

internal sealed class CountryFlagCatalog
{
    internal const string Prefix = "BoardX.UI.Icons.Flags.";
    private readonly Dictionary<string, string> _resources = new(StringComparer.Ordinal);

    internal CountryFlagCatalog(IEnumerable<string> resources)
    {
        foreach (var name in resources)
        {
            if (name.Length != Prefix.Length + 6 || !name.StartsWith(Prefix, StringComparison.Ordinal)
                || !name.EndsWith(".png", StringComparison.Ordinal)) continue;
            var code = Normalize(name.Substring(Prefix.Length, 2));
            if (code != null) _resources.Add(code, name);
        }
    }

    internal static string? Normalize(string? value)
    {
        if (value?.Length != 2) return null;
        foreach (var c in value)
            if (c is not (>= 'a' and <= 'z') and not (>= 'A' and <= 'Z')) return null;
        return value.ToUpperInvariant();
    }

    internal string? Resource(string code) => _resources.TryGetValue(code, out var resource) ? resource : null;

    internal static (float Width, float Height) Fit(int width, int height, float maxWidth, float maxHeight)
    {
        if (width <= 0 || height <= 0 || maxWidth <= 0 || maxHeight <= 0) return default;
        var factor = Math.Min(maxWidth / width, maxHeight / height);
        return (width * factor, height * factor);
    }
}
