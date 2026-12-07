using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Liquidwarp.FrameSweep.Patches;

internal static class PatchSite
{
    internal static int One(List<CodeInstruction> code, MethodBase target, Predicate<CodeInstruction> match, string name)
    {
        int index = code.FindIndex(match);
        if (index < 0 || code.FindIndex(index + 1, match) >= 0)
            throw new InvalidOperationException($"Expected one {name} in {target.DeclaringType}.{target.Name}.");
        return index;
    }

    internal static List<CodeInstruction> ReplaceCall(List<CodeInstruction> code, MethodBase original,
        MethodInfo from, Delegate to, params CodeInstruction[] arguments)
    {
        int index = One(code, original, c => c.Calls(from), from.Name);
        return ReplaceCall(code, index, to, arguments);
    }

    // A branch to the original call must also push the new arguments.
    internal static List<CodeInstruction> ReplaceCall(List<CodeInstruction> code, int index, Delegate replacement, params CodeInstruction[] arguments)
    {
        var call = code[index];
        if (arguments.Length > 0)
        {
            call.MoveLabelsTo(arguments[0]);
            for (int i = call.blocks.Count - 1; i >= 0; i--)
            {
                if (call.blocks[i].blockType == ExceptionBlockType.EndExceptionBlock) continue;
                arguments[0].blocks.Insert(0, call.blocks[i]);
                call.blocks.RemoveAt(i);
            }
            code.InsertRange(index, arguments);
        }
        call.opcode = OpCodes.Call;
        call.operand = replacement.Method;
        return code;
    }
}
