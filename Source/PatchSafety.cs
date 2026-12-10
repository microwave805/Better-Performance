using System;
using System.Reflection;
using HarmonyLib;

namespace BaroTurbo;

[Flags]
internal enum PatchAllow : byte
{
    None = 0,
    LuaCs = 1 << 0,
    SoundproofWalls = 1 << 1,
    BaroTurboTranspilers = 1 << 2,
    RadioSelfLight = 1 << 3,
    NeurotraumaController = 1 << 4,
    NeurotraumaProstheticSlot = 1 << 5,
    DhdSpriteStatesPostfix = 1 << 6,
}

internal static class PatchSafety
{
    internal const string LuaCsEventsOwner = "LuaCsForBarotrauma.Events";
    internal const string SoundproofWallsOwner = "plag.barotrauma.soundproofwalls";
    internal const string RadioSelfOwner = "radiopickup.client";
    internal const string NeurotraumaOwner = "Neurotrauma";

    internal static bool HasOnlyKnownPatches(MethodBase? method, PatchAllow allow = PatchAllow.None)
    {
        return HasOnlyKnownPatchesCore(method, allow, out _, out _, out _);
    }

    internal static bool HasOnlyKnownPatches(
        MethodBase? method,
        PatchAllow allow,
        out bool hasSpw,
        out Assembly? spwAssembly)
    {
        return HasOnlyKnownPatchesCore(method, allow, out hasSpw, out spwAssembly, out _);
    }

    internal static bool HasOnlyKnownPatches(
        MethodBase? method,
        PatchAllow allow,
        out string? blockingOwner)
    {
        return HasOnlyKnownPatchesCore(method, allow, out _, out _, out blockingOwner);
    }

    private static bool HasOnlyKnownPatchesCore(
        MethodBase? method,
        PatchAllow allow,
        out bool hasSpw,
        out Assembly? spwAssembly,
        out string? blockingOwner)
    {
        hasSpw = false;
        spwAssembly = null;
        blockingOwner = null;
        if (method == null)
        {
            blockingOwner = "missing";
            return false;
        }

        Patches? info = Harmony.GetPatchInfo(method);
        if (info == null) { return true; }
        if (info.ILManipulators.Count > 0)
        {
            blockingOwner = "ilmanipulator:" + info.ILManipulators[0].owner;
            return false;
        }

        bool allowRadio = (allow & PatchAllow.RadioSelfLight) != 0 && ThirdPartyModFingerprintGuard.Enabled;
        for (int i = 0; i < info.Finalizers.Count; i++)
        {
            Patch f = info.Finalizers[i];
            if (allowRadio &&
                f.owner == RadioSelfOwner &&
                f.PatchMethod?.Name == "LightFinalizer" &&
                f.PatchMethod.DeclaringType?.FullName == "RadioPickupMod.RadioEvents" &&
                ThirdPartyModFingerprintGuard.VerifyCSharpMethod("PatchSafety::RadioSelf.LightFinalizer", f.PatchMethod))
            {
                continue;
            }
            blockingOwner = "finalizer:" + f.owner;
            return false;
        }

        bool allowBtTranspilers = (allow & PatchAllow.BaroTurboTranspilers) != 0;
        for (int i = 0; i < info.Transpilers.Count; i++)
        {
            Patch t = info.Transpilers[i];
            if (!allowBtTranspilers ||
                !t.owner.StartsWith("BaroTurbo.", StringComparison.Ordinal))
            {
                blockingOwner = "transpiler:" + t.owner;
                return false;
            }
        }

        if (!CheckPatchList(info.Prefixes, allow, isPrefix: true, ref hasSpw, ref spwAssembly, out blockingOwner)) { return false; }
        if (!CheckPatchList(info.Postfixes, allow, isPrefix: false, ref hasSpw, ref spwAssembly, out blockingOwner)) { return false; }
        return true;
    }

    private static bool CheckPatchList(
        System.Collections.ObjectModel.ReadOnlyCollection<Patch> list,
        PatchAllow allow,
        bool isPrefix,
        ref bool hasSpw,
        ref Assembly? spwAssembly,
        out string? blockingOwner)
    {
        blockingOwner = null;
        bool allowLuaCs = (allow & PatchAllow.LuaCs) != 0;
        bool thirdPartyEnabled = ThirdPartyModFingerprintGuard.Enabled;
        bool allowSpw = (allow & PatchAllow.SoundproofWalls) != 0 && thirdPartyEnabled;
        bool allowRadio = (allow & PatchAllow.RadioSelfLight) != 0 && thirdPartyEnabled;
        bool allowNtCtrl = (allow & PatchAllow.NeurotraumaController) != 0 && thirdPartyEnabled;
        bool allowNtProsthetic = (allow & PatchAllow.NeurotraumaProstheticSlot) != 0 && thirdPartyEnabled;
        bool allowDhdSpriteStates = (allow & PatchAllow.DhdSpriteStatesPostfix) != 0 && thirdPartyEnabled;

        for (int i = 0; i < list.Count; i++)
        {
            Patch p = list[i];
            string owner = p.owner;
            if (owner.StartsWith("BaroTurbo.", StringComparison.Ordinal)) { continue; }
            if (allowLuaCs && owner == LuaCsEventsOwner) { continue; }
            if (allowSpw && owner == SoundproofWallsOwner && p.PatchMethod != null)
            {
                string spwKey = $"PatchSafety::SoundproofWalls.{p.PatchMethod.DeclaringType?.Name}.{p.PatchMethod.Name}";
                if (ThirdPartyModFingerprintGuard.VerifyCSharpMethod(spwKey, p.PatchMethod))
                {
                    hasSpw = true;
                    spwAssembly ??= p.PatchMethod.DeclaringType?.Assembly;
                    continue;
                }
            }
            if (allowRadio && isPrefix &&
                owner == RadioSelfOwner &&
                p.PatchMethod?.Name == "LightPrefix" &&
                p.PatchMethod.DeclaringType?.FullName == "RadioPickupMod.RadioEvents" &&
                ThirdPartyModFingerprintGuard.VerifyCSharpMethod("PatchSafety::RadioSelf.LightPrefix", p.PatchMethod))
            {
                continue;
            }
            if (allowNtCtrl && owner == NeurotraumaOwner && p.PatchMethod != null)
            {
                string name = p.PatchMethod.Name;
                if ((isPrefix && name == "SurgeryTableController_Update_Prefix" &&
                     ThirdPartyModFingerprintGuard.VerifyCSharpMethod("PatchSafety::Neurotrauma.SurgeryTableController_Update_Prefix", p.PatchMethod)) ||
                    (!isPrefix && name == "SurgeryTableController_Update_Postfix" &&
                     ThirdPartyModFingerprintGuard.VerifyCSharpMethod("PatchSafety::Neurotrauma.SurgeryTableController_Update_Postfix", p.PatchMethod)))
                {
                    continue;
                }
            }
            if (allowNtProsthetic && !isPrefix &&
                owner == NeurotraumaOwner &&
                p.PatchMethod?.Name == "DrawSlot_Postfix" &&
                (p.PatchMethod.DeclaringType?.FullName == "Neurotrauma.ProstheticSlotPatch" ||
                 p.PatchMethod.DeclaringType?.Name == "ProstheticSlotPatch") &&
                ThirdPartyModFingerprintGuard.VerifyCSharpMethod("PatchSafety::Neurotrauma.ProstheticSlotPatch.DrawSlot_Postfix", p.PatchMethod))
            {
                continue;
            }
            if (allowDhdSpriteStates && !isPrefix &&
                owner.StartsWith("directional.hull.deformation.", StringComparison.Ordinal) &&
                p.PatchMethod != null &&
                ThirdPartyModFingerprintGuard.VerifyCSharpMethod(
                    $"DHD::SpriteStatesPostfix.{p.PatchMethod.DeclaringType?.Name}.{p.PatchMethod.Name}",
                    p.PatchMethod))
            {
                continue;
            }
            blockingOwner = owner;
            return false;
        }
        return true;
    }

    internal static bool HasOwnerPatch(MethodBase? method, string owner)
    {
        if (method == null) { return false; }
        Patches? info = Harmony.GetPatchInfo(method);
        if (info == null) { return false; }
        for (int i = 0; i < info.Prefixes.Count; i++) { if (info.Prefixes[i].owner == owner) { return true; } }
        for (int i = 0; i < info.Postfixes.Count; i++) { if (info.Postfixes[i].owner == owner) { return true; } }
        for (int i = 0; i < info.Finalizers.Count; i++) { if (info.Finalizers[i].owner == owner) { return true; } }
        return false;
    }
}
