// Minimal runtime adapters for exercising the production observers without Unity/Harmony execution.
using System.Reflection;

public readonly record struct BeatmapKey(int Id);
public sealed class StandardLevelDetailView
{
    public bool isActiveAndEnabled = true;
    public void RefreshContent() { }
}
namespace SiraUtil.Affinity
{
    public interface IAffinity { }
    [AttributeUsage(AttributeTargets.Method)] public sealed class AffinityPostfix : Attribute { }
    [AttributeUsage(AttributeTargets.Method)] public sealed class AffinityPatch(Type type, string method) : Attribute
    {
        public Type Target { get; } = type;
        public string Method { get; } = method;
    }
}
namespace IPA.Logging
{
    public sealed class Logger { public void Warn(string message) { } }
}
namespace HMUI
{
    public sealed class ViewController
    {
        public bool isActiveAndEnabled = true;
        public bool isActivated = true;
    }
}
namespace HarmonyLib
{
    public enum HarmonyPatchType { Postfix }
    public sealed class Harmony
    {
        public Harmony(string owner) { }
        public void Patch(MethodInfo target, HarmonyMethod postfix) { }
        public void Unpatch(MethodInfo target, HarmonyPatchType type, string ownerId) { }
    }
    public sealed class HarmonyMethod { public HarmonyMethod(Type type, string name) { } }
}
namespace BoardX
{
    internal sealed class BoardLeaderboard
    {
        public bool AcceptSelection = true;
        public StandardLevelDetailView? Detail;
        public ScoreSaberObserver? Observer;
        public void ObserveSelection(StandardLevelDetailView detail) { Detail = detail; Observer?.SelectionActivated(); }
        public void EndSelection(StandardLevelDetailView detail)
        {
            if (ReferenceEquals(Detail, detail)) { Detail = null; Observer?.EndSelection(); }
        }
    }
}
