namespace BoardX;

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

    public virtual string BeatLeaderContext { get; set; } = "general";
    public virtual int ScoreSaberRealm { get; set; } = 2;
    internal Core.RankingModes Modes => new(BeatLeaderContext, ScoreSaberRealm);

    public virtual bool EstimatePoints { get; set; } = true;
    public virtual bool ShowBeatLeaderPp { get; set; }
    public virtual bool ShowScoreSaberPp { get; set; }
    public virtual bool ShowAccSaberAp { get; set; }
    public virtual bool ShowAvatar { get; set; } = true;
    public virtual bool ShowPrestige { get; set; } = true;
    public virtual bool ShowExperienceBar { get; set; } = true;
    public virtual bool ShowScoreDetailsPrestige { get; set; } = true;
    internal Core.PrestigeSettings Prestige => new(ShowPrestige, ShowExperienceBar, ShowScoreDetailsPrestige);
    public virtual bool ShowCountry { get; set; }
    public virtual bool ShowClans { get; set; }
    public virtual bool ShowScore { get; set; }
    public virtual bool ShowScoreTime { get; set; } = true;
    public virtual bool ShowMistakes { get; set; } = true;
    public virtual bool ShowPauses { get; set; }
    public virtual bool ShowScoreModifiers { get; set; }
    public virtual string HiddenBeatLeaderPlayers { get; set; } = "";

    public virtual bool ReplaySettingsInitialized { get; set; }
    public virtual bool ReplayEnableUi { get; set; } = true;
    public virtual bool ReplayLoadEnvironment { get; set; }
    public virtual bool ReplayLoadJumpDistance { get; set; } = true;
    public virtual bool ReplayIgnoreModifiers { get; set; }

    public string EffectivePrimary(bool beatLeaderActive, bool scoreSaberActive)
        => Core.PrimarySelection.Resolve(PrimaryLeaderboard, beatLeaderActive, scoreSaberActive);
}
