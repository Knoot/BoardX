using System;
using System.Globalization;
using BoardX.Core;
using BeatSaberMarkupLanguage;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BoardX.UI;

// Fixed, clipped viewport. No preferred-size layout and no shared HMUI tooltip objects.
internal sealed class BoardTable : MonoBehaviour
{
    private readonly TMP_Text[,] _cells = new TMP_Text[10, 7];
    private readonly TMP_Text[] _headers = new TMP_Text[7];
    private readonly TMP_Text[] _ownCells = new TMP_Text[7];
    private TMP_Text _ownStatus = null!;
    private PersonalScoreSnapshot? _personal;
    private readonly float[] _fractions = { .075f, .25f, .17f, .14f, .12f, .12f, .125f };
    private RectTransform _root = null!;
    private TMP_Text _status = null!;
    private RectTransform _popup = null!;
    private TMP_Text _popupText = null!;
    private LeaderboardPage? _page;
    private EnrichmentSnapshot? _secondary;
    private LeaderboardState? _state;
    private RatingProvider _provider;

    internal void Initialize(RectTransform root)
    {
        _root = root;
        _root.anchorMin = _root.anchorMax = _root.pivot = new Vector2(.5f, .5f);
        _root.anchoredPosition = Vector2.zero;
        _root.gameObject.AddComponent<RectMask2D>();
        var labels = new[] { "#", "Player", "Score", "Accuracy", "BL PP", "SS PP", "AS AP" };
        for (var column = 0; column < 7; ++column)
        {
            _headers[column] = CreateText(root, labels[column]);
            for (var row = 0; row < 10; ++row)
            {
                var cell = _cells[row, column] = CreateText(root, "");
                if (column >= 4)
                {
                    cell.raycastTarget = true;
                    var hover = cell.gameObject.AddComponent<BoardCellHover>();
                    hover.Table = this; hover.Row = row; hover.Column = column;
                }
            }
        }
        for (var column = 0; column < 7; ++column)
        {
            var cell = _ownCells[column] = CreateText(root, "");
            cell.color = new Color(.55f, .9f, 1);
            if (column >= 4)
            {
                cell.raycastTarget = true;
                var hover = cell.gameObject.AddComponent<BoardCellHover>();
                hover.Table = this; hover.Row = -1; hover.Column = column;
            }
        }
        _ownStatus = CreateText(root, "");
        _status = CreateText(root, "Select a custom map.");
        _status.raycastTarget = true;
        var statusHover = _status.gameObject.AddComponent<BoardCellHover>();
        statusHover.Table = this; statusHover.Row = -2;
        var popupObject = new GameObject("BoardX details", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        popupObject.layer = root.gameObject.layer;
        _popup = (RectTransform)popupObject.transform;
        _popup.SetParent(root, false);
        var background = popupObject.GetComponent<Image>();
        background.color = new Color(.04f, .05f, .09f, .97f);
        background.raycastTarget = false;
        _popupText = CreateText(_popup, "");
        _popupText.enableWordWrapping = true;
        _popup.gameObject.SetActive(false);
        SetBounds(new Vector2(80, 46));
    }

    internal void SetBounds(Vector2 size)
    {
        if (_root == null) return;
        var width = size.x > 10 ? Mathf.Min(size.x, 90) : 80;
        var height = size.y > 10 ? Mathf.Min(size.y, 46) : 46;
        _root.sizeDelta = new Vector2(width, height);
        const float padding = 1;
        const float header = 3.5f;
        const float footer = 3;
        const float personalHeight = 4;
        var rowHeight = (height - padding * 2 - header - footer - personalHeight) / 10;
        var personalY = padding + header + rowHeight * 10;
        var x = padding;
        for (var column = 0; column < 7; ++column)
        {
            var cellWidth = (width - padding * 2) * _fractions[column];
            Place(_headers[column].rectTransform, x, padding, cellWidth, header);
            FitText(_headers[column], 2.2f);
            Place(_ownCells[column].rectTransform, x, personalY, cellWidth, personalHeight);
            FitText(_ownCells[column], 2.3f);
            for (var row = 0; row < 10; ++row)
            {
                var cell = _cells[row, column];
                Place(cell.rectTransform, x, padding + header + row * rowHeight, cellWidth, rowHeight);
                FitText(cell, 2.3f);
            }
            x += cellWidth;
        }
        Place(_ownStatus.rectTransform, padding, personalY, width - padding * 2, personalHeight);
        FitText(_ownStatus, 2.2f);
        Place(_status.rectTransform, padding, height - padding - footer, width - padding * 2, footer);
        FitText(_status, 2.1f);
        Place(_popup, padding + 1, header + 5, width - padding * 2 - 2, 13);
        Place(_popupText.rectTransform, 1, 1, _popup.sizeDelta.x - 2, 11);
        FitText(_popupText, 2.4f);
    }

    internal void Render(LeaderboardState state, RatingProvider provider)
    {
        if (ReferenceEquals(state, _state) && provider == _provider) return;
        if (state.Page != null && ReferenceEquals(state.Page, _page) && provider == _provider)
        {
            _state = state;
            UpdateStatus();
            return;
        }
        _provider = provider;
        _state = state; _page = state.Page; _secondary = null; _personal = null;
        HideHint();
        _headers[4].text = provider == RatingProvider.BeatLeader ? "BL PP" : "SS PP";
        _headers[5].text = provider == RatingProvider.BeatLeader ? "SS PP" : "BL PP";
        for (var i = 0; i < 10; ++i)
        {
            var row = _page != null && i < _page.Rows.Count ? _page.Rows[i] : null;
            _cells[i, 0].text = row?.Rank.ToString(CultureInfo.InvariantCulture) ?? "";
            _cells[i, 1].text = row == null ? "" : SafeName(row.Name);
            _cells[i, 1].color = Color.white;
            _cells[i, 2].text = row?.ModifiedScore.ToString("N0", CultureInfo.InvariantCulture) ?? "";
            _cells[i, 3].text = row == null ? "" : (row.Accuracy * 100).ToString("F2", CultureInfo.InvariantCulture) + "%";
            _cells[i, 4].text = row == null ? "" : row.Pp?.ToString("F1", CultureInfo.InvariantCulture) ?? "—";
            _cells[i, 5].text = _cells[i, 6].text = "";
        }
        UpdateOwnRow();
        UpdateStatus();
    }

    internal void RenderSecondary(EnrichmentSnapshot snapshot)
    {
        if (!ReferenceEquals(snapshot.Page, _page) || ReferenceEquals(snapshot, _secondary)) return;
        _secondary = snapshot;
        for (var i = 0; i < snapshot.Rows.Count; ++i)
        {
            _cells[i, 5].text = Format(snapshot.Rows[i].OtherRating);
            _cells[i, 6].text = Format(snapshot.Rows[i].AccSaber);
        }
        UpdateOwnRow();
        UpdateStatus();
    }

    internal void RenderPersonal(PersonalScoreSnapshot snapshot)
    {
        if (!ReferenceEquals(snapshot.Page, _page) || ReferenceEquals(_personal, snapshot)) return;
        _personal = snapshot;
        UpdateOwnRow();
    }

    private void UpdateOwnRow()
    {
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
        _ownCells[0].text = score.Rank > 0 ? score.Rank.Value.ToString(CultureInfo.InvariantCulture) : "—";
        _ownCells[1].text = "You";
        _ownCells[2].text = score.Score.ToString("N0", CultureInfo.InvariantCulture);
        _ownCells[3].text = (score.Accuracy * 100).ToString("F2", CultureInfo.InvariantCulture) + "%";
        _ownCells[4].text = score.Points?.ToString("F1", CultureInfo.InvariantCulture) ?? "—";
        if (_personal.Secondary != null)
        {
            _ownCells[5].text = Format(_personal.Secondary.OtherRating);
            _ownCells[6].text = Format(_personal.Secondary.AccSaber);
        }
        for (var i = 0; i < _page.Rows.Count; ++i)
        {
            if (_page.Rows[i].Player.ProfileId != score.Player.ProfileId || _page.Rows[i].ScoreId != score.ScoreId) continue;
            _cells[i, 1].color = new Color(.55f, .9f, 1);
            if (_secondary != null)
            {
                _ownCells[5].text = Format(_secondary.Rows[i].OtherRating);
                _ownCells[6].text = Format(_secondary.Rows[i].AccSaber);
            }
            break;
        }
    }

    private void UpdateStatus()
    {
        if (_page == null) { _status.text = _state?.Message ?? ""; return; }
        var metadata = _page.Metadata;
        var rating = metadata == null ? "" : " · " + metadata.DisplayStatus
            + (metadata.Stars.HasValue ? " " + metadata.Stars.Value.ToString("F2", CultureInfo.InvariantCulture) + " stars" : "");
        if (_page.BeatLeaderStars is double blStars)
            rating = " · " + blStars.ToString("F2", CultureInfo.InvariantCulture) + " BL stars";
        if (_page.BeatLeaderStatus is int blStatus)
            rating = " · BL " + BeatLeaderStatusLabel(blStatus) + rating;
        if (_state?.MapMetadataPending == true)
            rating = " · map info loading…";
        else if (_page.Query.Provider == RatingProvider.BeatLeader && rating.Length == 0)
            rating = " · map info unavailable";
        if (_page.Rows.Count == 0) { _status.text = _page.Provider + " · no scores" + rating; return; }
        var pending = 0; var errors = 0;
        if (_secondary != null)
            foreach (var row in _secondary.Rows)
                for (var i = 0; i < 2; ++i)
                {
                    var cell = i == 0 ? row.OtherRating : row.AccSaber;
                    if (cell.Status == SecondaryStatus.Loading) ++pending;
                    if (cell.Status == SecondaryStatus.Error) ++errors;
                }
        _status.text = (_page.Provider == "BeatLeader" ? "BL" : "SS") + " · " + _page.PageNumber + "/" + _page.TotalPages
            + rating
            + (metadata == null && _page.Ranking == RankingStatus.Unranked ? " · unranked" : "")
            + (_page.Ranking == RankingStatus.Unknown ? " · PP unknown" : "")
            + (pending > 0 ? " · loading " + pending : "") + (errors > 0 ? " · errors " + errors : "");
    }

    private static string BeatLeaderStatusLabel(int status) => status switch
    {
        0 => "unranked", 1 => "nominated", 2 => "qualified", 3 => "ranked",
        4 => "unrankable", 5 => "outdated", 6 => "event", 7 => "OST",
        _ => "status unknown"
    };

    internal void ShowHint(int row, int column)
    {
        if (row == -2)
        {
            var metadata = _page?.Metadata;
            if (metadata == null) return;
            _popupText.text = "ScoreSaber · active realm\n" + metadata.DisplayStatus
                + (metadata.Stars.HasValue ? " · " + metadata.Stars.Value.ToString("F2", CultureInfo.InvariantCulture) + " SS stars" : " · stars unavailable")
                + "\nSS stars use a separate scale from BL and AS.";
            _popup.gameObject.SetActive(true); _popup.SetAsLastSibling();
            return;
        }
        if (row == -1)
        {
            if (_personal == null) return;
            var cell = column == 5 ? _personal.Secondary?.OtherRating : _personal.Secondary?.AccSaber;
            _popupText.text = column == 4 ? "Your primary result\n" + _personal.Reason
                : cell == null ? "Secondary points for your row\nReused from the displayed page when available."
                : cell.Provider + ": " + cell.Status + "\n" + cell.Reason;
            _popup.gameObject.SetActive(true); _popup.SetAsLastSibling();
            return;
        }
        if (_page == null || row >= _page.Rows.Count) return;
        if (column == 4)
            _popupText.text = _page.Provider + ": primary score PP.\n" + (_page.Ranking == RankingStatus.Unranked
                ? "Map is unranked; PP is not applicable." : _page.Rows[row].Pp.HasValue ? "Actual points supplied by the service." : "Points are unavailable for this context.");
        else
        {
            if (_secondary == null) return;
            var cell = column == 5 ? _secondary.Rows[row].OtherRating : _secondary.Rows[row].AccSaber;
            _popupText.text = cell.Provider + ": " + (cell.FromCache ? "cached " : "") + cell.Status + "\n" + (cell.Status == SecondaryStatus.Available
                ? "Actual points. ? means the same play is NOT confirmed."
                : cell.Status == SecondaryStatus.IdentityMismatch ? "Returned account ID differs; points are not attributed."
                : cell.Status == SecondaryStatus.Unranked ? "Map is unranked; PP is not applicable."
                : cell.Status == SecondaryStatus.NotFound ? "No score returned for this ID/map. Linked accounts may differ."
                : cell.Status == SecondaryStatus.UnknownMetric ? "Score exists, but points were not supplied."
                : cell.Status == SecondaryStatus.Loading ? "Waiting for the service."
                : cell.Status == SecondaryStatus.Unsupported ? "This score or map context is not supported." : "Service unavailable. Refresh to retry.");
        }
        _popup.gameObject.SetActive(true);
        _popup.SetAsLastSibling();
    }

    internal void HideHint() { if (_popup != null) _popup.gameObject.SetActive(false); }
    private void OnDisable() => HideHint();
    private static string Format(SecondaryCell cell) => cell.Status switch
    {
        SecondaryStatus.Loading => "…",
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

internal sealed class BoardCellHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    internal BoardTable Table = null!;
    internal int Row;
    internal int Column;
    public void OnPointerEnter(PointerEventData eventData) => Table.ShowHint(Row, Column);
    public void OnPointerExit(PointerEventData eventData) => Table.HideHint();
}
