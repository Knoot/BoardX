using System;
using System.Collections.Generic;

namespace BoardX.Core;

public sealed class SecondaryQuery : IEquatable<SecondaryQuery>
{
    public RatingProvider Provider { get; }
    public MapContext Map { get; }
    public string PlayerId { get; }
    public string Scope => "player-best";
    public string Context => Provider == RatingProvider.BeatLeader ? "general" : Provider == RatingProvider.ScoreSaber ? ScoreSaberProvider.RealmContext : "active-score";
    public SecondaryQuery(RatingProvider provider, MapContext map, string playerId)
    {
        if (provider < RatingProvider.BeatLeader || provider > RatingProvider.AccSaberReloaded) throw new ArgumentOutOfRangeException(nameof(provider));
        if (string.IsNullOrEmpty(playerId)) throw new ArgumentException("Missing player ID.", nameof(playerId));
        Provider = provider; Map = map ?? throw new ArgumentNullException(nameof(map)); PlayerId = playerId;
    }
    public bool Equals(SecondaryQuery? other) => other != null && Provider == other.Provider && Map.Equals(other.Map)
        && Context == other.Context && Scope == other.Scope && StringComparer.Ordinal.Equals(PlayerId, other.PlayerId);
    public override bool Equals(object? obj) => Equals(obj as SecondaryQuery);
    public override int GetHashCode() => (Provider, Map, Context, Scope, PlayerId).GetHashCode();
}

public sealed class SecondaryScore
{
    internal DiagnosticJournal.CacheUsage? DiagnosticCacheUsage { get; set; }
    internal long DiagnosticBlock { get; set; }
    internal int DiagnosticIndex { get; set; }
    internal ScoreSaberRealmContext ScoreSaberContext { get; set; }
    public SecondaryQuery Query { get; }
    public PlayerIdentity Player { get; }
    public string ScoreId { get; }
    public long Score { get; }
    public double Accuracy { get; }
    public double? Points { get; }
    public string? Timeset { get; }
    public string? Modifiers { get; }
    public string? BeatLeaderScoreId { get; }
    public string? ScoreSaberScoreId { get; }
    public int? Rank { get; }
    public bool? HasScoreSaberReplay { get; }
    public Uri? BeatLeaderReplayUri { get; }
    internal string? ReplayLinkError { get; }
    public ScorePlayDetails PlayDetails { get; }
    public ScoreProfile? Profile { get; }
    public PlayMatchFields MatchFields { get; }
    public DateTimeOffset RetrievedAt { get; }
    public SecondaryScore(SecondaryQuery query, PlayerIdentity player, string scoreId, long score, double accuracy,
        double? points, string? timeset, string? modifiers, string? beatLeaderScoreId = null, string? scoreSaberScoreId = null,
        int? rank = null, DateTimeOffset? retrievedAt = null, bool? hasScoreSaberReplay = null,
        ScorePlayDetails playDetails = default, ScoreProfile? profile = null, PlayMatchFields matchFields = default,
        Uri? beatLeaderReplayUri = null, string? replayLinkError = null)
    {
        Query = query; Player = player; ScoreId = scoreId; Score = score; Accuracy = accuracy; Points = points;
        Timeset = timeset; Modifiers = modifiers; BeatLeaderScoreId = beatLeaderScoreId; ScoreSaberScoreId = scoreSaberScoreId;
        Rank = rank; RetrievedAt = retrievedAt ?? DateTimeOffset.UtcNow;
        HasScoreSaberReplay = hasScoreSaberReplay; BeatLeaderReplayUri = beatLeaderReplayUri;
        ReplayLinkError = replayLinkError;
        PlayDetails = playDetails; Profile = profile; MatchFields = matchFields;
    }

    internal SecondaryScore WithPoints(double? points) => new SecondaryScore(Query, Player, ScoreId, Score, Accuracy,
        points, Timeset, Modifiers, BeatLeaderScoreId, ScoreSaberScoreId, Rank, RetrievedAt, HasScoreSaberReplay,
        PlayDetails, Profile, MatchFields, BeatLeaderReplayUri, ReplayLinkError)
        { ScoreSaberContext = ScoreSaberContext, DiagnosticCacheUsage = DiagnosticCacheUsage,
            DiagnosticBlock = DiagnosticBlock, DiagnosticIndex = DiagnosticIndex };
}

[Flags]
public enum PointsColumns
{
    None = 0,
    BeatLeader = 1,
    ScoreSaber = 2,
    AccSaber = 4,
    All = BeatLeader | ScoreSaber | AccSaber
}

public enum SecondaryStatus { Loading, Available, NotFound, IdentityMismatch, Unsupported, Error, UnknownMetric, Unranked, Hidden }
public enum PlayMatchStatus { Unknown, Confirmed, Linked, Probable, Different, Conflict }
public readonly record struct PlayMatchResult(PlayMatchStatus Status, string? Reason);

public sealed class SecondaryCell
{
    internal ScoreSaberRealmContext ScoreSaberContext { get; init; }
    public RatingProvider Provider { get; }
    public SecondaryStatus Status { get; }
    public SecondaryScore? Score { get; }
    // Display only. Never use a projection as identity, play evidence or a cached score.
    internal double? EstimatedPoints { get; init; }
    public IdentityMatchResult? IdentityMatch { get; }
    public PlayMatchStatus PlayMatch => MatchResult.Status;
    public PlayMatchResult MatchResult { get; }
    public string Reason { get; }
    public bool FromCache { get; }
    public SecondaryCell(RatingProvider provider, SecondaryStatus status, string reason, SecondaryScore? score = null,
        IdentityMatchResult? identityMatch = null, bool fromCache = false, PlayMatchResult matchResult = default)
    { Provider = provider; Status = status; Reason = reason; Score = score; IdentityMatch = identityMatch; FromCache = fromCache; MatchResult = matchResult; }

    internal SecondaryCell WithPlayMatch(PlayMatchResult match) => match.Equals(MatchResult) ? this
        : new SecondaryCell(Provider, Status, Reason, Score, IdentityMatch, FromCache, match)
            { ScoreSaberContext = ScoreSaberContext, EstimatedPoints = EstimatedPoints };
}

public sealed class SecondaryRow
{
    public SecondaryCell OtherRating { get; }
    public SecondaryCell AccSaber { get; }
    public SecondaryRow(SecondaryCell otherRating, SecondaryCell accSaber) { OtherRating = otherRating; AccSaber = accSaber; }
}

public sealed class EnrichmentSnapshot
{
    public LeaderboardPage Page { get; }
    public IReadOnlyList<SecondaryRow> Rows { get; }
    public EnrichmentSnapshot(LeaderboardPage page, IList<SecondaryRow> rows)
    { Page = page; Rows = new List<SecondaryRow>(rows).AsReadOnly(); }
}
