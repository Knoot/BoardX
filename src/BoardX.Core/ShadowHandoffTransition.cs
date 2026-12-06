using System;

namespace BoardX.Core;

// Keep the last observed selection through a short leaderboard switch, independently of UI animation.
public sealed class ShadowHandoffTransition
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(1);
    private bool _selected;
    private DateTimeOffset? _hiddenAt;

    public bool OriginalHidden => _hiddenAt.HasValue;

    public bool Arm()
    {
        if (_selected) return false;
        _selected = true;
        return true;
    }

    public void Disarm() => _selected = false;

    public bool OnOriginalHidden(DateTimeOffset now)
    {
        if (_hiddenAt.HasValue) return false;
        _hiddenAt = now;
        return true;
    }

    public bool CanTransfer(DateTimeOffset now) => _hiddenAt is not { } hidden || now - hidden < Grace;

    public void Reset()
    {
        _selected = false;
        _hiddenAt = null;
    }
}
