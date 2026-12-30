#if CLIENT && WINDOWS
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientDx11StateOpt
{
    private const int TargetFrameLatency = 3;

    private static MethodInfo? dxgiQueryInterfaceMethod;
    private static MethodInfo? dxgiGetMaxLatencyMethod;
    private static MethodInfo? dxgiSetMaxLatencyMethod;
    private static bool dxgiReflectionProbed;
    private static bool savedOriginalMaxLatency;
    private static int originalMaxLatency = 1;
    private static WeakReference<object>? latencyAppliedD3dDevice;

    private static Func<object, object[]>? cbcGetBuffers;
    private static Func<object, int>? cbcGetStage;
    private static Func<object, int>? cbcGetValid;
    private static Func<object, bool>? cbIsDisposed;
    private static Func<object, bool>? cbGetDirty;
    private static Func<object, object?>? cbGetSharpDxBuffer;
    private static Action<object, GraphicsDevice, int, int>? cbPlatformApply;
    private static Action<GraphicsDevice, int>? gdSetRawPrimitiveTopology;

    private static readonly object?[] dx11BoundCb = new object?[32];
    private static int dx11BoundTopology = -1;

    internal static bool ApplyStateCbTranspilerApplied { get; private set; }

    private static bool drawIndexedTopoTranspilerApplied;
    private static bool drawPrimitivesTopoTranspilerApplied;
    private static bool drawInstancedTopoTranspilerApplied;

    private static Func<object, T> EmitCastFieldGetter<T>(Type ownerType, FieldInfo field, string name)
    {
        var dm = new DynamicMethod(name, typeof(T), new[] { typeof(object) }, ownerType, skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, ownerType);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        return (Func<object, T>)dm.CreateDelegate(typeof(Func<object, T>));
    }

    private static void InitDx11StateHelpers(Assembly mgAsm)
    {
        Type? cbcType = mgAsm.GetType("Microsoft.Xna.Framework.Graphics.ConstantBufferCollection");
        Type? cbType = mgAsm.GetType("Microsoft.Xna.Framework.Graphics.ConstantBuffer");
        Type? stageType = mgAsm.GetType("Microsoft.Xna.Framework.Graphics.ShaderStage");

        if (cbcType != null && cbType != null && stageType != null)
        {
            FieldInfo? fBuffers = cbcType.GetField("_buffers", AF);
            FieldInfo? fStage = cbcType.GetField("_stage", AF);
            FieldInfo? fValid = cbcType.GetField("_valid", AF);
            FieldInfo? fDirty = cbType.GetField("_dirty", AF);
            FieldInfo? fCbuffer = cbType.GetField("_cbuffer", AF);
            MethodInfo? mIsDisposed = typeof(GraphicsResource).GetProperty(nameof(GraphicsResource.IsDisposed), AF)?.GetGetMethod(true);
            MethodInfo? mPlatformApply = cbType.GetMethod("PlatformApply", AF, null, new[] { typeof(GraphicsDevice), stageType, typeof(int) }, null);

            if (fBuffers != null && fStage != null && fValid != null &&
                fDirty != null && fCbuffer != null && !fCbuffer.FieldType.IsValueType &&
                mIsDisposed != null && mPlatformApply != null)
            {
                cbcGetBuffers = EmitCastFieldGetter<object[]>(cbcType, fBuffers, "BaroTurbo_CbcGetBuffers");
                cbcGetStage = EmitCastFieldGetter<int>(cbcType, fStage, "BaroTurbo_CbcGetStage");
                cbcGetValid = EmitCastFieldGetter<int>(cbcType, fValid, "BaroTurbo_CbcGetValid");
                cbGetDirty = EmitCastFieldGetter<bool>(cbType, fDirty, "BaroTurbo_CbGetDirty");
                cbGetSharpDxBuffer = EmitCastFieldGetter<object?>(cbType, fCbuffer, "BaroTurbo_CbGetSharpDxBuf");

                {
                    var dm = new DynamicMethod("BaroTurbo_CbIsDisposed", typeof(bool), new[] { typeof(object) }, cbType, skipVisibility: true);
                    ILGenerator il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, typeof(GraphicsResource));
                    il.Emit(OpCodes.Callvirt, mIsDisposed);
                    il.Emit(OpCodes.Ret);
                    cbIsDisposed = (Func<object, bool>)dm.CreateDelegate(typeof(Func<object, bool>));
                }

                {
                    var dm = new DynamicMethod("BaroTurbo_CbPlatformApply", typeof(void), new[] { typeof(object), typeof(GraphicsDevice), typeof(int), typeof(int) }, cbType, skipVisibility: true);
                    ILGenerator il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, cbType);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldarg_3);
                    il.Emit(OpCodes.Call, mPlatformApply);
                    il.Emit(OpCodes.Ret);
                    cbPlatformApply = (Action<object, GraphicsDevice, int, int>)dm.CreateDelegate(typeof(Action<object, GraphicsDevice, int, int>));
                }
            }
        }

        FieldInfo? fD3dContext = typeof(GraphicsDevice).GetField("_d3dContext", AF);
        MethodInfo? mToTopo = typeof(GraphicsDevice).GetMethod("ToPrimitiveTopology", AF, null, new[] { typeof(PrimitiveType) }, null);
        if (fD3dContext != null && mToTopo != null)
        {
            PropertyInfo? pIa = fD3dContext.FieldType.GetProperty("InputAssembler", AF);
            MethodInfo? mGetIa = pIa?.GetGetMethod(true);
            MethodInfo? mSetTopoRaw = pIa?.PropertyType.GetMethod("SetPrimitiveTopology", AF, null, new[] { mToTopo.ReturnType }, null)
                ?? pIa?.PropertyType.GetProperty("PrimitiveTopology", AF)?.GetSetMethod(true);
            if (mGetIa != null && mSetTopoRaw != null)
            {
                var dm = new DynamicMethod("BaroTurbo_GdSetRawTopology", typeof(void), new[] { typeof(GraphicsDevice), typeof(int) }, typeof(GraphicsDevice), skipVisibility: true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fD3dContext);
                il.Emit(OpCodes.Callvirt, mGetIa);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, mToTopo);
                il.Emit(OpCodes.Callvirt, mSetTopoRaw);
                il.Emit(OpCodes.Ret);
                gdSetRawPrimitiveTopology = (Action<GraphicsDevice, int>)dm.CreateDelegate(typeof(Action<GraphicsDevice, int>));
            }
        }
    }

    private static bool TryBindDxgiReflection(object d3dDevice)
    {
        if (dxgiReflectionProbed)
        {
            return dxgiQueryInterfaceMethod != null && dxgiGetMaxLatencyMethod != null && dxgiSetMaxLatencyMethod != null;
        }
        dxgiReflectionProbed = true;

        Type? dxgiDevice1Type = Type.GetType("SharpDX.DXGI.Device1, SharpDX.DXGI", throwOnError: false);
        if (dxgiDevice1Type == null)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                if (string.Equals(assemblies[i].GetName().Name, "SharpDX.DXGI", StringComparison.OrdinalIgnoreCase))
                {
                    dxgiDevice1Type = assemblies[i].GetType("SharpDX.DXGI.Device1");
                    break;
                }
            }
        }
        if (dxgiDevice1Type == null || dxgiDevice1Type.IsValueType) { return false; }

        PropertyInfo? pMaxLatency = dxgiDevice1Type.GetProperty("MaximumFrameLatency", BindingFlags.Public | BindingFlags.Instance);
        if (pMaxLatency == null || pMaxLatency.PropertyType != typeof(int)) { return false; }
        MethodInfo? mGet = pMaxLatency.GetGetMethod(false);
        MethodInfo? mSet = pMaxLatency.GetSetMethod(false);
        if (mGet == null || mSet == null) { return false; }

        MethodInfo? mQiGeneric = null;
        MethodInfo[] devMethods = d3dDevice.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance);
        for (int i = 0; i < devMethods.Length; i++)
        {
            MethodInfo m = devMethods[i];
            if (m.Name == "QueryInterface" && m.IsGenericMethodDefinition &&
                m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 0)
            {
                mQiGeneric = m;
                break;
            }
        }
        if (mQiGeneric == null) { return false; }

        dxgiQueryInterfaceMethod = mQiGeneric.MakeGenericMethod(dxgiDevice1Type);
        dxgiGetMaxLatencyMethod = mGet;
        dxgiSetMaxLatencyMethod = mSet;
        return true;
    }

    private static void TrySetDx11MaximumFrameLatency(GraphicsDevice? graphics, int targetLatency, bool recordOriginal)
    {
        if (graphics == null || graphics.IsDisposed) { return; }
        object? d3dDevice = graphics.Handle;
        if (d3dDevice == null) { return; }
        if (!TryBindDxgiReflection(d3dDevice)) { return; }

        try
        {
            object? dxgiDev = dxgiQueryInterfaceMethod!.Invoke(d3dDevice, null);
            if (dxgiDev == null) { return; }
            try
            {
                int current = (int)dxgiGetMaxLatencyMethod!.Invoke(dxgiDev, null)!;
                if (recordOriginal && !savedOriginalMaxLatency)
                {
                    originalMaxLatency = current;
                    savedOriginalMaxLatency = true;
                }
                if (current != targetLatency)
                {
                    dxgiSetMaxLatencyMethod!.Invoke(dxgiDev, new object[] { targetLatency });
                }
                if (recordOriginal)
                {
                    latencyAppliedD3dDevice = new WeakReference<object>(d3dDevice);
                    AppliedFrameLatencyCount++;
                }
            }
            finally
            {
                (dxgiDev as IDisposable)?.Dispose();
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientDx11StateOpt DX11 MaximumFrameLatency failed: {ex.Message}");
        }
    }

    private static GraphicsDevice? TryGetActiveGraphicsDevice()
    {
        try
        {
            return GameMain.GraphicsDeviceManager?.GraphicsDevice ?? GameMain.Instance?.GraphicsDevice;
        }
        catch
        {
            return null;
        }
    }

    private static void EnsureDx11FrameLatencyActive()
    {
        EnsureDx11FrameLatency(TryGetActiveGraphicsDevice());
    }

    private static void EnsureDx11FrameLatency(GraphicsDevice? graphics)
    {
        if (!patched || graphics == null || graphics.IsDisposed) { return; }
        object? d3dDevice = graphics.Handle;
        if (d3dDevice == null) { return; }
        if (latencyAppliedD3dDevice != null &&
            latencyAppliedD3dDevice.TryGetTarget(out object? applied) &&
            ReferenceEquals(applied, d3dDevice))
        {
            return;
        }
        TrySetDx11MaximumFrameLatency(graphics, FrameLatency, recordOriginal: true);
    }

    private static void RestoreDx11FrameLatency()
    {
        if (savedOriginalMaxLatency)
        {
            TrySetDx11MaximumFrameLatency(TryGetActiveGraphicsDevice(), originalMaxLatency, recordOriginal: false);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InvalidateDx11BackendState()
    {
        Array.Clear(dx11BoundCb, 0, dx11BoundCb.Length);
        dx11BoundTopology = -1;
    }

    private static void CleanupDx11BackendState()
    {
        latencyAppliedD3dDevice = null;
        savedOriginalMaxLatency = false;
        originalMaxLatency = 1;
        dxgiReflectionProbed = false;
        dxgiQueryInterfaceMethod = null;
        dxgiGetMaxLatencyMethod = null;
        dxgiSetMaxLatencyMethod = null;

        cbcGetBuffers = null;
        cbcGetStage = null;
        cbcGetValid = null;
        cbIsDisposed = null;
        cbGetDirty = null;
        cbGetSharpDxBuffer = null;
        cbPlatformApply = null;
        gdSetRawPrimitiveTopology = null;

        ApplyStateCbTranspilerApplied = false;

        drawIndexedTopoTranspilerApplied = false;
        drawPrimitivesTopoTranspilerApplied = false;
        drawInstancedTopoTranspilerApplied = false;
    }

    private static void TryPatchTopologyDraw(
        Harmony harmony,
        string methodName,
        Type[] paramTypes,
        string transpilerName,
        ref bool applied,
        ref int count,
        ref bool dx11StateHooked)
    {
        MethodInfo? method = typeof(GraphicsDevice).GetMethod(methodName, AF, null, paramTypes, null);
        if (method == null) { return; }
        applied = false;
        harmony.Patch(method, transpiler: new HarmonyMethod(typeof(ClientDx11StateOpt), transpilerName));
        if (applied)
        {
            count++;
            dx11StateHooked = true;
        }
    }

    private static void ApplyDx11BackendPatches(Harmony harmony, Assembly mgAsm, ref int count)
    {
        InitDx11StateHelpers(mgAsm);

        MethodInfo? mCreateSizeDep = typeof(GraphicsDevice).GetMethod("CreateSizeDependentResources", AF, null, Type.EmptyTypes, null);
        if (mCreateSizeDep != null)
        {
            harmony.Patch(mCreateSizeDep, postfix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Post_GraphicsDevice_CreateSizeDependentResources)));
            count++;
        }

        ApplyFlipModelPatches(ref count);

        bool dx11StateHooked = false;
        Type? cbcType = mgAsm.GetType("Microsoft.Xna.Framework.Graphics.ConstantBufferCollection");
        if (cbcType != null && cbcGetBuffers != null && cbcGetStage != null && cbcGetValid != null &&
            cbIsDisposed != null && cbGetDirty != null && cbGetSharpDxBuffer != null && cbPlatformApply != null)
        {
            MethodInfo? mSetCbs = cbcType.GetMethod("SetConstantBuffers", AF, null, new[] { typeof(GraphicsDevice) }, null);
            MethodInfo? mApplyState = typeof(GraphicsDevice).GetMethod("PlatformApplyState", AF, null, new[] { typeof(bool) }, null);
            if (mSetCbs != null && mApplyState != null && PatchSafety.HasOnlyKnownPatches(mSetCbs, PatchAllow.LuaCs))
            {
                ApplyStateCbTranspilerApplied = false;
                harmony.Patch(mApplyState, transpiler: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Transpile_GraphicsDevice_PlatformApplyState)));
                if (ApplyStateCbTranspilerApplied)
                {
                    count++;
                    dx11StateHooked = true;
                }
            }
        }

        if (gdSetRawPrimitiveTopology != null)
        {
            TryPatchTopologyDraw(
                harmony,
                "PlatformDrawIndexedPrimitives",
                new[] { typeof(PrimitiveType), typeof(int), typeof(int), typeof(int) },
                nameof(Transpile_GraphicsDevice_PlatformDrawIndexedPrimitives),
                ref drawIndexedTopoTranspilerApplied,
                ref count,
                ref dx11StateHooked);

            TryPatchTopologyDraw(
                harmony,
                "PlatformDrawPrimitives",
                new[] { typeof(PrimitiveType), typeof(int), typeof(int) },
                nameof(Transpile_GraphicsDevice_PlatformDrawPrimitives),
                ref drawPrimitivesTopoTranspilerApplied,
                ref count,
                ref dx11StateHooked);

            TryPatchTopologyDraw(
                harmony,
                "PlatformDrawInstancedPrimitives",
                new[] { typeof(PrimitiveType), typeof(int), typeof(int), typeof(int), typeof(int) },
                nameof(Transpile_GraphicsDevice_PlatformDrawInstancedPrimitives),
                ref drawInstancedTopoTranspilerApplied,
                ref count,
                ref dx11StateHooked);

            FieldInfo? fD3dCtx = typeof(GraphicsDevice).GetField("_d3dContext", AF);
            MethodInfo? mSetTopoProp = fD3dCtx?.FieldType.GetProperty("InputAssembler", AF)?.PropertyType.GetProperty("PrimitiveTopology", AF)?.GetSetMethod(true);
            if (mSetTopoProp != null && (drawIndexedTopoTranspilerApplied || drawPrimitivesTopoTranspilerApplied || drawInstancedTopoTranspilerApplied))
            {
                harmony.Patch(mSetTopoProp, postfix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Post_InputAssembler_set_PrimitiveTopology)));
                count++;
            }
        }

        if (dx11StateHooked)
        {
            MethodInfo? mApplyRts = typeof(GraphicsDevice).GetMethod("ApplyRenderTargets", AF, null, new[] { typeof(RenderTargetBinding[]) }, null);
            if (mApplyRts != null)
            {
                harmony.Patch(mApplyRts, postfix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Post_GraphicsDevice_InvalidateDx11Cache)));
                count++;
            }

            MethodInfo? mPresent = typeof(GraphicsDevice).GetMethod("PlatformPresent", AF, null, Type.EmptyTypes, null);
            if (mPresent != null)
            {
                harmony.Patch(mPresent, postfix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Post_GraphicsDevice_InvalidateDx11Cache)));
                count++;
            }
        }
    }

    private static void Post_GraphicsDevice_CreateSizeDependentResources(GraphicsDevice __instance)
    {
        if (flipActive) { FlippedSwapChainCount++; }
        if (!patched || __instance == null || __instance.IsDisposed) { return; }
        InvalidateDx11BackendState();
        InvalidateSpriteMatrixCaches();
        rtAndLatencyDirty = true;
        latencyAppliedD3dDevice = null;
        TrySetDx11MaximumFrameLatency(__instance, FrameLatency, recordOriginal: true);
    }

    private static void Post_GraphicsDevice_InvalidateDx11Cache()
    {
        InvalidateDx11BackendState();
    }

    private static void Post_InputAssembler_set_PrimitiveTopology()
    {
        dx11BoundTopology = -1;
    }

    internal static void SetConstantBuffersCached(object collection, GraphicsDevice device)
    {
        int valid = cbcGetValid!(collection);
        if (valid == 0) { return; }

        if (!ReferenceEquals(trackedGraphicsDevice, device))
        {
            InvalidateDx11BackendState();
            AttachDeviceEvents(device);
        }

        int stage = cbcGetStage!(collection);
        int baseSlot = stage == 0 ? 0 : 16;
        object[] buffers = cbcGetBuffers!(collection);

        int remaining = valid;
        while (remaining != 0)
        {
            int slot = BitOperations.TrailingZeroCount(remaining);
            remaining &= remaining - 1;
            if ((uint)slot >= (uint)buffers.Length) { break; }

            object? cb = buffers[slot];
            if (cb == null || cbIsDisposed!(cb)) { continue; }

            int cacheIdx = baseSlot + slot;
            if ((uint)cacheIdx < 32u)
            {
                object? sharpBuf = cbGetSharpDxBuffer!(cb);
                if (sharpBuf != null && !cbGetDirty!(cb) && ReferenceEquals(dx11BoundCb[cacheIdx], sharpBuf))
                {
                    SkippedConstantBufferBinds++;
                    continue;
                }
                cbPlatformApply!(cb, device, stage, slot);
                dx11BoundCb[cacheIdx] = cbGetSharpDxBuffer!(cb);
            }
            else
            {
                cbPlatformApply!(cb, device, stage, slot);
            }
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_GraphicsDevice_PlatformApplyState(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        Type? cbcType = typeof(SpriteBatch).Assembly.GetType("Microsoft.Xna.Framework.Graphics.ConstantBufferCollection");
        MethodInfo? mSetCbs = cbcType?.GetMethod("SetConstantBuffers", AF, null, new[] { typeof(GraphicsDevice) }, null);
        MethodInfo? mHelper = typeof(ClientDx11StateOpt).GetMethod(nameof(SetConstantBuffersCached), AF);
        if (mSetCbs == null || mHelper == null) { return list; }

        var matches = new List<int>(2);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Calls(mSetCbs))
            {
                matches.Add(i);
            }
        }

        if (matches.Count == 2)
        {
            for (int m = 0; m < matches.Count; m++)
            {
                int idx = matches[m];
                list[idx].opcode = OpCodes.Call;
                list[idx].operand = mHelper;
            }
            ApplyStateCbTranspilerApplied = true;
        }
        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SetPrimitiveTopologyCached(GraphicsDevice device, PrimitiveType primitiveType)
    {
        int pt = (int)primitiveType;
        if (ReferenceEquals(trackedGraphicsDevice, device) && dx11BoundTopology == pt)
        {
            SkippedTopologyBinds++;
            return;
        }

        if (!ReferenceEquals(trackedGraphicsDevice, device))
        {
            InvalidateDx11BackendState();
            AttachDeviceEvents(device);
        }

        gdSetRawPrimitiveTopology!(device, pt);
        dx11BoundTopology = pt;
    }

    private static List<CodeInstruction> TranspilePlatformDrawTopology(IEnumerable<CodeInstruction> instructions, out bool applied)
    {
        applied = false;
        var list = new List<CodeInstruction>(instructions);
        FieldInfo? fD3dCtx = typeof(GraphicsDevice).GetField("_d3dContext", AF);
        MethodInfo? mToTopo = typeof(GraphicsDevice).GetMethod("ToPrimitiveTopology", AF, null, new[] { typeof(PrimitiveType) }, null);
        MethodInfo? mHelper = typeof(ClientDx11StateOpt).GetMethod(nameof(SetPrimitiveTopologyCached), AF);
        if (fD3dCtx == null || mToTopo == null || mHelper == null) { return list; }

        for (int i = 0; i <= list.Count - 6; i++)
        {
            if (list[i].opcode == OpCodes.Ldarg_0 &&
                list[i + 1].opcode == OpCodes.Ldfld && Equals(list[i + 1].operand, fD3dCtx) &&
                list[i + 2].opcode == OpCodes.Callvirt && list[i + 2].operand is MethodInfo mIa && mIa.Name == "get_InputAssembler" &&
                list[i + 3].opcode == OpCodes.Ldarg_1 &&
                list[i + 4].Calls(mToTopo) &&
                list[i + 5].opcode == OpCodes.Callvirt && list[i + 5].operand is MethodInfo mSet && mSet.Name == "set_PrimitiveTopology")
            {
                var rep = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Call, mHelper)
                };
                rep[0].labels.AddRange(list[i].labels);
                list.RemoveRange(i, 6);
                list.InsertRange(i, rep);
                applied = true;
                break;
            }
        }

        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_GraphicsDevice_PlatformDrawIndexedPrimitives(IEnumerable<CodeInstruction> instructions)
        => TranspilePlatformDrawTopology(instructions, out drawIndexedTopoTranspilerApplied);

    private static IEnumerable<CodeInstruction> Transpile_GraphicsDevice_PlatformDrawPrimitives(IEnumerable<CodeInstruction> instructions)
        => TranspilePlatformDrawTopology(instructions, out drawPrimitivesTopoTranspilerApplied);

    private static IEnumerable<CodeInstruction> Transpile_GraphicsDevice_PlatformDrawInstancedPrimitives(IEnumerable<CodeInstruction> instructions)
        => TranspilePlatformDrawTopology(instructions, out drawInstancedTopoTranspilerApplied);
}
#elif CLIENT
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientDx11StateOpt
{
    private static void ApplyDx11BackendPatches(Harmony harmony, Assembly mgAsm, ref int count)
    {
    }

    private static void InvalidateDx11BackendState()
    {
    }

    private static void EnsureDx11FrameLatencyActive()
    {
    }

    private static void EnsureDx11FrameLatency(GraphicsDevice? graphics)
    {
    }

    private static void RestoreDx11FrameLatency()
    {
    }

    private static void CleanupDx11BackendState()
    {
    }
}
#endif
