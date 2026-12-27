using System;

namespace BoardX.Core;

// Provider-specific scale and reported realm. Never reuse these stars as BL or AS ratings.
public sealed class ScoreSaberMapMetadata
{
    public RatingProvider Provider => RatingProvider.ScoreSaber;
    public string Context => ScoreSaberProvider.RealmContext;
    public MapContext Map { get; }
    public string RawStatus { get; }
    public double? ReportedStars { get; }
    public int? RealmId { get; }
    internal bool SupportsFriends => RealmId == ScoreSaberProvider.RealmId || RealmId == 1 && RawStatus == "UNRANKED";
    public long? MaxScore { get; }
    public long? LeaderboardId { get; }
    public DateTimeOffset RetrievedAt { get; }
    public RankingStatus Ranking => RawStatus == "RANKED" ? RankingStatus.Ranked
        : RawStatus == "UNRANKED" || RawStatus == "QUALIFIED" || RawStatus == "LOVED" ? RankingStatus.Unranked : RankingStatus.Unknown;
    public string DisplayStatus => RawStatus switch
    {
        "RANKED" => "ranked", "UNRANKED" => "unranked", "QUALIFIED" => "qualified", "LOVED" => "loved", _ => "status unknown"
    };
    public double? Stars => Ranking == RankingStatus.Ranked && ReportedStars > 0 ? ReportedStars : null;
    internal ScoreSaberMapMetadata(MapContext map, string rawStatus, double? stars,
        int? realmId = null, long? maxScore = null, long? leaderboardId = null)
    {
        Map = map; RawStatus = rawStatus; ReportedStars = stars; RetrievedAt = DateTimeOffset.UtcNow;
        RealmId = realmId; MaxScore = maxScore; LeaderboardId = leaderboardId;
    }
}
