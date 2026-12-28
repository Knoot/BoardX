using System;
using System.Globalization;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

public sealed class RestRatingMetadataProvider
{
    internal const string BeatLeaderHashRoute = "leaderboards/hash/";
    private readonly LeaderboardHttpTransport _transport;
    public RestRatingMetadataProvider(LeaderboardHttpTransport transport) => _transport = transport;

    internal async Task<PointsCurve?> LoadScoreSaberCurveAsync(RatingMapMetadata metadata, CancellationToken token)
    {
        if (!LocalPoints.SupportsCurve(metadata) || !long.TryParse(metadata.LeaderboardId, NumberStyles.None,
            CultureInfo.InvariantCulture, out var id) || id <= 0) return null;
        var url = FormattableString.Invariant($"https://scoresaber.com/api/v2/realms/{ScoreSaberProvider.Ppv3Realm}/pp-curve?leaderboardId={id}");
        try
        {
            var body = await _transport.GetAsync(RatingProvider.ScoreSaber, url, token, metadata: true).ConfigureAwait(false);
            return await Task.Run(() => _transport.Parse(RatingProvider.ScoreSaber, "ppCurve",
                () => PointsCurve.ParseScoreSaber(body, metadata.ScoreSaberMaxScore!.Value), response: body), token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is ProviderException or System.Net.Http.HttpRequestException
            or Newtonsoft.Json.JsonException or OperationCanceledException or FormatException or OverflowException)
        { return null; }
    }

    public async Task<RatingMapMetadata?> LoadAsync(RatingMapKey key, CancellationToken token)
    {
        var map = key.Map;
        if (key.Provider == RatingProvider.ScoreSaber && map.Mode != "Standard") return null;
        var url = key.Provider switch
        {
            RatingProvider.BeatLeader => "https://api.beatleader.com/" + BeatLeaderHashRoute + map.Hash,
            RatingProvider.ScoreSaber => ScoreSaberProvider.MetadataUrl(map),
            _ => "https://api.accsaber.com/v1/maps/hash/" + map.Hash + "?difficulty=" + RestSecondaryProvider.AsDifficulty(map.Difficulty)
        };
        try
        {
            var json = await _transport.GetAsync(key.Provider, url, token, metadata: true).ConfigureAwait(false);
            return _transport.Parse(key.Provider, "metadata", () => key.Provider == RatingProvider.BeatLeader ? ParseBeatLeaderNative(key, json) : Parse(key, json), response: json);
        }
        catch (ProviderException error) when (error.StatusCode == 404)
        { return new RatingMapMetadata(key, MapRanking.Unavailable, "Unavailable", null, false, default); }
    }

    internal static RatingMapMetadata? Parse(RatingMapKey key, string json)
    {
        var map = key.Map;
        if (key.Provider == RatingProvider.BeatLeader)
        {
            var beatLeader = ScoreJson.Read(json);
            var difficulty = BeatLeaderProvider.FindDifficulty(map, beatLeader);
            if (difficulty == null) return null;
            return ReadBeatLeaderEntry(key, beatLeader, difficulty, includeRatings: true);
        }
        if (key.Provider == RatingProvider.ScoreSaber)
        {
            var scoreSaber = ScoreJson.Read(json);
            var metadata = ScoreSaberRankingStatus.ParseMetadata(map, scoreSaber);
            if (metadata.Ranking == RankingStatus.Unknown) return null;
            return new RatingMapMetadata(key, metadata.Ranking == RankingStatus.Ranked ? MapRanking.Ranked : MapRanking.Unranked,
                metadata.DisplayStatus, metadata.Stars, metadata.RawStatus == "QUALIFIED", default,
                metadata.LeaderboardId?.ToString(CultureInfo.InvariantCulture), ScoreSaberRealmId: metadata.RealmId,
                ScoreSaberMaxScore: metadata.MaxScore)
            {
                ScoreSaberPositiveModifiers = scoreSaber["realm"]?["positiveModifiers"] is { Type: JTokenType.Boolean } positive
                    ? positive.Value<bool>() : null
            };
        }
        var root = ScoreJson.Read(json);
        if (!StringComparer.OrdinalIgnoreCase.Equals(root.Value<string>("songHash"), map.Hash)) return null;
        if (root["difficulties"] is not JArray difficulties) return null;
        JObject? match = null;
        foreach (var difficulty in difficulties.OfType<JObject>())
        {
            if (difficulty.Value<string>("difficulty") != RestSecondaryProvider.AsDifficulty(map.Difficulty)
                || difficulty.Value<string>("characteristic") != map.Mode) continue;
            if (match != null) return null;
            match = difficulty;
        }
        if (match == null) return new RatingMapMetadata(key, MapRanking.Unavailable, "Unavailable", null, false, default);
        var rankedAt = match["rankedAt"];
        if (rankedAt == null) return null;
        var complexity = match["complexity"];
        var value = complexity?.Type is JTokenType.Integer or JTokenType.Float ? complexity.Value<double>() : double.NaN;
        double? rating = value >= 0 && !double.IsInfinity(value) ? value : null;
        if (rankedAt.Type == JTokenType.Null)
            return new RatingMapMetadata(key, MapRanking.Unranked, "Unranked", rating, false, default);
        if (!DateTimeOffset.TryParse(rankedAt.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _)) return null;
        return new RatingMapMetadata(key, MapRanking.Ranked, "Ranked", rating, false, default,
            Guid.TryParse(match.Value<string>("id"), out var id) ? id.ToString() : null,
            ReadCount(match["statistics"]?["totalScores"]),
            match.Value<string>("blLeaderboardId") ?? match.Value<string>("ssLeaderboardId"))
        {
            AccSaberCategory = (match["categoryId"]?.Type == JTokenType.String
                ? match.Value<string>("categoryId")?.ToLowerInvariant() : null) switch
            {
                "b0000000-0000-0000-0000-000000000001" => "True",
                "b0000000-0000-0000-0000-000000000002" => "Standard",
                "b0000000-0000-0000-0000-000000000003" => "Tech",
                _ => null
            }
        };
    }

    internal static RatingMapMetadata? ParseBeatLeaderNative(RatingMapKey key, string json, RatingMapMetadata? access = null)
    {
        var root = ScoreJson.Read(json);
        if (key.Provider != RatingProvider.BeatLeader || root["song"] is not JObject song
            || !StringComparer.OrdinalIgnoreCase.Equals(song.Value<string>("hash"), key.Map.Hash)
            || root["leaderboards"] is not JArray charts) return null;

        JObject? match = null;
        JObject? difficulty = null;
        foreach (var chart in charts.OfType<JObject>())
        {
            if (chart["difficulty"] is not JObject candidate
                || candidate.Value<string>("difficultyName") != key.Map.Difficulty
                || candidate.Value<string>("modeName") != key.Map.Mode) continue;
            if (match != null) return null;
            match = chart;
            difficulty = candidate;
        }
        if (match == null || difficulty == null) return null;

        var entry = ReadBeatLeaderEntry(key, match, difficulty, includeRatings: access != null || BeatLeaderProvider.ReadDifficulty(difficulty).Status == 3);
        if (access == null) return entry;
        if (entry == null || access.Key != key || access.Difficulty is not > 0 || entry.Difficulty is not > 0
            || entry.Status != access.Status || entry.LeaderboardId == null || entry.LeaderboardId != access.LeaderboardId
            || entry.BeatLeaderDifficultyId is not > 0 || entry.BeatLeaderDifficultyId != access.BeatLeaderDifficultyId)
            return null;
        return entry;
    }

    internal static RatingMapMetadata? ReadBeatLeaderEntry(RatingMapKey key, JObject chart, JObject difficulty, bool includeRatings)
    {
        var (stars, status) = BeatLeaderProvider.ReadDifficulty(difficulty);
        if (status is not (>= 0 and <= 7)) return null;
        var labels = new[] { "Unranked", "Nominated", "Qualified", "Ranked", "Unrankable", "Outdated", "Event", "OST" };
        return new RatingMapMetadata(key, status is 2 or 3 ? MapRanking.Ranked : MapRanking.Unranked,
            labels[status.Value], includeRatings && stars > 0 ? stars : null, status is 1 or 2, default,
            chart["id"]?.Type == JTokenType.String ? chart.Value<string>("id") : null,
            BeatLeader: includeRatings ? ReadBeatLeaderRatings(difficulty, status.Value) : null,
            BeatLeaderDifficultyId: ReadCount(difficulty["id"]));
    }

    private static BeatLeaderMapRatings ReadBeatLeaderRatings(JObject difficulty, int status)
    {
        var modifiers = difficulty["modifiersRating"] as JObject;
        IReadOnlyDictionary<string, double>? multipliers = null;
        Dictionary<string, BeatLeaderRatingFieldState>? unavailable = null;
        if (difficulty["modifierValues"] is JObject values)
        {
            var numbers = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var field in values.Properties())
            {
                if (ScoreJson.FiniteNumber(field.Value, allowNegative: true) is { } value) numbers.Add(field.Name, value);
                else (unavailable ??= new(StringComparer.Ordinal)).Add(field.Name,
                    field.Value.Type == JTokenType.Null ? BeatLeaderRatingFieldState.Null : BeatLeaderRatingFieldState.Invalid);
            }
            multipliers = new ReadOnlyDictionary<string, double>(numbers);
        }
        var additionalProfiles = modifiers?.Properties()
            .Where(field => field.Name.EndsWith("Stars", StringComparison.Ordinal) && field.Name.Length > 5
                && field.Name is not ("ssStars" or "fsStars" or "sfStars"))
            .ToDictionary(field => field.Name.Substring(0, field.Name.Length - 5),
                field => ReadSkills(modifiers, field.Name.Substring(0, field.Name.Length - 5)), StringComparer.Ordinal);
        return new(status, ReadSkills(difficulty, ""), modifiers == null ? null : ReadSkills(modifiers, "ss"),
            modifiers == null ? null : ReadSkills(modifiers, "fs"), modifiers == null ? null : ReadSkills(modifiers, "sf"), multipliers,
            unavailable == null ? null : new ReadOnlyDictionary<string, BeatLeaderRatingFieldState>(unavailable),
            additionalProfiles is { Count: > 0 } ? new ReadOnlyDictionary<string, BeatLeaderSkillRatings>(additionalProfiles) : null,
            ReadCount(difficulty["notes"]), ScoreJson.FiniteNumber(difficulty["noteSpan"]));
    }

    private static BeatLeaderSkillRatings ReadSkills(JObject source, string prefix)
    {
        var unavailable = new Dictionary<string, BeatLeaderRatingFieldState>(StringComparer.Ordinal);
        double? Read(string name)
        {
            var field = prefix.Length == 0 ? char.ToLowerInvariant(name[0]) + name.Substring(1) : prefix + name;
            var token = source[field];
            var number = ScoreJson.FiniteNumber(token);
            if (!number.HasValue)
                unavailable[field] = token == null ? BeatLeaderRatingFieldState.Missing
                    : token.Type == JTokenType.Null ? BeatLeaderRatingFieldState.Null : BeatLeaderRatingFieldState.Invalid;
            return number;
        }
        var stars = Read("Stars");
        var tech = Read("TechRating");
        var acc = Read("AccRating");
        var pass = Read("PassRating");
        return new(stars, tech, acc, pass, unavailable.Count == 0 ? null : new ReadOnlyDictionary<string, BeatLeaderRatingFieldState>(unavailable),
            ScoreJson.FiniteNumber(source[prefix == "" ? "predictedAcc" : prefix + "PredictedAcc"]),
            ScoreJson.FiniteNumber(source[prefix == "" ? "sliderPercentage" : prefix + "SliderPercentage"]));
    }

    private static int? ReadCount(JToken? value) => value?.Type == JTokenType.Integer
        && int.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;
}
