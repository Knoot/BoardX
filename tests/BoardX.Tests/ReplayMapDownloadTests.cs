using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

[NonParallelizable]
public sealed class ReplayMapDownloadTests
{
    private static readonly MapContext Map = new(new string('b', 40), "ExpertPlus", "Standard");
    private static readonly Revision Newest = new(new string('a', 40));
    private static readonly Revision Original = new(Map.Hash.ToUpperInvariant());
    private sealed record Revision(string Hash);

    private sealed class Song(params Revision[] versions)
    {
        public Revision[] Versions { get; } = versions;
        public Revision LatestVersion { get; private set; } = versions[0];
    }

    private sealed class Plugin
    {
        public static Plugin BeatSaver = null!;
        internal Task<Song?> Response = Task.FromResult<Song?>(new Song(Newest, Original));
        internal int Requests;
        public Task<Song?> BeatmapByHash(string hash, CancellationToken token, bool skipCacheCheck)
        {
            Assert.That(hash, Is.EqualTo(Map.Hash));
            Requests++;
            return Response;
        }
    }

    private sealed class Downloader
    {
        public static Downloader Instance { get; set; } = null!;
        public event Action<Song>? SongDownloaded;
        internal bool Listening => SongDownloaded != null;
        internal Song? Received;
        internal bool Success = true;
        internal Task Transfer = Task.CompletedTask;
        public async Task DownloadSong(Song song, CancellationToken token, IProgress<double> progress, bool direct)
        {
            Received = song;
            await Transfer;
            SongDownloaded?.Invoke(new Song(Original)); // Completion from another client.
            if (Success) SongDownloaded?.Invoke(song);
        }
    }

    private sealed class Loader
    {
        public static Loader Instance = null!;
        public static bool AreSongsLoading { get; set; }
        public static bool AreSongsLoaded => !AreSongsLoading;
        public static event Action<Loader>? LoadingStartedEvent;
        public static event Action? OnLevelPacksRefreshed;
        internal static bool Listening => OnLevelPacksRefreshed != null;
        internal static bool WatchingStart => LoadingStartedEvent != null;
        internal readonly LevelFilteringNavigationController Filters = new();
        internal readonly LevelCollectionNavigationController Collection = new();
        internal readonly LevelCollectionViewController List = new();
        internal bool Visible = true, DelayMenu;
        internal ReplayMapSelection Capture() => new(Filters, Collection, List, () => Visible);
        internal int MenuUpdates;
        internal bool Busy, ThrowOnStart;
        internal bool Installed, Fail, Delayed;
        internal void Publish()
        {
            Installed = !Fail;
            MenuUpdates++;
            Visible = false;
            Collection.beatmapLevel = null;
            if (!DelayMenu) Filters.Publish();
            OnLevelPacksRefreshed?.Invoke();
        }
        internal int Refreshes;
        public void RefreshSongs(bool full)
        {
            Assert.That(full, Is.False);
            if (Busy) return;
            Refreshes++;
            LoadingStartedEvent?.Invoke(this);
            if (ThrowOnStart) throw new InvalidOperationException();
            if (!Delayed) Publish();
        }
    }

    [SetUp]
    public void Reset()
    {
        Plugin.BeatSaver = new();
        Downloader.Instance = new();
        Loader.Instance = new();
        Loader.AreSongsLoading = false;
        var loader = Loader.Instance;
        loader.Collection.OnSelect = level =>
        {
            loader.List.Selected(level);
            loader.Visible = true;
        };
    }

    private static Task<string?> Install(CancellationToken token = default, MapContext? map = null) =>
        ReplayMapDownload.Install(map ?? Map, typeof(Plugin), typeof(Downloader), typeof(Loader),
            () => Loader.Instance.Installed, _ => { }, token, Loader.Instance.Capture);

    [Test]
    public async Task SelectsExactRevisionWithoutChangingCachedSongAndSkipsRepeat()
    {
        var cached = await Plugin.BeatSaver.Response;
        Assert.That(await Install(), Is.Null);
        Assert.That(Downloader.Instance.Received!.LatestVersion, Is.SameAs(Original));
        Assert.That(cached!.LatestVersion, Is.SameAs(Newest));
        Assert.That(Downloader.Instance.Listening, Is.False);
        Assert.That(await Install(), Is.Null);
        Assert.That(Plugin.BeatSaver.Requests, Is.EqualTo(1));
        Assert.That(Loader.Instance.Refreshes, Is.EqualTo(1));
    }

    [Test]
    public async Task NormalRefreshRestoresOriginalLevelAndPackBeforeContinuing()
    {
        var loader = Loader.Instance;
        Assert.That(await Install(), Is.Null);
        Assert.That(loader.Installed, Is.True);
        Assert.That(loader.MenuUpdates, Is.EqualTo(1));
        Assert.That(loader.Collection.beatmapLevel?.levelID, Is.EqualTo("original"));
        Assert.That(loader.Filters.selectedBeatmapLevelPack.packID, Is.EqualTo("original-pack"));
        Assert.That(loader.Filters.Listening || loader.List.Listening, Is.False);
        loader.RefreshSongs(false);
        Assert.That(loader.MenuUpdates, Is.EqualTo(2));
        Assert.That(loader.Collection.Selections, Is.EqualTo(1));
    }

    [Test]
    public async Task WaitsForListAndBoardAfterLibraryPublishes()
    {
        var loader = Loader.Instance;
        loader.DelayMenu = true;
        var selected = new TaskCompletionSource<BeatmapLevel>(TaskCreationOptions.RunContinuationsAsynchronously);
        loader.Collection.OnSelect = level =>
        {
            loader.List.Selected(level);
            selected.TrySetResult(level);
        };
        var pending = Install();
        Assert.That(loader.Installed, Is.True);
        Assert.That(loader.Collection.Selections, Is.Zero);
        loader.Filters.Publish();
        var level = await selected.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(level.levelID, Is.EqualTo("original"));
        Assert.That(pending.IsCompleted, Is.False);
        loader.Visible = true;
        Assert.That(await pending, Is.Null);
    }

    [Test]
    public async Task ManualSelectionWinsDuringRefresh()
    {
        var loader = Loader.Instance;
        loader.Delayed = true;
        var pending = Install();
        loader.List.Selected(new BeatmapLevel("other"));
        loader.Publish();
        Assert.That(await pending, Does.Contain("restore"));
        Assert.That(loader.Collection.Selections, Is.Zero);
    }

    [Test]
    public async Task StaleVisibleDetailDoesNotConfirmSelection()
    {
        var loader = Loader.Instance;
        loader.Collection.OnSelect = _ => loader.Visible = true;
        var pending = Install();
        Assert.That(pending.IsCompleted, Is.False);
        loader.List.Selected(new BeatmapLevel("original"));
        Assert.That(await pending, Is.Null);
    }

    [Test]
    public async Task ChangedCategoryCancelsRestore()
    {
        var loader = Loader.Instance;
        loader.Delayed = true;
        var pending = Install();
        loader.Filters.selectedLevelCategory = SelectLevelCategoryViewController.LevelCategory.Favorites;
        loader.Publish();
        Assert.That(await pending, Does.Contain("restore"));
        Assert.That(loader.Collection.Selections, Is.Zero);
    }

    [Test]
    public async Task MismatchedDifficultyPreventsLaunch()
    {
        var loader = Loader.Instance;
        loader.Collection.OnSelect = level =>
        {
            loader.List.Selected(level);
            loader.Collection.beatmapKey = new(45);
            loader.Visible = true;
        };
        Assert.That(await Install(), Does.Contain("restore"));
    }

    [Test]
    public void CloseBeforeListIsReadyCannotSelectLater()
    {
        var loader = Loader.Instance;
        using var cancel = new CancellationTokenSource();
        loader.DelayMenu = true;
        var pending = Install(cancel.Token);
        cancel.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await pending);
        loader.Filters.Publish();
        Assert.That(loader.Collection.Selections, Is.Zero);
        Assert.That(loader.Filters.Listening || loader.List.Listening, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RejectedOrFailedRefreshReleasesMenu(bool busy)
    {
        var loader = Loader.Instance;
        loader.Busy = busy;
        loader.ThrowOnStart = !busy;
        if (busy) Assert.That(await Install(), Does.Contain("busy"));
        else Assert.ThrowsAsync<System.Reflection.TargetInvocationException>(async () => await Install());
        Assert.That(Loader.WatchingStart, Is.False);
        Assert.That(Loader.Listening, Is.False);
        Assert.That(loader.Filters.Pending, Is.Null);
        Assert.That(loader.Filters.Listening || loader.List.Listening, Is.False);
    }

    [Test]
    public async Task MissingRevisionDoesNotDownloadLatest()
    {
        Plugin.BeatSaver.Response = Task.FromResult<Song?>(new Song(Newest));
        Assert.That(await Install(), Does.Contain("unavailable"));
        Assert.That(Downloader.Instance.Received, Is.Null);
        Assert.That(Loader.Instance.Refreshes, Is.Zero);
    }

    [Test]
    public async Task BuiltInNeverUsesBeatSaver()
    {
        var ost = MapContext.ProfileLevel("FullCharge", "Hard", "Standard", RankingModes.Default, 7);
        Assert.That(await Install(map: ost), Is.Not.Null);
        Assert.That(Plugin.BeatSaver.Requests, Is.Zero);
    }

    [Test]
    public async Task UnconfirmedExtractionAllowsRetryAndIgnoresOtherDownloads()
    {
        Downloader.Instance.Success = false;
        Assert.That(await Install(), Does.Contain("failed"));
        Assert.That(Loader.Instance.Refreshes, Is.Zero);
        Assert.That(Downloader.Instance.Listening, Is.False);
        Downloader.Instance.Success = true;
        Assert.That(await Install(), Is.Null);
    }

    [Test]
    public async Task WaitsForGameLibraryEvenWhenSongCoreIsIdle()
    {
        Loader.Instance.Delayed = true;
        var pending = Install();
        Assert.That(pending.IsCompleted, Is.False);
        Assert.That(Loader.Listening, Is.True);
        Loader.Instance.Publish();
        Assert.That(await pending, Is.Null);
        Assert.That(Loader.Listening, Is.False);
    }

    [Test]
    public void CloseDuringRefreshReleasesSongCoreHandler()
    {
        using var cancel = new CancellationTokenSource();
        Loader.Instance.Delayed = true;
        var pending = Install(cancel.Token);
        cancel.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await pending);
        Assert.That(Loader.Listening, Is.False);
        Assert.That(Loader.WatchingStart, Is.False);
        Assert.That(Loader.Instance.Filters.Pending, Is.Null);
        Assert.That(Loader.Instance.Filters.Listening || Loader.Instance.List.Listening, Is.False);
    }

    [Test]
    public async Task MissingLevelAfterRefreshIsNotSuccess()
    {
        Loader.Instance.Fail = true;
        Assert.That(await Install(), Does.Contain("not found"));
        Assert.That(Loader.Instance.Refreshes, Is.EqualTo(1));
    }

    [Test]
    public async Task LateLookupCannotInstallAfterNavigation()
    {
        using var cancel = new CancellationTokenSource();
        var reply = new TaskCompletionSource<Song?>();
        Plugin.BeatSaver.Response = reply.Task;
        var old = Install(cancel.Token);
        cancel.Cancel();
        Plugin.BeatSaver.Response = Task.FromResult<Song?>(null);
        Assert.That(await Install(), Is.Not.Null);
        reply.SetResult(new Song(Original));
        Assert.CatchAsync<OperationCanceledException>(async () => await old);
        Assert.That(Downloader.Instance.Received, Is.Null);
    }

    [Test]
    public void LateCompletionAfterCloseUnsubscribesAndStops()
    {
        using var cancel = new CancellationTokenSource();
        var transfer = new TaskCompletionSource();
        Downloader.Instance.Transfer = transfer.Task;
        var pending = Install(cancel.Token);
        Assert.That(Downloader.Instance.Listening, Is.True);
        cancel.Cancel();
        transfer.SetResult();
        Assert.CatchAsync<OperationCanceledException>(async () => await pending);
        Assert.That(Downloader.Instance.Listening, Is.False);
        Assert.That(Loader.Instance.Refreshes, Is.Zero);
    }
}
