using System;
using System.Threading.Tasks;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components.Settings;
using HMUI;
using UnityEngine;

namespace BoardX.UI;

internal sealed class ModSettings(BoardConfig config, Action changed, Func<Task> openFolder, Func<Task> clear, Action<string> warn)
{
    [UIComponent("clear-confirmation")] private ModalView _confirmation = null!;
    [UIComponent("context-handoff-toggle")] private ToggleSetting _handoffToggle = null!;
    private bool _busy;

    [UIValue("enabled")]
    public bool Enabled
    {
        get => config.Enabled;
        set { if (config.Enabled != value) { config.Enabled = value; UpdateInteractivity(); changed(); } }
    }

    [UIValue("shadow")]
    public bool Shadow
    {
        get => config.ShadowMode;
        set { if (config.ShadowMode != value) { config.ShadowMode = value; UpdateInteractivity(); changed(); } }
    }

    [UIValue("context-handoff")]
    public bool ContextHandoff
    {
        get => config.ContextHandoff;
        set { if (config.ContextHandoff != value) { config.ContextHandoff = value; changed(); } }
    }

    [UIValue("profile-latency-research")]
    public bool ProfileLatencyResearch
    {
        get => config.ProfileLatencyResearch;
        set { if (config.ProfileLatencyResearch != value) { config.ProfileLatencyResearch = value; changed(); } }
    }

    [UIAction("#post-parse")]
    private void UpdateInteractivity()
    {
        if (_handoffToggle != null) _handoffToggle.Interactable = config.CanConfigureHandoff;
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
