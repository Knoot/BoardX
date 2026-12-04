using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

public interface ILeaderboardProvider
{
    Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken);
}

public sealed class ProviderException : Exception
{
    public int? StatusCode { get; }
    public TimeSpan? RetryAfter { get; }
    public bool Unsupported { get; }
    public bool Unranked { get; }
    public ProviderException(string message, int? statusCode = null, TimeSpan? retryAfter = null, bool unsupported = false, bool unranked = false) : base(message)
    { StatusCode = statusCode; RetryAfter = retryAfter; Unsupported = unsupported; Unranked = unranked; }
}

public sealed class BeatLeaderProvider : ILeaderboardProvider
{
    private readonly LeaderboardHttpTransport _transport;
    public BeatLeaderProvider(LeaderboardHttpTransport transport) => _transport = transport;
    public async Task<LeaderboardPage> LoadAsync(LeaderboardQuery query, CancellationToken cancellationToken)
    {
        if (query.Provider != RatingProvider.BeatLeader) throw new ArgumentException("Expected a BeatLeader query.", nameof(query));
        var url = "https://api.beatleader.com/v3/scores/" + query.Map.Hash + "/" + Uri.EscapeDataString(query.Map.Difficulty)
            + "/" + Uri.EscapeDataString(query.Map.Mode) + "/general/global/page?player=&page="
            + query.PageNumber.ToString(CultureInfo.InvariantCulture) + "&count=10";
        var json = await _transport.GetAsync(query.Provider, url, cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => Parse(query, json), cancellationToken).ConfigureAwait(false);
    }
    public static LeaderboardPage Parse(LeaderboardQuery query, string json)
    {
        if (query.Provider != RatingProvider.BeatLeader) throw new ArgumentException("Expected a BeatLeader query.", nameof(query));
        var root = ScoreJson.Read(json);
        var data = root["data"] as JArray ?? throw new JsonException("Missing data array.");
        var metadata = root["metadata"] as JObject ?? throw new JsonException("Missing metadata.");
        if (metadata.Value<int?>("page") != query.PageNumber || metadata.Value<int?>("itemsPerPage") != 10 || data.Count > 10)
            throw new JsonException("Unexpected pagination.");
        var total = metadata.Value<int?>("total") ?? throw new JsonException("Missing total.");
        if (total < data.Count) throw new JsonException("Invalid total.");
        var rows = new List<ScoreRow>(data.Count);
        foreach (var token in data)
        {
            var player = token["player"] as JObject ?? throw new JsonException("Missing player.");
            var id = ScoreJson.Id(token["playerId"]);
            if (id != ScoreJson.Id(player["id"])) throw new JsonException("Conflicting player IDs.");
            var accuracy = token.Value<double?>("accuracy") ?? throw new JsonException("Missing accuracy.");
            var rank = token.Value<int?>("rank") ?? throw new JsonException("Missing rank.");
            var score = token.Value<long?>("modifiedScore") ?? throw new JsonException("Missing score.");
            double? pp = token.Value<bool?>("withPp") == true ? token.Value<double?>("pp") : null;
            ScoreJson.Validate(rank, score, accuracy, pp);
            rows.Add(new ScoreRow(new PlayerIdentity("BeatLeader", id, player.Value<string>("platform")), ScoreJson.Id(token["id"]),
                player.Value<string>("name") ?? "?", rank, score, accuracy, pp, token.Value<string>("timeset"), token.Value<string>("modifiers")));
        }
        return new LeaderboardPage(query, rows, total, DateTimeOffset.UtcNow);
    }

}


