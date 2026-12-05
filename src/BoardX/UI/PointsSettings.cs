using System;
using BeatSaberMarkupLanguage.Attributes;
using BoardX.Core;

namespace BoardX.UI;

internal sealed class PointsSettings(BoardConfig config, Action<PointsColumns> changed)
{
    internal PointsColumns Selection =>
        (config.ShowBeatLeaderPp ? PointsColumns.BeatLeader : PointsColumns.None)
        | (config.ShowScoreSaberPp ? PointsColumns.ScoreSaber : PointsColumns.None)
        | (config.ShowAccSaberAp ? PointsColumns.AccSaber : PointsColumns.None);

    [UIValue("bl-pp")]
    public bool BeatLeaderPp
    {
        get => config.ShowBeatLeaderPp;
        set { if (value != config.ShowBeatLeaderPp) { config.ShowBeatLeaderPp = value; changed(Selection); } }
    }

    [UIValue("ss-pp")]
    public bool ScoreSaberPp
    {
        get => config.ShowScoreSaberPp;
        set { if (value != config.ShowScoreSaberPp) { config.ShowScoreSaberPp = value; changed(Selection); } }
    }

    [UIValue("as-ap")]
    public bool AccSaberAp
    {
        get => config.ShowAccSaberAp;
        set { if (value != config.ShowAccSaberAp) { config.ShowAccSaberAp = value; changed(Selection); } }
    }
}
