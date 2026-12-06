using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using BoardX.Core;
using HarmonyLib;

namespace BoardX;

internal sealed partial class BeatLeaderObserver
{
    // Exact object identity links the request processor, response and UI callback.
    private readonly Dictionary<object, (ShadowNavigation Navigation, long Sequence)> _requests = new(ReferenceEquality.Instance);
    private readonly Dictionary<object, (ShadowNavigation Navigation, long Sequence)> _responses = new(ReferenceEquality.Instance);
    private long _requestSequence;
    private FieldInfo _requestMessage = null!;
    private PropertyInfo _processorResult = null!;
    private PropertyInfo _requestState = null!;
    private PropertyInfo _publishedResult = null!;
    private FieldInfo _currentPage = null!;
    private FieldInfo _mainRows = null!;
    private FieldInfo _originalPlayer = null!;
    private FieldInfo _scoreId = null!;
    private FieldInfo _rank = null!;
    private FieldInfo _playerId = null!;
    private MethodInfo _isHidden = null!;
    private Action<ShadowNavigation, IReadOnlyList<SnapshotRow>>? _published;

    private sealed class ReferenceEquality : IEqualityComparer<object>
    {
        internal static readonly ReferenceEquality Instance = new();
        bool IEqualityComparer<object>.Equals(object? a, object? b) => ReferenceEquals(a, b);
        int IEqualityComparer<object>.GetHashCode(object value) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);
    }

    internal bool AttachComparator(Action<ShadowNavigation, IReadOnlyList<SnapshotRow>> published)
    {
        var assembly = _type.DeclaringType!.Assembly;
        var content = assembly.GetType("BeatLeader.ScoresTableContent");
        var processor = assembly.GetType("BeatLeader.WebRequests.WebRequestProcessor`1");
        var request = assembly.GetType("BeatLeader.WebRequests.IWebRequest`1");
        var state = assembly.GetType("BeatLeader.WebRequests.RequestState");
        var table = assembly.GetType("BeatLeader.Components.MainScoresTable");
        var score = assembly.GetType("BeatLeader.Models.Score");
        var player = assembly.GetType("BeatLeader.Models.Player");
        if (content == null || processor == null || request == null || state == null || score == null || player == null) return false;
        processor = processor.MakeGenericType(content);
        request = request.MakeGenericType(content);
        var start = processor.GetMethod("ProcessWebRequest", Any, null, new[] { typeof(System.Threading.CancellationToken) }, null);
        var finish = processor.GetMethod("InvokeStateEvent", Any, null, Type.EmptyTypes, null);
        var publish = table?.GetMethod("OnScoresRequestStateChanged", Any, null, new[] { request, state, typeof(string) }, null);
        if (start == null || finish == null || publish == null ||
            processor.GetField("_requestMessage", Any) is not { } message ||
            processor.GetProperty("Result", Any) is not { } result ||
            processor.GetProperty("RequestState", Any) is not { } requestState ||
            request.GetProperty("Result", Any) is not { } publication ||
            content.GetField("CurrentPage", Any) is not { } currentPage ||
            content.GetField("MainRowContents", Any) is not { } mainRows ||
            score.GetField("originalPlayer", Any) is not { } originalPlayer ||
            score.GetField("id", Any) is not { } scoreId ||
            score.GetField("rank", Any) is not { } rank ||
            player.GetField("id", Any) is not { } playerId ||
            assembly.GetType("BeatLeader.DataManager.HiddenPlayersCache")?.GetMethod("IsHidden", Any, null, new[] { player }, null)
                is not { } isHidden) return false;
        _requestMessage = message; _processorResult = result; _requestState = requestState; _publishedResult = publication;
        _currentPage = currentPage; _mainRows = mainRows; _originalPlayer = originalPlayer; _scoreId = scoreId;
        _rank = rank; _playerId = playerId; _isHidden = isHidden;
        var originalCount = _targets.Count;
        try
        {
            _targets.Add(start);
            _harmony.Patch(start, prefix: new HarmonyMethod(typeof(BeatLeaderObserver), nameof(BeforeRequest)));
            _targets.Add(finish);
            _harmony.Patch(finish, prefix: new HarmonyMethod(typeof(BeatLeaderObserver), nameof(BeforeStateEvent)));
            Patch(publish, nameof(AfterPublication));
            _published = published;
            return true;
        }
        catch (Exception)
        {
            foreach (var target in _targets.Skip(originalCount))
                _harmony.Unpatch(target, HarmonyPatchType.All, Owner);
            _targets.RemoveRange(originalCount, _targets.Count - originalCount);
            return false;
        }
    }

    private static void BeforeRequest(object __instance)
    {
        try
        {
            if (_active is not { } o || o._published == null || !o.IsVisible || !o.IsPlayerTable
                || o._requestMessage.GetValue(__instance) is not HttpRequestMessage request
                || request.RequestUri is not { } uri || ParseDescriptor(uri) is not { } navigation) return;
            lock (o._gate)
                if (!o._disposed) Store(o._requests, __instance, (navigation, ++o._requestSequence));
        }
        catch (Exception) { }
    }

    private static ShadowNavigation? ParseDescriptor(Uri uri)
    {
        if (!uri.IsAbsoluteUri) return null;
        var path = uri.AbsolutePath.Split('/');
        if (path.Length != 9 || path[1] != "v3" || path[2] != "scores" || path[8] != "page") return null;
        var values = uri.Query.TrimStart('?').Split('&');
        string? Read(string name)
        {
            var match = values.FirstOrDefault(value => value.StartsWith(name + "=", StringComparison.Ordinal));
            return match == null ? null : Uri.UnescapeDataString(match.Substring(name.Length + 1));
        }
        if (Read("count") != "10" || !int.TryParse(Read("page"), NumberStyles.None, CultureInfo.InvariantCulture, out var page))
            return null;
        var map = new MapContext(path[3], Uri.UnescapeDataString(path[4]), Uri.UnescapeDataString(path[5]));
        return ShadowNavigation.FromBeatLeader(map, Read("player"), path[6], path[7], page);
    }

    private static void BeforeStateEvent(object __instance)
    {
        try
        {
            if (_active is not { } o || o._published == null || o._requestState.GetValue(__instance)?.ToString() != "Finished"
                || o._processorResult.GetValue(__instance) is not { } content) return;
            lock (o._gate)
                if (!o._disposed && o._requests.Remove(__instance, out var navigation))
                    Store(o._responses, content, navigation);
        }
        catch (Exception) { }
    }

    private static void AfterPublication(object __0, object __1)
    {
        try
        {
            if (_active is not { } o || o._published == null || __1.ToString() != "Finished" || !o.IsVisible || !o.IsPlayerTable
                || o._publishedResult.GetValue(__0) is not { } content) return;
            ShadowNavigation navigation;
            lock (o._gate)
            {
                if (!o._responses.Remove(content, out var observation) || observation.Sequence != o._requestSequence) return;
                navigation = observation.Navigation;
            }
            if (!Equals(o._currentPage.GetValue(content), navigation.Query.PageNumber)
                || o._mainRows.GetValue(content) is not IEnumerable originalRows) return;
            var rows = new List<SnapshotRow>(10);
            foreach (var score in originalRows)
            {
                if (score == null || rows.Count >= 10 || o._originalPlayer.GetValue(score) is not { } player
                    || Equals(o._isHidden.Invoke(null, new[] { player }), true)
                    || o._playerId.GetValue(player) is not string id || string.IsNullOrEmpty(id)
                    || o._rank.GetValue(score) is not int rank || rank < 1) return;
                var scoreId = o._scoreId.GetValue(score) is int number && number > 0
                    ? number.ToString(CultureInfo.InvariantCulture) : null;
                rows.Add(new SnapshotRow(id, scoreId, rank));
            }
            if (rows.Count > 0) o.DeliverSnapshot(navigation, rows);
        }
        catch (Exception) { }
    }

    private void DeliverSnapshot(ShadowNavigation navigation, IReadOnlyList<SnapshotRow> rows)
    {
        void Publish()
        {
            try { if (!_disposed) _published?.Invoke(navigation, rows); }
            catch (Exception) { }
        }
        if (Environment.CurrentManagedThreadId == _ownerThread) Publish();
        else _main.Post(_ => Publish(), null);
    }

    private static void Store(Dictionary<object, (ShadowNavigation Navigation, long Sequence)> entries, object key, (ShadowNavigation Navigation, long Sequence) navigation)
    {
        if (entries.Count >= 8 && !entries.ContainsKey(key)) entries.Remove(entries.Keys.First());
        entries[key] = navigation;
    }
}
