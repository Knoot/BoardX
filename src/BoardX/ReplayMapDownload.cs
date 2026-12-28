using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BoardX.Core;
using static BoardX.BeatLeaderContract;

namespace BoardX;

// These plugins are optional. Resolve their contracts only for an explicit download.
internal static class ReplayMapDownload
{
    internal static async Task<string?> Install(MapContext map, Type plugin, Type downloader, Type loader,
        Func<bool> hasLevel, Action<string> status, CancellationToken token, Func<ReplayMapSelection> captureSelection)
    {
        if (map.BuiltIn) return "Built-in map unavailable";
        token.ThrowIfCancellationRequested();
        var client = Field(plugin, "BeatSaver", true).GetValue(null);
        var library = Field(loader, "Instance", true, loader).GetValue(null);
        if (client == null || library == null) return "Map downloader unavailable";
        var loading = Property(loader, "AreSongsLoading", true, typeof(bool));
        var loaded = Property(loader, "AreSongsLoaded", true, typeof(bool));
        var refresh = Method(loader, "RefreshSongs", false, typeof(void), typeof(bool));
        var started = loader.GetEvent("LoadingStartedEvent") ?? throw new MissingMemberException("LoadingStartedEvent");
        var refreshed = loader.GetEvent("OnLevelPacksRefreshed");
        if (refreshed?.EventHandlerType != typeof(Action)) throw new MissingMemberException("OnLevelPacksRefreshed");
        var lookup = client.GetType().GetMethod("BeatmapByHash", new[] { typeof(string), typeof(CancellationToken), typeof(bool) })
            ?? throw new MissingMethodException("BeatmapByHash");
        var result = lookup.ReturnType.GetProperty("Result") ?? throw new MissingMemberException("BeatmapByHash result");
        var download = Method(downloader, "DownloadSong", false, typeof(Task), result.PropertyType,
            typeof(CancellationToken), typeof(IProgress<double>), typeof(bool));
        var completed = downloader.GetEvent("SongDownloaded") ?? throw new MissingMemberException("SongDownloaded");

        // SongCore 3.15 ignores refresh requests while another load is in progress.
        async Task WaitForLibrary()
        {
            while (loading.GetValue(null) is true || loaded.GetValue(null) is not true)
                await Task.Delay(100, token);
            token.ThrowIfCancellationRequested();
        }

        status("Checking library…");
        await WaitForLibrary();
        if (hasLevel()) return null;

        status("Finding map on BeatSaver…");
        var request = (Task)lookup.Invoke(client, new object[] { map.Hash, token, false })!;
        await request;
        token.ThrowIfCancellationRequested();
        var song = ExactVersion(result.GetValue(request), map.Hash);
        if (song == null) return "Map version unavailable on BeatSaver";
        var instance = Property(downloader, "Instance", true, downloader).GetValue(null);
        if (instance == null) return "Map downloader unavailable";
        if (hasLevel()) return null;

        // DownloadSong can swallow transfer errors. Only its event confirms extraction.
        var extracted = false;
        void OnDownloaded(object item)
        {
            if (ReferenceEquals(item, song)) extracted = true;
        }
        Action<object> listener = OnDownloaded;
        var handler = Delegate.CreateDelegate(completed.EventHandlerType!, listener.Target, listener.Method);
        var active = true;
        var percent = 0;
        status("Downloading map 0%");
        var progress = new Progress<double>(value =>
        {
            if (!active || token.IsCancellationRequested || !(value > 0 && value <= 1)) return;
            var next = (int)(value * 100);
            if (next <= percent) return;
            percent = next;
            status(next == 100 ? "Installing map…" : "Downloading map " + next + "%");
        });
        completed.AddEventHandler(instance, handler);
        try
        {
            await (Task)download.Invoke(instance, new object[] { song, token, progress, false })!;
        }
        finally
        {
            active = false;
            completed.RemoveEventHandler(instance, handler);
        }
        token.ThrowIfCancellationRequested();
        if (!extracted) return "Map download failed · try again";

        status("Updating library…");
        await WaitForLibrary();
        if (hasLevel()) return null;

        // On 1.40.8 AreSongsLoaded can precede the main-thread update of BeatmapLevelsModel.
        var packs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = token.Register(() => packs.TrySetCanceled());
        Action onRefresh = () => packs.TrySetResult(true);
        var accepted = false;
        Action<object> capture = sender => accepted |= ReferenceEquals(sender, library);
        var onStart = Delegate.CreateDelegate(started.EventHandlerType!, capture.Target, capture.Method);
        using var selection = captureSelection();
        refreshed.AddEventHandler(null, onRefresh);
        try
        {
            started.AddEventHandler(null, onStart);
            try { refresh.Invoke(library, new object[] { false }); }
            finally { started.RemoveEventHandler(null, onStart); }
            if (!accepted) return "Library busy · try again";
            await packs.Task;
            await WaitForLibrary();
        }
        finally { refreshed.RemoveEventHandler(null, onRefresh); }

        status("Restoring selection…");
        var restored = await selection.RestoreAsync(token);
        token.ThrowIfCancellationRequested();
        if (!restored) return "Could not restore selected map";
        return hasLevel() ? null : "Map not found after refresh";
    }

    private static object? ExactVersion(object? song, string hash)
    {
        if (song == null) return null;
        var type = song.GetType();
        var versions = type.GetProperty("Versions")?.GetValue(song) as IEnumerable;
        var latest = type.GetProperty("LatestVersion");
        if (versions == null || latest == null || !latest.CanWrite) throw new MissingMemberException("Beatmap versions");
        var versionHash = Property(latest.PropertyType, "Hash", false, typeof(string));
        foreach (var version in versions)
        {
            if (version == null || !hash.Equals(versionHash.GetValue(version) as string, StringComparison.OrdinalIgnoreCase)) continue;
            // DownloadSong always reads LatestVersion. Never change BeatSaverSharp's shared cached entry.
            var copy = Method(typeof(object), "MemberwiseClone", false, typeof(object)).Invoke(song, null)!;
            latest.SetValue(copy, version);
            if (ReferenceEquals(latest.GetValue(copy), version)) return copy;
        }
        return null;
    }
}
