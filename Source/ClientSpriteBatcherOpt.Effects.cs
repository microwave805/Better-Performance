#if CLIENT
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientSpriteBatcherOpt
{
    private static readonly ConditionalWeakTable<Effect, Dictionary<string, EffectParameter>> effectParamMaps = new();
    private static (EffectParameter? Param, object? Value)[]? resolvedEffectParams;

    private struct BatchEffectTracker
    {
        public bool DefaultPassActive;
        public bool DefaultVsDirty;
        public bool CustomStateDirty;
        public Effect? ActiveCustomEffect;
        public Dictionary<string, object>? ActiveCustomParams;

        public BatchEffectTracker(SpriteSortMode sortMode)
        {
            DefaultPassActive = sortMode != SpriteSortMode.Immediate;
            DefaultVsDirty = !DefaultPassActive;
            CustomStateDirty = false;
            ActiveCustomEffect = null;
            ActiveCustomParams = null;
        }

        private void ResetCustomState()
        {
            ActiveCustomEffect = null;
            ActiveCustomParams = null;
        }

        public bool DrawRun(GraphicsDevice device, EffectPass defaultSpritePass, ref SpriteRun run, int drawBaseVertex, int primCount, bool hasDx11Streak)
        {
            Effect? eff = run.Effect.Effect;
            if (eff == null)
            {
                if (!DefaultPassActive)
                {
                    defaultSpritePass.Apply();
                    DefaultPassActive = true;
                    DefaultVsDirty = false;
                    CustomStateDirty = false;
                    ResetCustomState();
                }
                else { SkippedDefaultPassApplies++; }

                device.Textures[0] = run.Texture;
                device.DrawIndexedPrimitives(PrimitiveType.TriangleList, drawBaseVertex, 0, primCount);
                StaticIndexBufferDraws++;
                return hasDx11Streak;
            }

            EffectPassCollection passes = eff.CurrentTechnique.Passes;
            int passCount = passes.Count;
            if (passCount == 1)
            {
                EffectPass pass0 = passes[0];
                bool passHasVs = PassHasVertexShader(pass0);
                bool passHasState = PassHasDeviceState(pass0);

                if (!passHasVs && !DefaultPassActive && DefaultVsDirty)
                {
                    defaultSpritePass.Apply();
                    DefaultVsDirty = false;
                    ResetCustomState();
                }

                bool isPlainEffect = eff.GetType() == typeof(Effect);
                Dictionary<string, object>? runParams = run.Effect.Params;
                if (!isPlainEffect || !ReferenceEquals(eff, ActiveCustomEffect) || !ReferenceEquals(runParams, ActiveCustomParams))
                {
                    if (runParams != null && !TryApplyEffectParamsFast(eff, runParams)) { EffectWithParamsApply(ref run.Effect); }
                    else { pass0.Apply(); }
                    ActiveCustomEffect = isPlainEffect ? eff : null;
                    ActiveCustomParams = isPlainEffect ? runParams : null;
                }
                else { SkippedCustomPassApplies++; }

                DefaultPassActive = false;
                if (passHasVs) { DefaultVsDirty = true; }
                if (passHasState) { CustomStateDirty = true; }

                device.Textures[0] = run.Texture;
                device.DrawIndexedPrimitives(PrimitiveType.TriangleList, drawBaseVertex, 0, primCount);
                StaticIndexBufferDraws++;
                return hasDx11Streak && isPlainEffect && !CustomStateDirty && runParams == null;
            }

            if (!DefaultPassActive) { defaultSpritePass.Apply(); }

            bool paramsAppliedWithPass0 = false;
            if (run.Effect.Params != null && !TryApplyEffectParamsFast(eff, run.Effect.Params) && passCount > 0)
            {
                EffectWithParamsApply(ref run.Effect);
                paramsAppliedWithPass0 = true;
            }

            for (int p = 0; p < passCount; p++)
            {
                if (p > 0 || !paramsAppliedWithPass0) { passes[p].Apply(); }
                device.Textures[0] = run.Texture;
                device.DrawIndexedPrimitives(PrimitiveType.TriangleList, drawBaseVertex, 0, primCount);
                StaticIndexBufferDraws++;
            }

            DefaultPassActive = false;
            DefaultVsDirty = true;
            CustomStateDirty = true;
            ResetCustomState();
            return false;
        }
    }

    private static void ResetEffectParamCaches()
    {
        effectParamMaps.Clear();
        resolvedEffectParams = null;
    }

    private static Dictionary<string, EffectParameter> GetEffectParamMap(Effect eff)
    {
        if (!effectParamMaps.TryGetValue(eff, out Dictionary<string, EffectParameter>? map))
        {
            EffectParameterCollection pars = eff.Parameters;
            int n = pars.Count;
            map = new Dictionary<string, EffectParameter>(n, StringComparer.Ordinal);
            for (int i = 0; i < n; i++)
            {
                EffectParameter p = pars[i];
                if (!string.IsNullOrWhiteSpace(p.Name)) { map[p.Name] = p; }
            }
            effectParamMaps.AddOrUpdate(eff, map);
        }
        return map;
    }

    private static bool IsTextureParameter(EffectParameter param) => param.ParameterType is
        EffectParameterType.Texture or
        EffectParameterType.Texture1D or
        EffectParameterType.Texture2D or
        EffectParameterType.Texture3D or
        EffectParameterType.TextureCube;

    private static bool CanSetEffectParamFast(EffectParameter param, object? value) => value switch
    {
        null => IsTextureParameter(param),
        Texture or float or Vector2 or Vector3 or Vector4 or Matrix or int or bool or float[] or Vector2[] or Vector3[] or Vector4[] or Matrix[] or Quaternion => true,
        _ => false
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool FloatBitsEqual(float a, float b) =>
        BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasFlatParamData(EffectParameter param, int minComponents) =>
        param.Elements is not { Count: > 0 } &&
        param.StructureMembers is not { Count: > 0 } &&
        param.RowCount * param.ColumnCount >= minComponents;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MatrixBitsEqual(in Matrix a, in Matrix b) =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in a), 1))
            .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in b), 1)));

    private static void SetTextureParamIfChanged(EffectParameter param, Texture? tex)
    {
        if (param.ParameterClass == EffectParameterClass.Object)
        {
            switch (param.ParameterType)
            {
                case EffectParameterType.Texture2D:
                    if (ReferenceEquals(param.GetValueTexture2D(), tex)) { return; }
                    break;
                case EffectParameterType.Texture3D:
                    if (ReferenceEquals(param.GetValueTexture3D(), tex)) { return; }
                    break;
                case EffectParameterType.TextureCube:
                    if (ReferenceEquals(param.GetValueTextureCube(), tex)) { return; }
                    break;
            }
        }
        param.SetValue(tex!);
    }

    private static void SetEffectParamIfChanged(EffectParameter param, object? value)
    {
        switch (value)
        {
            case null:
                SetTextureParamIfChanged(param, null);
                break;
            case Texture tex:
                SetTextureParamIfChanged(param, tex);
                break;
            case float f:
                if (param.ParameterClass == EffectParameterClass.Scalar &&
                    param.ParameterType == EffectParameterType.Single &&
                    HasFlatParamData(param, 1) &&
                    FloatBitsEqual(param.GetValueSingle(), f))
                {
                    return;
                }
                param.SetValue(f);
                break;
            case Vector2 v2:
                if (param.ParameterClass == EffectParameterClass.Vector &&
                    param.ParameterType == EffectParameterType.Single &&
                    HasFlatParamData(param, 2))
                {
                    Vector2 cur = param.GetValueVector2();
                    if (FloatBitsEqual(cur.X, v2.X) && FloatBitsEqual(cur.Y, v2.Y)) { return; }
                }
                param.SetValue(v2);
                break;
            case Vector3 v3:
                if (param.ParameterClass == EffectParameterClass.Vector &&
                    param.ParameterType == EffectParameterType.Single &&
                    HasFlatParamData(param, 3))
                {
                    Vector3 cur = param.GetValueVector3();
                    if (FloatBitsEqual(cur.X, v3.X) && FloatBitsEqual(cur.Y, v3.Y) && FloatBitsEqual(cur.Z, v3.Z)) { return; }
                }
                param.SetValue(v3);
                break;
            case Vector4 v4:
                if (param.ParameterClass == EffectParameterClass.Vector &&
                    param.ParameterType == EffectParameterType.Single &&
                    HasFlatParamData(param, 4))
                {
                    Vector4 cur = param.GetValueVector4();
                    if (FloatBitsEqual(cur.X, v4.X) && FloatBitsEqual(cur.Y, v4.Y) &&
                        FloatBitsEqual(cur.Z, v4.Z) && FloatBitsEqual(cur.W, v4.W))
                    {
                        return;
                    }
                }
                param.SetValue(v4);
                break;
            case Matrix m:
                if (param.ParameterClass == EffectParameterClass.Matrix &&
                    param.ParameterType == EffectParameterType.Single &&
                    param.RowCount == 4 && param.ColumnCount == 4 &&
                    HasFlatParamData(param, 16))
                {
                    Matrix cur = param.GetValueMatrix();
                    if (MatrixBitsEqual(in cur, in m)) { return; }
                }
                param.SetValue(m);
                break;
            case int iv:
                if (param.ParameterClass == EffectParameterClass.Scalar &&
                    param.ParameterType == EffectParameterType.Int32 &&
                    HasFlatParamData(param, 1) &&
                    param.GetValueInt32() == iv)
                {
                    return;
                }
                param.SetValue(iv);
                break;
            case bool b:
                if (param.ParameterClass == EffectParameterClass.Scalar &&
                    param.ParameterType == EffectParameterType.Bool &&
                    HasFlatParamData(param, 1) &&
                    param.GetValueBoolean() == b)
                {
                    return;
                }
                param.SetValue(b);
                break;
            case float[] fa: param.SetValue(fa); break;
            case Vector2[] v2a: param.SetValue(v2a); break;
            case Vector3[] v3a: param.SetValue(v3a); break;
            case Vector4[] v4a: param.SetValue(v4a); break;
            case Matrix[] ma: param.SetValue(ma); break;
            case Quaternion q: param.SetValue(q); break;
        }
    }

    private static bool TryApplyEffectParamsFast(Effect eff, Dictionary<string, object> dict)
    {
        int count = dict.Count;
        if (count == 0) { return true; }

        Dictionary<string, EffectParameter> map = GetEffectParamMap(eff);
        if (count == 1)
        {
            foreach (KeyValuePair<string, object> kv in dict)
            {
                if (!map.TryGetValue(kv.Key, out EffectParameter? param) || !CanSetEffectParamFast(param, kv.Value))
                {
                    return false;
                }
                SetEffectParamIfChanged(param, kv.Value);
                return true;
            }
        }

        (EffectParameter? Param, object? Value)[]? resolved = resolvedEffectParams;
        if (resolved == null || resolved.Length < count)
        {
            int cap = resolved == null ? 8 : resolved.Length;
            while (cap < count) { cap <<= 1; }
            resolved = new (EffectParameter?, object?)[cap];
            resolvedEffectParams = resolved;
        }

        int idx = 0;
        bool ok = true;
        try
        {
            foreach (KeyValuePair<string, object> kv in dict)
            {
                if (!map.TryGetValue(kv.Key, out EffectParameter? param) || !CanSetEffectParamFast(param, kv.Value))
                {
                    ok = false;
                    break;
                }
                resolved[idx++] = (param, kv.Value);
            }

            if (ok)
            {
                for (int i = 0; i < idx; i++)
                {
                    SetEffectParamIfChanged(resolved[i].Param!, resolved[i].Value);
                }
            }
        }
        finally
        {
            Array.Clear(resolved, 0, idx);
        }

        return ok;
    }
}
#endif
