using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace BoardX.Core;

public static class PrimarySelection
{
    public static string Resolve(string? configured, bool beatLeaderActive, bool scoreSaberActive) =>
        configured == "BL" || configured == "SS" ? configured : !beatLeaderActive && scoreSaberActive ? "SS" : "BL";
}

public sealed class MapContext : IEquatable<MapContext>
{
    public string Hash { get; }
    public string Difficulty { get; }
    public string Mode { get; }
    public RankingModes Modes { get; }
    internal bool BuiltIn { get; }
    public MapContext(string hash, string difficulty, string mode, RankingModes? modes = null)
        : this(hash, difficulty, mode, modes, false) { }

    // BeatLeader uses the game's level ID instead of a SHA1 for OST entries in a player's history.
    internal static MapContext ProfileLevel(string hash, string difficulty, string mode, RankingModes modes, int? status) =>
        new(hash, difficulty, mode, modes, status == 7 && hash?.Length != 40);

    private MapContext(string hash, string difficulty, string mode, RankingModes? modes, bool builtIn)
    {
        if (builtIn)
        {
            if (hash == null || !Regex.IsMatch(hash, "\\A[a-zA-Z0-9_-]{1,128}\\z"))
                throw new ArgumentException("Invalid built-in level ID.", nameof(hash));
        }
        else if (hash == null || !Regex.IsMatch(hash, "\\A[0-9a-fA-F]{40}\\z")) throw new ArgumentException("Expected a custom map SHA1.", nameof(hash));
        if (difficulty != "Easy" && difficulty != "Normal" && difficulty != "Hard" && difficulty != "Expert" && difficulty != "ExpertPlus")
            throw new ArgumentException("Unsupported difficulty.", nameof(difficulty));
        if (string.IsNullOrWhiteSpace(mode)) throw new ArgumentException("Missing characteristic.", nameof(mode));
        BuiltIn = builtIn;
        Hash = builtIn ? hash : hash.ToLowerInvariant();
        Difficulty = difficulty;
        Mode = mode;
        Modes = modes ?? RankingModes.Default;
    }
    internal bool SameDifficulty(MapContext? other) => other != null && Hash == other.Hash && Difficulty == other.Difficulty && Mode == other.Mode;
    public bool Equals(MapContext? other) => SameDifficulty(other) && Modes == other!.Modes;
    public override bool Equals(object? obj) => Equals(obj as MapContext);
    public override int GetHashCode() => (Hash, Difficulty, Mode, Modes).GetHashCode();
}

public enum RatingProvider { BeatLeader, ScoreSaber, AccSaberReloaded }

public enum LeaderboardScope { Global, Country, Following }

public sealed class LeaderboardQuery : IEquatable<LeaderboardQuery>
{
    public RatingProvider Provider { get; }
    public MapContext Map { get; }
    public int PageNumber { get; }
    public int PageSize { get; }
    public string Context => Provider == RatingProvider.BeatLeader ? Map.Modes.BeatLeader : Map.Modes.RealmKey;
    public LeaderboardScope Selection { get; }
    public string Scope => IsScoreSaberFriends ? "friends" : Selection.ToString().ToLowerInvariant();
    public string? Country { get; }
    public string? PlayerId { get; }
    public string Sort => "score-desc";
    public string ProviderName => Provider.ToString();
    internal bool IsScoreSaberFriends => Provider == RatingProvider.ScoreSaber && Selection == LeaderboardScope.Following;
    internal string? FriendsFilter { get; private set; }
    internal bool HideNa { get; private set; }
    internal LeaderboardQuery WithFriends(string? filter, bool hideNa) =>
        new LeaderboardQuery(Provider, Map, PageNumber, Selection, Country, PlayerId, PageSize)
        { FriendsFilter = filter, HideNa = hideNa };
    internal LeaderboardQuery WithPage(int page) =>
        new LeaderboardQuery(Provider, Map, page, Selection, Country, PlayerId, PageSize)
        { FriendsFilter = FriendsFilter, HideNa = HideNa };
    public LeaderboardQuery(RatingProvider provider, MapContext map, int pageNumber = 1)
        : this(provider, map, pageNumber, 10) { }

    internal LeaderboardQuery(RatingProvider provider, MapContext map, int pageNumber, int pageSize)
        : this(provider, map, pageNumber, LeaderboardScope.Global, null, null, pageSize) { }

    public LeaderboardQuery(RatingProvider provider, MapContext map, int pageNumber, LeaderboardScope selection,
        string? country = null, string? playerId = null, int pageSize = 10)
    {
        if (provider != RatingProvider.BeatLeader && provider != RatingProvider.ScoreSaber) throw new ArgumentOutOfRangeException(nameof(provider));
        if (pageNumber < 1) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        if (pageSize is not (10 or 100)) throw new ArgumentOutOfRangeException(nameof(pageSize));
        Provider = provider; Map = map ?? throw new ArgumentNullException(nameof(map)); PageNumber = pageNumber; PageSize = pageSize;
        Selection = selection;
        Country = selection == LeaderboardScope.Country ? country : null;
        PlayerId = selection != LeaderboardScope.Global ? playerId : null;
    }
    public bool Equals(LeaderboardQuery? other) => other != null && Provider == other.Provider && Map.Equals(other.Map)
        && PageNumber == other.PageNumber && PageSize == other.PageSize && Context == other.Context
        && Selection == other.Selection && Country == other.Country && PlayerId == other.PlayerId && Sort == other.Sort
        && FriendsFilter == other.FriendsFilter && HideNa == other.HideNa;
    public override bool Equals(object? obj) => Equals(obj as LeaderboardQuery);
    public override int GetHashCode() => (Provider, Map, PageNumber, PageSize, Context, Selection, Country, PlayerId, FriendsFilter, HideNa).GetHashCode();
    public bool SameSelection(LeaderboardQuery other) => Provider == other.Provider && Map.Equals(other.Map)
        && Selection == other.Selection && Country == other.Country && PlayerId == other.PlayerId && Context == other.Context && Sort == other.Sort
        && FriendsFilter == other.FriendsFilter && HideNa == other.HideNa;
}

public sealed class PlayerIdentity
{
    public string Provider { get; }
    public string ProfileId { get; }
    public string? Platform { get; }
    public string? PlatformId { get; }
    public PlayerIdentity(string provider, string profileId, string? platform = null, string? platformId = null)
    { Provider = provider; ProfileId = profileId; Platform = platform; PlatformId = platformId; }
}

public enum IdentityMatch { ExactMatch, NotMatched, Unknown, Ambiguous }
public sealed class IdentityMatchResult
{
    public IdentityMatch Status { get; }
    public string Reason { get; }
    public IdentityMatchResult(IdentityMatch status, string reason) { Status = status; Reason = reason; }
}

// Exact identity is not evidence of the same play. See docs/player-identity.md before extending this resolver.
public sealed class PlayerIdentityResolver
{
    public IdentityMatchResult Match(PlayerIdentity? first, PlayerIdentity? second)
    {
        if (first == null || second == null || string.IsNullOrEmpty(first.ProfileId) || string.IsNullOrEmpty(second.ProfileId))
            return new IdentityMatchResult(IdentityMatch.Unknown, "Missing profile ID.");
        if (first.Platform != null && second.Platform != null && first.Platform != second.Platform)
            return new IdentityMatchResult(IdentityMatch.Ambiguous, "Conflicting platform namespaces.");
        return new IdentityMatchResult(StringComparer.Ordinal.Equals(first.ProfileId, second.ProfileId)
            ? IdentityMatch.ExactMatch : IdentityMatch.NotMatched, "Ordinal profile ID comparison; account links are not resolved.");
    }
}

public readonly struct ScorePlayDetails
{
    public int? BadCuts { get; }
    public int? MissedNotes { get; }
    public int? BombCuts { get; }
    public int? WallsHit { get; }
    public int? Pauses { get; }
    public bool? FullCombo { get; }
    public ScoreDevice? Device { get; }
    internal ScoreAnalyticsOverview? Analytics { get; }

    internal ScorePlayDetails(int? badCuts, int? missedNotes, int? bombCuts, int? wallsHit, int? pauses, bool? fullCombo,
        ScoreDevice? device = null, ScoreAnalyticsOverview? analytics = null)
    {
        BadCuts = badCuts;
        MissedNotes = missedNotes;
        BombCuts = bombCuts;
        WallsHit = wallsHit;
        Pauses = pauses;
        FullCombo = fullCombo;
        Device = device;
        Analytics = analytics;
    }
}

public sealed record ScoreClan(string? Id, string Tag, string? Name, uint? Color);
public sealed record ScoreProfile(string? Country, IReadOnlyList<ScoreClan> Clans)
{
    public string? Name { get; init; }
    public string? AvatarUrl { get; init; }
    public string? AvatarRevision { get; init; }
    public int? GlobalRank { get; init; }
    public int? CountryRank { get; init; }
    public double? TotalPp { get; init; }
    public int? Prestige { get; init; }
    public int? Level { get; init; }
    public int? Experience { get; init; }
    internal string? Platform { get; init; }
    public string? Realm { get; init; }
    public ScoreSocialLinks? Socials { get; init; }
}

public sealed record ScoreSocialLinks(Uri? Twitter, Uri? Twitch, Uri? YouTube);
public sealed record ScoreDevice(string? Headset, int? HeadsetId, string? Controller, int? ControllerId,
    string? LeftController, string? RightController);

public readonly record struct PlayMatchFields(long? BaseScore, DateTimeOffset? PublishedAt, int? MaxCombo);

public sealed class ScoreRow
{
    internal ScoreSaberFriendsLoader.BlockUsage? DiagnosticFriendsBlock { get; set; }
    internal int DiagnosticFriendsIndex { get; set; }
    public PlayerIdentity Player { get; }
    public string ScoreId { get; }
    public string Name { get; }
    public int Rank { get; }
    public long ModifiedScore { get; }
    public double Accuracy { get; }
    public double? Pp { get; }
    public string? Timeset { get; }
    public string? Modifiers { get; }
    public Uri? BeatLeaderReplayUri { get; }
    internal string? ReplayLinkError { get; }
    public bool? HasScoreSaberReplay { get; }
    public ScorePlayDetails PlayDetails { get; }
    public ScoreProfile? Profile { get; }
    public PlayMatchFields MatchFields { get; }
    public ScoreRow(PlayerIdentity player, string scoreId, string name, int rank, long modifiedScore,
        double accuracy, double? pp, string? timeset, string? modifiers, Uri? beatLeaderReplayUri = null,
        bool? hasScoreSaberReplay = null, ScorePlayDetails playDetails = default, ScoreProfile? profile = null,
        PlayMatchFields matchFields = default, string? replayLinkError = null)
    { Player = player; ScoreId = scoreId; Name = name; Rank = rank; ModifiedScore = modifiedScore;
      Accuracy = accuracy; Pp = pp; Timeset = timeset; Modifiers = modifiers; BeatLeaderReplayUri = beatLeaderReplayUri;
      HasScoreSaberReplay = hasScoreSaberReplay; PlayDetails = playDetails; Profile = profile; MatchFields = matchFields;
      ReplayLinkError = replayLinkError; }
}

public sealed class LeaderboardPage
{
    internal EmbeddedPersonalScore? EmbeddedPersonal { get; set; }
    internal ScoreSaberRealmContext ScoreSaberContext { get; set; }
    internal int? ScoreSaberRealm => ScoreSaberContext.Realm;
    internal bool AuthenticatedScores { get; set; }
    internal DiagnosticJournal.CacheUsage? DiagnosticCacheUsage { get; set; }
    internal long DiagnosticBlock { get; set; }
    internal long DiagnosticRequest { get; set; }
    internal long? DiagnosticBytes { get; set; }
    internal double? DiagnosticHttpMs { get; set; }
    internal double? DiagnosticParseMs { get; set; }
    internal ScoreSaberFriends.Selection? Friends { get; set; }
    internal DateTimeOffset? FriendsContextConfirmedAt { get; set; }
    public int DisplayRank(int index) => Friends is { } friends ? friends.Offset + index + 1 : Rows[index].Rank;
    public LeaderboardQuery Query { get; }
    public MapContext Map => Query.Map;
    public IReadOnlyList<ScoreRow> Rows { get; }
    public int Total { get; }
    public int PageNumber => Query.PageNumber;
    public int TotalPages => Total == 0 ? 0 : (Total - 1) / Query.PageSize + 1;
    public string Provider => Query.ProviderName;
    public string Context => Query.Context;
    public string Scope => Query.Scope;
    public DateTimeOffset RetrievedAt { get; }
    public RankingStatus? Ranking { get; }
    public ScoreSaberMapMetadata? Metadata { get; }
    public double? BeatLeaderStars { get; }
    public int? BeatLeaderStatus { get; }
    public LeaderboardPage(LeaderboardQuery query, IList<ScoreRow> rows, int total, DateTimeOffset retrievedAt,
        RankingStatus? ranking = null, ScoreSaberMapMetadata? metadata = null, double? beatLeaderStars = null,
        int? beatLeaderStatus = null)
    {
        if (metadata != null && (query.Provider != metadata.Provider || !query.Map.Equals(metadata.Map)))
            throw new ArgumentException("Metadata belongs to a different map/provider.", nameof(metadata));
        Query = query; Rows = new List<ScoreRow>(rows).AsReadOnly(); Total = total; RetrievedAt = retrievedAt;
        Metadata = metadata; Ranking = metadata?.Ranking ?? ranking;
        if ((beatLeaderStars.HasValue || beatLeaderStatus.HasValue) && query.Provider != RatingProvider.BeatLeader)
            throw new ArgumentException("Expected BeatLeader page.", nameof(query));
        BeatLeaderStars = beatLeaderStars;
        BeatLeaderStatus = beatLeaderStatus;
    }
}

public enum LoadStatus { Idle, Loading, Ready, Empty, Unsupported, Error }
public sealed class LeaderboardState
{
    public LoadStatus Status { get; }
    public string Message { get; }
    public LeaderboardPage? Page { get; }
    public bool FromCache { get; }
    public bool MapMetadataPending { get; }
    public LeaderboardState(LoadStatus status, string message, LeaderboardPage? page = null, bool fromCache = false,
        bool mapMetadataPending = false)
    { Status = status; Message = message; Page = page; FromCache = fromCache; MapMetadataPending = mapMetadataPending; }
}


