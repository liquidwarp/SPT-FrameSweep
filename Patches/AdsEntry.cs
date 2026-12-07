using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Comfort.Common;
using EFT;
using EFT.Animations;
using HarmonyLib;
using UnityEngine;

namespace Liquidwarp.FrameSweep.Patches;

internal static class AdsEntry
{
    private static readonly AccessTools.FieldRef<ProceduralWeaponAnimation, Player.ValueBlender> Blend =
        AccessTools.FieldRefAccess<ProceduralWeaponAnimation, Player.ValueBlender>("_aimSwayBlender");
    private static readonly AccessTools.FieldRef<ProceduralWeaponAnimation, Vector3> Direction =
        AccessTools.FieldRefAccess<ProceduralWeaponAnimation, Vector3>("_aimSwayDirection");

    private static bool IsLocalCamera(ProceduralWeaponAnimation pwa)
    {
        if (pwa.PointOfView != EPointOfView.FirstPerson) return false;
        var world = Singleton<GameWorld>.Instance;
        return world != null && world.MainPlayer != null && world.MainPlayer.ProceduralWeaponAnimation == pwa;
    }

    [HarmonyPatch]
    internal static class Camera
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ProceduralWeaponAnimation), nameof(ProceduralWeaponAnimation.LerpCamera));
            yield return AccessTools.Method(typeof(ProceduralWeaponAnimation), nameof(ProceduralWeaponAnimation.MountedWeaponCamera));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            var apply = AccessTools.Method(typeof(BetterSpring), nameof(BetterSpring.ApplyVelocity), new[] { typeof(Vector3) });
            var scale = AccessTools.Method(typeof(Vector3), "op_Multiply", new[] { typeof(Vector3), typeof(float) });
            var direction = AccessTools.Field(typeof(ProceduralWeaponAnimation), "_aimSwayDirection");
            // direction, blend weight, multiply, ApplyVelocity
            int i = PatchSite.One(code, original, c => c.LoadsField(direction), "entry sway direction") + 3;
            if (i >= code.Count || !code[i - 1].Calls(scale) || !code[i].Calls(apply))
                throw new InvalidOperationException($"Missing weighted entry impulse in {original}.");
            return PatchSite.ReplaceCall(code, i, RenderImpulse, new CodeInstruction(OpCodes.Ldarg_0));
        }
    }

    private static void RenderImpulse(BetterSpring spring, Vector3 impulse, ProceduralWeaponAnimation camera)
    {
        if (!Plugin.AdsOverswing.Value || !IsLocalCamera(camera))
        {
            spring.ApplyVelocity(impulse);
            return;
        }
        ApplySamples(spring, camera, Time.fixedTimeAsDouble, Time.timeAsDouble, includeEnd: true);
    }

    [HarmonyPatch]
    internal static class Effectors
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var strategy in new[] { typeof(FirstPersonStrategy), typeof(MountingStrategy), typeof(StationaryStrategy) })
                yield return AccessTools.DeclaredMethod(strategy, "ProcessEffectors");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            var process = AccessTools.Method(typeof(BetterSpring), nameof(BetterSpring.Process));
            int i = PatchSite.One(code, original, c => c.Calls(process), "sway spring tick");
            if (i < 2 || !code[i - 2].LoadsField(AccessTools.Field(typeof(PlayerSpring), nameof(PlayerSpring.SwaySpring))) ||
                code[i - 1].opcode != OpCodes.Ldarg_2)
                throw new InvalidOperationException($"Unexpected sway spring tick in {original}.");
            return PatchSite.ReplaceCall(code, i, ProcessSwaySpring,
                new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Ldarg_3), TickIndex(code, i, original));
        }

        // Reuse the local from the loop condition (tickIndex < nFixedFrames).
        private static CodeInstruction TickIndex(List<CodeInstruction> code, int springCall, MethodBase original)
        {
            int branch = code.FindIndex(springCall + 1, c => c.opcode == OpCodes.Blt || c.opcode == OpCodes.Blt_S);
            if (branch >= 2 && code[branch - 1].opcode == OpCodes.Ldarg_3 &&
                code[branch - 2].opcode.Name is "ldloc" or "ldloc.s" or "ldloc.0" or "ldloc.1" or "ldloc.2" or "ldloc.3")
                return code[branch - 2].Clone();
            throw new InvalidOperationException($"Missing fixed tick loop in {original}.");
        }
    }

    private static void ProcessSwaySpring(BetterSpring spring, float dt, ProceduralWeaponAnimation camera, int count, int index)
    {
        if (Plugin.AdsOverswing.Value && camera.IsAiming && camera.AimSwayStrength > 0f && IsLocalCamera(camera))
        {
            double end = Time.fixedTimeAsDouble - (count - index - 1) * (double)dt;
            ApplySamples(spring, camera, end - dt, end, includeEnd: false);
        }
        spring.Process(dt);
    }

    private static BetterSpring _sampledSpring;
    private static float _entryTime;
    private static int _entryFps;
    private static int _nextSample;

    private static void ApplySamples(BetterSpring spring, ProceduralWeaponAnimation camera, double start, double end, bool includeEnd)
    {
        var blend = Blend(camera);
        if (_sampledSpring != spring || _entryTime != blend._startTime)
        {
            _sampledSpring = spring;
            _entryTime = blend._startTime;
            // Keep this entry's sample indices on the same clock if F12 changes mid-fade.
            _entryFps = Plugin.ReferenceFps.Value;
            _nextSample = 0;
        }
        float weight = TakeWeight(ref _nextSample, start, end, includeEnd, _entryTime, blend._startValue, blend.Speed, _entryFps);
        if (weight > 0f) spring.ApplyVelocity(Direction(camera) * weight);
    }

    // Fixed ticks take samples strictly before the advance. A render takes samples through
    // its timestamp, including entry itself. Both paths share the cursor across callbacks.
    internal static float TakeWeight(ref int next, double start, double end, bool includeEnd, float entry, float startValue, float speed, float referenceFps)
    {
        if ((float)end < entry || (speed >= 0f && ((float)start - entry) * speed >= startValue)) return 0f;
        // Skip samples from before this update if the spring was inactive. Compare sample
        // timestamps at Unity's float precision so a coincident render follows the tick.
        double step = 1f / referenceFps;
        next = Math.Max(next, (int)Math.Floor((start - entry) / step));
        float weight = 0f;
        for (;; next++)
        {
            float due = (float)(entry + next * step);
            if (due > (float)end || (!includeEnd && due == (float)end)) break;
            if (due >= (float)start)
                weight += Mathf.Clamp01(startValue - next / referenceFps * speed);
        }
        return weight;
    }
}
