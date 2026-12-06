using System;
using System.Collections.Generic;
using System.Globalization;
using BoardX.Core;
using BeatSaberMarkupLanguage;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

using UnityEngine.UI;

namespace BoardX.UI;

// Fixed, clipped viewport. No preferred-size layout and no shared HMUI tooltip objects.
internal sealed partial class BoardTable : MonoBehaviour
{
    private readonly TMP_Text[,] _cells = new TMP_Text[10, 7];
    private readonly TMP_Text[] _headers = new TMP_Text[7];
    private readonly TMP_Text[] _ownCells = new TMP_Text[7];
    private TMP_Text _ownStatus = null!;
    private PersonalScoreSnapshot? _personal;
    private int _ownPageRow = -1;
    private readonly float[] _columnWidths = new float[7];
    private const int PlayerColumn = 1;
    private RectTransform _root = null!;
    private TMP_Text _status = null!;
    private readonly TMP_Text[] _ratingLabels = new TMP_Text[3];
    private readonly HMUI.HoverHint?[] _ratingHints = new HMUI.HoverHint?[3];
    private bool _scoreSaberAwardsPoints;
    private readonly HMUI.HoverHint?[,] _cellHints = new HMUI.HoverHint?[10, 7];
    private readonly HMUI.HoverHint?[] _ownHints = new HMUI.HoverHint?[7];
    private HMUI.HoverHint? _statusHint;
    private LeaderboardPage? _page;
    private EnrichmentSnapshot? _secondary;
    private LeaderboardState? _state;
    private RatingProvider _provider;
    private PointsColumns _pointsColumns = PointsColumns.All;
    private bool _scoreVisible = true;
    private int _primaryPointsColumn => _provider == RatingProvider.BeatLeader ? 4 : 5;
    private int _otherPointsColumn => _provider == RatingProvider.BeatLeader ? 5 : 4;
    private Rect _bounds;
    private float _bodyLineHeight;
    private float _playerLineHeight;
    internal bool HasScores => _page?.Rows.Count > 0;
    private string? _replayStatus;
    internal Action<LeaderboardPage, ScoreRow>? VerifyReplay { get; set; }
    internal bool CanStartReplay { get; set; }
    internal bool HasBeatLeaderReplay { get; set; }
    internal bool HasScoreSaberReplay { get; set; }

    internal void Initialize(RectTransform root)
    {
        _root = root;
        _graphics = new BoardStyle.Graphics();
        foreach (var icon in new[] { "settings", "first", "prev", "next", "last", "refresh", "star" }) _icons.Get(icon);
        if (root.TryGetComponent<ContentSizeFitter>(out var fitter)) fitter.enabled = false;
        _root.anchorMin = _root.anchorMax = _root.pivot = new Vector2(.5f, .5f);
        _root.anchoredPosition = Vector2.zero;
        _root.gameObject.AddComponent<RectMask2D>();
        CreateChrome(root);
        var labels = new[] { "#", "Player", "Score", "Accuracy", "BL PP", "SS PP", "AS AP" };
        for (var column = 0; column < 7; ++column)
        {
            _headers[column] = CreateText(root, labels[column]);
            _headers[column].color = BoardStyle.Secondary;
            for (var row = 0; row < 10; ++row)
            {
                var cell = _cells[row, column] = CreateText(root, "");
                if (column == 1 || column >= 4)
                {
                    cell.raycastTarget = true;
                    _cellHints[row, column] = CreateHint(cell);
                    if (column == 1)
                    {
                        var click = cell.gameObject.AddComponent<ReplayCheckClick>();
                        click.Table = this;
                        click.Row = row;
                    }
                }
            }
        }
        for (var column = 0; column < 7; ++column)
        {
            var cell = _ownCells[column] = CreateText(root, "");
            cell.color = BoardStyle.Text;
            if (column >= 4)
            {
                cell.raycastTarget = true;
                _ownHints[column] = CreateHint(cell);
            }
        }
        _ownStatus = CreateText(root, "");
        _status = CreateText(root, "Select a custom map.");
        _status.color = BoardStyle.Secondary;
        _status.raycastTarget = true;
        _statusHint = CreateHint(_status);
        for (var i = 0; i < _ratingLabels.Length; ++i)
        {
            var label = _ratingLabels[i] = CreateText(root, "");
            label.raycastTarget = true;
            _ratingHints[i] = CreateHint(label);
        }
        MeasureTypography();
        // The first activation can precede attachment to the game's controller.
        SetBounds(default);
    }

    internal void SetMeasuredBounds(Rect area, Vector2 parentCenter)
    {
        area.position -= parentCenter;
        if (_bounds != area) SetBounds(area);
    }

    private void SetBounds(Rect area)
    {
        const float padding = BoardStyle.Padding;
        const float header = BoardStyle.ColumnHeaderHeight;
        const float footer = BoardStyle.FooterHeight;
        const float gap = BoardStyle.Gap;
        var headerY = padding + BoardStyle.HeaderHeight + BoardStyle.InformationHeight + 2 * gap;
        var chromeHeight = headerY + header + 3 * gap + BoardStyle.NavigationHeight + footer + padding;
        _bounds = area;
        // During screen attachment a stretched parent may briefly report a zero rect.
        _root.gameObject.SetActive(area.width > 2 * padding && area.height > chromeHeight);
        if (!_root.gameObject.activeSelf) return;
        var height = Mathf.Min(area.height, chromeHeight + BoardStyle.YouHeight + 10 * BoardStyle.RowHeight);
        var width = Mathf.Min(area.width, BoardStyle.DefaultWidth);
        var rowHeight = (height - chromeHeight) / (10 + BoardStyle.YouHeight / BoardStyle.RowHeight);
        var personalHeight = rowHeight * BoardStyle.YouHeight / BoardStyle.RowHeight;
        // A compact row still fits the visible glyphs. The TMP line box is taller than the glyph ink.
        const float compactRowHeight = 4f;
        var bodyFont = BoardStyle.BodyFont * Mathf.Min(1, rowHeight / Mathf.Max(compactRowHeight, .01f));
        _root.localScale = Vector3.one;
        _root.anchoredPosition = new Vector2(area.center.x, area.yMin + height / 2);
        _root.sizeDelta = new Vector2(width, height);
        var footerY = height - padding - footer;
        var navigationY = footerY - gap - BoardStyle.NavigationHeight;
        var personalY = navigationY - gap - personalHeight;
        LayoutChrome(width, headerY, rowHeight, personalY, personalHeight, navigationY, footerY);
        var x = padding;
        var columnSpace = width - 2 * padding;
        var numericWidth = 0f;
        for (var column = 0; column < _columnWidths.Length; ++column)
            if (column != PlayerColumn && IsColumnVisible(column)) numericWidth += _columnWidths[column];
        var numericScale = Mathf.Min(1, columnSpace / (numericWidth + _columnWidths[PlayerColumn]));
        var playerWidth = columnSpace - numericWidth * numericScale;
        for (var column = 0; column < 7; ++column)
        {
            var visible = IsColumnVisible(column);
            _headers[column].gameObject.SetActive(visible);
            _ownCells[column].gameObject.SetActive(visible);
            for (var row = 0; row < 10; ++row) _cells[row, column].gameObject.SetActive(visible);
            if (!visible) continue;
            var cellWidth = column == PlayerColumn ? playerWidth : _columnWidths[column] * numericScale;
            LayoutCell(_headers[column], column, x, headerY, cellWidth, header, BoardStyle.LabelFont, header);
            LayoutCell(_ownCells[column], column, x, personalY, cellWidth, personalHeight, bodyFont, column == PlayerColumn ? _playerLineHeight : _bodyLineHeight);
            for (var row = 0; row < 10; ++row)
            {
                var cell = _cells[row, column];
                LayoutCell(cell, column, x, headerY + header + row * rowHeight, cellWidth, rowHeight, bodyFont, column == PlayerColumn ? _playerLineHeight : _bodyLineHeight);
            }
            x += cellWidth;
        }
        Place(_ownStatus.rectTransform, padding + gap, personalY, width - padding * 2 - gap, personalHeight);
        FitText(_ownStatus, BoardStyle.LabelFont);
        Place(_status.rectTransform, padding + gap, footerY, width - padding * 2 - gap, footer);
        FitText(_status, BoardStyle.LabelFont);
        HideHint();
    }

    private void MeasureTypography()
    {
        // Stable widths for six-digit ranks, ten-digit scores, percentages and large PP/AP with a marker.
        var samples = new[] { "888888", "WWWWWWWWWW", "8,888,888,888", "100.00%", "88888.8?", "88888.8?", "88888.8?" };
        for (var column = 0; column < samples.Length; ++column)
        {
            var sample = _cells[0, column];
            sample.fontSize = BoardStyle.BodyFont;
            var header = _headers[column];
            header.fontSize = BoardStyle.LabelFont;
            _columnWidths[column] = Mathf.Max(MeasureText(sample, samples[column]).x, MeasureText(header, header.text).x)
                + 2 * BoardStyle.Gap;
        }
        var player = _cells[0, PlayerColumn];
        _bodyLineHeight = MeasureText(player, "Ag").y;
        _playerLineHeight = _bodyLineHeight;
        foreach (var (_, value) in TypographySamples)
            _playerLineHeight = Mathf.Max(_playerLineHeight, MeasureText(player, value).y);
    }

    private static Vector2 MeasureText(TMP_Text text, string value) =>
        text.GetPreferredValues(value, float.PositiveInfinity, float.PositiveInfinity);

    private static void LayoutCell(TMP_Text text, int column, float x, float y, float width, float height, float font,
        float lineHeight)
    {
        text.alignment = column == PlayerColumn ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.MidlineRight;
        Place(text.rectTransform, x + BoardStyle.Gap, y, width - 2 * BoardStyle.Gap, height);
        text.enableAutoSizing = false;
        text.fontSize = font;
        // Taller text layout margins leave the physical row and its hit area unchanged.
        var extra = Mathf.Max(0, lineHeight + .1f - height) / 2;
        text.margin = new Vector4(0, -extra, 0, -extra);
    }

    internal void RenderRatings(MapContext? map, IReadOnlyDictionary<RatingProvider, RatingMapMetadata> ratings)
    {
        for (var i = 0; i < _ratingLabels.Length; ++i)
        {
            var provider = (RatingProvider)i;
            var name = provider == RatingProvider.BeatLeader ? "BL" : provider == RatingProvider.ScoreSaber ? "SS" : "AS";
            ratings.TryGetValue(provider, out var metadata);
            if (metadata?.Key.Map.Equals(map) != true) metadata = null;
            var value = metadata?.Difficulty;
            _ratingLabels[i].text = map == null ? "" : name + " · " + (metadata?.Status ?? "Unknown")
                + (value.HasValue ? " " + value.Value.ToString("F2", CultureInfo.InvariantCulture)
                    : "");
            if (i < _stars.Length) _stars[i].gameObject.SetActive(map != null && value.HasValue);
            SetHint(_ratingHints[i], map == null ? "" : provider + " · "
                + (provider == RatingProvider.AccSaberReloaded ? "Complexity" : "Stars")
                + (metadata == null ? "" : "\nLast confirmed " + metadata.ConfirmedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)));
            if (provider == RatingProvider.ScoreSaber) _scoreSaberAwardsPoints = metadata?.Ranking == MapRanking.Ranked;
        }
        if (_page?.Query.Provider != RatingProvider.ScoreSaber || !_page.Map.Equals(map)) return;
        for (var i = 0; i < _page.Rows.Count; ++i)
            _cells[i, _primaryPointsColumn].text = FormatPrimaryPoints(_page.Rows[i].Pp);
        UpdateOwnRow();
        UpdateHints();
    }

    private string FormatPrimaryPoints(double? points) =>
        (_provider != RatingProvider.ScoreSaber || _scoreSaberAwardsPoints ? points : null)
            ?.ToString("F1", CultureInfo.InvariantCulture) ?? "—";

    internal void SetPointsColumns(PointsColumns columns)
    {
        if (_pointsColumns == columns) return;
        _pointsColumns = columns;
        UpdateOwnRow();
        UpdateStatus();
        SetBounds(_bounds);
        UpdateHints();
    }

    internal void SetScoreVisible(bool visible)
    {
        if (_scoreVisible == visible) return;
        _scoreVisible = visible;
        SetBounds(_bounds);
    }

    private bool IsColumnVisible(int column) => column switch
    {
        2 => _scoreVisible,
        4 => (_pointsColumns & PointsColumns.BeatLeader) != 0,
        5 => (_pointsColumns & PointsColumns.ScoreSaber) != 0,
        6 => (_pointsColumns & PointsColumns.AccSaber) != 0,
        _ => true
    };

    internal void Render(LeaderboardState state, RatingProvider provider)
    {
        if (ReferenceEquals(state, _state) && provider == _provider) return;
        if (state.Page != null && ReferenceEquals(state.Page, _page) && provider == _provider)
        {
            _state = state;
            UpdateStatus();
            SetHint(_statusHint, HintText(-2, 0));
            HideHint();
            return;
        }
        _provider = provider;
        _state = state; _page = state.Page; _secondary = null; _personal = null;
        HideHint();
        for (var i = 0; i < 10; ++i)
        {
            var row = _page != null && i < _page.Rows.Count ? _page.Rows[i] : null;
            _cells[i, 0].text = row?.Rank.ToString(CultureInfo.InvariantCulture) ?? "";
            _cells[i, 1].text = row == null ? "" : SafeName(row.Name);
            _cells[i, 1].color = BoardStyle.Text;
            _cells[i, 2].text = row?.ModifiedScore.ToString("N0", CultureInfo.InvariantCulture) ?? "";
            _cells[i, 3].text = row == null ? "" : (row.Accuracy * 100).ToString("F2", CultureInfo.InvariantCulture) + "%";
            _cells[i, _primaryPointsColumn].text = row == null ? "" : FormatPrimaryPoints(row.Pp);
            _cells[i, _otherPointsColumn].text = _cells[i, 6].text = "";
        }
        UpdateOwnRow();
        UpdateStatus();
        UpdateHints();
    }

    internal void RenderSecondary(EnrichmentSnapshot snapshot)
    {
        if (!ReferenceEquals(snapshot.Page, _page) || ReferenceEquals(snapshot, _secondary)) return;
        var previous = _secondary;
        _secondary = snapshot;
        for (var i = 0; i < snapshot.Rows.Count; ++i)
        {
            var row = snapshot.Rows[i];
            var old = previous?.Rows[i];
            if (!ReferenceEquals(old?.OtherRating, row.OtherRating))
            {
                _cells[i, _otherPointsColumn].text = Format(row.OtherRating);
                SetHint(_cellHints[i, _otherPointsColumn], HintText(i, _otherPointsColumn));
            }
            if (!ReferenceEquals(old?.AccSaber, row.AccSaber))
            {
                _cells[i, 6].text = Format(row.AccSaber);
                SetHint(_cellHints[i, 6], HintText(i, 6));
            }
        }
        if (_ownPageRow >= 0)
        {
            var row = snapshot.Rows[_ownPageRow];
            var old = previous?.Rows[_ownPageRow];
            if (!ReferenceEquals(old?.OtherRating, row.OtherRating))
            {
                _ownCells[_otherPointsColumn].text = Format(row.OtherRating);
                SetHint(_ownHints[_otherPointsColumn], HintText(-1, _otherPointsColumn));
            }
            if (!ReferenceEquals(old?.AccSaber, row.AccSaber))
            {
                _ownCells[6].text = Format(row.AccSaber);
                SetHint(_ownHints[6], HintText(-1, 6));
            }
        }
        UpdateStatus();
    }

    internal void RenderPersonal(PersonalScoreSnapshot snapshot)
    {
        if (!ReferenceEquals(snapshot.Page, _page) || ReferenceEquals(_personal, snapshot)) return;
        _personal = snapshot;
        UpdateOwnRow();
        for (var column = 4; column < 7; ++column)
            SetHint(_ownHints[column], HintText(-1, column));
    }

    private void UpdateOwnRow()
    {
        _ownPageRow = -1;
        foreach (var cell in _ownCells) cell.text = "";
        if (_page == null) { _ownStatus.text = ""; return; }
        if (_personal?.Status != PersonalStatus.Available || _personal.Score == null)
        {
            _ownStatus.text = _personal?.Status switch
            {
                PersonalStatus.NoIdentity => "Your score · platform ID unavailable",
                PersonalStatus.NotFound => "Your score · no result for this ID",
                PersonalStatus.IdentityMismatch => "Your score · linked profile ID differs",
                PersonalStatus.Unsupported => "Your score · unsupported context",
                PersonalStatus.Error => "Your score · unavailable · Refresh to retry",
                _ => "Your score · loading…"
            };
            return;
        }
        _ownStatus.text = "";
        var score = _personal.Score;
        _ownCells[0].text = score.Rank > 0 && (_personal.FromPage || _personal.Page.Query.Selection == LeaderboardScope.Global)
            ? score.Rank.Value.ToString(CultureInfo.InvariantCulture) : "—";
        _ownCells[1].text = "You";
        _ownCells[2].text = score.Score.ToString("N0", CultureInfo.InvariantCulture);
        _ownCells[3].text = (score.Accuracy * 100).ToString("F2", CultureInfo.InvariantCulture) + "%";
        _ownCells[_primaryPointsColumn].text = FormatPrimaryPoints(score.Points);
        if (_personal.Secondary != null)
        {
            _ownCells[_otherPointsColumn].text = Format(_personal.Secondary.OtherRating);
            _ownCells[6].text = Format(_personal.Secondary.AccSaber);
        }
        for (var i = 0; i < _page.Rows.Count; ++i)
        {
            if (_page.Rows[i].Player.ProfileId != score.Player.ProfileId || _page.Rows[i].ScoreId != score.ScoreId) continue;
            _ownPageRow = i;
            _cells[i, 1].color = BoardStyle.Accent;
            if (_secondary != null)
            {
                _ownCells[_otherPointsColumn].text = Format(_secondary.Rows[i].OtherRating);
                _ownCells[6].text = Format(_secondary.Rows[i].AccSaber);
            }
            break;
        }
    }

    private void UpdateStatus()
    {
        if (_replayStatus != null) { _status.text = _replayStatus; return; }
        if (_page == null) { _status.text = _state?.Message ?? ""; return; }
        if (_page.Rows.Count == 0)
        {
            _status.text = _page.Provider + (_page.TotalPages > 0 && _page.PageNumber > _page.TotalPages
                ? " · page unavailable · use Last" : " · no scores");
            return;
        }
        var pending = 0; var errors = 0;
        if (_secondary != null)
            foreach (var row in _secondary.Rows)
                for (var i = 0; i < 2; ++i)
                {
                    if (!IsColumnVisible(i == 0 ? _otherPointsColumn : 6)) continue;
                    var cell = i == 0 ? row.OtherRating : row.AccSaber;
                    if (cell.Status == SecondaryStatus.Loading) ++pending;
                    if (cell.Status == SecondaryStatus.Error) ++errors;
                }
        _status.text = (_page.Provider == "BeatLeader" ? "BL" : "SS") + " · " + _page.PageNumber + "/" + _page.TotalPages
            + (_state?.FromCache == true ? " · cached" : "")
            + (pending > 0 ? " · loading " + pending : "") + (errors > 0 ? " · errors " + errors : "");
    }

    private string HintText(int row, int column)
    {
        if (!IsColumnVisible(column)) return "";
        if (row == -2)
        {
            if (_page == null) return "";
            var pageInfo = _page.TotalPages == 0 ? "No pages" : $"Page {_page.PageNumber}/{_page.TotalPages}";
            if (_state?.FromCache == true) pageInfo += " · cached scores";
            return _page.Provider + " · " + pageInfo + "\n" + _page.Map.Difficulty + " / " + _page.Map.Mode;
        }
        if (row == -1)
        {
            if (_personal?.Status != PersonalStatus.Available) return "";
            if (column == _primaryPointsColumn) return _page == null ? "" : PrimaryPointsHint(_page, _personal.Score?.Points, personal: true);
            var secondary = _ownPageRow >= 0 ? _secondary?.Rows[_ownPageRow] : _personal.Secondary;
            var cell = column == _otherPointsColumn ? secondary?.OtherRating : secondary?.AccSaber;
            return cell == null ? "" : SecondaryHint(cell);
        }
        if (_page == null || row >= _page.Rows.Count) return "";
        if (column == 1)
        {
            var score = _page.Rows[row];
            if (_page.Query.Provider == RatingProvider.BeatLeader && HasBeatLeaderReplay && score.BeatLeaderReplayUri != null
                && (CanStartReplay || !HasScoreSaberReplay))
                return CanStartReplay ? "Click to watch BL replay" : "Click to verify BL replay";
            return CanCheckReplay(_page, score)
                ? (_page.Query.Provider == RatingProvider.BeatLeader
                    ? "Click to try this player's SS replay" : "Click to watch SS replay")
                : "";
        }
        if (column == _primaryPointsColumn)
            return PrimaryPointsHint(_page, _page.Rows[row].Pp, personal: false);
        if (_secondary == null) return "";
        return SecondaryHint(column == _otherPointsColumn ? _secondary.Rows[row].OtherRating : _secondary.Rows[row].AccSaber);
    }

    internal void CheckReplayAt(int index)
    {
        if (_page == null || index >= _page.Rows.Count) return;
        var row = _page.Rows[index];
        if (CanCheckReplay(_page, row)) VerifyReplay?.Invoke(_page, row);
    }

    private bool CanCheckReplay(LeaderboardPage page, ScoreRow row) =>
        page.Query.Provider == RatingProvider.ScoreSaber ? HasScoreSaberReplay && row.HasScoreSaberReplay
        : (HasBeatLeaderReplay && row.BeatLeaderReplayUri != null) || (HasScoreSaberReplay && page.Map.Mode == "Standard");

    internal void SetReplayStatus(string? status)
    {
        if (_replayStatus == status) return;
        _replayStatus = status;
        UpdateStatus();
    }

    private string PrimaryPointsHint(LeaderboardPage page, double? points, bool personal)
    {
        var title = page.Provider + (personal ? " · your PP\n" : " · primary PP\n");
        if (page.Query.Provider == RatingProvider.ScoreSaber && !_scoreSaberAwardsPoints)
            return title + "See SS map status above the table.";
        if (points.HasValue) return title + points.Value.ToString("F2", CultureInfo.InvariantCulture) + " PP";
        return title + "PP unavailable for this result.";
    }

    private static string SecondaryHint(SecondaryCell cell) =>
        cell.Provider + ": " + (cell.FromCache ? "cached " : "") + cell.Status + "\n" + (cell.Status == SecondaryStatus.Available
                ? "Actual points. ? means the same play is NOT confirmed."
                : cell.Status == SecondaryStatus.IdentityMismatch ? "Returned account ID differs; points are not attributed."
                : cell.Status == SecondaryStatus.Unranked ? "Map is unranked; PP is not applicable."
                : cell.Status == SecondaryStatus.NotFound ? "No score returned for this ID/map. Linked accounts may differ."
                : cell.Status == SecondaryStatus.UnknownMetric ? "Score exists, but points were not supplied."
                : cell.Status == SecondaryStatus.Loading ? "Waiting for the service."
                : cell.Status == SecondaryStatus.Unsupported ? "This score or map context is not supported." : "Service unavailable. Refresh to retry.");

    private static HMUI.HoverHint CreateHint(TMP_Text text)
    {
        var hint = BeatSaberUI.DiContainer.InstantiateComponent<HMUI.HoverHint>(text.gameObject);
        hint.enabled = false;
        return hint;
    }

    private static void SetHint(HMUI.HoverHint? hint, string text)
    {
        if (hint == null) return;
        if (hint.text != text) hint.text = text;
        var enabled = text.Length > 0;
        if (hint.enabled != enabled) hint.enabled = enabled;
    }

    private void UpdateHints()
    {
        SetHint(_statusHint, HintText(-2, 0));
        for (var row = 0; row < 10; ++row) SetHint(_cellHints[row, 1], HintText(row, 1));
        for (var column = 4; column < 7; ++column)
        {
            SetHint(_ownHints[column], HintText(-1, column));
            for (var row = 0; row < 10; ++row)
                SetHint(_cellHints[row, column], HintText(row, column));
        }
    }

    internal void HideHint()
    {
        foreach (var hint in _controlHints)
            if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
        foreach (var hint in _ratingHints)
            if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
        if (_statusHint != null) BeatSaberUI.HoverHintController.HideHintInstant(_statusHint);
        foreach (var hint in _ownHints)
            if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
        foreach (var hint in _cellHints)
            if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
    }
    private static string Format(SecondaryCell cell) => cell.Status switch
    {
        SecondaryStatus.Loading => "…",
        SecondaryStatus.Hidden => "",
        SecondaryStatus.Available => cell.Score!.Points!.Value.ToString("F1", CultureInfo.InvariantCulture) + "?",
        SecondaryStatus.Error => "!", SecondaryStatus.IdentityMismatch => "≠", SecondaryStatus.Unsupported => "n/a", _ => "—"
    };
    private static string SafeName(string name) => name.Replace('\r', ' ').Replace('\n', ' ').Replace('\u2028', ' ').Replace('\u2029', ' ');
    private static void FitText(TMP_Text text, float maximum)
    {
        // TMP checks full font line metrics before applying Ellipsis, not just visible glyph height.
        // Let its layout fit the actual font/fallback into each fixed rect instead of guessing a ratio.
        text.fontSizeMin = 1.5f;
        text.fontSizeMax = maximum;
        text.fontSize = maximum;
        text.enableAutoSizing = true;
    }

    private static TMP_Text CreateText(RectTransform parent, string text)
    {
        var result = BeatSaberUI.CreateText(parent, text, Vector2.zero, Vector2.one);
        result.color = BoardStyle.Text;
        result.richText = false; result.enableWordWrapping = false; result.enableAutoSizing = false; result.raycastTarget = false;
        result.alignment = TextAlignmentOptions.MidlineLeft; result.overflowMode = TextOverflowModes.Ellipsis;
        return result;
    }
    private static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0, 1); rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y); rect.sizeDelta = new Vector2(width, height);
    }
}

internal sealed class ReplayCheckClick : MonoBehaviour, IPointerClickHandler
{
    internal BoardTable Table = null!;
    internal int Row;
    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left) Table.CheckReplayAt(Row);
    }
}
