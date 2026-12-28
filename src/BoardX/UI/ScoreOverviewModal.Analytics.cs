using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeatSaberMarkupLanguage;
using BoardX.Core;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BoardX.UI;

internal sealed partial class ScoreOverviewModal
{
    private readonly IconButton[] _tabs = new IconButton[6];
    private readonly RectTransform[] _analyticsPanels = new RectTransform[4];
    private readonly (TMP_Text Caption, TMP_Text Value)[] _technical = new (TMP_Text, TMP_Text)[8];
    private readonly (TMP_Text Caption, TMP_Text Value)[,] _hands = new (TMP_Text, TMP_Text)[2, 10];
    private readonly (Image Cell, TMP_Text Text, TMP_Text Percentage)[] _grid = new (Image, TMP_Text, TMP_Text)[12];
    private readonly Color[] _gridColors = new Color[12];
    private double?[]? _gridValues;
    private int _hoveredGrid = -1;
    private TMP_Text _analyticsStatus = null!, _streak = null!, _graphReadout = null!, _graphMin = null!, _graphMax = null!;
    private ScoreAnalyticsPlot _plot = null!;
    private Image _analyticsLoader = null!;
    private HoverHint _ppHint = null!;
    private CancellationTokenSource? _analyticsLoad;
    private AnalyticsResult? _analyticsResult;
    private SecondaryRow? _secondaryPoints;
    private bool _accuracyHover, _ppHover, _scoreSaberRanked;
    private int _tab;

    private void SelectTab(int index)
    {
        if (_tab != index)
        {
            SetGridHover(-1);
            foreach (var hint in _hints) BeatSaberUI.HoverHintController.HideHintInstant(hint);
        }
        _tab = index;
        if (index != 0) _accuracyHover = _ppHover = false;
        _overviewContent.gameObject.SetActive(index == 0);
        SetReplayVisible(index == 5);
        for (var i = 0; i < _tabs.Length; i++)
            _tabs[i].Button.targetGraphic.color = i == index ? BoardStyle.You : BoardStyle.Surface;
        if (index is >= 1 and <= 4)
        {
            EnsureAnalytics();
            RenderAnalytics();
        }
        else
        {
            UpdateAnalyticsVisibility();
            if (index == 0 && _current != null)
            {
                UpdateAccuracyMetric();
                UpdatePpMetric();
            }
        }
        ApplyPendingTypography();
    }

    private void BindAnalyticsHover(TMP_Text value, int index)
    {
        // Use the bounded cell, since a short TMP glyph mesh is a poor VR hit target.
        var parent = (RectTransform)value.transform.parent;
        var input = graphics.Panel(parent, null, Color.clear, input: true);
        input.canvasRenderer.cullTransparentMesh = false;
        input.rectTransform.SetAsFirstSibling();
        BoardTable.Place(input.rectTransform, 0, 0, parent.sizeDelta.x, parent.sizeDelta.y);
        var hover = input.gameObject.AddComponent<ScoreMetricHover>();
        hover.Changed = over =>
        {
            if (!IsShown || _tab != 0 || _current == null || over && !VerifyAction()) return;
            if (index == 4)
            {
                _accuracyHover = over;
                if (over) EnsureAnalytics();
                UpdateAccuracyMetric();
            }
            else
            {
                _ppHover = over;
                UpdatePpMetric();
            }
            ApplyPendingTypography();
        };
        if (index == 5) _ppHint = Hint(input.gameObject, "");
    }

    private void UpdateAccuracyMetric()
    {
        if (_current is not { } score) return;
        var applicable = _accuracyHover && score.CanShowFc;
        var bl = score.Provider == RatingProvider.BeatLeader;
        var fc = applicable ? bl ? score.Details.Analytics?.FcAccuracy : _analyticsResult?.Snapshot?.FcAccuracy : null;
        var loading = applicable && !bl && _analyticsLoad != null;
        SetText(_metrics[4].Label, fc.HasValue || loading ? "FC Accuracy" : "Accuracy");
        SetText(_metrics[4].Value, loading ? "…" : Format(100 * (fc ?? score.Accuracy)) + "%");
    }

    private void UpdatePpMetric()
    {
        if (_current is not { } score) return;
        var points = score.RatingPoints(_scoreSaberRanked, _secondaryPoints, _ppHover)
            .Where(entry => _ppHover || entry.Value != null)
            .Select(entry => "<color=#" + ColorUtility.ToHtmlStringRGB(BoardStyle.Points(entry.Provider)) + ">"
                + (entry.Value ?? ScoreOverview.Missing) + "</color>");
        var line = string.Join(" / ", points);
        SetText(_metrics[5].Label, _ppHover ? "FC PP/AP" : "PP/AP");
        SetText(_metrics[5].Value, line.Length == 0 ? ScoreOverview.Missing : line);
    }

    private void EnsureAnalytics()
    {
        if (analytics == null || _analyticsLoad != null || _analyticsResult != null || _current == null
            || _isCurrent?.Invoke() != true || !ScoreAnalytics.NeedsLoad(_tab, _accuracyHover, _current)) return;
        var request = _analyticsLoad = new CancellationTokenSource();
        _ = LoadAnalyticsAsync(_current, request);
    }

    private async Task LoadAnalyticsAsync(ScoreOverview score, CancellationTokenSource request)
    {
        try
        {
            var result = await analytics!.GetAsync(score.Provider, score.ScoreId, request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(_analyticsLoad, request)
                || !ReferenceEquals(score, _current) || !IsShown || _isCurrent?.Invoke() != true) return;
            _analyticsLoad = null;
            _analyticsResult = result;
            PublishAnalytics();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (ReferenceEquals(_analyticsLoad, request) && IsShown && _isCurrent?.Invoke() == true)
            {
                debug?.Invoke("Score analytics UI: " + error.GetType().Name);
                _analyticsLoad = null;
                _analyticsResult = new(AnalyticsState.TemporaryError);
                PublishAnalytics();
            }
        }
        finally
        {
            if (ReferenceEquals(_analyticsLoad, request))
            {
                _analyticsLoad = null;
                if (_tab is >= 1 and <= 4 && IsShown && ReferenceEquals(score, _current) && _isCurrent?.Invoke() == true)
                    PublishAnalytics();
                else if (_analyticsLoader != null) _analyticsLoader.gameObject.SetActive(false);
            }
            request.Dispose();
        }
    }

    private void PublishAnalytics()
    {
        if (_tab is >= 1 and <= 4) RenderAnalytics();
        else if (_tab == 0) UpdateAccuracyMetric();
        ApplyPendingTypography();
    }

    private void ResetAnalytics()
    {
        var request = _analyticsLoad;
        _analyticsLoad = null;
        request?.Cancel();
        _analyticsResult = null;
        if (_analyticsLoader != null) _analyticsLoader.gameObject.SetActive(false);
        SetGridHover(-1);
        _gridValues = null;
        _accuracyHover = _ppHover = false;
        if (_plot != null) _plot.Assign(null);
    }

    private void CreateAnalytics(RectTransform root)
    {
        for (var i = 0; i < _analyticsPanels.Length; i++)
            _analyticsPanels[i] = Content(root, Tabs[i + 1] + " content");
        var tech = new[] { "Platform", "Game Version", "Mod Version", "Jump Distance", "Average Height", "Avg Head X", "Avg Head Y", "Avg Head Z" };
        for (var i = 0; i < tech.Length; i++)
            _technical[i] = AnalyticsPair(_analyticsPanels[0], tech[i], i < 5 ? 4 : 41, 21 + (i < 5 ? i : i - 5) * 4.8f, 18, 4.4f);
        var fields = new[] { "Average / 115", "Before / 70", "Center / 15", "After / 30", "Time Dependence",
            "Misses", "Bad Cuts", "Bombs", "Pre-swing", "Post-swing" };
        for (var hand = 0; hand < 2; hand++)
        {
            var x = hand == 0 ? 4 : 41;
            var accent = hand == 0 ? BoardStyle.Mistakes : new Color32(91, 179, 248, 255);
            var area = graphics.Panel(_analyticsPanels[1], null, Color.Lerp(BoardStyle.Surface, accent, .08f));
            BoardTable.Place(area.rectTransform, x - 1, 19.3f, 34, 26.2f);
            var title = Label(_analyticsPanels[1], "Hand", hand == 0 ? "Left" : "Right", x, 19.4f, 33, 3, 2.8f);
            title.color = accent;
            for (var i = 0; i < fields.Length; i++)
                _hands[hand, i] = AnalyticsPair(_analyticsPanels[1], fields[i], x, 22.6f + i * 2.23f, 20, 2.23f);
        }
        _streak = Label(_analyticsPanels[1], "115 streak", "", 4, 46.15f, 70, 2.7f, 2.5f);
        for (var i = 0; i < _grid.Length; i++)
        {
            var index = i;
            var cell = graphics.Panel(_analyticsPanels[2], null, BoardStyle.Alternate, input: true);
            BoardTable.Place(cell.rectTransform, 5 + i % 4 * 17.1f, 21 + i / 4 * 8.8f, 16.7f, 8.4f);
            var label = Label(cell.rectTransform, "Grid cell", "", 0, 0, 16.7f, 8.4f, 3.4f);
            label.alignment = TextAlignmentOptions.Center;
            var percentage = Label(cell.rectTransform, "Grid accuracy", "", 0, 4.4f, 16.7f, 3.6f, 2.6f);
            percentage.alignment = TextAlignmentOptions.Center;
            percentage.gameObject.SetActive(false);
            _grid[i] = (cell, label, percentage);
            var hover = cell.gameObject.AddComponent<ScoreMetricHover>();
            hover.Changed = over =>
            {
                if (over && IsShown && _tab == 3 && _gridValues?[index] != null) SetGridHover(index);
                else if (!over && _hoveredGrid == index) SetGridHover(-1);
            };
        }
        var graph = _analyticsPanels[3];
        _graphReadout = Label(graph, "Graph readout", "Overall Accuracy", 4, 19.2f, 70, 3.8f, 2.6f);
        _graphMax = Label(graph, "Graph max", "", 4, 23, 10, 3, 2.4f);
        _graphMin = Label(graph, "Graph min", "", 4, 43, 10, 3, 2.4f);
        var surface = graphics.Panel(graph, null, BoardStyle.Alternate, input: true);
        BoardTable.Place(surface.rectTransform, 15, 23, 59, 23);
        var mesh = new GameObject("Score Analytics plot", typeof(RectTransform), typeof(CanvasRenderer), typeof(ScoreAnalyticsPlot))
            { layer = graph.gameObject.layer };
        _plot = mesh.GetComponent<ScoreAnalyticsPlot>();
        _plot.rectTransform.SetParent(surface.rectTransform, false);
        BoardTable.Place(_plot.rectTransform, 0, 0, 59, 23);
        _plot.color = BoardStyle.Accent;
        _plot.material = surface.material;
        var cursor = graphics.Panel(surface.rectTransform, null, BoardStyle.Secondary);
        BoardTable.Place(cursor.rectTransform, 0, 0, .16f, 23);
        cursor.gameObject.SetActive(false);
        _plot.Cursor = cursor.rectTransform;
        _plot.Readout = (time, accuracy) =>
        {
            SetText(_graphReadout, accuracy.HasValue || time.HasValue
                ? "Song Time " + (time.HasValue ? ScoreAnalytics.FormatCursorTime(time.Value) : ScoreOverview.Missing)
                    + "   Accuracy " + (accuracy.HasValue ? (time.HasValue ? "≈" : "") + Format(100 * accuracy) + "%" : ScoreOverview.Missing)
                : "Overall Accuracy");
            ApplyPendingTypography();
        };
        _analyticsStatus = Label(root, "Analytics status", "", 4, 48.95f, 70, 2f, 2.4f);
        _analyticsStatus.color = BoardStyle.Secondary;
        _analyticsLoader = graphics.Panel(root, icons.Get("refresh"), BoardStyle.Secondary);
        _analyticsLoader.name = "BoardX Analytics loading";
        _analyticsLoader.preserveAspect = true;
        var loader = _analyticsLoader.rectTransform;
        loader.anchorMin = loader.anchorMax = loader.pivot = new Vector2(.5f, .5f);
        loader.anchoredPosition = new Vector2(0, -4);
        loader.sizeDelta = new Vector2(6, 6);
        loader.gameObject.AddComponent<AnalyticsLoaderSpin>();
        loader.gameObject.SetActive(false);
    }

    private void UpdateAnalyticsVisibility()
    {
        var active = _tab is >= 1 and <= 4;
        var waiting = active && _analyticsLoad != null;
        for (var i = 0; i < _analyticsPanels.Length; i++)
            _analyticsPanels[i].gameObject.SetActive(active && !waiting && i == _tab - 1);
        _analyticsStatus.gameObject.SetActive(active);
        _analyticsLoader.gameObject.SetActive(waiting);
    }

    private (TMP_Text, TMP_Text) AnalyticsPair(RectTransform panel, string title, float x, float y, float labelWidth, float height)
    {
        var label = Label(panel, title, title, x, y, labelWidth, height, 2.35f);
        label.color = BoardStyle.Secondary;
        return (label, Label(panel, title + " value", "", x + labelWidth, y, 33 - labelWidth, height, 2.45f));
    }

    private void RenderAnalytics()
    {
        UpdateAnalyticsVisibility();
        var data = _analyticsResult?.Snapshot;
        var bl = _current?.Provider == RatingProvider.BeatLeader;
        SetText(_analyticsStatus, _analyticsResult?.State switch
        {
            AnalyticsState.Available => data?.Partial == true ? "Partially available" : "",
            AnalyticsState.TemporaryError => "Temporary error · reopen to retry",
            AnalyticsState.NotFound or AnalyticsState.Invalid => "Statistics unavailable",
            _ => _analyticsLoad != null ? "Loading…" : "Statistics unavailable"
        });
        if (_analyticsLoad != null) return;
        switch (_tab)
        {
            case 1:
                var details = _current?.Details.Analytics;
                var values = new[] { details?.Platform, details?.GameVersion, details?.ModVersion,
                    Format(data?.JumpDistance), Format(data?.Height, " m"), Format(data?.X, " m"), Format(data?.Y, " m"), Format(data?.Z, " m") };
                for (var i = 0; i < _technical.Length; i++) SetPair(_technical[i], values[i], i >= 3 || bl);
                break;
            case 2:
                RenderHand(0, data?.Left, bl);
                RenderHand(1, data?.Right, bl);
                SetText(_streak, "115 Streak   " + Count(data?.Streak));
                break;
            case 3:
                var cells = data?.Grid;
                if (ReferenceEquals(cells, _gridValues) && cells != null) break;
                SetGridHover(-1);
                _gridValues = cells;
                var min = cells?.Min();
                var max = cells?.Max();
                for (var i = 0; i < _grid.Length; i++)
                {
                    var value = cells?[i];
                    SetText(_grid[i].Text, Format(value));
                    _gridColors[i] = value is { } number && min is { } low && max is { } high
                        ? Color.Lerp(BoardStyle.You, BoardStyle.Accent, high > low ? (float)((number - low) / (high - low)) : .5f)
                        : BoardStyle.Alternate;
                    _grid[i].Cell.color = _gridColors[i];
                    SetText(_grid[i].Percentage, Format(ScoreAnalytics.GridPercentage(value), "%", "F1"));
                }
                break;
            case 4:
                _plot.Assign(data);
                SetText(_graphMin, _plot.HasData ? Format(100 * _plot.Minimum) + "%" : "");
                SetText(_graphMax, _plot.HasData ? Format(100 * _plot.Maximum) + "%" : "");
                break;
        }
    }

    private void SetGridHover(int index)
    {
        if (index == _hoveredGrid) return;
        if (_hoveredGrid >= 0) UpdateCell(_hoveredGrid, false);
        _hoveredGrid = index;
        if (index >= 0) UpdateCell(index, true);
        ApplyPendingTypography();

        void UpdateCell(int cellIndex, bool active)
        {
            var (cell, text, percentage) = _grid[cellIndex];
            text.rectTransform.anchoredPosition = new Vector2(0, active ? 1.5f : 0);
            percentage.gameObject.SetActive(active);
            cell.color = active ? Color.Lerp(_gridColors[cellIndex], BoardStyle.Text, .18f) : _gridColors[cellIndex];
        }
    }

    private void RenderHand(int index, ScoreHand? hand, bool bl)
    {
        var values = new[] { Format(hand?.Average), Format(hand?.Before), Format(hand?.Center), Format(hand?.After),
            Format(hand?.TimeDependence, decimals: "F3"), Count(hand?.Misses), Count(hand?.BadCuts), Count(hand?.Bombs),
            Format(hand?.PreSwing * 100, "%"), Format(hand?.PostSwing * 100, "%") };
        for (var i = 0; i < values.Length; i++) SetPair(_hands[index, i], values[i], i < 8 || bl);
    }

    private void SetPair((TMP_Text Caption, TMP_Text Value) pair, string? value, bool visible)
    {
        pair.Caption.gameObject.SetActive(visible);
        pair.Value.gameObject.SetActive(visible);
        SetText(pair.Value, value ?? ScoreOverview.Missing);
    }

    private static string Format(double? value, string suffix = "", string decimals = "F2") =>
        value.HasValue ? value.Value.ToString(decimals, CultureInfo.InvariantCulture) + suffix : ScoreOverview.Missing;
}

internal sealed class AnalyticsLoaderSpin : MonoBehaviour
{
    private void Update() => transform.Rotate(0, 0, -180 * Time.unscaledDeltaTime);
}

internal sealed class ScoreMetricHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    internal Action<bool>? Changed;
    public void OnPointerEnter(PointerEventData eventData) => Changed?.Invoke(true);
    public void OnPointerExit(PointerEventData eventData) => Changed?.Invoke(false);
}
