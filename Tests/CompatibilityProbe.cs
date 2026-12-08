// Test-only BepInEx plugin for a disposable 4.1 client. Never packaged with FrameSweep.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using BepInEx;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Animations;
using EFT.WeaponMounting;
using EFT.WeaponMountingStates;
using HarmonyLib;
using UnityEngine;

namespace Liquidwarp.FrameSweep.Tests
{
    [BepInPlugin("net.liquidwarp.framesweep.tests", "FrameSweep gameplay probe", "1.0.0")]
    [BepInDependency("net.liquidwarp.framesweep")]
    public sealed class CompatibilityProbe : BaseUnityPlugin
    {
        static readonly Harmony Fixture = new Harmony("net.liquidwarp.framesweep.tests.fixture");
        static Player owner;
        static MovementState state;
        static MovementContext context;
        static ProceduralWeaponAnimation camera;
        static bool blocked;

        void Awake()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-framesweep-compat-test") < 0) return;
            var report = new List<string>();
            try
            {
                Setup();
                TestTurning();
                TestSprint();
                TestCamera();
                report.Add("PASS  turn allowance, sprint curve, ADS sway and fix toggles");
                TestReferenceFps();
                report.Add("PASS  live F12 reference FPS changes across ADS entries");
            }
            catch (Exception e) { report.Add("FAIL  " + e); }
            finally
            {
                Fixture.UnpatchSelf();
                File.WriteAllLines(Path.Combine(BepInEx.Paths.GameRootPath, "framesweep-test.txt"), report.ToArray());
            }
        }

        static T Bare<T>() where T : class { return (T)FormatterServices.GetUninitializedObject(typeof(T)); }
        static void Put(object obj, string field, object value) { AccessTools.Field(obj.GetType(), field).SetValue(obj, value); }
        static void SetFix(string field, bool enabled)
        {
            ((ConfigEntry<bool>)AccessTools.Field(typeof(Plugin), field).GetValue(null)).Value = enabled;
        }
        static void Patch(Type target, string method, string prefix)
        {
            var patch = new HarmonyMethod(typeof(CompatibilityProbe), prefix);
            Fixture.Patch(AccessTools.Method(target, method), prefix: patch);
        }
        static void Check(float actual, float expected, string label)
        {
            if (float.IsNaN(actual) || Mathf.Abs(actual - expected) > 0.0001f)
                throw new Exception(label + " expected " + expected + ", got " + actual);
        }

        static void Setup()
        {
            var root = new GameObject("FrameSweep fixture");
            root.SetActive(false);
            owner = root.AddComponent<Player>();
            owner.IsYourPlayer = true;
            context = Bare<MovementContext>();
            Put(context, "_player", owner);
            owner.MovementContext = context;
            Put(owner, "GetSensitivity", new Func<float>(() => 1f));
            camera = root.AddComponent<ProceduralWeaponAnimation>();
            owner.ProceduralWeaponAnimation = camera;
            var world = root.AddComponent<ClientLocalGameWorld>();
            world.MainPlayer = owner;
            Singleton<GameWorld>.Create(world);
            camera.HandsContainer = root.AddComponent<PlayerSpring>();
            camera.HandsContainer.SwaySpring = new BetterSpring { _dampingRatio = 1f };
            camera.MotionReact = new MotionEffector();
            camera.SetStrategy(new FirstPersonStrategy());
            Put(camera, "_pointOfView", EPointOfView.FirstPerson);
            Put(camera, "_isAiming", true);
            Put(camera, "_aimSwayStrength", 2f);
            Put(camera, "_aimSwayDirection", Vector3.right);
            var blend = new Player.ValueBlender();
            blend.Value = 1f;
            blend.Speed = 0f;
            blend._startTime = Time.fixedTime - 0.106f;
            Put(camera, "_aimSwayBlender", blend);

            AppEnvironment.Config = new ApplicationConfig();
            var hard = ScriptableObject.CreateInstance<EFTHardSettings>();
            AccessTools.Field(typeof(EFTHardSettings), "_instance").SetValue(null, hard);
            hard.sprintSpeedInertiaCurve = new AnimationCurve(new Keyframe(0f, 0.8f), new Keyframe(3f, 0.4f), new Keyframe(100f, 0f));
            var globals = Bare<GlobalConfiguration>();
            globals.Stamina = Bare<GlobalConfiguration.StaminaParameters>();
            Singleton<GlobalConfiguration>.Create(globals);
            owner.Physical = Bare<PhysicalBase>();
            owner.Profile = Bare<Profile>();
            owner.Profile.Skills = Bare<SkillManager>();
            owner.Profile.Skills.Strength = Bare<Skill>();
            context._playerAnimator = Bare<PlayerAnimator>();
            context.StateSprintSpeedLimit = 1f;
            context._averageRotationX = new MovingAverage(4);
            context._yawLimit = new Vector2(-360, 360);

            // Keep the actual input translator, clamp, rotation setter, acceleration and spring.
            // Stub the UI, character animator and unrelated camera transforms in this scene.
            Patch(typeof(Player), "Look", "Skip");
            Patch(typeof(Player), "Move", "Skip");
            Patch(typeof(Player), "Rotate", "DriveRotate");
            Patch(typeof(Player), "SlowLean", "Skip");
            Patch(typeof(PlayerAnimator), "SetCharacterSprintSpeed", "Skip");
            var hands = camera.HandsContainer;
            var child = new GameObject("FrameSweep transforms").transform;
            child.SetParent(root.transform, false);
            hands.WeaponRoot = hands.WeaponRootAnim = hands.CameraTransform = hands.CameraAnimatedFP = hands.CameraAnimatedTP = child;
            hands.HandsPosition = new Spring();
            hands.HandsRotation = new Spring();
            hands.CameraPosition = new Spring();
            hands.CameraRotation = new Spring();
            camera.Mask = 0;
            camera.TurnAway = Bare<TurnAwayEffector>();
            camera.Shootingg = Bare<ShotEffector>();
            var recoil = Bare<OldRecoilShotEffect>();
            recoil.WeaponRecoil = new WeaponRecoil(false) { Values = new WeaponRecoilValue[0] };
            camera.Shootingg.CurrentRecoilEffect = recoil;
            Patch(typeof(ProceduralWeaponAnimation), "get_FarAimPlane", "Skip");
            Patch(typeof(ProceduralWeaponAnimation), "AddHandRecoilRotateToCamera", "Skip");
            Patch(typeof(OldRecoilShotEffect), "GetCameraRotationRecoil", "Skip");
            Patch(typeof(TurnAwayEffector), "Process", "Skip");
            Patch(typeof(OldRecoilShotEffect), "FixedUpdate", "Skip");
            foreach (var strategy in new[] { typeof(FirstPersonStrategy), typeof(MountingStrategy), typeof(StationaryStrategy) })
            {
                Patch(strategy, "ApplyTransformations", "Skip");
                Patch(strategy, "ApplyCameraTransformations", "Skip");
            }
        }

        static bool Skip() { return false; }
        static bool DriveRotate(Vector2 deltaRotation)
        {
            state.Rotate(deltaRotation);
            return false;
        }

        static void ResetTurnBudget(float allowance = 0.5f)
        {
            // Make duplicate callbacks deterministic even during the client's zero-delta startup frame.
            var type = typeof(Plugin).Assembly.GetType("Liquidwarp.FrameSweep.Patches.Turning", true);
            AccessTools.Field(type, "_frame").SetValue(null, Time.frameCount);
            AccessTools.Field(type, "_remaining").SetValue(null, allowance);
        }
        static float Swipe(float yaw, float pitch = 0f)
        {
            float start = context.Yaw;
            float[] axes = new float[7];
            axes[2] = yaw;
            axes[3] = pitch;
            new MoveInputTranslator(owner).TranslateAxes(ref axes);
            return Mathf.DeltaAngle(start, context.Yaw);
        }
        static void TestTurning()
        {
            state = new SprintPlayerState(context);
            state.RotationSpeedClamp = 10f;
            state.StateSensitivity = 1f;
            SetFix("SprintTurning", true);
            ResetTurnBudget();
            Check(Swipe(1), 1, "sub-cap sprint turn");
            Check(Swipe(20), 4, "remaining sprint turn allowance");
            Check(Swipe(20), 0, "exhausted sprint turn allowance");
            Check(state.RotationSpeedClamp, 10, "restored turn cap");
            ResetTurnBudget();
            Put(owner, "GetSensitivity", new Func<float>(() => { throw new InvalidOperationException("fixture sensitivity"); }));
            try { Swipe(20); throw new Exception("Expected sensitivity exception"); }
            catch (InvalidOperationException) { }
            finally { Put(owner, "GetSensitivity", new Func<float>(() => 1f)); }
            Check(state.RotationSpeedClamp, 10, "restored turn cap after exception");
            SetFix("SprintTurning", false);
            Check(Swipe(20), 10, "disabled sprint turn limit");
            SetFix("SprintTurning", true);
            var firearm = owner.gameObject.AddComponent<Player.FirearmController>();
            Put(firearm, "_isAiming", true);
            Put(firearm, "_aimingSens", 1f);
            Put(owner, "_handsController", firearm);
            state = new MovementState(context);
            state.RotationSpeedClamp = 5f;
            state.StateSensitivity = 1f;
            SetFix("AdsTurning", true);
            ResetTurnBudget();
            Check(Swipe(20), 2.5f, "ADS turn limit");
            SetFix("AdsTurning", false);
            Check(Swipe(20), 5, "disabled ADS turn limit");
            SetFix("AdsTurning", true);
            TestCollisionTurns();
            Put(owner, "_handsController", null);
        }

        static bool PredictOverlap(ref Vector3 __result)
        {
            __result = blocked ? Vector3.right : Vector3.zero;
            return false;
        }
        static bool HasGround(ref bool __result)
        {
            __result = true;
            return false;
        }
        static void TestCollisionTurns()
        {
            context._playerTransform = new BifacialTransform { Original = owner.gameObject.transform };
            context._pitchLimit = new Vector2(-90, 90);
            Patch(typeof(MovementContext), "RotationOverlapPrediction", "PredictOverlap");
            Patch(typeof(MovementContext), "HasGround", "HasGround");
            Patch(typeof(MovementContext), "UpdateAnimatorRotationParameters", "Skip");
            Singleton<GlobalConfiguration>.Instance.MountingSettings = new GlobalConfiguration.MountingGlobalSettings();
            var mounted = new IdleWeaponMountingState(context, owner);
            mounted._mountingPointData = new PlayerMountingPointData {
                MountPointData = new MountPointData(Vector3.zero, Vector3.forward, EMountSideDirection.Right)
            };
            mounted.float_4 = 1f;   // Approach complete.
            mounted.float_11 = 30f; // Allow yaw so the overlap check runs.
            foreach (var target in new MovementState[] { new PronePlayerState(context), new ProneMovePlayerState(context), mounted })
            {
                state = target;
                state.RotationSpeedClamp = 5f;
                state.StateSensitivity = 1f;
                foreach (var input in new[] { new Vector2(5, 0), new Vector2(4, 3) })
                {
                    foreach (bool collision in new[] { true, false })
                    {
                        blocked = collision;
                        mounted.float_10 = 0f;
                        context.Rotation = Vector2.zero;
                        ResetTurnBudget(1f);
                        string label = state.GetType().Name + " " + input + " blocked=" + blocked;
                        Check(Swipe(input.x, input.y), blocked ? 0 : input.x, label + " yaw");
                        Check(context.Pitch, input.y, label + " pitch");
                        Swipe(0, 5);
                        Check(context.Pitch, blocked ? 5 : input.y, label + " second input");
                    }
                }
                // An unclamped or disabled turn must never credit an unspent allowance.
                blocked = true;
                mounted.float_10 = 0f;
                context.Rotation = Vector2.zero;
                ResetTurnBudget(0f);
                state.Rotate(Vector2.right * 5f, true);
                SetFix("AdsTurning", false);
                Swipe(5);
                SetFix("AdsTurning", true);
                Swipe(0, 5);
                Check(context.Pitch, 0, state.GetType().Name + " bypassed turns");
            }
        }

        static void TestSprint()
        {
            context.Rotation = Vector2.zero;
            context._averageRotationX = new MovingAverage(4);
            context._averageRotationX.SetAll(4);
            context.Rotation = Vector2.zero;
            foreach (bool enabled in new[] { true, false, true })
            {
                SetFix("SprintSpeed", enabled);
                Put(context, "_sprintSpeed", 20f);
                context.SprintAcceleration(0.01f);
                Check(context.SprintSpeed, enabled ? 0.8f : 0.4f, "sprint curve input");
                Check((float)context._averageRotationX.Average, 3, "stock yaw average");
            }
            var physical = owner.Physical;
            owner.Physical = null;
            try { context.SprintAcceleration(0.01f); throw new Exception("Expected acceleration exception"); }
            catch (NullReferenceException) { }
            finally { owner.Physical = physical; }
            Check((float)context._averageRotationX.Average, 3, "exception restored stock average");

            context.Rotation = new Vector2(359, 0);
            context._averageRotationX = new MovingAverage(60);
            context.Rotation = new Vector2(359, 0);
            var inertia = typeof(Plugin).Assembly.GetType("Liquidwarp.FrameSweep.Patches.SprintInertia", true);
            var history = AccessTools.Field(inertia, "_history").GetValue(null);
            var record = AccessTools.Method(history.GetType(), "Record");
            var average = AccessTools.Property(history.GetType(), "Average");
            // Supply a nonzero interval even when the Unity startup frame has zero delta time.
            record.Invoke(history, new object[] { Time.frameCount - 1, 1f / 60, 0d, 60 });
            record.Invoke(history, new object[] { Time.frameCount, 1f / 60, 0d, 60 });
            context.Rotation = new Vector2(361, 0);
            context.Rotation = new Vector2(362, 0);
            context.Rotation = new Vector2(362, 0);
            Check((float)(double)average.GetValue(history) * 60, 3, "absolute approach headings");
            new MovementState(context).Rotate(new Vector2(360, 0), true);
            Check((float)(double)average.GetValue(history) * 60, 363, "relative full turn across the same seam");
        }

        static void TestReferenceFps()
        {
            var plugin = BepInEx.Bootstrap.Chainloader.PluginInfos["net.liquidwarp.framesweep"].Instance;
            var fps = (ConfigEntry<int>)plugin.Config["Tuning", "Reference FPS"];
            Check(fps.Value, 60, "default reference FPS");
            var blend = (Player.ValueBlender)AccessTools.Field(typeof(ProceduralWeaponAnimation), "_aimSwayBlender").GetValue(camera);
            var spring = camera.HandsContainer.SwaySpring = new BetterSpring { _dampingRatio = 1f };
            try
            {
                fps.Value = 29;
                Check(fps.Value, 30, "minimum reference FPS");
                blend._startTime = Time.fixedTime - 0.106f;
                camera.ProcessEffectors(2f / 60, 2, Vector3.zero, Vector3.zero);
                Check(spring._pVel.x, 1, "entry at 30 FPS");
                fps.Value = 145;
                Check(fps.Value, 144, "maximum reference FPS");
                camera.ProcessEffectors(2f / 60, 2, Vector3.zero, Vector3.zero);
                Check(spring._pVel.x, 1, "editing reference FPS during the same entry");
                blend._startTime = Time.fixedTime - 0.109f;
                spring._pVel = Vector3.zero;
                camera.ProcessEffectors(2f / 60, 2, Vector3.zero, Vector3.zero);
                Check(spring._pVel.x, 5, "next entry at 144 FPS");
            }
            finally { fps.Value = 60; }
        }

        static void TestCamera()
        {
            var blend = (Player.ValueBlender)AccessTools.Field(typeof(ProceduralWeaponAnimation), "_aimSwayBlender").GetValue(camera);
            BetterSpring spring;
            foreach (bool enabled in new[] { true, false, true })
            {
                SetFix("AdsOverswing", enabled);
                spring = camera.HandsContainer.SwaySpring = new BetterSpring { _dampingRatio = 1f };
                blend.Value = 1f;
                camera.MountedWeaponCamera(1f / 60);
                Check(spring._pVel.x, 1, "mounted camera delivers entry on render");
                camera.LerpCamera(1f / 60);
                Check(spring._pVel.x, enabled ? 1 : 2, "camera callbacks share the same reference sample");
                foreach (var strategy in new IProceduralAnimationStrategy[] {
                    new FirstPersonStrategy(), new MountingStrategy(), new StationaryStrategy() })
                {
                    camera.SetStrategy(strategy);
                    spring = camera.HandsContainer.SwaySpring = new BetterSpring { _dampingRatio = 1f };
                    blend._startTime = Time.fixedTime - 0.106f;
                    camera.ProcessEffectors(2f / 60, 2, Vector3.zero, Vector3.zero);
                    Check(spring._pVel.x, enabled ? 2 : 0, "two matching fixed ticks in " + strategy.GetType().Name);
                    spring.Process(1f / 60);
                    Check(spring._pVel.x, enabled ? 2 : 0, "spring outside effector scope");
                }
            }
            camera.SetStrategy(new FirstPersonStrategy());
            spring = camera.HandsContainer.SwaySpring = new BetterSpring { _dampingRatio = 1f };
            blend.Value = 1f;
            camera.LerpCamera(1f / 60);
            Put(camera, "_isAiming", false);
            camera.ProcessEffectors(1f / 60, 1, Vector3.zero, Vector3.zero);
            Check(spring.Value.x, 1f / 60, "rendered ADS tap survives release before the next tick");
            Put(camera, "_isAiming", true);
        }
    }
}
