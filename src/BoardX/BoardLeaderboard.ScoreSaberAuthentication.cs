using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using Steamworks;
#if BS_1_44_1
using OculusStudios.Platform.Core;
#endif

namespace BoardX;

internal sealed partial class BoardLeaderboard
{
#if BS_1_44_1
    private static readonly Guid SteamProviderModule = new("567f213d-f172-4441-be1d-cceff1e439ec");
    private static readonly Guid PlatformCoreModule = new("646c1b72-258d-4459-8872-c8b792a4decf");
    private static readonly Guid ScoreSaberBaselineModule = new("491ba943-15a3-41bb-8ad8-49c01531fc6d");
#else
    private static readonly Guid SteamProviderModule = new("7d33950a-aa13-46e8-9304-afb7c65b5739");
    private static readonly Guid PlatformModelModule = new("3bc255cf-ecf3-49b8-a487-3c9bd46e03d6");
    private static readonly Guid SteamworksModule = new("e61669c9-62e0-476b-b151-5c88c69ed38b");
    private static readonly Guid ScoreSaberBaselineModule = new("7a9ca17f-a351-415a-8dfd-45b421c8dbe4");
#endif

    private ScoreSaberAuthentication.Menu? _scoreSaberAuthMenu;
    private bool _scoreSaberPlatformBlockedReported;

    private void OpenScoreSaberAuthenticationMenu(CancellationToken token, Task<string?>? initialBeatLeader) =>
        _ = StartScoreSaberAuthenticationMenuAsync(Environment.CurrentManagedThreadId, token, initialBeatLeader);

    private async Task StartScoreSaberAuthenticationMenuAsync(int thread, CancellationToken token, Task<string?>? initialBeatLeader)
    {
        await Task.Yield();
        if (token.IsCancellationRequested || !AcceptSelection || Environment.CurrentManagedThreadId != thread) return;
        try { await StartScoreSaberAuthenticationAsync(token, thread, initialBeatLeader); }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) _logger.Info("BoardX SS auth platformUnavailable");
        }
    }

    private async Task StartScoreSaberAuthenticationAsync(CancellationToken token, int thread, Task<string?>? initialBeatLeader)
    {
        bool MenuCurrent() => Environment.CurrentManagedThreadId == thread && !token.IsCancellationRequested
            && AcceptSelection && _scenes?.isInTransition != true;
#if BS_1_44_1
        if (_authPlatform == null || _authPlatform.vendor != Vendor.Valve) return;
        if (typeof(IPlatform).Module.ModuleVersionId != PlatformCoreModule
            || _authPlatform.GetType().Module.ModuleVersionId != SteamProviderModule
            || !ScoreSaberBaselineMatches())
        {
            ReportUnsupportedScoreSaberPlatform();
            return;
        }

        IPlatformUser? CurrentUser()
        {
            if (!MenuCurrent() || _authPlatform.vendor != Vendor.Valve || _authPlatform.key != "steam") return null;
            var user = _authPlatform.user;
            return user?.GetType().Module.ModuleVersionId == SteamProviderModule ? user : null;
        }
        string? Owner()
        {
            var user = CurrentUser();
            if (user == null || !SteamUser.BLoggedOn()) return null;
            var steam = SteamUser.GetSteamID();
            var id = user.userId;
            return steam.IsValid() && id != 0 && id == steam.m_SteamID ? id.ToString(CultureInfo.InvariantCulture) : null;
        }
        string? Name(string owner) => Owner() == owner ? CurrentUser()?.displayName : null;
        Task<string?> Proof(string owner)
        {
            var user = CurrentUser();
            return user != null && Owner() == owner ? user.GetAccessTokenAsync() : Task.FromResult<string?>(null);
        }
        LegacyScoreSaberStartup? startup = null;
#else
        if (_authPlatform?.GetType() != typeof(SteamPlatformUserModel) || initialBeatLeader == null) return;
        if (typeof(SteamPlatformUserModel).Module.ModuleVersionId != PlatformModelModule
            || typeof(SteamUser).Module.ModuleVersionId != SteamworksModule
            || !HasSupportedLegacySteamProvider() || !ScoreSaberBaselineMatches())
        {
            ReportUnsupportedScoreSaberPlatform();
            return;
        }

        // Prime the game-owned identity even when BL already has a session. The
        // cached game ID is accepted only while the live Steam account agrees.
        await _localPlayer.GetAsync(token);
        if (!MenuCurrent()) return;
        string? Owner()
        {
            if (!MenuCurrent() || _localPlayer.CurrentProfileId is not { } identity || !SteamUser.BLoggedOn()) return null;
            var steam = SteamUser.GetSteamID();
            return steam.IsValid() && steam.m_SteamID.ToString(CultureInfo.InvariantCulture) == identity ? identity : null;
        }
        string? Name(string owner) => Owner() == owner ? SteamFriends.GetPersonaName() : null;
        Task<string?> Proof(string owner) => Owner() == owner ? RequestSteamProofAsync() : Task.FromResult<string?>(null);
        var startup = new LegacyScoreSaberStartup(initialBeatLeader,
            owner => Owner() == owner && _authentication.HasCompletedPlatformProof(owner));
#endif
        ScoreSaberFriendsSnapshot? Friends(string owner)
        {
            if (Owner() != owner) return null;
            const EFriendFlags immediate = EFriendFlags.k_EFriendFlagImmediate;
            var snapshot = ScoreSaberFriendsSnapshot.Read(owner, () => SteamFriends.GetFriendCount(immediate), index =>
            {
                var steam = SteamFriends.GetFriendByIndex(index, immediate);
                return steam.IsValid() && steam.GetEAccountType() == EAccountType.k_EAccountTypeIndividual
                    ? steam.m_SteamID.ToString(CultureInfo.InvariantCulture) : null;
            });
            return Owner() == owner ? snapshot : null;
        }
        _scoreSaberAuthMenu = _scoreSaberAuthentication.OpenMenu(Owner, Friends, Name, Proof, _journal, startup);
        if (_scoreSaberAuthMenu is { } menu) await _scoreSaberAuthentication.StartAsync(menu);
    }

    private void ReportUnsupportedScoreSaberPlatform()
    {
        if (_scoreSaberPlatformBlockedReported) return;
        _scoreSaberPlatformBlockedReported = true;
        _logger.Info("BoardX SS auth unsupportedPlatformBuild");
    }

#if !BS_1_44_1
    private static bool HasSupportedLegacySteamProvider()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            if (assembly.GetName().Name == "Platforms.PC.Steam")
                return assembly.ManifestModule.ModuleVersionId == SteamProviderModule;
        return false;
    }
#endif

    private static bool ScoreSaberBaselineMatches()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            if (assembly.GetName().Name == "ScoreSaber" && assembly.ManifestModule.ModuleVersionId != ScoreSaberBaselineModule)
                return false;
        return true;
    }

    private void CloseScoreSaberAuthenticationMenu()
    {
        _scoreSaberAuthentication.CloseMenu(_scoreSaberAuthMenu);
        _scoreSaberAuthMenu = null;
    }

    internal Task<ScoreSaberViewerScore?> ReadScoreSaberViewerAsync(ScoreSaberReadQuery query, ScoreSaberScoreReference? reference,
        bool allowRecovery, CancellationToken token) =>
        AcceptSelection && _scoreSaberAuthMenu is { } menu
            ? _scoreSaberAuthentication.ReadViewerAsync(menu, query, reference, allowRecovery, token)
            : Task.FromResult<ScoreSaberViewerScore?>(null);
}
