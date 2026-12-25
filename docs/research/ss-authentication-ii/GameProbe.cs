using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Settings;
using IPA;
using Newtonsoft.Json;
using OculusStudios.Platform.Core;
using SiraUtil.Zenject;
using Steamworks;
using UnityEngine.SceneManagement;
using Zenject;

namespace BoardX.SSAuthResearch;

[Plugin(RuntimeOptions.SingleStartInit)]
public sealed class Plugin
{
    [Init] public Plugin(Zenjector zenjector) => zenjector.Install<ResearchInstaller>(Location.Menu);
}

internal sealed class ResearchInstaller : Installer
{
    public override void InstallBindings() => Container.BindInterfacesTo<GameProbe>().AsSingle().NonLazy();
}

internal sealed class GameProbe : IInitializable, ITickable, IDisposable, INotifyPropertyChanged
{
    private const string Version = "1.44.1";
    private static readonly Guid ScoreSaberMvid = new("27faeb3b-3caa-4db1-a27f-0097a1110be9");
    private static readonly Guid PlatformMvid = new("646c1b72-258d-4459-8872-c8b792a4decf");
    private static readonly Guid SteamProviderMvid = new("567f213d-f172-4441-be1d-cceff1e439ec");
    private static int _pidClaimed;
    private readonly DiContainer _container;
    private readonly IPlatform? _platform;
    private readonly GameScenesManager? _scenes;
    private readonly CancellationTokenSource _stop = new();
    private CancellationTokenSource? _window;
    private int _mainThread;
    private float _nextCheck;
    private string _directory = "";
    private string? _moduleHash;
    private RequestPlan? _plan;
    private ResearchHttp? _http;
    private Trial? _trial;
    private bool _busy;
    private string _phase = "inactive";
    private string _status = "Inactive. Prepare only after the supervisor arms this game process.";

    [Inject]
    public GameProbe(DiContainer container, [InjectOptional] IPlatform? platform = null, [InjectOptional] GameScenesManager? scenes = null)
    { _container = container; _platform = platform; _scenes = scenes; }

    public event PropertyChangedEventHandler? PropertyChanged;
    [UIValue("status")] public string Status
    {
        get => _status;
        private set { _status = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status))); }
    }

    public void Initialize()
    {
        _mainThread = Environment.CurrentManagedThreadId;
        _directory = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "..", "UserData", "BoardX.SSAuthResearch"));
        if (_scenes != null) _scenes.transitionDidStartEvent += Transition;
        SceneManager.activeSceneChanged += SceneChanged;
        BSMLSettings.Instance.AddSettingsMenu("ScoreSaber Auth Research II", "BoardX.SSAuthResearch.Research.bsml", this);
    }

    public void Tick()
    {
        if (_plan == null || _stop.IsCancellationRequested || _phase == "complete" || UnityEngine.Time.unscaledTime < _nextCheck) return;
        _nextCheck = UnityEngine.Time.unscaledTime + 0.25f;
        if (_window?.IsCancellationRequested == true || _trial?.OwnerCurrent == false) Stop();
    }

    [UIAction("prepare")]
    private async void Prepare() => await StepAsync("inactive", "prepare", "prepared.json", async () =>
    {
        if (!File.Exists(Path.Combine(_directory, "request.json")))
        {
            Status = "Inactive. The supervisor has not armed this game process.";
            return;
        }
        if (Interlocked.Exchange(ref _pidClaimed, 1) != 0) throw new StopTrial("already-claimed");
        if (CurrentOwner() == null || SynchronizationContext.Current == null
            || typeof(IPlatform).Assembly.ManifestModule.ModuleVersionId != PlatformMvid
            || !Loaded("OculusStudios.Platform.Steam", SteamProviderMvid) || !Loaded("ScoreSaber", ScoreSaberMvid)
            || !Loaded("BeatLeader", new Guid("0be88962-0ba2-495c-80c5-418ad15078c1")) || !Loaded("BoardX"))
            throw new StopTrial("runtime-prerequisites-unavailable");
        using var process = Process.GetCurrentProcess();
        using (var binary = File.OpenRead(GetType().Assembly.Location))
        using (var sha = SHA256.Create()) _moduleHash = BitConverter.ToString(sha.ComputeHash(binary)).Replace("-", "");
        _plan = RequestPlan.Claim(_directory, process.Id, GetType().Assembly.ManifestModule.ModuleVersionId, _moduleHash,
            DateTimeOffset.UtcNow);
        _window = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var remaining = _plan.Until - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) throw new StopTrial("request-expired");
        _window.CancelAfter(remaining);
        _http = new ResearchHttp();
        _trial = new Trial(_http, CurrentOwner, ReadFriends, () => _platform!.user.GetAccessTokenAsync(), TimeSpan.FromSeconds(2));
        await _trial.PrepareAsync(_window.Token);
        _phase = "prepared";
        var map = _trial.Map!;
        Status = $"{map.Description}, Standard {DifficultyName(map.Difficulty)}, realm {map.Realm}. Check original tables before Run once.";
    });

    [UIAction("validate")]
    private async void Validate() => await StepAsync("prepared", "validate", "result.json", async () =>
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_window!.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(32));
        await _trial!.ValidateAsync(true, _platform!.user?.displayName ?? "", deadline.Token);
        _http!.Dispose();
        _phase = "verified";
        Status = "Viewer matched. Check the same original tables now, then recheck Steam Friends.";
    });

    [UIAction("compare")]
    private async void Compare() => await StepAsync("verified", "compare", "after.json", async () =>
    {
        await _trial!.CompareAsync(_window!.Token);
        _phase = "complete";
        _trial.ClearPrivateState();
        Status = "Steam Friends comparison passed. Close the game normally after checking the tables.";
    });

    private async Task StepAsync(string requiredPhase, string step, string output, Func<Task> action)
    {
        if (_stop.IsCancellationRequested || _busy || _phase != requiredPhase) return;
        _busy = true;
        var reason = "ok";
        try { await action(); }
        catch (StopTrial failure) { reason = failure.Message; }
        catch (OperationCanceledException) { reason = "cancelled-or-timeout"; }
        catch (Exception) { reason = "local-or-response-error"; }
        finally
        {
            if (reason != "ok")
            {
                Stop();
                Status = "Stopped: " + reason;
            }
            if (_plan != null) Write(output, step, reason);
            _busy = false;
        }
    }

    private void Write(string output, string step, string reason)
    {
        try
        {
            var path = Path.Combine(_directory, output);
            var map = _trial?.Map;
            using var process = Process.GetCurrentProcess();
            using (var file = new FileStream(path + ".part", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file)) writer.Write(JsonConvert.SerializeObject(new
            {
                run = _plan!.RunId.ToString("N"), pid = process.Id, launchUtc = process.StartTime.ToUniversalTime(),
                utc = DateTimeOffset.UtcNow, gameVersion = Version, module = GetType().Assembly.ManifestModule.ModuleVersionId,
                sha256 = _moduleHash, step, phase = _phase, reason,
                map = map == null ? null : new { map.Hash, map.Difficulty, map.Realm, map.Leaderboard, map.Description },
                proofCalls = _trial?.ProofCalls ?? 0, proofAvailable = _trial?.ProofAvailable ?? false,
                exchangeAccepted = _trial?.ExchangeAccepted ?? false, publicRank = _trial?.PublicGlobalRank,
                viewerRank = _trial?.ViewerRank, friendsCount = _trial?.FriendsCount, friendsStableAfter = _trial?.FriendsStableAfter,
                publicRequests = _http?.Public, auth = _http?.Auth, viewer = _http?.Viewer
            }));
            File.Move(path + ".part", path);
        }
        catch (Exception) { Stop(); Status = "Stopped: result publication failed."; }
    }

    private string? CurrentOwner()
    {
        if (_stop.IsCancellationRequested || Environment.CurrentManagedThreadId != _mainThread
            || UnityEngine.Application.version.Split('_')[0] != Version || _scenes == null || _scenes.isInTransition
            || SceneManager.GetActiveScene().name != "MainMenu" || !SteamUser.BLoggedOn()
            || _platform?.vendor != Vendor.Valve || _platform.user is not { } user || user.userId == 0
            || user.userId != SteamUser.GetSteamID().m_SteamID) return null;
        return user.userId.ToString(CultureInfo.InvariantCulture);
    }

    private async Task<FriendsSnapshot> ReadFriends(string owner, CancellationToken token)
    {
        if (CurrentOwner() != owner) throw new StopTrial("owner-or-menu-changed");
        var contract = AppDomain.CurrentDomain.GetAssemblies().Single(assembly => assembly.GetName().Name == "ScoreSaber")
            .GetType("Legato.Platform.Friends.IPlatformFriendsProvider");
        var instance = contract == null ? null : _container.TryResolve(contract);
        if (instance?.GetType().FullName != "Legato.Platform.GamePlatformAdapter"
            || contract!.GetMethod("GetFriendUserIds")?.Invoke(instance, Array.Empty<object>()) is not Task<System.Collections.Generic.IReadOnlyList<string>> request)
            throw new StopTrial("ss-friends-provider-not-available");
        var result = await Trial.WaitOwnAsync(request, token);
        if (result == null || result.Count > 512 || CurrentOwner() != owner) throw new StopTrial("ss-friends-unavailable");
        const EFriendFlags flags = EFriendFlags.k_EFriendFlagImmediate;
        var count = SteamFriends.GetFriendCount(flags);
        if (count < 0 || count > 512) throw new StopTrial("steam-friends-unavailable");
        var current = new string[count];
        for (var i = 0; i < count; ++i)
            current[i] = SteamFriends.GetFriendByIndex(i, flags).m_SteamID.ToString(CultureInfo.InvariantCulture);
        if (SteamFriends.GetFriendCount(flags) != count) throw new StopTrial("steam-friends-changed-during-read");
        return new FriendsSnapshot(owner, current, result.ToArray());
    }

    private static bool Loaded(string name, Guid? mvid = null) => AppDomain.CurrentDomain.GetAssemblies().Any(assembly =>
        assembly.GetName().Name == name && (!mvid.HasValue || assembly.ManifestModule.ModuleVersionId == mvid.Value));
    private static string DifficultyName(int difficulty) => difficulty switch
    { 1 => "Easy", 3 => "Normal", 5 => "Hard", 7 => "Expert", 9 => "Expert+", _ => "" };

    private void Transition(GameScenesManager.SceneTransitionType type, float duration) { if (_plan != null) Stop(); }
    private void SceneChanged(Scene previous, Scene next) { if (_plan != null && next.name != "MainMenu") Stop(); }

    [UIAction("stop")]
    private void Stop()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _http?.Dispose();
        _trial?.ClearPrivateState();
        _phase = "stopped";
        Status = "Stopped. The one-shot run cannot be restarted.";
    }

    public void Dispose()
    {
        Stop();
        if (_scenes != null) _scenes.transitionDidStartEvent -= Transition;
        SceneManager.activeSceneChanged -= SceneChanged;
        BSMLSettings.Instance.RemoveSettingsMenu(this);
        _window?.Dispose();
        _stop.Dispose();
    }
}
