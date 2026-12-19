using System;
using System.Reflection;
using BoardX.Core;

namespace BoardX;

internal static class ProviderMenuContract
{
    internal static (Type Type, MethodInfo Open) Resolve(RatingProvider provider, Func<string, Type?> find)
    {
        var bl = provider == RatingProvider.BeatLeader;
        var type = BeatLeaderContract.RequireType(find, bl
            ? "BeatLeader.BeatLeaderHubFlowCoordinator"
            : "ScoreSaber.Features.MainMenu.ScoreSaberMenuNavigator");
        var method = BeatLeaderContract.Method(type, bl ? "Present" : "ShowMain", false, typeof(void),
            bl ? new[] { typeof(bool) } : Type.EmptyTypes);
        return (type, method);
    }

    internal static void Open(RatingProvider provider, MethodInfo method, object target) =>
        method.Invoke(target, provider == RatingProvider.BeatLeader ? new object[] { true } : Array.Empty<object>());
}
