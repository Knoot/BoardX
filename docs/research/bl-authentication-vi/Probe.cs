using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using IPA;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SiraUtil.Zenject;
using UnityEngine.SceneManagement;
using Zenject;
#if BS_1_44_1
using GamePlatform = OculusStudios.Platform.Core.IPlatform;
using OculusStudios.Platform.Core;
#else
using GamePlatform = IPlatformUserModel;
#endif

namespace BoardX.AuthResearch;

[Plugin(RuntimeOptions.SingleStartInit)]
public sealed class Plugin
{
    [Init]
    public Plugin(Zenjector zenjector)
    {
        if (Guid.TryParseExact(Environment.GetEnvironmentVariable("BOARDX_RESEARCH_VI_RUN"), "N", out _))
            zenjector.Install<ProbeInstaller>(Location.Menu);
    }
}

internal sealed class ProbeInstaller : Installer
{
    public override void InstallBindings() => Container.BindInterfacesAndSelfTo<Probe>().AsSingle().NonLazy();
}

internal sealed class Probe : IInitializable, IDisposable
{
#if BS_1_44_1
    private const string GameVersion = "1.44.1";
#else
    private const string GameVersion = "1.40.8";
#endif
    private static int _started;
    private readonly GamePlatform? _platform;
    private readonly GameScenesManager? _scenes;
    private readonly CancellationTokenSource _stop = new();
    private readonly DateTime _launch = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    [Inject]
    public Probe([InjectOptional] GamePlatform? platform = null, [InjectOptional] GameScenesManager? scenes = null)
    { _platform = platform; _scenes = scenes; }

    public void Initialize()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        var run = Environment.GetEnvironmentVariable("BOARDX_RESEARCH_VI_RUN");
        var output = Environment.GetEnvironmentVariable("BOARDX_RESEARCH_VI_OUTPUT");
        if (!Guid.TryParseExact(run, "N", out _) || string.IsNullOrWhiteSpace(output)) return;
        if (_scenes != null) _scenes.transitionDidStartEvent += OnTransition;
        _stop.CancelAfter(TimeSpan.FromSeconds(42));
        _ = RunAsync(run!, output!);
    }

    private bool InMenu => _scenes != null && !_scenes.isInTransition && SceneManager.GetActiveScene().name == "MainMenu";

    private void OnTransition(GameScenesManager.SceneTransitionType type, float duration) => _stop.Cancel();

    private async Task RunAsync(string run, string output)
    {
        var clock = Stopwatch.StartNew();
        var status = new JObject
        {
            ["run"] = run, ["pid"] = Process.GetCurrentProcess().Id, ["launchUtc"] = _launch,
            ["gameVersion"] = GameVersion, ["probeMvid"] = typeof(Probe).Assembly.ManifestModule.ModuleVersionId,
            ["proofRequests"] = 0, ["loginAttempts"] = 0, ["httpRequests"] = 0
        };
        var stage = "guard";
        try
        {
            if (_platform == null || _scenes == null || SynchronizationContext.Current == null
                || UnityEngine.Application.version.Split('_')[0] != GameVersion) return;
            stage = "readiness";
            await WaitForReadiness(_stop.Token);
            await Task.Delay(2000, _stop.Token);
            stage = "game-identity";
            if (!InMenu || !Steamworks.SteamUser.BLoggedOn()) return;
#if BS_1_44_1
            if (_platform!.vendor != Vendor.Valve || _platform.user == null || _platform.user.userId == 0) return;
            var gameId = _platform.user.userId.ToString(CultureInfo.InvariantCulture);
            var info = new UserInfo(UserInfo.Platform.Steam, gameId, _platform.user.displayName);
#else
            var info = await _platform!.GetUserInfo(_stop.Token);
            if (info == null || info.platform != UserInfo.Platform.Steam) return;
            var gameId = info.platformUserId;
#endif
            if (!ulong.TryParse(gameId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                id == 0 || !InMenu) return;
            _stop.Token.ThrowIfCancellationRequested();
            stage = "proof";
            status["proofRequests"] = 1;
            var proof = await WaitAsync(new PlatformAuthenticationTokenProvider(_platform, info)
                .GetAuthenticationToken(), _stop.Token);
            status["proofAvailable"] = !string.IsNullOrEmpty(proof.sessionToken);
            if (string.IsNullOrEmpty(proof.sessionToken) || !InMenu) return;
            stage = "exchange";
            using var session = new ResearchHttp(authenticated: true);
            status["loginAttempts"] = 1;
            var signIn = await session.SignInAsync(proof.sessionToken, _stop.Token);
            status["signInHttp"] = signIn.Code;
            status["expectedRedirect"] = signIn.ExpectedRedirect;
            status["ownSessionCookiePresent"] = session.HasCookies;
            status["httpRequests"] = 1;
            if (!session.HasCookies || !signIn.Acceptable) return;
            stage = "session-identity";
            if (!InMenu) return;
            status["httpRequests"] = 2;
            var (code, body) = await session.ReadAsync("/user/id", _stop.Token);
            status["identityHttp"] = code;
            status["identityVerified"] = code == 200 && ResearchHttp.MatchesIdentity(body, gameId);
            if (!(bool)status["identityVerified"]!) return;
            stage = "metadata";
            using var anonymous = new ResearchHttp(authenticated: false);
            var maps = new JObject();
            status["maps"] = maps;
            foreach (var path in ResearchHttp.Controls)
            {
                if (!InMenu) return;
                status["httpRequests"] = (int)status["httpRequests"]! + 1;
                var baseline = await anonymous.ReadAsync(path, _stop.Token);
                if (baseline.Code == 429) return;
                status["httpRequests"] = (int)status["httpRequests"]! + 1;
                var metadata = await session.ReadAsync(path, _stop.Token);
                maps[path] = new JObject
                {
                    ["anonymousHttp"] = baseline.Code, ["authenticatedHttp"] = metadata.Code,
                    ["anonymous"] = ResearchHttp.Ratings(path, baseline.Body),
                    ["authenticated"] = ResearchHttp.Ratings(path, metadata.Body)
                };
                if (metadata.Code is 401 or 403 or 429) return;
            }
            stage = "completed";
        }
        catch (OperationCanceledException) { status["cancelled"] = true; }
        catch (Exception error) { status["errorType"] = error.GetType().Name; }
        finally
        {
            status["stage"] = stage;
            status["elapsedMs"] = clock.ElapsedMilliseconds;
            try
            {
                var temp = output + ".partial";
                File.WriteAllText(temp, status.ToString(Formatting.None));
                File.Move(temp, output);
            }
            catch (IOException) { }
        }
    }

    private async Task WaitForReadiness(CancellationToken token)
    {
        var directory = Path.Combine(IPA.Utilities.UnityGame.InstallPath, "Logs");
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (InMenu && Directory.Exists(directory))
            {
                try
                {
                    var file = new DirectoryInfo(directory).GetFiles("20*.log")
                        .Where(log => log.CreationTimeUtc >= _launch.AddSeconds(-1))
                        .OrderByDescending(log => log.CreationTimeUtc).FirstOrDefault();
                    if (file == null) { await Task.Delay(750, token); continue; }
                    using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    var bl = false;
                    var ss = false;
                    while (reader.ReadLine() is { } line && !(bl && ss))
                    {
                        bl |= line.Contains("| BeatLeader]") && line.Contains("Login success", StringComparison.OrdinalIgnoreCase);
                        ss |= line.Contains("| ScoreSaber] Ludus session initialized");
                    }
                    if (bl && ss) return;
                }
                catch (IOException) { }
            }
            await Task.Delay(750, token);
        }
    }

    private static async Task<T> WaitAsync<T>(Task<T> task, CancellationToken token)
    {
        if (await Task.WhenAny(task, Task.Delay(Timeout.Infinite, token)) != task)
        {
            _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            token.ThrowIfCancellationRequested();
        }
        return await task;
    }

    public void Dispose()
    {
        if (_scenes != null) _scenes.transitionDidStartEvent -= OnTransition;
        _stop.Cancel();
        _stop.Dispose();
    }
}
