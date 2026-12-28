using System;
using System.Collections.Generic;
using BeatSaberMarkupLanguage;
using BoardX.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    private readonly BoardIcons _icons = new();
    private BoardStyle.Graphics _graphics = null!;
    private readonly Image[] _rowSurfaces = new Image[BoardStyle.RowCount];
    private Image _ratingSurface = null!;
    private TMP_Text _unrankedRating = null!;
    private readonly TMP_Text[] _ratingSeparators = new TMP_Text[2];
    private readonly Button[] _scopeButtons = new Button[3];
    private readonly Button[] _navigationButtons = new Button[5];
    private readonly List<HMUI.HoverHint> _controlHints = new(6);
    private Image _headerSurface = null!;
    private Image _backgroundSurface = null!;
    private Image _ownSurface = null!;
    private Image _footerSurface = null!;
    private Button _settingsButton = null!;
    private Button _leaderboardWebButton = null!;
    internal Func<Uri?>? LeaderboardWebLink;
    private Button _aroundYouButton = null!;
    private TMP_Text _title = null!;
    private TMP_Text _source = null!;
    private ProviderMenuButton _providerButton = null!;
    private HMUI.HoverHint _providerHint = null!;
    private RatingProvider _primary;
    internal Action<RatingProvider>? OpenProviderMenu;
    private TMP_Text _pageNumber = null!;
    private Sprite? _rounded;

    internal Action? OpenSettings;
    internal Action? Refresh;
    internal Action<int>? PageAction;
    internal Action? AroundYou;
    internal Action<LeaderboardScope>? ScopeAction;

    private void CreateChrome(RectTransform root)
    {
        var existing = root.GetComponent<Image>();
        if (existing != null)
        {
            _rounded = existing.sprite;
            existing.raycastTarget = false;
            existing.enabled = false;
        }
        _backgroundSurface = _graphics.Panel(root, _rounded, BoardStyle.Background);
        _headerSurface = _graphics.Panel(root, _rounded, BoardStyle.Surface);
        _footerSurface = _graphics.Panel(root, _rounded, BoardStyle.Surface);
        for (var i = 0; i < _rowParents.Length; i++)
        {
            var parent = new GameObject("BoardX score row", typeof(RectTransform)) { layer = root.gameObject.layer };
            var rect = (RectTransform)parent.transform;
            rect.SetParent(root, false);
            _rowParents[i] = rect;
            var click = parent.AddComponent<ScoreRowClick>();
            click.Table = this;
            click.Row = i == BoardStyle.RowCount ? -1 : i;
        }
        _ownSurface = _graphics.Panel(_rowParents[BoardStyle.RowCount], _rounded, BoardStyle.You);
        for (var i = 0; i < _rowSurfaces.Length; i++)
            _rowSurfaces[i] = _graphics.Panel(_rowParents[i], null, RowBackground(i));
        _ratingSurface = _graphics.Panel(root, _rounded, BoardStyle.Surface);
        _unrankedRating = CreateText(root, "Unranked");
        _unrankedRating.alignment = TextAlignmentOptions.Center;
        _unrankedRating.color = BoardStyle.Secondary;
        _unrankedRating.gameObject.SetActive(false);
        CreateProfile(root);

        _title = CreateText(root, "BoardX");
        _title.fontStyle = FontStyles.Bold;
        var providerSurface = _graphics.Panel(root, _rounded, BoardStyle.Alternate);
        providerSurface.gameObject.name = "BoardX Primary";
        _providerButton = providerSurface.gameObject.AddComponent<ProviderMenuButton>();
        _providerButton.targetGraphic = providerSurface;
        _providerButton.transition = Selectable.Transition.None;
        _providerButton.onClick.AddListener(() => OpenProviderMenu?.Invoke(_primary));
        _source = _providerButton.Caption = CreateText(providerSurface.rectTransform, "");
        _source.alignment = TextAlignmentOptions.MidlineRight;
        var externalLink = _providerButton.Icon = _graphics.Panel(providerSurface.rectTransform, null, BoardStyle.Text);
        externalLink.sprite = _icons.Get("external_link");
        externalLink.preserveAspect = true;
        _providerHint = BeatSaberUI.DiContainer.InstantiateComponent<HMUI.HoverHint>(providerSurface.gameObject);
        _controlHints.Add(_providerHint);
        _providerButton.Configure(BoardStyle.Accent, false);
        _providerHint.enabled = false;
        _settingsButton = CreateControl("Settings", "settings", () => OpenSettings?.Invoke());
        _columnDebugButton = CreateControl("Debug", null, ToggleColumnDebug);
        _leaderboardWebButton = CreateControl("Open leaderboard in browser", "globe", () =>
        {
            if (LeaderboardWebLink?.Invoke() is { } link) Application.OpenURL(link.AbsoluteUri);
        });
        SetLeaderboardWebAvailable(false);
        _pageNumber = CreateText(root, "");
        _pageNumber.alignment = TextAlignmentOptions.Center;
        var descriptions = new[] { "First page", "Previous page", "Next page", "Last page", "Refresh" };
        var icons = new[] { "first", "prev", "next", "last", "refresh" };
        for (var i = 0; i < _navigationButtons.Length; i++)
        {
            var action = i;
            _navigationButtons[i] = CreateControl(descriptions[i], icons[i], () =>
            {
                if (action == 4) Refresh?.Invoke();
                else PageAction?.Invoke(action);
            });
        }
        _aroundYouButton = CreateControl("Around You", "around-you", () => AroundYou?.Invoke());
        var aroundIcon = (RectTransform)_aroundYouButton.transform.GetChild(0);
        aroundIcon.anchorMin = Vector2.one * .1f;
        aroundIcon.anchorMax = Vector2.one * .9f;
        SetAroundYou(false);
        CreateModeControls();
        for (var i = 0; i < _scopeButtons.Length; i++)
        {
            var scope = (LeaderboardScope)i;
            _scopeButtons[i] = CreateControl(scope.ToString(), null, () => ScopeAction?.Invoke(scope));
        }
        for (var i = 0; i < _ratingSeparators.Length; i++)
        {
            var separator = _ratingSeparators[i] = CreateText(root, "/");
            separator.alignment = TextAlignmentOptions.Center;
            separator.color = BoardStyle.Secondary;
            separator.gameObject.SetActive(false);
        }
    }

    private Button CreateControl(string label, string? iconName, Action clicked, RectTransform? parent = null)
    {
        var surface = _graphics.Panel(parent ?? _root, _rounded, BoardStyle.Surface, input: true);
        surface.gameObject.name = "BoardX " + label;
        var button = surface.gameObject.AddComponent<Button>();
        button.targetGraphic = surface;
        button.transition = Selectable.Transition.None;
        button.onClick.AddListener(() => clicked());
        if (iconName != null)
        {
            var icon = _graphics.Panel(surface.rectTransform, null, BoardStyle.Text);
            icon.sprite = _icons.Get(iconName);
            icon.preserveAspect = true;
            icon.rectTransform.anchorMin = new Vector2(.27f, .22f);
            icon.rectTransform.anchorMax = new Vector2(.73f, .78f);
            icon.rectTransform.offsetMin = icon.rectTransform.offsetMax = Vector2.zero;
            var hint = BeatSaberUI.DiContainer.InstantiateComponent<HMUI.HoverHint>(surface.gameObject);
            hint.text = label;
            _controlHints.Add(hint);
        }
        else
        {
            var caption = CreateText(surface.rectTransform, label);
            caption.alignment = TextAlignmentOptions.Center;
            FitText(caption, BoardStyle.LabelFont);
            caption.rectTransform.anchorMin = Vector2.zero;
            caption.rectTransform.anchorMax = Vector2.one;
            caption.rectTransform.offsetMin = caption.rectTransform.offsetMax = Vector2.zero;
        }
        return button;
    }

    internal void UpdateControls(RatingProvider provider, LeaderboardScope scope, int page, PageNavigation navigation, bool providerMenuAvailable, RankingModes modes)
    {
        SetModes(modes);
        if (_avatarPrimary != provider)
        {
            _avatarPrimary = provider;
            UpdateProfileIdentity();
        }
        _primary = provider;
        _source.text = provider == RatingProvider.BeatLeader ? "BL" : "SS";
        _source.alignment = providerMenuAvailable ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineRight;
        _providerButton.Configure(BoardStyle.Points(provider), providerMenuAvailable);
        SetHint(_providerHint, providerMenuAvailable
            ? (provider == RatingProvider.BeatLeader ? "BeatLeader Menu" : "ScoreSaber Menu") : "");
        _pageNumber.text = navigation.TotalPages == 0 ? "—" : page + (navigation.TotalPages is int total ? " / " + total : "");
        SetControl(_navigationButtons[0], navigation.First.HasValue);
        SetControl(_navigationButtons[1], navigation.Previous.HasValue);
        SetControl(_navigationButtons[2], navigation.Next.HasValue);
        SetControl(_navigationButtons[3], navigation.Last.HasValue);
        for (var i = 0; i < _scopeButtons.Length; i++)
        {
            var button = _scopeButtons[i];
            var caption = button.transform.GetChild(0).GetComponent<TMP_Text>();
            if (i == (int)LeaderboardScope.Following)
                caption.text = provider == RatingProvider.BeatLeader ? "Following" : "Friends";
            button.interactable = true;
            button.targetGraphic.color = i == (int)scope ? BoardStyle.You : BoardStyle.Surface;
            caption.color = BoardStyle.Text;
        }
    }

    internal void SetLeaderboardWebAvailable(bool available) => SetControl(_leaderboardWebButton, available);

    private static void SetControl(Button button, bool enabled)
    {
        button.interactable = enabled;
        button.targetGraphic.color = enabled ? BoardStyle.Surface : BoardStyle.Alternate;
        button.transform.GetChild(0).GetComponent<Image>().color = enabled ? BoardStyle.Text : BoardStyle.Secondary;
    }

    internal void SetAroundYou(bool enabled)
    {
        SetControl(_aroundYouButton, enabled);
    }

    private static Color32 RowBackground(int index) => index % 2 == 0 ? BoardStyle.Alternate : BoardStyle.Surface;

    private void LayoutChrome(float width)
    {
        var pad = BoardStyle.Padding;
        var gap = BoardStyle.Gap;
        var surfaceWidth = width - 2 * pad;
        var controlWidth = BoardStyle.ControlWidth;
        Place(_headerSurface.rectTransform, pad, pad, surfaceWidth, BoardStyle.HeaderHeight);
        Place(_title.rectTransform, pad * 2, pad, Mathf.Max(0, surfaceWidth - 4 * controlWidth - 4 * gap), BoardStyle.HeaderHeight);
        FitText(_title, BoardStyle.BodyFont);
        Place((RectTransform)_providerButton.transform, width - pad - controlWidth * 2 - gap, pad, controlWidth, BoardStyle.HeaderHeight);
        Place(_source.rectTransform, 0, 0, controlWidth, BoardStyle.HeaderHeight);
        Place(_providerButton.Icon.rectTransform, controlWidth - 1.15f, .2f, .95f, .95f);
        FitText(_source, BoardStyle.LabelFont);
        Place((RectTransform)_settingsButton.transform, width - pad - controlWidth, pad, controlWidth, BoardStyle.HeaderHeight);
        Place((RectTransform)_columnDebugButton.transform, width - pad - 3 * controlWidth - 2 * gap, pad,
            controlWidth, BoardStyle.HeaderHeight);

        Place((RectTransform)_leaderboardWebButton.transform, width - pad - 4 * controlWidth - 3 * gap, pad,
            controlWidth, BoardStyle.HeaderHeight);

        var infoY = pad + BoardStyle.HeaderHeight + gap;
        for (var i = 0; i < _scopeButtons.Length; i++)
            Place((RectTransform)_scopeButtons[i].transform, pad, infoY + i * (BoardStyle.ScopeButtonHeight + gap),
                BoardStyle.ScopeWidth, BoardStyle.ScopeButtonHeight);

        var ratingX = pad + BoardStyle.ScopeWidth + gap;
        LayoutProfile(ratingX, infoY, width - pad - ratingX);
        var ratingY = infoY + BoardStyle.ProfileHeight + gap;
        var ratingWidth = Mathf.Max(0, width - pad - ratingX);
        Place(_ratingSurface.rectTransform, ratingX, ratingY, ratingWidth, BoardStyle.MapRatingHeight);
        LayoutRatingRow();

        LayoutRows(width);
    }

    private void LayoutRatingRow()
    {
        var visibleCount = 0;
        foreach (var label in _ratingLabels)
        {
            var visible = !string.IsNullOrEmpty(label.text);
            label.gameObject.SetActive(visible);
            if (visible) visibleCount++;
        }

        var surface = _ratingSurface.rectTransform;
        var width = surface.rect.width;
        var height = BoardStyle.MapRatingHeight;
        var y = -surface.anchoredPosition.y;
        var left = surface.anchoredPosition.x;
        _unrankedRating.gameObject.SetActive(_beatLeaderMap != null && visibleCount == 0);
        Place(_unrankedRating.rectTransform, left, y, width, height);
        FitText(_unrankedRating, BoardStyle.BodyFont);

        var labelWidths = 0f;
        foreach (var label in _ratingLabels)
        {
            if (!label.gameObject.activeSelf) continue;
            FitText(label, BoardStyle.BodyFont);
            labelWidths += MeasureText(label, label.text).x + BoardStyle.Gap;
        }
        var separatorWidth = Mathf.Min(BoardStyle.ControlWidth / 2, width / 5);
        var separatorsWidth = Mathf.Max(0, visibleCount - 1) * separatorWidth;
        var textWidth = Mathf.Min(labelWidths, Mathf.Max(0, width - separatorsWidth));
        var scale = labelWidths > 0 ? textWidth / labelWidths : 1;
        var x = left + (width - textWidth - separatorsWidth) / 2;
        var separatorIndex = 0;
        foreach (var label in _ratingLabels)
        {
            if (!label.gameObject.activeSelf) continue;
            if (separatorIndex > 0)
            {
                var separator = _ratingSeparators[separatorIndex - 1];
                Place(separator.rectTransform, x, y, separatorWidth, height);
                FitText(separator, BoardStyle.BodyFont);
                x += separatorWidth;
            }
            var labelWidth = (MeasureText(label, label.text).x + BoardStyle.Gap) * scale;
            Place(label.rectTransform, x, y, labelWidth, height);
            x += labelWidth;
            separatorIndex++;
        }
        for (var i = 0; i < _ratingSeparators.Length; i++)
            _ratingSeparators[i].gameObject.SetActive(i + 1 < visibleCount);
    }

    private void LayoutRows(float width)
    {
        const float pad = BoardStyle.Padding;
        const float gap = BoardStyle.Gap;
        const float rowHeight = BoardStyle.RowHeight;
        const float personalHeight = BoardStyle.YouHeight;
        const float controlWidth = BoardStyle.ControlWidth;
        var surfaceWidth = width - 2 * pad;
        var above = _personalRow.Placement == PersonalRowPlacement.Above;
        var rowsY = BoardStyle.RowsTop(above);
        var personalY = BoardStyle.YouTop(above);
        const float navigationY = BoardStyle.NavigationTop;
        const float footerY = BoardStyle.FooterTop;

        for (var i = 0; i < _rowSurfaces.Length; i++)
        {
            Place(_rowParents[i], 0, rowsY + i * rowHeight, width, rowHeight);
            Place(_rowSurfaces[i].rectTransform, pad, 0, surfaceWidth, rowHeight);
        }
        Place(_rowParents[BoardStyle.RowCount], 0, personalY, width, personalHeight);
        Place(_ownSurface.rectTransform, pad, 0, surfaceWidth, personalHeight);
        Place(_backgroundSurface.rectTransform, 0, 0, width, BoardStyle.ContentHeight);
        Place(_footerSurface.rectTransform, pad, footerY, surfaceWidth, BoardStyle.FooterHeight);
        Place(_status.rectTransform, pad + gap, footerY, surfaceWidth - gap, BoardStyle.FooterHeight);
        FitText(_status, BoardStyle.LabelFont);

        var step = controlWidth + gap;
        var numberWidth = 2 * controlWidth;
        var start = width - pad - step * 5 - numberWidth;
        const float aroundSize = BoardStyle.NavigationHeight;
        LayoutModeControls(start - gap - aroundSize - gap - pad);
        Place((RectTransform)_aroundYouButton.transform, start - gap - aroundSize, navigationY,
            aroundSize, aroundSize);
        Place((RectTransform)_navigationButtons[0].transform, start, navigationY, controlWidth, BoardStyle.NavigationHeight);
        Place((RectTransform)_navigationButtons[1].transform, start + step, navigationY, controlWidth, BoardStyle.NavigationHeight);
        Place(_pageNumber.rectTransform, start + step * 2, navigationY, numberWidth, BoardStyle.NavigationHeight);
        FitText(_pageNumber, BoardStyle.LabelFont);
        for (var i = 2; i < _navigationButtons.Length; i++)
            Place((RectTransform)_navigationButtons[i].transform, start + step * i + numberWidth, navigationY,
                controlWidth, BoardStyle.NavigationHeight);
    }

    private void OnDestroy()
    {
        SetMyReplayActive(false);
        ClosePlayerWindow();
        if (_columnDebugPanel != null) Destroy(_columnDebugPanel.gameObject);
        _profilePrestigeIcon?.Clear();
        _overview?.Dispose();
        _flags?.Dispose();
        _icons.Dispose();
    }
}
