using System.Runtime.InteropServices;
using BoardX.Core;
using BoardX.ImageDecoder;
using NUnit.Framework;
using Newtonsoft.Json.Linq;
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

    [Test]
    public void DecoderTelemetryReportsMeasuredBuffersAndDoesNotAffectPixels()
    {
        using var bitmap = new SKBitmap(40, 20);
        bitmap.Erase(SKColors.Red);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var input = encoded.ToArray();
        var header = ImageInput.Inspect(input, input.Length, () => false);
        byte[]? pixels = null;
        var reports = 0;
        (double Decode, double Scale, double Prepare, long Bitmap, long Atlas, int Width, int Height) metrics = default;
        Decoder.Decode(input, input.Length, header.Width, header.Height, header.Frames, header.Duration, 64,
            _ => new[] { 0 }, (ptr, side, bytes) => { pixels = new byte[bytes]; Marshal.Copy(ptr, pixels, 0, bytes); },
            () => { }, (decodeMs, scaleMs, prepareMs, bitmapBytes, atlasBytes, width, height) =>
            {
                ++reports;
                metrics = (decodeMs, scaleMs, prepareMs, bitmapBytes, atlasBytes, width, height);
            });
        Assert.That(reports, Is.EqualTo(1));
        Assert.That((metrics.Width, metrics.Height), Is.EqualTo((64, 32)));
        Assert.That(metrics.Bitmap, Is.GreaterThanOrEqualTo(40 * 20 * 4));
        Assert.That(metrics.Atlas, Is.EqualTo(64 * 64 * 4));
        Assert.That(new[] { metrics.Decode, metrics.Scale, metrics.Prepare }, Is.All.GreaterThanOrEqualTo(0));
        Assert.That(pixels, Is.EqualTo(Decode(input, 64, false)));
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

    [Test, Explicit("Anonymous GET for both sets of static icons from the live BeatLeader catalog.")]
    public async Task LivePrestigeIconsDecodeInTheSharedPipeline()
    {
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
        using var transport = new LeaderboardHttpTransport(client);
        var json = await transport.GetAsync(RatingProvider.BeatLeader, "https://api.beatleader.com/experience/levels", default);
        var entries = JArray.Parse(json).ToDictionary(entry => entry.Value<int>("level"));
        Assert.That(entries.Keys, Is.EquivalentTo(Enumerable.Range(0, PrestigeProgress.MaxPrestige + 1)));
        var selected = PrestigeService.ParseCatalog(json);
        var target = new BoardConfig().ImageOptions.Size;
        Assert.That(target, Is.EqualTo(96));
        foreach (var (prestige, entry) in entries.OrderBy(pair => pair.Key))
        {
            var (small, smallBytes) = await ReadIcon(entry.Value<string>("smallIcon"));
            Assert.That(selected[prestige], Is.EqualTo(entry.Value<string>("bigIcon")));
            var (big, bigBytes) = await ReadIcon(selected[prestige]);
            var differentPixels = Enumerable.Range(0, target * target)
                .Count(pixel => !small.AsSpan(pixel * 4, 4).SequenceEqual(big.AsSpan(pixel * 4, 4)));
            TestContext.Out.WriteLine($"Prestige {prestige}: small={smallBytes} B, big={bigBytes} B, different pixels at {target}px={differentPixels}");
            if (prestige == 2) Assert.That(differentPixels, Is.GreaterThan(0), "The detailed Prestige 2 artwork survives resizing.");
        }

        async Task<(byte[] Pixels, int DownloadBytes)> ReadIcon(string? url)
        {
            Assert.That(url, Is.Not.Null.Or.Empty);
            using var response = await client.GetAsync(url);
            Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/png"));
            var input = await response.Content.ReadAsByteArrayAsync();
            var header = ImageInput.Inspect(input, input.Length, () => false);
            Assert.That((header.Width, header.Height, header.Frames), Is.EqualTo((1024, 1024, 1)));
            var pixels = Decode(input, target, animated: false);
            Assert.That(pixels[3], Is.Zero);
            Assert.That(Enumerable.Range(0, target * target).Any(index => pixels[index * 4 + 3] > 0), Is.True);
            return (pixels, input.Length);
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
