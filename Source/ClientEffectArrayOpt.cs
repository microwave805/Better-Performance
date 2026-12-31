#if CLIENT
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed class ClientEffectArrayOpt : ITurboModule
{
    private const int RegisterSize = 16;

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_StateKey")]
    private static extern ulong ParameterStateKey(EffectParameter parameter);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Data")]
    private static extern object ParameterData(EffectParameter parameter);

    private static bool patched;
    private static int patchedCount;

    internal static long CopiedElements;
    internal static long SkippedElements;

    public string Name => "ClientEffectArrayOpt";
    public int PatchedCount => patchedCount;

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        try
        {
            Type? bufferType = typeof(Effect).Assembly.GetType("Microsoft.Xna.Framework.Graphics.ConstantBuffer");
            MethodInfo? mSetParameter = bufferType == null ? null : AccessTools.Method(bufferType, "SetParameter");
            if (PatchSafety.HasOnlyKnownPatches(mSetParameter))
            {
                harmony.Patch(mSetParameter, prefix: new HarmonyMethod(typeof(ClientEffectArrayOpt), nameof(Pre_ConstantBuffer_SetParameter)));
                patchedCount = 1;
                patched = true;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientEffectArrayOpt bind failed: {ex.Message}");
        }
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
    }

    public void OnRoundBoundary()
    {
    }

    public void ResetCounters()
    {
        CopiedElements = 0;
        SkippedElements = 0;
    }

    public string GetSummary() => $"copied={CopiedElements:N0}, skipped={SkippedElements:N0}";

    // [Karto] A bending sprite changes a few of its 225 deform vectors, but the game copies all of them for every sprite.
    private static bool Pre_ConstantBuffer_SetParameter(byte[] ____buffer, ulong ____stateKey, int offset, EffectParameter param, ref int __result)
    {
        EffectParameterCollection elements = param.Elements;
        if (elements.Count == 0 ||
            param.ParameterClass != EffectParameterClass.Vector ||
            param.ParameterType != EffectParameterType.Single ||
            param.RowCount != 1)
        {
            return true;
        }

        int copied = 0;
        for (int i = 0; i < elements.Count; i++)
        {
            EffectParameter element = elements[i];
            if (ParameterStateKey(element) < ____stateKey) { continue; }

            ReadOnlySpan<float> values = ((float[])ParameterData(element)).AsSpan(0, element.ColumnCount);
            MemoryMarshal.AsBytes(values).CopyTo(____buffer.AsSpan(offset + i * RegisterSize));
            copied++;
        }

        CopiedElements += copied;
        SkippedElements += elements.Count - copied;
        __result = elements.Count;
        return false;
    }
}
#endif
