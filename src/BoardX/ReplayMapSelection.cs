using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Category = SelectLevelCategoryViewController.LevelCategory;

namespace BoardX;

// SongCore publishes the library before the game's async list rebuild has necessarily finished.
internal sealed class ReplayMapSelection : IDisposable
{
    private readonly LevelFilteringNavigationController _filters;
    private readonly LevelCollectionNavigationController _collection;
    private readonly LevelCollectionViewController _list;
    private readonly Func<bool> _boardVisible;
    private readonly BeatmapLevel _level;
    private readonly BeatmapKey _key;
    private readonly Category _category;
    private readonly string? _packId;
    private readonly FieldInfo? _pendingPack;
    private bool _listReady, _selected, _changed;

    internal ReplayMapSelection(LevelFilteringNavigationController filters, LevelCollectionNavigationController collection,
        LevelCollectionViewController list, Func<bool> boardVisible)
    {
        _filters = filters;
        _collection = collection;
        _list = list;
        _boardVisible = boardVisible;
        _level = collection.beatmapLevel ?? throw new InvalidOperationException("No selected level");
        _key = collection.beatmapKey;
        _category = filters.selectedLevelCategory;
        if (_category is Category.CustomSongs or Category.MusicPacks)
        {
            _packId = filters.selectedBeatmapLevelPack?.packID;
            // The game consumes this one-shot ID when it rebuilds the pack list, otherwise it selects pack 0.
            var pending = typeof(LevelFilteringNavigationController).GetField("_levelPackIdToBeSelectedAfterPresent",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (_packId != null && pending?.FieldType == typeof(string) && pending.GetValue(filters) == null)
            {
                pending.SetValue(filters, _packId);
                _pendingPack = pending;
            }
        }
        filters.didSelectBeatmapLevelPackEvent += ListRebuilt;
        list.didSelectLevelEvent += LevelSelected;
    }

    private void ListRebuilt(LevelFilteringNavigationController owner, BeatmapLevelPack pack, GameObject empty, LevelSelectionOptions options)
    {
        _listReady = true;
        _selected = false;
        if (_packId != null && pack?.packID != _packId) _changed = true;
    }

    private void LevelSelected(LevelCollectionViewController owner, BeatmapLevel level)
    {
        if (level == null) return;
        if (level.levelID != _level.levelID) _changed = true;
        else _selected = true;
    }

    private bool Current => !_changed && _filters != null && _collection != null && _list != null
        && _filters.isActiveAndEnabled && _collection.isActiveAndEnabled && _filters.selectedLevelCategory == _category;

    internal async Task<bool> RestoreAsync(CancellationToken token)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        wait.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            while (Current && !_listReady) await Task.Delay(20, wait.Token);
            wait.Token.ThrowIfCancellationRequested();
            if (!Current) return false;
            // The detail can still hold the previous key after the list clears its selection.
            // Require a new row notification before accepting the visible leaderboard.
            if (!_selected) _collection.SelectLevel(_level);
            while (Current && (!_selected || !_boardVisible())) await Task.Delay(20, wait.Token);
            wait.Token.ThrowIfCancellationRequested();
            return Current && _collection.beatmapKey.Equals(_key);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
    }

    public void Dispose()
    {
        if (_list != null) _list.didSelectLevelEvent -= LevelSelected;
        if (_filters == null) return;
        _filters.didSelectBeatmapLevelPackEvent -= ListRebuilt;
        if (_pendingPack != null && ReferenceEquals(_pendingPack.GetValue(_filters), _packId))
            _pendingPack.SetValue(_filters, null);
    }
}
