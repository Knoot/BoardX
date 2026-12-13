using System;
using System.Collections.Generic;

namespace BoardX.Core;

internal sealed record ImageOptions(bool Animated, int Size, int Fps, int AnimationMiB, int CacheMiB)
{
    internal const int MiB = 1024 * 1024;
    internal const int Chunk = 64 * 1024;
    internal long CacheBytes => CacheMiB * (long)MiB;
    internal long WorkingBytes => Math.Max(16, 2 * AnimationMiB) * (long)MiB;
    internal int StaticBytes => Size * Size * 4;
    internal int PageBytes => 100 * (Size + 4) * (Size + 4);
    internal int PoolBytes => (int)Math.Max(0, Math.Min(MiB,
        (WorkingBytes - 12L * MiB - 8 * Chunk - 2 * PageBytes) / Chunk * Chunk));

    internal static ImageOptions Normalize(bool animated, int size, int fps, int animation, int cache)
    {
        if (cache is not (16 or 32 or 64 or 128 or 256)) cache = 32;
        if (animation is not (2 or 4 or 8 or 16 or 32)) animation = 8;
        return new(animated, size is 64 or 96 or 128 ? size : 96, fps is 10 or 15 or 20 or 30 ? fps : 15,
            Math.Min(cache, animation), cache);
    }
}

internal enum ImageRoute { Static, Animated, First }
internal sealed record ImagePlan(ImageRoute Route, int[] Frames, int[] Ends, int Bytes)
{
    internal static ImagePlan Create(ImageOptions options, int[] durations, bool animate)
    {
        if (durations.Length <= 1 || !animate || !options.Animated)
            return new(durations.Length <= 1 ? ImageRoute.Static : ImageRoute.First, new[] { 0 }, Array.Empty<int>(), options.StaticBytes);
        var total = 0;
        foreach (var duration in durations) total += duration;
        var count = (total * options.Fps + 999) / 1000;
        var maxFrames = options.AnimationMiB * ImageOptions.MiB / options.PageBytes * 25;
        var frames = new List<int>();
        var starts = new List<int>();
        Sample(count, false);
        if (frames.Count > maxFrames) Sample(maxFrames, true);
        if (frames.Count <= 1) return Create(options, durations, false);
        starts.RemoveAt(0);
        starts.Add(total);
        return new(ImageRoute.Animated, frames.ToArray(), starts.ToArray(), ((frames.Count + 24) / 25) * options.PageBytes);

        void Sample(int samples, bool limited)
        {
            frames.Clear();
            starts.Clear();
            var index = 0;
            var end = durations[0];
            for (var i = 0; i < samples; i++)
            {
                var time = limited ? i * total / samples : i * 1000 / options.Fps;
                while (time >= end && index < durations.Length - 1) end += durations[++index];
                if (frames.Count > 0 && frames[frames.Count - 1] == index) continue;
                frames.Add(index);
                starts.Add(time);
            }
        }
    }
}
