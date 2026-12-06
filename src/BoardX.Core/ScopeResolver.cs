using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX.Core;

public sealed class ScopeResolver(LeaderboardHttpTransport transport, ILocalPlayerSource local)
{
    private readonly Dictionary<(RatingProvider Provider, string Id), (string Country, DateTimeOffset At)> _countries = new();

    public async Task<LeaderboardQuery> ResolveAsync(LeaderboardQuery query, CancellationToken token, bool refresh = false)
    {
        if (query.Selection == LeaderboardScope.Global ||
            query.Selection == LeaderboardScope.Following && query.Provider == RatingProvider.ScoreSaber) return query;
        var player = await local.GetAsync(token);
        token.ThrowIfCancellationRequested();
        if (player == null) return query;
        return await ResolveForPlayerAsync(query, player.ProfileId, token, refresh);
    }

    public async Task<LeaderboardQuery?> ResolveObservedAsync(ShadowNavigation navigation, CancellationToken token)
    {
        var query = navigation.Query;
        if (query.Selection == LeaderboardScope.Global) return query;
        var player = await local.GetAsync(token);
        token.ThrowIfCancellationRequested();
        if (player == null || !StringComparer.Ordinal.Equals(player.ProfileId, navigation.Owner)) return null;
        var resolved = await ResolveForPlayerAsync(query, player.ProfileId, token, false);
        return resolved.Selection == LeaderboardScope.Country && resolved.Country == null ? null : resolved;
    }

    private async Task<LeaderboardQuery> ResolveForPlayerAsync(LeaderboardQuery query, string id, CancellationToken token, bool refresh)
    {
        if (query.Selection == LeaderboardScope.Following)
            return new LeaderboardQuery(query.Provider, query.Map, query.PageNumber, query.Selection, playerId: id);
        var key = (query.Provider, id);
        if (!refresh && _countries.TryGetValue(key, out var saved) && DateTimeOffset.UtcNow - saved.At < TimeSpan.FromMinutes(2))
            return WithCountry(saved.Country);

        var url = query.Provider == RatingProvider.BeatLeader
            ? "https://api.beatleader.com/player/" + Uri.EscapeDataString(id)
            : "https://scoresaber.com/api/v2/players/" + Uri.EscapeDataString(id) + "/basic";
        try
        {
            var json = await transport.GetAsync(query.Provider, url, token, kind: "scopeProfile");
            token.ThrowIfCancellationRequested();
            var value = ScoreJson.Read(json);
            if (ScoreJson.Id(value["id"]) != id) return query;
            var country = value.Value<string>("country")?.ToUpperInvariant();
            if (country == null || country.Length != 2 || country[0] is < 'A' or > 'Z' || country[1] is < 'A' or > 'Z'
                || country is "XX" or "ZZ") return query;
            if (_countries.Count >= 8 && !_countries.ContainsKey(key)) _countries.Clear();
            _countries[key] = (country, DateTimeOffset.UtcNow);
            return WithCountry(country);
        }
        catch (Exception error) when (error is ProviderException || error is System.Net.Http.HttpRequestException || error is Newtonsoft.Json.JsonException)
        { return query; }

        LeaderboardQuery WithCountry(string code) =>
            new(query.Provider, query.Map, query.PageNumber, query.Selection, code, id);
    }
}
