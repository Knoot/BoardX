using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

internal static class ScoreJson
{
    internal static JObject Read(string json)
    {
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 };
        var root = JObject.Load(reader);
        if (reader.Read()) throw new JsonException("Unexpected trailing JSON content.");
        return root;
    }

    internal static string Id(JToken? value)
    {
        if (value == null || (value.Type != JTokenType.String && value.Type != JTokenType.Integer)) throw new JsonException("Expected string or integer ID.");
        var id = value.Type == JTokenType.String ? value.Value<string>()! : value.ToString(Formatting.None, Array.Empty<JsonConverter>());
        if (string.IsNullOrEmpty(id)) throw new JsonException("Missing ID.");
        return id;
    }

    internal static void Validate(int rank, long score, double accuracy, double? pp)
    {
        if (double.IsNaN(accuracy) || double.IsInfinity(accuracy) || accuracy < 0 || accuracy > 1 || rank < 1 || score < 0)
            throw new JsonException("Invalid score metrics.");
        if (pp.HasValue && (double.IsNaN(pp.Value) || double.IsInfinity(pp.Value) || pp.Value < 0)) throw new JsonException("Invalid PP.");
    }
}
