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
        var proofs = new Core.GameProofCoordinator();
        var authentication = new Core.BeatLeaderAuthentication(message => logger.Info(message), debug: message => logger.Debug(message), proofs: proofs);
        var scoreSaberAuthentication = new Core.ScoreSaberAuthentication(proofs, message => logger.Info(message));
        UnityEngine.Application.quitting += authentication.Dispose;
        UnityEngine.Application.quitting += scoreSaberAuthentication.Dispose;
        zenjector.Install(Location.Menu, container =>
        {
            container.BindInterfacesAndSelfTo<BoardLeaderboard>().AsSingle().WithArguments(settings, logger, authentication, scoreSaberAuthentication);
            container.BindInterfacesTo<MapSelectionObserver>().AsSingle().WithArguments(logger);
        });
    }
}
