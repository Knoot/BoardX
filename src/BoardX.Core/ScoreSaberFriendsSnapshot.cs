using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BoardX.Core;

internal sealed class ScoreSaberFriendsSnapshot
{
    private const int MaxFriends = 512;
    private readonly string _owner;
    private readonly string[] _members;
    private ScoreSaberFriendsSnapshot(string owner, string[] members) { _owner = owner; _members = members; }

    internal string? Filter => ScoreSaberFriends.BuildFilter(_owner, _members);
    internal string Csv => string.Join(",", _members);
    internal bool IsFor(string owner) => _owner == owner;

    internal bool Matches(ScoreSaberFriendsSnapshot other) =>
        IsFor(other._owner) && _members.SequenceEqual(other._members, StringComparer.Ordinal);

    internal static bool IsId(string? value) => value is { Length: > 0 and <= 20 }
        && value[0] != '0' && ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
        && value == id.ToString(CultureInfo.InvariantCulture);

    internal static ScoreSaberFriendsSnapshot? Read(string owner, Func<int> count, Func<int, string?> member)
    {
        if (!IsId(owner)) return null;
        var first = ReadOnce(owner, count, member);
        var second = first == null ? null : ReadOnce(owner, count, member);
        return first != null && second != null && first.Matches(second) ? second : null;
    }

    private static ScoreSaberFriendsSnapshot? ReadOnce(string owner, Func<int> count, Func<int, string?> member)
    {
        var length = count();
        if (length < 0 || length > MaxFriends) return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var snapshot = new string[length];
        for (var index = 0; index < length; index++)
        {
            var id = member(index);
            if (!IsId(id) || id == owner || !seen.Add(id!)) return null;
            snapshot[index] = id!;
        }
        return count() == length ? new ScoreSaberFriendsSnapshot(owner, snapshot) : null;
    }
}
