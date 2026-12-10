using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace BaroTurbo;

internal static class IlMatchHelpers
{
    internal static bool IsBrfalse(OpCode op) =>
        op == OpCodes.Brfalse || op == OpCodes.Brfalse_S;

    internal static bool IsBrtrue(OpCode op) =>
        op == OpCodes.Brtrue || op == OpCodes.Brtrue_S;

    internal static bool IsLdloc(OpCode op) =>
        op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3 ||
        op == OpCodes.Ldloc_S || op == OpCodes.Ldloc;

    internal static bool IsStloc(OpCode op) =>
        op == OpCodes.Stloc_0 || op == OpCodes.Stloc_1 || op == OpCodes.Stloc_2 || op == OpCodes.Stloc_3 ||
        op == OpCodes.Stloc_S || op == OpCodes.Stloc;

    internal static bool IsLdloca(OpCode op) =>
        op == OpCodes.Ldloca || op == OpCodes.Ldloca_S;

    internal static bool IsCallTo(CodeInstruction instr, MethodBase target) =>
        (instr.opcode == OpCodes.Call || instr.opcode == OpCodes.Callvirt) &&
        ReferenceEquals(instr.operand, target);
}
