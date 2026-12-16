using IPA;
using IPA.Config;
using IPA.Config.Stores;
using SiraUtil.Zenject;
using Zenject;

namespace BoardX;

[Plugin(RuntimeOptions.SingleStartInit)]
public sealed class Plugin
{
    [Init]
    public Plugin(IPA.Logging.Logger logger, Config config, Zenjector zenjector)
    {
        var settings = config.Generated<BoardConfig>();
        var authentication = new Core.BeatLeaderAuthentication(message => logger.Info(message), debug: message => logger.Debug(message));
        UnityEngine.Application.quitting += authentication.Dispose;
        zenjector.Install(Location.Menu, container =>
        {
            container.BindInterfacesAndSelfTo<BoardLeaderboard>().AsSingle().WithArguments(settings, logger, authentication);
            container.BindInterfacesTo<MapSelectionObserver>().AsSingle().WithArguments(logger);
        });
    }
}

public class BoardConfig
{
    public virtual string SelectedScope { get; set; } = "Global";
    public virtual bool ScoreSaberFriendsHideNa { get; set; }
    public virtual bool Enabled { get; set; } = true;
    public virtual bool ShadowMode { get; set; }
    // TEMPORARY RESEARCH ONLY — PROFILE-RES-05. Remove after latency measurements.
    public virtual bool ProfileLatencyResearch { get; set; }
    public virtual bool ContextHandoff { get; set; } = Core.BoardRunPolicy.DefaultContextHandoff;
    public virtual bool AnimatedAvatars { get; set; } = true;
    public virtual int AvatarResolution { get; set; } = 96;
    public virtual int AnimationFps { get; set; } = 15;
    public virtual int AnimationMemoryMiB { get; set; } = 8;
    public virtual int ImageCacheMiB { get; set; } = 32;

    internal Core.ImageOptions ImageOptions => Core.ImageOptions.Normalize(
        AnimatedAvatars, AvatarResolution, AnimationFps, AnimationMemoryMiB, ImageCacheMiB);

    // Persist the user's choice separately from Auto; do not rewrite it when mods change.
    public virtual string PrimaryLeaderboard { get; set; } = "Auto";

    public virtual bool ShowBeatLeaderPp { get; set; }
    public virtual bool ShowScoreSaberPp { get; set; }
    public virtual bool ShowAccSaberAp { get; set; }
    public virtual bool ShowAvatar { get; set; } = true;
    public virtual bool ShowCountry { get; set; }
    public virtual bool ShowClans { get; set; }
    public virtual bool ShowScore { get; set; }
    public virtual bool ShowScoreTime { get; set; } = true;
    public virtual bool ShowMistakes { get; set; } = true;
    public virtual bool ShowPauses { get; set; }

    public virtual bool ReplaySettingsInitialized { get; set; }
    public virtual bool ReplayEnableUi { get; set; } = true;
    public virtual bool ReplayLoadEnvironment { get; set; }
    public virtual bool ReplayLoadJumpDistance { get; set; } = true;
    public virtual bool ReplayIgnoreModifiers { get; set; }

    public string EffectivePrimary(bool beatLeaderActive, bool scoreSaberActive)
        => Core.PrimarySelection.Resolve(PrimaryLeaderboard, beatLeaderActive, scoreSaberActive);
}
