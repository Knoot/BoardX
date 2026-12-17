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
        var authentication = new Core.BeatLeaderAuthentication(message => logger.Info(message), debug: message => logger.Debug(message));
        UnityEngine.Application.quitting += authentication.Dispose;
        zenjector.Install(Location.Menu, container =>
        {
            container.BindInterfacesAndSelfTo<BoardLeaderboard>().AsSingle().WithArguments(settings, logger, authentication);
            container.BindInterfacesTo<MapSelectionObserver>().AsSingle().WithArguments(logger);
        });
    }
}
