using BoardX.Core;
using NUnit.Framework;

namespace BoardX.Tests;

[TestFixture]
public sealed class ImageSystemTests
{
    [TestCase("png", "PNG", 8, 1)]
    [TestCase("jpg", "JPEG", 8, 1)]
    [TestCase("gif", "GIF", 16, 3)]
    public void InspectorAcceptsSupportedFixtures(string extension, string format, int width, int frames)
    {
        var data = Fixture(extension);
        var header = ImageInput.Inspect(data, data.Length, () => false);
        Assert.That((header.Format, header.Width, header.Height, header.Frames), Is.EqualTo((format, width, width, frames)));
        Assert.Throws<ImageInput.Rejected>(() => ImageInput.Inspect(data, data.Length - 1, () => false));
    }

    [Test]
    public void InspectorRejectsOversizedCanvasApngWebpAndCancellation()
    {
        var png = Fixture("png");
        Assert.Throws<OperationCanceledException>(() => ImageInput.Inspect(png, png.Length, () => true));
        png[18] = 5;
        Assert.That(Assert.Throws<ImageInput.Rejected>(() => ImageInput.Inspect(png, png.Length, () => false))!.Message,
            Is.EqualTo("DIMENSION_LIMIT"));
        png = Fixture("png");
        Array.Copy("acTL"u8.ToArray(), 0, png, png.Length - 8, 4);
        Assert.That(Assert.Throws<ImageInput.Rejected>(() => ImageInput.Inspect(png, png.Length, () => false))!.Message,
            Is.EqualTo("UNSUPPORTED_ANIMATION"));
        var webp = "RIFF....WEBP"u8.ToArray();
        Assert.That(Assert.Throws<ImageInput.Rejected>(() => ImageInput.Inspect(webp, webp.Length, () => false))!.Message,
            Is.EqualTo("UNSUPPORTED_FORMAT"));
    }

    [TestCase(64, 1024)]
    [TestCase(96, 1024)]
    [TestCase(128, 128)]
    public void GlobalWorkingModelBoundsSecondaryBuffer(int size, int poolKiB)
    {
        var options = ImageOptions.Normalize(true, size, 15, 8, 32);
        Assert.That(options.PoolBytes, Is.EqualTo(poolKiB * 1024));
        Assert.That(12L * ImageOptions.MiB + 8 * ImageOptions.Chunk + 2 * options.PageBytes + options.PoolBytes,
            Is.LessThanOrEqualTo(options.WorkingBytes));
    }

    [Test]
    public void ActiveSettingsAndImageOptionsUseNormalizedSnapshot()
    {
        var options = ImageOptions.Normalize(true, -1, 8, 32, 16);
        var active = new ActiveModSettings(true, false, true, false, options);
        var edited = active with { ShadowMode = true, Images = ImageOptions.Normalize(false, 128, 30, 2, 64) };
        Assert.That(options, Is.EqualTo(new ImageOptions(true, 96, 15, 16, 16)));
        Assert.That(active.HandoffEnabled, Is.False);
        Assert.That(edited.HandoffEnabled, Is.True);
        Assert.That(active.Images.Animated, Is.True);
    }

    [Test]
    public void AdaptivePlanUsesUniqueFramesAndFullOriginalCycle()
    {
        var options = ImageOptions.Normalize(true, 128, 30, 2, 32);
        var durations = Enumerable.Repeat(50, 512).ToArray();
        var plan = ImagePlan.Create(options, durations, true);
        Assert.That(plan.Route, Is.EqualTo(ImageRoute.Animated));
        Assert.That(plan.Bytes, Is.EqualTo(options.PageBytes));
        Assert.That(plan.Frames.Length, Is.EqualTo(25));
        Assert.That(plan.Frames.Distinct().Count(), Is.EqualTo(25));
        Assert.That(plan.Frames[0], Is.Zero);
        Assert.That(plan.Frames[^1], Is.GreaterThan(450));
        Assert.That(plan.Ends[^1], Is.EqualTo(durations.Sum()));
        Assert.That(ImagePlan.Create(options, durations, false).Route, Is.EqualTo(ImageRoute.First));
        Assert.That(ImagePlan.Create(options, new[] { 0 }, true).Route, Is.EqualTo(ImageRoute.Static));
    }

    [Test]
    public void SegmentedBodiesShareCapacityAndCanRetryOnPrimary()
    {
        var pool = new ImageBlockPool(2 * ImageOptions.Chunk);
        var first = new ImageBodyBuffer(null, pool);
        var second = new ImageBodyBuffer(null, pool);
        var block = Enumerable.Repeat((byte)42, ImageOptions.Chunk).ToArray();
        Assert.That(first.ReceiveData(block, block.Length), Is.True);
        Assert.That(second.ReceiveData(block, block.Length), Is.True);
        Assert.That(second.ReceiveData(block, 1), Is.False);
        Assert.That(second.NeedsPrimary, Is.True);
        second.ReturnBlocks();
        Assert.That(first.ReceiveData(block, 3), Is.True);
        var input = new byte[ImageInput.MaxInput];
        first.CopyTo(input);
        Assert.That(input.AsSpan(0, first.Length).ToArray().All(b => b == 42), Is.True);
        var retry = new ImageBodyBuffer(input, pool);
        retry.ReceiveContentLengthHeader((ulong)(3 * ImageOptions.Chunk));
        Assert.That(retry.NeedsPrimary, Is.False);
        Assert.That(retry.ReceiveData(block, block.Length), Is.True);
        first.ReturnBlocks();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void DeclaredAndActualBodyLimitsAreIndependent(bool declareLength)
    {
        var pool = new ImageBlockPool(0);
        var body = new ImageBodyBuffer(new byte[ImageInput.MaxInput], pool);
        var block = new byte[ImageOptions.Chunk];
        if (declareLength) body.ReceiveContentLengthHeader(ImageInput.MaxInput + 1u);
        else
            for (var i = 0; i < ImageInput.MaxInput / block.Length; i++)
                Assert.That(body.ReceiveData(block, block.Length), Is.True);
        Assert.That(body.ReceiveData(block, 1), Is.False);
        Assert.That(body.TooLarge, Is.True);
    }

    [Test]
    public void CancellingQueuedHandoffSkipsUpload()
    {
        using var stop = new CancellationTokenSource();
        var handoff = new ImageHandoff();
        stop.Cancel();
        Assert.Throws<TaskCanceledException>(() => handoff.Wait(stop.Token));
        handoff.Dispatch(stop.Token, () => Assert.Fail("Cancelled page was accessed."));
    }

    [Test]
    public async Task CancellingClaimedHandoffKeepsPageUntilUploadAcknowledges()
    {
        using var stop = new CancellationTokenSource();
        using var finish = new ManualResetEventSlim();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handoff = new ImageHandoff();
        var upload = Task.Run(() => handoff.Dispatch(stop.Token, () =>
        {
            entered.SetResult(true);
            finish.Wait(TimeSpan.FromSeconds(5));
        }));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        var waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = Task.Run(() =>
        {
            using var signal = stop.Token.Register(() => waiting.SetResult(true));
            handoff.Wait(stop.Token);
        });
        try
        {
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(owner.IsCompleted, Is.False);
        }
        finally { finish.Set(); }
        await Task.WhenAll(owner, upload).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Test]
    public void UploadExceptionPreservesItsType()
    {
        var handoff = new ImageHandoff();
        handoff.Dispatch(default, () => throw new IOException("fixture"));
        Assert.Throws<IOException>(() => handoff.Wait(default));
    }

    private static byte[] Fixture(string extension) => File.ReadAllBytes(
        Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "image-probe." + extension));
}
