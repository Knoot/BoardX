namespace BoardX.Core;

internal sealed record ActiveModSettings(bool Enabled, bool ShadowMode, bool ContextHandoff,
    bool ProfileLatencyResearch, ImageOptions Images)
{
    internal bool HandoffEnabled => BoardRunPolicy.CanHandoff(Enabled, ShadowMode, ContextHandoff);
}
