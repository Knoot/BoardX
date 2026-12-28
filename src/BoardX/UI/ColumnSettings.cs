using System;
using System.IO;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components.Settings;
using BoardX.Core;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed class ColumnSettings(BoardConfig config, Action<PointsColumns> pointsChanged, Action<bool> scoreChanged,
    Action<ScoreDetailsColumns> detailsChanged, Action<string> primaryChanged, Action<PrestigeSettings> prestigeChanged)
{
    [UIComponent("columns-modal")] private ModalView _modal = null!;
    [UIComponent("settings-title")] private TMP_Text _title = null!;
    [UIComponent("settings-close")] private Button _close = null!;
    [UIComponent("settings-tabs")] private RectTransform _tabs = null!;
    [UIComponent("general-tab")] private Button _generalTab = null!;
    [UIComponent("table-tab")] private Button _tableTab = null!;
    [UIComponent("player-tab")] private Button _playerTab = null!;
    [UIComponent("general-pane")] private ScrollView _general = null!;
    [UIComponent("table-pane")] private ScrollView _table = null!;
    [UIComponent("player-pane")] private ScrollView _player = null!;
    [UIComponent("experience-toggle")] private ToggleSetting _experience = null!;
    [UIComponent("details-prestige-toggle")] private ToggleSetting _detailsPrestige = null!;
    [UIComponent("primary-auto")] private Button _auto = null!;
    [UIComponent("primary-bl")] private Button _bl = null!;
    [UIComponent("primary-ss")] private Button _ss = null!;

    private (Button Button, SettingsScrollPane Pane)[] _panes = [];
    private int _selectedTab;
    private BoardIcons? _icons;

    internal bool IsShown => _modal != null && _modal.isShown;
    internal Action? Closed;

    internal void Show(GameObject parent, RectTransform table, Action<string> logFailure)
    {
        if (IsShown) return;
        try
        {
            if (_modal == null) Create(parent);
            UpdatePrimary();
            var modal = _modal ?? throw new InvalidOperationException("Settings modal is missing.");
            modal.Show(false, true, null);
            BoardModalBounds.GetBlocker(modal).gameObject.SetActive(false);
            UpdateBounds(table);
            var canvas = modal.GetComponent<Canvas>();
            foreach (var (_, pane) in _panes) pane.SetSorting(canvas);
        }
        catch (Exception error)
        {
            Hide();
            if (_modal != null) UnityEngine.Object.Destroy(_modal.gameObject);
            _modal = null!;
            logFailure(error.Message);
        }
    }

    private void Create(GameObject parent)
    {
        using var resource = typeof(ColumnSettings).Assembly.GetManifestResourceStream("BoardX.UI.ColumnSettings.bsml")
            ?? throw new InvalidOperationException("Column settings markup is missing.");
        using var reader = new StreamReader(resource);
        BSMLParser.Instance.Parse(reader.ReadToEnd(), parent, this);

        var root = (RectTransform)_modal.transform;
        var graphics = new BoardStyle.Graphics();
        var background = graphics.Panel(root, null, BoardStyle.Background, input: true);
        background.rectTransform.SetAsFirstSibling();
        Stretch(background.rectTransform, Vector2.zero, Vector2.zero);
        var templateBackground = root.Find("BG");
        if (templateBackground != null) templateBackground.gameObject.SetActive(false);

        TopBand(_title.rectTransform, 0, 2, 7, 3, -10, stretch: true);
        TopBand((RectTransform)_close.transform, 1, 2, 7, -8, -2);
        TopBand(_tabs, 0, 9, 6, 3, 0, stretch: true);

        var closeIcon = graphics.Panel((RectTransform)_close.transform, null, BoardStyle.Text);
        closeIcon.sprite = (_icons ??= new BoardIcons()).Get("close");
        closeIcon.preserveAspect = true;
        closeIcon.rectTransform.anchorMin = new Vector2(.28f, .29f);
        closeIcon.rectTransform.anchorMax = new Vector2(.72f, .71f);
        closeIcon.rectTransform.offsetMin = closeIcon.rectTransform.offsetMax = Vector2.zero;
        _panes = [(_generalTab, CreatePane(_general)), (_tableTab, CreatePane(_table)), (_playerTab, CreatePane(_player))];
        UpdatePrestigeControls();
        SelectTab(_selectedTab);
    }

    private static SettingsScrollPane CreatePane(ScrollView scroll)
    {
        Stretch((RectTransform)scroll.transform, new Vector2(2, 2), new Vector2(-2, -16));
        return scroll.gameObject.AddComponent<SettingsScrollPane>().Initialize(scroll);
    }

    private static void TopBand(RectTransform rect, float anchorX, float top, float height, float left, float right,
        bool stretch = false)
    {
        rect.anchorMin = new Vector2(anchorX, 1);
        rect.anchorMax = new Vector2(stretch ? 1 : anchorX, 1);
        rect.offsetMin = new Vector2(left, -top - height);
        rect.offsetMax = new Vector2(right, -top);
    }

    private static void Stretch(RectTransform rect, Vector2 min, Vector2 max)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = min;
        rect.offsetMax = max;
    }

    internal void UpdateBounds(RectTransform table)
    {
        if (!IsShown) return;
        BoardModalBounds.Fit((RectTransform)_modal.transform, table);
    }

    [UIAction("show-general")] private void ShowGeneral() => SelectTab(0);
    [UIAction("show-table")] private void ShowTable() => SelectTab(1);
    [UIAction("show-player")] private void ShowPlayer() => SelectTab(2);

    private void SelectTab(int index)
    {
        _selectedTab = index;
        for (var i = 0; i < _panes.Length; i++)
        {
            var (button, pane) = _panes[i];
            pane.gameObject.SetActive(i == index);
            MarkSelected(button, i == index);
        }
    }

    private static void MarkSelected(Button button, bool selected)
    {
        var label = button.GetComponentInChildren<TMP_Text>(true);
        label.color = selected ? BoardStyle.Accent : BoardStyle.Text;
        label.fontStyle = selected ? FontStyles.Bold : FontStyles.Normal;
    }

    [UIAction("primary-auto")] private void SelectAuto() => SelectPrimary("Auto");
    [UIAction("primary-bl")] private void SelectBeatLeader() => SelectPrimary("BL");
    [UIAction("primary-ss")] private void SelectScoreSaber() => SelectPrimary("SS");

    private void SelectPrimary(string choice)
    {
        primaryChanged(choice);
        UpdatePrimary();
    }

    private void UpdatePrimary()
    {
        MarkSelected(_auto, config.PrimaryLeaderboard == "Auto");
        MarkSelected(_bl, config.PrimaryLeaderboard == "BL");
        MarkSelected(_ss, config.PrimaryLeaderboard == "SS");
    }

    [UIAction("close-columns")]
    internal void Hide()
    {
        if (!IsShown) return;
        _modal.Hide(false, null);
        Closed?.Invoke();
    }

    internal void Dispose()
    {
        Hide();
        if (_modal != null) UnityEngine.Object.Destroy(_modal.gameObject);
        _modal = null!;
        _panes = [];
        _icons?.Dispose();
        _icons = null;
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
        | (config.ShowAvatar ? ScoreDetailsColumns.Avatar : ScoreDetailsColumns.None)
        | (config.ShowScoreModifiers ? ScoreDetailsColumns.Modifiers : ScoreDetailsColumns.None);

    internal PrestigeSettings Prestige => config.Prestige;

    private void UpdatePrestigeControls() =>
        _experience.Interactable = _detailsPrestige.Interactable = Prestige.ShowPrestige;

    [UIValue("prestige")]
    public bool ShowPrestige
    {
        get => config.ShowPrestige;
        set
        {
            if (config.ShowPrestige == value) return;
            config.ShowPrestige = value;
            UpdatePrestigeControls();
            prestigeChanged(Prestige);
        }
    }

    [UIValue("experience")]
    public bool ShowExperience
    {
        get => config.ShowExperienceBar;
        set
        {
            if (!config.ShowPrestige || config.ShowExperienceBar == value) return;
            config.ShowExperienceBar = value;
            prestigeChanged(Prestige);
        }
    }

    [UIValue("details-prestige")]
    public bool ShowDetailsPrestige
    {
        get => config.ShowScoreDetailsPrestige;
        set
        {
            if (!config.ShowPrestige || config.ShowScoreDetailsPrestige == value) return;
            config.ShowScoreDetailsPrestige = value;
            prestigeChanged(Prestige);
        }
    }

    [UIValue("estimate-points")]
    public bool EstimatePoints
    {
        get => config.EstimatePoints;
        set { if (config.EstimatePoints != value) { config.EstimatePoints = value; pointsChanged(Selection); } }
    }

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

    [UIValue("score-modifiers")]
    public bool ScoreModifiers
    {
        get => config.ShowScoreModifiers;
        set { if (config.ShowScoreModifiers != value) { config.ShowScoreModifiers = value; detailsChanged(Details); } }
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
