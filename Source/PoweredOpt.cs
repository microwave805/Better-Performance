using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class PoweredOpt : ITurboModule
{
    private static List<Powered>? poweredList;
    private static AccessTools.FieldRef<Powered, Connection?>? powerInRef;
    private static AccessTools.FieldRef<Powered, List<Connection>>? powerOutsRef;
    private static AccessTools.FieldRef<Powered, float>? voltageRef;

    private static bool patched;
    private static int patchedCount;

    internal static long ZeroAllocPowerTicks;

    public string Name => "PoweredOpt";
    public int PatchedCount => patchedCount;

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;

        try
        {
            poweredList = AccessTools.Field(typeof(Powered), "poweredList")?.GetValue(null) as List<Powered>;
            powerInRef = AccessTools.FieldRefAccess<Powered, Connection?>("powerIn");
            powerOutsRef = AccessTools.FieldRefAccess<Powered, List<Connection>>("powerOuts");
            voltageRef = AccessTools.FieldRefAccess<Powered, float>("voltage");

            MethodInfo? mUpdatePower = AccessTools.Method(typeof(Powered), nameof(Powered.UpdatePower), new[] { typeof(float) });
            if (mUpdatePower != null && poweredList != null && powerInRef != null && powerOutsRef != null && voltageRef != null)
            {
                var pre = new HarmonyMethod(typeof(PoweredOpt), nameof(Pre_UpdatePower))
                {
                    priority = Priority.Last
                };
                harmony.Patch(mUpdatePower, prefix: pre);
                count++;
            }

            MethodInfo? mGetVoltage = AccessTools.PropertyGetter(typeof(Powered), nameof(Powered.Voltage));
            if (mGetVoltage != null && powerInRef != null && powerOutsRef != null && voltageRef != null)
            {
                var pre = new HarmonyMethod(typeof(PoweredOpt), nameof(Pre_GetVoltage))
                {
                    priority = Priority.Last
                };
                harmony.Patch(mGetVoltage, prefix: pre);
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"PoweredOpt bind failed: {ex.Message}");
        }

        patchedCount = count;
        patched = count > 0;
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        poweredList = null;
        powerInRef = null;
        powerOutsRef = null;
        voltageRef = null;
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref ZeroAllocPowerTicks, 0);
    }

    public void OnRoundBoundary()
    {
    }

    public string GetSummary() => $"zeroAllocPowerTicks={ZeroAllocPowerTicks:N0}";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ComputeVoltage(
        Powered powered,
        Connection? powerIn,
        List<Connection> powerOuts,
        AccessTools.FieldRef<Powered, float> getVoltageField)
    {
        if (powered.PoweredByTinkering)
        {
            return 1.0f;
        }

        if (powerIn != null)
        {
            GridInfo? grid = powerIn.Grid;
            if (grid != null) { return grid.Voltage; }
        }
        else
        {
            int outCount = powerOuts.Count;
            if (outCount > 0)
            {
                double sum = 0.0;
                int gridCount = 0;
                for (int i = 0; i < outCount; i++)
                {
                    GridInfo? grid = powerOuts[i].Grid;
                    if (grid != null)
                    {
                        sum += grid.Voltage;
                        gridCount++;
                    }
                }
                if (gridCount > 0)
                {
                    return (float)(sum / gridCount);
                }
            }
        }

        if (powered is PowerTransfer && powered.Item.Condition <= 0.0f)
        {
            return 0.0f;
        }

        return powered.PowerConsumption <= 0.0f ? 1.0f : getVoltageField(powered);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddSrcReuse(GridInfo grid, Connection conn)
    {
        SortedList<PowerPriority, PowerSourceGroup> groups = grid.PowerSourceGroups;
        PowerPriority priority = conn.Priority;
        if (groups.TryGetValue(priority, out PowerSourceGroup? group))
        {
            group.Connections.Add(conn);
        }
        else
        {
            group = new PowerSourceGroup();
            group.Connections.Add(conn);
            groups[priority] = group;
        }
    }

    private static bool Pre_GetVoltage(Powered __instance, ref float __result)
    {
        var getPowerIn = powerInRef;
        var getPowerOuts = powerOutsRef;
        var getVoltage = voltageRef;
        if (getPowerIn == null || getPowerOuts == null || getVoltage == null) { return true; }

        __result = ComputeVoltage(__instance, getPowerIn(__instance), getPowerOuts(__instance), getVoltage);
        return false;
    }

    private static bool Pre_UpdatePower(float deltaTime)
    {
        List<Powered>? devices = poweredList;
        var getPowerIn = powerInRef;
        var getPowerOuts = powerOutsRef;
        var getVoltage = voltageRef;
        if (devices == null || getPowerIn == null || getPowerOuts == null || getVoltage == null) { return true; }

        if (GameMain.GameSession != null && GameMain.GameSession.RoundEnding)
        {
            return false;
        }

        ZeroAllocPowerTicks++;

#if CLIENT
        long startTs = Stopwatch.GetTimestamp();
#endif
        Powered.UpdateGrids();

#if CLIENT
        long midTs = Stopwatch.GetTimestamp();
        GameMain.PerformanceCounter?.AddElapsedTicks("Update:Power", midTs - startTs);
#endif

        Dictionary<int, GridInfo> grids = Powered.Grids;

        foreach (GridInfo grid in grids.Values)
        {
            SortedList<PowerPriority, PowerSourceGroup> groups = grid.PowerSourceGroups;
            int groupCount = groups.Count;
            for (int g = 0; g < groupCount; g++)
            {
                PowerSourceGroup srcGroup = groups.GetValueAtIndex(g);
                srcGroup.Connections.Clear();
                srcGroup.MinMaxPower = PowerRange.Zero;
            }
            grid.Power = 0;
            grid.Load = 0;
        }

        int deviceCount = devices.Count;
        for (int i = 0; i < deviceCount; i++)
        {
            Powered powered = devices[i];
            Connection? powerIn = getPowerIn(powered);
            List<Connection> powerOuts = getPowerOuts(powered);
            int outCount = powerOuts.Count;

            float curVoltage = ComputeVoltage(powered, powerIn, powerOuts, getVoltage);
            getVoltage(powered) = Math.Max(0.0f, curVoltage - deltaTime);

            if (powerIn != null)
            {
                bool powerInIsPowerOut = false;
                for (int o = 0; o < outCount; o++)
                {
                    if (ReferenceEquals(powerOuts[o], powerIn))
                    {
                        powerInIsPowerOut = true;
                        break;
                    }
                }

                if (!powerInIsPowerOut)
                {
                    float currLoad = powered.GetCurrentPowerConsumption(powerIn);
                    if (currLoad >= 0)
                    {
                        if (powered.PoweredByTinkering) { currLoad = 0.0f; }
                        powered.CurrPowerConsumption = currLoad;
                        GridInfo? inGrid = powerIn.Grid;
                        if (inGrid != null)
                        {
                            inGrid.Load += currLoad;
                        }
                    }
                    else if (powerIn.Grid != null)
                    {
                        AddSrcReuse(powerIn.Grid, powerIn);
                    }
                    else
                    {
                        powered.CurrPowerConsumption = -powered.GetConnectionPowerOut(powerIn, 0, powered.MinMaxPowerOut(powerIn, 0), 0);
                        powered.GridResolved(powerIn);
                    }
                }
            }

            for (int o = 0; o < outCount; o++)
            {
                Connection powerOut = powerOuts[o];
                float currLoad = powered.GetCurrentPowerConsumption(powerOut);

                if (powered is PowerTransfer pt)
                {
                    pt.PowerLoad = currLoad;
                }
                else if (powered is not PowerContainer)
                {
                    powered.CurrPowerConsumption = currLoad;
                }

                if (currLoad >= 0)
                {
                    GridInfo? outGrid = powerOut.Grid;
                    if (outGrid != null)
                    {
                        outGrid.Load += currLoad;
                    }
                }
                else if (powerOut.Grid != null)
                {
                    AddSrcReuse(powerOut.Grid, powerOut);
                }
                else
                {
                    float loadOut = -powered.GetConnectionPowerOut(powerOut, 0, powered.MinMaxPowerOut(powerOut, 0), 0);
                    if (powered is PowerTransfer pt2)
                    {
                        pt2.PowerLoad = loadOut;
                    }
                    else if (powered is not PowerContainer)
                    {
                        powered.CurrPowerConsumption = loadOut;
                    }

                    powered.GridResolved(powerOut);
                }
            }
        }

        foreach (GridInfo grid in grids.Values)
        {
            SortedList<PowerPriority, PowerSourceGroup> groups = grid.PowerSourceGroups;
            int groupCount = groups.Count;
            for (int g = 0; g < groupCount; g++)
            {
                PowerSourceGroup scrGroup = groups.GetValueAtIndex(g);
                List<Connection> srcConns = scrGroup.Connections;
                int srcConnCount = srcConns.Count;
                if (srcConnCount == 0) { continue; }

                scrGroup.MinMaxPower = PowerRange.Zero;

                for (int cIdx = 0; cIdx < srcConnCount; cIdx++)
                {
                    Connection c = srcConns[cIdx];
                    Item? item = c.Item;
                    if (item == null) { continue; }
                    List<ItemComponent> comps = item.Components;
                    int compCount = comps.Count;
                    for (int d = 0; d < compCount; d++)
                    {
                        if (comps[d] is Powered device)
                        {
                            scrGroup.MinMaxPower += device.MinMaxPowerOut(c, grid.Load);
                        }
                    }
                }

                float addedPower = 0;
                PowerRange minMax = scrGroup.MinMaxPower;
                for (int cIdx = 0; cIdx < srcConnCount; cIdx++)
                {
                    Connection c = srcConns[cIdx];
                    Item? item = c.Item;
                    if (item == null) { continue; }
                    List<ItemComponent> comps = item.Components;
                    int compCount = comps.Count;
                    for (int d = 0; d < compCount; d++)
                    {
                        if (comps[d] is Powered device)
                        {
                            addedPower += device.GetConnectionPowerOut(c, grid.Power, minMax, grid.Load);
                        }
                    }
                }

                grid.Power += addedPower;
            }

            float newVoltage = MathHelper.Min(grid.Power / MathHelper.Max(grid.Load, 1E-10f), 1000);
            if (float.IsNegative(newVoltage))
            {
                newVoltage = 0.0f;
            }

            grid.Voltage = newVoltage;

            List<Connection> gridConns = grid.Connections;
            int gridConnCount = gridConns.Count;
            for (int cIdx = 0; cIdx < gridConnCount; cIdx++)
            {
                Connection c = gridConns[cIdx];
                Item? item = c.Item;
                if (item == null) { continue; }
                List<ItemComponent> comps = item.Components;
                int compCount = comps.Count;
                for (int d = 0; d < compCount; d++)
                {
                    if (comps[d] is Powered device)
                    {
                        device.GridResolved(c);
                    }
                }
            }
        }

#if CLIENT
        GameMain.PerformanceCounter?.AddElapsedTicks("Update:Power", Stopwatch.GetTimestamp() - midTs);
#endif
        return false;
    }
}
