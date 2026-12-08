using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Liquidwarp.FrameSweep.Patches;

namespace Liquidwarp.FrameSweep;

[BepInPlugin(MyModInfo.MOD_GUID, MyModInfo.MOD_NAME, MyModInfo.MOD_VERSION)]
[BepInDependency("com.SPT.custom", MyModInfo.CLIENT_SPT_VERSION)]
public sealed class Plugin : BaseUnityPlugin
{
    internal static ConfigEntry<int> ReferenceFps;
    internal static ConfigEntry<bool> SprintTurning, AdsTurning, SprintSpeed, AdsOverswing;
    private readonly Harmony _harmony = new(MyModInfo.MOD_GUID);

    private void Awake()
    {
        ReferenceFps = Config.Bind("Tuning", "Reference FPS", 60, new ConfigDescription(
            "Constant frame rate the enabled fixes reproduce behavior of.",
            new AcceptableValueRange<int>(30, 144)));
        SprintTurning = Config.Bind("Fixes", "Sprint turn limit", true,
            "Maximum turn speed during a sprint consistent at any FPS.");
        AdsTurning = Config.Bind("Fixes", "ADS turn limit", true,
            "Maximum turn speed while aiming down sights consistent at any FPS.");
        SprintSpeed = Config.Bind("Fixes", "Sprint speed through turns", true,
            "Sprint speed lost when turning consistent at any FPS.");
        AdsOverswing = Config.Bind("Fixes", "ADS overswing", true,
            "Sight sway when aiming down sights consistent at any FPS.");
        try
        {
            RuntimeHelpers.RunClassConstructor(typeof(AdsEntry).TypeHandle);
            RuntimeHelpers.RunClassConstructor(typeof(SprintInertia).TypeHandle);
            _harmony.PatchAll(typeof(Plugin).Assembly);
            Logger.LogInfo("Applied the framerate consistency patches.");
        }
        catch
        {
            // Camera suppression and fixed-tick delivery must be installed together.
            _harmony.UnpatchSelf();
            throw;
        }
    }

    private void OnDestroy() => _harmony.UnpatchSelf();
}
