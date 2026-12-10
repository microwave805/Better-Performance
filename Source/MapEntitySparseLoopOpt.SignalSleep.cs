using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace BaroTurbo;

internal sealed partial class MapEntitySparseLoopOpt
{
    private static bool equalsWakePatched;
    private static bool boolOpWakePatched;
    private static readonly HashSet<ItemComponent> sleptEqualsComponents = new();
    private static readonly Dictionary<Item, ItemComponent> sleptUnwiredBoolOpsByItem = new();

    private static void ClearSleptSignalComponents()
    {
        sleptEqualsComponents.Clear();
        sleptUnwiredBoolOpsByItem.Clear();
    }

    private static void RestoreAndClearSleptSignalComponents()
    {
        if (sleptEqualsComponents.Count > 0)
        {
            foreach (ItemComponent slept in sleptEqualsComponents)
            {
                if (slept?.Item is { Removed: false })
                {
                    slept.IsActive = true;
                }
            }
            sleptEqualsComponents.Clear();
        }
        if (sleptUnwiredBoolOpsByItem.Count > 0)
        {
            foreach (ItemComponent sleptBo in sleptUnwiredBoolOpsByItem.Values)
            {
                if (sleptBo?.Item is { Removed: false })
                {
                    sleptBo.IsActive = true;
                }
            }
            sleptUnwiredBoolOpsByItem.Clear();
        }
        equalsWakePatched = false;
        boolOpWakePatched = false;
    }

    private static void PatchSignalSleepHooks(Harmony harmony, Type[] recvSig, ref int count)
    {
        equalsWakePatched = false;
        if (equalsCompType != null && greaterCompType != null)
        {
            MethodInfo? mEqRecv = AccessTools.Method(equalsCompType, nameof(ItemComponent.ReceiveSignal), recvSig);
            MethodInfo? mGrRecv = AccessTools.Method(greaterCompType, nameof(ItemComponent.ReceiveSignal), recvSig);
            MethodInfo? mEqVal1 = AccessTools.PropertySetter(equalsCompType, "Value1");
            MethodInfo? mEqVal2 = AccessTools.PropertySetter(equalsCompType, "Value2");
            if (mEqRecv != null && mGrRecv != null && mEqVal1 != null && mEqVal2 != null)
            {
                var wakeRecvPost = new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Post_EqualsOrGreater_ReceiveSignal));
                var wakeValPost = new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Post_Equals_SetValue));
                harmony.Patch(mEqRecv, postfix: wakeRecvPost);
                harmony.Patch(mGrRecv, postfix: wakeRecvPost);
                harmony.Patch(mEqVal1, postfix: wakeValPost);
                harmony.Patch(mEqVal2, postfix: wakeValPost);
                equalsWakePatched = true;
                count += 4;
            }
        }

        boolOpWakePatched = false;
        if (boolOpType != null)
        {
            MethodInfo? mBoRecv = AccessTools.Method(boolOpType, nameof(ItemComponent.ReceiveSignal), recvSig);
            MethodInfo? mTryAddLink = AccessTools.Method(typeof(Connection), nameof(Connection.TryAddLink), new[] { typeof(Wire) });
            if (mBoRecv != null && mTryAddLink != null)
            {
                harmony.Patch(mBoRecv, postfix: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Post_BoolOp_ReceiveSignal)));
                harmony.Patch(mTryAddLink, postfix: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Post_Connection_TryAddLink)));
                boolOpWakePatched = true;
                count += 2;
            }
        }

        if (equalsWakePatched || boolOpWakePatched)
        {
            MethodInfo? mItemRemove = AccessTools.Method(typeof(Item), nameof(Item.Remove), Type.EmptyTypes);
            if (mItemRemove != null)
            {
                harmony.Patch(mItemRemove, postfix: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Post_Item_Remove)));
                count++;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TrySleepUnwiredBoolOp(ItemComponent ic, Item item, Connection? outConn, byte sFlags)
    {
        if (!boolOpWakePatched || ic.UpdateWhenInactive || ItemParentInventory(item) != null)
        {
            return;
        }
        if (outConn != null && (IsConnectionWired(outConn) || ShouldUpdateUnwiredSignal(item)))
        {
            return;
        }
#if CLIENT
        if ((sFlags & (SlotFlagHasActiveConds | SlotFlagHasSounds)) != 0)
        {
            return;
        }
#else
        if ((sFlags & SlotFlagHasActiveConds) != 0)
        {
            return;
        }
#endif
        if (sleptUnwiredBoolOpsByItem.TryGetValue(item, out ItemComponent? existingBo) && !ReferenceEquals(existingBo, ic))
        {
            return;
        }
        ic.IsActive = false;
        sleptUnwiredBoolOpsByItem[item] = ic;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TrySleepEqualsOrGreater(ItemComponent ic, byte sFlags)
    {
        if (!equalsWakePatched || ic.UpdateWhenInactive)
        {
            return;
        }
#if CLIENT
        if ((sFlags & (SlotFlagHasActiveConds | SlotFlagHasSounds)) != 0)
        {
            return;
        }
#else
        if ((sFlags & SlotFlagHasActiveConds) != 0)
        {
            return;
        }
#endif
        ic.IsActive = false;
        sleptEqualsComponents.Add(ic);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void NotifyBoolOpWoke(Item item, ItemComponent comp)
    {
        if (sleptUnwiredBoolOpsByItem.Count > 0 &&
            sleptUnwiredBoolOpsByItem.TryGetValue(item, out ItemComponent? sleptBo) &&
            ReferenceEquals(sleptBo, comp))
        {
            sleptUnwiredBoolOpsByItem.Remove(item);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void NotifyEqualsWoke(ItemComponent comp)
    {
        if (sleptEqualsComponents.Count > 0)
        {
            sleptEqualsComponents.Remove(comp);
        }
    }

#if CLIENT
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WakeSleptBoolOpForItem(Item item)
    {
        if (sleptUnwiredBoolOpsByItem.Remove(item, out ItemComponent? wokeBo) && !CompIsActiveField(wokeBo))
        {
            wokeBo.IsActive = true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WakeSelectedSleptBoolOps()
    {
        if (sleptUnwiredBoolOpsByItem.Count == 0) { return; }
        Character? controlled = Character.Controlled;
        if (controlled == null) { return; }
        if (controlled.SelectedItem is { } primary)
        {
            WakeSleptBoolOpForItem(primary);
        }
        if (controlled.SelectedSecondaryItem is { } secondary)
        {
            WakeSleptBoolOpForItem(secondary);
        }
    }
#endif

    private static void Post_BoolOp_ReceiveSignal(ItemComponent __instance, Connection connection)
    {
        if (sleptUnwiredBoolOpsByItem.Count == 0) { return; }
        Item item = __instance.Item;
        if (item == null) { return; }
        if (CompIsActiveField(__instance))
        {
            NotifyBoolOpWoke(item, __instance);
            return;
        }
        if ((connection.Name == "set_falseoutput" || connection.Name == "set_output") &&
            sleptUnwiredBoolOpsByItem.TryGetValue(item, out ItemComponent? sleptBo) &&
            ReferenceEquals(sleptBo, __instance))
        {
            sleptUnwiredBoolOpsByItem.Remove(item);
            __instance.IsActive = true;
        }
    }

    private static void Post_Connection_TryAddLink(Connection __instance, bool __result)
    {
        if (!__result || sleptUnwiredBoolOpsByItem.Count == 0 || !__instance.IsOutput) { return; }
        Item item = __instance.Item;
        if (item != null && sleptUnwiredBoolOpsByItem.Remove(item, out ItemComponent? sleptBo))
        {
            if (!CompIsActiveField(sleptBo))
            {
                sleptBo.IsActive = true;
            }
        }
    }

    private static void Post_Item_Remove(Item __instance)
    {
        if (sleptUnwiredBoolOpsByItem.Count > 0)
        {
            sleptUnwiredBoolOpsByItem.Remove(__instance);
        }
        if (sleptEqualsComponents.Count > 0)
        {
            List<ItemComponent> comps = __instance.Components;
            for (int i = 0; i < comps.Count; i++)
            {
                sleptEqualsComponents.Remove(comps[i]);
            }
        }
    }

    private static void Post_EqualsOrGreater_ReceiveSignal(ItemComponent __instance, Connection connection)
    {
        if (greaterCompType != null && ReferenceEquals(__instance.GetType(), greaterCompType))
        {
            greaterClearRecvCache?.Invoke(__instance);
        }
        if (!CompIsActiveField(__instance) && TryParseSignalSlot(connection.Name) >= 0)
        {
            __instance.IsActive = true;
            sleptEqualsComponents.Remove(__instance);
        }
    }

    private static void Post_Equals_SetValue(ItemComponent __instance, string value)
    {
        if (!CompIsActiveField(__instance) && !string.IsNullOrEmpty(value))
        {
            __instance.IsActive = true;
            sleptEqualsComponents.Remove(__instance);
        }
    }
}
