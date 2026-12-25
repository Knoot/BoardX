using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BoardX.SSAuthResearch;
using Newtonsoft.Json.Linq;

namespace BoardX.SSCountryPivotResearch;

internal sealed class ScoreRow(JObject value)
{
    internal string Player { get; } = JsonData.Id((value["player"] as JObject)?["id"]);
    internal string Score { get; } = JsonData.Id(value["id"]);
    internal string Country { get; } = (string?)((value["player"] as JObject)?["country"]) ?? "";
    internal int Points { get; } = JsonData.PositiveInt(value["modifiedScore"]);
    internal int Rank { get; } = JsonData.PositiveInt(value["rank"]);
    internal bool Valid => Player.Length != 0 && Score.Length != 0 && Points > 0 && Rank > 0;
    internal bool SameScore(ScoreRow other) => Player == other.Player && Score == other.Score && Points == other.Points;
}

internal sealed class Metadata
{
    private static readonly HashSet<string> PositionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "offset", "start", "index", "position", "startIndex", "startOffset", "startPosition", "startOrdinal",
        "firstIndex", "firstOrdinal", "windowOffset", "windowStart", "windowStartIndex", "windowStartOrdinal",
        "ownerIndex", "ownerPosition", "ownerOrdinal", "viewerIndex", "viewerPosition", "viewerOrdinal",
        "playerIndex", "playerPosition", "playerOrdinal", "scopedRank", "scopedOrdinal"
    };

    public int? Page { get; }
    public int? ItemsPerPage { get; }
    public int? TotalItems { get; }
    public int? TotalPages { get; }
    public Dictionary<string, string> FieldTypes { get; } = new();
    public Dictionary<string, int> PositionFields { get; } = new();
    public int UnreportedFieldNames { get; }

    internal Metadata(JObject value)
    {
        Page = Integer(value["page"]);
        ItemsPerPage = Integer(value["itemsPerPage"]);
        TotalItems = Integer(value["totalItems"]);
        TotalPages = Integer(value["totalPages"]);
        foreach (var field in value.Properties())
        {
            var name = field.Name;
            if (!Regex.IsMatch(name, "\\A[A-Za-z][A-Za-z0-9_]{0,39}\\z", RegexOptions.CultureInvariant)
                || Regex.IsMatch(name, "token|secret|key|session|nonce|proof|email|cookie|userId|playerId|scoreId|steamId", RegexOptions.IgnoreCase))
            { UnreportedFieldNames++; continue; }
            FieldTypes[name] = field.Value.Type.ToString();
            if (PositionNames.Contains(name.Replace("_", "")) && Integer(field.Value) is >= 0 and var position)
                PositionFields[name] = position;
        }
    }

    internal static int? Integer(JToken? token) => token?.Type == JTokenType.Integer
        && int.TryParse(token.ToString(), System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out var result) ? result : null;
}

internal sealed class CountryResponse
{
    internal Metadata Metadata { get; }
    internal ScoreRow[] Rows { get; }
    internal ScoreRow Viewer { get; }
    internal int OwnerIndex { get; }
    internal bool Ties => Rows.Zip(Rows.Skip(1), (a, b) => a.Points == b.Points).Any(value => value);

    internal CountryResponse(JObject result, string owner, int limit)
    {
        if (result["metadata"] is not JObject metadata || result["data"] is not JArray rows || rows.Count > limit)
            throw new StopTrial("invalid-country-shape");
        Metadata = new Metadata(metadata);
        if (result["playerScore"] is not JObject playerScore) throw new StopTrial("viewer-missing");
        Viewer = new ScoreRow(playerScore);
        if (!Viewer.Valid || Viewer.Player != owner || !Regex.IsMatch(Viewer.Country, "\\A[A-Z]{2}\\z", RegexOptions.CultureInvariant))
            throw new StopTrial("viewer-or-country-mismatch");
        Rows = rows.Select(row => new ScoreRow(row as JObject ?? throw new StopTrial("invalid-country-row"))).ToArray();
        if (Rows.Any(row => !row.Valid || row.Country != Viewer.Country)
            || Rows.Select(row => row.Player).Distinct(StringComparer.Ordinal).Count() != Rows.Length
            || Rows.Select(row => row.Score).Distinct(StringComparer.Ordinal).Count() != Rows.Length
            || Rows.Zip(Rows.Skip(1), (a, b) => a.Points < b.Points).Any(value => value))
            throw new StopTrial("country-filter-order-or-duplicates");
        OwnerIndex = Array.FindIndex(Rows, row => row.Player == owner);
        if (OwnerIndex >= 0 && !Rows[OwnerIndex].SameScore(Viewer)) throw new StopTrial("ordinary-row-and-viewer-score-mismatch");
    }
}

internal sealed class PivotObservation
{
    public int RequestedPage => 1;
    public int RequestedLimit { get; }
    public Metadata Metadata { get; }
    public int RowCount { get; }
    public bool OwnerInData => OwnerIndexInWindow.HasValue;
    public int? OwnerIndexInWindow { get; }
    public int? OwnerRawRank { get; }
    public int ViewerRawRank { get; }
    public bool ViewerScoreMatches => true;
    public bool OwnerRankStable { get; }
    public bool Ties { get; }
    public int OverlapRows { get; }
    public int? StartOrdinal { get; }
    public int? EndOrdinal { get; }
    public bool ExactContinuousReferenceSlice => StartOrdinal.HasValue;
    public bool? StartsOnOrdinaryBoundary => StartOrdinal.HasValue ? (StartOrdinal.Value - 1) % RequestedLimit == 0 : null;
    public int OrdinaryPageOfOwner { get; }
    public int? OrdinaryPageOfStart => StartOrdinal.HasValue ? PivotEvidence.PageOf(StartOrdinal.Value, RequestedLimit) : null;
    public bool? ReturnedPageMatchesOwner => Matches(Metadata.Page, OrdinaryPageOfOwner);
    public bool? ReturnedPageMatchesStart => Matches(Metadata.Page, OrdinaryPageOfStart);
    public bool? ReturnedPageMatchesRequest => Matches(Metadata.Page, RequestedPage);
    public bool? ItemsPerPageMatchesRequest => Matches(Metadata.ItemsPerPage, RequestedLimit);
    public bool? TotalPagesMatchOrdinary => Matches(Metadata.TotalPages, OrdinaryPageCount);
    public bool? TotalMatchesCountry { get; }
    public bool? TotalMatchesWindow => Matches(Metadata.TotalItems, RowCount);
    public int OrdinaryPageCount { get; }
    public bool MatchesAlignedOwnerRows { get; }
    public bool ReusableAsAlignedBlock => MatchesAlignedOwnerRows && ReturnedPageMatchesOwner == true
        && TotalMatchesCountry == true && ItemsPerPageMatchesRequest == true && TotalPagesMatchOrdinary == true && OwnerRankStable;

    internal bool Comparable => ExactContinuousReferenceSlice && OwnerInData && OwnerRankStable && TotalMatchesCountry == true;

    internal PivotObservation(CountryResponse reference, CountryResponse pivot, int limit)
    {
        RequestedLimit = limit;
        Metadata = pivot.Metadata;
        RowCount = pivot.Rows.Length;
        OwnerIndexInWindow = pivot.OwnerIndex < 0 ? null : pivot.OwnerIndex + 1;
        OwnerRawRank = pivot.OwnerIndex < 0 ? null : pivot.Rows[pivot.OwnerIndex].Rank;
        ViewerRawRank = pivot.Viewer.Rank;
        OwnerRankStable = pivot.Viewer.Rank == reference.Viewer.Rank && (!OwnerInData || OwnerRawRank == ViewerRawRank);
        Ties = pivot.Ties;
        var total = reference.Metadata.TotalItems!.Value;
        TotalMatchesCountry = Matches(Metadata.TotalItems, total);
        OrdinaryPageCount = PivotEvidence.PageOf(total, limit);
        OrdinaryPageOfOwner = PivotEvidence.PageOf(reference.OwnerIndex + 1, limit);

        var referenceIndices = reference.Rows.Select((row, index) => (row.Score, index))
            .ToDictionary(entry => entry.Score, entry => entry.index, StringComparer.Ordinal);
        var start = -1;
        var continuous = RowCount > 0;
        for (var i = 0; i < RowCount; i++)
        {
            if (!referenceIndices.TryGetValue(pivot.Rows[i].Score, out var referenceIndex)) { continuous = false; continue; }
            OverlapRows++;
            if (i == 0) start = referenceIndex;
            if (referenceIndex != start + i || !reference.Rows[referenceIndex].SameScore(pivot.Rows[i])) continuous = false;
        }
        if (continuous && start >= 0)
        {
            StartOrdinal = start + 1;
            EndOrdinal = start + RowCount;
        }
        var ownerPageStart = (OrdinaryPageOfOwner - 1) * limit;
        MatchesAlignedOwnerRows = OwnerInData && ExactContinuousReferenceSlice && start == ownerPageStart
            && RowCount == Math.Min(limit, total - ownerPageStart);
    }

    private static bool? Matches(int? actual, int? expected) => actual.HasValue && expected.HasValue ? actual == expected : null;
}

internal static class PivotEvidence
{
    internal static int PageOf(int ordinal, int size) => (ordinal - 1) / size + 1;

    internal static CountryResponse Reference(JObject json, string owner, Dictionary<string, object> evidence)
    {
        var result = new CountryResponse(json, owner, 100);
        var m = result.Metadata;
        var ordinal = result.OwnerIndex + 1;
        var usable = m.Page == 1 && m.ItemsPerPage == 100 && m.TotalItems is > 0 and var total
            && m.TotalPages == PageOf(total, 100) && result.Rows.Length == Math.Min(total, 100)
            && ordinal > 0 && result.Viewer.Rank == result.Rows[result.OwnerIndex].Rank;
        evidence["Q1"] = new
        {
            requestedPage = 1, requestedLimit = 100, metadata = m, rowCount = result.Rows.Length, ties = result.Ties,
            ownerInData = ordinal > 0, viewerRawRank = result.Viewer.Rank,
            ownerRawRank = ordinal > 0 ? result.Rows[result.OwnerIndex].Rank : (int?)null,
            exactOwnerAndScoreMatch = ordinal > 0, usable,
            ordinal = usable ? ordinal : (int?)null, matchesManualOrdinal20 = usable ? ordinal == 20 : (bool?)null,
            ordinary = usable ? new[] { Range(ordinal, 9, m.TotalItems!.Value), Range(ordinal, 18, m.TotalItems!.Value) } : null
        };
        if (!usable) throw new StopTrial(ordinal == 0 ? "inconclusive-owner-outside-reference" : "inconclusive-ordinary-reference");
        return result;
    }

    private static object Range(int ordinal, int limit, int total)
    {
        var page = PageOf(ordinal, limit);
        return new { limit, page, first = (page - 1) * limit + 1, last = Math.Min(page * limit, total) };
    }

    internal static PivotObservation Compare(CountryResponse reference, JObject json, int limit)
    {
        var pivot = new CountryResponse(json, reference.Viewer.Player, limit);
        if (!pivot.Viewer.SameScore(reference.Viewer) || pivot.Viewer.Country != reference.Viewer.Country)
            throw new StopTrial("pivot-changed-viewer-score-or-country");
        return new PivotObservation(reference, pivot, limit);
    }

    internal static object Classify(PivotObservation nine, PivotObservation eighteen, int ownerOrdinal)
    {
        var comparable = nine.Comparable && eighteen.Comparable;
        var owner = nine.ReturnedPageMatchesOwner == true && eighteen.ReturnedPageMatchesOwner == true;
        var start = nine.ReturnedPageMatchesStart == true && eighteen.ReturnedPageMatchesStart == true;
        var request = nine.ReturnedPageMatchesRequest == true && eighteen.ReturnedPageMatchesRequest == true;
        bool OwnerDistinguished(PivotObservation observation) => observation.ReturnedPageMatchesStart == false
            && observation.ReturnedPageMatchesRequest == false;
        var meaning = !comparable ? "Inconclusive" : owner && OwnerDistinguished(nine) && OwnerDistinguished(eighteen)
            ? "OrdinaryOwnerPageCandidate" : !owner && start && !request ? "WindowStartPage"
            : !owner && request && !start ? "PivotRelativeOrRequestPage" : "OtherOrInconclusive";
        var positionCandidates = comparable ? PositionCandidates(nine, eighteen, ownerOrdinal) : Array.Empty<PositionCandidate>();
        var determinedField = positionCandidates.GroupBy(candidate => candidate.Field, StringComparer.Ordinal)
            .Any(group => group.Count() == 1);
        return new
        {
            comparable, pageMeaning = meaning,
            sharedPageHypotheses = new { owner, start, request },
            positionCandidates,
            ordinaryLookup = meaning == "OrdinaryOwnerPageCandidate" || determinedField
                ? "CandidateInMeasuredSizes" : comparable ? "NoExactPositionDemonstrated" : "Inconclusive",
            alignedCacheAtLimit9 = nine.ReusableAsAlignedBlock, alignedCacheAtLimit18 = eighteen.ReusableAsAlignedBlock,
            productionLimitsTested = false
        };
    }

    private sealed class PositionCandidate(string field, string interpretation, int ordinal9, int ordinal18)
    {
        public string Field { get; } = field;
        public string Interpretation { get; } = interpretation;
        public int ReconstructedOrdinal9 { get; } = ordinal9;
        public int ReconstructedOrdinal18 { get; } = ordinal18;
    }

    private static PositionCandidate[] PositionCandidates(PivotObservation a, PivotObservation b, int ordinal)
    {
        var candidates = new List<PositionCandidate>();
        foreach (var field in a.Metadata.PositionFields)
        {
            if (!b.Metadata.PositionFields.TryGetValue(field.Key, out var second)) continue;
            var indexA = a.OwnerIndexInWindow!.Value;
            var indexB = b.OwnerIndexInWindow!.Value;
            if (field.Value == ordinal && second == ordinal)
                candidates.Add(new(field.Key, "one-based-owner", field.Value, second));
            if (field.Value == ordinal - 1 && second == ordinal - 1)
                candidates.Add(new(field.Key, "zero-based-owner", field.Value + 1, second + 1));
            if (field.Value == a.StartOrdinal && second == b.StartOrdinal)
                candidates.Add(new(field.Key, "one-based-window-start", field.Value + indexA - 1, second + indexB - 1));
            if (field.Value == a.StartOrdinal - 1 && second == b.StartOrdinal - 1)
                candidates.Add(new(field.Key, "zero-based-window-start", field.Value + indexA, second + indexB));
        }
        return candidates.ToArray();
    }
}
