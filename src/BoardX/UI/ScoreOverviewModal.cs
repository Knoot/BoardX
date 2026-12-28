using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BoardX.Core;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BoardX.UI;

internal sealed partial class ScoreOverviewModal(BoardStyle.Graphics graphics, BoardIcons icons, BoardTable owner,
    Action<string>? debug, ReplayTabController? replay, ScoreAnalyticsService? analytics, Images.ImageService? images,
    Action closed) : IDisposable
{
    private static readonly string[] Tabs = { "Overview", "Technical", "Accuracy", "Grid", "Graph", "Replay" };
    private static readonly string[] Metrics = { "Date", "Headset", "Controllers", "Score", "Accuracy", "PP", "Pauses",
        "Bad cuts", "Misses", "Walls", "Bombs", "Modifiers" };
    private readonly List<HoverHint> _hints = new();
    private readonly List<(string Role, TMP_Text Text)> _labels = new();
    private readonly HashSet<TMP_Text> _pendingTypography = new();
    private readonly (TMP_Text Label, TMP_Text Value)[] _metrics = new (TMP_Text, TMP_Text)[Metrics.Length];

    [UIComponent("score-details")] private ModalView _modal = null!;
    private RectTransform? _outsideBlocker;
    private TMP_Text _name = null!;
    private TMP_Text _avatar = null!;
    private AvatarSlot? _avatarSlot;
    private TMP_Text _rank = null!;
    private PrestigeIcon? _prestige;
    private PrestigeService? _prestigeService;
    private PrestigeSettings _prestigeOptions;
    private Func<PlayerProfileSnapshot?>? _localProfile;
    private Func<SecondaryScore?>? _contextualProfile;
    private TMP_Text _total = null!;
    private Image _flag = null!;
    private HoverHint _flagHint = null!;
    private HoverHint _controllerHint = null!;
    private IconButton _follow = null!;
    private IconButton _hide = null!;
    private IconButton _profile = null!;
    private IconButton[] _socials = null!;
    private ScoreOverview? _current;
    private Coroutine? _renderingSnapshot;
    private bool _snapshotCaptured;

    internal bool IsShown => _modal != null && _modal.isShown;

    internal void Show(GameObject parent, ScoreOverview score, CountryFlags.Flag? flag, bool scoreSaberRanked,
        SecondaryRow? secondary, bool ownRow, BeatmapKey? key, Func<bool> current, PrestigeService? prestige, PrestigeSettings prestigeOptions,
        Func<PlayerProfileSnapshot?> localProfile, Func<SecondaryScore?> contextualProfile)
    {
        if (IsShown) return;
        if (_modal == null)
        {
            try { Create(parent); }
            catch { Dispose(); throw; }
        }
        _current = score;
        _scoreSaberRanked = scoreSaberRanked;
        _secondaryPoints = secondary;
        _playerFlag = flag;
        _playerHidden = owner.PlayerHidden(score.Provider, score.PlayerId);
        _allowPlayerActions = !ownRow && owner.CanChangePlayer(score);
        _prestigeService = prestige;
        _localProfile = localProfile;
        _contextualProfile = contextualProfile;
        _replayKey = key;
        _isCurrent = current;
        SelectTab(0);
        Assign(score);
        UpdatePpMetric();
        (_modal ?? throw new InvalidOperationException("Score Details modal is missing.")).Show(false, true, null);
        SetPrestige(prestigeOptions);
        UpdatePlayerAvatar(score);
        if (_allowPlayerActions && !_playerHidden) BeginFollowing(null);
        _outsideBlocker = BoardModalBounds.GetBlocker(_modal);
        var blockerCanvas = _outsideBlocker.GetComponent<Canvas>();
        blockerCanvas.sortingLayerID = _modal.GetComponent<Canvas>().sortingLayerID;
        UpdateBounds();
        ApplyPendingTypography();
        if (!_snapshotCaptured && debug != null && owner.isActiveAndEnabled)
        {
            try { _renderingSnapshot = owner.StartCoroutine(CaptureRendering()); }
            catch (Exception) { /* Diagnostics must not interrupt the modal. */ }
        }
    }

    private IEnumerator CaptureRendering()
    {
        yield return new WaitForEndOfFrame();
        _renderingSnapshot = null;
        if (!IsShown || _current == null || debug == null) yield break;
        _snapshotCaptured = true;
        try
        {
            foreach (var (role, text) in _labels)
                if (text.isActiveAndEnabled) BoardTable.DescribeText("Score Details " + role, text, debug);
        }
        catch (Exception) { /* Diagnostics must not interrupt the modal. */ }
    }

    private void Create(GameObject parent)
    {
        using var resource = typeof(ScoreOverviewModal).Assembly.GetManifestResourceStream("BoardX.UI.ScoreDetails.bsml")
            ?? throw new InvalidOperationException("Score Details markup is missing.");
        using var reader = new StreamReader(resource);
        BSMLParser.Instance.Parse(reader.ReadToEnd(), parent, this);
        _modal.blockerClickedEvent += Hide;
        var root = (RectTransform)_modal.transform;

        var background = graphics.Panel(root, null, BoardStyle.Background, input: true);
        BoardTable.Place(background.rectTransform, 0, 0, 78, 62);
        var header = graphics.Panel(root, null, BoardStyle.Surface);
        BoardTable.Place(header.rectTransform, 2, 2, 74, 17);
        _avatar = Label(root, "avatar placeholder", "", 4, 4, 11, 12, 5);
        _avatar.alignment = TextAlignmentOptions.Center;
        _avatar.color = BoardStyle.Accent;
        _avatarSlot = new AvatarSlot(graphics, icons, root, "details", _avatar);
        BoardTable.Place(_avatarSlot.Bounds, 4, 4.5f, 11, 11);
        _avatar.rectTransform.parent.SetAsLastSibling();
        _flag = graphics.Panel(root, null, Color.white, input: true);
        _flagHint = Hint(_flag.gameObject, "");
        _name = Label(root, "nickname", "", 17, 4, 39, 5, 4);
        _rank = Label(root, "global rank", "", 17, 10, 14, 4, 3);
        var prestige = graphics.Panel(root, null, Color.white);
        BoardTable.Place(prestige.rectTransform, 32, 10, 6, 4);
        _prestige = new PrestigeIcon(prestige);
        _total = Label(root, "total PP", "", 38, 10, 19, 4, 3);
        _total.color = BoardStyle.Accent;

        _follow = Button(root, "Follow / unfollow", ActionIcon(0), 57, 3, 5, Color.white);
        _hide = Button(root, "Hide player", ActionIcon(2), 63, 3, 5, Color.white);
        _follow.Button.onClick.AddListener(() => BeginFollowing(_following.HasValue ? !_following.Value : null));
        _hide.Button.onClick.AddListener(TogglePlayerHidden);
        _profile = Button(root, "Open profile", ActionIcon(3), 69, 3, 5, Color.white);
        _profile.Button.onClick.AddListener(() => { if (VerifyAction()) Open(_current?.ProfileLink()); });
        var brands = new[] { new Color32(29, 161, 242, 255), new Color32(145, 70, 255, 255), new Color32(255, 0, 0, 255) };
        _socials = new IconButton[3];
        var services = new[] { "Twitter", "Twitch", "YouTube" };
        for (var i = 0; i < services.Length; i++)
        {
            var index = i;
            _socials[i] = Button(root, services[i], ActionIcon(i + 4), 57 + 6 * i, 10, 5, brands[i]);
            _socials[i].Button.onClick.AddListener(() => { if (VerifyAction()) Open(Social(_current?.Profile?.Socials, index)); });
        }
        var overview = _overviewContent = Content(root, "Overview content");
        CreateReplayContent(root);

        for (var i = 0; i < Metrics.Length; i++)
        {
            var x = i < 6 ? 4 : 41;
            var y = 21 + i % 6 * 4.5f;
            var label = Label(overview, Metrics[i] + " label", Metrics[i], x, y, 13, 4, 2.6f);
            label.color = BoardStyle.Secondary;
            var value = Label(overview, Metrics[i] + " value", "", x + 13, y, 22, 4, 2.9f);
            _metrics[i] = (label, value);
        }
        var points = _metrics[5].Value;
        points.richText = true;
        points.enableAutoSizing = true;
        points.fontSizeMin = 1.5f;
        points.fontSizeMax = points.fontSize;
        _metrics[2].Value.raycastTarget = true;
        _controllerHint = Hint(_metrics[2].Value.gameObject, "");
        BindAnalyticsHover(_metrics[4].Value, 4);
        BindAnalyticsHover(_metrics[5].Value, 5);
        CreateAnalytics(root);

        for (var i = 0; i < Tabs.Length; i++)
        {
            var index = i;
            var tab = Button(root, Tabs[i], TabIcon(i), 4 + i * 12.4f, 51, 8, Color.white);
            _tabs[i] = tab;
            tab.SetAvailable(true);
            tab.Button.onClick.AddListener(() => { if (VerifyAction()) SelectTab(index); });
        }
    }

    private void AssignPlayerHeader(ScoreOverview score)
    {
        var bl = score.Provider == RatingProvider.BeatLeader;
        var profile = _playerHidden ? null : score.Profile;
        var name = _playerHidden ? "Hidden player" : score.Name;
        var flag = _playerHidden ? null : _playerFlag;
        SetText(_name, name ?? ScoreOverview.Missing);
        SetText(_avatar, string.IsNullOrWhiteSpace(name) ? ScoreOverview.Missing : StringInfo.GetNextTextElement(name!));
        _flag.sprite = flag?.Sprite;
        _flag.gameObject.SetActive(flag != null);
        _flagHint.text = flag?.Name ?? "";
        if (flag != null)
        {
            var (w, h) = CountryFlagCatalog.Fit(flag.Width, flag.Height, 5, 3);
            BoardTable.Place(_flag.rectTransform, 17 + (5 - w) / 2, 14 + (3 - h) / 2, w, h);
        }
        SetText(_rank, profile?.GlobalRank is { } rank ? "#" + Count(rank) : ScoreOverview.Missing);
        SetText(_total, profile?.TotalPp is { } total ? total.ToString("N2", CultureInfo.InvariantCulture) + " PP" : ScoreOverview.Missing);
        _rank.gameObject.SetActive(bl || profile?.GlobalRank.HasValue == true);
        _total.gameObject.SetActive(bl || profile?.TotalPp.HasValue == true);
        UpdatePlayerActionButtons();
        _profile.SetAvailable(!_playerHidden && score.ProfileLink() != null);
        for (var i = 0; i < _socials.Length; i++)
        {
            _socials[i].Button.gameObject.SetActive(bl);
            _socials[i].SetAvailable(bl && Social(profile?.Socials, i) != null);
        }
    }

    private void Assign(ScoreOverview score)
    {
        AssignPlayerHeader(score);
        var bl = score.Provider == RatingProvider.BeatLeader;
        var time = ScoreDisplay.ResultTime(score.Provider, score.Timeset);
        SetText(_metrics[0].Value, time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? ScoreOverview.Missing);
        SetText(_metrics[1].Value, score.Headset);
        SetText(_metrics[2].Value, score.Controllers);
        _controllerHint.text = !bl && score.Controllers.Contains(" / ", StringComparison.Ordinal)
            ? "Left controller / Right controller\n" + score.Controllers : score.Controllers;
        SetText(_metrics[3].Value, score.Score.ToString("N0", CultureInfo.InvariantCulture));
        UpdateAccuracyMetric();
        var split = score.Details.Analytics;
        _ppHint.text = split?.AccuracyPp is { } acc && split.PassPp is { } pass && split.TechPp is { } tech
            ? $"Accuracy PP {Format(acc)}\nPass PP {Format(pass)}\nTech PP {Format(tech)}" : "";
        SetMetric(6, Count(score.Details.Pauses), bl);
        SetMetric(7, Count(score.Details.BadCuts), true);
        SetMetric(8, Count(score.Details.MissedNotes), true);
        SetMetric(9, Count(score.Details.WallsHit), bl);
        SetMetric(10, Count(score.Details.BombCuts), bl);
        SetMetric(11, score.Modifiers == null ? ScoreOverview.Missing
            : string.IsNullOrWhiteSpace(score.Modifiers) ? "None" : score.Modifiers, true);
    }

    private void SetMetric(int index, string text, bool visible)
    {
        var (label, value) = _metrics[index];
        label.gameObject.SetActive(visible);
        value.gameObject.SetActive(visible);
        SetText(value, text);
    }

    internal void UpdatePoints(bool scoreSaberRanked, SecondaryRow? secondary)
    {
        if (_current != null)
        {
            _scoreSaberRanked = scoreSaberRanked;
            _secondaryPoints = secondary;
            UpdatePpMetric();
            if (IsShown) ApplyPendingTypography();
        }
    }

    internal void Hide()
    {
        var wasShown = IsShown;
        _prestige?.Clear();
        _localProfile = null;
        _contextualProfile = null;
        _avatarSlot?.Clear();
        ResetAnalytics();
        ResetPlayerActions();
        if (_replayVisible) SetReplayVisible(false);
        _isCurrent = null;
        _replayKey = null;
        if (_renderingSnapshot != null)
        {
            if (owner != null) owner.StopCoroutine(_renderingSnapshot);
            _renderingSnapshot = null;
        }
        if (_outsideBlocker != null) _outsideBlocker.gameObject.SetActive(false);
        _outsideBlocker = null;
        if (IsShown)
        {
            foreach (var hint in _hints)
                if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
            _modal.Hide(false, null);
        }
        _current = null;
        _secondaryPoints = null;
        if (wasShown) closed();
    }

    internal void SetPrestige(PrestigeSettings settings)
    {
        _prestigeOptions = settings;
        if (_playerHidden || !settings.DetailsVisible || _current is not { } score || _prestigeService is not { } service || !IsShown)
        {
            _prestige?.Clear();
            return;
        }
        _prestige?.Set(service, images,
            token => service.GetDetailsAsync(score, _localProfile?.Invoke(), _contextualProfile?.Invoke(), settings, token),
            () => IsShown && ReferenceEquals(_current, score) && _prestigeOptions.DetailsVisible && _isCurrent?.Invoke() == true, debug);
    }

    internal void UpdateBounds()
    {
        if (_outsideBlocker != null && owner.transform is RectTransform table)
            BoardModalBounds.Fit(_outsideBlocker, table);
    }

    public void Dispose()
    {
        Hide();
        if (_modal != null)
        {
            _modal.blockerClickedEvent -= Hide;
            Object.Destroy(_modal.gameObject);
        }
        _modal = null!;
        _hints.Clear();
        _labels.Clear();
        _pendingTypography.Clear();
    }

    private bool VerifyAction()
    {
        if (_isCurrent?.Invoke() == true) return true;
        Hide();
        owner.CheckPersonalInteraction();
        return false;
    }

    private static void Open(Uri? uri) { if (uri != null) Application.OpenURL(uri.AbsoluteUri); }

    private static Uri? Social(ScoreSocialLinks? links, int index) => index switch
    {
        0 => links?.Twitter, 1 => links?.Twitch, _ => links?.YouTube
    };

    private static string Count(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? ScoreOverview.Missing;

    private TMP_Text Label(RectTransform root, string role, string text, float x, float y, float w, float h, float size)
    {
        var bounds = new GameObject("Score Details text bounds", typeof(RectTransform), typeof(RectMask2D))
            { layer = root.gameObject.layer };
        var rect = (RectTransform)bounds.transform;
        rect.SetParent(root, false);
        BoardTable.Place(rect, x, y, w, h);
        var label = BoardTable.CreateText(rect, "");
        label.fontSize = size;
        BoardTable.Place(label.rectTransform, 0, 0, w, h);
        SetText(label, text);
        _labels.Add((role, label));
        return label;
    }

    private void SetText(TMP_Text label, string value)
    {
        if (label.text == value) return;
        label.text = value;
        _pendingTypography.Add(label);
    }

    // ModalView.Show activates the hierarchy synchronously, including TMP's Awake and OnEnable.
    private void ApplyPendingTypography() => _pendingTypography.RemoveWhere(ApplyTypography);

    private static bool ApplyTypography(TMP_Text label)
    {
        if (!label.isActiveAndEnabled) return false;
        label.margin = Vector4.zero;
        var height = label.GetPreferredValues(label.text, float.PositiveInfinity, float.PositiveInfinity).y;
        BoardTable.ApplyTextLineHeight(label, height, label.rectTransform.rect.height);
        label.ForceMeshUpdate();
        return true;
    }

    private HoverHint Hint(GameObject target, string label)
    {
        var hint = BeatSaberUI.DiContainer.InstantiateComponent<HoverHint>(target);
        hint.text = label;
        _hints.Add(hint);
        return hint;
    }

    private Sprite ActionIcon(int index) => icons.Tile("ScoreDetailsActions", index, new Rect(index * 64, 0, 64, 64));

    private Sprite TabIcon(int index) => icons.Tile("ScoreDetailsTabs", index, new Rect(index * 64, 0, 64, 64));

    private IconButton Button(RectTransform root, string name, Sprite? sprite, float x, float y, float size, Color color)
    {
        var surface = graphics.Panel(root, null, BoardStyle.Surface, input: true);
        surface.gameObject.name = "BoardX " + name;
        BoardTable.Place(surface.rectTransform, x, y, size, size);
        var button = surface.gameObject.AddComponent<Button>();
        button.targetGraphic = surface;
        button.transition = Selectable.Transition.None;
        var icon = graphics.Panel(surface.rectTransform, null, color);
        icon.sprite = sprite;
        icon.enabled = sprite != null;
        icon.preserveAspect = true;
        BoardTable.Place(icon.rectTransform, .6f, .6f, size - 1.2f, size - 1.2f);
        var hint = Hint(surface.gameObject, name);
        var control = new IconButton(button, icon, color, hint);
        control.SetAvailable(false);
        return control;
    }

    private sealed class IconButton(Button button, Image image, Color color, HoverHint hint)
    {
        internal readonly Button Button = button;
        internal readonly Image Icon = image;
        internal readonly HoverHint Hint = hint;
        internal void SetAvailable(bool enabled)
        {
            Button.interactable = enabled;
            Icon.color = new Color(color.r, color.g, color.b, enabled ? 1 : .33f);
        }
    }
}
