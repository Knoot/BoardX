using IPA.Loader;

namespace BoardX;

internal sealed class CompatibilityChecker
{
    internal bool BeatLeaderActive { get; } = PluginManager.GetPluginFromId("BeatLeader") != null;
    internal bool ScoreSaberActive { get; } = PluginManager.GetPluginFromId("ScoreSaber") != null;
    private bool AccSaberActive { get; } = PluginManager.GetPluginFromId("AccSaber") != null;

    internal string Describe() => "BoardX scores use REST.\n"
        + PluginStatus("BeatLeader", BeatLeaderActive) + "\n"
        + PluginStatus("ScoreSaber", ScoreSaberActive) + "\n"
        + PluginStatus("AccSaber", AccSaberActive);

    private static string PluginStatus(string name, bool active) =>
        name + (active ? " · mod active" : " · mod inactive or absent");
}
