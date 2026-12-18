using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace BoardX.ImageDecoder;

public static class Decoder
{
    public static string Version() => SkiaSharpVersion.Native.ToString();

    public static unsafe void Decode(byte[] input, int length, int width, int height, int frameCount, int duration,
        int target, Func<int[], int[]> select, Action<IntPtr, int, int> upload, Action check,
        Action<double, double, double, long, long, int, int> diagnostics = null)
    {
        long decodeTicks = 0, scaleTicks = 0, prepareTicks = 0, bitmapBytes = 0, atlasBytes = 0;
        int outputWidth = 0, outputHeight = 0;
        var pin = GCHandle.Alloc(input, GCHandleType.Pinned);
        try
        {
            check();
            using var data = SKData.Create(pin.AddrOfPinnedObject(), length);
            using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Codec");
            if (codec.Info.Width != width || codec.Info.Height != height || Math.Max(1, codec.FrameCount) != frameCount)
                throw new InvalidDataException("Metadata");
            var frames = codec.FrameInfo;
            var delays = frameCount == 1 ? new[] { 0 } : frames.Select(frame => Math.Max(10, frame.Duration)).ToArray();
            if (delays.Length != frameCount || (frameCount > 1 && delays.Sum() != duration))
                throw new InvalidDataException("Frame timing");
            var selected = select(delays);
            check();
            var animated = selected.Length > 1;
            var cell = target + (animated ? 4 : 0);
            var side = cell * (animated ? 5 : 1);
            var capacity = checked(side * side * 4);
            atlasBytes = capacity;
            var pixels = Marshal.AllocHGlobal(capacity);
            try
            {
                using var color = SKColorSpace.CreateSrgb();
                var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, color);
                using var stable = new SKBitmap(info);
                using var scratch = animated ? new SKBitmap(info) : null;
                using var surface = SKSurface.Create(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul, color),
                    pixels, side * 4) ?? throw new InvalidDataException("Raster allocation");
                using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
                if (stable.GetPixels() == IntPtr.Zero || (scratch != null && scratch.GetPixels() == IntPtr.Zero))
                    throw new InvalidDataException("Bitmap allocation");
                var scale = target / (double)Math.Max(width, height);
                var w = Math.Max(1, (int)Math.Round(width * scale));
                var h = Math.Max(1, (int)Math.Round(height * scale));
                bitmapBytes = (long)stable.RowBytes * height + (long)(scratch?.RowBytes ?? 0) * height;
                outputWidth = w; outputHeight = h;
                var saved = 0;
                var last = -1;
                for (var index = 0; index <= selected[selected.Length - 1]; index++)
                {
                    var required = animated ? frames[index].RequiredFrame : -1;
                    var restore = animated && frames[index].DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious;
                    var image = restore ? scratch! : stable;
                    var prior = required >= 0 && last >= required && last < index ? last : -1;
                    if (restore && prior >= 0)
                        for (var y = 0; y < height; y++)
                            Buffer.MemoryCopy((void*)IntPtr.Add(stable.GetPixels(), y * stable.RowBytes),
                                (void*)IntPtr.Add(image.GetPixels(), y * image.RowBytes), image.RowBytes, width * 4);
                    check();
                    var decoding = diagnostics != null ? Stopwatch.GetTimestamp() : 0;
                    var decoded = codec.GetPixels(info, image.GetPixels(), image.RowBytes, new SKCodecOptions(index, prior));
                    if (diagnostics != null) decodeTicks += Stopwatch.GetTimestamp() - decoding;
                    if (decoded != SKCodecResult.Success) throw new InvalidDataException("Decode");
                    check();
                    image.NotifyPixelsChanged();
                    if (!restore) last = index;
                    if (index != selected[saved]) continue;
                    var tile = animated ? saved % 25 : 0;
                    if (tile == 0) surface.Canvas.Clear(SKColors.Transparent);
                    var inset = animated ? 2 : 0;
                    var x = tile % 5 * cell + inset + (target - w) / 2;
                    var row = tile / 5 * cell + inset + (target - h) / 2;
                    var scaling = diagnostics != null ? Stopwatch.GetTimestamp() : 0;
                    surface.Canvas.Save();
                    surface.Canvas.Translate(x, row + h);
                    surface.Canvas.Scale(1, -1);
                    using (var source = SKImage.FromPixels(info, image.GetPixels(), image.RowBytes))
                        surface.Canvas.DrawImage(source, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
                    surface.Canvas.Restore();
                    if (diagnostics != null) scaleTicks += Stopwatch.GetTimestamp() - scaling;
                    if (++saved % 25 != 0 && saved != selected.Length) continue;
                    var preparation = diagnostics != null ? Stopwatch.GetTimestamp() : 0;
                    surface.Canvas.Flush();
                    StraightAlpha((byte*)pixels, side * side);
                    if (animated) Extrude((uint*)pixels, side, target, tile + 1);
                    if (diagnostics != null) prepareTicks += Stopwatch.GetTimestamp() - preparation;
                    check();
                    upload(pixels, side, capacity);
                }
            }
            finally { Marshal.FreeHGlobal(pixels); }
        }
        finally
        {
            pin.Free();
            if (diagnostics != null)
            {
                var factor = 1000d / Stopwatch.Frequency;
                try { diagnostics(decodeTicks * factor, scaleTicks * factor, prepareTicks * factor, bitmapBytes, atlasBytes, outputWidth, outputHeight); }
                catch { /* Telemetry cannot cause image failure. */ }
            }
        }
    }

    private static unsafe void StraightAlpha(byte* pixel, int count)
    {
        for (var i = 0; i < count; i++, pixel += 4)
        {
            var alpha = pixel[3];
            if (alpha == 255) continue;
            for (var component = 0; component < 3; component++)
                pixel[component] = alpha == 0 ? (byte)0 : (byte)Math.Min(255, (pixel[component] * 255 + alpha / 2) / alpha);
        }
    }

    private static unsafe void Extrude(uint* pixels, int side, int size, int tiles)
    {
        for (var tile = 0; tile < tiles; tile++)
        {
            var x = tile % 5 * (size + 4) + 2;
            var y = tile / 5 * (size + 4) + 2;
            for (var dy = -2; dy < size + 2; dy++)
                for (var dx = -2; dx < size + 2; dx++)
                {
                    if ((uint)dx < size && (uint)dy < size) continue;
                    pixels[(y + dy) * side + x + dx] =
                        pixels[(y + Math.Max(0, Math.Min(size - 1, dy))) * side + x + Math.Max(0, Math.Min(size - 1, dx))];
                }
        }
    }
}
