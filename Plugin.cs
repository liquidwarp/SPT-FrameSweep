using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

namespace Liquidwarp.FrameSweep;

[BepInPlugin(MyModInfo.MOD_GUID, MyModInfo.MOD_NAME, MyModInfo.MOD_VERSION)]
[BepInDependency("com.sptushonka.custom", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BasePlugin
{
    // Load binds every setting and the logger before installing any native callbacks.
    internal static ConfigEntry<int> ReferenceFps = null!;
    internal static ConfigEntry<bool> SprintTurning = null!, AdsTurning = null!, SprintSpeed = null!, AdsOverswing = null!;

    private static ManualLogSource _log = null!;
    private static bool _reportedInteropError;
    internal static void ReportInteropError(Exception ex)
    {
        if (_reportedInteropError) return;
        _reportedInteropError = true;
        _log.LogError(ex);
    }

    public override void Load()
    {
        _log = Log;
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
            Native48982.Install();
            Native48982.Enable();
            Log.LogInfo("Applied FrameSweep native replacements.");
        }
        catch
        {
            // Render and fixed-step replacements share the same sample cursor.
            Native48982.Restore();
            throw;
        }
    }
}
