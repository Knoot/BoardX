using System;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
#if BS_1_44_1
using System.Globalization;
using OculusStudios.Platform.Core;
using Steamworks;
#endif

namespace BoardX;

internal sealed partial class BoardLeaderboard
{
#if BS_1_44_1
    private static readonly Guid SteamProviderModule = new("567f213d-f172-4441-be1d-cceff1e439ec");
    private static readonly Guid PlatformCoreModule = new("646c1b72-258d-4459-8872-c8b792a4decf");
    private static readonly Guid ScoreSaberBaselineModule = new("491ba943-15a3-41bb-8ad8-49c01531fc6d");

    private ScoreSaberAuthentication.Menu? _scoreSaberAuthMenu;
    private bool _scoreSaberPlatformBlockedReported;

    private void OpenScoreSaberAuthenticationMenu(CancellationToken token) =>
        _ = StartScoreSaberAuthenticationMenuAsync(Environment.CurrentManagedThreadId, token);

    private async Task StartScoreSaberAuthenticationMenuAsync(int thread, CancellationToken token)
    {
        await Task.Yield();
        if (token.IsCancellationRequested || !AcceptSelection || Environment.CurrentManagedThreadId != thread) return;
        try { await StartScoreSaberAuthenticationAsync(token, thread); }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) _logger.Info("BoardX SS auth platformUnavailable");
        }
    }

    private async Task StartScoreSaberAuthenticationAsync(CancellationToken token, int thread)
    {
        if (_authPlatform == null || _authPlatform.vendor != Vendor.Valve) return;
        if (typeof(IPlatform).Module.ModuleVersionId != PlatformCoreModule
            || _authPlatform.GetType().Module.ModuleVersionId != SteamProviderModule
            || !ScoreSaberBaselineMatches())
        {
            if (!_scoreSaberPlatformBlockedReported)
            {
                _scoreSaberPlatformBlockedReported = true;
                _logger.Info("BoardX SS auth unsupportedPlatformBuild");
            }
            return;
        }

        IPlatformUser? CurrentUser()
        {
            if (Environment.CurrentManagedThreadId != thread || token.IsCancellationRequested || !AcceptSelection || _scenes?.isInTransition == true
                || _authPlatform.vendor != Vendor.Valve || _authPlatform.key != "steam") return null;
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
        Task<string?> Proof(string owner)
        {
            var user = CurrentUser();
            return user != null && Owner() == owner ? user.GetAccessTokenAsync() : Task.FromResult<string?>(null);
        }

        _scoreSaberAuthMenu = _scoreSaberAuthentication.OpenMenu(Owner, Friends,
            owner => Owner() == owner ? CurrentUser()?.displayName : null, Proof, _journal);
        if (_scoreSaberAuthMenu is { } menu) await _scoreSaberAuthentication.StartAsync(menu);
    }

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
#else
    // The 1.40.8 game discards the ticket handle and cannot isolate its callback
    // from the original mods. This target does not open an SS auth menu lease.
    private void OpenScoreSaberAuthenticationMenu(CancellationToken token) { }
    private void CloseScoreSaberAuthenticationMenu() { }

    internal Task<ScoreSaberViewerScore?> ReadScoreSaberViewerAsync(ScoreSaberReadQuery query, ScoreSaberScoreReference? reference,
        bool allowRecovery, CancellationToken token) => Task.FromResult<ScoreSaberViewerScore?>(null);
#endif
}
