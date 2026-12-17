using BoardX.Core;
using BoardX.Images;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    internal ImageService? Images;
    private bool _avatarsVisible;
    private AvatarSlot? _localAvatar;
    private RatingProvider _avatarPrimary;
    internal void ClearRowAvatars()
    {
        foreach (var row in _decorations) row?.Avatar?.Clear();
    }

    internal void SetAvatarsVisible(bool visible)
    {
        if (_avatarsVisible == visible) return;
        _avatarsVisible = visible;
        if (visible) UpdatePlayerDetails();
        else
        {
            _profileProgressOwner = null;
            ClearRowAvatars();
        }
        UpdateProfileIdentity();
    }

    private void UpdateProfileIdentity()
    {
        var chosen = AvatarSource.Select(_avatarPrimary, _profileSnapshots[0], _profileSnapshots[1]);
        var name = SafeName(chosen?.Name ?? "—");
        if (_profileName.text != name)
        {
            _profileName.text = name;
            FitText(_profileName, 2.8f);
        }
        var country = chosen?.Country;
        var flag = country == null ? null : (_flags ??= new CountryFlags()).Get(country);
        if (_profileFlag.sprite != flag?.Sprite) _profileFlag.sprite = flag?.Sprite;
        _profileFlag.enabled = flag != null;
        var showAvatar = HasDetail(ScoreDetailsColumns.Avatar);
        var avatar = AvatarSource.From(chosen?.Details);
        _profileAvatar.gameObject.SetActive(showAvatar);
        _localAvatar?.Set(Images, avatar, _avatarsVisible && showAvatar);
        _profileHasAvatar = showAvatar && avatar != null;
        UpdateProfilePrestige();
    }
}
