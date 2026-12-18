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
    private readonly Image[] _ratingSurfaces = new Image[3];
    private readonly Image[] _stars = new Image[3];
    private readonly Button[] _scopeButtons = new Button[3];
    private readonly Button[] _navigationButtons = new Button[5];
    private readonly List<HMUI.HoverHint> _controlHints = new(6);
    private Image _headerSurface = null!;
    private Image _backgroundSurface = null!;
    private Image _columnsSurface = null!;
    private Image _ownSurface = null!;
    private Image _footerSurface = null!;
    private Button _settingsButton = null!;
    private TMP_Text _title = null!;
    private TMP_Text _source = null!;
    private TMP_Text _pageNumber = null!;
    private Sprite? _rounded;

    internal Action? OpenSettings;
    internal Action? Refresh;
    internal Action<int>? PageAction;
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
        _columnsSurface = _graphics.Panel(root, _rounded, BoardStyle.Surface);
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
        for (var i = 0; i < _ratingSurfaces.Length; i++)
            _ratingSurfaces[i] = _graphics.Panel(root, _rounded, BoardStyle.Surface);
        CreateProfile(root);

        _title = CreateText(root, "BoardX");
        _title.fontStyle = FontStyles.Bold;
        _source = CreateText(root, "");
        _source.color = BoardStyle.Accent;
        _source.alignment = TextAlignmentOptions.MidlineRight;
        _settingsButton = CreateControl("Settings", "settings", () => OpenSettings?.Invoke());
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
        for (var i = 0; i < _scopeButtons.Length; i++)
        {
            var scope = (LeaderboardScope)i;
            _scopeButtons[i] = CreateControl(scope.ToString(), null, () => ScopeAction?.Invoke(scope));
        }
        for (var i = 0; i < _stars.Length; i++)
        {
            var icon = _stars[i] = _graphics.Panel(root, null, BoardStyle.Accent);
            icon.sprite = _icons.Get("star");
            icon.preserveAspect = true;
            icon.gameObject.SetActive(false);
        }
    }

    private Button CreateControl(string label, string? iconName, Action clicked)
    {
        var surface = _graphics.Panel(_root, _rounded, BoardStyle.Surface, input: true);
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

    internal void UpdateControls(RatingProvider provider, LeaderboardScope scope, int page, PageNavigation navigation)
    {
        if (_avatarPrimary != provider)
        {
            _avatarPrimary = provider;
            UpdateProfileIdentity();
        }
        _source.text = provider == RatingProvider.BeatLeader ? "BL" : "SS";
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

    private static void SetControl(Button button, bool enabled)
    {
        button.interactable = enabled;
        button.targetGraphic.color = enabled ? BoardStyle.Surface : BoardStyle.Alternate;
        button.transform.GetChild(0).GetComponent<Image>().color = enabled ? BoardStyle.Text : BoardStyle.Secondary;
    }

    private static Color32 RowBackground(int index) => index % 2 == 0 ? BoardStyle.Alternate : BoardStyle.Surface;

    private void LayoutChrome(float width, float columnY)
    {
        var pad = BoardStyle.Padding;
        var gap = BoardStyle.Gap;
        var surfaceWidth = width - 2 * pad;
        var controlWidth = BoardStyle.ControlWidth;
        Place(_headerSurface.rectTransform, pad, pad, surfaceWidth, BoardStyle.HeaderHeight);
        Place(_title.rectTransform, pad * 2, pad, surfaceWidth - 3 * controlWidth, BoardStyle.HeaderHeight);
        FitText(_title, BoardStyle.BodyFont);
        Place(_source.rectTransform, width - pad - controlWidth * 2 - gap, pad, controlWidth, BoardStyle.HeaderHeight);
        FitText(_source, BoardStyle.LabelFont);
        Place((RectTransform)_settingsButton.transform, width - pad - controlWidth, pad, controlWidth, BoardStyle.HeaderHeight);

        var infoY = pad + BoardStyle.HeaderHeight + gap;
        for (var i = 0; i < _scopeButtons.Length; i++)
            Place((RectTransform)_scopeButtons[i].transform, pad, infoY + i * (BoardStyle.ScopeButtonHeight + gap),
                BoardStyle.ScopeWidth, BoardStyle.ScopeButtonHeight);

        var ratingX = pad + BoardStyle.ScopeWidth + gap;
        LayoutProfile(ratingX, infoY, width - pad - ratingX);
        var ratingY = infoY + 2 * (BoardStyle.ScopeButtonHeight + gap);
        var cardWidth = (width - pad - ratingX - 2 * gap) / 3;
        for (var i = 0; i < _ratingSurfaces.Length; i++)
        {
            var x = ratingX + i * (cardWidth + gap);
            var iconSpace = i < _stars.Length ? BoardStyle.ControlWidth * .6f : 0f;
            Place(_ratingSurfaces[i].rectTransform, x, ratingY, cardWidth, BoardStyle.ScopeButtonHeight);
            Place(_ratingLabels[i].rectTransform, x + pad, ratingY, cardWidth - 2 * pad - iconSpace, BoardStyle.ScopeButtonHeight);
            FitText(_ratingLabels[i], BoardStyle.LabelFont);
            if (i < _stars.Length)
                Place(_stars[i].rectTransform, x + cardWidth - pad - iconSpace, ratingY + (BoardStyle.ScopeButtonHeight - iconSpace) / 2,
                    iconSpace, iconSpace);
        }

        Place(_columnsSurface.rectTransform, pad, columnY, surfaceWidth, BoardStyle.ColumnHeaderHeight);
        LayoutRows(width);
    }

    private void LayoutRows(float width)
    {
        const float pad = BoardStyle.Padding;
        const float gap = BoardStyle.Gap;
        const float rowHeight = BoardStyle.RowHeight;
        const float personalHeight = BoardStyle.YouHeight;
        const float controlWidth = BoardStyle.ControlWidth;
        var surfaceWidth = width - 2 * pad;
        var headerEnd = BoardStyle.TableHeaderTop + BoardStyle.ColumnHeaderHeight;
        var above = _personalRow.Placement == PersonalRowPlacement.Above;
        var below = _personalRow.Placement == PersonalRowPlacement.Below;
        var separation = _visibleRows > 0 ? gap : 0;
        var rowsY = headerEnd + (above ? personalHeight + separation : 0);
        var rowsEnd = rowsY + _visibleRows * rowHeight;
        var personalY = above ? headerEnd : rowsEnd + separation;
        var navigationY = (below ? personalY + personalHeight : rowsEnd) + gap;
        var footerY = navigationY + BoardStyle.NavigationHeight + gap;

        for (var i = 0; i < _rowSurfaces.Length; i++)
        {
            Place(_rowParents[i], 0, rowsY + i * rowHeight, width, rowHeight);
            Place(_rowSurfaces[i].rectTransform, pad, 0, surfaceWidth, rowHeight);
            _rowParents[i].gameObject.SetActive(i < _visibleRows);
        }
        Place(_rowParents[BoardStyle.RowCount], 0, personalY, width, personalHeight);
        Place(_ownSurface.rectTransform, pad, 0, surfaceWidth, personalHeight);
        _rowParents[BoardStyle.RowCount].gameObject.SetActive(_personalRow.Separate);
        Place(_backgroundSurface.rectTransform, 0, 0, width, footerY + BoardStyle.FooterHeight + pad);
        Place(_footerSurface.rectTransform, pad, footerY, surfaceWidth, BoardStyle.FooterHeight);
        Place(_status.rectTransform, pad + gap, footerY, surfaceWidth - gap, BoardStyle.FooterHeight);
        FitText(_status, BoardStyle.LabelFont);

        var step = controlWidth + gap;
        var numberWidth = 2 * controlWidth;
        var start = width - pad - step * 5 - numberWidth;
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
        _profilePrestigeIcon?.Clear();
        _overview?.Dispose();
        _flags?.Dispose();
        _icons.Dispose();
    }
}
