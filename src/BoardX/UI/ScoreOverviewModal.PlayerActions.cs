using System;
using System.Threading;
using BoardX.Core;
using UnityEngine;

namespace BoardX.UI;

internal sealed partial class ScoreOverviewModal
{
    private CountryFlags.Flag? _playerFlag;
    private CancellationTokenSource? _followingRequest;
    private bool? _following;
    private bool _followingUnavailable;
    private bool _playerHidden;
    private bool _allowPlayerActions;

    private void UpdatePlayerActionButtons()
    {
        _follow.Button.gameObject.SetActive(_allowPlayerActions);
        _hide.Button.gameObject.SetActive(_allowPlayerActions);
        _follow.Icon.sprite = ActionIcon(_following == true ? 1 : 0);
        _follow.SetAvailable(_allowPlayerActions && !_playerHidden && _followingRequest == null && owner.FollowingAction != null);
        _follow.Hint.text = _followingRequest != null ? "Updating follow status…"
            : _followingUnavailable ? "Follow status unavailable · click to check"
            : _following == true ? "Unfollow" : _following == false ? "Follow" : "Check follow status";
        _hide.SetAvailable(_allowPlayerActions && owner.SetPlayerHidden != null);
        _hide.Hint.text = _playerHidden ? "Reveal player" : "Hide player in BoardX";
        _hide.Button.targetGraphic.color = _playerHidden ? BoardStyle.You : BoardStyle.Surface;
    }

    private async void BeginFollowing(bool? follow)
    {
        if (!_allowPlayerActions || _playerHidden || _followingRequest != null || _current is not { } score
            || !owner.CanChangePlayer(score) || owner.FollowingAction is not { } request || !VerifyAction()) return;
        var lifetime = _followingRequest = new CancellationTokenSource();
        _followingUnavailable = false;
        try
        {
            UpdatePlayerActionButtons();
            var result = await request(score.PlayerId, follow, lifetime.Token);
            if (!lifetime.IsCancellationRequested && ReferenceEquals(_current, score))
            {
                _following = result;
                _followingUnavailable = !result.HasValue;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!lifetime.IsCancellationRequested && ReferenceEquals(_current, score))
            {
                _following = null;
                _followingUnavailable = true;
                debug?.Invoke("Player follow action: " + exception.GetType().Name);
            }
        }
        finally
        {
            if (ReferenceEquals(_followingRequest, lifetime))
            {
                _followingRequest = null;
                UpdatePlayerActionButtons();
            }
            lifetime.Dispose();
        }
    }

    private void TogglePlayerHidden()
    {
        if (!_allowPlayerActions || _current is not { } score || !owner.CanChangePlayer(score)
            || !VerifyAction() || !owner.ChangePlayerHidden(score.PlayerId, !_playerHidden)) return;
        _playerHidden = !_playerHidden;
        AssignPlayerHeader(score);
        UpdatePlayerAvatar(score);
        SetPrestige(_prestigeOptions);
        ApplyPendingTypography();
        if (!_playerHidden && !_following.HasValue) BeginFollowing(null);
    }

    private void UpdatePlayerAvatar(ScoreOverview score)
    {
        if (_playerHidden) _avatarSlot?.Clear();
        else _avatarSlot?.Set(images, AvatarSource.From(score.Profile), true);
    }

    private void ResetPlayerActions()
    {
        var request = _followingRequest;
        _followingRequest = null;
        request?.Cancel();
        _following = null;
        _followingUnavailable = false;
        _playerFlag = null;
        _playerHidden = false;
        _allowPlayerActions = false;
    }
}
