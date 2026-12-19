// Loaded only by Invoke-NativeProbe in its disposable EFT 48982 client.
using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT;
using EFT.Animations;
using EFT.Settings;
using EFT.Settings.Game;
using EFT.WeaponMounting;
using EFT.WeaponMountingStates;
using Bsg.GameSettings;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppInterop.Runtime.Runtime;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Liquidwarp.FrameSweep.Tests;

[BepInPlugin("net.liquidwarp.framesweep.nativeprobe", "FrameSweep native probe", "1.0.0")]
[BepInDependency("net.liquidwarp.framesweep", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class NativeProbe : BasePlugin
{
    // The fixture sets each state before driving its corresponding rotation hook.
    private static MovementState _state = null!;
    private static MovementState _nestedState = null!;
    private static float _angle;
    private static bool _measuring, _ignoreClamp;
    private static ProceduralWeaponAnimation _camera = null!; // Created in Load before TestSway runs.

    public override void Load()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-framesweep-probe") < 0) return;
        var report = Path.Combine(BepInEx.Paths.GameRootPath, "probe.txt");
        try
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-framesweep-expect-version-mismatch") >= 0)
            {
                CheckOriginalSites();
                File.AppendAllText(report, "PASS all patch sites contain their original instructions\nCOMPLETE\n");
                return;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-framesweep-baseline") < 0)
            {
                CheckLayoutGuards();
                File.AppendAllText(report, "PASS rejected incorrect field and virtual slot offsets\n");
            }
            foreach (var setting in new[] { "SprintTurning", "AdsTurning", "SprintSpeed", "AdsOverswing" }) Set(setting, true);
            AppEnvironment.Config = new ApplicationConfig();
            // Player's field initializers read EFTHardSettings before AddComponent returns.
            EFTHardSettings._instance = ScriptableObject.CreateInstance<EFTHardSettings>();
            var root = new GameObject("FrameSweep native fixture");
            root.SetActive(false);
            var player = root.AddComponent<Player>();
            player.IsYourPlayer = true;
            var context = Bare<MovementContext>();
            context._player = player;
            player._MovementContext_k__BackingField = context;
            _camera = root.AddComponent<ProceduralWeaponAnimation>();
            player.ProceduralWeaponAnimation = _camera;
            TestTurns(player, context);
            File.AppendAllText(report, $"PASS turn allowance, nested prone collision, mounted and ignored clamps, relative writes, ADS and stock cap (dt={Time.deltaTime})\n");
            TestSprint(player, context);
            TestYawWrites(context);
            File.AppendAllText(report, "PASS sprint curve input and stock average\n");
            TestSway(root, player);
            File.AppendAllText(report, "PASS both camera impulses and fixed spring delivery\n");
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-framesweep-baseline") < 0)
            {
                TestReferenceFps();
                File.AppendAllText(report, "PASS live F12 bounds and reference FPS across ADS entries\n");
            }
            UnityEngine.Object.DontDestroyOnLoad(root);
            FrameReplay.Start(_camera, player, report);
            AddComponent<FrameReplay>();
        }
        catch (Exception error) { File.AppendAllText(report, "FAIL " + error + "\n"); }
    }

    private static void CheckLayoutGuards()
    {
        var resolver = typeof(Plugin).Assembly.GetType("Liquidwarp.FrameSweep.NativeMethods", throwOnError: true)!;
        void Reject(string check, params object[] args)
        {
            var method = AccessTools.Method(resolver, check).MakeGenericMethod(typeof(Player));
            try { method.Invoke(null, args); }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is NotSupportedException) { return; }
            throw new InvalidOperationException($"{check} accepted a shifted offset.");
        }
        Reject("Field", "<MovementContext>k__BackingField", 0x68);
        Reject("Slot", 0x5D8, "Rotate", typeof(void), new[] { typeof(Vector2), typeof(bool) });
    }

    private static void CheckOriginalSites()
    {
        var adapters = typeof(Plugin).Assembly.GetType("Liquidwarp.FrameSweep.Native48982", throwOnError: true)!;
        var sites = ReadField<Array>(adapters, "Sites");
        if (sites.Length == 0) throw new InvalidOperationException("No native sites were resolved.");
        using var process = Process.GetCurrentProcess();
        foreach (ProcessModule module in process.Modules)
        {
            if (!string.Equals(module.ModuleName, "GameAssembly.dll", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var site in sites)
            {
                if (site is null || AccessTools.Property(site.GetType(), "Rva")?.GetValue(site) is not int rva)
                    throw new InvalidOperationException("Missing native site address.");
                var expected = ReadField<byte[]>(site.GetType(), "Expected", site);
                var actual = new byte[expected.Length];
                Marshal.Copy(module.BaseAddress + rva, actual, 0, actual.Length);
                if (!actual.AsSpan().SequenceEqual(expected))
                    throw new InvalidOperationException($"Mixed DLL pair changed the instructions at RVA {rva:X}");
            }
            return;
        }
        throw new InvalidOperationException("Could not inspect GameAssembly.dll");
    }

    private static T Bare<T>() where T : Il2CppObjectBase =>
        Il2CppObjectPool.Get<T>(IL2CPP.il2cpp_object_new(Il2CppClassPointerStore<T>.NativeClassPtr));

    private static T ReadField<T>(Type type, string name, object? instance = null) where T : notnull =>
        AccessTools.Field(type, name)?.GetValue(instance) is T value ? value
            : throw new InvalidOperationException($"Expected {type.Name}.{name} to contain a {typeof(T).Name}.");

    internal static void Set(string name, bool value) =>
        ReadField<ConfigEntry<bool>>(typeof(Plugin), name).Value = value;

    internal static void Check(float value, float expected, string label)
    {
        if (!float.IsFinite(value) || Math.Abs(value - expected) > 0.0001f)
            throw new InvalidOperationException($"{label}: expected {expected}, got {value}");
    }

    // Enable each fixture hook only when its dependencies have been initialized.
    private sealed class Skip(Type type, string name) : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(type, name);

        [PatchPrefix, HarmonyPriority(Priority.Last - 10)]
        private static bool Prefix() => false;
    }

    private sealed class UnitGain(Type type, string name) : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(type, name);

        [PatchPrefix, HarmonyPriority(Priority.Last - 10)]
        private static bool Prefix(ref float __result) { __result = 1; return false; }
    }

    private sealed class Swipe : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.Rotate));

        [PatchPrefix, HarmonyPriority(Priority.Last - 10)]
        private static bool Prefix(Vector2 deltaRotation, bool ignoreClamp)
        {
            _state.Rotate(deltaRotation, ignoreClamp || _ignoreClamp);
            return false;
        }
    }

    private sealed class Capture : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.PropertySetter(typeof(MovementContext), nameof(MovementContext.Rotation));

        [PatchPrefix, HarmonyPriority(Priority.Last - 10)]
        private static bool Prefix(Vector2 value)
        {
            if (!_measuring) return true;
            _angle = value.magnitude;
            return false;
        }
    }

    private sealed class ObserveRotate(Type state) : ModulePatch
    {
        internal static bool Prone, Mounted;
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(state, "Rotate");

        [PatchPostfix]
        private static void Postfix(MovementState __instance)
        {
            if (__instance.TryCast<PronePlayerState>() != null) Prone = true;
            if (__instance.TryCast<IdleWeaponMountingState>() != null) Mounted = true;
        }
    }

    private static void InstallTurnHooks()
    {
        // BepInEx loads this fixture after FrameSweep. For the reverse order,
        // remove its sites before installing any hooks, then run the real installer again.
        bool first = Array.IndexOf(Environment.GetCommandLineArgs(), "-framesweep-harmony-first") >= 0;
        var adapters = typeof(Plugin).Assembly.GetType("Liquidwarp.FrameSweep.Native48982", throwOnError: true)!;
        if (first)
        {
            AccessTools.Method(adapters, "Restore").Invoke(null, null);
            CheckOriginalSites();
        }
        new Capture().Enable();
        new ObserveRotate(typeof(PronePlayerState)).Enable();
        new ObserveRotate(typeof(IdleWeaponMountingState)).Enable();
        if (first) AccessTools.Method(adapters, "Install").Invoke(null, null);
    }

    private static void TestTurns(Player player, MovementContext context)
    {
        InstallTurnHooks();
        new UnitGain(typeof(Player), nameof(Player.GetRotationMultiplier)).Enable();
        new Skip(typeof(Player), nameof(Player.Look)).Enable();
        new Skip(typeof(Player), nameof(Player.Move)).Enable();
        new Swipe().Enable();
        _measuring = true;
        _state = Bare<SprintPlayerState>();
        _state.MovementContext = context;
        _state.RotationSpeedClamp = 10;
        _state.StateSensitivity = 1;
        context._yawLimit = new Vector2(-360, 360);
        context._myTransformRotation = Quaternion.identity;
        var input = new MoveInputTranslator(player);
        var axes = new Il2CppStructArray<float>(7);
        axes[2] = 600;
        axes[3] = 800;
        input.TranslateAxes(ref axes);
        Check(_angle, Mathf.Min(1000, 10 * 60 * Time.deltaTime), "sprint native cap");
        input.TranslateAxes(ref axes);
        Check(_angle, 0, "same frame budget");
        Set("SprintTurning", false);
        input.TranslateAxes(ref axes);
        Check(_angle, 10, "disabled sprint turn");
        var firearm = player.gameObject.AddComponent<Player.FirearmController>();
        firearm._isAiming = true;
        player._handsController = firearm;
        _state = Bare<MovementState>();
        _state.MovementContext = context;
        _state.RotationSpeedClamp = 5;
        _state.StateSensitivity = 1;
        input.TranslateAxes(ref axes);
        Check(_angle, 0, "ADS shares the spent sprint budget");
        // A second context starts with its own frame budget. Force EFT's prone
        // collision branch and verify a rejected horizontal swipe leaves pitch available.
        var proneContext = Bare<MovementContext>();
        proneContext._player = player;
        proneContext._myTransformRotation = Quaternion.identity;
        proneContext._yawLimit = new Vector2(-360, 360);
        proneContext._playerTransform = new BifacialTransform();
        player._MovementContext_k__BackingField = proneContext;
        new BlockYaw().Enable();
        _state = Bare<PronePlayerState>();
        _state.MovementContext = proneContext;
        _state.RotationSpeedClamp = 5;
        _state.StateSensitivity = 1;
        _nestedState = Bare<MovementState>();
        _nestedState.MovementContext = proneContext;
        _nestedState.RotationSpeedClamp = 5;
        _nestedState.StateSensitivity = 1;
        axes[2] = 1000;
        axes[3] = 0;
        input.TranslateAxes(ref axes);
        Check(_angle, 0, "blocked prone yaw");
        axes[2] = 0;
        axes[3] = 1000;
        input.TranslateAxes(ref axes);
        Check(_angle, Mathf.Min(1000, 5 * 60 * Time.deltaTime), "pitch after blocked yaw and nested rotation");
        player._MovementContext_k__BackingField = context;
        var mounted = Bare<IdleWeaponMountingState>();
        mounted._mountingPointData = Bare<PlayerMountingPointData>();
        mounted._mountingPointData._MountPointData_k__BackingField =
            new MountPointData(Vector3.zero, Vector3.forward, EMountSideDirection.Right);
        mounted._timer = 1;
        mounted.MovementContext = context;
        mounted.RotationSpeedClamp = 5;
        mounted.StateSensitivity = 1;
        new Skip(typeof(MovementContext), nameof(MovementContext.UpdateDeltaAngle)).Enable();
        _state = mounted;
        input.TranslateAxes(ref axes);
        Check(_angle, Mathf.Min(1000, 5 * 60 * Time.deltaTime), "mounted pitch cap");
        _ignoreClamp = true;
        input.TranslateAxes(ref axes);
        Check(_angle, 1000, "mounted ignored clamp");
        _ignoreClamp = false;
        input.TranslateAxes(ref axes);
        Check(_angle, 0, "ignored clamp leaves the spent budget alone");
        _state = Bare<MovementState>();
        _state.MovementContext = context;
        _state.RotationSpeedClamp = 5;
        _state.StateSensitivity = 1;
        Set("AdsTurning", false);
        input.TranslateAxes(ref axes);
        Check(_angle, 5, "disabled ADS cap");
        if (!ObserveRotate.Prone || !ObserveRotate.Mounted)
            throw new InvalidOperationException("Missing prone or mounted Harmony postfix.");
        context.Rotation = Vector2.zero;
        _measuring = false;
    }
    private sealed class BlockYaw : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MovementContext), "IsAbleToRotateProne", new[] {
            typeof(Vector3), typeof(float), typeof(Quaternion), typeof(Transform), typeof(ECantRotate).MakeByRefType() });

        [PatchPrefix]
        private static bool Prefix(ref bool __result)
        {
            _nestedState.Rotate(Vector2.zero);
            __result = false;
            return false;
        }
    }
    private static void TestSprint(Player player, MovementContext context)
    {
        var globals = Bare<GlobalConfiguration>();
        globals.Stamina = Bare<GlobalConfiguration.StaminaParameters>();
        Singleton<GlobalConfiguration>.Create(globals);
        player.Physical = Bare<PhysicalBase>();
        player.PlayerAnimator = Bare<PlayerAnimator>();
        new Skip(typeof(PlayerAnimator), "SetCharacterSprintSpeed").Enable();
        EFTHardSettings.Instance.sprintSpeedInertiaCurve = AnimationCurve.Linear(0, 0.8f, 4, 0.4f);
        context.StateSprintSpeedLimit = context.SprintingSpeedPerkMultiplier = 1;
        context._averageRotationX = new MovingAverage(4);
        context._averageRotationX.SetAll(4);
        context._yawLimit = new Vector2(-360, 360);
        context._myTransformRotation = Quaternion.identity;
        context.Rotation = Vector2.zero;
        foreach (bool enabled in new[] { true, false, true })
        {
            Set("SprintSpeed", enabled);
            context._sprintSpeed = 10;
            context.SprintAcceleration(0.01f);
            Check(context._sprintSpeed, enabled ? 0.8f : 0.5f, "curve result");
            Check((float)context._averageRotationX.Average, 3, "stock history");
        }
    }

    private static double RecordedAverage()
    {
        var type = typeof(Plugin).Assembly.GetType("Liquidwarp.FrameSweep.Native48982", throwOnError: true)!;
        var storage = ReadField<Array>(type, "Storage");
        var data = storage.GetValue(0) ?? throw new InvalidOperationException("Missing turn history storage.");
        return ReadField<double>(data.GetType(), "CorrectedAverage", data);
    }

    private static void TestYawWrites(MovementContext context)
    {
        // A wide window keeps every write in this single Unity frame in view.
        context._averageRotationX = new MovingAverage(1000);
        context.Rotation = Vector2.zero;
        context.Rotation = new Vector2(250, 0);
        Check((float)(RecordedAverage() * 1000), -110, "absolute heading takes shortest arc");
        var state = Bare<MovementState>();
        state.MovementContext = context;
        state.Rotate(new Vector2(220, 0), true);
        Check((float)(RecordedAverage() * 1000), 110, "wide relative turn across yaw wrap");
        context.Rotation = new Vector2(350, 0);
        Check((float)(RecordedAverage() * 1000), -10, "absolute heading after relative setter returns");
        var player = context._player;
        player.IsYourPlayer = false;
        context.Rotation = new Vector2(60, 0);
        Check((float)(RecordedAverage() * 1000), -10, "non-local yaw stays out of local history");
        player.IsYourPlayer = true;
        var fps = ReadField<ConfigEntry<int>>(typeof(Plugin), "ReferenceFps");
        int saved = fps.Value;
        try
        {
            fps.Value = 144;
            context._averageRotationX = new MovingAverage(1);
            context.Rotation = new Vector2(61, 0);
            context.Rotation = new Vector2(63, 0);
            Check((float)RecordedAverage(), 3 / Mathf.Max(1f, Time.deltaTime * 144), "live Unity clock and reference rate");
        }
        finally { fps.Value = saved; }
    }
    private static void TestSway(GameObject root, Player player)
    {
        var settings = Bare<SettingsManager>();
        settings.Game = Bare<SettingsManager.SettingsWithController<GameSettingsGroup, GameSettingsController>>();
        settings.Game.Settings = Bare<GameSettingsGroup>();
        settings.Game.Settings.HeadBobbing = new EquatableGameSetting<float>("HeadBobbing", 0f, (Il2CppSystem.Func<float, float>?)null);
        Singleton<SettingsManager>.Create(settings);
        var world = root.AddComponent<ClientLocalGameWorld>();
        world.MainPlayer = player;
        Singleton<GameWorld>.Create(world);
        var hands = root.AddComponent<PlayerSpring>();
        _camera.HandsContainer = hands;
        var child = new GameObject("camera transforms").transform;
        child.SetParent(root.transform);
        hands.CameraTransform = hands.CameraAnimatedFP = hands.CameraAnimatedTP = child;
        hands.WeaponRootAnim = hands.WeaponRoot = child;
        hands.CameraPosition = new Spring();
        hands.CameraRotation = new Spring();
        hands.HandsPosition = new Spring();
        hands.HandsRotation = new Spring();
        var spring = new BetterSpring { _dampingRatio = 1f };
        hands.SwaySpring = spring;
        _camera.TurnAway = Bare<TurnAwayEffector>();
        _camera.BlindfireBlender = new Player.BetterValueBlender();
        _camera._tacticalReload = Bare<Player.ValueBlenderDelay>();
        _camera.WeaponAiming = Bare<WeaponAiming>();
        _camera.WeaponAiming.ValuesIn = _camera.WeaponAiming.ValuesOut = new Il2CppReferenceArray<WeaponAimValue>(0);
        _camera.Shootingg = Bare<ShotEffector>();
        var recoil = Bare<OldRecoilShotEffect>();
        recoil.WeaponRecoil = new WeaponRecoil(false);
        recoil.WeaponRecoil.Values = new Il2CppReferenceArray<WeaponRecoilValue>(0);
        _camera.Shootingg._currentRecoilEffect = recoil;
        new Skip(typeof(ProceduralWeaponAnimation), "AddHandRecoilRotateToCamera").Enable();
        new ZeroVector().Enable();
        new UnitGain(typeof(ProceduralWeaponAnimation), "get_AimingLerpSpeed").Enable();
        _camera._strategy = new FirstPersonStrategy();
        _camera._pointOfView = EPointOfView.FirstPerson;
        _camera._isAiming = true;
        _camera._aimSwayStrength = 2;
        _camera._aimSwayDirection = Vector3.right;
        var blend = new Player.ValueBlender();
        blend.Value = 1;
        blend.Speed = 0;
        blend._startTime = Time.fixedTime - 0.106f;
        _camera._aimSwayBlender = blend;
        _camera.MotionReact = Bare<MotionEffector>();
        _camera.Mask = 0;
        new Skip(typeof(TurnAwayEffector), "Process").Enable();
        foreach (var type in new[] { typeof(FirstPersonStrategy), typeof(MountingStrategy), typeof(StationaryStrategy) })
        {
            new Skip(type, "ApplyTransformations").Enable();
            if (type == typeof(FirstPersonStrategy)) new Skip(type, "ApplyCameraTransformations").Enable();
        }
        Set("AdsOverswing", false);
        foreach (Action<float> step in new Action<float>[] { _camera.LerpCamera, _camera.MountedWeaponCamera })
        {
            spring._pVel = new Vector3(0, 7, 0);
            step(1f / 60);
            Check(spring._pVel.x, 1, "stock " + step.Method.Name);
            Check(spring._pVel.y, 7, "independent impulse");
        }
        Set("AdsOverswing", true);
        foreach (Action<float> step in new Action<float>[] { _camera.LerpCamera, _camera.MountedWeaponCamera })
        {
            // A fresh native spring gives each camera an independent entry at this render.
            spring = new BetterSpring { _dampingRatio = 1 };
            hands.SwaySpring = spring;
            blend._startTime = Time.time;
            step(1f / 60);
            step(1f / 60);
            Check(spring._pVel.x, 1, "one render impulse " + step.Method.Name);
        }
        foreach (var strategy in new IProceduralAnimationStrategy[] {
            new FirstPersonStrategy(), new StationaryStrategy(), new MountingStrategy() })
        {
            _camera._strategy = strategy;
            spring = new BetterSpring { _dampingRatio = 1 };
            hands.SwaySpring = spring;
            blend._startTime = Time.fixedTime - 0.106f;
            _camera.ProcessEffectors(2f / 60, 2, Vector3.zero, Vector3.zero);
            Check(spring._pVel.x, 2, "batched ticks");
            spring.Process(1f / 60);
            Check(spring._pVel.x, 2, "outside batch");

            // Enter ADS between two fixed ticks. The impulse belongs before the second advance.
            const float dt = 1f / 60;
            spring = new BetterSpring { _angularFrequency = 15, _dampingRatio = 1 };
            var expected = new BetterSpring { _angularFrequency = 15, _dampingRatio = 1 };
            spring.Cache();
            expected.Cache();
            hands.SwaySpring = spring;
            blend._startTime = Time.fixedTime - dt * 0.5f;
            expected.Process(dt);
            expected.ApplyVelocity(Vector3.right);
            expected.Process(dt);
            if (expected.Value.x <= 0) throw new InvalidOperationException("Motionless spring fixture");
            _camera.ProcessEffectors(2 * dt, 2, Vector3.zero, Vector3.zero);
            Check(spring.Value.x, expected.Value.x, "entry between two fixed ticks, displacement");
            Check(spring._pVel.x, expected._pVel.x, "entry between two fixed ticks, velocity");
        }
        _camera.CameraSmoothBlender = new Player.BetterValueBlender();
        _camera._buffInfo = Bare<SkillManager.WeaponBuffsInfo>();
        var aiming = Bare<GlobalConfiguration.AimingConfiguration>();
        aiming.ProceduralIntensityByPose = Vector3.one;
        Singleton<GlobalConfiguration>.Instance.Aiming = aiming;
        _camera.AimSwayMin = _camera.AimSwayMax = Vector3.right;
        _camera._aimSwayStrength = 1;
        foreach (string name in new[] { "OnAimOrPoseChanged", "AlignArcTrajectoryToCollimator",
            "AlignIronSight", "RestoreIronSightAlignment" }) new Skip(typeof(ProceduralWeaponAnimation), name).Enable();
        spring._pVel = Vector3.zero;
        _camera.IsAiming = true;
        _camera.LerpCamera(1f / 60);
        Check(spring._pVel.x, 1, "first entry at shared Unity timestamp");
        _camera.IsAiming = false;
        _camera.IsAiming = true;
        _camera.MountedWeaponCamera(1f / 60);
        _camera.LerpCamera(1f / 60);
        bool baseline = Array.IndexOf(Environment.GetCommandLineArgs(), "-framesweep-baseline") >= 0;
        Check(spring._pVel.x, baseline ? 1 : 2, "second entry at shared Unity timestamp");
        // A blindfire target of either sign blocks fixed impulses. Switching the
        // authoritative camera or leaving first person also falls through to stock.
        blend.Speed = 0;
        spring = new BetterSpring { _dampingRatio = 1 };
        hands.SwaySpring = spring;
        blend._startTime = Time.fixedTime - 0.01f;
        foreach (var target in new[] { -1f, 1f })
        {
            _camera.BlindfireBlender.Target = target;
            spring._pVel = Vector3.zero;
            _camera.ProcessEffectors(1f / 60, 1, Vector3.zero, Vector3.zero);
            Check(spring._pVel.x, 0, "blindfire fixed tick");
        }
        _camera.BlindfireBlender.Target = 0;
        player.ProceduralWeaponAnimation = null;
        _camera.ProcessEffectors(1f / 60, 1, Vector3.zero, Vector3.zero);
        Check(spring._pVel.x, 0, "replaced local camera");
        player.ProceduralWeaponAnimation = _camera;
        _camera._pointOfView = EPointOfView.ThirdPerson;
        _camera.ProcessEffectors(1f / 60, 1, Vector3.zero, Vector3.zero);
        Check(spring._pVel.x, 0, "third-person fixed tick");
        _camera._pointOfView = EPointOfView.FirstPerson;
        world.MainPlayer = null;
        spring._pVel = Vector3.zero;
        _camera.LerpCamera(1f / 60);
        Check(spring._pVel.x, 1, "camera outside local player");
        world.MainPlayer = player;
    }
    private static void TestReferenceFps()
    {
        var plugin = (Plugin)IL2CPPChainloader.Instance.Plugins["net.liquidwarp.framesweep"].Instance;
        var fps = (ConfigEntry<int>)plugin.Config["Tuning", "Reference FPS"];
        Check((int)fps.DefaultValue, 60, "default reference FPS");
        var saved = fps.Value;
        var blend = _camera._aimSwayBlender;
        var spring = new BetterSpring { _dampingRatio = 1 };
        _camera.HandsContainer.SwaySpring = spring;
        try
        {
            // Replay the same two fixed ticks. Only a new entry may adopt the edited rate.
            void Advance() => _camera.ProcessEffectors(2f / 60, 2, Vector3.zero, Vector3.zero);
            fps.Value = 29;
            Check(fps.Value, 30, "minimum reference FPS");
            blend._startTime = Time.fixedTime - 0.106f;
            Advance();
            Check(spring._pVel.x, 1, "ADS entry at 30 FPS");
            fps.Value = 145;
            Check(fps.Value, 144, "maximum reference FPS");
            Advance();
            Check(spring._pVel.x, 1, "unchanged rate during ADS");
            blend._startTime = Time.fixedTime - 0.109f;
            spring._pVel = Vector3.zero;
            Advance();
            Check(spring._pVel.x, 5, "next ADS entry at 144 FPS");
        }
        finally { fps.Value = saved; }
    }

    internal static void PrepareFrameSwipes(MovementContext context)
    {
        context.Rotation = Vector2.zero;
        _state = Bare<MovementState>();
        _state.MovementContext = context;
        _state.StateSensitivity = 1;
        _state.RotationSpeedClamp = 10;
        Set("AdsTurning", true);
    }

    internal static void FrameSwipe(Player player, MoveInputTranslator translator, ref Il2CppStructArray<float> axes,
        Player.FirearmController firearm, Player.FirearmController otherFirearm, int step)
    {
        _measuring = true;
        player._handsController = firearm;
        firearm._isAiming = true;
        // Both inputs share this frame. The first is below the cap.
        axes[2] = step % 2 == 0 ? 1 : -1;
        translator.TranslateAxes(ref axes);
        Check(_angle, 1, "small firearm swipe");
        axes[2] *= 1000;
        translator.TranslateAxes(ref axes);
        Check(_angle, 10 * 60 * Time.deltaTime - 1, "remaining firearm swipe");
        if (step % 3 == 0) firearm._isAiming = false;
        else if (step % 3 == 1) player._handsController = otherFirearm;
        else player._handsController = null;
        translator.TranslateAxes(ref axes);
        Check(_angle, 10, "aim release, weapon replacement or empty hands between callbacks");
        _measuring = false;
    }

    private sealed class ZeroVector : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(OldRecoilShotEffect), "GetCameraRotationRecoil");

        [PatchPrefix, HarmonyPriority(Priority.Last - 10)]
        private static bool Prefix(ref Vector3 __result) { __result = Vector3.zero; return false; }
    }
}
