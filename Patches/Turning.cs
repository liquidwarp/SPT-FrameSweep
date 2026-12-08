using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using EFT;
using EFT.WeaponMountingStates;
using HarmonyLib;
using UnityEngine;

namespace Liquidwarp.FrameSweep.Patches;

internal static class Turning
{
    [ThreadStatic] private static Player _mouseOwner;
    private static int _frame = -1;
    private static float _remaining;

    [HarmonyPatch(typeof(MoveInputTranslator), nameof(MoveInputTranslator.TranslateAxes))]
    internal static class Input
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            => PatchSite.ReplaceCall(new List<CodeInstruction>(instructions), original,
                AccessTools.Method(typeof(Player), nameof(Player.Rotate), new[] { typeof(Vector2), typeof(bool) }), MouseRotate);
    }

    private static void MouseRotate(Player player, Vector2 delta, bool ignoreClamp)
    {
        var previous = _mouseOwner;
        _mouseOwner = player.IsYourPlayer ? player : null;
        try { player.Rotate(delta, ignoreClamp); }
        finally { _mouseOwner = previous; }
    }

    [HarmonyPatch]
    internal static class ClampCallers
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var type in new[] { typeof(MovementState), typeof(PronePlayerState), typeof(ProneMovePlayerState),
                                         typeof(RollPlayerState), typeof(IdleWeaponMountingState) })
                yield return AccessTools.DeclaredMethod(type, nameof(MovementState.Rotate));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var clamp = AccessTools.Method(typeof(MovementState), nameof(MovementState.ClampRotation));
            var chargedCap = generator.DeclareLocal(typeof(float));
            PatchSite.ReplaceCall(code, original, clamp, ClampMouseInput, new CodeInstruction(OpCodes.Ldloca, chargedCap));
            var type = original.DeclaringType;
            if (type == typeof(PronePlayerState) || type == typeof(ProneMovePlayerState) || type == typeof(IdleWeaponMountingState))
            {
                // These states reject yaw by writing deltaRotation.x = 0 after the clamp.
                var yaw = AccessTools.Field(typeof(Vector2), nameof(Vector2.x));
                int i = PatchSite.One(code, original, c => c.StoresField(yaw), "collision yaw rejection");
                if (i < 2 || !code[i - 2].IsLdarga(1) || !code[i - 1].LoadsConstant(0f))
                    throw new InvalidOperationException($"Unexpected collision yaw rejection in {original}.");
                PatchSite.ReplaceCall(code, i, RejectYaw, new CodeInstruction(OpCodes.Ldloc, chargedCap));
            }
            // These Rotate implementations all write Rotation += deltaRotation.
            return PatchSite.ReplaceCall(code, original,
                AccessTools.PropertySetter(typeof(MovementContext), nameof(MovementContext.Rotation)), SprintInertia.SetRelativeRotation);
        }
    }

    private static Vector3 ClampMouseInput(MovementState state, Vector3 delta, out float chargedCap)
    {
        chargedCap = 0f;
        float cap = state.RotationSpeedClamp;
        if (cap <= 0f || _mouseOwner == null || _mouseOwner.MovementContext != state.MovementContext)
            return state.ClampRotation(delta);
        bool sprint = Plugin.SprintTurning.Value && (state is SprintPlayerState || state is SprintToIdleTransitionState);
        if (!sprint && !(Plugin.AdsTurning.Value && _mouseOwner.HandsController is Player.FirearmController gun && gun.IsAiming))
            return state.ClampRotation(delta);
        if (_frame != Time.frameCount)
        {
            _frame = Time.frameCount;
            _remaining = Plugin.ReferenceFps.Value * Time.deltaTime;
        }
        state.RotationSpeedClamp = cap * _remaining;
        try
        {
            var accepted = state.ClampRotation(delta);
            _remaining = RemainingAllowance(_remaining, accepted.magnitude, cap);
            chargedCap = cap;
            return accepted;
        }
        finally { state.RotationSpeedClamp = cap; }
    }

    private static void RejectYaw(ref Vector2 delta, float yaw, float chargedCap)
    {
        // The clamp charged the diagonal. Once EFT discards yaw, only pitch costs allowance.
        if (chargedCap > 0f)
            _remaining += (delta.magnitude - Mathf.Abs(delta.y)) / chargedCap;
        delta.x = yaw;
    }

    internal static float RemainingAllowance(float remaining, float acceptedDegrees, float liveCap) =>
        Mathf.Max(0f, remaining - acceptedDegrees / liveCap);
}
