using TMPro;
using UnityEngine;

namespace BoardX.UI;

internal sealed partial class ScoreOverviewModal
{
    private RectTransform _overviewContent = null!;
    private RectTransform _replayContent = null!;
    private IconButton _overviewTab = null!, _replayTab = null!, _watch = null!, _save = null!;
    private readonly IconButton[] _options = new IconButton[4];
    private TMP_Text _watchLabel = null!, _replayStatus = null!;
    private BeatmapKey? _replayKey;
    private System.Func<bool>? _isCurrent;
    private bool _replayVisible;
    private static readonly string[] OptionLabels = { "Enable UI", "Load environment", "Load jump distance", "Ignore modifiers" };

    private static RectTransform Content(RectTransform root, string name)
    {
        var obj = new GameObject(name, typeof(RectTransform)) { layer = root.gameObject.layer };
        var rect = (RectTransform)obj.transform;
        rect.SetParent(root, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        return rect;
    }

    private void CreateReplayContent(RectTransform root)
    {
        _replayContent = Content(root, "Replay content");
        for (var i = 0; i < _options.Length; i++)
        {
            var index = i;
            _options[i] = Button(_replayContent, OptionLabels[i], ReplayIcon(i), 17 + i * 12, 22, 8, Color.white);
            _options[i].Button.onClick.AddListener(() => replay?.Toggle(index));
        }
        _watch = Button(_replayContent, "Watch replay", null, 26, 32, 22, Color.white);
        BoardTable.Place((RectTransform)_watch.Button.transform, 26, 32, 22, 7);
        _watchLabel = Label((RectTransform)_watch.Button.transform, "replay watch", "Watch replay", 0, 0, 22, 7, 3);
        _watchLabel.alignment = TextAlignmentOptions.Center;
        _watch.Button.onClick.AddListener(() => { if (replay != null) _ = replay.Act(false); });
        _save = Button(_replayContent, "Save replay", ReplayIcon(4), 51, 32, 7, Color.white);
        _save.Button.onClick.AddListener(() => { if (replay != null) _ = replay.Act(true); });
        _replayStatus = Label(_replayContent, "replay status", "", 4, 41, 70, 6, 2.8f);
        _replayStatus.alignment = TextAlignmentOptions.Center;
        _replayStatus.raycastTarget = true;
        Hint(_replayStatus.gameObject, "");
        _replayContent.gameObject.SetActive(false);
    }

    private Sprite ReplayIcon(int index) => icons.Tile("ScoreDetailsReplay", index, new Rect(index * 64, 0, 64, 64));

    private void SelectTab(bool showReplay)
    {
        if (showReplay == _replayVisible)
        {
            if (!showReplay) _overviewTab.Button.targetGraphic.color = BoardStyle.You;
            return;
        }
        foreach (var hint in _hints)
            if (hint != null) BeatSaberMarkupLanguage.BeatSaberUI.HoverHintController.HideHintInstant(hint);
        _replayVisible = showReplay;
        _overviewContent.gameObject.SetActive(!showReplay);
        _replayContent.gameObject.SetActive(showReplay);
        _overviewTab.Button.targetGraphic.color = showReplay ? BoardStyle.Surface : BoardStyle.You;
        _replayTab.Button.targetGraphic.color = showReplay ? BoardStyle.You : BoardStyle.Surface;
        if (replay != null)
        {
            if (showReplay && _current != null && _isCurrent != null)
            {
                replay.Changed += UpdateReplay;
                replay.Open(_current, _replayKey, _isCurrent);
            }
            else
            {
                replay.Changed -= UpdateReplay;
                replay.Close();
            }
        }
        if (showReplay) UpdateReplay();
        ApplyPendingTypography();
    }

    private void UpdateReplay()
    {
        if (!_replayVisible || !IsShown) return;
        if (replay?.Status == "Opened in Replay Manager") { Hide(); return; }
        var bl = _current?.Provider == BoardX.Core.RatingProvider.BeatLeader;
        var state = replay?.Options ?? default;
        for (var i = 0; i < _options.Length; i++)
        {
            var button = _options[i];
            button.Button.gameObject.SetActive(bl);
            var on = i switch { 0 => state.EnableUi, 1 => state.Environment, 2 => state.JumpDistance, _ => state.IgnoreModifiers };
            var error = replay?.SettingsError;
            button.SetAvailable(replay != null && error == null);
            button.Icon.color = error != null ? new Color(1, .39f, .39f, .5f) : on ? BoardStyle.Accent : BoardStyle.Secondary;
            button.Hint.text = error ?? OptionLabels[i];
        }

        var busy = replay?.Busy == true;
        var indexing = bl && replay?.Indexing == true;
        var watchError = replay == null ? "Replay services unavailable" : replay.WatchError;
        var watchCancel = replay?.CanCancelWatch == true;
        _watch.SetAvailable(watchCancel || !busy && !indexing && watchError == null);
        _watchLabel.color = watchError != null ? BoardStyle.Mistakes : _watch.Button.interactable ? BoardStyle.Text : BoardStyle.Secondary;
        SetText(_watchLabel, watchCancel ? "Cancel download" : "Watch replay");
        _watch.Hint.text = watchError ?? (indexing ? "Replay Manager is indexing" : _watchLabel.text);
        _save.Button.gameObject.SetActive(bl);
        var saveError = replay == null ? "Replay Manager unavailable" : replay.SaveError;
        var saveCancel = replay?.CanCancelSave == true;
        _save.SetAvailable(saveCancel || !busy && !indexing && saveError == null);
        var saved = replay?.Saved == true;
        var icon = saved ? ActionIcon(3) : ReplayIcon(4);
        if (_save.Icon.sprite != icon) _save.Icon.sprite = icon;
        if (saveError != null) _save.Icon.color = new Color(1, .39f, .39f, .5f);
        _save.Hint.text = saveCancel ? "Cancel download" : indexing ? "Replay Manager is indexing"
            : saveError ?? (saved ? "Open in Replay Manager" : busy ? "Saving replay or waiting for another action" : "Save replay");
        var status = replay?.Status;
        SetText(_replayStatus, !string.IsNullOrEmpty(status) ? status! : indexing ? "Replay Manager is indexing" : watchError ?? "");
        ApplyPendingTypography();
    }
}
