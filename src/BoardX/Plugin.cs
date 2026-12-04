using IPA;
using IPA.Config;
using IPA.Config.Stores;
using SiraUtil.Zenject;
using Zenject;

namespace BoardX;

[Plugin(RuntimeOptions.SingleStartInit)]
public sealed class Plugin
{
    [Init]
    public Plugin(IPA.Logging.Logger logger, Config config, Zenjector zenjector)
    {
        var settings = config.Generated<BoardConfig>();
        zenjector.Install(Location.Menu, container =>
        {
            container.BindInterfacesAndSelfTo<BoardLeaderboard>().AsSingle().WithArguments(settings, logger);
            container.BindInterfacesTo<MapSelectionObserver>().AsSingle().WithArguments(logger);
        });
    }
}

public class BoardConfig
{
    // Persist the user's choice separately from Auto; do not rewrite it when mods change.
    public virtual string PrimaryLeaderboard { get; set; } = "Auto";
    public string EffectivePrimary(bool beatLeaderActive, bool scoreSaberActive)
        => Core.PrimarySelection.Resolve(PrimaryLeaderboard, beatLeaderActive, scoreSaberActive);
}
