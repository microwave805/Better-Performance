#if CLIENT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientSpriteBatcherOpt
{
#if WINDOWS
    private const int MinUserVertexBufferVerts = 16384;
    private delegate int SetUserVertexBufferDelegate(GraphicsDevice device, VertexPositionColorTexture[] vertexData, int vertexOffset, int vertexCount, VertexDeclaration vertexDecl);
    private delegate void Dx11StreakDrawDelegate(object d3dContext, Texture2D tex, int indexCount, int baseVertex);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_userVertexBuffers")]
    private static extern ref Dictionary<VertexDeclaration, DynamicVertexBuffer> GdUserVertexBuffers(GraphicsDevice gd);

    private readonly struct VertexUploadContext
    {
        public readonly SetUserVertexBufferDelegate SetVb;

        public VertexUploadContext(SetUserVertexBufferDelegate setVb)
        {
            SetVb = setVb;
        }
    }

    private static SetUserVertexBufferDelegate? setUserVertexBuffer;
    private static Func<GraphicsDevice, object?>? gdGetD3dContext;
    private static Dx11StreakDrawDelegate? dx11StreakDraw;

    private static bool HasVertexUploadBinding => setUserVertexBuffer != null;
    private static bool HasDx11Streak => gdGetD3dContext != null && dx11StreakDraw != null;

    private static Func<TOwner, TField> EmitFieldGetter<TOwner, TField>(FieldInfo field, string name)
    {
        var dm = new DynamicMethod(name, typeof(TField), new[] { typeof(TOwner) }, typeof(TOwner), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        return (Func<TOwner, TField>)dm.CreateDelegate(typeof(Func<TOwner, TField>));
    }

    private static void InitVertexUploadBindings()
    {
        MethodInfo[] gdMethods = typeof(GraphicsDevice).GetMethods(AF);
        for (int i = 0; i < gdMethods.Length; i++)
        {
            MethodInfo m = gdMethods[i];
            if (m.Name != "SetUserVertexBuffer" || !m.IsGenericMethodDefinition || m.ReturnType != typeof(int)) { continue; }
            ParameterInfo[] pars = m.GetParameters();
            if (m.GetGenericArguments().Length == 1 && pars.Length == 4 &&
                pars[0].ParameterType.IsArray && pars[1].ParameterType == typeof(int) &&
                pars[2].ParameterType == typeof(int) && pars[3].ParameterType == typeof(VertexDeclaration))
            {
                setUserVertexBuffer = (SetUserVertexBufferDelegate)Delegate.CreateDelegate(
                    typeof(SetUserVertexBufferDelegate), m.MakeGenericMethod(typeof(VertexPositionColorTexture)));
                return;
            }
        }
    }

    private static void ResetVertexUploadBindings()
    {
        setUserVertexBuffer = null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EnsureMinUserVertexBufferCapacity(GraphicsDevice device, VertexDeclaration vdecl, int minRequiredVerts)
    {
        int targetMin = minRequiredVerts > MinUserVertexBufferVerts ? minRequiredVerts : MinUserVertexBufferVerts;
        Dictionary<VertexDeclaration, DynamicVertexBuffer> userVbs = GdUserVertexBuffers(device);
        if (!userVbs.TryGetValue(vdecl, out DynamicVertexBuffer? vb) || vb == null || vb.IsDisposed || vb.VertexCount < targetMin)
        {
            if (vb != null && !vb.IsDisposed) { vb.Dispose(); }
            vb = new DynamicVertexBuffer(device, vdecl, targetMin, BufferUsage.WriteOnly);
            userVbs[vdecl] = vb;
            GrownUserVertexBuffers++;
        }
    }

    private static void DisposePlatformVertexBuffers(GraphicsDevice? dev)
    {
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryPrepareVertexUpload(GraphicsDevice device, VertexDeclaration vdecl, int initialChunkVerts, out VertexUploadContext ctx)
    {
        SetUserVertexBufferDelegate? setVb = setUserVertexBuffer;
        if (setVb == null)
        {
            ctx = default;
            return false;
        }
        ctx = new VertexUploadContext(setVb);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUploadVertexChunk(
        in VertexUploadContext ctx,
        GraphicsDevice device,
        VertexDeclaration vdecl,
        VertexPositionColorTexture[] vertArray,
        int totalVerts,
        IndexBuffer ib,
        out int baseVertex)
    {
        EnsureMinUserVertexBufferCapacity(device, vdecl, totalVerts + 1);
        baseVertex = ctx.SetVb(device, vertArray, 0, totalVerts, vdecl);
        device.Indices = ib;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EndChunkIndices(GraphicsDevice device)
    {
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryDrawSingleUpload(
        GraphicsDevice device,
        VertexPositionColorTexture[] vertexData,
        int numVertices,
        int primitiveCount,
        VertexDeclaration vertexDeclaration,
        IndexBuffer ib)
    {
        SetUserVertexBufferDelegate? setVb = setUserVertexBuffer;
        if (setVb == null) { return false; }
        EnsureMinUserVertexBufferCapacity(device, vertexDeclaration, numVertices + 1);
        int baseVertex = setVb(device, vertexData, 0, numVertices, vertexDeclaration);
        device.Indices = ib;
        device.DrawIndexedPrimitives(PrimitiveType.TriangleList, baseVertex, 0, primitiveCount);
        StaticIndexBufferDraws++;
        return true;
    }

    private static void InitDx11StreakHelpers()
    {
        try
        {
            FieldInfo? fD3dContext = typeof(GraphicsDevice).GetField("_d3dContext", AF);
            if (fD3dContext == null || fD3dContext.FieldType.IsValueType) { return; }

            Type d3dCtxType = fD3dContext.FieldType;
            MethodInfo? mGetPixelShader = d3dCtxType.GetProperty("PixelShader", AF)?.GetGetMethod(true);
            MethodInfo? mGetSrv = typeof(Texture).GetMethod("GetShaderResourceView", AF, null, Type.EmptyTypes, null);
            MethodInfo? mDrawIndexed = d3dCtxType.GetMethod("DrawIndexed", AF, null, new[] { typeof(int), typeof(int), typeof(int) }, null);
            if (mGetPixelShader == null || mGetSrv == null || mDrawIndexed == null) { return; }

            MethodInfo? mSetSrv = mGetPixelShader.ReturnType.GetMethod("SetShaderResource", AF, null, new[] { typeof(int), mGetSrv.ReturnType }, null);
            if (mSetSrv == null) { return; }

            Func<GraphicsDevice, object?> getCtx = EmitFieldGetter<GraphicsDevice, object?>(fD3dContext, "BaroTurbo_GdGetD3dContext");
            var dm = new DynamicMethod(
                "BaroTurbo_Dx11StreakDraw", typeof(void),
                new[] { typeof(object), typeof(Texture2D), typeof(int), typeof(int) },
                typeof(GraphicsDevice), skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            LocalBuilder locCtx = il.DeclareLocal(d3dCtxType);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, d3dCtxType);
            il.Emit(OpCodes.Stloc, locCtx);
            il.Emit(OpCodes.Ldloc, locCtx);
            il.Emit(OpCodes.Callvirt, mGetPixelShader);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(mGetSrv.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, mGetSrv);
            il.Emit(OpCodes.Callvirt, mSetSrv);
            il.Emit(OpCodes.Ldloc, locCtx);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Callvirt, mDrawIndexed);
            il.Emit(OpCodes.Ret);

            dx11StreakDraw = (Dx11StreakDrawDelegate)dm.CreateDelegate(typeof(Dx11StreakDrawDelegate));
            gdGetD3dContext = getCtx;
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientSpriteBatcherOpt DX11 streak bind failed: {ex.Message}");
        }
    }

    private static void ResetDx11StreakBindings()
    {
        gdGetD3dContext = null;
        dx11StreakDraw = null;
    }

    private static int ExecuteDx11Streak(
        GraphicsDevice device,
        SpriteRun[] runs,
        int runIndex,
        int runCount,
        int baseVertex,
        Texture2D? initialTex,
        Effect? eff)
    {
        Func<GraphicsDevice, object?>? getD3dCtx = gdGetD3dContext;
        Dx11StreakDrawDelegate? streakDraw = dx11StreakDraw;
        if (getD3dCtx == null || streakDraw == null) { return runIndex; }

        int streakEnd = runIndex;
        for (int k = runIndex + 1; k < runCount; k++)
        {
            ref SpriteRun next = ref runs[k];
            Texture2D? nextTex = next.Texture;
            if (nextTex == null || nextTex.IsDisposed) { break; }
            Effect? nextEff = next.Effect.Effect;
            if (eff == null ? nextEff != null : (!ReferenceEquals(nextEff, eff) || next.Effect.Params != null)) { break; }
            streakEnd = k;
        }

        if (streakEnd <= runIndex) { return runIndex; }

        object? d3dContext = getD3dCtx(device);
        if (d3dContext == null) { return runIndex; }

        long streakDraws = 0;
        long streakPrims = 0;
        long streakTexSwitches = 0;
        Texture2D? prevTex = initialTex;
        Texture2D lastStreakTex = prevTex!;

        try
        {
            lock (d3dContext)
            {
                for (int k = runIndex + 1; k <= streakEnd; k++)
                {
                    ref SpriteRun next = ref runs[k];
                    Texture2D nextTex = next.Texture!;
                    int nextQuads = next.QuadCount;
                    streakDraw(d3dContext, nextTex, nextQuads * 6, baseVertex + next.StartVert);
                    streakDraws++;
                    streakPrims += nextQuads * 2;
                    if (!ReferenceEquals(nextTex, prevTex))
                    {
                        streakTexSwitches++;
                        prevTex = nextTex;
                    }
                    lastStreakTex = nextTex;
                }
            }
        }
        finally
        {
            if (streakDraws > 0)
            {
                device.Textures[0] = lastStreakTex;
                AddDrawMetrics(device, streakDraws, streakPrims, streakTexSwitches);
                Dx11StreakDraws += streakDraws;
                StaticIndexBufferDraws += streakDraws;
                if (eff == null) { SkippedDefaultPassApplies += streakDraws; }
                else { SkippedCustomPassApplies += streakDraws; }
            }
        }

        return streakEnd;
    }
#else
    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_attribsDirty")]
    private static extern ref bool GdAttribsDirty(GraphicsDevice? gd);

    private static readonly int[] OpenGlVbBuckets = { 256, 1024, 4096, 16384, 65536 };
    private static readonly DynamicVertexBuffer?[] openGlUserVbs = new DynamicVertexBuffer?[OpenGlVbBuckets.Length];

    private readonly struct VertexUploadContext
    {
        public readonly DynamicVertexBuffer InitialVb;
        public readonly int InitialVerts;

        public VertexUploadContext(DynamicVertexBuffer initialVb, int initialVerts)
        {
            InitialVb = initialVb;
            InitialVerts = initialVerts;
        }
    }

    private static bool HasVertexUploadBinding => true;
    private static bool HasDx11Streak => false;

    private static void InitVertexUploadBindings()
    {
    }

    private static void ResetVertexUploadBindings()
    {
    }

    private static void DisposePlatformVertexBuffers(GraphicsDevice? dev)
    {
        bool hasAnyVb = false;
        for (int i = 0; i < openGlUserVbs.Length; i++)
        {
            if (openGlUserVbs[i] != null)
            {
                hasAnyVb = true;
                break;
            }
        }

        if (hasAnyVb)
        {
            if (dev != null && !dev.IsDisposed)
            {
                try { dev.SetVertexBuffer(null); }
                catch (ObjectDisposedException) { }
            }
            GdAttribsDirty(null) = true;
        }

        for (int i = 0; i < openGlUserVbs.Length; i++)
        {
            DynamicVertexBuffer? vb = openGlUserVbs[i];
            openGlUserVbs[i] = null;
            if (vb != null)
            {
                try { if (!vb.IsDisposed) { vb.Dispose(); } }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private static DynamicVertexBuffer? GetOrCreateOpenGlVertexBuffer(GraphicsDevice device, VertexDeclaration vdecl, int requiredVerts)
    {
        if (requiredVerts <= 0 || requiredVerts > OpenGlVbBuckets[^1] || device.IsDisposed) { return null; }
        if (staticIbDevice == null || !staticIbDevice.TryGetTarget(out GraphicsDevice? cachedDev) || !ReferenceEquals(cachedDev, device))
        {
            return null;
        }

        int bucketIdx = 0;
        while (bucketIdx < OpenGlVbBuckets.Length - 1 && OpenGlVbBuckets[bucketIdx] < requiredVerts)
        {
            bucketIdx++;
        }

        DynamicVertexBuffer? vb = openGlUserVbs[bucketIdx];
        if (vb != null && !vb.IsDisposed && ReferenceEquals(vb.GraphicsDevice, device) && ReferenceEquals(vb.VertexDeclaration, vdecl))
        {
            return vb;
        }

        if (vb != null)
        {
            openGlUserVbs[bucketIdx] = null;
            if (!device.IsDisposed)
            {
                try { device.SetVertexBuffer(null); }
                catch (ObjectDisposedException) { }
            }
            GdAttribsDirty(null) = true;
            try { if (!vb.IsDisposed) { vb.Dispose(); } }
            catch (ObjectDisposedException) { }
        }

        try
        {
            vb = new DynamicVertexBuffer(device, vdecl, OpenGlVbBuckets[bucketIdx], BufferUsage.WriteOnly);
            openGlUserVbs[bucketIdx] = vb;
            GrownUserVertexBuffers++;
            return vb;
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientSpriteBatcherOpt OpenGL DynamicVertexBuffer({OpenGlVbBuckets[bucketIdx]}) creation failed: {ex.Message}");
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryPrepareVertexUpload(GraphicsDevice device, VertexDeclaration vdecl, int initialChunkVerts, out VertexUploadContext ctx)
    {
        DynamicVertexBuffer? initialVb = GetOrCreateOpenGlVertexBuffer(device, vdecl, initialChunkVerts);
        if (initialVb == null)
        {
            ctx = default;
            return false;
        }
        ctx = new VertexUploadContext(initialVb, initialChunkVerts);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUploadVertexChunk(
        in VertexUploadContext ctx,
        GraphicsDevice device,
        VertexDeclaration vdecl,
        VertexPositionColorTexture[] vertArray,
        int totalVerts,
        IndexBuffer ib,
        out int baseVertex)
    {
        DynamicVertexBuffer? glVb;
        if (totalVerts == ctx.InitialVerts && !ctx.InitialVb.IsDisposed)
        {
            glVb = ctx.InitialVb;
        }
        else
        {
            glVb = GetOrCreateOpenGlVertexBuffer(device, vdecl, totalVerts);
            if (glVb == null && !ctx.InitialVb.IsDisposed && ctx.InitialVb.VertexCount >= totalVerts)
            {
                glVb = ctx.InitialVb;
            }
        }

        if (glVb == null || device.IsDisposed)
        {
            baseVertex = 0;
            return false;
        }

        glVb.SetData(0, vertArray, 0, totalVerts, vdecl.VertexStride, SetDataOptions.Discard);
        device.SetVertexBuffer(glVb);
        if (ReferenceEquals(device.Indices, ib)) { device.Indices = null; }
        device.Indices = ib;
        baseVertex = 0;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EndChunkIndices(GraphicsDevice device)
    {
        IndexBuffer? ib = staticIndexBuffer;
        if (ib != null && !device.IsDisposed && ReferenceEquals(device.Indices, ib))
        {
            device.Indices = null;
        }
    }

    private static bool TryDrawSingleUpload(
        GraphicsDevice device,
        VertexPositionColorTexture[] vertexData,
        int numVertices,
        int primitiveCount,
        VertexDeclaration vertexDeclaration,
        IndexBuffer ib)
    {
        DynamicVertexBuffer? glVb = GetOrCreateOpenGlVertexBuffer(device, vertexDeclaration, numVertices);
        if (glVb == null || device.IsDisposed) { return false; }

        glVb.SetData(0, vertexData, 0, numVertices, vertexDeclaration.VertexStride, SetDataOptions.Discard);
        device.SetVertexBuffer(glVb);
        if (ReferenceEquals(device.Indices, ib)) { device.Indices = null; }
        device.Indices = ib;
        try
        {
            device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, primitiveCount);
            StaticIndexBufferDraws++;
        }
        finally
        {
            EndChunkIndices(device);
        }
        return true;
    }

    private static void InitDx11StreakHelpers()
    {
    }

    private static void ResetDx11StreakBindings()
    {
    }

    private static int ExecuteDx11Streak(
        GraphicsDevice device,
        SpriteRun[] runs,
        int runIndex,
        int runCount,
        int baseVertex,
        Texture2D? initialTex,
        Effect? eff) => runIndex;
#endif
}
#endif
