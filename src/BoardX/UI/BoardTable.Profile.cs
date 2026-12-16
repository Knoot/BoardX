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
    private const float ProfileRowHeight = 3.05f;
    private const float ProfileMetricFont = 3.15f;
    private const float ProfileFlagWidth = 1.8f;
    private const float ProfileFlagHeight = 1.35f;
    private readonly TMP_Text[,] _profileText = new TMP_Text[3, 3];
    private readonly Image[] _profileCountryFlags = new Image[3];
    private readonly HMUI.HoverHint[,] _profileHints = new HMUI.HoverHint[3, 3];
    private readonly PlayerProfileSnapshot?[] _profileSnapshots = new PlayerProfileSnapshot?[3];
    private Image _profileSurface = null!, _profileAvatar = null!, _profilePrestige = null!, _profileFlag = null!;
    private Image _profileReplay = null!, _profileReplayIcon = null!, _profileGlobe = null!;
    private TMP_Text _profileName = null!;

    private void CreateProfile(RectTransform root)
    {
        _profileSurface = _graphics.Panel(root, _rounded, BoardStyle.Surface);
        var panel = _profileSurface.rectTransform;
        _profileAvatar = _graphics.Panel(panel, _rounded, BoardStyle.Alternate);
        _localAvatar = new AvatarSlot(_graphics, _profileAvatar.rectTransform, "profile");
        Place(_localAvatar.Bounds, 0, 0, 6.4f, 6.4f);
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
        _profileGlobe = _graphics.Panel(panel, _icons.Get("globe"), BoardStyle.Secondary);
        _profileGlobe.preserveAspect = true;
        for (var column = 0; column < 3; column++)
        {
            var flag = _profileCountryFlags[column] = _graphics.Panel(panel, null, Color.white);
            flag.preserveAspect = true;
            flag.enabled = false;
            for (var row = 0; row < 3; row++)
            {
                var label = _profileText[row, column] = CreateText(panel, "—");
                label.alignment = TextAlignmentOptions.Midline;
                label.color = BoardStyle.Points((RatingProvider)column);
                label.raycastTarget = true;
                FitText(label, ProfileMetricFont);
                _profileHints[row, column] = BeatSaberUI.DiContainer.InstantiateComponent<HMUI.HoverHint>(label.gameObject);
            }
        }
    }

    private void LayoutProfile(float x, float y, float width)
    {
        Place(_profileSurface.rectTransform, x, y, width, ProfileHeight);
        var identity = width * .415f;
        var metrics = width * .44f;
        Place(_profileAvatar.rectTransform, .6f, .55f, 6.4f, 6.4f);
        Place(_profilePrestige.rectTransform, 5.65f, 5.6f, 1.7f, 1.7f);
        Place(_profileFlag.rectTransform, 7.8f, 1.1f, 2.8f, 2.1f);
        Place(_profileName.rectTransform, 11f, .55f, Mathf.Max(1, identity - 11.35f), 3.5f);
        FitText(_profileName, 2.8f);
        Place(_profileReplay.rectTransform, identity + metrics + BoardStyle.Gap, .55f,
            Mathf.Max(1, width - identity - metrics - 2 * BoardStyle.Gap), 8.25f);
        const float top = (ProfileHeight - 3 * ProfileRowHeight) / 2;
        const float globeSize = 1.8f;
        const float gutter = globeSize + BoardStyle.Gap;
        const float flagSpace = ProfileFlagWidth + BoardStyle.Gap;
        var columnWidth = (metrics - gutter) / 3;
        Place(_profileGlobe.rectTransform, identity, top + (ProfileRowHeight - globeSize) / 2, globeSize, globeSize);
        for (var column = 0; column < 3; column++)
        {
            var left = identity + gutter + column * columnWidth;
            var countryY = top + ProfileRowHeight;
            Place(_profileCountryFlags[column].rectTransform, left,
                countryY + (ProfileRowHeight - ProfileFlagHeight) / 2, ProfileFlagWidth, ProfileFlagHeight);
            Place(_profileText[0, column].rectTransform, left, top, columnWidth - BoardStyle.Gap, ProfileRowHeight);
            Place(_profileText[1, column].rectTransform, left + flagSpace, countryY,
                columnWidth - flagSpace - BoardStyle.Gap, ProfileRowHeight);
            Place(_profileText[2, column].rectTransform, left, countryY + ProfileRowHeight,
                columnWidth - BoardStyle.Gap, ProfileRowHeight);
        }
    }

    internal void SetProfile(RatingProvider provider, PlayerProfileSnapshot? snapshot)
    {
        var column = (int)provider;
        if (Equals(_profileSnapshots[column], snapshot)) return;
        _profileSnapshots[column] = snapshot;
        UpdateProfileIdentity();
        var placeholder = snapshot?.State == PlayerProfileState.Loading ? "…" : "—";
        var global = snapshot?.GlobalRank;
        var national = snapshot?.CountryRank;
        var country = CountryFlagCatalog.Normalize(snapshot?.Country);
        var flag = national > 0 && country != null ? (_flags ??= new CountryFlags()).Get(country) : null;
        var image = _profileCountryFlags[column];
        if (image.sprite != flag?.Sprite) image.sprite = flag?.Sprite;
        image.enabled = flag != null;
        var unit = provider == RatingProvider.AccSaberReloaded ? "AP" : "PP";
        for (var i = 0; i < 3; i++)
        {
            var label = _profileText[i, column];
            var text = i == 2 ? snapshot?.Total?.ToString("F2", CultureInfo.InvariantCulture) ?? placeholder :
                (i == 0 ? global : national) is int rank && rank > 0 ? "#" + rank.ToString(CultureInfo.InvariantCulture) : placeholder;
            if (label.text != text) label.text = text;
            var service = provider == RatingProvider.AccSaberReloaded ? "AccSaber Reloaded" : provider.ToString();
            var metric = i == 0 ? "Global Rank" : i == 1 ? "Country Rank " + snapshot?.Country : "Total " + unit;
            var context = string.IsNullOrEmpty(snapshot?.Context) ? "" : "\n" + snapshot!.Context;
            var time = snapshot?.State == PlayerProfileState.Stale
                ? "\n" + snapshot.RetrievedAt.ToString("u", CultureInfo.InvariantCulture) : "";
            _profileHints[i, column].text = service + " · " + metric + context + "\n" + (snapshot?.State.ToString() ?? "Unavailable") + time;
        }
    }
}
