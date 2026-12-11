using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace BoardX;

// Only the in-memory, trusted settings graph is copied. No serializer callbacks or plugin events run.
internal static class ReplaySettingsCopy
{
    private static readonly MethodInfo CloneObject = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    internal static object Copy(object value)
    {
        var seen = new Dictionary<object, object>(new Identity());
        return Clone(value)!;

        object? Clone(object? original)
        {
            if (original == null || original is Delegate) return null;
            var type = original.GetType();
            if (type.IsPrimitive || type.IsEnum || original is string or Type or decimal) return original;
            if (seen.TryGetValue(original, out var cached)) return cached;
            if (original is Array array)
            {
                if (array.Rank != 1 || array.GetLowerBound(0) != 0) throw new InvalidOperationException("Unsupported replay settings array");
                var copy = Array.CreateInstance(type.GetElementType()!, array.Length);
                seen.Add(original, copy);
                for (var i = 0; i < array.Length; i++) copy.SetValue(Clone(array.GetValue(i)), i);
                return copy;
            }
            if (original is IList list && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                var copy = (IList)Activator.CreateInstance(type)!;
                seen.Add(original, copy);
                foreach (var item in list) copy.Add(Clone(item));
                return copy;
            }
            if (original is IDictionary dictionary && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                var key = type.GetGenericArguments()[0];
                var comparerType = typeof(IEqualityComparer<>).MakeGenericType(key);
                var comparer = type.GetProperty("Comparer")!.GetValue(original);
                var defaultComparer = typeof(EqualityComparer<>).MakeGenericType(key).GetProperty("Default")!.GetValue(null);
                if (!ReferenceEquals(comparer, defaultComparer) && comparer is not StringComparer)
                    throw new InvalidOperationException("Unsupported replay settings dictionary comparer");
                var copy = (IDictionary)type.GetConstructor(new[] { comparerType })!.Invoke(new[] { comparer });
                seen.Add(original, copy);
                foreach (DictionaryEntry entry in dictionary) copy.Add(Clone(entry.Key)!, Clone(entry.Value));
                return copy;
            }

            if (original is IDisposable || IsUnityObject(type) || type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
                throw new InvalidOperationException("Unsupported replay settings member: " + type.Name);
            var result = CloneObject.Invoke(original, null)!;
            seen.Add(original, result);
            for (var current = type; current != null && current != typeof(object); current = current.BaseType)
                foreach (var field in current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    var old = field.GetValue(original);
                    var updated = Clone(old);
                    if (!ReferenceEquals(old, updated)) field.SetValue(result, updated);
                }
            return result;
        }
    }

    private static bool IsUnityObject(Type type)
    {
        for (var current = type; current != null; current = current.BaseType)
            if (current.FullName == "UnityEngine.Object") return true;
        return false;
    }

    private sealed class Identity : IEqualityComparer<object>
    {
        bool IEqualityComparer<object>.Equals(object? left, object? right) => ReferenceEquals(left, right);
        public int GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
    }
}

internal readonly record struct ReplayOptions(bool EnableUi, bool Environment, bool JumpDistance, bool IgnoreModifiers);
