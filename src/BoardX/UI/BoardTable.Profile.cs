using System.Globalization;
using BeatSaberMarkupLanguage;
using BoardX.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    private const float ProfileHeight = 9.35f;
    private readonly TMP_Text[,] _profileText = new TMP_Text[4, 3];
    private readonly HMUI.HoverHint[,] _profileHints = new HMUI.HoverHint[3, 3];
    private readonly PlayerProfileSnapshot?[] _profileSnapshots = new PlayerProfileSnapshot?[3];
    private Image _profileSurface = null!, _profileAvatar = null!, _profilePrestige = null!, _profileFlag = null!;
    private Image _profileReplay = null!, _profileReplayIcon = null!;
    private TMP_Text _profileName = null!;

    private void CreateProfile(RectTransform root)
    {
        _profileSurface = _graphics.Panel(root, _rounded, BoardStyle.Surface);
        var panel = _profileSurface.rectTransform;
        _profileAvatar = _graphics.Panel(panel, _rounded, BoardStyle.Alternate);
        _profilePrestige = _graphics.Panel(panel, _rounded, BoardStyle.Secondary);
        _profileFlag = _graphics.Panel(panel, null, Color.white);
        _profileFlag.preserveAspect = true;
        _profileFlag.enabled = false;
        _profileName = CreateText(panel, "—");
        _profileReplay = _graphics.Panel(panel, _rounded, BoardStyle.Alternate);
        _profileReplayIcon = _graphics.Panel(_profileReplay.rectTransform, null, BoardStyle.Secondary);
        _profileReplayIcon.sprite = _icons.Get("next");
        _profileReplayIcon.preserveAspect = true;
        _profileReplayIcon.rectTransform.anchorMin = new Vector2(.35f, .25f);
        _profileReplayIcon.rectTransform.anchorMax = new Vector2(.65f, .75f);
        _profileReplayIcon.rectTransform.offsetMin = _profileReplayIcon.rectTransform.offsetMax = Vector2.zero;
        var headings = new[] { "Global", "Country", "Total" };
        for (var column = 0; column < 3; column++)
        for (var row = 0; row < 4; row++)
        {
            var label = _profileText[row, column] = CreateText(panel, row == 0 ? headings[column] : "—");
            label.alignment = TextAlignmentOptions.Center;
            label.color = row == 0 ? BoardStyle.Text : BoardStyle.Points((RatingProvider)(row - 1));
            if (row == 0) continue;
            label.raycastTarget = true;
            _profileHints[row - 1, column] = BeatSaberUI.DiContainer.InstantiateComponent<HMUI.HoverHint>(label.gameObject);
        }
    }

    private void LayoutProfile(float x, float y, float width)
    {
        Place(_profileSurface.rectTransform, x, y, width, ProfileHeight);
        var identity = width * .415f;
        var metrics = width * .40f;
        Place(_profileAvatar.rectTransform, .6f, .55f, 6.4f, 6.4f);
        Place(_profilePrestige.rectTransform, 5.65f, 5.6f, 1.7f, 1.7f);
        Place(_profileFlag.rectTransform, 7.8f, 1.1f, 2.8f, 2.1f);
        Place(_profileName.rectTransform, 11f, .55f, Mathf.Max(1, identity - 11.35f), 3.5f);
        FitText(_profileName, 2.8f);
        Place(_profileReplay.rectTransform, identity + metrics + BoardStyle.Gap, .55f,
            Mathf.Max(1, width - identity - metrics - 2 * BoardStyle.Gap), 8.25f);
        for (var row = 0; row < 4; row++)
        for (var column = 0; column < 3; column++)
        {
            var cell = _profileText[row, column];
            var offset = column == 2 ? .58f : .29f * column;
            var fraction = column == 2 ? .42f : .29f;
            Place(cell.rectTransform, identity + offset * metrics, .075f + row * 2.3f, fraction * metrics, 2.3f);
            FitText(cell, 2.35f);
        }
    }

    internal void SetProfile(RatingProvider provider, PlayerProfileSnapshot? snapshot)
    {
        var row = (int)provider;
        if (Equals(_profileSnapshots[row], snapshot)) return;
        _profileSnapshots[row] = snapshot;
        var name = _profileSnapshots[0]?.Name ?? _profileSnapshots[1]?.Name ?? "—";
        name = SafeName(name);
        if (_profileName.text != name)
        {
            _profileName.text = name;
            FitText(_profileName, 2.8f);
        }
        var country = _profileSnapshots[0]?.Country ?? _profileSnapshots[1]?.Country;
        var flag = country == null ? null : (_flags ??= new CountryFlags()).Get(country);
        if (_profileFlag.sprite != flag?.Sprite) _profileFlag.sprite = flag?.Sprite;
        _profileFlag.enabled = flag != null;
        var placeholder = snapshot?.State == PlayerProfileState.Loading ? "…" : "—";
        var global = snapshot?.GlobalRank;
        var national = snapshot?.CountryRank;
        var unit = provider == RatingProvider.AccSaberReloaded ? "AP" : "PP";
        for (var i = 0; i < 3; i++)
        {
            var label = _profileText[row + 1, i];
            var text = i == 2 ? snapshot?.Total?.ToString("F2", CultureInfo.InvariantCulture) ?? placeholder :
                (i == 0 ? global : national) is int rank && rank > 0 ? "#" + rank.ToString(CultureInfo.InvariantCulture) : placeholder;
            if (label.text != text) label.text = text;
            var service = provider == RatingProvider.AccSaberReloaded ? "AccSaber Reloaded" : provider.ToString();
            var metric = i == 0 ? "Global Rank" : i == 1 ? "Country Rank " + snapshot?.Country : "Total " + unit;
            var context = string.IsNullOrEmpty(snapshot?.Context) ? "" : "\n" + snapshot!.Context;
            var time = snapshot?.State == PlayerProfileState.Stale
                ? "\n" + snapshot.RetrievedAt.ToString("u", CultureInfo.InvariantCulture) : "";
            _profileHints[row, i].text = service + " · " + metric + context + "\n" + (snapshot?.State.ToString() ?? "Unavailable") + time;
        }
    }
}
