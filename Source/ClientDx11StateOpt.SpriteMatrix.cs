#if CLIENT
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;
using XnaMatrix = Microsoft.Xna.Framework.Matrix;

namespace BaroTurbo;

internal sealed partial class ClientDx11StateOpt
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_blendState")]
    private static extern ref BlendState SbBlendState(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_depthStencilState")]
    private static extern ref DepthStencilState SbDepthStencilState(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_rasterizerState")]
    private static extern ref RasterizerState SbRasterizerState(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_samplerState")]
    private static extern ref SamplerState SbSamplerState(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_lastViewport")]
    private static extern ref Viewport SbLastViewport(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_projection")]
    private static extern ref XnaMatrix SbProjection(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_matrix")]
    private static extern ref XnaMatrix? SbMatrix(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_matrixTransform")]
    private static extern ref EffectParameter SbMatrixTransform(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_spriteEffect")]
    private static extern ref Effect SbSpriteEffect(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_spritePass")]
    private static extern ref EffectPass SbSpritePass(SpriteBatch sb);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "NeedsHalfPixelOffset")]
    internal static extern ref bool SbNeedsHalfPixelOffset(SpriteBatch? _);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "matrixParam")]
    private static extern ref EffectParameter SeMatrixParam(SpriteEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_StateKey")]
    private static extern ulong EpGetStateKey(EffectParameter ep);

    private sealed class SpriteMatrixCacheState
    {
        public bool Valid;
        public int Epoch;
        public int ViewportW;
        public int ViewportH;
        public bool NeedsHalfPixel;
        public bool HasMatrix;
        public XnaMatrix Matrix;
        public ulong StateKey;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SpriteMatrixCacheState? GetOrCreate<T>(
            T instance,
            ConditionalWeakTable<T, SpriteMatrixCacheState>? table,
            ref T? lastInstance,
            ref SpriteMatrixCacheState? lastState)
            where T : class
        {
            if (ReferenceEquals(lastInstance, instance))
            {
                return lastState;
            }
            SpriteMatrixCacheState? st = table?.GetOrCreateValue(instance);
            if (st != null)
            {
                lastInstance = instance;
                lastState = st;
            }
            return st;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MatchesHeader(int epoch, int viewportW, int viewportH, bool halfPixel)
        {
            return Valid
                && Epoch == epoch
                && ViewportW == viewportW
                && ViewportH == viewportH
                && NeedsHalfPixel == halfPixel;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MatchesEffect(int epoch, int viewportW, int viewportH, bool halfPixel, EffectParameter matrixParam)
        {
            return MatchesHeader(epoch, viewportW, viewportH, halfPixel)
                && EpGetStateKey(matrixParam) == StateKey;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MatchesBatch(
            int epoch,
            int viewportW,
            int viewportH,
            bool halfPixel,
            bool hasMatrix,
            in XnaMatrix matrix,
            EffectParameter matrixParam)
        {
            return MatchesHeader(epoch, viewportW, viewportH, halfPixel)
                && HasMatrix == hasMatrix
                && (!hasMatrix || Matrix == matrix)
                && EpGetStateKey(matrixParam) == StateKey;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UpdateEffect(int epoch, int viewportW, int viewportH, bool halfPixel, ulong stateKey)
        {
            Valid = true;
            Epoch = epoch;
            ViewportW = viewportW;
            ViewportH = viewportH;
            NeedsHalfPixel = halfPixel;
            StateKey = stateKey;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UpdateBatch(
            int epoch,
            int viewportW,
            int viewportH,
            bool halfPixel,
            bool hasMatrix,
            in XnaMatrix matrix,
            ulong stateKey)
        {
            UpdateEffect(epoch, viewportW, viewportH, halfPixel, stateKey);
            HasMatrix = hasMatrix;
            Matrix = matrix;
        }
    }

    private static MethodBase? trackedSpriteBatchSetup;
    private static MethodBase? trackedSpriteEffectOnApply;
    private static bool canFastSpriteBatchSetup;
    private static bool canFastSpriteEffectOnApply;

    private static ConditionalWeakTable<SpriteBatch, SpriteMatrixCacheState>? spriteBatchMatrixCaches;
    private static SpriteBatch? lastSpriteBatch;
    private static SpriteMatrixCacheState? lastSpriteBatchState;
    private static ConditionalWeakTable<SpriteEffect, SpriteMatrixCacheState>? spriteEffectMatrixCaches;
    private static SpriteEffect? lastSpriteEffect;
    private static SpriteMatrixCacheState? lastSpriteEffectState;
    private static int spriteMatrixCacheEpoch = 1;

    internal static long SkippedSpriteMatrixSets;

    private static void InitSpriteMatrixCaches()
    {
        spriteBatchMatrixCaches = new ConditionalWeakTable<SpriteBatch, SpriteMatrixCacheState>();
        spriteEffectMatrixCaches = new ConditionalWeakTable<SpriteEffect, SpriteMatrixCacheState>();
        InvalidateSpriteMatrixCaches();
    }

    private static void ApplySpriteMatrixPatches(Harmony harmony, ref int count)
    {
        MethodInfo? mSbSetup = typeof(SpriteBatch).GetMethod("Setup", AF, null, Type.EmptyTypes, null);
        if (mSbSetup != null)
        {
            trackedSpriteBatchSetup = mSbSetup;
            harmony.Patch(mSbSetup, prefix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Pre_SpriteBatch_Setup)) { priority = Priority.Last });
            count++;
        }

        MethodInfo? mSeOnApply = typeof(SpriteEffect).GetMethod("OnApply", AF, null, Type.EmptyTypes, null);
        if (mSeOnApply != null)
        {
            trackedSpriteEffectOnApply = mSeOnApply;
            harmony.Patch(mSeOnApply, prefix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Pre_SpriteEffect_OnApply)) { priority = Priority.Last });
            count++;
        }
    }

    private static void RefreshSpriteMatrixPatchSafety()
    {
        canFastSpriteBatchSetup = PatchSafety.HasOnlyKnownPatches(trackedSpriteBatchSetup, PatchAllow.LuaCs);
        canFastSpriteEffectOnApply = PatchSafety.HasOnlyKnownPatches(trackedSpriteEffectOnApply, PatchAllow.LuaCs);
    }

    private static void InvalidateSpriteMatrixCaches()
    {
        spriteMatrixCacheEpoch++;
        lastSpriteBatch = null;
        lastSpriteBatchState = null;
        lastSpriteEffect = null;
        lastSpriteEffectState = null;
    }

    private static void CleanupSpriteMatrixState()
    {
        InvalidateSpriteMatrixCaches();
        spriteBatchMatrixCaches?.Clear();
        spriteBatchMatrixCaches = null;
        spriteEffectMatrixCaches?.Clear();
        spriteEffectMatrixCaches = null;
        trackedSpriteBatchSetup = null;
        trackedSpriteEffectOnApply = null;
        canFastSpriteBatchSetup = false;
        canFastSpriteEffectOnApply = false;
    }

    private static bool Pre_SpriteBatch_Setup(bool __runOriginal, SpriteBatch __instance)
    {
        if (!__runOriginal || !canFastSpriteBatchSetup || __instance == null) { return true; }
        GraphicsDevice? gd = __instance.GraphicsDevice;
        if (gd == null || gd.IsDisposed) { return true; }

        gd.BlendState = SbBlendState(__instance);
        gd.DepthStencilState = SbDepthStencilState(__instance);
        gd.RasterizerState = SbRasterizerState(__instance);
        gd.SamplerStates[0] = SbSamplerState(__instance);

        Viewport viewport = gd.Viewport;
        bool halfPixel = SbNeedsHalfPixelOffset(null);
        ref Viewport lastVp = ref SbLastViewport(__instance);
        ref XnaMatrix proj = ref SbProjection(__instance);

        SpriteMatrixCacheState? st = SpriteMatrixCacheState.GetOrCreate(
            __instance,
            spriteBatchMatrixCaches,
            ref lastSpriteBatch,
            ref lastSpriteBatchState);

        if (viewport.Width != lastVp.Width || viewport.Height != lastVp.Height || (st != null && st.Valid && st.NeedsHalfPixel != halfPixel))
        {
            XnaMatrix.CreateOrthographicOffCenter(0f, viewport.Width, viewport.Height, 0f, 0f, -1f, out proj);
            if (halfPixel)
            {
                proj.M41 += -0.5f * proj.M11;
                proj.M42 += -0.5f * proj.M22;
            }
            lastVp = viewport;
        }

        EffectParameter matrixParam = SbMatrixTransform(__instance);
        XnaMatrix? matOpt = SbMatrix(__instance);
        bool hasMat = matOpt.HasValue;
        XnaMatrix mat = hasMat ? matOpt.GetValueOrDefault() : default;
        int epoch = spriteMatrixCacheEpoch;

        if (st != null && st.MatchesBatch(epoch, viewport.Width, viewport.Height, halfPixel, hasMat, in mat, matrixParam))
        {
            SkippedSpriteMatrixSets++;
        }
        else
        {
            matrixParam.SetValue(hasMat ? mat * proj : proj);
            st?.UpdateBatch(epoch, viewport.Width, viewport.Height, halfPixel, hasMat, in mat, EpGetStateKey(matrixParam));
        }

        EffectPass pass = SbSpriteEffect(__instance).CurrentTechnique.Passes[0];
        SbSpritePass(__instance) = pass;
        pass.Apply();
        return false;
    }

    private static bool Pre_SpriteEffect_OnApply(bool __runOriginal, SpriteEffect __instance)
    {
        if (!__runOriginal || !canFastSpriteEffectOnApply || __instance == null) { return true; }
        GraphicsDevice? gd = __instance.GraphicsDevice;
        EffectParameter? matrixParam = SeMatrixParam(__instance);
        if (gd == null || gd.IsDisposed || matrixParam == null) { return true; }

        Viewport viewport = gd.Viewport;
        bool halfPixel = SbNeedsHalfPixelOffset(null);
        int epoch = spriteMatrixCacheEpoch;

        SpriteMatrixCacheState? st = SpriteMatrixCacheState.GetOrCreate(
            __instance,
            spriteEffectMatrixCaches,
            ref lastSpriteEffect,
            ref lastSpriteEffectState);

        if (st != null && st.MatchesEffect(epoch, viewport.Width, viewport.Height, halfPixel, matrixParam))
        {
            SkippedSpriteMatrixSets++;
            return false;
        }

        XnaMatrix proj = XnaMatrix.CreateOrthographicOffCenter(0f, viewport.Width, viewport.Height, 0f, 0f, 1f);
        if (halfPixel)
        {
            XnaMatrix halfPixelOffset = XnaMatrix.CreateTranslation(0f, 0f, 0f) + XnaMatrix.CreateTranslation(-0.5f, -0.5f, 0f);
            proj = halfPixelOffset * proj;
        }
        matrixParam.SetValue(proj);
        st?.UpdateEffect(epoch, viewport.Width, viewport.Height, halfPixel, EpGetStateKey(matrixParam));
        return false;
    }
}
#endif
