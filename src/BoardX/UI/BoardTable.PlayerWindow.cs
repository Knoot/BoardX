using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static BoardX.Core.BeatLeaderProfileData;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    internal PlayerProfileBrowser? ProfileBrowser;
    internal Func<string, BeatmapLevel?>? ProfileLevel;
    internal Func<bool>? ProfileBoardVisible;
    private PlayerWindow? _playerWindow;
    internal ReplayPageReturn? PendingProfileReturn;

    internal ProfileReplayState? CaptureReplayProfile(ScoreOverview score) => _playerWindow?.Capture(score);

    internal void RestoreReplayProfile(LeaderboardQuery? query, string owner)
    {
        var pending = PendingProfileReturn;
        PendingProfileReturn = null;
        if (pending?.TakeProfile(query, owner) is not { } saved || LocalReplayPlayer?.Invoke() != owner
            || _profileProgressOwner != owner || _modes != saved.Board.Map.Modes) return;
        OpenPlayerWindow(saved);
    }

    private void BindPlayerWindow(Graphic graphic)
    {
        graphic.raycastTarget = true;
        var button = graphic.gameObject.AddComponent<Button>();
        button.targetGraphic = graphic;
        button.transition = Selectable.Transition.None;
        button.onClick.AddListener(() => OpenPlayerWindow());
    }

    private void OpenPlayerWindow(ProfileReplayState? saved = null)
    {
        PendingProfileReturn = null;
        if (ProfileBrowser == null || _playerWindow?.Visible == true || _overview?.IsShown == true) return;
        HideHint();
        CloseModeMenu();
        CloseColumnDebug();
        Replay?.Close(MyReplay);
        _playerWindow ??= new PlayerWindow(this, ProfileBrowser);
        _playerWindow.Open(saved);
    }

    // Native song refresh temporarily dismisses the detail panel. Explicit closes still cancel.
    internal void ClosePlayerWindowForSelection()
    {
        if (_playerWindow?.RestoringSelection != true) ClosePlayerWindow();
    }

    internal void ClosePlayerWindow()
    {
        if (_playerWindow?.Visible != true) return;
        _playerWindow.Close();
        UpdateMyReplay();
    }

    private sealed partial class PlayerWindow
    {
        private static readonly CultureInfo Format = CultureInfo.InvariantCulture;
        private static readonly Color32 Purple = BoardStyle.BeatLeaderPoints;
        private readonly BoardTable _table;
        private readonly Button _blButton, _ssButton, _asButton;
        private readonly TMP_Text _pointsTitle, _rightTitle, _rightCaption;
        private readonly TMP_Text _plusOne;
        private RatingProvider _provider;
        private bool IsScoreSaber => _provider == RatingProvider.ScoreSaber;
        private readonly string?[] _rankStatus = new string?[3];
        private readonly PlayerProfileBrowser _browser;
        private readonly RectTransform _root;
        private readonly TMP_Text _context, _status, _pageText, _country;
        private readonly TMP_Text[,] _ranks = new TMP_Text[10, 4];
        private readonly TMP_Text[] _messages = new TMP_Text[2];
        private readonly Image[] _rankSurfaces = new Image[10];
        private readonly Button[] _rankButtons = new Button[2], _tabs = new Button[4], _navigation = new Button[4];
        private readonly ScoreAnalyticsPlot[] _graphs = new ScoreAnalyticsPlot[2];
        private readonly TMP_Text[] _numbers = new TMP_Text[2], _change = new TMP_Text[2], _dates = new TMP_Text[2];
        private readonly TMP_Text[] _start = new TMP_Text[2];
        private CancellationTokenSource? _life;
        private string _id = "";
        private RankingModes _modes = RankingModes.Default;
        private PlayerProfileSnapshot? _profile;
        private ProfileTrend? _trend;
        private MiniRankings? _mini;
        private bool _global;
        private string _rankingStatus = "";
        internal bool Visible => _life != null;

        // Normalise horizontal coordinates to the actual results lane. Keep the vertical units of BoardStyle.
        private static void Box(RectTransform rect, float x, float y, float w, float h, float parentWidth = BoardStyle.DefaultWidth)
        {
            rect.anchorMin = new Vector2(x / parentWidth, 1);
            rect.anchorMax = new Vector2((x + w) / parentWidth, 1);
            rect.offsetMin = new Vector2(0, -y - h);
            rect.offsetMax = new Vector2(0, -y);
        }

        private Image Panel(float x, float y, float w, float h, Color color)
        {
            var surface = _table._graphics.Panel(_root, _table._rounded, color);
            Box(surface.rectTransform, x, y, w, h);
            return surface;
        }

        private TMP_Text Label(string value, float x, float y, float w, float h, float size = 2.3f,
            TextAlignmentOptions align = TextAlignmentOptions.MidlineLeft, Color? color = null)
        {
            var label = CreateText(_root, value);
            label.alignment = align;
            label.color = color ?? BoardStyle.Text;
            Box(label.rectTransform, x, y, w, h);
            FitText(label, size);
            return label;
        }

        private Button Control(string label, float x, float y, float w, float h, Action click, string? icon = null)
        {
            var button = _table.CreateControl(label, icon, click, _root);
            Box((RectTransform)button.transform, x, y, w, h);
            return button;
        }

        private static void Selected(Button button, bool selected)
        {
            button.targetGraphic.color = selected ? BoardStyle.You : BoardStyle.Surface;
            button.transform.GetChild(0).GetComponent<TMP_Text>().color = selected ? BoardStyle.Accent : BoardStyle.Text;
        }

        internal PlayerWindow(BoardTable table, PlayerProfileBrowser browser)
        {
            _table = table;
            _browser = browser;
            var cover = table._graphics.Panel(table._root, null, BoardStyle.Background, input: true);
            _root = cover.rectTransform;
            _root.name = "BoardX player profile";
            _root.anchorMin = Vector2.zero;
            _root.anchorMax = Vector2.one;
            _root.offsetMin = _root.offsetMax = Vector2.zero;

            Label("BoardX", 2, .65f, 11, 4.8f, 3.1f).fontStyle = FontStyles.Bold;
            _context = Label("", 14, .65f, 17, 4.8f, 2.2f, color: BoardStyle.Secondary);
            _blButton = Control("BL", 32, .65f, 7, 4.8f, () => SwitchProvider(RatingProvider.BeatLeader));
            _ssButton = Control("SS", 39.5f, .65f, 7, 4.8f, () => SwitchProvider(RatingProvider.ScoreSaber));
            _asButton = Control("AS", 47, .65f, 7, 4.8f, () => SwitchProvider(RatingProvider.AccSaberReloaded));
            _plusOne = Label("", 55, .65f, 24.5f, 4.8f, 2.2f, TextAlignmentOptions.Center, BoardStyle.ScoreSaberPoints);
            Control("Close profile", 80.5f, .8f, 4.5f, 4.5f, table.ClosePlayerWindow, "close");
            _pointsTitle = null!;
            for (var i = 0; i < 2; i++)
            {
                var x = 1 + i * 42.4f;
                var tint = i == 0 ? Purple : BoardStyle.Accent;
                var panel = Panel(x, 6.1f, 41.6f, 15.7f, BoardStyle.Surface);
                var title = Label(i == 0 ? "Total PP" : "Global rank", x+1.3f, 6.15f, 23, 2.9f, color: BoardStyle.Secondary);
                if (i == 0) _pointsTitle = title;
                Label("30 days", x+29, 6.15f, 11.3f, 2.9f, 2, TextAlignmentOptions.MidlineRight, BoardStyle.Secondary);
                _numbers[i] = Label("", x+1.3f, 9.05f, 18, 3.95f, 3.65f);
                _numbers[i].fontStyle = FontStyles.Bold;
                _change[i] = Label("", x+19.5f, 9.05f, 21, 3.95f, 2.2f);
                _start[i] = Label("", x+1.3f, 19.2f, 11, 2.5f, 1.9f, color: BoardStyle.Secondary);
                _dates[i] = Label("", x+12, 19.2f, 18, 2.5f, 2, TextAlignmentOptions.Center);
                Label("Today", x+30, 19.2f, 10.3f, 2.5f, 1.9f, TextAlignmentOptions.MidlineRight, BoardStyle.Secondary);
                var obj = new GameObject("BoardX daily profile", typeof(RectTransform), typeof(CanvasRenderer), typeof(ScoreAnalyticsPlot))
                    { layer = _root.gameObject.layer };
                var graph = _graphs[i] = obj.GetComponent<ScoreAnalyticsPlot>();
                graph.rectTransform.SetParent(_root, false);
                Box(graph.rectTransform, x+1.4f, 13, 38.8f, 6.2f);
                graph.material = panel.material;
                graph.color = tint;
                graph.DayChanged = ReadDay;
                var cursor = table._graphics.Panel(graph.rectTransform, null, BoardStyle.Secondary);
                cursor.rectTransform.pivot = new Vector2(.5f, .5f);
                cursor.rectTransform.anchorMin = new Vector2(0, 0);
                cursor.rectTransform.anchorMax = new Vector2(0, 1);
                cursor.rectTransform.sizeDelta = new Vector2(.13f, 0);
                cursor.gameObject.SetActive(false);
                graph.Cursor = cursor.rectTransform;

                Panel(x, 22.35f, 41.6f, 19.95f, BoardStyle.Alternate);
                for (var r = 0; r < 5; ++r)
                {
                    var row = i * 5 + r;
                    var y = 26.2f + r * 3.2f;
                    _rankSurfaces[row] = Panel(x, y, 41.6f, 3.2f, BoardStyle.Surface);
                    _ranks[row,0] = Label("", x+.65f, y, 6.8f, 3.2f, 2.15f, color: BoardStyle.Secondary);
                    _ranks[row,1] = Label("", x+7.8f, y, 14.1f, 3.2f, 2.35f);
                    _ranks[row,2] = Label("", x+22.1f, y, 10, 3.2f, 2.25f, TextAlignmentOptions.MidlineRight, Purple);
                    _ranks[row,3] = Label("", x+32.55f, y, 8.4f, 3.2f, 2, TextAlignmentOptions.MidlineRight);
                }
                _messages[i] = Label("", x+1, 31, 39.6f, 5, 2.3f, TextAlignmentOptions.Center, BoardStyle.Secondary);
            }
            _rankButtons[0] = Control("Country", 1.3f, 22.45f, 12, 3.6f, () => SetRanking(false));
            _rankButtons[1] = Control("Global", 13.6f, 22.45f, 11, 3.6f, () => SetRanking(true));
            _country = Label("", 25, 22.35f, 16.5f, 3.8f, 2, TextAlignmentOptions.MidlineRight, BoardStyle.Secondary);
            _rightTitle = Label("Friends", 44.4f, 22.35f, 15, 3.8f, 2.4f);
            _rightCaption = Label("Global rank · PP", 59, 22.35f, 25, 3.8f, 2, TextAlignmentOptions.MidlineRight, BoardStyle.Secondary);
            BindCategories();
            var names = new[] { "All Scores", "Ranked", "Attempts", "Current" };
            for (var i = 0; i < _tabs.Length; i++)
            {
                var index = i;
                _tabs[i] = Control(names[i], 1 + i * 21.15f, 42.85f, 20.55f, 4.2f, () => SelectTab(TabAt(index)));
            }
            CreateFilters();
            CreateRows();
            _status = Label("", 1.8f, 83.9f, 50, 4.45f, 2.2f, color: BoardStyle.Secondary);
            _pageText = Label("", 63.7f, 83.9f, 10, 4.45f, 2.3f, TextAlignmentOptions.Center);
            var icons = new[] { "first", "prev", "next", "last" };
            for (var i = 0; i < 4; i++)
            {
                var index = i;
                _navigation[i] = Control(icons[i] + " page", 52.5f + 5.55f*i + (i >= 2 ? 10.6f : 0), 83.9f, 5.1f, 4.45f,
                    () => Navigate(index), icons[i]);
            }
            _root.gameObject.SetActive(false);
        }

        private LeaderboardQuery? _origin;

        internal ProfileReplayState? Capture(ScoreOverview score)
        {
            if (!Visible || _origin == null || (!IsAccSaber && score.Provider != _provider) || _id != score.PlayerId || _history == null
                || !_history.Map.Equals(score.Map)) return null;
            return new(_origin, _id, _global, _tab, _pages, _history, _historyPage, _filters, _historyOrder, _provider, _category, _accAttempts);
        }

        internal void Open(ProfileReplayState? saved)
        {
            // A map download can temporarily clear the table before the replay handoff.
            _origin = _table.MyReplayQuery?.Invoke();
            _modes = _table._modes;
            _id = _table._profileProgressOwner ?? _table.LocalReplayPlayer?.Invoke() ?? "";
            _root.SetAsLastSibling();
            _root.gameObject.SetActive(true);
            _category = saved?.Category ?? AccCategory.Overall;
            ShowProvider(saved?.Provider ?? RatingProvider.BeatLeader, saved);
        }

        private void SwitchProvider(RatingProvider provider)
        {
            if (_provider == provider || _downloadingMap || _pendingReplay || _table.Replay?.Busy == true) return;
            StopProvider();
            ShowProvider(provider, null);
        }

        private void ShowProvider(RatingProvider provider, ProfileReplayState? saved, ProfileList? keepTab = null)
        {
            _life = new CancellationTokenSource();
            _provider = provider;
            _context.text = IsAccSaber ? _category.ToString() : IsScoreSaber ? _modes.RealmName : _modes.ContextName;
            _pointsTitle.text = IsAccSaber ? "Total AP" : "Total PP";
            _rightTitle.text = IsAccSaber ? "Category" : "Friends";
            _rightCaption.text = IsAccSaber ? "Select category" : "Global rank · PP";
            _accSummary = null;
            _skills = null;
            _accAttempts = saved?.AccAttempts ?? false;
            if (IsAccSaber && keepTab == null) _accOrders = new ProfileListOptions[_pages.Length];
            _plusOne.color = BoardStyle.Points(provider);
            for (var i = 6; i < 10; i++) _rankSurfaces[i].raycastTarget = IsAccSaber;
            _plusOne.text = "";
            Selected(_blButton, provider == RatingProvider.BeatLeader);
            Selected(_asButton, IsAccSaber);
            Caption(_asButton).color = BoardStyle.AccSaberPoints;
            Selected(_ssButton, IsScoreSaber);
            Caption(_blButton).color = Purple;
            Caption(_ssButton).color = BoardStyle.ScoreSaberPoints;
            var color = BoardStyle.Points(provider);
            _graphs[0].color = color;
            for (var i = 0; i < 10; i++) _ranks[i,2].color = color;
            foreach (var row in _rows) row.Points.color = row.Difficulty.color = color;
            Caption(_tabs[0]).text = IsScoreSaber || IsAccSaber ? "Scores" : "All Scores";
            Caption(_tabs[1]).text = IsAccSaber ? "Missing" : "Ranked";
            _tabs[1].gameObject.SetActive(!IsScoreSaber);
            var step = IsScoreSaber ? 28.2f : 21.15f;
            for (var i = 0; i < _tabs.Length; i++)
            {
                var index = IsAccSaber && i == 1 ? 3 : (IsScoreSaber || IsAccSaber) && i > 0 ? i - 1 : i;
                Box((RectTransform)_tabs[i].transform, 1 + index * step, 42.85f, step - .6f, 4.2f);
            }
            Array.Clear(_rankStatus, 0, _rankStatus.Length);
            _profile = provider == RatingProvider.BeatLeader ? _table.VerifiedBeatLeaderProfile : null;
            _trend = null;
            _mini = null;
            _rankingStatus = "Loading…";
            SetRanking(saved?.Global ?? (keepTab != null && _global));
            foreach (var graph in _graphs) graph.AssignDays(Array.Empty<double?>());
            ReadDay(null);
            foreach (var start in _start) start.text = "";
            _current = _origin?.Map;
            _tabs[3].interactable = _current != null;
            _tabs[3].transform.GetChild(0).GetComponent<TMP_Text>().color = _current == null ? BoardStyle.Secondary : BoardStyle.Text;
            _filters = saved?.Filters ?? (keepTab != null ? _filters : default);
            Array.Clear(_pages, 0, _pages.Length);
            if (_id.Length == 0)
            {
                _tab = ProfileList.All;
                UpdateFilters();
                _rankingStatus = "Player unavailable";
                SetRanking(false);
                ResetRows("Waiting for player identity · reopen profile");
                return;
            }
            saved?.CopyPagesTo(_pages);
            SelectTab(saved?.Tab ?? keepTab ?? ProfileList.All, saved);
            if (IsAccSaber) _ = LoadAccSaber(_life.Token);
            else if (IsScoreSaber) _ = LoadScoreSaber(_life.Token);
            else
            {
                _ = LoadTrend(_life.Token);
                _ = LoadRankings(_life.Token);
            }
        }

        internal void Close()
        {
            StopProvider();
            _root.gameObject.SetActive(false);
            _origin = null;
            _accSummary = null;
            _skills = null;
        }

        private void StopProvider()
        {
            var previous = _life;
            _life = null;
            previous?.Cancel();
            previous?.Dispose();
            StopList();
            CloseFilterControls();
            _table.HideHint();
            _profile = null;
            _mini = null;
            _history = null;
            _attempts = _originalAttempts = null;
        }

        private async Task LoadRankings(CancellationToken token)
        {
            try
            {
                var profile = await _browser.Profile(_id, token);
                if (token.IsCancellationRequested) return;
                _profile = profile;
                DrawTrend();
                if (profile.GlobalRank is not > 0)
                {
                    _rankingStatus = "No ranking available";
                    SetRanking(_global);
                    return;
                }
                var rankings = _browser.Mini(profile, _modes, token);
                _ = LoadBeatLeaderPlusOne(profile, token);
                var result = await rankings;
                if (token.IsCancellationRequested) return;
                _mini = result;
                SetRanking(_global);
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                _rankingStatus = "Rankings unavailable";
                SetRanking(_global);
                Log(error);
            }
        }

        private void ShowPlusOne(double? value) =>
            _plusOne.text = value is > 0 and double pp ? "+1 PP at " + pp.ToString("F2", Format) + " PP" : "";

        private async Task LoadBeatLeaderPlusOne(PlayerProfileSnapshot profile, CancellationToken token)
        {
            try
            {
                var threshold = await _browser.BeatLeaderPlusOne(profile, _modes, token);
                if (!token.IsCancellationRequested) ShowPlusOne(threshold);
            }
            catch (Exception error) { if (!token.IsCancellationRequested) Log(error); }
        }

        private async Task LoadScoreSaber(CancellationToken token)
        {
            try
            {
                var data = await _browser.ScoreSaberProfile(_id, _modes, token);
                if (token.IsCancellationRequested) return;
                _profile = data.Profile;
                _trend = data.Trend;
                ShowPlusOne(data.PlusOne);
                DrawTrend();
                _mini = new MiniRankings(Array.Empty<MiniEntry>(), Array.Empty<MiniEntry>(), null);
                _rankStatus[2] = "Loading…";
                SetRanking(_global);
                await LoadProfileRanks(2, data.Profile, token);
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                _rankingStatus = "Profile unavailable";
                _dates[0].text = _dates[1].text = "No history";
                SetRanking(_global);
                Log(error);
            }
        }

        // Load the other public ranking only when the player selects it.
        private async Task LoadProfileRanks(int group, PlayerProfileSnapshot profile, CancellationToken token)
        {
            _rankStatus[group] = "Loading…";
            try
            {
                var rows = group == 2 ? await _browser.ScoreSaberFriends(profile, _modes, token)
                    : IsAccSaber ? await _browser.AccRanks(profile, _category, group == 1, token)
                    : await _browser.ScoreSaberRanks(profile, _modes, group == 1, token);
                if (token.IsCancellationRequested || _mini == null) return;
                _rankStatus[group] = "";
                if (group == 2) _mini = _mini with { Friends = rows };
                else if (group == 1) _mini = _mini with { Global = rows! };
                else _mini = _mini with { Country = rows! };
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                _rankStatus[group] = group == 2 ? "Friends unavailable" : "Rankings unavailable";
                Log(error);
            }
            SetRanking(_global);
        }

        private void Log(Exception error) => _table.OverviewDebug?.Invoke((IsAccSaber ? "AS" : IsScoreSaber ? "SS" : "BL") + " profile: " + error.GetType().Name);

        private void SetRanking(bool global)
        {
            _global = global;
            var group = global ? 1 : 0;
            if ((IsScoreSaber || IsAccSaber) && _profile != null && _life != null && _rankStatus[group] == null)
                _ = LoadProfileRanks(group, _profile, _life.Token);
            var reference = IsScoreSaber || IsAccSaber ? _profile?.Total : _mini?.ReferencePoints(_id, _profile?.Total);
            Selected(_rankButtons[0], !global);
            Selected(_rankButtons[1], global);
            _country.text = (global ? "World" : _profile?.Country ?? "—") + (IsAccSaber ? " · AP" : " · PP");
            for (var side = 0; side < 2; side++)
            {
                if (IsAccSaber && side == 1) { ShowCategories(); continue; }
                var list = side == 1 ? _mini?.Friends : global ? _mini?.Global : _mini?.Country;
                var status = _rankStatus[side == 1 ? 2 : group];
                _messages[side].text = _mini == null ? _rankingStatus : !string.IsNullOrEmpty(status) ? status
                    : list == null ? "Friends unavailable"
                    : list.Length == 0 ? "No entries" : "";
                for (var i = 0; i < 5; i++)
                {
                    var row = side * 5 + i;
                    var item = list != null && i < list.Length ? list[i] : null;
                    var own = item?.Id == _id;
                    _rankSurfaces[row].color = own ? BoardStyle.You : i % 2 == 0 ? BoardStyle.Surface : BoardStyle.Alternate;
                    _ranks[row,0].text = item == null ? "" : "#" + item.Rank;
                    _ranks[row,0].color = own ? BoardStyle.Accent : BoardStyle.Secondary;
                    _ranks[row,1].color = BoardStyle.Text;
                    _ranks[row,1].text = item?.Name ?? "";
                    _ranks[row,2].text = item?.Pp.ToString("N2", Format) ?? "";
                    var difference = item?.Pp - reference;
                    _ranks[row,3].text = own || difference == null ? "" :
                        difference.Value.ToString(Math.Abs(difference.Value) < .005 ? "+0.000;-0.000;0.00" : "+0.00;-0.00;0.00", Format);
                    _ranks[row,3].color = difference > 0 ? BoardStyle.FullCombo
                        : difference < 0 ? BoardStyle.Mistakes : BoardStyle.Secondary;
                }
            }
        }

        private async Task LoadTrend(CancellationToken token)
        {
            try
            {
                var trend = await _browser.Timeline(_id, _modes, token);
                if (token.IsCancellationRequested) return;
                _trend = trend;
                DrawTrend();
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                _dates[0].text = _dates[1].text = "No history";
                Log(error);
            }
        }

        private void DrawTrend()
        {
            if (_trend != null)
            {
                var points = new double?[Days + 1];
                var ranks = new double?[Days + 1];
                for (var i = 0; i < Days; i++)
                {
                    points[i] = _trend.Points[i];
                    ranks[i] = -_trend.Places[i];
                }
                points[Days] = _profile?.Total;
                ranks[Days] = -_profile?.GlobalRank;
                _graphs[0].AssignDays(points);
                _graphs[1].AssignDays(ranks);
                foreach (var label in _start) label.text = _trend.Start.ToString("dd MMM", Format);
            }
            ReadDay(null);
        }

        private void ReadDay(int? day)
        {
            var i = day ?? Days;
            for (var graph = 0; graph < 2; graph++)
            {
                var series = graph == 0 ? _trend?.Points : _trend?.Places;
                double? current = graph == 0 ? _profile?.Total : _profile?.GlobalRank;
                if (i < Days) current = series?[i];
                var previous = i == 0 ? null : series?[i - 1];
                var delta = graph == 0 ? current - previous : previous - current;
                _numbers[graph].text = current == null ? "—" : graph == 0 ? current.Value.ToString("N2", Format) : "#" + current;
                _change[graph].text = delta == null ? "" : (graph == 0 ? delta.Value.ToString("+0.00;-0.00;0.00", Format)
                    : delta.Value.ToString("+0;-0;0", Format)) + (i == Days ? " today" : " vs prev.");
                _change[graph].color = delta < 0 ? BoardStyle.Mistakes : BoardStyle.FullCombo;
                _dates[graph].text = i == Days ? "" : _trend?.Start.AddDays(i).ToString("dd MMM · 00 UTC", Format) ?? "";
                var cursor = _graphs[graph].Cursor;
                if (cursor == null) continue;
                cursor.gameObject.SetActive(day.HasValue);
                cursor.anchoredPosition = new Vector2(_graphs[graph].rectTransform.rect.width * i / Days, 0);
            }
        }
    }
}
