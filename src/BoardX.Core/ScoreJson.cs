using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

internal static class ScoreJson
{
    internal static double? FiniteNumber(JToken? value, bool allowNegative = false) =>
        value?.Type is JTokenType.Integer or JTokenType.Float
        && double.TryParse(value.ToString(Newtonsoft.Json.Formatting.None), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var number)
        && !double.IsNaN(number) && !double.IsInfinity(number) && (allowNegative || number >= 0) ? number : null;

    internal static JObject Read(string json)
    {
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 };
        var root = JObject.Load(reader);
        if (reader.Read()) throw new JsonException("Unexpected trailing JSON content.");
        return root;
    }

    internal static string Id(JToken? value)
    {
        if (value == null || (value.Type != JTokenType.String && value.Type != JTokenType.Integer)) throw new JsonException("Expected string or integer ID.");
        var id = value.Type == JTokenType.String ? value.Value<string>()! : value.ToString(Formatting.None, Array.Empty<JsonConverter>());
        if (string.IsNullOrEmpty(id)) throw new JsonException("Missing ID.");
        return id;
    }

    internal static void Validate(int rank, long score, double accuracy, double? pp)
    {
        if (double.IsNaN(accuracy) || double.IsInfinity(accuracy) || accuracy < 0 || accuracy > 1 || rank < 1 || score < 0)
            throw new JsonException("Invalid score metrics.");
        if (pp.HasValue && (double.IsNaN(pp.Value) || double.IsInfinity(pp.Value) || pp.Value < 0)) throw new JsonException("Invalid PP.");
    }

    internal static ScorePlayDetails PlayDetails(JToken score, RatingProvider provider)
    {
        var beatLeader = provider == RatingProvider.BeatLeader;
        var accSaber = provider == RatingProvider.AccSaberReloaded;
        var fullCombo = score["fullCombo"];
        return new ScorePlayDetails(
            Count(score["badCuts"]),
            Count(score[accSaber ? "misses" : "missedNotes"]),
            beatLeader || accSaber ? Count(score[beatLeader ? "bombCuts" : "bombHits"]) : null,
            beatLeader || accSaber ? Count(score[beatLeader ? "wallsHit" : "wallHits"]) : null,
            beatLeader || accSaber ? Count(score["pauses"]) : null,
            !accSaber && fullCombo?.Type == JTokenType.Boolean ? fullCombo.Value<bool>() : (bool?)null,
            ReadDevice(score, provider), beatLeader ? ScoreAnalyticsOverview.Parse(score) : null);
    }

    private static ScoreDevice? ReadDevice(JToken score, RatingProvider provider)
    {
        if (provider == RatingProvider.AccSaberReloaded) return null;
        var ss = score["device"] as JObject;
        var beatLeader = provider == RatingProvider.BeatLeader;
        var headset = Text(beatLeader ? score["headsetName"] : ss?["hmd"]);
        var headsetId = Count(score[beatLeader ? "hmd" : "legacyHmdId"]);
        var controller = beatLeader ? Text(score["controllerName"]) : null;
        var controllerId = beatLeader ? Count(score["controller"]) : null;
        var left = beatLeader ? null : Text(ss?["controllerLeft"]);
        var right = beatLeader ? null : Text(ss?["controllerRight"]);
        return headset != null || headsetId.HasValue || controller != null || controllerId.HasValue || left != null || right != null
            ? new ScoreDevice(headset, headsetId, controller, controllerId, left, right) : null;
    }

    internal static PlayMatchFields MatchFields(JToken score, RatingProvider provider)
    {
        var baseScore = score[provider == RatingProvider.BeatLeader ? "baseScore"
            : provider == RatingProvider.ScoreSaber ? "unmodifiedScore" : "scoreNoMods"];
        var timestamp = score[provider == RatingProvider.BeatLeader ? "timepost"
            : provider == RatingProvider.ScoreSaber ? "createdAt" : "timeSet"];
        return new PlayMatchFields(
            baseScore?.Type == JTokenType.Integer && long.TryParse(baseScore.ToString(Formatting.None),
                NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null,
            provider == RatingProvider.BeatLeader
                ? ScoreDisplay.UnixSeconds(timestamp?.Type == JTokenType.Integer ? timestamp.ToString(Formatting.None) : ReadString(timestamp))
                : ScoreDisplay.IsoTimestamp(ReadString(timestamp)), Count(score["maxCombo"]));
    }

    internal static string? ModifierList(JToken? value)
    {
        if (value == null || value.Type == JTokenType.Null) return null;
        if (value is not JArray array || array.Any(item => item.Type != JTokenType.String))
            throw new JsonException("Expected an array of modifier strings.");
        return string.Join(",", array.Values<string>());
    }

    private const string CountryCodes =
        " AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ" +
        " CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR" +
        " GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP" +
        " KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT" +
        " MU MV MW MX MY MZ NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW" +
        " SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ" +
        " UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW ";

    internal static string? Country(JToken? value)
    {
        var country = ReadString(value)?.ToUpperInvariant();
        return country?.Length == 2 && CountryCodes.Contains(" " + country + " ", StringComparison.Ordinal)
            ? country : null;
    }

    internal static ScoreProfile? Profile(JObject? player, RatingProvider provider)
    {
        if (player == null) return null;
        var country = Country(player["country"]);
        List<ScoreClan>? clans = null;
        if (provider == RatingProvider.BeatLeader && player["clans"] is JArray entries)
            foreach (var entry in entries)
            {
                if (entry is not JObject clan || ReadString(clan["tag"])?.Trim() is not { Length: > 0 } tag) continue;
                var id = clan["id"] is { Type: JTokenType.Integer } number ? number.ToString(Formatting.None) : ReadString(clan["id"]);
                var color = ReadString(clan["color"]);
                uint? rgb = color is { Length: 7 } && color[0] == '#'
                    && uint.TryParse(color.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed : null;
                (clans ??= new()).Add(new ScoreClan(id, tag, ReadString(clan["name"]), rgb));
            }
        var name = Text(player["name"]);
        var avatar = ReadString(player["avatar"]);
        var beatLeader = provider == RatingProvider.BeatLeader;
        var rank = beatLeader ? Count(player["rank"]) : null;
        var countryRank = beatLeader ? Count(player["countryRank"]) : null;
        var pp = beatLeader ? NonNegativeNumber(player["pp"]) : null;
        var prestige = beatLeader ? PrestigeProgress.ValidPrestige(Count(player["prestige"])) : null;
        var level = beatLeader && Count(player["level"]) is int parsedLevel && parsedLevel <= PrestigeProgress.MaxLevel
            ? parsedLevel : (int?)null;
        var experience = beatLeader ? Count(player["experience"]) : null;
        var socials = beatLeader ? ReadSocialLinks(player["socials"]) : null;
        if (country == null && clans == null && name == null && avatar == null && rank == null && countryRank == null
            && pp == null && prestige == null && level == null && experience == null && socials == null) return null;
        return new ScoreProfile(country, clans == null ? Array.Empty<ScoreClan>() : clans.AsReadOnly())
        {
            Name = name, AvatarUrl = avatar, AvatarRevision = provider == RatingProvider.ScoreSaber
                && player["avatarVersion"] is { Type: JTokenType.Integer } version ? version.ToString(Formatting.None) : null,
            GlobalRank = rank, CountryRank = countryRank, TotalPp = pp,
            Prestige = prestige, Level = level, Experience = experience, Socials = socials,
            Platform = beatLeader ? ReadString(player["platform"]) : null
        };
    }

    private static ScoreSocialLinks? ReadSocialLinks(JToken? value)
    {
        if (value is not JArray entries) return null;
        Uri? twitter = null, twitch = null, youtube = null;
        foreach (var entry in entries)
        {
            if (entry is not JObject social || social["hidden"]?.Type != JTokenType.Boolean || social.Value<bool>("hidden")
                || !Uri.TryCreate(ReadString(social["link"]), UriKind.Absolute, out var link)
                || link.Scheme != Uri.UriSchemeHttps || !link.IsDefaultPort || link.UserInfo.Length != 0) continue;
            switch (ReadString(social["service"])?.ToUpperInvariant())
            {
                case "TWITTER" when link.Host is "twitter.com" or "www.twitter.com" or "x.com" or "www.x.com":
                    twitter ??= link; break;
                case "TWITCH" when link.Host is "twitch.tv" or "www.twitch.tv":
                    twitch ??= link; break;
                case "YOUTUBE" when link.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be":
                    youtube ??= link; break;
            }
        }
        return twitter == null && twitch == null && youtube == null ? null : new ScoreSocialLinks(twitter, twitch, youtube);
    }

    private static double? NonNegativeNumber(JToken? value) =>
        value?.Type is JTokenType.Float or JTokenType.Integer
        && double.TryParse(value.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        && number >= 0 && !double.IsInfinity(number) ? number : null;

    internal static string? Text(JToken? value) => ReadString(value)?.Trim() is { Length: > 0 } text ? text : null;

    internal static string? ReadString(JToken? value) => value?.Type == JTokenType.String ? value.Value<string>() : null;

    internal static int? Count(JToken? value)
    {
        if (value?.Type != JTokenType.Integer) return null;
        return int.TryParse(value.ToString(Formatting.None), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? count : (int?)null;
    }
}
