using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using BoardX.Images;
using IPA.Loader;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static BoardX.Core.BeatLeaderProfileData;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    private sealed partial class PlayerWindow
    {
        private readonly int[] _pages = new int[(int)ProfileList.Missing + 1];
        private readonly PlayRow[] _rows = new PlayRow[PageSize];
        private ProfileList _tab;
        private MapContext? _current;
        private ProfileChart? _history;
        private ProfilePage? _attempts, _originalAttempts;
        private int _historyPage, _lastPage;
        private CancellationTokenSource? _list, _navigationRequest;
        private int? _requestedPage;
        private bool _pendingReplay, _downloadingMap;
        internal bool RestoringSelection { get; private set; }
        private const ReplayOwner HistoryOwner = ReplayOwner.ProfileHistory;
        private bool InHistory => _history != null || _tab == ProfileList.Current;
        private int PageIndex => InHistory ? _historyPage : _pages[(int)_tab];

        private sealed class PlayRow
        {
            internal Button Surface = null!, Watch = null!;
            internal TMP_Text Title = null!, Author = null!, Difficulty = null!, Accuracy = null!, Points = null!, Time = null!;
            internal TMP_Text Stars = null!;
            internal HMUI.HoverHint AccuracyHint = null!, PointsHint = null!;
            internal Image Cover = null!, Arrow = null!;
            internal ImageBinding Binding = null!;
            internal ProfilePlay? Play;
            internal AccMapRow? AccMap;
            internal IPreviewMediaData? Held;
        }

        private void CreateRows()
        {
            for (var i = 0; i < PageSize; i++)
            {
                var index = i;
                var row = _rows[i] = new PlayRow();
                var y = 52.45f + 5.1f * i;
                var surface = Panel(1, y, 84, 5.1f, i % 2 == 0 ? BoardStyle.Surface : BoardStyle.Alternate);
                row.Surface = surface.gameObject.AddComponent<Button>();
                row.Surface.targetGraphic = surface;
                row.Surface.transition = Selectable.Transition.None;
                row.Surface.onClick.AddListener(() => RowClicked(index));
                var cover = _table._graphics.Panel(_root, null, Color.white);
                Box(cover.rectTransform, 1.9f, y+.55f, 4, 4);
                cover.preserveAspect = true;
                row.Cover = cover;
                row.Binding = ImageBinding.Attach(cover);
                row.Title = Label("", 6.9f, y, 29, 2.85f, 2.4f);
                row.Author = Label("", 6.9f, y+2.6f, 29, 2.3f, 1.9f, color: BoardStyle.Secondary);
                row.Difficulty = Label("", 36.2f, y, 11, 5.1f, 2.1f, TextAlignmentOptions.Center, Purple);
                row.Stars = Label("", 36.2f, y+2.55f, 11, 2.5f, 2, TextAlignmentOptions.Center);
                row.Stars.richText = true;
                row.Accuracy = Label("", 47.5f, y, 9.5f, 5.1f, 2.3f, TextAlignmentOptions.MidlineRight);
                row.Points = Label("", 57.5f, y, 11.6f, 5.1f, 2.2f, TextAlignmentOptions.MidlineRight, Purple);
                // Route clicks on the two hover targets through their score button.
                row.AccuracyHint = CellHint(row.Accuracy, surface.rectTransform, 46.5f, 9.5f);
                row.PointsHint = CellHint(row.Points, surface.rectTransform, 56.5f, 11.6f);
                row.Time = Label("", 69.7f, y, 9, 5.1f, 2, TextAlignmentOptions.MidlineRight, BoardStyle.Secondary);
                row.Arrow = _table._graphics.Panel(_root, null, BoardStyle.Secondary);
                row.Arrow.preserveAspect = true;
                Box(row.Arrow.rectTransform, 81, y+1.4f, 2.3f, 2.3f);
                row.Watch = Control("Watch replay", 79.9f, y+.35f, 4.4f, 4.4f, () => Watch(index), "replay");
                row.Watch.targetGraphic.color = BoardStyle.You;
            }
        }

        private HMUI.HoverHint CellHint(TMP_Text cell, RectTransform parent, float x, float width)
        {
            cell.rectTransform.SetParent(parent, false);
            Box(cell.rectTransform, x, 0, width, 5.1f, 84);
            cell.raycastTarget = true;
            var hint = CreateHint(cell);
            _table._controlHints.Add(hint);
            return hint;
        }

        private void SelectTab(ProfileList tab, ProfileReplayState? saved = null)
        {
            if (_id.Length == 0 || (tab == ProfileList.Current && _current == null)) return;
            if (IsAccSaber)
            {
                if (saved == null)
                {
                    _accOrders[(int)_tab] = _filters;
                    _filters = _accOrders[(int)tab];
                }
                _accAttempts = saved?.AccAttempts ?? tab == ProfileList.Attempts;
            }
            _tab = tab;
            _history = saved?.History;
            _attempts = _originalAttempts = null;
            _historyPage = saved?.HistoryPage ?? 0;
            _historyOrder = saved?.HistoryOrder ?? default;
            for (var i = 0; i < _tabs.Length; i++)
            {
                Selected(_tabs[i], TabAt(i) == tab);
                if (!_tabs[i].interactable) _tabs[i].transform.GetChild(0).GetComponent<TMP_Text>().color = BoardStyle.Secondary;
            }
            BeginList();
        }

        private void RowClicked(int i)
        {
            if (InHistory)
            {
                if (i == 0 && _tab != ProfileList.Current) SelectTab(_tab);
                return;
            }
            if (_rows[i].AccMap is { } map && _list != null)
            {
                _ = SelectAccMap(_rows[i], map, _list.Token);
                return;
            }
            if (_rows[i].Play is { } play) OpenHistory(play.Chart);
        }

        private void OpenHistory(ProfileChart chart)
        {
            _history = chart;
            _accAttempts = _tab == ProfileList.Attempts;
            _historyOrder = IsScoreSaber && _filters.ReplaysOnly
                ? new ProfileListOptions(ProfileSort.Date, ReplaysOnly: true) : default;
            _historyPage = 0;
            BeginList();
        }

        private void Navigate(int button)
        {
            var current = _requestedPage ?? PageIndex;
            var index = button switch { 0 => 0, 1 => current - 1, 2 => current + 1, _ => _lastPage };
            if (index < 0 || index > _lastPage || index == current) return;
            if (InHistory && !IsScoreSaber && !IsAccSaber)
            {
                _historyPage = index;
                BeginList();
                return;
            }

            CancelNavigation();
            if (index == PageIndex)
            {
                ShowNavigation(PageIndex);
                _status.text = _pageSummary;
                return;
            }
            _requestedPage = index;
            ShowNavigation(index);
            _status.text = "Loading page " + (index + 1) + "…";
            _navigationRequest = new CancellationTokenSource();
            _ = ChangePage(index, _navigationRequest.Token);
        }

        private Task<ProfilePage> ReadPage(int index, CancellationToken token) => IsAccSaber
            ? _browser.AccPage(_id, _modes, _category, _tab, index, ActiveOrder, _history, _accAttempts, token)
            : IsScoreSaber
            ? _browser.ScoreSaberScores(_id, _modes, _tab, index + 1, ActiveOrder, _history, token)
            : _browser.Scores(_id, _modes, _tab, index + 1, token, _filters);

        // Preserve the last usable rows and page until the replacement has been decoded.
        private async Task ChangePage(int index, CancellationToken token)
        {
            ProfilePage data;
            try
            {
                await Task.Delay(120, token);
                token.ThrowIfCancellationRequested();
                data = await ReadPage(index, token);
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                Log(error);
                CancelNavigation();
                ShowNavigation(PageIndex);
                _status.text = "Page " + (index + 1) + " unavailable · try again";
                return;
            }
            if (token.IsCancellationRequested) return;
            StopList();
            ResetRows("");
            if (_history != null)
            {
                _historyPage = index;
                HistoryHeader(_history);
            }
            else _pages[(int)_tab] = index;
            _list = new CancellationTokenSource();
            ShowPage(data, _list.Token);
        }

        private void CancelNavigation()
        {
            _requestedPage = null;
            var previous = _navigationRequest;
            _navigationRequest = null;
            previous?.Cancel();
            previous?.Dispose();
        }

        private string _pageSummary = "";
        private void ShowNavigation(int index)
        {
            _pageText.text = (index + 1) + " / " + (_lastPage + 1);
            for (var i = 0; i < 4; i++) SetControl(_navigation[i], i < 2 ? index > 0 : index < _lastPage);
        }

        private void StopList()
        {
            CancelNavigation();
            var previous = _list;
            _list = null;
            previous?.Cancel();
            previous?.Dispose();
            _pendingReplay = false;
            RestoringSelection = false;
            if (_table.Replay is { } replay)
            {
                replay.Changed -= ReplayChanged;
                replay.Close(HistoryOwner);
            }
            foreach (var row in _rows)
            {
                if (row.Binding != null) row.Binding.Bind(null);
                if (row.Cover != null) row.Cover.sprite = null;
                _table.ReleaseCover(row.Held);
                row.Held = null;
                row.Play = null;
                row.AccMap = null;
                SetHint(row.AccuracyHint, "");
                SetHint(row.PointsHint, "");
            }
        }

        private void ResetRows(string message)
        {
            _status.text = message;
            _pageText.text = "—";
            _lastPage = 0;
            foreach (var button in _navigation) SetControl(button, false);
            foreach (var row in _rows)
            {
                row.Surface.targetGraphic.raycastTarget = false;
                row.Title.text = row.Author.text = row.Difficulty.text = row.Stars.text = row.Accuracy.text = row.Points.text = row.Time.text = "";
                row.Accuracy.raycastTarget = row.Points.raycastTarget = false;
                row.Cover.enabled = row.Arrow.enabled = false;
                row.Watch.gameObject.SetActive(false);
            }
        }

        private void BeginList(bool filterChanged = false)
        {
            StopList();
            UpdateFilters();
            ResetRows("Loading…");
            _list = new CancellationTokenSource();
            _ = LoadList(_list.Token, filterChanged);
        }

        private async Task LoadList(CancellationToken token, bool filterChanged)
        {
            try
            {
                ProfilePage data;
                if (filterChanged && (!InHistory || IsScoreSaber || IsAccSaber)) await Task.Delay(150, token);
                token.ThrowIfCancellationRequested();
                if (!InHistory || IsScoreSaber || IsAccSaber)
                {
                    if (InHistory)
                    {
                        var chart = _history ?? (IsAccSaber
                            ? await _browser.AccResolve(_modes, _current, null, token)
                            : await _browser.ResolveScoreSaber(_current!, token));
                        if (token.IsCancellationRequested) return;
                        _history = chart;
                        HistoryHeader(chart);
                    }
                    data = await ReadPage(PageIndex, token);
                    if (token.IsCancellationRequested) return;
                    if (InHistory && _historyPage > ProfileReplayState.ClampHistoryPage(_historyPage, data.Total))
                    {
                        _historyPage = ProfileReplayState.ClampHistoryPage(_historyPage, data.Total);
                        BeginList();
                        return;
                    }
                }
                else
                {
                    var chart = _history;
                    if (chart == null && _current != null)
                    {
                        var local = _table.ProfileLevel?.Invoke(_current.Hash);
                        if (_table._beatLeaderMetadata is { LeaderboardId: { Length: > 0 } id } meta
                            && meta.Key.Map.SameDifficulty(_current))
                            chart = new ProfileChart(id, _current, local?.songName ?? "Current map", local?.songAuthorName ?? "");
                        else chart = await _browser.Resolve(_current, token);
                    }
                    if (token.IsCancellationRequested || chart == null) return;
                    _history = chart;
                    HistoryHeader(chart);
                    if (_attempts == null)
                    {
                        var order = _historyOrder;
                        var history = _originalAttempts ?? await _browser.Attempts(_id, chart, token);
                        token.ThrowIfCancellationRequested();
                        _originalAttempts = history;
                        data = order == default ? history : await Task.Run(() => order.OrderHistory(history), token);
                        if (token.IsCancellationRequested) return;
                        _attempts = data;
                    }
                    else data = _attempts;
                    _historyPage = ProfileReplayState.ClampHistoryPage(_historyPage, data.Plays.Length);
                }
                if (!token.IsCancellationRequested) ShowPage(data, token);
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                Log(error);
                if ((!InHistory || IsScoreSaber || IsAccSaber) && PageIndex > 0)
                {
                    if (InHistory) _historyPage = 0;
                    else _pages[(int)_tab] = 0;
                    BeginList();
                    return;
                }
                _status.text = error is ProviderException { StatusCode: 404 } ? "No " + (IsAccSaber ? "AccSaber" : _provider.ToString()) + " data for this map"
                    : "Could not load data · select the tab to retry";
            }
        }

        private void HistoryHeader(ProfileChart chart)
        {
            var row = _rows[0];
            row.Title.color = BoardStyle.Text;
            row.Title.text = chart.Title;
            row.Author.text = chart.Map.Difficulty.Replace("Plus", "+") + " · " + chart.Map.Mode;
            row.Surface.targetGraphic.raycastTarget = _tab != ProfileList.Current;
            if (chart.Stars > 0)
                row.Stars.text = FormatMapRating(_provider, chart.Ranking, chart.Stars);
            if (_tab != ProfileList.Current)
            {
                row.Arrow.sprite = _table._icons.Get("prev");
                row.Arrow.enabled = true;
                row.Time.text = "Back";
            }
            else row.Time.text = "Current";
        }

        private void ShowPage(ProfilePage data, CancellationToken token)
        {
            var size = InHistory ? HistorySize : PageSize;
            var start = PageIndex * size;
            var offset = InHistory && !IsScoreSaber && !IsAccSaber ? start : 0;
            var visible = Math.Min(size, (data.AccMaps?.Length ?? data.Plays.Length) - offset);
            _lastPage = Math.Max(0, (data.Total - 1) / size);
            ShowNavigation(PageIndex);
            _status.text = _pageSummary = visible <= 0 ? "No entries" : (start + 1) + "–" + (start + visible) + " of " + data.Total
                + (_tab == ProfileList.Missing ? " maps" : (InHistory ? !IsAccSaber || _accAttempts : _tab == ProfileList.Attempts)
                    ? " attempts" : " scores");
            for (var i = 0; i < visible; i++)
            {
                if (data.AccMaps != null)
                {
                    ShowAccMap(_rows[i], data.AccMaps[i], i, token);
                    continue;
                }
                var item = data.Plays[offset + i];
                var row = _rows[InHistory ? i + 1 : i];
                row.Play = item;
                row.Accuracy.text = item.Accuracy is double acc ? (100 * acc).ToString("F2", Format) + "%" : "—";
                row.Points.text = item.Points is double pp ? pp.ToString("F2", Format) + (IsAccSaber ? " AP" : " PP") : "—";
                SetHint(row.AccuracyHint, item.FcAccuracy is double fcAcc ? "FC accuracy: " + (100 * fcAcc).ToString("F2", Format) + "%" : "");
                SetHint(row.PointsHint, item.FcPp is double fcPp ? "FC PP: " + fcPp.ToString("F2", Format) : "");
                row.Accuracy.raycastTarget = row.AccuracyHint.enabled;
                row.Points.raycastTarget = row.PointsHint.enabled;
                row.Time.text = item.Date is { } date ? ScoreDisplay.RelativeTime(date, DateTimeOffset.UtcNow) : "—";
                row.Title.color = BoardStyle.Text;
                if (InHistory)
                {
                    row.Title.text = item.Outcome;
                    row.Title.color = item.Outcome switch { "Cleared" or "Current score" => BoardStyle.FullCombo, "Previous score" => BoardStyle.Text, "Failed" => BoardStyle.Mistakes, _ => BoardStyle.StatusWarning };
                    row.Author.text = item.Date?.ToLocalTime().ToString("dd MMM yyyy · HH:mm", Format) ?? "";
                    Box(row.Difficulty.rectTransform, 36.2f, 52.45f + 5.1f * (i+1), 11, 5.1f);
                    row.Difficulty.text = Duration(item);
                }
                else
                {
                    row.Title.text = item.Chart.Title;
                    row.Author.text = item.Outcome == null ? item.Chart.Artist : item.Outcome + "  " + Duration(item);
                    row.Difficulty.text = item.Chart.Map.Difficulty.Replace("Plus", "+");
                    var stars = item.Chart.Stars;
                    if (_provider == RatingProvider.BeatLeader && _table._beatLeaderMetadata is { } metadata && metadata.Key.Map.Equals(item.Chart.Map)
                        && metadata.LeaderboardId == item.Chart.Id)
                        stars = BeatLeaderEffectiveRatings.Calculate(metadata, _table._mapModifiers)?.Stars ?? stars;
                    ShowStars(i, item.Chart, stars);
                    row.Arrow.sprite = _table._icons.Get("next");
                    row.Arrow.enabled = true;
                    row.Surface.targetGraphic.raycastTarget = true;
                    _ = Cover(row, item.Chart.Map.Hash, item.Chart.Cover, token);
                }
            }
            if (_history != null)
            {
                UpdateWatchButtons(_history.Map);
                for (var i = 1; i <= visible; i++)
                {
                    if (_rows[i].Play?.MissingReplay == null) continue;
                    _ = LoadMissingReplay(data, token);
                    break;
                }
            }
            else if (_provider == RatingProvider.BeatLeader && visible > 0) _ = LoadMissingStars(visible, token);
        }

        private async Task LoadMissingReplay(ProfilePage history, CancellationToken token)
        {
            try
            {
                var result = await _browser.FindAttemptReplay(history, token);
                if (token.IsCancellationRequested || result is not { } match || !ReferenceEquals(history, _attempts)) return;
                foreach (var row in _rows)
                {
                    if (!ReferenceEquals(row.Play, match.Play)) continue;
                    row.Play = match.Play with { Replay = match.Replay };
                    UpdateWatchButtons(match.Play.Chart.Map);
                    return;
                }
            }
            catch (ProviderException error) when (error.StatusCode == 404) { }
            catch (Exception error) { if (!token.IsCancellationRequested) Log(error); }
        }

        private void ShowStars(int index, ProfileChart chart, double? stars)
        {
            var row = _rows[index];
            row.Stars.text = stars > 0 ? FormatMapRating(_provider, chart.Ranking, stars) : "";
            Box(row.Difficulty.rectTransform, 36.2f, 52.45f + 5.1f * index, 11, row.Stars.text.Length > 0 ? 2.55f : 5.1f);
        }

        private async Task LoadMissingStars(int count, CancellationToken token)
        {
            try
            {
                // No rating lookups for pages the player is just passing through.
                await Task.Delay(600, token);
                var resolved = new Dictionary<MapContext, double?>();
                for (var i = 0; i < count; i++)
                {
                    if (token.IsCancellationRequested || _requestedPage.HasValue) return;
                    var row = _rows[i];
                    if (row.Stars.text.Length > 0 || row.Play?.Chart is not { Ranking: MapRanking.Unranked } chart) continue;
                    if (!resolved.TryGetValue(chart.Map, out var stars))
                    {
                        stars = await _browser.UnrankedStars(chart, token);
                        if (token.IsCancellationRequested) return;
                        resolved[chart.Map] = stars;
                    }
                    if (stars > 0) ShowStars(i, chart, stars);
                }
            }
            catch (Exception error) { if (!token.IsCancellationRequested) Log(error); }
        }

        private static string Duration(ProfilePlay item) =>
            item.Outcome != "Cleared" && item.Seconds is >= 0 and < 86400 and double seconds
                ? ((int)seconds / 60) + "m " + ((int)seconds % 60) + "s" : "";

        private async Task Cover(PlayRow row, string? hash, string? cover, CancellationToken token)
        {
            IPreviewMediaData? held = null;
            ImageLease? lease = null;
            try
            {
                var media = hash == null ? null : _table.ProfileLevel?.Invoke(hash)?.previewMediaData;
                if (media is FileSystemPreviewMediaData or StaticPreviewMediaData)
                {
                    var pending = media.GetCoverSpriteAsync();
                    held = media;
                    var sprite = await pending;
                    if (token.IsCancellationRequested) return;
                    if (sprite != null)
                    {
                        row.Cover.sprite = sprite;
                        row.Cover.enabled = true;
                        row.Held = held;
                        held = null;
                        return;
                    }
                }
                if (_table.Images != null && cover != null)
                {
                    lease = (await _table.Images.AcquireAsync(new ImageKey("ProfileCover", cover, null), token)).Lease;
                    if (token.IsCancellationRequested || lease == null) return;
                    row.Binding.Bind(lease);
                    lease = null;
                    row.Cover.enabled = true;
                }
            }
            catch (Exception error) { if (!token.IsCancellationRequested) Log(error); }
            finally { lease?.Dispose(); _table.ReleaseCover(held); }
        }

        private BeatmapKey? ResolveReplayKey(MapContext map)
        {
            if (_table.ReplayKey?.Invoke() is { } current && BoardLeaderboard.ToMap(current)?.SameDifficulty(map) == true)
                return current;
            var level = _table.ProfileLevel?.Invoke(map.Hash);
            if (level != null)
                foreach (var candidate in level.GetBeatmapKeys())
                    if (map.BuiltIn ? candidate.levelId == map.Hash && candidate.difficulty.ToString() == map.Difficulty
                        && candidate.beatmapCharacteristic?.serializedName == map.Mode
                        : BoardLeaderboard.ToMap(candidate)?.SameDifficulty(map) == true) return candidate;
            return null;
        }

        private void UpdateWatchButtons(MapContext map)
        {
            var ready = ResolveReplayKey(map).HasValue;
            var missing = !ready && !map.BuiltIn && _table.ProfileLevel?.Invoke(map.Hash) == null;
            _rows[0].Accuracy.text = ready ? "" : "Not installed";
            foreach (var row in _rows)
            {
                if (row.Play?.Replay == null && row.Play?.AccReplay == null) continue;
                row.Watch.gameObject.SetActive(ready || missing);
                row.Watch.transform.GetChild(0).GetComponent<Image>().sprite = _table._icons.Get(missing ? "download" : "replay");
                row.Watch.GetComponent<HMUI.HoverHint>().text = missing ? "Download map and watch replay" : "Watch replay";
            }
        }

        private static T Active<T>() where T : MonoBehaviour
        {
#if BS_1_44_1
            var controller = UnityEngine.Object.FindFirstObjectByType<T>();
#else
            var controller = UnityEngine.Object.FindObjectOfType<T>();
#endif
            if (controller == null || !controller.isActiveAndEnabled)
                throw new InvalidOperationException("Missing " + typeof(T).Name);
            return controller;
        }

        private async Task<bool> DownloadMap(MapContext map, CancellationToken token)
        {
            _downloadingMap = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                var assembly = PluginManager.GetPluginFromId("BeatSaverDownloader")?.Assembly;
                var loader = PluginManager.GetPluginFromId("SongCore")?.Assembly?.GetType("SongCore.Loader");
                var plugin = assembly?.GetType("BeatSaverDownloader.Plugin");
                var downloader = assembly?.GetType("BeatSaverDownloader.Misc.SongDownloader");
                if (loader == null || plugin == null || downloader == null)
                {
                    _status.text = "Requires BeatSaverDownloader and SongCore";
                    return false;
                }

                var error = await ReplayMapDownload.Install(map, plugin, downloader, loader,
                    () => _table.ProfileLevel?.Invoke(map.Hash) != null, text =>
                    {
                        if (!token.IsCancellationRequested) _status.text = text;
                    }, timeout.Token, () =>
                    {
                        var selection = new ReplayMapSelection(Active<LevelFilteringNavigationController>(),
                            Active<LevelCollectionNavigationController>(), Active<LevelCollectionViewController>(),
                            () => _table.ProfileBoardVisible?.Invoke() == true);
                        RestoringSelection = true;
                        return selection;
                    });
                timeout.Token.ThrowIfCancellationRequested();
                if (InHistory) UpdateWatchButtons(map);
                if (error == null) return true;
                _status.text = error;
            }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                {
                    Log(error.GetBaseException());
                    _status.text = timeout.IsCancellationRequested ? "Map download timed out"
                        : error is MissingMemberException ? "Incompatible map downloader" : "Map download failed · try again";
                }
            }
            finally
            {
                _downloadingMap = false;
                if (RestoringSelection)
                {
                    RestoringSelection = false;
                    if (_table.ProfileBoardVisible?.Invoke() != true) _table.ClosePlayerWindow();
                }
            }
            return false;
        }

        private void Watch(int index)
        {
            if (_list == null || _pendingReplay || _downloadingMap) return;
            var row = _rows[index];
            if (row.AccMap is { } map)
            {
                _ = SelectAccMap(row, map, _list.Token);
                return;
            }
            if (_table.Replay is not { } replay || replay.Busy || row.Play is not { } play) return;
            if (play.AccReplay != null) _ = WatchAccScore(replay, play.Chart, play.AccReplay, _list.Token);
            else if (play.Replay is { } score) _ = PrepareWatch(replay, score, _list.Token);
        }

        private async Task PrepareWatch(ReplayTabController replay, ScoreOverview score, CancellationToken token)
        {
            bool Current() => !token.IsCancellationRequested && Visible && _table.LocalReplayPlayer?.Invoke() == score.PlayerId;
            if (!Current()) { _status.text = "Player unavailable"; return; }
            var key = ResolveReplayKey(score.Map);
            if (!key.HasValue && !score.Map.BuiltIn && _table.ProfileLevel?.Invoke(score.Map.Hash) == null)
            {
                if (!await DownloadMap(score.Map, token) || !Current()) return;
                if (replay.Busy) { _status.text = "Replay busy · try again"; return; }
                key = ResolveReplayKey(score.Map);
            }
            if (!key.HasValue) { _status.text = "Map or difficulty not installed"; return; }
            replay.Changed -= ReplayChanged;
            replay.Open(HistoryOwner, score with { Name = _profile?.Name ?? score.Name }, key, Current);
            replay.Changed += ReplayChanged;
            _pendingReplay = true;
            ReplayChanged();
        }

        private void ReplayChanged()
        {
            var replay = _table.Replay;
            if (replay == null || !Visible || !replay.Owns(HistoryOwner)) return;
            if (_pendingReplay)
            {
                if (replay.Indexing || replay.Busy) { _status.text = "Preparing replay…"; return; }
                _pendingReplay = false;
                if (replay.WatchError is { } error) { _status.text = error; return; }
                _ = replay.Act(HistoryOwner, false);
            }
            if (replay.Status.Length > 0) _status.text = replay.Status;
        }
    }
}
