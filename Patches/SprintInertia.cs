using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace Liquidwarp.FrameSweep.Patches;

internal static class SprintInertia
{
    private static readonly AccessTools.FieldRef<MovementContext, Player> Owner =
        AccessTools.FieldRefAccess<MovementContext, Player>("_player");
    private static MovingAverage _stock;
    private static TurnHistory _history;
    [ThreadStatic] private static MovementContext _relativeWriter;

    internal static void SetRelativeRotation(MovementContext context, Vector2 requested)
    {
        var previous = _relativeWriter;
        _relativeWriter = context;
        try { context.Rotation = requested; }
        finally { _relativeWriter = previous; }
    }

    [HarmonyPatch(typeof(MovementContext), nameof(MovementContext.Rotation), MethodType.Setter)]
    internal static class Rotation
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            => PatchSite.ReplaceCall(new List<CodeInstruction>(instructions), original,
                AccessTools.Method(typeof(MovingAverage), nameof(MovingAverage.AddValue)), RecordYaw,
                new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1));
    }

    private static void RecordYaw(MovingAverage stock, double yaw, MovementContext context, Vector2 requested)
    {
        stock.AddValue(yaw);
        if (!Owner(context).IsYourPlayer) return;
        if (stock != _stock)
        {
            _stock = stock;
            _history = new TurnHistory(stock.BufferSize);
        }
        Vector2 limits = context.YawLimit;
        if (limits.y - limits.x < 360f)
        {
            if (yaw != 0) yaw = LimitedYaw(yaw, context.PreviousYaw, limits);
        }
        else
        {
            yaw = AcceptedYaw(yaw, requested.x, _relativeWriter == context);
        }
        _history.Record(Time.frameCount, Time.deltaTime, yaw, Plugin.ReferenceFps.Value);
    }

    // Express both orientations on the allowed arc. EFT can return 355 or -5
    // for the same endpoint, even when the requested coordinate never wrapped.
    internal static double LimitedYaw(double delta, float previous, Vector2 limits)
    {
        float middle = (limits.x + limits.y) * 0.5f;
        return Mathf.DeltaAngle(middle, previous + (float)delta) - Mathf.DeltaAngle(middle, previous);
    }

    // ClampAngle360Sensitive shifts the requested coordinate once before applying yaw limits.
    // Undo that coordinate shift only. A real swipe can cover more than 180 degrees.
    internal static double AcceptedYaw(double delta, float requested, bool relative)
    {
        if (!relative) return Mathf.DeltaAngle(0f, (float)delta);
        if (requested > 360f) return delta + 360;
        if (requested < -360f) return delta - 360;
        return delta;
    }

    [HarmonyPatch(typeof(MovementContext), nameof(MovementContext.SprintAcceleration))]
    internal static class CurveInput
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            var average = AccessTools.PropertyGetter(typeof(MovingAverage), nameof(MovingAverage.Average));
            int i = PatchSite.One(code, original, c => c.Calls(average), "sprint curve average");
            if (i == 0 || !code[i - 1].LoadsField(AccessTools.Field(typeof(MovementContext), "_averageRotationX")))
                throw new System.InvalidOperationException("Unexpected sprint curve input.");
            return PatchSite.ReplaceCall(code, i, CurveAverage);
        }
    }

    private static double CurveAverage(MovingAverage stock) =>
        stock == _stock && _history != null && Plugin.SprintSpeed.Value ? _history.Average : stock.Average;
}
