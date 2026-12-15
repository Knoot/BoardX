using System;
using System.Collections.Generic;
using System.Globalization;
using BoardX.Core;
using Steamworks;

namespace BoardX;

// Called from scope resolution on the menu thread after LocalPlayerSource confirms ownership.
internal sealed class SteamFriendsSource(Action<string> unavailable)
{
    internal string? ReadFilter(string owner)
    {
        try
        {
            if (!SteamUser.BLoggedOn()) return Fail("platformUnavailable");
            if (!string.Equals(SteamUser.GetSteamID().m_SteamID.ToString(CultureInfo.InvariantCulture), owner,
                StringComparison.Ordinal)) return Fail("ownerMismatch");
            const EFriendFlags flags = EFriendFlags.k_EFriendFlagImmediate;
            var count = SteamFriends.GetFriendCount(flags);
            if (count < 0) return Fail("membershipReadFailed");
            var friends = new List<string>(count);
            for (var index = 0; index < count; index++)
            {
                var id = SteamFriends.GetFriendByIndex(index, flags);
                if (id.IsValid()) friends.Add(id.m_SteamID.ToString(CultureInfo.InvariantCulture));
            }
            return ScoreSaberFriends.BuildFilter(owner, friends) ?? Fail("filterLimit");
        }
        catch (InvalidOperationException) { return Fail("platformUnavailable"); }
        catch (Exception error) when (error is System.Runtime.InteropServices.ExternalException or
            DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
        { return Fail("membershipReadFailed"); }
    }

    private string? Fail(string reason)
    {
        unavailable(reason);
        return null;
    }
}
