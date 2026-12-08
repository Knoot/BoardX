using BoardX.UI;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class CountryFlagCatalogTests
{
    private static readonly string[] Resources = typeof(CountryFlagCatalogTests).Assembly.GetManifestResourceNames();
    private static readonly CountryFlagCatalog Catalog = new(Resources);

    [TestCase("ru", "RU")]
    [TestCase("gB", "GB")]
    [TestCase("GB", "GB")]
    [TestCase(null, null)]
    [TestCase("", null)]
    [TestCase("U1", null)]
    [TestCase("gb-eng", null)]
    [TestCase(" RU", null)]
    [TestCase("\u0420\u0423", null)]
    public void NormalizesOnlyTwoAsciiLetters(string? code, string? expected) =>
        Assert.That(CountryFlagCatalog.Normalize(code), Is.EqualTo(expected));

    [Test]
    public void CountryCodesResolveToUniqueEmbeddedImages()
    {
        var names = Resources.Where(name => name.StartsWith(CountryFlagCatalog.Prefix, StringComparison.Ordinal)).ToArray();
        var codes = names.Select(name => CountryFlagCatalog.Normalize(name.Split('.')[4])).OfType<string>().ToArray();
        Assert.That(names, Has.Length.EqualTo(254));
        Assert.That(codes, Has.Length.EqualTo(250));
        Assert.That(codes.Distinct().Count(), Is.EqualTo(codes.Length));
        foreach (var code in codes)
        {
            var resource = Catalog.Resource(code);
            Assert.That(resource, Is.EqualTo(CountryFlagCatalog.Prefix + code.ToLowerInvariant() + ".png"));
            using var stream = typeof(CountryFlagCatalogTests).Assembly.GetManifestResourceStream(resource!);
            Assert.That(stream, Is.Not.Null);
        }
        Assert.That(Catalog.Resource("ZZ"), Is.Null);
        Assert.That(Catalog.Resource("GB-ENG"), Is.Null);
    }

    [TestCase(60, 60, 3f, 3f)]
    [TestCase(90, 60, 4.5f, 3f)]
    [TestCase(180, 60, 6f, 2f)]
    [TestCase(0, 60, 0f, 0f)]
    public void FitsTheFlagWithoutDistortion(int width, int height, float expectedWidth, float expectedHeight)
    {
        var fitted = CountryFlagCatalog.Fit(width, height, 6f, 3f);
        Assert.That(fitted.Width, Is.EqualTo(expectedWidth).Within(.0001f));
        Assert.That(fitted.Height, Is.EqualTo(expectedHeight).Within(.0001f));
    }
}
