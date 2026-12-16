using System;
using BoardX.Core;
#if !BS_1_44_1
using HarmonyLib;
using System.Reflection;
#endif

namespace BoardX;

internal sealed class MapModifierObserver(PlayerDataModel? model) : IDisposable
{
    private PlayerData? _player;
#if !BS_1_44_1
    private const string Owner = "BoardX.MapModifiers";
    private static event Action<PlayerData>? ChangedInGame;
    private readonly Harmony _harmony = new(Owner);
    private static readonly MethodInfo Target = AccessTools.Method(typeof(PlayerData), nameof(PlayerData.SetGameplayModifiers),
        new[] { typeof(GameplayModifiers) });

    private static void AfterSet(PlayerData __instance) => ChangedInGame?.Invoke(__instance);

    private void OnPlayerChanged(PlayerData player)
    {
        if (ReferenceEquals(player, _player)) Read();
    }
#endif

    internal MapModifierSnapshot Current { get; private set; }
    internal event Action<MapModifierSnapshot>? Changed;

    internal void Start()
    {
        // Some installations expose the scene component without a menu DI binding.
        _player = (model != null ? model : UnityEngine.Object.FindFirstObjectByType<PlayerDataModel>())?.playerData;
#if BS_1_44_1
        if (_player != null) _player.gameplayModifiersDidChangeEvent += Read;
#else
        _harmony.Patch(Target, postfix: new HarmonyMethod(typeof(MapModifierObserver), nameof(AfterSet)));
        ChangedInGame += OnPlayerChanged;
#endif
        Read();
    }

    private void Read()
    {
        if (_player?.gameplayModifiers is not { } modifiers) return;
        var speed = modifiers.songSpeed switch
        {
            GameplayModifiers.SongSpeed.Slower => MapRatingSpeed.Slower,
            GameplayModifiers.SongSpeed.Faster => MapRatingSpeed.Faster,
            GameplayModifiers.SongSpeed.SuperFast => MapRatingSpeed.SuperFast,
            _ => MapRatingSpeed.Normal
        };
        var active = MapRatingModifiers.None;
        if (modifiers.noBombs) active |= MapRatingModifiers.NoBombs;
        if (modifiers.enabledObstacleType == GameplayModifiers.EnabledObstacleType.NoObstacles) active |= MapRatingModifiers.NoObstacles;
        if (modifiers.noArrows) active |= MapRatingModifiers.NoArrows;
        if (modifiers.ghostNotes) active |= MapRatingModifiers.GhostNotes;
        if (modifiers.disappearingArrows) active |= MapRatingModifiers.DisappearingArrows;
        if (modifiers.smallCubes) active |= MapRatingModifiers.SmallCubes;
        if (modifiers.proMode) active |= MapRatingModifiers.ProMode;
        if (modifiers.strictAngles) active |= MapRatingModifiers.StrictAngles;
        if (modifiers.instaFail) active |= MapRatingModifiers.InstaFail;
        if (modifiers.energyType == GameplayModifiers.EnergyType.Battery) active |= MapRatingModifiers.BatteryEnergy;
        if (modifiers.zenMode) active |= MapRatingModifiers.ZenMode;
        var next = new MapModifierSnapshot(speed, active);
        if (Current == next) return;
        Current = next;
        Changed?.Invoke(next);
    }

    public void Dispose()
    {
#if BS_1_44_1
        if (_player != null) _player.gameplayModifiersDidChangeEvent -= Read;
#else
        ChangedInGame -= OnPlayerChanged;
        _harmony.Unpatch(Target, HarmonyPatchType.Postfix, Owner);
#endif
        _player = null;
    }
}
