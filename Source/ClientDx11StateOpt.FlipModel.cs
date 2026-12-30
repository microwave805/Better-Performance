#if CLIENT && WINDOWS
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientDx11StateOpt
{
    private const string FlipHarmonyId = "BaroTurbo.FlipModel";
    private const int FlipBufferCount = 3;
    private const int FlipFrameLatency = 2;
    private const int DxgiSwapEffectFlipDiscard = 4;

    private static MethodInfo? createSizeDependentMethod;
    private static MethodInfo? applyRenderTargetsMethod;
    private static FieldInfo? swapChainField;
    private static Func<object, object>? gdGetContext;
    private static Action<object>? contextFlush;
    private static Action<GraphicsDevice>? gdRebindTargets;

    private static bool flipPatched;
    private static bool flipBufferCountReplaced;
    private static bool flipSwapEffectReplaced;
    private static bool flipPending;
    private static bool flipFailed;
    private static bool flipActive;

    private static int FrameLatency => flipActive ? FlipFrameLatency : TargetFrameLatency;

    // [Karto] The game's copy display mode lets only one finished frame wait for the screen, whatever the frame latency says.
    // Windows can't go back to it on the same window, so these patches have their own owner and stay until the game closes.
    private static void ApplyFlipModelPatches(ref int count)
    {
        if (!flipPatched)
        {
            Harmony harmony = new(FlipHarmonyId);
            BaroTurboPlugin.SafeUnpatchAll(harmony);
            flipPatched = TryPatchFlipModel(harmony);
            flipPending = flipPatched;
            if (!flipPatched) { BaroTurboPlugin.SafeUnpatchAll(harmony); }
        }
        if (flipPatched) { count += 2; }
    }

    private static bool TryPatchFlipModel(Harmony harmony)
    {
        createSizeDependentMethod = typeof(GraphicsDevice).GetMethod("CreateSizeDependentResources", AF, null, Type.EmptyTypes, null);
        applyRenderTargetsMethod = typeof(GraphicsDevice).GetMethod("ApplyRenderTargets", AF, null, new[] { typeof(RenderTargetBinding[]) }, null);
        swapChainField = typeof(GraphicsDevice).GetField("_swapChain", AF);
        MethodInfo? mPresent = typeof(GraphicsDevice).GetMethod("PlatformPresent", AF, null, Type.EmptyTypes, null);
        if (applyRenderTargetsMethod == null || swapChainField == null) { return false; }
        if (!PatchSafety.HasOnlyKnownPatches(createSizeDependentMethod) || !PatchSafety.HasOnlyKnownPatches(mPresent)) { return false; }
        if (!TryBindFlipHelpers()) { return false; }

        flipBufferCountReplaced = false;
        flipSwapEffectReplaced = false;
        harmony.Patch(
            createSizeDependentMethod,
            transpiler: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Transpile_CreateSizeDependentResources)),
            finalizer: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Final_CreateSizeDependentResources)));
        if (!flipBufferCountReplaced || !flipSwapEffectReplaced) { return false; }

        harmony.Patch(mPresent, postfix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Post_PlatformPresent_FlipModel)));
        return true;
    }

    private static bool TryBindFlipHelpers()
    {
        FieldInfo? fContext = typeof(GraphicsDevice).GetField("_d3dContext", AF);
        FieldInfo? fTargets = typeof(GraphicsDevice).GetField("_currentRenderTargets", AF);
        FieldInfo? fDepth = typeof(GraphicsDevice).GetField("_currentDepthStencilView", AF);
        MethodInfo? mFlush = fContext?.FieldType.GetMethod("Flush", AF, null, Type.EmptyTypes, null);
        PropertyInfo? pOutputMerger = fContext?.FieldType.GetProperty("OutputMerger", AF);
        MethodInfo? mGetOutputMerger = pOutputMerger?.GetGetMethod(true);
        if (fContext == null || fTargets == null || fDepth == null || mFlush == null || mGetOutputMerger == null) { return false; }

        MethodInfo? mSetTargets = pOutputMerger!.PropertyType.GetMethod("SetTargets", AF, null, new[] { fDepth.FieldType, fTargets.FieldType }, null);
        if (mSetTargets == null) { return false; }

        gdGetContext = EmitCastFieldGetter<object>(typeof(GraphicsDevice), fContext, "BaroTurbo_GdGetContext");

        var flush = new DynamicMethod("BaroTurbo_ContextFlush", typeof(void), new[] { typeof(object) }, typeof(GraphicsDevice), skipVisibility: true);
        ILGenerator il = flush.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, fContext.FieldType);
        il.Emit(OpCodes.Callvirt, mFlush);
        il.Emit(OpCodes.Ret);
        contextFlush = (Action<object>)flush.CreateDelegate(typeof(Action<object>));

        var rebind = new DynamicMethod("BaroTurbo_GdRebindTargets", typeof(void), new[] { typeof(GraphicsDevice) }, typeof(GraphicsDevice), skipVisibility: true);
        il = rebind.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fContext);
        il.Emit(OpCodes.Callvirt, mGetOutputMerger);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fDepth);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fTargets);
        il.Emit(OpCodes.Callvirt, mSetTargets);
        il.Emit(OpCodes.Ret);
        gdRebindTargets = (Action<GraphicsDevice>)rebind.CreateDelegate(typeof(Action<GraphicsDevice>));
        return true;
    }

    private static int GetSwapChainBufferCount(int bufferCount, GraphicsDevice graphics)
    {
        PresentationParameters pp = graphics.PresentationParameters;
        flipActive = !flipFailed &&
            pp.BackBufferFormat == SurfaceFormat.Color &&
            pp.MultiSampleCount <= 1 &&
            !(pp.IsFullScreen && pp.HardwareModeSwitch);
        return flipActive ? FlipBufferCount : bufferCount;
    }

    private static int GetSwapEffect(int swapEffect, GraphicsDevice graphics)
    {
        if (!flipActive) { return swapEffect; }

        // [Karto] A window can't have two flip chains, and Windows only lets go of the old one after a flush.
        object context = gdGetContext!(graphics);
        lock (context)
        {
            contextFlush!(context);
        }
        return DxgiSwapEffectFlipDiscard;
    }

    private static IEnumerable<CodeInstruction> Transpile_CreateSizeDependentResources(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo mBufferCount = AccessTools.Method(typeof(ClientDx11StateOpt), nameof(GetSwapChainBufferCount));
        MethodInfo mSwapEffect = AccessTools.Method(typeof(ClientDx11StateOpt), nameof(GetSwapEffect));

        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Stfld && instruction.operand is FieldInfo { Name: "BufferCount" })
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, mBufferCount);
                flipBufferCountReplaced = true;
            }

            yield return instruction;

            if (instruction.operand is MethodInfo { Name: "ToSwapEffect" })
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, mSwapEffect);
                flipSwapEffectReplaced = true;
            }
        }
    }

    private static Exception? Final_CreateSizeDependentResources(GraphicsDevice __instance, Exception? __exception)
    {
        if (__exception == null || !flipActive) { return __exception; }

        BaroTurboPlugin.LogWarning($"ClientDx11StateOpt flip model failed, keeping the game's display mode: {__exception.Message}");
        flipFailed = true;
        flipActive = false;
        swapChainField!.SetValue(__instance, null);
        createSizeDependentMethod!.Invoke(__instance, null);
        return null;
    }

    private static void Post_PlatformPresent_FlipModel(GraphicsDevice __instance)
    {
        if (flipPending)
        {
            flipPending = false;
            createSizeDependentMethod!.Invoke(__instance, null);
            applyRenderTargetsMethod!.Invoke(__instance, new object?[] { null });
            return;
        }
        if (!flipActive) { return; }

        // [Karto] In flip mode Windows unbinds the back buffer after every frame.
        lock (gdGetContext!(__instance))
        {
            gdRebindTargets!(__instance);
        }
    }
}
#endif
