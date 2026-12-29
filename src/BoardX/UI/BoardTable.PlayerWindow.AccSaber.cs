using System;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    private sealed partial class PlayerWindow
    {
        private bool IsAccSaber => _provider == RatingProvider.AccSaberReloaded;
        private AccCategory _category;
        private AccProfile? _accSummary;
        private double?[]? _skills;
        private bool _accAttempts;
        private ProfileListOptions[] _accOrders = Array.Empty<ProfileListOptions>();
        private ProfileList TabAt(int index) => IsAccSaber && index == 1 ? ProfileList.Missing : (ProfileList)index;

        private void BindCategories()
        {
            for (var i = 0; i < 4; i++)
            {
                var category = (AccCategory)i;
                var surface = _rankSurfaces[i + 6];
                var button = surface.gameObject.AddComponent<Button>();
                button.transition = Selectable.Transition.None;
                button.targetGraphic = surface;
                button.onClick.AddListener(() =>
                {
                    if (!IsAccSaber || _category == category || _downloadingMap || _pendingReplay || _table.Replay?.Busy == true) return;
                    _category = category;
                    StopProvider();
                    ShowProvider(RatingProvider.AccSaberReloaded, null, _tab);
                });
            }
        }

        private void ShowCategories()
        {
            _messages[1].text = "";
            _rankSurfaces[5].color = BoardStyle.Alternate;
            _ranks[5,0].text = "Rank";
            _ranks[5,1].text = "Category";
            _ranks[5,2].text = "AP";
            _ranks[5,3].text = "Skill";
            for (var col = 0; col < 4; col++) _ranks[5,col].color = BoardStyle.Secondary;
            for (var i = 0; i < 4; i++)
            {
                var row = 6 + i;
                var selected = i == (int)_category;
                var profile = _accSummary?.Categories[i];
                _rankSurfaces[row].color = selected ? BoardStyle.You : i % 2 == 0 ? BoardStyle.Surface : BoardStyle.Alternate;
                _ranks[row,0].text = profile?.GlobalRank is int rank ? "#" + rank : "—";
                _ranks[row,0].color = BoardStyle.Secondary;
                _ranks[row,1].text = ((AccCategory)i).ToString();
                _ranks[row,1].color = selected ? BoardStyle.Accent : BoardStyle.Text;
                _ranks[row,2].text = profile?.Total?.ToString("F2", Format) ?? "—";
                _ranks[row,2].color = BoardStyle.AccSaberPoints;
                _ranks[row,3].text = _skills?[i]?.ToString("F2", Format) ?? "—";
                _ranks[row,3].color = BoardStyle.Text;
            }
        }

        private async Task LoadAccSaber(CancellationToken token)
        {
            try
            {
                var summary = await _browser.AccSummary(_id, token);
                if (token.IsCancellationRequested) return;
                _accSummary = summary;
                _profile = summary.Categories[(int)_category];
                _mini = new MiniRankings(Array.Empty<MiniEntry>(), Array.Empty<MiniEntry>(), null);
                DrawTrend();
                SetRanking(_global);
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                _rankingStatus = "Profile unavailable";
                SetRanking(_global);
                Log(error);
            }
            _ = LoadAccDetails(_browser.AccTimeline(_id, _category, token), trend => { _trend = trend; DrawTrend(); }, token);
            _ = LoadAccDetails(_browser.AccSkills(_id, token), skills => { _skills = skills; ShowCategories(); }, token);
            await LoadAccDetails(_browser.AccPlusOne(_id, _category, token), threshold =>
            {
                if (threshold.Value is > 0 and double ap) _plusOne.text = "+1 AP at " + ap.ToString("F2", Format) + " AP";
            }, token);
        }

        private async Task LoadAccDetails<T>(Task<T> request, Action<T> apply, CancellationToken token)
        {
            try
            {
                var value = await request;
                if (!token.IsCancellationRequested) apply(value);
            }
            catch (Exception error) { if (!token.IsCancellationRequested) Log(error); }
        }

        private void SwitchHistory(bool attempts)
        {
            if (!IsAccSaber || !InHistory || _accAttempts == attempts || _downloadingMap || _pendingReplay) return;
            _accAttempts = attempts;
            _historyPage = 0;
            _historyOrder = default;
            BeginList();
        }

        private void ShowAccMap(PlayRow row, AccMapRow map, int i, CancellationToken token)
        {
            row.AccMap = map;
            row.Title.color = BoardStyle.Text;
            row.Title.text = map.Title;
            row.Author.text = (map.Outcome ?? map.Artist) + " · " + map.Category;
            row.Difficulty.text = map.Difficulty.Replace("Plus", "+");
            row.Stars.text = FormatMapRating(_provider, MapRanking.Ranked, map.Complexity);
            Box(row.Difficulty.rectTransform, 36.2f, 52.45f + 5.1f * i, 11, row.Stars.text.Length > 0 ? 2.55f : 5.1f);
            row.Time.text = map.Date is { } date ? ScoreDisplay.RelativeTime(date, DateTimeOffset.UtcNow) : "";
            row.Accuracy.text = map.Accuracy is double acc ? (acc * 100).ToString("F2", Format) + "%" : "";
            var hash = AccSaberProfileData.PreviewHash(map.Cover);
            row.Surface.targetGraphic.raycastTarget = _tab != ProfileList.Missing;
            if (_tab == ProfileList.Missing)
            {
                var installed = hash != null && _table.ProfileLevel?.Invoke(hash) != null;
                row.Points.text = installed ? "Installed" : "Download";
                row.Watch.transform.GetChild(0).GetComponent<Image>().sprite = _table._icons.Get("download");
                row.Watch.GetComponent<HMUI.HoverHint>().text = "Download map";
                row.Watch.gameObject.SetActive(!installed);
            }
            else
            {
                row.Arrow.sprite = _table._icons.Get("next");
                row.Arrow.enabled = true;
            }
            _ = Cover(row, hash, map.Cover, token);
        }

        private bool _resolvingAcc;
        private async Task SelectAccMap(PlayRow row, AccMapRow map, CancellationToken token)
        {
            if (_resolvingAcc || _downloadingMap) return;
            _resolvingAcc = true;
            try
            {
                _status.text = "Checking difficulty…";
                var chart = await _browser.AccResolve(_modes, null, map, token);
                if (token.IsCancellationRequested) return;
                if (_tab == ProfileList.Missing)
                {
                    var installed = ResolveReplayKey(chart.Map).HasValue;
                    if (!installed && !await DownloadMap(chart.Map, token)) return;
                    if (token.IsCancellationRequested) return;
                    if (!ResolveReplayKey(chart.Map).HasValue) { _status.text = "Difficulty unavailable"; return; }
                    row.Points.text = "Installed";
                    row.Watch.gameObject.SetActive(false);
                    _status.text = installed ? "Map already installed" : "Map installed";
                    return;
                }
                OpenHistory(chart);
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                Log(error);
                _status.text = "Could not load difficulty";
            }
            finally { _resolvingAcc = false; }
        }

        private async Task WatchAccScore(ReplayTabController replay, ProfileChart chart, AccReplay link, CancellationToken token)
        {
            if (_resolvingAcc) return;
            _resolvingAcc = true;
            try
            {
                _status.text = "Checking replay…";
                if (IPA.Loader.PluginManager.GetPluginFromId("BeatLeader") == null && link.ScoreSaberId != null)
                    link = link with { BeatLeaderId = null };
                var score = await _browser.AccLinkedReplay(chart, link, token);
                if (token.IsCancellationRequested) return;
                if (score == null) { _status.text = "No matching replay"; return; }
                await PrepareWatch(replay, score, token);
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                Log(error);
                _status.text = "No verified replay available";
            }
            finally { _resolvingAcc = false; }
        }
    }
}
