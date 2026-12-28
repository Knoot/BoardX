using System;
using System.Globalization;
using System.Threading.Tasks;
using BeatSaberMarkupLanguage;
using BoardX.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    private const float ProfileHeight = BoardStyle.ProfileHeight;
    private const float ProfileRowHeight = (ProfileHeight - .20f) / 3;
    private const float ProfileAvatarTop = .55f;
    private const float ProfileAvatarLeft = .6f;
    private const float ProfileExperienceHeight = 1.55f;
    private const float ProfileExperienceTop = ProfileHeight - BoardStyle.Gap - ProfileExperienceHeight;
    private const float ProfileAvatarSize = ProfileExperienceTop - .5f - ProfileAvatarTop;
    private const float ProfilePrestigeSize = 1.7f;
    private const float ProfileFlagLeft = ProfileAvatarLeft + ProfileAvatarSize + .8f;
    private const float ProfileFlagWidth = 1.8f;
    private const float ProfileFlagHeight = 1.35f;
    private readonly TMP_Text[,] _profileText = new TMP_Text[3, 3];
    private readonly Image[] _profileCountryFlags = new Image[3];
    private readonly HMUI.HoverHint[,] _profileHints = new HMUI.HoverHint[3, 3];
    private readonly PlayerProfileSnapshot?[] _profileSnapshots = new PlayerProfileSnapshot?[3];
    private Image _profileSurface = null!, _profileFlag = null!;
    private HMUI.ImageView _profilePrestige = null!;
    private PrestigeIcon _profilePrestigeIcon = null!;
    private Image _experience = null!, _experienceTrack = null!, _experienceFill = null!;
    private TMP_Text _experienceLevel = null!;
    private HMUI.HoverHint _experienceHint = null!;
    private (string Id, int Level)? _profileIconKey;
    private string? _profileProgressOwner;
    private bool _profileHasAvatar;
    private Image _profileReplay = null!, _profileReplayIcon = null!, _profileGlobe = null!;
    private TMP_Text _profileName = null!;

    private void CreateProfile(RectTransform root)
    {
        _profileSurface = _graphics.Panel(root, _rounded, BoardStyle.Surface);
        var panel = _profileSurface.rectTransform;
        _localAvatar = new AvatarSlot(_graphics, _icons, panel, "profile");
        _profilePrestige = _graphics.Panel(panel, null, Color.white);
        _profilePrestigeIcon = new PrestigeIcon(_profilePrestige);
        _profileFlag = _graphics.Panel(panel, null, Color.white);
        _profileFlag.preserveAspect = true;
        _profileFlag.enabled = false;
        _profileName = CreateText(panel, "—");
        BindPlayerWindow(_profileName);
        var avatarHit = _graphics.Panel(_localAvatar.Bounds, null, Color.clear, input: true);
        avatarHit.canvasRenderer.cullTransparentMesh = false;
        avatarHit.rectTransform.anchorMin = Vector2.zero;
        avatarHit.rectTransform.anchorMax = Vector2.one;
        avatarHit.rectTransform.offsetMin = avatarHit.rectTransform.offsetMax = Vector2.zero;
        BindPlayerWindow(avatarHit);
        _experience = _graphics.Panel(panel, null, Color.clear, input: true);
        _experience.canvasRenderer.cullTransparentMesh = false;
        _experienceTrack = _graphics.Panel(_experience.rectTransform, null, BoardStyle.Background);
        _experienceFill = _graphics.Panel(_experienceTrack.rectTransform, null, BoardStyle.BeatLeaderPoints);
        _experienceFill.rectTransform.anchorMin = Vector2.zero;
        _experienceFill.rectTransform.offsetMin = _experienceFill.rectTransform.offsetMax = Vector2.zero;
        _experienceLevel = CreateText(_experience.rectTransform, "");
        _experienceLevel.alignment = TextAlignmentOptions.MidlineRight;
        _experienceLevel.raycastTarget = false;
        _experienceHint = BeatSaberUI.DiContainer.InstantiateComponent<HMUI.HoverHint>(_experience.gameObject);
        _experience.gameObject.SetActive(false);
        CreateMyReplay(panel);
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
                label.alignment = TextAlignmentOptions.MidlineLeft;
                label.color = BoardStyle.Points((RatingProvider)column);
                label.raycastTarget = true;
                label.fontSize = BoardStyle.LabelFont;
                ApplyTextLineHeight(label, MeasureText(label, "#0123456789.").y, ProfileRowHeight);
                FitText(label, BoardStyle.LabelFont);
                _profileHints[row, column] = BeatSaberUI.DiContainer.InstantiateComponent<HMUI.HoverHint>(label.gameObject);
            }
        }
    }

    private void LayoutProfile(float x, float y, float width)
    {
        Place(_profileSurface.rectTransform, x, y, width, ProfileHeight);
        var identity = width * .415f;
        var metrics = width * .44f;
        Place(_localAvatar!.Bounds, ProfileAvatarLeft, ProfileAvatarTop, ProfileAvatarSize, ProfileAvatarSize);
        LayoutProfileIdentity(identity);
        var experienceWidth = Mathf.Max(4, identity - .95f);
        Place(_experience.rectTransform, ProfileAvatarLeft, ProfileExperienceTop, experienceWidth, ProfileExperienceHeight);
        Place(_experienceTrack.rectTransform, 0, .47f, experienceWidth - 3.55f, .65f);
        Place(_experienceLevel.rectTransform, experienceWidth - 3.25f, 0, 3.25f, ProfileExperienceHeight);
        _experienceLevel.fontSize = 1.65f;
        ApplyTextLineHeight(_experienceLevel, MeasureText(_experienceLevel, "100").y, ProfileExperienceHeight);
        FitText(_experienceLevel, 1.65f);
        Place(_profileReplay.rectTransform, identity + metrics + BoardStyle.Gap, ProfileAvatarTop,
            Mathf.Max(1, width - identity - metrics - 2 * BoardStyle.Gap), ProfileHeight - 2 * ProfileAvatarTop);
        LayoutMyReplayCover();
        const float top = (ProfileHeight - 3 * ProfileRowHeight) / 2;
        const float iconWidth = ProfileFlagWidth + BoardStyle.Gap;
        var providerWidth = metrics / 3;
        var textWidth = providerWidth - iconWidth - BoardStyle.Gap;
        var iconInset = (iconWidth - ProfileFlagWidth) / 2;
        Place(_profileGlobe.rectTransform, identity + iconInset,
            top + (ProfileRowHeight - ProfileFlagWidth) / 2, ProfileFlagWidth, ProfileFlagWidth);
        for (var column = 0; column < 3; column++)
        {
            var left = identity + column * providerWidth;
            Place(_profileCountryFlags[column].rectTransform, left + iconInset,
                top + ProfileRowHeight + (ProfileRowHeight - ProfileFlagHeight) / 2,
                ProfileFlagWidth, ProfileFlagHeight);
            for (var row = 0; row < 3; row++)
                Place(_profileText[row, column].rectTransform, left + iconWidth,
                    top + row * ProfileRowHeight, textWidth, ProfileRowHeight);
        }
    }

    private void LayoutProfileIdentity(float width)
    {
        var showAvatar = HasDetail(ScoreDetailsColumns.Avatar);
        var nameX = showAvatar ? ProfileFlagLeft + 3.2f : PrestigeOptions.ShowPrestige ? 5.95f : 3.8f;
        const float prestigeOffset = ProfileAvatarSize - ProfilePrestigeSize + BoardStyle.Gap;
        Place(_profilePrestige.rectTransform, _profileHasAvatar ? ProfileAvatarLeft + prestigeOffset : (showAvatar ? nameX : 3.8f),
            _profileHasAvatar ? ProfileAvatarTop + prestigeOffset : 1.3f, ProfilePrestigeSize, ProfilePrestigeSize);
        if (showAvatar && !_profileHasAvatar && PrestigeOptions.ShowPrestige) nameX += 2.15f;
        Place(_profileFlag.rectTransform, showAvatar ? ProfileFlagLeft : ProfileAvatarLeft, 1.1f, 2.8f, 2.1f);
        Place(_profileName.rectTransform, nameX, .55f, Mathf.Max(1, width - nameX - .35f), 3.5f);
        FitText(_profileName, 2.8f);
    }

    internal PrestigeService? Prestige;
    private PrestigeSettings PrestigeOptions { get; set; }

    internal void SetPrestige(PrestigeSettings options)
    {
        var detailsChanged = PrestigeOptions.DetailsVisible != options.DetailsVisible;
        PrestigeOptions = options;
        UpdateProfilePrestige();
        if (detailsChanged) _overview?.SetPrestige(options);
    }

    internal void VerifyProfileOwner(string? id)
    {
        if (_profileProgressOwner == id) return;
        ClosePlayerWindow();
        _profileProgressOwner = id;
        UpdateProfilePrestige();
    }

    private PlayerProfileSnapshot? VerifiedBeatLeaderProfile =>
        _profileSnapshots[(int)RatingProvider.BeatLeader] is { } snapshot && snapshot.PlayerId == _profileProgressOwner
            ? snapshot : null;

    private void UpdateProfilePrestige()
    {
        LayoutProfileIdentity(_profileSurface.rectTransform.rect.width * .415f);
        var snapshot = _avatarsVisible && PrestigeOptions.ShowPrestige ? VerifiedBeatLeaderProfile : null;
        var profile = snapshot?.State is PlayerProfileState.Available or PlayerProfileState.Stale ? snapshot.Details : null;
        var suffix = snapshot?.State == PlayerProfileState.Stale
            ? "\nStale · " + snapshot.RetrievedAt.ToString("u", CultureInfo.InvariantCulture) : "";
        _profilePrestigeIcon.SetSuffix(suffix);
        (string, int)? key = PrestigeProgress.ValidPrestige(profile?.Prestige) is int value ? (snapshot!.PlayerId, value) : null;
        if (_profileIconKey != key)
        {
            _profileIconKey = key;
            if (key is { } selected)
                _profilePrestigeIcon.Set(Prestige, Images, _ => Task.FromResult<int?>(selected.Item2),
                    () => _profileIconKey == selected && PrestigeOptions.ShowPrestige, OverviewDebug);
            else _profilePrestigeIcon.Clear();
        }

        if (PrestigeOptions.ExperienceVisible && PrestigeProgress.From(profile) is { } progress)
        {
            _experienceFill.rectTransform.anchorMax = new Vector2(progress.Fill, 1);
            _experienceLevel.text = progress.NextLevel.ToString(CultureInfo.InvariantCulture);
            var description = progress.AtMaxLevel ? "Maximum level"
                : FormattableString.Invariant($"{progress.Experience} / {progress.Required} XP\n{progress.Remaining} XP to Level {progress.NextLevel}");
            _experienceHint.text = FormattableString.Invariant($"BeatLeader Experience\nPrestige {progress.Prestige} · Level {progress.Level}\n{description}{suffix}");
            _experience.gameObject.SetActive(true);
        }
        else if (_experience.gameObject.activeSelf)
        {
            BeatSaberUI.HoverHintController.HideHintInstant(_experienceHint);
            _experience.gameObject.SetActive(false);
            _experienceHint.text = "";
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
