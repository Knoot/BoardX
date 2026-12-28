// Native menu events used by the production replay selection code, without loading Unity.
namespace UnityEngine { internal sealed class GameObject { } }

internal static class SelectLevelCategoryViewController
{
    internal enum LevelCategory { MusicPacks, CustomSongs, Favorites, All }
}
internal sealed record BeatmapLevel(string levelID);
internal sealed record BeatmapLevelPack(string packID);
internal struct LevelSelectionOptions { }

internal sealed class LevelFilteringNavigationController
{
    private string? _levelPackIdToBeSelectedAfterPresent = null;
    internal string? Pending => _levelPackIdToBeSelectedAfterPresent;
    internal bool isActiveAndEnabled = true;
    internal SelectLevelCategoryViewController.LevelCategory selectedLevelCategory = SelectLevelCategoryViewController.LevelCategory.CustomSongs;
    internal BeatmapLevelPack selectedBeatmapLevelPack = new("original-pack");
    internal event Action<LevelFilteringNavigationController, BeatmapLevelPack, UnityEngine.GameObject, LevelSelectionOptions>? didSelectBeatmapLevelPackEvent;
    internal bool Listening => didSelectBeatmapLevelPackEvent != null;
    internal void Publish()
    {
        selectedBeatmapLevelPack = new(Pending ?? "first-pack");
        didSelectBeatmapLevelPackEvent?.Invoke(this, selectedBeatmapLevelPack, new(), default);
        _levelPackIdToBeSelectedAfterPresent = null;
    }
}

internal sealed class LevelCollectionViewController
{
    internal event Action<LevelCollectionViewController, BeatmapLevel>? didSelectLevelEvent;
    internal bool Listening => didSelectLevelEvent != null;
    internal void Selected(BeatmapLevel level) => didSelectLevelEvent?.Invoke(this, level);
}

internal sealed class LevelCollectionNavigationController
{
    internal bool isActiveAndEnabled = true;
    internal BeatmapKey beatmapKey = new(42);
    internal BeatmapLevel? beatmapLevel = new("original");
    internal Action<BeatmapLevel>? OnSelect;
    internal int Selections;
    public void SelectLevel(BeatmapLevel level)
    {
        Selections++;
        beatmapLevel = level;
        OnSelect?.Invoke(level);
    }
}
