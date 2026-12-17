using System.Runtime.InteropServices;
using BoardX.Core;
using BoardX.ImageDecoder;
using NUnit.Framework;
using SkiaSharp;

namespace BoardX.Tests;

[TestFixture]
[Platform("Win")]
public sealed class ImageDecoderTests
{
    private static IEnumerable<TestCaseData> StaticCases()
    {
        foreach (var target in new[] { 64, 96, 128 })
        {
            yield return new TestCaseData(SKEncodedImageFormat.Png, 40, 40, target);
            yield return new TestCaseData(SKEncodedImageFormat.Jpeg, 48, 24, target);
            yield return new TestCaseData(SKEncodedImageFormat.Png, 24, 48, target);
            yield return new TestCaseData(SKEncodedImageFormat.Jpeg, 300, 300, target);
            yield return new TestCaseData(SKEncodedImageFormat.Png, 300, 150, target);
        }
    }

    [TestCaseSource(nameof(StaticCases))]
    public void StaticImagesFitByLongestSide(SKEncodedImageFormat format, int width, int height,
        int target)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Red);
        using var encoded = bitmap.Encode(format, 100);
        var pixels = Decode(encoded.ToArray(), target, false);
        var longest = Math.Max(width, height);
        AssertCell(pixels, target, 0, 0, target, width * target / longest, height * target / longest);
    }

    [TestCase(64)]
    [TestCase(96)]
    [TestCase(128)]
    public void GifRoutesFillTheirCells(int target)
    {
        var singleFrame = Convert.FromHexString("47494638396101000100800000000000FFFFFF2C00000000010001000002024401003B");
        AssertCell(Decode(singleFrame, target, false), target, 0, 0, target, target, target);

        // Two opaque 2 × 1 frames, black then white, with 100 ms delays.
        var bytes = Convert.FromHexString(
            "47494638396102000100800000000000FFFFFF" +
            "21F904000A0000002C0000000002000100000202045100" +
            "21F904000A0000002C00000000020001000002020C53003B");
        AssertCell(Decode(bytes, target, false), target, 0, 0, target, target, target / 2);

        var cell = target + 4;
        var side = cell * 5;
        var pixels = Decode(bytes, target, true);
        for (var frame = 0; frame < 2; frame++)
            AssertCell(pixels, side, frame * cell + 2, 2, target, target, target / 2);
        var middleRow = (2 + target / 2) * side;
        Assert.That(pixels[middleRow * 4 + 3], Is.EqualTo(255), "Extruded side");
        Assert.That(pixels[(middleRow + cell + 2) * 4], Is.EqualTo(255), "Second frame");
        Assert.That(pixels[(middleRow + 2 * cell + 2) * 4 + 3], Is.Zero, "Unused tile");
    }

    [Test, Explicit("Anonymous GET for the live BeatLeader catalog and its static icons.")]
    public async Task LivePrestigeIconsDecodeInTheSharedPipeline()
    {
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
        using var transport = new LeaderboardHttpTransport(client);
        var catalog = new PrestigeService(transport);
        for (var value = 0; value <= PrestigeProgress.MaxPrestige; value++)
        {
            var url = await catalog.GetIconAsync(value, CancellationToken.None);
            Assert.That(url, Is.Not.Null, $"Prestige {value}");
            using var response = await client.GetAsync(url);
            Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/png"));
            var input = await response.Content.ReadAsByteArrayAsync();
            var header = ImageInput.Inspect(input, input.Length, () => false);
            Assert.That((header.Width, header.Height, header.Frames), Is.EqualTo((1024, 1024, 1)));
            var pixels = Decode(input, 96, animated: false);
            Assert.That(pixels[3], Is.Zero);
            Assert.That(Enumerable.Range(0, 96 * 96).Any(index => pixels[index * 4 + 3] > 0), Is.True);
        }
    }

    private static byte[] Decode(byte[] input, int target, bool animated)
    {
        var header = ImageInput.Inspect(input, input.Length, () => false);
        var side = animated ? (target + 4) * 5 : target;
        var pages = new List<byte[]>();
        Decoder.Decode(input, input.Length, header.Width, header.Height, header.Frames, header.Duration, target,
            delays => animated ? Enumerable.Range(0, delays.Length).ToArray() : new[] { 0 },
            (pointer, actualSide, length) =>
            {
                Assert.That((actualSide, length), Is.EqualTo((side, side * side * 4)));
                var pixels = new byte[length];
                Marshal.Copy(pointer, pixels, 0, length);
                pages.Add(pixels);
            }, () => { });
        return pages.Single();
    }

    private static void AssertCell(byte[] pixels, int side, int left, int bottom, int target, int width, int height)
    {
        var minX = (target - width) / 2;
        var minY = (target - height) / 2;
        for (var y = 0; y < target; y++)
        for (var x = 0; x < target; x++)
        {
            var inside = x >= minX && x < minX + width && y >= minY && y < minY + height;
            var alpha = pixels[((bottom + y) * side + left + x) * 4 + 3];
            if (alpha != (inside ? 255 : 0))
                Assert.Fail($"Unexpected alpha {alpha} at ({x}, {y}) for {width} × {height} in a {target}px cell.");
        }
    }
}
