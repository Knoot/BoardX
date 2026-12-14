using System;

namespace BoardX.Core;

internal sealed record AvatarSource(string Url, string? Revision)
{
    internal static AvatarSource? From(ScoreProfile? profile) =>
        profile?.AvatarUrl is { } url && url == url.Trim() && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == "https" && uri.UserInfo.Length == 0 ? new(url, profile.AvatarRevision) : null;

    internal static PlayerProfileSnapshot? Select(RatingProvider primary, PlayerProfileSnapshot? bl, PlayerProfileSnapshot? ss)
    {
        var first = primary == RatingProvider.ScoreSaber ? ss : bl;
        var second = primary == RatingProvider.ScoreSaber ? bl : ss;
        return Usable(first) ? first : Usable(second) ? second : null;
    }

    private static bool Usable(PlayerProfileSnapshot? profile) =>
        profile?.State is PlayerProfileState.Available or PlayerProfileState.Stale;
}
