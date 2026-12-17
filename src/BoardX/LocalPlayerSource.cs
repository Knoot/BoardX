using System;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
#if BS_1_44_1
using System.Globalization;
using OculusStudios.Platform.Core;
#endif

namespace BoardX;

// Only the game's public user-info API. No auth tokens, rating-plugin objects or static ID cache.
#if BS_1_44_1
internal sealed class LocalPlayerSource(IPlatform? platform) : ILocalPlayerSource, IDisposable
{
    private bool _active;

    internal void SetActive(bool active) => _active = active;

    internal string? CurrentProfileId
    {
        get
        {
            var id = _active && platform?.vendor == Vendor.Valve ? platform.user?.userId ?? 0 : 0;
            return id == 0 ? null : id.ToString(CultureInfo.InvariantCulture);
        }
    }

    public Task<PlayerIdentity?> GetAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var steamId = CurrentProfileId;
        return Task.FromResult(steamId == null ? null : new PlayerIdentity("Platform", steamId, "steam", steamId));
    }

    public void Dispose() => SetActive(false);
}
#else
internal sealed class LocalPlayerSource : ILocalPlayerSource, IDisposable
{
    private readonly IPlatformUserModel? _model;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private PlayerIdentity? _cached;
    private bool _known;
    private bool _disposed;
    private bool _active;
    private int _revision;
    internal event Action? Changed;
    internal string? CurrentProfileId => _active ? _cached?.ProfileId : null;

    internal LocalPlayerSource(IPlatformUserModel? model)
    {
        _model = model;
    }

    internal void SetActive(bool active)
    {
        if (_disposed || _active == active) return;
        _active = active;
        if (_model != null)
        {
            if (active) _model.platformUserInfoDidChangeEvent += OnChanged;
            else _model.platformUserInfoDidChangeEvent -= OnChanged;
        }
        if (!active) { _cached = null; _known = false; ++_revision; }
    }

    public async Task<PlayerIdentity?> GetAsync(CancellationToken token)
    {
        if (!_active || _model == null) return null;
        if (_known) return _cached;
        var revision = _revision;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = timeout.Token.Register(() => cancelled.TrySetResult(true));
        try
        {
            var request = _model.GetUserInfo(timeout.Token);
            // The platform owns its initialization task and may ignore cancellation; never hold menu teardown for it.
            _ = request.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            if (await Task.WhenAny(request, cancelled.Task) != request) timeout.Token.ThrowIfCancellationRequested();
            var info = await request;
            timeout.Token.ThrowIfCancellationRequested();
            if (_disposed) return null;
            if (revision != _revision) return _cached;
            _cached = Snapshot(info); _known = true;
            return _cached;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    private static PlayerIdentity? Snapshot(UserInfo? info)
    {
        // Steam's implementation uses SteamUser.GetSteamID().m_SteamID.ToString(), verified in 1.40.8 DLL.
        // Other platforms and account-link mappings need independent verification. See docs/player-identity.md.
        if (info == null || info.platform != UserInfo.Platform.Steam || string.IsNullOrEmpty(info.platformUserId) || info.platformUserId == "0") return null;
        return new PlayerIdentity("Platform", info.platformUserId, "steam", info.platformUserId);
    }

    private void OnChanged(UserInfo info)
    {
        var identity = Snapshot(info); // Copy only immutable values before a possible thread hop.
        if (_context != null && SynchronizationContext.Current != _context) _context.Post(_ => Publish(identity), null);
        else Publish(identity);
    }

    private void Publish(PlayerIdentity? identity)
    {
        if (!_active) return;
        var changed = !_known || _cached?.ProfileId != identity?.ProfileId || _cached?.Platform != identity?.Platform;
        _cached = identity; _known = true; ++_revision;
        if (changed) { try { Changed?.Invoke(); } catch { /* Do not break the game's event dispatch chain. */ } }
    }

    public void Dispose()
    {
        if (_disposed) return;
        SetActive(false);
        _disposed = true;
        Changed = null; _cached = null;
    }
}
#endif
