using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BoardX.SSAuthResearch;

namespace BoardX.SSApiResearch;

internal sealed class MatrixTrial(MatrixHttp http, Func<string?> currentOwner,
    Func<string, CancellationToken, Task<FriendsSnapshot>> readFriends, Func<Task<string>> requestProof, TimeSpan settle)
{
    private string? _owner;
    private Row? _gee;
    private Row? _wakeUp;
    private FriendsSnapshot? _friends;
    private bool _attempted;
    internal int ProofCalls { get; private set; }
    internal bool ProofAvailable { get; private set; }
    internal bool ExchangeAccepted { get; private set; }
    internal bool? FriendsStableAfter { get; private set; }
    internal int? FriendsCount { get; private set; }
    internal bool OwnerCurrent => _owner == null || _owner == currentOwner();
    internal Dictionary<string, object> Evidence { get; } = new();

    internal async Task PrepareAsync(CancellationToken token)
    {
        if (_owner != null) throw new StopTrial("already-prepared");
        _owner = currentOwner();
        Ensure(token);
        _gee = new Row(await http.PersonalAsync(Query.PersonalGee, _owner!, token));
        Ensure(token);
        _wakeUp = new Row(await http.PersonalAsync(Query.PersonalWakeUp, _owner!, token));
        Ensure(token);
        if (!_gee.Valid || !_wakeUp.Valid || _gee.Player != _owner || _wakeUp.Player != _owner
            || !RankEvidence.ValidCountry(_gee.Country) || _gee.Country != _wakeUp.Country)
            throw new StopTrial("public-owner-or-country-mismatch");
        Evidence["reference"] = new { geeGlobalRank = _gee.Rank, wakeUpGlobalRank = _wakeUp.Rank, countryConfirmed = true };
    }

    internal async Task ValidateAsync(bool originalTablesConfirmed, string name, CancellationToken token)
    {
        if (!originalTablesConfirmed || _attempted || _gee == null || _wakeUp == null)
            throw new StopTrial("trial-not-armed");
        _attempted = true;
        Ensure(token);
        var initial = await readFriends(_owner!, token);
        await Task.Delay(settle, token);
        Ensure(token);
        var stable = await readFriends(_owner!, token);
        if (!initial.SameSet(stable)) throw new StopTrial("friends-changed-before-proof");
        Ensure(token);
        ProofCalls++;
        var proof = await Trial.WaitOwnAsync(requestProof(), token);
        Ensure(token);
        ProofAvailable = !string.IsNullOrWhiteSpace(proof);
        if (!ProofAvailable) throw new StopTrial("proof-unavailable");
        var prePost = await readFriends(_owner!, token);
        if (!stable.SameSet(prePost)) throw new StopTrial("friends-changed-before-post");
        Ensure(token);
        _friends = prePost;
        FriendsCount = prePost.Count;
        var session = await http.AuthAsync(_owner!, name, proof, prePost, token);
        proof = "";
        ExchangeAccepted = true;
        Ensure(token);
        await ReadMatrixAsync(session, _gee, _wakeUp, prePost, token);
    }

    private async Task ReadMatrixAsync(Session session, Row gee, Row wakeUp, FriendsSnapshot friends, CancellationToken token)
    {
        async Task<Block> Get(Query query, Row reference, int page = 1, string? country = null)
        {
            Ensure(token);
            var result = await http.ScoresAsync(query, session, gee.Country, token);
            Ensure(token);
            var block = new Block(result!, page, 100, country: country);
            block.VerifyViewer(reference, required: query == Query.Global);
            return block;
        }

        var global = await Get(Query.Global, gee);
        if (global.Viewer!.Rank != gee.Rank || gee.Rank > global.Total
            || global.Ordinal(gee) is int globalOrdinal && globalOrdinal != gee.Rank)
            throw new StopTrial("global-rank-changed");
        Evidence["Q1"] = RankEvidence.Summary(global, gee, "global");

        var country = await Get(Query.Country, gee, country: gee.Country);
        Evidence["Q2"] = RankEvidence.Summary(country, gee, "country");
        var ordinal = country.Ordinal(gee);
        Block? second = null;
        if (!ordinal.HasValue && country.Total is > 100 and <= 200 && country.Total <= global.Total)
        {
            second = await Get(Query.CountryNext, gee, 2, gee.Country);
            if (country.Total != second.Total || country.Rows.Last().Points < second.Rows.First().Points
                || country.Rows.Select(row => row.Player).Intersect(second.Rows.Select(row => row.Player)).Any()
                || country.Rows.Select(row => row.Score).Intersect(second.Rows.Select(row => row.Score)).Any()
                || country.Viewer != null && second.Viewer != null && country.Viewer.Rank != second.Viewer.Rank)
                throw new StopTrial("country-snapshot-changed");
            Evidence["Q2block2"] = RankEvidence.Summary(second, gee, "country");
            ordinal = second.Ordinal(gee);
        }

        var filteredFriends = await Get(Query.Friends, wakeUp);
        Evidence["Q3"] = RankEvidence.Summary(filteredFriends, wakeUp, "friends");
        if (friends.Count <= 11 && filteredFriends.Total <= 12)
        {
            Ensure(token);
            var rawLegacy = await http.LegacyAsync(wakeUp.Player, friends, token);
            Ensure(token);
            Evidence["LegacyParity"] = RankEvidence.Legacy(filteredFriends, new Block(rawLegacy, 1, 12, legacy: true), wakeUp, friends);
        }

        if (RankEvidence.Meaning(gee.Rank, ordinal, country.Viewer?.Rank) != "Scoped")
        {
            Ensure(token);
            var pivot = await http.ScoresAsync(Query.CountryPivot, session, gee.Country, token);
            Ensure(token);
            if (pivot == null) Evidence["Q4"] = new { verdict = "Unsupported" };
            else
            {
                try
                {
                    var centered = new Block(pivot, 1, 10, pivot: true, country: gee.Country);
                    centered.VerifyViewer(gee, required: false);
                    Evidence["Q4"] = RankEvidence.Pivot(centered, country, second, gee);
                }
                catch (StopTrial error) when (error.Message is "missing-metadata" or "invalid-pagination" or "invalid-total" or "invalid-rows-order-or-filter")
                {
                    Evidence["Q4"] = new { verdict = "IncompatibleShapeOrFilter", reason = error.Message };
                }
            }
        }

        // The production path sends an explicit country code. One comparison settles this compatibility question.
        var explicitCountry = await Get(Query.ExplicitCountry, gee, country: gee.Country);
        Evidence["Q5"] = new { parity = RankEvidence.SameOrder(country, explicitCountry),
            viewerRankMatches = country.Viewer?.Rank == explicitCountry.Viewer?.Rank,
            result = RankEvidence.Summary(explicitCountry, gee, "explicit-country") };
    }

    internal async Task CompareAsync(CancellationToken token)
    {
        if (_friends == null || !Evidence.ContainsKey("Q1") || FriendsStableAfter.HasValue)
            throw new StopTrial("comparison-not-armed");
        Ensure(token);
        FriendsStableAfter = _friends.SameSet(await readFriends(_owner!, token));
        Ensure(token);
        if (FriendsStableAfter == false) throw new StopTrial("friends-changed-after-post");
    }

    internal void ClearPrivateState() { _owner = null; _gee = null; _wakeUp = null; _friends = null; }

    private void Ensure(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_owner == null || !JsonData.IsId(_owner) || _owner != currentOwner()) throw new StopTrial("owner-or-menu-changed");
    }
}
