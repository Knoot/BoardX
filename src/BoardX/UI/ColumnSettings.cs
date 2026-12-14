using System;
using System.IO;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BoardX.Core;
using HMUI;
using UnityEngine;

namespace BoardX.UI;

internal sealed class ColumnSettings(BoardConfig config, Action<PointsColumns> pointsChanged, Action<bool> scoreChanged,
    Action<ScoreDetailsColumns> detailsChanged, Action<string> primaryChanged)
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

    internal ScoreDetailsColumns Details =>
        (config.ShowScoreTime ? ScoreDetailsColumns.Time : ScoreDetailsColumns.None)
        | (config.ShowMistakes ? ScoreDetailsColumns.Mistakes : ScoreDetailsColumns.None)
        | (config.ShowPauses ? ScoreDetailsColumns.Pauses : ScoreDetailsColumns.None)
        | (config.ShowCountry ? ScoreDetailsColumns.Country : ScoreDetailsColumns.None)
        | (config.ShowClans ? ScoreDetailsColumns.Clans : ScoreDetailsColumns.None)
        | (config.ShowAvatar ? ScoreDetailsColumns.Avatar : ScoreDetailsColumns.None);

    [UIValue("avatars")]
    public bool Avatars
    {
        get => config.ShowAvatar;
        set { if (config.ShowAvatar != value) { config.ShowAvatar = value; detailsChanged(Details); } }
    }

    [UIValue("time")]
    public bool Time
    {
        get => config.ShowScoreTime;
        set { if (config.ShowScoreTime != value) { config.ShowScoreTime = value; detailsChanged(Details); } }
    }

    [UIValue("mistakes")]
    public bool Mistakes
    {
        get => config.ShowMistakes;
        set { if (config.ShowMistakes != value) { config.ShowMistakes = value; detailsChanged(Details); } }
    }

    [UIValue("pauses")]
    public bool Pauses
    {
        get => config.ShowPauses;
        set { if (config.ShowPauses != value) { config.ShowPauses = value; detailsChanged(Details); } }
    }

    [UIValue("country")]
    public bool Country
    {
        get => config.ShowCountry;
        set { if (config.ShowCountry != value) { config.ShowCountry = value; detailsChanged(Details); } }
    }

    [UIValue("clans")]
    public bool Clans
    {
        get => config.ShowClans;
        set { if (config.ShowClans != value) { config.ShowClans = value; detailsChanged(Details); } }
    }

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
