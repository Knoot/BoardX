using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using BoardX.Images;
using BoardX.UI;

namespace BoardX;

internal sealed partial class BoardLeaderboard
{
    private readonly Dictionary<AvatarSource, ShadowAvatar> _shadowAvatars = new();

    private sealed class ShadowAvatar
    {
        internal CancellationTokenSource? Request = new();
        internal ImageLease? Lease;
    }

    private void OnAvatarPersonalChanged(PersonalScoreSnapshot _) => UpdateShadowAvatars();

    private void UpdateShadowAvatars()
    {
        // Keep existing subscribers until the normal view has rendered the handoff target.
        if (_view?.Visible == true) return;
        if (!_activeSettings.HandoffEnabled || !CanObserve || _images == null || _shadowNavigation == null
            || _shadowQuery is not { } query || !_session.HasFreshPage(query) || _session.State.Page is not { } page)
        {
            ClearShadowAvatars();
            return;
        }
        var desired = new HashSet<AvatarSource>();
        if (_settings.ShowAvatar)
        {
            foreach (var row in page.Rows.Take(10)) Add(row.Profile);
            if (_session.Personal is { Status: PersonalStatus.Available, Score: { } own } personal
                && ReferenceEquals(personal.Page, page)) Add(own.Profile);
        }
        var owner = _shadowNavigation.Owner ?? _profileOwner;
        if (owner != null)
            Add(AvatarSource.Select(query.Provider, _profiles.Peek(RatingProvider.BeatLeader, owner),
                _profiles.Peek(RatingProvider.ScoreSaber, owner))?.Details);
        foreach (var source in _shadowAvatars.Keys.ToArray())
            if (!desired.Contains(source)) Remove(source);
        foreach (var source in desired)
        {
            if (_shadowAvatars.ContainsKey(source)) continue;
            var avatar = new ShadowAvatar();
            _shadowAvatars.Add(source, avatar);
            _journal.Record(BoardRunMode.Shadow, "avatars", "prepare");
            _ = PrepareAvatarAsync(_images, source, avatar, avatar.Request!);
        }

        void Add(ScoreProfile? profile)
        {
            if (AvatarSource.From(profile) is { } avatar) desired.Add(avatar);
        }
    }

    private async Task PrepareAvatarAsync(ImageService service, AvatarSource source, ShadowAvatar avatar, CancellationTokenSource request)
    {
        try
        {
            var lease = (await service.AcquireAsync(AvatarSlot.Key(source), request.Token)).Lease;
            if (request.IsCancellationRequested || !_shadowAvatars.TryGetValue(source, out var current) || current != avatar)
                lease?.Dispose();
            else avatar.Lease = lease;
        }
        catch (OperationCanceledException) { }
        finally
        {
            avatar.Request = null;
            request.Dispose();
        }
    }

    private void Remove(AvatarSource source)
    {
        if (!_shadowAvatars.TryGetValue(source, out var avatar)) return;
        _shadowAvatars.Remove(source);
        avatar.Request?.Cancel();
        avatar.Lease?.Dispose();
    }

    private void ClearShadowAvatars()
    {
        foreach (var source in _shadowAvatars.Keys.ToArray()) Remove(source);
    }
}
