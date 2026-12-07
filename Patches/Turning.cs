using System;
using System.Collections.Generic;
using System.Reflection;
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

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            PatchSite.ReplaceCall(code, original,
                AccessTools.Method(typeof(MovementState), nameof(MovementState.ClampRotation)), ClampMouseInput);
            // These Rotate implementations all write Rotation += deltaRotation.
            return PatchSite.ReplaceCall(code, original,
                AccessTools.PropertySetter(typeof(MovementContext), nameof(MovementContext.Rotation)), SprintInertia.SetRelativeRotation);
        }
    }

    private static Vector3 ClampMouseInput(MovementState state, Vector3 delta)
    {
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
            return accepted;
        }
        finally { state.RotationSpeedClamp = cap; }
    }

    internal static float RemainingAllowance(float remaining, float acceptedDegrees, float liveCap) =>
        Mathf.Max(0f, remaining - acceptedDegrees / liveCap);
}
