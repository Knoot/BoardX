using System;
using System.IO;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BoardX.Core;
using HMUI;
using UnityEngine;

namespace BoardX.UI;

internal sealed class ColumnSettings(BoardConfig config, Action<PointsColumns> pointsChanged, Action<bool> scoreChanged,
    Action<string> primaryChanged)
{
    [UIComponent("columns-modal")] private ModalView _modal = null!;
    [UIComponent("primary-label")] private TMPro.TMP_Text _primaryLabel = null!;

    internal void Show(GameObject parent, Action<string> logFailure)
    {
        if (_modal == null)
        {
            try
            {
                using var resource = typeof(ColumnSettings).Assembly.GetManifestResourceStream("BoardX.UI.ColumnSettings.bsml")
                    ?? throw new InvalidOperationException("Column settings markup is missing.");
                using var reader = new StreamReader(resource);
                BSMLParser.Instance.Parse(reader.ReadToEnd(), parent, this);
            }
            catch (Exception error)
            {
                if (_modal != null) UnityEngine.Object.Destroy(_modal.gameObject);
                _modal = null!;
                logFailure(error.Message);
                return;
            }
        }
        if (_primaryLabel != null) _primaryLabel.text = "Primary: " + config.PrimaryLeaderboard;
        if (_modal != null && !_modal.isShown) _modal.Show(true, true, null);
    }

    [UIAction("primary-auto")] private void SelectAuto() => SelectPrimary("Auto");
    [UIAction("primary-bl")] private void SelectBeatLeader() => SelectPrimary("BL");
    [UIAction("primary-ss")] private void SelectScoreSaber() => SelectPrimary("SS");

    private void SelectPrimary(string choice)
    {
        primaryChanged(choice);
        if (_primaryLabel != null) _primaryLabel.text = "Primary: " + config.PrimaryLeaderboard;
    }

    [UIAction("close-columns")]
    internal void Hide()
    {
        if (_modal != null && _modal.isShown) _modal.Hide(false, null);
    }

    internal PointsColumns Selection =>
        (config.ShowBeatLeaderPp ? PointsColumns.BeatLeader : PointsColumns.None)
        | (config.ShowScoreSaberPp ? PointsColumns.ScoreSaber : PointsColumns.None)
        | (config.ShowAccSaberAp ? PointsColumns.AccSaber : PointsColumns.None);

    [UIValue("bl-pp")]
    public bool BeatLeaderPp
    {
        get => config.ShowBeatLeaderPp;
        set { if (value != config.ShowBeatLeaderPp) { config.ShowBeatLeaderPp = value; pointsChanged(Selection); } }
    }

    [UIValue("ss-pp")]
    public bool ScoreSaberPp
    {
        get => config.ShowScoreSaberPp;
        set { if (value != config.ShowScoreSaberPp) { config.ShowScoreSaberPp = value; pointsChanged(Selection); } }
    }

    [UIValue("as-ap")]
    public bool AccSaberAp
    {
        get => config.ShowAccSaberAp;
        set { if (value != config.ShowAccSaberAp) { config.ShowAccSaberAp = value; pointsChanged(Selection); } }
    }

    [UIValue("score")]
    public bool Score
    {
        get => config.ShowScore;
        set
        {
            if (value == config.ShowScore) return;
            config.ShowScore = value;
            scoreChanged(value);
        }
    }
}
