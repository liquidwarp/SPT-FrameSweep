using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using EFT;
using EFT.Animations;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace Liquidwarp.FrameSweep.Tests;

// Run the actual fixed-loop and render callers on successive Unity frames.
// The oracle uses the observed Unity clock at each requested frame rate.
public sealed class FrameReplay(IntPtr pointer) : MonoBehaviour(pointer)
{
    // Start sets up the fixture before enabling Update and FixedUpdate.
    private static ProceduralWeaponAnimation camera = null!;
    private static Player player = null!;
    private static string report = null!;
    private static MoveInputTranslator input = null!;
    private static Il2CppStructArray<float> axes = null!;
    private static Player.FirearmController firearm = null!, otherFirearm = null!;
    // Step zero creates all three springs before processing or comparing any samples.
    private static BetterSpring expected = null!, actual = null!, stock = null!;
    private static readonly float[] TickPosition = new float[64], TickVelocity = new float[64];
    private static int observed;
    private static bool comparing;
    private static string? tickError;
    private static float stockPeak, stockDifference;
    private static readonly int[] Rates = { 30, 60, 120, 0 };
    private const float FixedStep = 1f / 120;
    private const float ReferenceStep = 1f / 60;
    private const float FadeSpeed = 5f;
    // Below 1% of the fixture's 0.12-unit peak; allow for nominal 60 FPS frame pacing.
    private const float StockDisplacementTolerance = 0.001f;
    private static int schedule, step, ticks, nextSample, maxBatch;
    private static float entry, peak;
    private static bool active;

    internal static void Start(ProceduralWeaponAnimation animation, Player owner, string path)
    {
        camera = animation;
        player = owner;
        input = new MoveInputTranslator(player);
        axes = new Il2CppStructArray<float>(7);
        firearm = player.HandsController.Cast<Player.FirearmController>();
        otherFirearm = player.gameObject.AddComponent<Player.FirearmController>();
        otherFirearm._isAiming = false;
        NativeProbe.PrepareFrameSwipes(player.MovementContext);
        report = path;
        camera._strategy = new FirstPersonStrategy();
        new SpringAdvance().Enable();
        Time.fixedDeltaTime = FixedStep;
        step = -2;
        PaceNextFrame();
        active = true;
    }

    private static void PaceNextFrame()
    {
        int rate = Rates[schedule];
        Application.targetFrameRate = rate != 0 ? rate : ((step & 1) == 0 ? 120 : 30);
    }

    private sealed class SpringAdvance : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BetterSpring), nameof(BetterSpring.Process));

        [PatchPostfix]
        private static void AfterAdvance(BetterSpring __instance)
        {
            if (!comparing || __instance.Pointer != actual.Pointer) return;
            if (observed >= TickPosition.Length || !(Math.Abs(__instance.Value.x - TickPosition[observed]) < 0.0001f &&
                Math.Abs(__instance._pVel.x - TickVelocity[observed]) < 0.0001f))
                tickError = $"Unexpected spring state after advance {observed} on frame {step}";
            observed++;
        }
    }

    public void FixedUpdate() { if (active) ticks++; }

    public void Update()
    {
        if (!active) return;
        try
        {
            int count = ticks;
            ticks = 0;
            if (schedule == Rates.Length)
            {
                float gap = Time.time - Time.fixedTime;
                if (gap < 0.004f) return;
                CheckFadeEndingBeforeRender(Math.Min(gap, ReferenceStep));
                active = false;
                File.AppendAllText(report, "PASS fade ending between fixed and render, both cameras\nCOMPLETE\n");
                return;
            }
            if (++step < 0) { PaceNextFrame(); return; }
            if (step == 0)
            {
                actual = Spring();
                stock = Spring();
                expected = Spring();
                camera.HandsContainer.SwaySpring = actual;
                camera._aimSwayBlender.Speed = FadeSpeed;
                camera.IsAiming = true;
                entry = camera._aimSwayBlender._startTime;
                nextSample = maxBatch = 0;
                stockDifference = stockPeak = peak = 0;
                count = 0;
            }
            NativeProbe.FrameSwipe(player, input, ref axes, firearm, otherFirearm, step);
            double fixedEnd = Time.fixedTimeAsDouble;
            maxBatch = Math.Max(maxBatch, count);
            for (int tick = 0; tick < count; tick++)
            {
                float end = (float)(fixedEnd - (count - 1 - tick) * (double)FixedStep);
                Deliver(end, false);
                expected.Process(FixedStep);
                TickPosition[tick] = expected.Value.x;
                TickVelocity[tick] = expected._pVel.x;
            }
            observed = 0;
            comparing = true;
            if (count > 0) camera.ProcessEffectors(count * FixedStep, count, Vector3.zero, Vector3.zero);
            comparing = false;
            if (observed != count || tickError != null)
                throw new Exception(tickError ?? $"Expected {count} spring advances, saw {observed}");
            CheckSpring("fixed batch");
            Deliver(Time.time, true);
            camera.LerpCamera(Time.deltaTime);
            CheckSpring("render");
            peak = Math.Max(peak, actual.Value.x);
            if (Rates[schedule] == 60)
            {
                // Replay the same timestamps into a second spring using EFT's
                // own fixed advances and stock camera impulse at reference FPS.
                NativeProbe.Set("AdsOverswing", false);
                camera.HandsContainer.SwaySpring = stock;
                if (count > 0) camera.ProcessEffectors(count * FixedStep, count, Vector3.zero, Vector3.zero);
                camera.LerpCamera(Time.deltaTime);
                camera.HandsContainer.SwaySpring = actual;
                NativeProbe.Set("AdsOverswing", true);
                stockPeak = Math.Max(stockPeak, stock.Value.x);
                stockDifference = Math.Max(stockDifference, Math.Abs(stock.Value.x - actual.Value.x));
            }
            if (Time.time - entry >= 1.25f)
            {
                if (peak <= 0.01f || Math.Abs(actual.Value.x) > 0.001f ||
                    ((schedule == 0 || schedule == 3) && maxBatch < 4))
                    throw new Exception($"Unexercised fade: peak={peak}, end={actual.Value.x}, max ticks={maxBatch}");
                if (Rates[schedule] == 60)
                {
                    if (!(stockDifference <= StockDisplacementTolerance))
                        throw new Exception($"60 FPS stock displacement difference {stockDifference} exceeds {StockDisplacementTolerance}");
                    File.AppendAllText(report, $"Reference-rate stock peak={stockPeak:F5}, maximum displacement difference={stockDifference:F5}\n");
                }
                string rate = Rates[schedule] == 0 ? "alternating 120/30" : Rates[schedule].ToString();
                File.AppendAllText(report, $"PASS {rate} FPS fade and firearm swipes; {step+1} frames, max ticks={maxBatch}, peak={peak:F5}\n");
                if (++schedule == Rates.Length)
                {
                    Time.fixedDeltaTime = 4 * ReferenceStep;
                    Application.targetFrameRate = 120;
                    return;
                }
                step = -2;
            }
            PaceNextFrame();
        }
        catch (Exception ex)
        {
            active = false;
            File.AppendAllText(report, "FAIL " + ex + "\n");
        }
    }

    private static void CheckFadeEndingBeforeRender(float gap)
    {
        bool baseline = Array.IndexOf(Environment.GetCommandLineArgs(), "-framesweep-baseline") >= 0;
        foreach (Action<float> render in new Action<float>[] { camera.LerpCamera, camera.MountedWeaponCamera })
        {
            camera.IsAiming = true;
            var spring = new BetterSpring { _dampingRatio = 1 };
            camera.HandsContainer.SwaySpring = spring;
            var blend = camera._aimSwayBlender;
            blend._startTime = Time.time + ReferenceStep;
            render(Time.deltaTime);
            NativeProbe.Check(spring._pVel.x, 0, "no sample before entry");
            // Sample zero precedes the latest fixed tick. Sample one falls a
            // quarter of the way into the gap, and the blend expires before render.
            blend._startTime = Time.fixedTime - ReferenceStep + gap / 4;
            blend.Speed = 1 / (ReferenceStep + gap / 2);
            NativeProbe.Check(blend.Value, 0, "render-time blend has expired");
            float impulse = baseline ? 0 : 1 - ReferenceStep * blend.Speed;
            NativeProbe.Set("AdsOverswing", false);
            render(Time.deltaTime);
            NativeProbe.Check(spring._pVel.x, 0, "expired stock blend");
            NativeProbe.Set("AdsOverswing", true);
            camera.BlindfireBlender.Target = 1;
            render(Time.deltaTime);
            NativeProbe.Check(spring._pVel.x, 0, "blindfire blocks the pending render sample");
            camera.BlindfireBlender.Target = 0;
            render(Time.deltaTime);
            NativeProbe.Check(spring._pVel.x, impulse, "last sample before release: " + render.Method.Name);
            render(Time.deltaTime);
            camera.IsAiming = false;
            NativeProbe.Check(spring._pVel.x, impulse, "one final impulse across repeated renders and release");
        }
    }

    private static BetterSpring Spring()
    {
        var spring = new BetterSpring { _angularFrequency = 15, _dampingRatio = 1 };
        spring.Cache();
        return spring;
    }

    private static void Deliver(float through, bool inclusive)
    {
        while (nextSample * ReferenceStep * FadeSpeed < 1)
        {
            float due = (float)(entry + nextSample * (double)ReferenceStep);
            if (due > through || (!inclusive && due == through)) break;
            expected.ApplyVelocity(Vector3.right * (1 - nextSample / 60f * FadeSpeed));
            nextSample++;
        }
    }

    private static void CheckSpring(string phase)
    {
        if (!(Math.Abs(actual.Value.x - expected.Value.x) < 0.0001f &&
              Math.Abs(actual._pVel.x - expected._pVel.x) < 0.0001f))
            throw new Exception($"{phase} at {Rates[schedule]} FPS frame {step}, t={Time.time-entry}: " +
                $"position {actual.Value.x}/{expected.Value.x}, velocity {actual._pVel.x}/{expected._pVel.x}");
    }
}
