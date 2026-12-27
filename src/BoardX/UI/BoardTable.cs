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
    private readonly TMP_Text[,] _cells = new TMP_Text[BoardStyle.RowCount, (int)Column.Count];
    private readonly TMP_Text[] _headers = new TMP_Text[(int)Column.Count];
    private readonly TMP_Text[] _ownCells = new TMP_Text[(int)Column.Count];
    private PersonalScoreSnapshot? _personal;
    private PersonalRowState _personalRow = new(PersonalRowPlacement.Hidden);
    private readonly float[] _columnWidths = new float[(int)Column.Count];
    private const int PlayerColumn = (int)Column.Player;
    private RectTransform _root = null!;
    private TMP_Text _status = null!;
    private readonly TMP_Text[] _ratingLabels = new TMP_Text[3];
    private readonly HMUI.HoverHint?[] _ratingHints = new HMUI.HoverHint?[3];
    private bool _scoreSaberAwardsPoints;
    private readonly HMUI.HoverHint?[,] _cellHints = new HMUI.HoverHint?[BoardStyle.RowCount, (int)Column.Count];
    private readonly HMUI.HoverHint?[] _ownHints = new HMUI.HoverHint?[(int)Column.Count];
    private HMUI.HoverHint? _statusHint;
    private LeaderboardPage? _page;
    private EnrichmentSnapshot? _secondary;
    private LeaderboardState? _state;
    private RatingProvider _provider;
    private PointsColumns _pointsColumns = PointsColumns.All;
    private bool _scoreVisible = true;
    private int _primaryPointsColumn => PointsColumn(_provider);
    private int _otherPointsColumn => PointsColumn(_provider == RatingProvider.BeatLeader ? RatingProvider.ScoreSaber : RatingProvider.BeatLeader);
    private Rect _bounds;
    private bool _columnsConstrained;
    private float _bodyLineHeight;
    private float _playerLineHeight;
    internal bool HasScores => _page?.Rows.Count > 0;
    internal ReplayTabController? Replay;
    internal Func<BeatmapKey?>? ReplayKey;
    private readonly RectTransform[] _rowParents = new RectTransform[BoardStyle.RowCount + 1];
    private ScoreOverviewModal? _overview;
    private int _overviewRow;
    internal GameObject OverviewParent = null!;
    internal Func<LeaderboardPage, bool>? CanOpenOverview;
    internal ScoreAnalyticsService? ScoreAnalytics;
    internal Action<string>? OverviewError;
    internal Action<string>? OverviewDebug;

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
        for (var column = 0; column < Columns.Length; ++column)
        {
            _headers[column] = CreateText(root, Columns[column].Header);
            _headers[column].color = BoardStyle.Secondary;
            for (var row = 0; row < BoardStyle.RowCount; ++row)
            {
                var cell = _cells[row, column] = CreateText(_rowParents[row], "");
                if (Columns[column].HasHint)
                {
                    _cellHints[row, column] = CreateHint(cell);
                }
            }
        }
        for (var column = 0; column < Columns.Length; ++column)
        {
            var cell = _ownCells[column] = CreateText(_rowParents[BoardStyle.RowCount], "");
            cell.color = BoardStyle.Text;
            if (Columns[column].HasHint)
            {
                _ownHints[column] = CreateHint(cell);
            }
        }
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
        _ratingLabels[(int)RatingProvider.BeatLeader].gameObject.AddComponent<MapSkillPointer>().Table = this;
        MeasureTypography();
        _rowParents[BoardStyle.RowCount].gameObject.SetActive(false);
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
        const float gap = BoardStyle.Gap;
        const float headerY = BoardStyle.TableHeaderTop;
        const float height = BoardStyle.ContentHeight;
        const float rowHeight = BoardStyle.RowHeight;
        const float personalHeight = BoardStyle.YouHeight;
        const float bodyFont = BoardStyle.BodyFont;
        _bounds = area;
        // The first view activation can precede attachment to the game screen.
        _root.gameObject.SetActive(area.width > 2 * padding);
        if (!_root.gameObject.activeSelf) return;
        var width = Mathf.Min(area.width, BoardStyle.DefaultWidth);
        _root.localScale = Vector3.one;
        _root.anchoredPosition = new Vector2(area.center.x, area.yMin + height / 2);
        _root.sizeDelta = new Vector2(width, height);
        _overview?.UpdateBounds();
        LayoutChrome(width, headerY);
        var x = padding;
        var columnSpace = width - 2 * padding;
        var minimum = 0f;
        var preferred = 0f;
        var flagSpace = HasDetail(ScoreDetailsColumns.Country) ? FlagWidth + gap : 0f;
        for (var column = 0; column < Columns.Length; ++column)
            if (IsColumnVisible(column))
            {
                minimum += _minimumWidths[column];
                preferred += _columnWidths[column];
            }
        minimum += flagSpace;
        preferred += flagSpace;
        var fit = Mathf.Clamp01((columnSpace - minimum) / Mathf.Max(1, preferred - minimum));
        var tight = Mathf.Min(1, columnSpace / minimum);
        _columnsConstrained = tight < 1;
        var playerWidth = columnSpace;
        for (var column = 0; column < Columns.Length; ++column)
            if (column != PlayerColumn && IsColumnVisible(column))
                playerWidth -= Mathf.Lerp(_minimumWidths[column], _columnWidths[column], fit) * tight;
        for (var column = 0; column < Columns.Length; ++column)
        {
            var visible = IsColumnVisible(column);
            _headers[column].gameObject.SetActive(visible);
            _ownCells[column].gameObject.SetActive(visible);
            for (var row = 0; row < BoardStyle.RowCount; ++row) _cells[row, column].gameObject.SetActive(visible);
            if (!visible) continue;
            var cellWidth = column == PlayerColumn ? playerWidth : Mathf.Lerp(_minimumWidths[column], _columnWidths[column], fit) * tight;
            if (column == PlayerColumn) { _playerX = x; _playerWidth = cellWidth; }
            LayoutCell(_headers[column], column, x, headerY, cellWidth, header, BoardStyle.LabelFont, header);
            LayoutCell(_ownCells[column], column, x, 0, cellWidth, personalHeight, bodyFont, column == PlayerColumn ? _playerLineHeight : _bodyLineHeight);
            for (var row = 0; row < BoardStyle.RowCount; ++row)
            {
                var cell = _cells[row, column];
                LayoutCell(cell, column, x, 0, cellWidth, rowHeight, bodyFont, column == PlayerColumn ? _playerLineHeight : _bodyLineHeight);
            }
            x += cellWidth;
        }
        UpdatePlayerDetails();
        if (_page != null) UpdateStatus();
        HideHint();
    }

    private void MeasureTypography()
    {
        for (var column = 0; column < Columns.Length; ++column)
        {
            var definition = Columns[column];
            var sample = _cells[0, column];
            sample.fontSize = BoardStyle.BodyFont;
            var header = _headers[column];
            header.fontSize = BoardStyle.LabelFont;
            var headerWidth = MeasureText(header, header.text).x;
            _minimumWidths[column] = Mathf.Max(MeasureText(sample, definition.Minimum).x, headerWidth) + 2 * BoardStyle.Gap;
            _columnWidths[column] = Mathf.Max(MeasureText(sample, definition.Preferred).x, headerWidth) + 2 * BoardStyle.Gap;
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
        text.alignment = Columns[column].Alignment;
        Place(text.rectTransform, x + BoardStyle.Gap, y, Mathf.Max(0, width - 2 * BoardStyle.Gap), height);
        text.enableAutoSizing = false;
        text.fontSize = font;
        ApplyTextLineHeight(text, lineHeight, height);
    }

    internal static void ApplyTextLineHeight(TMP_Text text, float lineHeight, float height)
    {
        // Taller text layout margins leave the physical row and its hit area unchanged.
        var extra = Mathf.Max(0, lineHeight + .1f - height) / 2;
        text.margin = new Vector4(0, -extra, 0, -extra);
    }

    internal void RenderRatings(MapContext? map, IReadOnlyDictionary<RatingProvider, RatingMapMetadata> ratings)
    {
        for (var i = 0; i < _ratingLabels.Length; ++i)
        {
            var provider = (RatingProvider)i;
            ratings.TryGetValue(provider, out var metadata);
            if (metadata?.Key.Map.Equals(map) != true) metadata = null;
            if (provider == RatingProvider.BeatLeader)
            {
                SetBeatLeaderRating(map, metadata);
                continue;
            }
            var name = provider == RatingProvider.ScoreSaber ? "SS" : "AS";
            var value = metadata?.Difficulty;
            _ratingLabels[i].text = map == null ? "" : name + " · " + (metadata?.Status ?? "Unknown")
                + (value.HasValue ? " " + value.Value.ToString("F2", CultureInfo.InvariantCulture)
                    : "");
            if (i < _stars.Length) _stars[i].gameObject.SetActive(map != null && value.HasValue);
            SetHint(_ratingHints[i], map == null ? "" : RatingHint(provider, metadata));
            if (provider == RatingProvider.ScoreSaber) _scoreSaberAwardsPoints = metadata?.Ranking == MapRanking.Ranked;
        }
        if (_page?.Query.Provider != RatingProvider.ScoreSaber || !_page.Map.Equals(map)) return;
        for (var i = 0; i < _page.Rows.Count; ++i)
            PaintPrimaryPoints(_cells[i, _primaryPointsColumn], _page.Rows[i].Pp);
        UpdateOwnRow();
        _overview?.UpdatePoints(_scoreSaberAwardsPoints);
        UpdateHints();
    }

    private void PaintPrimaryPoints(TMP_Text cell, double? points) =>
        PaintPoints(cell, _provider, _provider != RatingProvider.ScoreSaber || _scoreSaberAwardsPoints ? points : null);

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

    private bool IsColumnVisible(int column) => Columns[column].Visible(this);

    internal void Render(LeaderboardState state, RatingProvider provider)
    {
        if (ReferenceEquals(state, _state) && provider == _provider) return;
        if (state.Page != null && ReferenceEquals(state.Page, _page) && provider == _provider)
        {
            _state = state;
            UpdateMyReplay();
            UpdateStatus();
            SetHint(_statusHint, HintText(-2, 0));
            HideHint();
            return;
        }
        _provider = provider;
        _state = state; _page = state.Page; _secondary = null; _personal = null;
        CloseOverview();
        UpdateMyReplay();
        HideHint();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < BoardStyle.RowCount; ++i)
        {
            var row = _page != null && i < _page.Rows.Count ? _page.Rows[i] : null;
            _rowSurfaces[i].raycastTarget = row != null;
            var values = row == null ? default : new RowData(_page!.DisplayRank(i), SafeName(row.Name), row.ModifiedScore,
                row.Accuracy, row.Timeset, row.PlayDetails, _provider, now);
            for (var column = 0; column < Columns.Length; ++column)
            {
                var cell = _cells[i, column];
                if (_cellHints[i, column] != null) cell.raycastTarget = row != null;
                Paint(cell, row == null || Columns[column].Rating.HasValue ? new CellValue("") : Columns[column].Format(values));
            }
            if (row != null) PaintPrimaryPoints(_cells[i, _primaryPointsColumn], row.Pp);
        }
        UpdateOwnRow();
        UpdatePlayerDetails();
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
                PaintSecondary(_cells[i, _otherPointsColumn], row.OtherRating);
                SetHint(_cellHints[i, _otherPointsColumn], HintText(i, _otherPointsColumn));
            }
            if (!ReferenceEquals(old?.AccSaber, row.AccSaber))
            {
                PaintSecondary(_cells[i, (int)Column.AccSaber], row.AccSaber);
                SetHint(_cellHints[i, (int)Column.AccSaber], HintText(i, (int)Column.AccSaber));
            }
        }
        UpdateStatus();
    }

    internal void RenderPersonal(PersonalScoreSnapshot snapshot)
    {
        if (!ReferenceEquals(snapshot.Page, _page)) return;
        if (snapshot.Status == PersonalStatus.Available && CanUsePersonal?.Invoke(snapshot) == false)
        {
            ClearPersonal();
            return;
        }
        if (ReferenceEquals(_personal, snapshot) && !_myReplayInvalidated) return;
        var close = _overviewRow == -1 && (snapshot.Status != PersonalStatus.Available || !ReferenceEquals(snapshot.Score, _personal?.Score));
        _personal = snapshot;
        _myReplayInvalidated = false;
        if (close) CloseOverview();
        UpdateMyReplay();
        UpdateOwnRow();
        UpdateStatus();
        UpdateHints();
    }

    internal Func<PersonalScoreSnapshot, bool>? CanUsePersonal;
    internal Action? CheckPersonal;

    internal void ClearPersonal()
    {
        if (_personal == null) return;
        _personal = null;
        if (_overviewRow == -1) CloseOverview();
        HideHint();
        UpdateMyReplay();
        UpdateOwnRow();
        UpdateStatus();
        UpdateHints();
    }

    private bool CanUseCurrentPersonal() => _personal is { Status: PersonalStatus.Available } snapshot
        && CanUsePersonal?.Invoke(snapshot) != false;

    internal void CheckPersonalInteraction()
    {
        CheckPersonal?.Invoke();
        if (_personal is { Status: PersonalStatus.Available } && !CanUseCurrentPersonal()) ClearPersonal();
    }

    private void UpdateOwnRow()
    {
        var previous = _personalRow;
        _personalRow = PersonalRowState.Resolve(_page, _personal);
        if (previous.PageRow >= 0)
            _rowSurfaces[previous.PageRow].color = RowBackground(previous.PageRow);
        if (_personalRow.PageRow >= 0)
            _rowSurfaces[_personalRow.PageRow].color = BoardStyle.You;
        var moved = (previous.Placement == PersonalRowPlacement.Above) != (_personalRow.Placement == PersonalRowPlacement.Above);
        if (moved && _root.gameObject.activeSelf) LayoutRows(_root.rect.width);
        var interactive = _personalRow.Separate;
        if (moved || previous.Separate != interactive) HideHint();
        _rowParents[BoardStyle.RowCount].gameObject.SetActive(interactive);
        _ownSurface.raycastTarget = interactive;
        for (var column = 0; column < Columns.Length; ++column)
            if (_ownHints[column] != null) _ownCells[column].raycastTarget = interactive;
        if (!interactive)
        {
            LayoutPlayer(BoardStyle.RowCount, null, "");
            return;
        }
        foreach (var cell in _ownCells) Paint(cell, new CellValue(""));
        var score = _personal!.Score!;
        var values = new RowData(_personalRow.Rank, "You", score.Score, score.Accuracy, score.Timeset,
            score.PlayDetails, _provider, DateTimeOffset.UtcNow);
        for (var column = 0; column < Columns.Length; ++column)
            if (!Columns[column].Rating.HasValue) Paint(_ownCells[column], Columns[column].Format(values));
        LayoutPlayer(BoardStyle.RowCount, score.Profile, "You");
        PaintPrimaryPoints(_ownCells[_primaryPointsColumn], score.Points);
        if (_personal.Secondary != null)
        {
            PaintSecondary(_ownCells[_otherPointsColumn], _personal.Secondary.OtherRating);
            PaintSecondary(_ownCells[(int)Column.AccSaber], _personal.Secondary.AccSaber);
        }
    }

    private string PersonalStatusText() => _personal?.Status switch
    {
        PersonalStatus.Available => "",
        PersonalStatus.NoIdentity => "You · platform ID unavailable",
        PersonalStatus.NotFound => "You · no result",
        PersonalStatus.IdentityMismatch => "You · profile ID differs",
        PersonalStatus.Unsupported => "You · unsupported context",
        PersonalStatus.Error => "You · unavailable · Refresh to retry",
        _ => "You · loading…"
    };

    private void UpdateStatus()
    {
        if (_page == null) { _status.text = _state?.Message ?? ""; return; }
        var personalStatus = PersonalStatusText();
        var personalSuffix = personalStatus.Length == 0 ? "" : " · " + personalStatus;
        if (_page.Rows.Count == 0)
        {
            _status.text = _page.Provider + (_page.TotalPages > 0 && _page.PageNumber > _page.TotalPages
                ? " · page unavailable · use Last" : " · no scores") + personalSuffix;
            return;
        }
        var pending = 0; var errors = 0;
        if (_secondary != null)
            foreach (var row in _secondary.Rows)
                for (var i = 0; i < 2; ++i)
                {
                    if (!IsColumnVisible(i == 0 ? _otherPointsColumn : (int)Column.AccSaber)) continue;
                    var cell = i == 0 ? row.OtherRating : row.AccSaber;
                    if (cell.Status == SecondaryStatus.Loading) ++pending;
                    if (cell.Status == SecondaryStatus.Error) ++errors;
                }
        _status.text = (_page.Provider == "BeatLeader" ? "BL" : "SS") + " · " + _page.PageNumber + "/" + _page.TotalPages
            + (_state?.FromCache == true ? " · cached" : "")
            + (_columnsConstrained ? " · columns limited by width" : "")
            + (pending > 0 ? " · loading " + pending : "") + (errors > 0 ? " · errors " + errors : "") + personalSuffix;
    }

    private string HintText(int row, int column)
    {
        if (!IsColumnVisible(column)) return "";
        if (row == -2)
        {
            if (_page == null) return "";
            var pageInfo = _page.TotalPages == 0 ? "No pages" : $"Page {_page.PageNumber}/{_page.TotalPages}";
            if (_state?.FromCache == true) pageInfo += " · cached scores";
            var personalStatus = PersonalStatusText();
            return _page.Provider + " · " + pageInfo + "\n" + _page.Map.Difficulty + " / " + _page.Map.Mode
                + (personalStatus.Length == 0 ? "" : "\n" + personalStatus + "\n" + (_personal?.Reason ?? "Waiting for your result."));
        }
        if (row == -1 && !_personalRow.Separate) return "";
        if (!Columns[column].Rating.HasValue)
        {
            if (row == -1 && _personal?.Score is { } personal)
                return Columns[column].Format(new RowData(null, "", personal.Score, personal.Accuracy,
                    personal.Timeset, personal.PlayDetails, _provider, DateTimeOffset.UtcNow)).Hint;
            if (_page != null && row >= 0 && row < _page.Rows.Count)
            {
                var result = _page.Rows[row];
                return Columns[column].Format(new RowData(result.Rank, "", result.ModifiedScore, result.Accuracy,
                    result.Timeset, result.PlayDetails, _provider, DateTimeOffset.UtcNow)).Hint;
            }
            return "";
        }
        if (row == -1)
        {
            if (_personal?.Status != PersonalStatus.Available) return "";
            if (column == _primaryPointsColumn) return _page == null ? "" : PrimaryPointsHint(_page, _personal.Score?.Points, personal: true);
            var secondary = _personal.Secondary;
            var cell = column == _otherPointsColumn ? secondary?.OtherRating : secondary?.AccSaber;
            return cell == null ? "" : SecondaryHint(cell);
        }
        if (_page == null || row >= _page.Rows.Count) return "";
        if (column == _primaryPointsColumn)
            return PrimaryPointsHint(_page, _page.Rows[row].Pp, personal: false);
        if (_secondary == null) return "";
        return SecondaryHint(column == _otherPointsColumn ? _secondary.Rows[row].OtherRating : _secondary.Rows[row].AccSaber);
    }

    internal void OpenOverview(int index)
    {
        if (index == -1) CheckPersonalInteraction();
        if (_page == null || OverviewParent == null || CanOpenOverview?.Invoke(_page) != true || _overview?.IsShown == true
            || index == -1 && !CanUseCurrentPersonal()
            || ScoreOverview.Select(_page, _personal, index) is not { } score) return;
        try
        {
            HideHint();
            var page = _page;
            var personal = index == -1 ? _personal : null;
            var country = CountryFlagCatalog.Normalize(score.Profile?.Country);
            var flag = country == null ? null : (_flags ??= new CountryFlags()).Get(country);
            (_overview ??= new ScoreOverviewModal(_graphics, _icons, this, OverviewDebug, Replay, ScoreAnalytics, Images, UpdateMyReplay))
                .Show(OverviewParent, score, flag, _scoreSaberAwardsPoints, ReplayKey?.Invoke(),
                    () => ReferenceEquals(_page, page) && CanOpenOverview?.Invoke(page) == true
                        && (personal == null || CanUsePersonal?.Invoke(personal) != false), Prestige, PrestigeOptions,
                    () => VerifiedBeatLeaderProfile, () => ContextualPrestige(index));
            _overviewRow = index;
            UpdateMyReplay();
        }
        catch (Exception error)
        {
            _overview?.Dispose();
            _overview = null;
            OverviewError?.Invoke(error.Message);
        }
    }

    internal void CloseOverview() => _overview?.Hide();

    private SecondaryScore? ContextualPrestige(int index)
    {
        var cell = index == -1 ? _personal?.Secondary?.OtherRating
            : _secondary is { } enrichment && index < enrichment.Rows.Count ? enrichment.Rows[index].OtherRating : null;
        return cell?.IdentityMatch?.Status == IdentityMatch.ExactMatch ? cell.Score : null;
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
                ? (cell.Score?.Points?.ToString("F2", CultureInfo.InvariantCulture) ?? "") + " · Actual points. " + ScoreDisplay.PlayMatchHint(cell.PlayMatch)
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
        for (var column = 0; column < Columns.Length; ++column)
        {
            if (!Columns[column].HasHint) continue;
            SetHint(_ownHints[column], HintText(-1, column));
            for (var row = 0; row < BoardStyle.RowCount; ++row)
                SetHint(_cellHints[row, column], HintText(row, column));
        }
    }

    internal void HideHint()
    {
        SetMapSkillHovered(false);
        _providerButton?.ResetHover();
        foreach (var hint in _controlHints)
            if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
        foreach (var hint in _ratingHints)
            if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
        if (_statusHint != null) BeatSaberUI.HoverHintController.HideHintInstant(_statusHint);
        foreach (var hint in _ownHints)
            if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
        foreach (var hint in _cellHints)
            if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
        HidePlayerHints();
        if (_myReplayHint != null) BeatSaberUI.HoverHintController.HideHintInstant(_myReplayHint);
        _profilePrestigeIcon?.HideHint();
        if (_experienceHint != null && _experience.gameObject.activeSelf)
            BeatSaberUI.HoverHintController.HideHintInstant(_experienceHint);
        foreach (var hint in _profileHints)
            if (hint != null) BeatSaberUI.HoverHintController.HideHintInstant(hint);
    }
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

    internal static TMP_Text CreateText(RectTransform parent, string text)
    {
        var result = BeatSaberUI.CreateText(parent, text, Vector2.zero, Vector2.one);
        result.color = BoardStyle.Text;
        result.richText = false; result.enableWordWrapping = false; result.enableAutoSizing = false; result.raycastTarget = false;
        result.alignment = TextAlignmentOptions.MidlineLeft; result.overflowMode = TextOverflowModes.Ellipsis;
        return result;
    }
    internal static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0, 1); rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y); rect.sizeDelta = new Vector2(width, height);
    }
}

internal sealed class ScoreRowClick : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler
{
    internal BoardTable Table = null!;
    internal int Row;
    public void OnPointerEnter(PointerEventData eventData)
    {
        if (Row == -1) Table.CheckPersonalInteraction();
    }
    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left) Table.OpenOverview(Row);
    }
}
