using System;

namespace BoardX.Core;

internal enum LeaderboardDestination { BoardX, BeatLeader, ScoreSaber, Other }
internal enum DestinationDecision { Retain, Arm, Intermediate }

// Keep the last observed selection through a short leaderboard switch, independently of UI animation.
public sealed class ShadowHandoffTransition
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(1);
    private bool _selected;
    private DateTimeOffset? _hiddenAt;

    internal bool Intermediate { get; private set; }
    internal double ElapsedMs(DateTimeOffset now) => _hiddenAt is { } hidden ? (now - hidden).TotalMilliseconds : 0;

    public bool OriginalHidden => _hiddenAt.HasValue;

    internal DestinationDecision OnDestination(LeaderboardDestination destination, bool confirmed,
        RatingProvider? source)
    {
        if (source == null) return DestinationDecision.Retain;
        if (destination == LeaderboardDestination.BoardX)
            return Arm() ? DestinationDecision.Arm : DestinationDecision.Retain;
        if (!confirmed) return DestinationDecision.Retain;
        return (destination, source) is (LeaderboardDestination.BeatLeader, RatingProvider.BeatLeader)
            or (LeaderboardDestination.ScoreSaber, RatingProvider.ScoreSaber)
            ? DestinationDecision.Retain : ConfirmIntermediate();
    }

    private DestinationDecision ConfirmIntermediate()
    {
        Intermediate = true;
        return DestinationDecision.Intermediate;
    }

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
        Intermediate = false;
    }
}
