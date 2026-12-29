using System;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BoardX.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    private sealed partial class PlayerWindow
    {
        private enum FilterField { Song, Minimum, Maximum }
        private ProfileListOptions _filters, _historyOrder;
        private ProfileListOptions ActiveOrder => InHistory ? _historyOrder : _filters;
        private Button _sort = null!, _direction = null!, _song = null!, _min = null!, _max = null!, _reset = null!;
        private Image _sortArrow = null!;
        private Button _onlyReplays = null!, _accScoresButton = null!, _accAttemptsButton = null!;
        private TMP_Text _historyLabel = null!;
        private RectTransform? _sortMenu;
        private RectTransform _sortPanel = null!;
        private readonly Button[] _choices = new Button[(int)ProfileSort.Relevance + 1];
        private FilterField _field;
        [UIComponent("profile-keyboard")] private ModalKeyboard _keyboard = null!;

        private void CreateFilters()
        {
            const float y = 47.55f, h = 4.35f;
            _sort = Control("Date", 1, y, 17, h, OpenSortMenu);
            var arrow = _sortArrow = _table._graphics.Panel((RectTransform)_sort.transform, null, BoardStyle.Accent);
            arrow.sprite = _table._icons.Get("next");
            arrow.preserveAspect = true;
            Box(arrow.rectTransform, 14, 1.15f, 2, 2, 17);
            arrow.rectTransform.localRotation = Quaternion.Euler(0, 0, -90);
            Caption(_sort).rectTransform.offsetMax = new Vector2(-2.5f, 0);
            _direction = Control("Desc", 18.5f, y, 8, h, () =>
                ApplyOptions(ActiveOrder with { Ascending = !ActiveOrder.Ascending }));
            _song = Control("Search song", 27, y, 27, h, () => EditFilter(FilterField.Song));
            _min = Control("Min ★", 54.5f, y, 12.3f, h, () => EditFilter(FilterField.Minimum));
            _max = Control("Max ★", 67.3f, y, 12.3f, h, () => EditFilter(FilterField.Maximum));
            _onlyReplays = Control("Replays only", 54.5f, y, 25.1f, h, () =>
                ApplyOptions(ActiveOrder with { ReplaysOnly = !ActiveOrder.ReplaysOnly }));
            _reset = Control("Reset filters and sort", 80.1f, y, 4.9f, h, () => ApplyOptions(default), "close");
            _accScoresButton = Control("Scores", 27, y, 26, h, () => SwitchHistory(false));
            _accAttemptsButton = Control("Attempts", 53.5f, y, 26.1f, h, () => SwitchHistory(true));
            _historyLabel = Label("Attempt history", 27, y, 52.6f, h, 2.3f, TextAlignmentOptions.Center, BoardStyle.Secondary);
            _historyLabel.gameObject.SetActive(false);
        }

        private static TMP_Text Caption(Button button) => button.transform.GetChild(0).GetComponent<TMP_Text>();

        private bool AccPlays => IsAccSaber && (InHistory ? _accAttempts : _tab == ProfileList.Attempts);
        private string SortName(ProfileSort sort) => !IsAccSaber ? sort.ToString() : sort switch
        {
            ProfileSort.PP => "AP", ProfileSort.Stars => "Complexity", _ => sort.ToString()
        };

        private void UpdateFilters()
        {
            var options = ActiveOrder;
            var sort = options.SortFor(_tab);
            Caption(_sort).text = SortName(sort);
            _sort.interactable = !AccPlays;
            _sortArrow.gameObject.SetActive(!AccPlays);
            _direction.interactable = !IsScoreSaber || sort == ProfileSort.Date;
            Caption(_direction).text = !_direction.interactable ? "Desc" : IsScoreSaber || sort == ProfileSort.Relevance
                ? (options.Ascending ? "Oldest" : "Newest")
                : (options.Ascending ? "Asc" : "Desc");
            Selected(_direction, options.Ascending && _direction.interactable);
            if (!_direction.interactable) Caption(_direction).color = BoardStyle.Secondary;
            SetControl(_reset, options != default);
            var switching = IsAccSaber && InHistory;
            _accScoresButton.gameObject.SetActive(switching);
            _accAttemptsButton.gameObject.SetActive(switching);
            Selected(_accScoresButton, !_accAttempts);
            Selected(_accAttemptsButton, _accAttempts);
            _historyLabel.gameObject.SetActive(InHistory && !IsAccSaber || AccPlays && !InHistory);
            _historyLabel.text = AccPlays ? "All categories" : "Attempt history";
            _song.gameObject.SetActive(!InHistory && !AccPlays);
            var bounds = !InHistory && (!IsAccSaber && !IsScoreSaber || _tab == ProfileList.Missing);
            Box((RectTransform)_song.transform, 27, 47.55f, IsAccSaber && !bounds ? 52.6f : 27, 4.35f);
            _min.gameObject.SetActive(bounds);
            _max.gameObject.SetActive(bounds);
            _onlyReplays.gameObject.SetActive(IsScoreSaber);
            Selected(_onlyReplays, options.ReplaysOnly);
            Box(_historyLabel.rectTransform, 27, 47.55f, IsScoreSaber ? 27 : 52.6f, 4.35f);
            Caption(_song).text = _filters.Search ?? "Search song";
            Selected(_song, _filters.Search != null);
            Caption(_min).text = "Min " + ProfileListOptions.Stars(_filters.MinStars) + "★";
            Caption(_max).text = "Max " + ProfileListOptions.Stars(_filters.MaxStars) + "★";
            Selected(_min, _filters.MinStars.HasValue);
            Selected(_max, _filters.MaxStars.HasValue);
        }

        private void OpenSortMenu()
        {
            if (_id.Length == 0) return;
            if (_sortMenu == null)
            {
                var shade = _table._graphics.Panel(_root, null, new Color(0, 0, 0, .35f), input: true);
                _sortMenu = shade.rectTransform;
                _sortMenu.anchorMin = Vector2.zero;
                _sortMenu.anchorMax = Vector2.one;
                _sortMenu.offsetMin = _sortMenu.offsetMax = Vector2.zero;
                var dismiss = shade.gameObject.AddComponent<Button>();
                dismiss.targetGraphic = shade;
                dismiss.transition = Selectable.Transition.None;
                dismiss.onClick.AddListener(() => shade.gameObject.SetActive(false));
                _sortPanel = _table._graphics.Panel(_sortMenu, _table._rounded, BoardStyle.Background).rectTransform;
                for (var i = 0; i < _choices.Length; i++)
                {
                    var sort = (ProfileSort)i;
                    var button = _choices[i] = _table.CreateControl(sort.ToString(), null, () =>
                    {
                        shade.gameObject.SetActive(false);
                        ApplyOptions(ActiveOrder with { Sort = sort });
                    }, _sortMenu);
                    Box((RectTransform)button.transform, 1, 52.25f + i * 4.9f, 17, 4.65f);
                }
            }
            var count = (int)ActiveOrder.LastSortFor(IsScoreSaber || InHistory ? ProfileList.Current : _tab) + 1;
            if (IsAccSaber) count = InHistory ? 3 : 4;
            var visible = 0;
            for (var i = 0; i < _choices.Length; i++)
            {
                var item = _choices[i];
                var available = i < count && (_tab != ProfileList.Missing || (ProfileSort)i is ProfileSort.Date or ProfileSort.Stars);
                item.gameObject.SetActive(available);
                if (!available) continue;
                Caption(item).text = SortName((ProfileSort)i);
                Box((RectTransform)item.transform, 1, 52.25f + visible++ * 4.9f, 17, 4.65f);
                Selected(item, ActiveOrder.SortFor(_tab) == (ProfileSort)i);
            }
            Box(_sortPanel, .65f, 51.95f, 17.7f, visible * 4.9f + .35f);
            _sortMenu.SetAsLastSibling();
            _sortMenu.gameObject.SetActive(true);
        }

        private void EditFilter(FilterField field)
        {
            if (_id.Length == 0 || InHistory) return;
            try
            {
                if (_keyboard == null)
                    BSMLParser.Instance.Parse("""<modal-keyboard id="profile-keyboard" show-event="edit-profile-filter" on-enter="apply-profile-filter" click-off-closes="true" />""",
                        _root.gameObject, this);
                if (_keyboard == null) throw new InvalidOperationException("Missing profile keyboard.");
                _field = field;
                _keyboard.ModalView.Show(false, true, null);
                _keyboard.Keyboard.KeyboardText.richText = false;
                _keyboard.SetText(field switch
                {
                    FilterField.Minimum => ProfileListOptions.Stars(_filters.MinStars),
                    FilterField.Maximum => ProfileListOptions.Stars(_filters.MaxStars),
                    _ => _filters.Search ?? ""
                });
            }
            catch (Exception error)
            {
                CloseFilterControls();
                Log(error);
                _status.text = "Keyboard unavailable";
            }
        }

        [UIAction("apply-profile-filter")]
        private void ApplyFilter(string text)
        {
            if (!Visible || InHistory) return;
            if (_field == FilterField.Song)
                ApplyOptions(_filters.WithSearch(SafeName(text)));
            else if (_filters.TrySetStars(_field == FilterField.Minimum, text, out var next)) ApplyOptions(next);
            else _status.text = "Invalid stars · use a number with Min ≤ Max";
        }

        private void ApplyOptions(ProfileListOptions next)
        {
            if (_id.Length == 0) return;
            if (ActiveOrder == next)
            {
                if (_requestedPage == null && _rows[0].Play != null) _status.text = _pageSummary;
                return;
            }
            if (InHistory)
            {
                _historyOrder = next;
                _historyPage = 0;
                _attempts = null;
            }
            else
            {
                _filters = next;
                if (IsAccSaber) _pages[(int)_tab] = 0;
                else Array.Clear(_pages, 0, _pages.Length);
            }
            BeginList(filterChanged: true);
        }

        private void CloseFilterControls()
        {
            if (_sortMenu != null) _sortMenu.gameObject.SetActive(false);
            if (_keyboard != null && _keyboard.ModalView.isShown) _keyboard.ModalView.Hide(false, null);
        }
    }
}
