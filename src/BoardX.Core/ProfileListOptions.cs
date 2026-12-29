using System;
using System.Globalization;
using System.Linq;

namespace BoardX.Core;

internal enum ProfileSort { Date, PP, Accuracy, Stars, Rank, Relevance }

internal readonly record struct ProfileListOptions(ProfileSort Sort, bool Ascending = false, string? Search = null,
    decimal? MinStars = null, decimal? MaxStars = null, bool ReplaysOnly = false)
{
    // scoresstats accepts stars/rank in the schema but does not reliably order the attempts by them.
    internal ProfileSort LastSortFor(ProfileList tab) =>
        tab is ProfileList.Attempts or ProfileList.Current ? ProfileSort.Accuracy
        : string.IsNullOrWhiteSpace(Search) ? ProfileSort.Rank : ProfileSort.Relevance;

    internal ProfileSort SortFor(ProfileList tab) => Sort <= LastSortFor(tab) ? Sort : ProfileSort.Date;

    internal ProfileListOptions WithSearch(string text) =>
        string.IsNullOrWhiteSpace(text)
            ? this with { Search = null, Sort = Sort == ProfileSort.Relevance ? ProfileSort.Date : Sort }
            : this with { Search = text.Trim() };

    internal string Parameters(ProfileList tab)
    {
        var sort = SortFor(tab);
        // Relevance is a search preference. The normal sort key breaks ties.
        var key = sort switch
        {
            ProfileSort.PP => "pp",
            ProfileSort.Accuracy => "acc",
            ProfileSort.Stars => "stars",
            ProfileSort.Rank => "rank",
            _ => "date"
        };
        var query = "&sortBy=" + key + "&order=" + (Ascending ? "asc" : "desc");
        if (!string.IsNullOrWhiteSpace(Search))
        {
            query += "&search=" + Uri.EscapeDataString(Search.Trim());
            if (tab is ProfileList.All or ProfileList.Ranked)
                query += sort == ProfileSort.Relevance ? "&noSearchSort=false" : "&noSearchSort=true";
        }
        if (MinStars.HasValue) query += "&stars_from=" + Stars(MinStars);
        if (MaxStars.HasValue) query += "&stars_to=" + Stars(MaxStars);
        return query;
    }

    internal static string Stars(decimal? value) =>
        value?.ToString("0.############################", CultureInfo.InvariantCulture) ?? "";

    internal bool TrySetStars(bool minimum, string input, out ProfileListOptions result)
    {
        result = this;
        decimal? bound = null;
        if (!string.IsNullOrWhiteSpace(input))
        {
            if (!decimal.TryParse(input.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value)) return false;
            bound = value;
        }
        var next = minimum ? this with { MinStars = bound } : this with { MaxStars = bound };
        if (next.MinStars > next.MaxStars) return false;
        result = next;
        return true;
    }

    // History is one complete response, shared with other tabs. Never reorder the cached array.
    internal ProfilePage OrderHistory(ProfilePage history)
    {
        if (Sort == ProfileSort.Date && !Ascending) return history;
        Func<ProfilePlay, double?> key = Sort switch
        {
            ProfileSort.Accuracy => play => play.Accuracy,
            ProfileSort.PP => play => play.Points,
            _ => play => play.Date?.ToUnixTimeSeconds()
        };
        var sorted = Ascending ? history.Plays.OrderBy(play => key(play) ?? double.PositiveInfinity)
            : history.Plays.OrderByDescending(key);
        return history with { Plays = sorted.ToArray() };
    }
}
