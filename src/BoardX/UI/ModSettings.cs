using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components.Settings;
using HMUI;
using UnityEngine;

namespace BoardX.UI;

internal sealed class ModSettings(BoardConfig config, Func<Task> openFolder, Func<Task> clear, Action<string> warn, ImageDiagnostics images)
{
    [UIComponent("clear-confirmation")] private ModalView _confirmation = null!;
    [UIComponent("enabled-toggle")] private ToggleSetting _enabledToggle = null!;
    [UIComponent("shadow-toggle")] private ToggleSetting _shadowToggle = null!;
    [UIComponent("context-handoff-toggle")] private ToggleSetting _handoffToggle = null!;

    [UIAction("#post-parse")]
    private void RefreshHandoff()
    {
        if (_enabledToggle != null && _shadowToggle != null && _handoffToggle != null)
            _handoffToggle.Interactable = Core.BoardRunPolicy.CanConfigureHandoff(_enabledToggle.Value, _shadowToggle.Value);
    }

    [UIAction("handoff-availability")]
    private void OnToggleEdited(bool _) => RefreshHandoff();
    private bool _busy;
    [UIComponent("image-diagnostics")] private ModalView _imageDiagnostics = null!;
    [UIValue("image-diagnostics-enabled")] public bool ImageDiagnosticsEnabled => ImageDiagnostics.Enabled;

    [UIAction("open-image-diagnostics")]
    private void OpenImages()
    {
        if (!ImageDiagnosticsEnabled) return;
        _imageDiagnostics.Show(false, true, null);
        _ = RunAsync(() => images.StartAsync((RectTransform)_imageDiagnostics.transform));
    }

    [UIAction("close-image-diagnostics")]
    private void CloseImages()
    {
        images.Stop();
        _imageDiagnostics.Hide(false, null);
    }

    [UIAction("next-image-validation")]
    private void NextImageValidation()
    {
        if (ImageDiagnosticsEnabled) _ = images.NextValidationAsync();
    }

    [UIAction("fail-image-validation")]
    private void FailImageValidation()
    {
        if (ImageDiagnosticsEnabled) _ = images.NextValidationAsync(false);
    }

    [UIValue("enabled")]
    public bool Enabled
    {
        get => config.Enabled;
        set => config.Enabled = value;
    }

    [UIValue("shadow")]
    public bool Shadow
    {
        get => config.ShadowMode;
        set => config.ShadowMode = value;
    }

    [UIValue("context-handoff")]
    public bool ContextHandoff
    {
        get => config.ContextHandoff;
        set => config.ContextHandoff = value;
    }

    [UIValue("profile-latency-research")]
    public bool ProfileLatencyResearch
    {
        get => config.ProfileLatencyResearch;
        set => config.ProfileLatencyResearch = value;
    }

    [UIValue("animated")] public bool Animated { get => config.AnimatedAvatars; set => config.AnimatedAvatars = value; }
    [UIValue("ss-friends-hide-na")]
    public bool ScoreSaberFriendsHideNa { get => config.ScoreSaberFriendsHideNa; set => config.ScoreSaberFriendsHideNa = value; }
    [UIValue("resolutions")] public List<object> Resolutions { get; } = new() { 64, 96, 128 };
    [UIValue("frame-rates")] public List<object> FrameRates { get; } = new() { 10, 15, 20, 30 };
    [UIValue("animation-sizes")] public List<object> AnimationSizes { get; } = new() { 2, 4, 8, 16, 32 };
    [UIValue("cache-sizes")] public List<object> CacheSizes { get; } = new() { 16, 32, 64, 128, 256 };
    [UIValue("resolution")] public int Resolution { get => config.ImageOptions.Size; set => config.AvatarResolution = value; }
    [UIValue("fps")] public int Fps { get => config.ImageOptions.Fps; set => config.AnimationFps = value; }
    [UIValue("animation-size")]
    public int AnimationSize { get => config.ImageOptions.AnimationMiB; set => config.AnimationMemoryMiB = value; }
    [UIValue("image-cache")]
    public int ImageCache
    {
        get => config.ImageOptions.CacheMiB;
        set => config.ImageCacheMiB = value;
    }

    [UIAction("open-diagnostics")]
    private void Open() => _ = RunAsync(openFolder);

    [UIAction("ask-clear")]
    private void AskClear() => _confirmation.Show(true, true, null);

    [UIAction("cancel-clear")]
    private void CancelClear() => _confirmation.Hide(true, null);

    [UIAction("confirm-clear")]
    private void ConfirmClear()
    {
        CancelClear();
        _ = RunAsync(clear);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        try { await action(); }
        catch (Exception error) { warn("BoardX diagnostics: " + error.GetType().Name); }
        finally { _busy = false; }
    }
}
