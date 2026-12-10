#if CLIENT
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Lights;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientDrawMapAndHudCacheOpt
{
    private const int LightBatchMaxVertices = 32767;
    private const int LightBatchMaxIndices = 196608;
    private const int LightBatchInitialGpuVertices = 4096;
    private const int LightBatchInitialGpuIndices = 16384;
    private const int LightBatchMaxBuckets = 16;
    private const int LightBatchRetainCpuVertCap = 8192;
    private const int LightBatchRetainCpuIndexCap = 32768;
    private const int LightBatchRetainBucketCount = 4;

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "vertices")]
    private static extern ref VertexPositionColorTexture[]? LightVertices(LightSource ls);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "indices")]
    private static extern ref short[]? LightIndices(LightSource ls);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "vertexCount")]
    private static extern ref int LightVertexCount(LightSource ls);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "indexCount")]
    private static extern ref int LightIndexCount(LightSource ls);

#if !WINDOWS
    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_attribsDirty")]
    private static extern ref bool GdAttribsDirty(GraphicsDevice? gd);
#endif

    private sealed class LightTextureBucket
    {
        public Texture2D? Texture;
        public VertexPositionColorTexture[] Verts = Array.Empty<VertexPositionColorTexture>();
        public short[] Indices = Array.Empty<short>();
        public int VertCount;
        public int IndexCount;
    }

    private static readonly List<LightTextureBucket> lightBatchBuckets = new(4);
    private static int lightBatchActiveBucketCount;

    private static WeakReference<GraphicsDevice>? lightBatchBoundDevice;
    private static WeakReference<GraphicsDevice>? lightBatchFailedDevice;
    private static DynamicVertexBuffer? lightBatchGpuVerts;
    private static DynamicIndexBuffer? lightBatchGpuIndices;
    private static int lightBatchGpuVertCap;
    private static int lightBatchGpuIndexCap;

    private static GraphicsDevice? lightBatchGraphics;
    private static BasicEffect? lightBatchEffect;
    private static Matrix lightBatchTransform;
    private static bool lightBatchInBatch;

    internal static long BatchedShadowLights;
    internal static long ShadowLightBatchDraws;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 ComputeLightDiffuse(LightSource light)
    {
        Color c = light.Color;
        float scale = (c.A / 255.0f * light.CurrentBrightness) / 255.0f;
        return new Vector3(c.R * scale, c.G * scale, c.B * scale);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Texture2D? ResolveLightVolumeTexture(LightSource light)
    {
        Sprite? overrideSprite = light.OverrideLightTexture;
        return overrideSprite != null
            ? (SpriteTextureDirect(overrideSprite) ?? overrideSprite.Texture)
            : (LightTextureField(light) ?? LightSource.LightTexture);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MatchesLightBatchDevice(WeakReference<GraphicsDevice>? deviceRef, GraphicsDevice device) =>
        deviceRef != null && deviceRef.TryGetTarget(out GraphicsDevice? target) && ReferenceEquals(target, device);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeNextLightBatchCapacity(int needed, int currentCap, int initialCap, int maxCap) =>
        Math.Min(maxCap, Math.Max(initialCap, Math.Max(needed, currentCap * 2)));

    private static void UnbindAndDisposeLightVertexBuffer(GraphicsDevice? gd, DynamicVertexBuffer? vb)
    {
        if (vb == null) { return; }
        if (gd != null && !gd.IsDisposed)
        {
            try { gd.SetVertexBuffer(null); }
            catch { }
        }
#if !WINDOWS
        GdAttribsDirty(null) = true;
#endif
        try
        {
            if (!vb.IsDisposed) { vb.Dispose(); }
        }
        catch { }
    }

    private static void UnbindAndDisposeLightIndexBuffer(GraphicsDevice? gd, DynamicIndexBuffer? ib)
    {
        if (ib == null) { return; }
        if (gd != null && !gd.IsDisposed)
        {
            try
            {
                if (ReferenceEquals(gd.Indices, ib)) { gd.Indices = null; }
            }
            catch { }
        }
        try
        {
            if (!ib.IsDisposed) { ib.Dispose(); }
        }
        catch { }
    }

    private static void OnLightBatchDeviceInvalidated(object? sender, EventArgs e)
    {
        DisposeLightBatchGpuBuffers();
        lightBatchFailedDevice = null;
    }

    private static void DisposeLightBatchGpuBuffers()
    {
        GraphicsDevice? gd = null;
        if (lightBatchBoundDevice != null)
        {
            lightBatchBoundDevice.TryGetTarget(out gd);
            lightBatchBoundDevice = null;
        }
        if (gd != null)
        {
            try { gd.DeviceResetting -= OnLightBatchDeviceInvalidated; } catch { }
            try { gd.Disposing -= OnLightBatchDeviceInvalidated; } catch { }
        }

        DynamicVertexBuffer? vb = lightBatchGpuVerts;
        lightBatchGpuVerts = null;
        lightBatchGpuVertCap = 0;
        UnbindAndDisposeLightVertexBuffer(gd, vb);

        DynamicIndexBuffer? ib = lightBatchGpuIndices;
        lightBatchGpuIndices = null;
        lightBatchGpuIndexCap = 0;
        UnbindAndDisposeLightIndexBuffer(gd, ib);
    }

    private static bool EnsureLightBatchGpuBuffers(GraphicsDevice graphics, int neededVerts, int neededIndices)
    {
        try
        {
            if (lightBatchGpuVerts == null || lightBatchGpuVerts.IsDisposed || lightBatchGpuVertCap < neededVerts)
            {
                int newVertCap = ComputeNextLightBatchCapacity(neededVerts, lightBatchGpuVertCap, LightBatchInitialGpuVertices, LightBatchMaxVertices);
                var nextVerts = new DynamicVertexBuffer(graphics, VertexPositionColorTexture.VertexDeclaration, newVertCap, BufferUsage.WriteOnly);
                DynamicVertexBuffer? oldVerts = lightBatchGpuVerts;
                lightBatchGpuVerts = nextVerts;
                lightBatchGpuVertCap = newVertCap;
                UnbindAndDisposeLightVertexBuffer(graphics, oldVerts);
            }

            if (lightBatchGpuIndices == null || lightBatchGpuIndices.IsDisposed || lightBatchGpuIndexCap < neededIndices)
            {
                int newIdxCap = ComputeNextLightBatchCapacity(neededIndices, lightBatchGpuIndexCap, LightBatchInitialGpuIndices, LightBatchMaxIndices);
                var nextIndices = new DynamicIndexBuffer(graphics, IndexElementSize.SixteenBits, newIdxCap, BufferUsage.WriteOnly);
                DynamicIndexBuffer? oldIndices = lightBatchGpuIndices;
                lightBatchGpuIndices = nextIndices;
                lightBatchGpuIndexCap = newIdxCap;
                UnbindAndDisposeLightIndexBuffer(graphics, oldIndices);
            }

            return true;
        }
        catch
        {
            DisposeLightBatchGpuBuffers();
            lightBatchFailedDevice = new WeakReference<GraphicsDevice>(graphics);
            return false;
        }
    }

    private static bool TryBeginLightBatch(GraphicsDevice graphics, BasicEffect lightEffect, Matrix transform)
    {
        if (graphics == null || graphics.IsDisposed || lightEffect == null || lightEffect.IsDisposed)
        {
            return false;
        }
        if (MatchesLightBatchDevice(lightBatchFailedDevice, graphics))
        {
            return false;
        }
        if (!lightEffect.VertexColorEnabled || !lightEffect.TextureEnabled || lightEffect.LightingEnabled || lightEffect.Alpha != 1.0f)
        {
            return false;
        }

        if (!MatchesLightBatchDevice(lightBatchBoundDevice, graphics))
        {
            DisposeLightBatchGpuBuffers();
            graphics.DeviceResetting += OnLightBatchDeviceInvalidated;
            graphics.Disposing += OnLightBatchDeviceInvalidated;
            lightBatchBoundDevice = new WeakReference<GraphicsDevice>(graphics);
        }

        if (!EnsureLightBatchGpuBuffers(graphics, LightBatchInitialGpuVertices, LightBatchInitialGpuIndices))
        {
            return false;
        }

        lightBatchActiveBucketCount = 0;
        lightBatchGraphics = graphics;
        lightBatchEffect = lightEffect;
        lightBatchTransform = transform;
        lightBatchInBatch = true;
        return true;
    }

    private static LightTextureBucket? FindOrAddLightBucket(Texture2D tex)
    {
        for (int i = 0; i < lightBatchActiveBucketCount; i++)
        {
            LightTextureBucket b = lightBatchBuckets[i];
            if (ReferenceEquals(b.Texture, tex))
            {
                return b;
            }
        }
        if (lightBatchActiveBucketCount >= LightBatchMaxBuckets)
        {
            return null;
        }
        LightTextureBucket bucket;
        if (lightBatchActiveBucketCount < lightBatchBuckets.Count)
        {
            bucket = lightBatchBuckets[lightBatchActiveBucketCount];
        }
        else
        {
            bucket = new LightTextureBucket();
            lightBatchBuckets.Add(bucket);
        }
        bucket.Texture = tex;
        bucket.VertCount = 0;
        bucket.IndexCount = 0;
        lightBatchActiveBucketCount++;
        return bucket;
    }

    private static void EnsureLightBucketCpuCapacity(LightTextureBucket bucket, int neededVerts, int neededIndices)
    {
        if (bucket.Verts.Length < neededVerts)
        {
            int cap = bucket.Verts.Length == 0 ? 1024 : bucket.Verts.Length * 2;
            while (cap < neededVerts) { cap *= 2; }
            if (cap > LightBatchMaxVertices) { cap = LightBatchMaxVertices; }
            Array.Resize(ref bucket.Verts, cap);
        }
        if (bucket.Indices.Length < neededIndices)
        {
            int cap = bucket.Indices.Length == 0 ? 4096 : bucket.Indices.Length * 2;
            while (cap < neededIndices) { cap *= 2; }
            if (cap > LightBatchMaxIndices) { cap = LightBatchMaxIndices; }
            Array.Resize(ref bucket.Indices, cap);
        }
    }

    private static bool FlushLightBatchBucket(LightTextureBucket bucket)
    {
        int vCount = bucket.VertCount;
        int iCount = bucket.IndexCount;
        Texture2D? tex = bucket.Texture;

        if (vCount <= 0 || iCount < 3 || tex == null || tex.IsDisposed)
        {
            bucket.VertCount = 0;
            bucket.IndexCount = 0;
            return true;
        }

        GraphicsDevice? gd = lightBatchGraphics;
        BasicEffect? eff = lightBatchEffect;
        if (gd == null || gd.IsDisposed || eff == null || eff.IsDisposed)
        {
            return false;
        }

        if (!EnsureLightBatchGpuBuffers(gd, vCount, iCount))
        {
            return false;
        }

        DynamicVertexBuffer? vb = lightBatchGpuVerts;
        DynamicIndexBuffer? ib = lightBatchGpuIndices;
        if (vb == null || ib == null)
        {
            return false;
        }

        try
        {
            vb.SetData(0, bucket.Verts, 0, vCount, VertexPositionColorTexture.VertexDeclaration.VertexStride, SetDataOptions.Discard);
            ib.SetData(0, bucket.Indices, 0, iCount, SetDataOptions.Discard);

            if (eff.World != lightBatchTransform)
            {
                eff.World = lightBatchTransform;
            }
            if (eff.DiffuseColor != Vector3.One)
            {
                eff.DiffuseColor = Vector3.One;
            }
            if (!ReferenceEquals(eff.Texture, tex))
            {
                eff.Texture = tex;
            }
            lightEffectAppliedInLoop = false;
            eff.CurrentTechnique.Passes[0].Apply();

            gd.SetVertexBuffer(vb);
#if !WINDOWS
            if (ReferenceEquals(gd.Indices, ib)) { gd.Indices = null; }
#endif
            gd.Indices = ib;
            try
            {
                gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, iCount / 3);
                ShadowLightBatchDraws++;
            }
            finally
            {
                if (!gd.IsDisposed && ReferenceEquals(gd.Indices, ib))
                {
                    gd.Indices = null;
                }
            }
            return true;
        }
        finally
        {
            bucket.VertCount = 0;
            bucket.IndexCount = 0;
        }
    }

    private static bool TryQueueShadowLight(LightSource light, int vCount, int iCount)
    {
        if (!lightBatchInBatch) { return false; }

        int usableIndices = (iCount / 3) * 3;
        if (vCount <= 0 || usableIndices < 3 || vCount > LightBatchMaxVertices || usableIndices > LightBatchMaxIndices)
        {
            return false;
        }

        VertexPositionColorTexture[]? srcVerts = LightVertices(light);
        short[]? srcIndices = LightIndices(light);
        if (srcVerts == null || srcIndices == null || srcVerts.Length < vCount || srcIndices.Length < usableIndices)
        {
            return false;
        }

        Vector3 diffuse = ComputeLightDiffuse(light);
        float dr = diffuse.X;
        float dg = diffuse.Y;
        float db = diffuse.Z;
        if (!(dr >= 0.0f && dr <= 1.0f && dg >= 0.0f && dg <= 1.0f && db >= 0.0f && db <= 1.0f))
        {
            return false;
        }

        Texture2D? tex = ResolveLightVolumeTexture(light);
        if (tex == null || tex.IsDisposed)
        {
            return false;
        }

        LightTextureBucket? bucket = FindOrAddLightBucket(tex);
        if (bucket == null)
        {
            return false;
        }

        if (bucket.VertCount + vCount > LightBatchMaxVertices || bucket.IndexCount + usableIndices > LightBatchMaxIndices)
        {
            if (!FlushLightBatchBucket(bucket))
            {
                lightBatchInBatch = false;
                return false;
            }
        }

        EnsureLightBucketCpuCapacity(bucket, bucket.VertCount + vCount, bucket.IndexCount + usableIndices);

        Submarine? parentSub = light.ParentSub;
        Vector2 trans = LightTranslateVertices(light);
        float dx = (parentSub != null ? parentSub.DrawPosition.X : 0.0f) + trans.X;
        float dy = (parentSub != null ? parentSub.DrawPosition.Y : 0.0f) + trans.Y;

        Color fullColor = new Color(
            (byte)(255.0f * dr + 0.5f),
            (byte)(255.0f * dg + 0.5f),
            (byte)(255.0f * db + 0.5f),
            (byte)255);
        Color fadeColor = new Color(fullColor.R, fullColor.G, fullColor.B, (byte)0);

        int baseVert = bucket.VertCount;
        VertexPositionColorTexture[] dstVerts = bucket.Verts;
        for (int i = 0; i < vCount; i++)
        {
            ref readonly VertexPositionColorTexture src = ref srcVerts[i];
            ref VertexPositionColorTexture dst = ref dstVerts[baseVert + i];
            dst.Position.X = src.Position.X + dx;
            dst.Position.Y = src.Position.Y + dy;
            dst.Position.Z = src.Position.Z;
            uint packed = src.Color.PackedValue;
            if (packed == 0xFFFFFFFFu)
            {
                dst.Color = fullColor;
            }
            else if (packed == 0x00FFFFFFu)
            {
                dst.Color = fadeColor;
            }
            else if (packed == 0u)
            {
                dst.Color = default;
            }
            else
            {
                dst.Color = new Color(
                    (byte)(src.Color.R * dr + 0.5f),
                    (byte)(src.Color.G * dg + 0.5f),
                    (byte)(src.Color.B * db + 0.5f),
                    src.Color.A);
            }
            dst.TextureCoordinate = src.TextureCoordinate;
        }

        int baseIdx = bucket.IndexCount;
        short[] dstIndices = bucket.Indices;
        for (int i = 0; i < usableIndices; i++)
        {
            dstIndices[baseIdx + i] = (short)(srcIndices[i] + baseVert);
        }

        bucket.VertCount = baseVert + vCount;
        bucket.IndexCount = baseIdx + usableIndices;
        BatchedShadowLights++;
        return true;
    }

    private static void DrawActiveLightVolumes(
        GraphicsDevice graphics,
        SpriteBatch spriteBatch,
        BasicEffect lightEffect,
        Matrix transform,
        List<LightSource> activeLights,
        ref int recalcCount)
    {
        bool batchShadow = canBatchShadowLights && TryBeginLightBatch(graphics, lightEffect, transform);
        inContiguousLightVolumeLoop = true;
        lightEffectAppliedInLoop = false;
        try
        {
            for (int i = 0; i < activeLights.Count; i++)
            {
                LightSource light = activeLights[i];
                if (light.IsBackground || light.CurrentBrightness <= 0.0f) { continue; }
                if (!batchShadow || !lightBatchInBatch)
                {
                    light.DrawLightVolume(spriteBatch, lightEffect, transform, recalcCount < 5, ref recalcCount);
                    continue;
                }
                if (light.Range < 1.0f || light.Color.A < 1) { continue; }
                if (!light.CastShadows)
                {
                    light.DrawLightVolume(spriteBatch, lightEffect, transform, recalcCount < 5, ref recalcCount);
                    continue;
                }
                if (!light.NeedsRecalculation)
                {
                    LightCheckConvexHullsInRange(light);
                }
                if (light.NeedsRecalculation && recalcCount < 5)
                {
                    light.DrawLightVolume(spriteBatch, lightEffect, transform, true, ref recalcCount);
                    continue;
                }
                int vCount = LightVertexCount(light);
                int iCount = LightIndexCount(light);
                if (vCount <= 0 || iCount < 3) { continue; }
                if (!TryQueueShadowLight(light, vCount, iCount))
                {
                    light.DrawLightVolume(spriteBatch, lightEffect, transform, false, ref recalcCount);
                }
            }
            if (batchShadow && lightBatchInBatch)
            {
                FlushLightBatch();
            }
        }
        finally
        {
            if (batchShadow)
            {
                EndLightBatch();
            }
            inContiguousLightVolumeLoop = false;
            lightEffectAppliedInLoop = false;
        }
    }

    private static void FlushLightBatch()
    {
        if (!lightBatchInBatch) { return; }
        for (int i = 0; i < lightBatchActiveBucketCount; i++)
        {
            LightTextureBucket b = lightBatchBuckets[i];
            if (b.VertCount > 0 && b.IndexCount >= 3)
            {
                if (!FlushLightBatchBucket(b))
                {
                    lightBatchInBatch = false;
                    return;
                }
            }
        }
    }

    private static void EndLightBatch()
    {
        for (int i = 0; i < lightBatchActiveBucketCount; i++)
        {
            LightTextureBucket b = lightBatchBuckets[i];
            b.Texture = null;
            b.VertCount = 0;
            b.IndexCount = 0;
        }
        lightBatchActiveBucketCount = 0;
        lightBatchGraphics = null;
        lightBatchEffect = null;
        lightBatchInBatch = false;
    }

    private static void OnLightBatchRoundBoundary()
    {
        EndLightBatch();
        if (lightBatchBuckets.Count > LightBatchRetainBucketCount)
        {
            lightBatchBuckets.RemoveRange(LightBatchRetainBucketCount, lightBatchBuckets.Count - LightBatchRetainBucketCount);
        }
        for (int i = 0; i < lightBatchBuckets.Count; i++)
        {
            LightTextureBucket b = lightBatchBuckets[i];
            b.Texture = null;
            b.VertCount = 0;
            b.IndexCount = 0;
            if (b.Verts.Length > LightBatchRetainCpuVertCap)
            {
                b.Verts = Array.Empty<VertexPositionColorTexture>();
            }
            if (b.Indices.Length > LightBatchRetainCpuIndexCap)
            {
                b.Indices = Array.Empty<short>();
            }
        }
    }

    private static void OnLightBatchUnpatched()
    {
        EndLightBatch();
        DisposeLightBatchGpuBuffers();
        lightBatchFailedDevice = null;
        lightBatchBuckets.Clear();
        ResetLightBatchCounters();
    }

    private static void ResetLightBatchCounters()
    {
        BatchedShadowLights = 0;
        ShadowLightBatchDraws = 0;
    }
}
#endif
