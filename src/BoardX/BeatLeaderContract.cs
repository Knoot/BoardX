using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace BoardX;

internal static class BeatLeaderContract
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    internal static (string Variant, MethodInfo Page, MethodInfo Seek) ResolveNavigationRequest(
        Func<string, Type?> find, Type beatmapKey)
    {
        var failures = new List<string>(2);
        foreach (var variant in new[] { "APIV2", "API" })
        {
            try
            {
                var request = RequireType(find, "BeatLeader." + variant + ".ScoresRequest");
                var page = Method(request, "SendPage", true, typeof(void), typeof(string), typeof(string), typeof(string),
                    typeof(string), typeof(string), typeof(string), typeof(int));
                if (!page.GetParameters().Select(p => p.Name).SequenceEqual(
                    new[] { "userId", "mapHash", "mapDiff", "mapMode", "context", "scope", "page" }))
                    throw Incompatible(request, "SendPage", "parameter names/order");
                var seek = Method(request, "SendSeek", true, typeof(void), beatmapKey,
                    typeof(string), typeof(string), typeof(string));
                return (variant, page, seek);
            }
            catch (Exception error) when (error is MissingMemberException or TypeLoadException or AmbiguousMatchException)
            {
                failures.Add(variant + ": " + error.Message);
            }
        }

        throw new MissingMemberException(string.Join("; ", failures));
    }

    internal static Type RequireType(Func<string, Type?> find, string name) =>
        find(name) ?? throw new MissingMemberException("Missing type " + name);

    internal static MethodInfo Method(Type type, string name, bool isStatic, Type result, params Type[] parameters)
    {
        var method = type.GetMethod(name, Any, null, parameters, null);
        if (method == null || method.IsStatic != isStatic || method.ReturnType != result || method.ContainsGenericParameters
            || !method.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters))
            throw Incompatible(type, name, "method signature");
        return method;
    }

    internal static FieldInfo Field(Type type, string name, bool isStatic, Type? value = null)
    {
        var field = type.GetField(name, Any);
        if (field == null || field.IsStatic != isStatic || value != null && field.FieldType != value)
            throw Incompatible(type, name, "field signature");
        return field;
    }

    internal static PropertyInfo Property(Type type, string name, bool isStatic, Type value)
    {
        var property = type.GetProperty(name, Any);
        if (property?.GetGetMethod(true) is not { } getter || getter.IsStatic != isStatic
            || property.PropertyType != value || property.GetIndexParameters().Length != 0)
            throw Incompatible(type, name, "property signature");
        return property;
    }

    internal static MissingMemberException Incompatible(Type type, string name, string contract) =>
        new("Missing or incompatible " + contract + " for " + type.FullName + "." + name);
}
