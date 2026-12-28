using System;
using System.Globalization;
using BoardX.Core;
using BeatSaberMarkupLanguage;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

[Flags]
internal enum ScoreDetailsColumns { None = 0, Time = 1, Mistakes = 2, Pauses = 4, Country = 8, Clans = 16, Avatar = 32, Modifiers = 64 }

internal sealed partial class BoardTable
{
    private enum Column { Rank, Player, Score, Accuracy, Points, Time, Mistakes, Pauses, Count }

    private sealed class ColumnSpec(string header, string minimum, string preferred, TextAlignmentOptions alignment,
        Func<BoardTable, bool> visible, Func<RowData, CellValue>? format = null, bool hasHint = false,
        float fontSize = BoardStyle.BodyFont, float? width = null)
    {
        internal string Header { get; } = header;
        internal string Minimum { get; } = minimum;
        internal string Preferred { get; } = preferred;
        internal TextAlignmentOptions Alignment { get; } = alignment;
        internal Func<BoardTable, bool> Visible { get; } = visible;
        internal Func<RowData, CellValue> Format { get; } = format ?? (_ => new CellValue(""));
        internal bool HasHint { get; } = hasHint;
        internal float FontSize { get; } = fontSize;
        internal float? Width { get; } = width;
    }

    private readonly struct RowData(int? rank, string name, long score, double accuracy, string? time,
        ScorePlayDetails details, RatingProvider provider, DateTimeOffset now)
    {
        internal readonly int? Rank = rank;
        internal readonly string Name = name;
        internal readonly long Score = score;
        internal readonly double Accuracy = accuracy;
        internal readonly string? Time = time;
        internal readonly ScorePlayDetails Details = details;
        internal readonly RatingProvider Provider = provider;
        internal readonly DateTimeOffset Now = now;
    }

    private readonly struct CellValue(string text, Color32? color = null, string hint = "")
    {
        internal readonly string Text = text;
        internal readonly Color32? Color = color;
        internal readonly string Hint = hint;
    }

    private const string Missing = "\u2014";
    private const TextAlignmentOptions Right = TextAlignmentOptions.MidlineRight;
    private static readonly ColumnSpec[] Columns =
    {
        new("#", "8888", "888888", Right, _ => true, row => Number(row.Rank), fontSize: 2.4f, width: 4.1f),
        new("Player", "WWWWWW", "WWWWWWWWWW", TextAlignmentOptions.MidlineLeft, _ => true, row => new(row.Name), fontSize: 3f, width: 27.7f),
        new("Score", "8,888,888", "8,888,888,888", Right, table => table._scoreVisible,
            row => new(row.Score.ToString("N0", CultureInfo.InvariantCulture),
                hint: row.Score.ToString("N0", CultureInfo.InvariantCulture)), true),
        new("Accuracy", "100.00%", "100.00%", Right, _ => true,
            row => new((row.Accuracy * 100).ToString("F2", CultureInfo.InvariantCulture) + "%"), fontSize: 3f, width: 11.5f),
        new("PP / AP", "8888.88*", "88888.88*", Right, table => table._pointsColumns != PointsColumns.None, hasHint: true, fontSize: 3f, width: 25.4f),
        new("Time", "8 months", "58 minutes", Right, table => table.HasDetail(ScoreDetailsColumns.Time), Time, true, fontSize: 2.4f, width: 8.7f),
        new("Mistakes", "888+", "8888+", Right, table => table.HasDetail(ScoreDetailsColumns.Mistakes), Mistakes, true, fontSize: 2.8f, width: 3.9f),
        new("Pauses", "88", "888", Right, table => table.HasDetail(ScoreDetailsColumns.Pauses), row => new(Number(row.Details.Pauses).Text,
            row.Details.Pauses.HasValue ? null : BoardStyle.Secondary,
            row.Details.Pauses?.ToString(CultureInfo.InvariantCulture) ?? "Pauses unavailable."), true, width: 2.5f)
    };

    private const int PointsColumn = (int)Column.Points;
    private const string PointsSeparator = " / ";
    private RatingProvider OtherPointsProvider => _provider == RatingProvider.BeatLeader
        ? RatingProvider.ScoreSaber : RatingProvider.BeatLeader;

    private bool ShowsPoints(RatingProvider provider) => (_pointsColumns & (provider switch
    {
        RatingProvider.BeatLeader => PointsColumns.BeatLeader,
        RatingProvider.ScoreSaber => PointsColumns.ScoreSaber,
        _ => PointsColumns.AccSaber
    })) != 0;

    private readonly float[] _minimumWidths = new float[(int)Column.Count];
    private ScoreDetailsColumns _details;
    private bool HasDetail(ScoreDetailsColumns value) => (_details & value) != 0;

    internal void SetDetailsColumns(ScoreDetailsColumns selection)
    {
        if (_details == selection) return;
        var showTime = !HasDetail(ScoreDetailsColumns.Time) && (selection & ScoreDetailsColumns.Time) != 0;
        _details = selection;
        SetBounds(_bounds);
        if (showTime && _page != null)
        {
            var now = DateTimeOffset.UtcNow;
            for (var row = 0; row < _page.Rows.Count; ++row)
                Paint(_cells[row, (int)Column.Time], Time(new RowData(null, "", 0, 0,
                    _page.Rows[row].Timeset, default, _provider, now)));
            if (_personal?.Score is { } score)
                Paint(_ownCells[(int)Column.Time], Time(new RowData(null, "", 0, 0, score.Timeset, default, _provider, now)));
        }
        UpdateProfileIdentity();
        UpdateHints();
    }

    private static CellValue Number(int? count) =>
        count.HasValue ? new(count.Value.ToString(CultureInfo.InvariantCulture)) : new(Missing, BoardStyle.Secondary);

    private static CellValue Time(RowData row)
    {
        if (ScoreDisplay.ResultTime(row.Provider, row.Time) is not { } date) return new(Missing, BoardStyle.Secondary);
        var text = ScoreDisplay.RelativeTime(date, row.Now);
        var label = row.Provider == RatingProvider.ScoreSaber ? "ScoreSaber createdAt" : "BeatLeader timeset";
        return new(text, text == Missing ? BoardStyle.Secondary : null,
            text + "\n" + label + "\n" + date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
    }

    private static CellValue Mistakes(RowData row)
    {
        var detail = row.Details;
        var result = ScoreDisplay.Mistakes(detail);
        string Count(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "Unavailable";
        var fullCombo = detail.FullCombo is true ? "Yes" : detail.FullCombo is false ? "No" : "Unavailable";
        return new(result.Text, result.FullCombo ? BoardStyle.FullCombo : result.HasErrors ? BoardStyle.Mistakes
            : result.Text == Missing ? BoardStyle.Secondary : null,
            $"Bad Cuts: {Count(detail.BadCuts)}\nMissed Notes: {Count(detail.MissedNotes)}\n" +
            $"Bomb Cuts: {Count(detail.BombCuts)}\nWall Hits: {Count(detail.WallsHit)}\nFull Combo: {fullCombo}");
    }

    private static void Paint(TMP_Text cell, CellValue value)
    {
        cell.text = value.Text;
        cell.color = value.Color ?? BoardStyle.Text;
    }

    private void PaintPoints(TMP_Text cell, double? primaryPoints, SecondaryRow? secondary)
    {
        var text = "";
        if (ShowsPoints(_provider) && (_provider != RatingProvider.ScoreSaber || _scoreSaberRanking != MapRanking.Unranked)
            && (_provider != RatingProvider.BeatLeader || primaryPoints.HasValue || !BeatLeaderUnranked()))
            Append(ScoreDisplay.Points(_provider, _provider != RatingProvider.ScoreSaber || _scoreSaberAwardsPoints ? primaryPoints : null));
        AppendSecondary(secondary?.OtherRating);
        AppendSecondary(secondary?.AccSaber);
        if (cell.text != text) cell.text = text;

        void AppendSecondary(SecondaryCell? value)
        {
            if (value != null && ShowsPoints(value.Provider)
                && value.Status is not (SecondaryStatus.NotFound or SecondaryStatus.Unranked or SecondaryStatus.Unsupported or SecondaryStatus.Hidden))
                Append(ScoreDisplay.Points(value));
        }

        void Append((string Text, RatingProvider? ColorProvider) value)
        {
            if (text.Length > 0) text += PointsSeparator;
            var color = value.ColorProvider is { } provider ? BoardStyle.Points(provider) : BoardStyle.Secondary;
            text += "<color=#" + ColorUtility.ToHtmlStringRGB(color) + ">" + value.Text + "</color>";
        }
    }

    private bool BeatLeaderUnranked()
    {
        if (_page == null) return false;
        if (_beatLeaderMetadata is { } metadata && metadata.Key.Map.Equals(_page.Map))
        {
            if (metadata.Ranking == MapRanking.Unranked) return true;
            if (metadata.Ranking == MapRanking.Ranked) return false;
        }
        return _page.BeatLeaderStatus is 0 or 1 or 4 or 5 or 6 or 7;
    }

    private void MeasurePointsWidth()
    {
        var count = (ShowsPoints(RatingProvider.BeatLeader) ? 1 : 0)
            + (ShowsPoints(RatingProvider.ScoreSaber) ? 1 : 0)
            + (ShowsPoints(RatingProvider.AccSaberReloaded) ? 1 : 0);
        var definition = Columns[PointsColumn];
        var cell = _cells[0, PointsColumn];
        var font = cell.fontSize;
        cell.fontSize = BoardStyle.LabelFont;
        var headerWidth = MeasureText(cell, definition.Header).x;
        cell.fontSize = BoardStyle.BodyFont;
        var separator = Mathf.Max(0, count - 1) * MeasureText(cell, PointsSeparator).x;
        _minimumWidths[PointsColumn] = Mathf.Max(headerWidth, count * MeasureText(cell, definition.Minimum).x + separator) + 2 * BoardStyle.Gap;
        _columnWidths[PointsColumn] = Mathf.Max(headerWidth, count * MeasureText(cell, definition.Preferred).x + separator) + 2 * BoardStyle.Gap;
        cell.fontSize = font;
    }

    private const int BadgeLimit = 3;
    private const float BadgeFont = 2.4f;
    private const float FlagWidth = 6f;
    private const float FlagHeight = 3f;
    private CountryFlags? _flags;
    private readonly PlayerDecoration?[] _decorations = new PlayerDecoration?[BoardStyle.RowCount + 1];
    private readonly TMP_Text?[] _modifierLabels = new TMP_Text?[BoardStyle.RowCount + 1];
    private float _playerX;
    private float _playerWidth;

    private sealed class PlayerDecoration
    {
        internal FlagCell? Country;
        internal AvatarSlot? Avatar;
        internal readonly Badge?[] Badges = new Badge?[BadgeLimit];
    }

    private sealed class FlagCell(Image image, HMUI.HoverHint hint)
    {
        internal readonly Image Image = image;
        internal readonly HMUI.HoverHint Hint = hint;
    }

    private sealed class Badge(Image background, TMP_Text text, HMUI.HoverHint hint)
    {
        internal readonly Image Background = background;
        internal readonly TMP_Text Text = text;
        internal readonly HMUI.HoverHint Hint = hint;
    }

    private void UpdatePlayerDetails()
    {
        for (var row = 0; row < BoardStyle.RowCount; ++row)
        {
            var result = _page != null && row < _page.Rows.Count ? _page.Rows[row] : null;
            var hidden = result != null && PlayerHidden(_provider, result.Player.ProfileId);
            var name = result == null ? "" : hidden ? "Hidden player" : SafeName(result.Name);
            _cells[row, PlayerColumn].text = name;
            LayoutPlayer(row, hidden ? null : result?.Profile, name, result?.Modifiers);
        }
        var score = _personalRow.Separate ? _personal?.Score : null;
        LayoutPlayer(BoardStyle.RowCount, score?.Profile, score == null ? "" : "You", score?.Modifiers);
    }

    private void OnEnable()
    {
        if (_root != null && HasDetail(ScoreDetailsColumns.Country)) UpdatePlayerDetails();
    }

    private void LayoutPlayer(int row, ScoreProfile? profile, string name, string? modifiers)
    {
        var modifierLabel = _modifierLabels[row];
        var modifierText = HasDetail(ScoreDetailsColumns.Modifiers) && !string.IsNullOrWhiteSpace(modifiers)
            ? SafeName(modifiers!).Trim() : "";
        if (modifierLabel != null) modifierLabel.gameObject.SetActive(false);
        var decoration = _decorations[row];
        if (profile == null && name.Length == 0 && modifierText.Length == 0)
        {
            if (decoration == null) return;
            decoration.Avatar?.Clear();
            LayoutFlag(_rowParents[row], decoration, null, 0, 0, 0);
            foreach (var badge in decoration.Badges)
            {
                if (badge == null) continue;
                SetHint(badge.Hint, "");
                badge.Background.gameObject.SetActive(false);
            }
            return;
        }
        var nameCell = row < BoardStyle.RowCount ? _cells[row, PlayerColumn] : _ownCells[PlayerColumn];
        var rect = nameCell.rectTransform;
        if (_playerWidth <= 2 * BoardStyle.Gap || rect.rect.height <= 0) return;
        var y = -rect.anchoredPosition.y;
        var height = rect.rect.height;
        var left = _playerX + BoardStyle.Gap;
        var width = _playerWidth - 2 * BoardStyle.Gap;
        var showCountry = HasDetail(ScoreDetailsColumns.Country);
        var showAvatar = HasDetail(ScoreDetailsColumns.Avatar) && name.Length > 0;
        if (modifierText.Length > 0)
        {
            // Leave space for text even when optional decorations fill a narrow player column.
            var decorationBudget = width - BoardStyle.ControlWidth;
            showCountry &= decorationBudget >= FlagWidth + BoardStyle.Gap;
            showAvatar &= decorationBudget >= 4 + BoardStyle.Gap + (showCountry ? FlagWidth + BoardStyle.Gap : 0);
        }
        var country = showCountry ? CountryFlagCatalog.Normalize(profile?.Country) : null;
        var flag = country != null && _root.gameObject.activeInHierarchy ? (_flags ??= new CountryFlags()).Get(country) : null;
        var clans = HasDetail(ScoreDetailsColumns.Clans) ? profile?.Clans : null;
        if (decoration == null && (flag != null || clans?.Count > 0 || showAvatar))
            decoration = _decorations[row] = new PlayerDecoration();
        if (showAvatar)
        {
            var avatar = decoration!.Avatar ??= new AvatarSlot(_graphics, _icons, _rowParents[row], row == BoardStyle.RowCount ? "you" : "table");
            Place(avatar.Bounds, left, y + (height - 4) / 2, 4, 4);
            avatar.Set(Images, AvatarSource.From(profile), _avatarsVisible);
            left += 4 + BoardStyle.Gap;
            width = Mathf.Max(0, width - 4 - BoardStyle.Gap);
        }
        else decoration?.Avatar?.Clear();
        if (decoration != null)
            LayoutFlag(_rowParents[row], decoration, flag, left, y, height);
        if (showCountry)
        {
            left += FlagWidth + BoardStyle.Gap;
            width = Mathf.Max(0, width - FlagWidth - BoardStyle.Gap);
        }

        var modifierWidth = 0f;
        var modifierGap = Mathf.Min(BoardStyle.Gap, width / 8);
        if (modifierText.Length > 0)
        {
            if (modifierLabel == null)
            {
                modifierLabel = _modifierLabels[row] = CreateText(_rowParents[row], "");
                modifierLabel.color = BoardStyle.Secondary;
                modifierLabel.overflowMode = TextOverflowModes.Overflow;
            }
            modifierLabel.text = modifierText;
            modifierLabel.fontSize = BoardStyle.LabelFont;

            var preferredWidth = Mathf.Max(BoardStyle.Gap, MeasureText(modifierLabel, modifierText).x);
            var nameReserve = name.Length == 0 ? 0 : Mathf.Min(MeasureText(nameCell, "WW").x, width / 3);
            modifierWidth = Mathf.Min(preferredWidth + modifierGap, width - nameReserve - modifierGap);
            modifierLabel.fontSize *= Mathf.Min(1, (modifierWidth - modifierGap) / preferredWidth);
            width -= modifierWidth + modifierGap;
        }

        if (decoration != null)
        {
            var budget = width * .35f;
            var badgeWidth = 0f;
            Badge? lastVisible = null;
            var visibleCount = 0;
            for (var i = 0; i < BadgeLimit; ++i)
            {
                if (clans == null || i >= clans.Count || budget <= 0)
                {
                    if (decoration.Badges[i] is { } hidden) hidden.Background.gameObject.SetActive(false);
                    continue;
                }
                var badge = decoration.Badges[i] ??= CreateBadge(_rowParents[row]);
                var clan = clans[i];
                var label = SafeName(clan.Tag);
                var size = Mathf.Min(8, MeasureText(badge.Text, label).x + 1);
                if (badgeWidth + size + BoardStyle.Gap > budget)
                {
                    badge.Background.gameObject.SetActive(false);
                    budget = 0;
                    continue;
                }
                badge.Text.text = label;
                var rgb = clan.Color ?? BoardStyle.ClanFallback;
                badge.Background.color = new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
                badge.Text.color = ScoreDisplay.UseDarkBadgeText(rgb) ? Color.black : Color.white;
                SetHint(badge.Hint, clan.Name ?? clan.Tag);
                badge.Background.gameObject.SetActive(true);
                lastVisible = badge;
                ++visibleCount;
                badgeWidth += size + BoardStyle.Gap;
                Place(badge.Background.rectTransform, badgeWidth - size, y + (height - 3.5f) / 2, size, 3.5f);
                Place(badge.Text.rectTransform, .5f, 0, size - 1, 3.5f);
            }

            if (lastVisible != null && clans is { } available && available.Count > visibleCount)
                SetHint(lastVisible.Hint, lastVisible.Hint.text + "\n+" + (available.Count - visibleCount) + " more");

            if (badgeWidth > 0)
            {
                width -= badgeWidth;
                var afterName = left + Mathf.Min(width, MeasureText(nameCell, name).x);
                if (modifierWidth > 0) afterName += modifierWidth + modifierGap;
                foreach (var badge in decoration.Badges)
                    if (badge?.Background.gameObject.activeSelf == true)
                        badge.Background.rectTransform.anchoredPosition += Vector2.right * afterName;
            }
        }
        if (modifierWidth > 0 && modifierLabel != null)
        {
            var afterName = left + Mathf.Min(width, MeasureText(nameCell, name).x);
            Place(modifierLabel.rectTransform, afterName + modifierGap, y, modifierWidth, height);
            modifierLabel.gameObject.SetActive(true);
        }
        Place(rect, left, y, width, height);
    }

    private void LayoutFlag(RectTransform parent, PlayerDecoration decoration, CountryFlags.Flag? flag, float left, float y, float rowHeight)
    {
        if (decoration.Country == null)
        {
            if (flag == null) return;
            var image = _graphics.Panel(parent, null, Color.white, input: true);
            var hint = BeatSaberUI.DiContainer.InstantiateComponent<HMUI.HoverHint>(image.gameObject);
            decoration.Country = new FlagCell(image, hint);
        }

        var cell = decoration.Country;
        if (cell.Image.sprite != flag?.Sprite)
        {
            BeatSaberUI.HoverHintController.HideHintInstant(cell.Hint);
            cell.Image.sprite = flag?.Sprite;
        }
        SetHint(cell.Hint, flag?.Name ?? "");
        var visible = flag != null;
        if (cell.Image.gameObject.activeSelf != visible) cell.Image.gameObject.SetActive(visible);
        if (flag == null) return;
        var (width, height) = CountryFlagCatalog.Fit(flag.Width, flag.Height, FlagWidth, FlagHeight);
        Place(cell.Image.rectTransform, left + (FlagWidth - width) / 2, y + (rowHeight - height) / 2, width, height);
    }

    private Badge CreateBadge(RectTransform parent)
    {
        var background = _graphics.Panel(parent, _rounded, BoardStyle.Secondary);
        var text = CreateText(background.rectTransform, "");
        text.alignment = TextAlignmentOptions.Midline;
        text.fontSize = BadgeFont;
        text.raycastTarget = true;
        return new Badge(background, text, CreateHint(text));
    }

    private void HidePlayerHints()
    {
        foreach (var decoration in _decorations)
            if (decoration != null)
            {
                if (decoration.Country is { } cell) BeatSaberUI.HoverHintController.HideHintInstant(cell.Hint);
                foreach (var badge in decoration.Badges)
                    if (badge != null) BeatSaberUI.HoverHintController.HideHintInstant(badge.Hint);
            }
    }
}
