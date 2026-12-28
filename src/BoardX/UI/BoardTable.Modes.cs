using System;
using System.Collections.Generic;
using BoardX.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    internal Action<RankingModes>? ModesChanged;
    private RankingModes _modes = RankingModes.Default;
    private Button _contextButton = null!;
    private Button _realmButton = null!;
    private Button? _openModeButton;
    private RectTransform? _modeOverlay;
    private RectTransform _modePanel = null!;
    private readonly List<Button> _modeItems = new();
    private RankingModes[] _modeOptions = Array.Empty<RankingModes>();

    private void CreateModeControls()
    {
        _contextButton = CreateModeButton("BeatLeader context", BoardStyle.BeatLeaderPoints,
            () => ToggleModeMenu(_contextButton));
        _realmButton = CreateModeButton("ScoreSaber realm", BoardStyle.ScoreSaberPoints,
            () => ToggleModeMenu(_realmButton));
        SetModes(_modes);
    }

    private Button CreateModeButton(string name, Color color, Action clicked)
    {
        var button = CreateControl(name, null, clicked);
        var rect = (RectTransform)button.transform;
        var caption = rect.GetChild(0).GetComponent<TMP_Text>();
        caption.color = color;
        caption.rectTransform.offsetMin = new Vector2(.5f, 0);
        caption.rectTransform.offsetMax = new Vector2(-3, 0);
        var arrow = _graphics.Panel(rect, null, color);
        arrow.sprite = _icons.Get("next");
        arrow.preserveAspect = true;
        var icon = arrow.rectTransform;
        icon.anchorMin = icon.anchorMax = new Vector2(1, .5f);
        icon.anchoredPosition = new Vector2(-1.6f, 0);
        icon.sizeDelta = Vector2.one * 2;
        icon.localRotation = Quaternion.Euler(0, 0, -90);
        return button;
    }

    private void SetModes(RankingModes modes)
    {
        if (modes != _modes) CloseModeMenu();
        _modes = modes;
        _contextButton.transform.GetChild(0).GetComponent<TMP_Text>().text = "BL  " + modes.ContextName;
        _realmButton.transform.GetChild(0).GetComponent<TMP_Text>().text = "SS  " + modes.RealmName;
    }

    private void LayoutModeControls(float width)
    {
        const float gap = BoardStyle.Gap;
        var available = Mathf.Max(0, width - gap);
        var contextWidth = available * .62f;
        Place((RectTransform)_contextButton.transform, BoardStyle.Padding, BoardStyle.NavigationTop,
            contextWidth, BoardStyle.NavigationHeight);
        Place((RectTransform)_realmButton.transform, BoardStyle.Padding + contextWidth + gap,
            BoardStyle.NavigationTop, available - contextWidth, BoardStyle.NavigationHeight);
        LayoutModeMenu();
    }

    private void ToggleModeMenu(Button button)
    {
        var wasOpen = _openModeButton == button;
        CloseModeMenu();
        if (wasOpen) return;
        HideHint();
        if (_modeOverlay == null)
        {
            var backdrop = _graphics.Panel(_root, null, new Color(0, 0, 0, .35f), input: true);
            _modeOverlay = backdrop.rectTransform;
            _modeOverlay.name = "BoardX ranking menu";
            _modeOverlay.anchorMin = Vector2.zero;
            _modeOverlay.anchorMax = Vector2.one;
            _modeOverlay.offsetMin = _modeOverlay.offsetMax = Vector2.zero;
            var dismiss = backdrop.gameObject.AddComponent<Button>();
            dismiss.transition = Selectable.Transition.None;
            dismiss.targetGraphic = backdrop;
            dismiss.onClick.AddListener(CloseModeMenu);
            _modePanel = _graphics.Panel(_modeOverlay, _rounded, BoardStyle.Background).rectTransform;
            _modePanel.name = "BoardX ranking options";
        }

        _openModeButton = button;
        var context = button == _contextButton;
        _modeOptions = context ? _modes.ContextOptions() : _modes.RealmOptions();
        while (_modeItems.Count < _modeOptions.Length)
        {
            var index = _modeItems.Count;
            var item = CreateControl("Mode option", null, () => SelectMode(index), _modePanel);
            item.transition = Selectable.Transition.ColorTint;
            _modeItems.Add(item);
        }
        for (var i = 0; i < _modeItems.Count; i++)
        {
            var item = _modeItems[i];
            item.gameObject.SetActive(i < _modeOptions.Length);
            if (i >= _modeOptions.Length) continue;
            var mode = _modeOptions[i];
            var selected = mode == _modes;
            item.targetGraphic.color = selected ? BoardStyle.You : BoardStyle.Surface;
            var label = item.transform.GetChild(0).GetComponent<TMP_Text>();
            label.text = context ? mode.ContextName : mode.RealmName;
            label.color = selected ? (context ? BoardStyle.BeatLeaderPoints : BoardStyle.ScoreSaberPoints) : BoardStyle.Text;
        }

        LayoutModeMenu();
        _modeOverlay.gameObject.SetActive(true);
        _modeOverlay.SetAsLastSibling();
        _contextButton.transform.SetAsLastSibling();
        _realmButton.transform.SetAsLastSibling();
        button.transform.GetChild(1).localRotation = Quaternion.Euler(0, 0, 90);
    }

    private void LayoutModeMenu()
    {
        if (_openModeButton == null) return;
        var anchor = (RectTransform)_openModeButton.transform;
        const float gap = BoardStyle.Gap;
        const float step = BoardStyle.NavigationHeight + gap;
        var height = _modeOptions.Length * step + gap;
        Place(_modePanel, anchor.anchoredPosition.x - gap, BoardStyle.NavigationTop - height,
            anchor.rect.width + 2 * gap, height);
        for (var i = 0; i < _modeOptions.Length; i++)
            Place((RectTransform)_modeItems[i].transform, gap, gap + i * step, anchor.rect.width, BoardStyle.NavigationHeight);
    }

    private void SelectMode(int index)
    {
        var mode = _modeOptions[index];
        CloseModeMenu();
        if (mode != _modes) ModesChanged?.Invoke(mode);
    }

    internal void CloseModeMenu()
    {
        if (_openModeButton == null) return;
        _openModeButton.transform.GetChild(1).localRotation = Quaternion.Euler(0, 0, -90);
        _openModeButton = null;
        _modeOverlay!.gameObject.SetActive(false);
    }
}
