using System;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
#if BS_1_44_1
using GamePlatform = OculusStudios.Platform.Core.IPlatform;
#else
using GamePlatform = IPlatformUserModel;
#endif

namespace BoardX;

internal sealed partial class BoardLeaderboard
{
    private readonly BeatLeaderAuthentication _authentication;
    private readonly ScoreSaberAuthentication _scoreSaberAuthentication;
    private readonly GamePlatform? _authPlatform;
    private CancellationTokenSource? _authMenu;
    private Task<string?>? _authStartup;

    private void OpenAuthenticationMenu()
    {
        var menu = _authMenu = new CancellationTokenSource();
        StartAuthentication(recover: false);
        OpenScoreSaberAuthenticationMenu(menu.Token, _authStartup);
    }

    private void CloseAuthenticationMenu()
    {
        var current = _authMenu;
        _authMenu = null;
        CloseScoreSaberAuthenticationMenu();
        current?.Cancel();
        current?.Dispose();
        _authStartup = null;
    }

    private void StartAuthentication(bool recover)
    {
        if (!AcceptSelection || _authPlatform == null || _authMenu == null || _authStartup is { IsCompleted: false }) return;
        _authStartup = AuthenticateInMenuAsync(recover, _authMenu.Token);
    }

    private async Task<string?> AuthenticateInMenuAsync(bool recover, CancellationToken token)
    {
        try
        {
            var identity = await ReadSteamIdentityAsync(token);
            token.ThrowIfCancellationRequested();
            _authentication.SetIdentity(identity);
            if (identity == null) return null;
            if (!_authentication.CanAttempt(recover))
                return _authentication.HasCompletedPlatformProof(identity) ? identity : null;
            if (!Steamworks.SteamUser.BLoggedOn()) return null;
#if !BS_1_44_1
            // Let initial menu consumers enter their own Steam request paths first.
            await Task.Delay(TimeSpan.FromSeconds(2), token);
#endif
            token.ThrowIfCancellationRequested();
            if (!AcceptSelection || (recover && _journal.Mode != BoardRunMode.Normal)) return null;
            await _authentication.EnsureAsync(identity, async () =>
            {
                if (!AcceptSelection || await ReadSteamIdentityAsync(token) != identity || !AcceptSelection) return null;
                return await RequestSteamProofAsync();
            }, recover, token,
                async currentToken => AcceptSelection && await ReadSteamIdentityAsync(currentToken) == identity);
            return !token.IsCancellationRequested && _authentication.HasCompletedPlatformProof(identity) ? identity : null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { _logger.Warn("BoardX BL auth platform " + error.GetType().Name); }
        return null;
    }

    private async Task<string?> ReadSteamIdentityAsync(CancellationToken token)
    {
        var identity = await _localPlayer.GetAsync(token);
        token.ThrowIfCancellationRequested();
        return identity is { Platform: "steam" } ? identity.ProfileId : null;
    }

    // Called on Unity's menu thread. The game retains ownership of its pending request and ticket.
    private async Task<string?> RequestSteamProofAsync()
    {
#if BS_1_44_1
        return _authPlatform?.user is { } user ? await user.GetAccessTokenAsync() : null;
#else
        return _authPlatform == null ? null : (await _authPlatform.GetUserAuthToken())?.token;
#endif
    }

    private async Task<RatingMapMetadata?> ReadAuthenticatedRatingsAsync(RatingMapKey key, bool refresh, CancellationToken token)
    {
        if (!AcceptSelection || _authMenu == null || !_authentication.Ready) return null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _authMenu.Token);
        try
        {
            var identity = await ReadSteamIdentityAsync(stop.Token);
            _authentication.SetIdentity(identity);
            return identity == null ? null : await _authentication.ReadRatingsAsync(key, refresh, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return null; }
        catch (Exception error)
        {
            _logger.Warn("BoardX BL metadata " + error.GetType().Name);
            return null;
        }
    }

    private bool SetBeatLeaderPlayerHidden(string target, bool hidden)
    {
        if (!AcceptSelection || _journal.Mode != BoardRunMode.Normal
            || !BeatLeaderAuthentication.IsOtherPlayer(_localPlayer.CurrentProfileId, target)) return false;
        if (hidden) _hiddenBeatLeaderPlayers.Add(target);
        else _hiddenBeatLeaderPlayers.Remove(target);
        _settings.HiddenBeatLeaderPlayers = string.Join(",", _hiddenBeatLeaderPlayers);
        return true;
    }

    private async Task<bool?> BeatLeaderFollowingAsync(string target, bool? follow, CancellationToken token)
    {
        var menu = _authMenu;
        if (!AcceptSelection || menu == null || _journal.Mode != BoardRunMode.Normal || !_authentication.Ready) return null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, menu.Token);
        var identity = await ReadSteamIdentityAsync(stop.Token);
        if (identity == null || !ReferenceEquals(menu, _authMenu) || !AcceptSelection
            || _journal.Mode != BoardRunMode.Normal) return null;
        _authentication.SetIdentity(identity);
        if (follow == null) return await _authentication.GetFollowingAsync(identity, target, stop.Token);
        var changed = await _authentication.ChangeFollowingAsync(identity, target, follow.Value, stop.Token);
        if (changed.HasValue && ReferenceEquals(menu, _authMenu) && AcceptSelection)
        {
            _profileBrowser.Clear();
            await _session.BeatLeaderFollowingChangedAsync(identity);
        }
        return changed;
    }

    private async void OnAuthenticationChanged()
    {
        var menu = _authMenu;
        await Task.Yield();
        if (menu == null || !ReferenceEquals(menu, _authMenu) || !AcceptSelection) return;
        try { await _session.AuthenticationChangedAsync(_authentication.Ready); }
        catch (Exception error) { _logger.Warn("BoardX BL auth publication " + error.GetType().Name); }
    }
}
