using System;

namespace BoardX.Core;

internal static class ImageInput
{
    internal const int MaxInput = 4 * ImageOptions.MiB;
    private const int MaxSide = 1024;
    private const int MaxFrames = 512;
    private const int MaxDuration = 30000;

    internal sealed record Header(string Format, int Width, int Height, int Frames = 1, int Duration = 0);
    internal sealed class Rejected(string reason) : Exception(reason);

    internal static Header Inspect(byte[] data, int length, Func<bool> cancelled)
    {
        Require(length > 0 && length <= MaxInput && length <= data.Length, "INPUT_LIMIT");
        var bytes = data.AsSpan(0, length);
        if (Match(bytes, 0, "GIF87a") || Match(bytes, 0, "GIF89a"))
            return Gif(bytes, cancelled);
        if (bytes.Length >= 8 && bytes[0] == 137 && Match(bytes, 1, "PNG\r\n\u001a\n"))
            return Png(bytes, cancelled);
        if (bytes.Length >= 4 && bytes[0] == 255 && bytes[1] == 216)
            return Jpeg(bytes, cancelled);
        throw new Rejected("UNSUPPORTED_FORMAT");
    }

    private static Header Gif(ReadOnlySpan<byte> bytes, Func<bool> cancelled)
    {
        Require(bytes.Length >= 13);
        var width = Little16(bytes, 6);
        var height = Little16(bytes, 8);
        Dimensions(width, height);
        var position = 13 + PaletteBytes(bytes[10]);
        Require(position <= bytes.Length);
        var delay = 10;
        var frames = 0;
        var duration = 0;
        while (position < bytes.Length)
        {
            CheckCancellation(cancelled);
            var tag = bytes[position++];
            if (tag == 0x3b)
            {
                Require(position == bytes.Length && frames > 0);
                return new Header("GIF", width, height, frames, duration);
            }
            if (tag == 0x21)
            {
                Require(position < bytes.Length);
                var label = bytes[position++];
                if (label == 0xf9)
                {
                    Require(bytes.Length - position >= 6 && bytes[position] == 4 && bytes[position + 5] == 0);
                    delay = Math.Max(10, Little16(bytes, position + 2) * 10);
                    position += 6;
                }
                else
                {
                    SkipBlocks(bytes, ref position, cancelled);
                    if (label == 1) delay = 10; // A plain-text rendering block consumes the GCE.
                }
                continue;
            }
            Require(tag == 0x2c && bytes.Length - position >= 9);
            var frameWidth = Little16(bytes, position + 4);
            var frameHeight = Little16(bytes, position + 6);
            Require(frameWidth > 0 && frameHeight > 0 && Little16(bytes, position) + frameWidth <= width
                && Little16(bytes, position + 2) + frameHeight <= height);
            position += 9 + PaletteBytes(bytes[position + 8]);
            Require(position < bytes.Length && bytes[position] is >= 2 and <= 8);
            position++;
            SkipBlocks(bytes, ref position, cancelled);
            Require(++frames <= MaxFrames, "FRAME_LIMIT");
            duration += delay;
            Require(duration <= MaxDuration, "DURATION_LIMIT");
            delay = 10;
        }
        throw new Rejected("MALFORMED");
    }

    private static Header Png(ReadOnlySpan<byte> bytes, Func<bool> cancelled)
    {
        Require(bytes.Length >= 33 && Big32(bytes, 8) == 13 && Match(bytes, 12, "IHDR"));
        var width = Big32(bytes, 16);
        var height = Big32(bytes, 20);
        Require(width <= MaxSide && height <= MaxSide, "DIMENSION_LIMIT");
        Dimensions((int)width, (int)height);
        var position = 8;
        var imageData = false;
        while (position < bytes.Length)
        {
            CheckCancellation(cancelled);
            Require(bytes.Length - position >= 12);
            var length = Big32(bytes, position);
            Require(length <= (uint)(bytes.Length - position - 12));
            var type = position + 4;
            if (Match(bytes, type, "acTL") || Match(bytes, type, "fcTL") || Match(bytes, type, "fdAT"))
                throw new Rejected("UNSUPPORTED_ANIMATION");
            if (Match(bytes, type, "IDAT")) imageData = true;
            if (position != 8 && Match(bytes, type, "IHDR")) throw new Rejected("MALFORMED");
            position += 12 + (int)length;
            if (!Match(bytes, type, "IEND")) continue;
            Require(imageData && length == 0 && position == bytes.Length);
            return new Header("PNG", (int)width, (int)height);
        }
        throw new Rejected("MALFORMED");
    }

    private static Header Jpeg(ReadOnlySpan<byte> bytes, Func<bool> cancelled)
    {
        var position = 2;
        var width = 0;
        var height = 0;
        while (position < bytes.Length)
        {
            CheckCancellation(cancelled);
            Require(bytes[position++] == 255);
            while (position < bytes.Length && bytes[position] == 255) position++;
            Require(position < bytes.Length);
            var marker = bytes[position++];
            Require(marker is not (0 or 216 or 217));
            if (marker == 1 || marker is >= 208 and <= 215) continue;
            Require(bytes.Length - position >= 2);
            var length = Big16(bytes, position);
            Require(length >= 2 && length <= bytes.Length - position);
            if (marker is >= 192 and <= 207 and not (196 or 200 or 204))
            {
                Require(length >= 8 && width == 0);
                height = Big16(bytes, position + 3);
                width = Big16(bytes, position + 5);
                Dimensions(width, height);
            }
            if (marker == 218)
            {
                Require(width > 0 && bytes[bytes.Length - 2] == 255 && bytes[bytes.Length - 1] == 217);
                return new Header("JPEG", width, height);
            }
            position += length;
        }
        throw new Rejected("MALFORMED");
    }

    private static int PaletteBytes(byte flags) => (flags & 128) == 0 ? 0 : 3 * (2 << (flags & 7));

    private static void SkipBlocks(ReadOnlySpan<byte> bytes, ref int position, Func<bool> cancelled)
    {
        while (true)
        {
            CheckCancellation(cancelled);
            Require(position < bytes.Length);
            var length = bytes[position++];
            if (length == 0) return;
            Require(length <= bytes.Length - position);
            position += length;
        }
    }

    private static void CheckCancellation(Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
    }

    private static void Dimensions(int width, int height)
    {
        Require(width > 0 && height > 0);
        Require(width <= MaxSide && height <= MaxSide && (long)width * height <= 1048576, "DIMENSION_LIMIT");
    }

    private static void Require(bool condition, string reason = "MALFORMED")
    {
        if (!condition) throw new Rejected(reason);
    }

    private static int Little16(ReadOnlySpan<byte> bytes, int position) => bytes[position] | bytes[position + 1] << 8;
    private static int Big16(ReadOnlySpan<byte> bytes, int position) => bytes[position] << 8 | bytes[position + 1];
    private static uint Big32(ReadOnlySpan<byte> bytes, int position) =>
        (uint)bytes[position] << 24 | (uint)bytes[position + 1] << 16 | (uint)bytes[position + 2] << 8 | bytes[position + 3];

    private static bool Match(ReadOnlySpan<byte> bytes, int position, string signature)
    {
        if (bytes.Length - position < signature.Length) return false;
        for (var i = 0; i < signature.Length; i++)
            if (bytes[position + i] != signature[i]) return false;
        return true;
    }
}
