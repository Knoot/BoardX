using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace BoardX;

internal static class ReplayContracts
{
    internal static MethodInfo ResolveScoreSaberLoad(Type loader, Type level, Type key, Type modifiers)
    {
        try
        {
            return BeatLeaderContract.Method(loader, "Load", false, typeof(Task), typeof(byte[]), level, key, modifiers,
                typeof(string), typeof(string));
        }
        catch (MissingMemberException)
        {
            return BeatLeaderContract.Method(loader, "Load", false, typeof(Task), typeof(byte[]), level, key, modifiers,
                typeof(string));
        }
    }

    internal static (string Variant, MethodInfo Send) ResolveBeatLeaderDownload(Func<string, Type?> find, Type request)
    {
        var failures = "";
        foreach (var variant in new[] { "APIV2", "API" })
        {
            try
            {
                var loader = BeatLeaderContract.RequireType(find, "BeatLeader." + variant + ".DownloadReplayRequest");
                return (variant, BeatLeaderContract.Method(loader, "SendRequest", true, request, typeof(string), typeof(CancellationToken)));
            }
            catch (MissingMemberException error) { failures += variant + ": " + error.Message + ". "; }
        }
        throw new MissingMemberException(failures);
    }
}
