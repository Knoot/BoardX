using System.Globalization;
using System.Xml.Linq;
using NUnit.Framework;

namespace BoardX.Tests;

public sealed class ColumnSettingsLayoutTests
{
    private static XElement Load()
    {
        using var markup = typeof(ColumnSettingsLayoutTests).Assembly.GetManifestResourceStream("ColumnSettings.bsml")!;
        return XElement.Load(markup);
    }

    [Test]
    public void SettingsHasThreeScrollPanesAndOneBindingPerSetting()
    {
        var modal = Load();
        var panes = modal.Elements("scrollable-settings-container").ToArray();
        Assert.That(panes.Select(pane => (string?)pane.Attribute("id")),
            Is.EqualTo(new[] { "general-pane", "table-pane", "player-pane" }));
        Assert.That((string?)modal.Attribute("click-off-closes"), Is.EqualTo("false"));
        Assert.That(modal.Elements("button").Select(button => (string?)button.Attribute("on-click")),
            Is.EqualTo(new[] { "close-columns" }));
        Assert.That(panes[0].Descendants("button").Select(button => (string?)button.Attribute("text")),
            Is.EqualTo(new[] { "Auto", "BL", "SS" }));
        Assert.That(panes[1].Elements("text").Select(text => (string?)text.Attribute("text")),
            Is.EqualTo(new[] { "Rating columns", "Score columns", "Player details" }));

        Assert.That(panes[0].Elements("toggle-setting").Select(toggle => (string?)toggle.Attribute("value")),
            Is.EqualTo(new[] { "estimate-points" }));
        var switches = modal.Descendants("toggle-setting").ToArray();
        Assert.That(panes[1].Elements("toggle-setting").Select(toggle => (string?)toggle.Attribute("value")),
            Is.EqualTo(new[] { "bl-pp", "ss-pp", "as-ap", "score", "time", "mistakes", "pauses", "score-modifiers", "avatars", "country", "clans" }));
        Assert.That(panes[2].Elements("toggle-setting").Select(toggle => (string?)toggle.Attribute("value")),
            Is.EqualTo(new[] { "prestige", "experience", "details-prestige" }));
        Assert.That(switches.All(toggle => (bool?)toggle.Attribute("apply-on-change") == true), Is.True);
    }

    [TestCase("general-pane")]
    [TestCase("table-pane")]
    [TestCase("player-pane")]
    public void PaneLayoutSizesRowsToTheAvailableWidth(string paneId)
    {
        var pane = Load().Elements("scrollable-settings-container")
            .Single(element => (string?)element.Attribute("id") == paneId);
        Assert.That((bool?)pane.Attribute("child-control-width"), Is.True);
        Assert.That((bool?)pane.Attribute("child-expand-width"), Is.True);
    }

    [TestCase(65.35f, true)]
    [TestCase(100f, true)]
    [TestCase(105f, false)]
    public void TablePreferredHeightExercisesOverflowAndFit(float viewportHeight, bool overflows)
    {
        var pane = Load().Elements("scrollable-settings-container")
            .Single(element => (string?)element.Attribute("id") == "table-pane");
        var rows = pane.Elements().ToArray();
        var height = rows.Sum(row => Read(row, "pref-height"))
            + 2 * Read(pane, "pad") + (rows.Length - 1) * Read(pane, "spacing");
        Assert.That(height > viewportHeight, Is.EqualTo(overflows));
    }

    private static float Read(XElement element, string attribute) =>
        float.Parse(element.Attribute(attribute)!.Value, CultureInfo.InvariantCulture);
}
