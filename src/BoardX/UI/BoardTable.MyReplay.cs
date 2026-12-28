using System;
using System.Threading.Tasks;
using BeatSaberMarkupLanguage;
using BoardX.Core;
using HMUI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class BoardTable
{
    private const ReplayOwner MyReplay = ReplayOwner.MyReplay;
    private Button _myReplayButton = null!;
    private ImageView _myReplayCover = null!, _myReplayMask = null!;
    private Image _myReplayFallback = null!;
    private HoverHint _myReplayHint = null!;
    private ReplayCoverSelection _coverSelection;
    private IPreviewMediaData? _heldCover;
    private bool _myReplayActive, _myReplayInvalidated;
    private string _myReplayReason = "Waiting for your score";
    private bool _myReplayWaiting;
    private bool _myReplayPointerInside, _myReplayReady;
    private (RatingProvider, string, string)? _loggedReplayState;
    internal Func<string?>? LocalReplayPlayer;
    internal Func<LeaderboardQuery?>? MyReplayQuery;
    internal Func<string, IPreviewMediaData?>? LocalCover;
    internal Func<string?>? ResolveCoverLevel;

    private void CreateMyReplay(RectTransform panel)
    {
        _profileReplay = _graphics.Panel(panel, null, Color.clear, input: true);
        _profileReplay.gameObject.name = "BoardX My Replay";
        _profileReplay.canvasRenderer.cullTransparentMesh = false;
        _myReplayMask = RoundedImageMask.Create(_graphics, _profileReplay.rectTransform, _icons.ReplayMask());
        _myReplayFallback = _graphics.Panel(_myReplayMask.rectTransform, null, BoardStyle.Alternate);
        _myReplayCover = _graphics.Panel(_myReplayMask.rectTransform, null, Color.white);
        _myReplayCover.enabled = false;
        _profileReplayIcon = _graphics.Panel(_profileReplay.rectTransform, null, BoardStyle.Secondary);
        _profileReplayIcon.preserveAspect = true;
        _profileReplayIcon.rectTransform.pivot = new Vector2(.5f, .5f);
        _profileReplayIcon.rectTransform.anchorMin = new Vector2(.35f, .25f);
        _profileReplayIcon.rectTransform.anchorMax = new Vector2(.65f, .75f);
        _profileReplayIcon.rectTransform.offsetMin = _profileReplayIcon.rectTransform.offsetMax = Vector2.zero;
        _myReplayHint = BeatSaberUI.DiContainer.InstantiateComponent<HoverHint>(_profileReplay.gameObject);
        _profileReplay.gameObject.AddComponent<MyReplayPointer>().Table = this;
        _myReplayButton = _profileReplay.gameObject.AddComponent<Button>();
        _myReplayButton.targetGraphic = _profileReplay;
        _myReplayButton.transition = Selectable.Transition.None;
        _myReplayButton.onClick.AddListener(() =>
        {
            if (!_myReplayActive || Replay is not { } replay) return;
            CheckPersonalInteraction();
            UpdateMyReplay();
            if (_myReplayButton.interactable) _ = replay.Act(MyReplay, false);
        });
        PaintMyReplay();
    }

    private void LayoutMyReplayCover()
    {
        var size = _profileReplay.rectTransform.rect.size;
        var sprite = _myReplayCover.sprite;
        if (_myReplayCover.enabled && sprite != null)
        {
            var aspect = sprite.rect.width / sprite.rect.height;
            size = new Vector2(Mathf.Min(size.x, size.y * aspect), Mathf.Min(size.y, size.x / aspect));
        }
        RoundedImageMask.LayoutSliced(_myReplayMask, size, .2f);
        // Keep the visual layers in the original canvas units for HMUI tessellation.
        var inverseScale = 1f / _myReplayMask.rectTransform.localScale.x;
        LayoutReplayLayer(_myReplayFallback.rectTransform, size, inverseScale);
        LayoutReplayLayer(_myReplayCover.rectTransform, size, inverseScale);
    }

    private static void LayoutReplayLayer(RectTransform rect, Vector2 size, float inverseScale)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.one * .5f;
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = size;
        rect.localScale = Vector3.one * inverseScale;
    }

    internal void SetMyReplayActive(bool active)
    {
        if (_myReplayActive != active)
        {
            _myReplayActive = active;
            if (Replay != null)
            {
                if (active) Replay.Changed += PaintMyReplay;
                else
                {
                    Replay.Changed -= PaintMyReplay;
                    Replay.Close(MyReplay);
                }
            }
            if (!active)
            {
                _myReplayReady = false;
                SetMyReplayPointerInside(false);
                SetCover(null);
                if (_myReplayHint != null) BeatSaberUI.HoverHintController.HideHintInstant(_myReplayHint);
            }
        }
        if (active) UpdateMyReplay();
    }

    internal void InvalidateMyReplay()
    {
        _myReplayInvalidated = true;
        UpdateMyReplay();
    }

    private bool CanUseMyReplay(LeaderboardPage page) => _myReplayActive && !_myReplayInvalidated
        && ReferenceEquals(page, _page) && _overview?.IsShown != true && CanOpenOverview?.Invoke(page) == true;

    private ScoreOverview? CurrentPersonalReplay() =>
        CanUseCurrentPersonal() ? PersonalReplay.Select(MyReplayQuery?.Invoke(), _page, _personal, LocalReplayPlayer?.Invoke()) : null;

    internal void UpdateMyReplay()
    {
        if (!_myReplayActive || _playerWindow?.Visible == true) return;
        var query = MyReplayQuery?.Invoke();
        var key = ReplayKey?.Invoke();
        var mapMatches = key is { } selection && query != null && BoardLeaderboard.ToMap(selection)?.SameDifficulty(query.Map) == true;
        // The native selection owns the cover. Page, Scope and Primary never participate in its identity.
        SetCover(ResolveCoverLevel?.Invoke());
        var tableFailed = _state?.Status is LoadStatus.Error or LoadStatus.Unsupported or LoadStatus.Empty;
        _myReplayWaiting = query != null && !tableFailed && (_myReplayInvalidated || _personal?.Status is null or PersonalStatus.Loading
            || !query.Equals(_page?.Query));
        _myReplayReason = _myReplayWaiting ? "Waiting for your score" : _personal?.Status switch
        {
            PersonalStatus.NotFound => "No personal result for this map",
            PersonalStatus.NoIdentity or PersonalStatus.IdentityMismatch => "Your account could not be verified",
            PersonalStatus.Unsupported => "Personal result unavailable for this map",
            PersonalStatus.Error => "Your score could not be loaded",
            _ => "Your current result is unavailable"
        };
        if (_page is { } page && CanUseMyReplay(page) && CurrentPersonalReplay() is { } score)
        {
            var unavailable = PersonalReplay.Unavailable(score, key == null ? null : mapMatches);
            _myReplayReason = unavailable ?? "Replay services unavailable";
            if (unavailable == null && Replay is { } replay)
            {
                replay.Open(MyReplay, score, key, () => CanUseMyReplay(page)
                    && PersonalReplay.SameResult(score, CurrentPersonalReplay()) && Equals(ReplayKey?.Invoke(), key));
                PaintMyReplay();
                return;
            }
        }
        Replay?.Close(MyReplay);
        PaintMyReplay();
    }

    private void PaintMyReplay()
    {
        if (_myReplayButton == null) return;
        var provider = MyReplayQuery?.Invoke()?.Provider ?? _provider;
        var owner = _myReplayActive && Replay?.Owns(MyReplay) == true ? Replay : null;
        var cancel = owner?.CanCancelWatch == true;
        var busy = owner?.Busy == true;
        var indexing = owner?.Indexing == true;
        var ready = owner != null && !busy && !indexing && owner.WatchError == null;
        var failed = owner?.Failed == true && owner.WatchError == null;
        var waiting = !cancel && (_myReplayWaiting || busy || indexing);
        var description = cancel ? owner!.Status + "\nClick to cancel" : busy ? owner!.Status
            : indexing ? "Replay Manager is indexing" : failed ? owner!.Status + (ready ? "\nClick to retry" : "")
            : ready ? "Watch your replay" : owner?.WatchError ?? _myReplayReason;
        if (string.IsNullOrEmpty(description)) description = "Waiting for replay operation";
        var icon = cancel ? "close" : waiting ? "refresh" : "replay";
        _profileReplayIcon.sprite = _icons.Get(icon);
        _profileReplayIcon.color = failed ? BoardStyle.Mistakes : cancel || ready ? Color.white : BoardStyle.Secondary;
        _myReplayButton.interactable = ready || cancel;
        _myReplayReady = ready;
        PaintMyReplayHover();
        _myReplayHint.text = $"My Replay · {provider}\n{description}";
        var state = cancel ? "Downloading" : busy ? owner!.Status : waiting ? "Waiting"
            : failed ? "Error" : ready ? "Ready" : "Unavailable";
        var entry = (provider, state, cancel ? "Download in progress" : description);
        if (_myReplayActive && entry != _loggedReplayState)
        {
            _loggedReplayState = entry;
            OverviewDebug?.Invoke($"MyReplay {provider} {state}: {entry.Item3}");
        }
    }

    internal void SetMyReplayPointerInside(bool inside)
    {
        inside = inside && _myReplayActive;
        if (inside && !_myReplayPointerInside) CheckPersonalInteraction();
        if (_myReplayPointerInside == inside) return;
        _myReplayPointerInside = inside;
        PaintMyReplayHover();
    }

    private void PaintMyReplayHover()
    {
        if (_profileReplayIcon == null || _myReplayCover == null || _myReplayButton == null) return;
        var hovered = _myReplayActive && _myReplayReady && _myReplayPointerInside;
        _profileReplayIcon.rectTransform.localScale = Vector3.one * (hovered ? 1.4f : 1f);
        var brightness = _myReplayReady ? (hovered ? .60f : 1f) : _myReplayButton.interactable ? .58f : .25f;
        var tint = _myReplayCover.color;
        tint.r = tint.g = tint.b = brightness;
        _myReplayCover.color = tint;
    }

    private void SetMyReplayCoverSprite(Sprite? sprite)
    {
        _myReplayCover.sprite = sprite;
        _myReplayCover.enabled = sprite != null;
        _myReplayFallback.enabled = sprite == null;
        LayoutMyReplayCover();
        PaintMyReplayHover();
    }

    private void SetCover(string? levelId)
    {
        var selected = _coverSelection.Select(levelId);
        if (_myReplayCover == null || selected == _coverSelection) return;
        _coverSelection = selected;
        SetMyReplayCoverSprite(null);
        var previous = _heldCover;
        _heldCover = null;
        ReleaseCover(previous);
        if (!string.IsNullOrEmpty(levelId)) _ = LoadCover(levelId, selected);
    }

    private async Task LoadCover(string levelId, ReplayCoverSelection selected)
    {
        IPreviewMediaData? acquired = null;
        try
        {
            var media = LocalCover?.Invoke(levelId);
            if (media != null)
            {
                var pending = media.GetCoverSpriteAsync();
                acquired = media;
                var sprite = await pending;
                if (selected != _coverSelection || !_myReplayActive || _myReplayCover == null
                    || ResolveCoverLevel?.Invoke() != levelId) return;
                SetMyReplayCoverSprite(sprite);
                if (sprite != null)
                {
                    _heldCover = acquired;
                    acquired = null;
                }
            }
            OverviewDebug?.Invoke(_heldCover != null ? "MyReplay local cover available" : "MyReplay local cover unavailable");
        }
        catch (Exception error) { OverviewDebug?.Invoke("MyReplay local cover: " + error.GetBaseException().GetType().Name); }
        finally { ReleaseCover(acquired); }
    }

    private void ReleaseCover(IPreviewMediaData? media)
    {
        try { media?.UnloadCoverSprite(); }
        catch (Exception error) { OverviewDebug?.Invoke("MyReplay cover release: " + error.GetBaseException().GetType().Name); }
    }
}

internal sealed class MyReplayPointer : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    internal BoardTable? Table;
    public void OnPointerEnter(PointerEventData eventData) => Table?.SetMyReplayPointerInside(true);
    public void OnPointerExit(PointerEventData eventData) => Table?.SetMyReplayPointerInside(false);
    private void OnDisable() => Table?.SetMyReplayPointerInside(false);
}
