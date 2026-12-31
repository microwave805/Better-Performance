#if CLIENT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientSpriteBatcherOpt : ITurboModule
{
    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private const int MonoGameDefaultMaxBatchQuads = 5461;
    private const int MaxBatchQuads = 16383;
    private const int MaxBatchPrimitives = MaxBatchQuads * 2;
    private const int MaxBatchIndices = MaxBatchQuads * 6;

    internal struct SpriteRun
    {
        public int StartVert;
        public int QuadCount;
        public Texture2D? Texture;
        public SpriteBatch.EffectWithParams Effect;
    }

    private struct SortExtractState
    {
        public ulong OrMask;
        public ulong AndMask;
        public ulong PrevKey;
        public bool AlreadySorted;

        public static SortExtractState Create() => new() { AndMask = ulong.MaxValue, AlreadySorted = true };
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_beginCalled")]
    private static extern ref bool SbBeginCalled(SpriteBatch sb);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sortMode")]
    private static extern ref SpriteSortMode SbSortMode(SpriteBatch sb);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_blendState")]
    private static extern ref BlendState SbBlendState(SpriteBatch sb);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_depthStencilState")]
    private static extern ref DepthStencilState SbDepthStencilState(SpriteBatch sb);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_rasterizerState")]
    private static extern ref RasterizerState SbRasterizerState(SpriteBatch sb);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_samplerState")]
    private static extern ref SamplerState SbSamplerState(SpriteBatch sb);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_graphicsMetrics")]
    private static extern ref GraphicsMetrics GdGraphicsMetrics(GraphicsDevice gd);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_ActiveDepthFormat")]
    private static extern DepthFormat GdActiveDepthFormat(GraphicsDevice gd);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_spriteCount")]
    private static extern ref long MetricsSpriteCount(ref GraphicsMetrics m);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_drawCount")]
    private static extern ref long MetricsDrawCount(ref GraphicsMetrics m);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_primitiveCount")]
    private static extern ref long MetricsPrimitiveCount(ref GraphicsMetrics m);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_textureCount")]
    private static extern ref long MetricsTextureCount(ref GraphicsMetrics m);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_effect")]
    private static extern ref Effect EffectPassEffect(EffectPass pass);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_blendState")]
    private static extern ref BlendState? EffectPassBlendState(EffectPass pass);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_depthStencilState")]
    private static extern ref DepthStencilState? EffectPassDepthStencilState(EffectPass pass);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_rasterizerState")]
    private static extern ref RasterizerState? EffectPassRasterizerState(EffectPass pass);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Apply")]
    private static extern void EffectWithParamsApply(ref SpriteBatch.EffectWithParams ewp);

    private static SpriteRun[]? spriteRuns;
    private static ulong[]? sortKeys;
    private static ulong[]? sortKeysTmp;
    private static int[]? sortIdx;
    private static int[]? sortIdxTmp;
    private static int[]? radixCounts;
    private static Array? sortItemScratch;

    private static IndexBuffer? staticIndexBuffer;
    private static WeakReference<GraphicsDevice>? staticIbDevice;
    private static bool staticIbFailedForDevice;

    private static MethodBase? trackedSpriteBatchEnd;
    private static MethodBase? trackedDrawBatch;
    private static MethodBase? trackedFlushVertexArray;
    private static bool canFastSpriteBatchEnd;
    private static bool canFastDrawBatch;
    private static bool canFastFlushVertexArray;
    private static bool flushTranspilerApplied;
    private static bool patched;
    private static int patchedCount;

    internal static long SkippedEmptySpriteBatches;
    internal static long SingleUploadBatches;
    internal static long GrownUserVertexBuffers;
    internal static long StaticIndexBufferDraws;
    internal static long SkippedDefaultPassApplies;
    internal static long SkippedCustomPassApplies;
    internal static long Dx11StreakDraws;
    internal static long CoalescedBatches;
    internal static long CoalescedRunsSaved;

    public string Name => "ClientSpriteBatcherOpt";
    public int PatchedCount => patchedCount;
    public bool IncludeInProfilerSummary(bool isSkipped) => true;

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }
        int count = 0;

        try
        {
            InitReflectionHelpers();

            MethodInfo? mSbEnd = typeof(SpriteBatch).GetMethod(nameof(SpriteBatch.End), AF, null, Type.EmptyTypes, null);
            if (mSbEnd != null && getSpriteBatchItemCount != null)
            {
                trackedSpriteBatchEnd = mSbEnd;
                harmony.Patch(mSbEnd, prefix: new HarmonyMethod(typeof(ClientSpriteBatcherOpt), nameof(Pre_SpriteBatch_End)) { priority = Priority.Last });
                count++;
            }

            Assembly mgAsm = typeof(SpriteBatch).Assembly;
            Type? batcherType = mgAsm.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatcher");
            if (batcherType != null)
            {
                MethodInfo? mFlush = batcherType.GetMethod("FlushVertexArray", AF, null, new[] { typeof(int), typeof(int), typeof(Effect), typeof(Texture) }, null);
                trackedFlushVertexArray = mFlush;

                MethodInfo? mDrawBatch = batcherType.GetMethod("DrawBatch", AF, null, new[] { typeof(SpriteSortMode), typeof(EffectPass) }, null);
                if (mDrawBatch != null && HasVertexUploadBinding && batcherPackChunk != null &&
                    batcherGetDevice != null && batcherGetCount != null && batcherSetCount != null &&
                    batcherGetVertexArray != null && batcherSetVertexArray != null &&
                    batcherExtractSortKeys != null && batcherReorderItems != null &&
                    PatchSafety.HasOnlyKnownPatches(mDrawBatch, PatchAllow.LuaCs) &&
                    PatchSafety.HasOnlyKnownPatches(mFlush, PatchAllow.None))
                {
                    trackedDrawBatch = mDrawBatch;
                    harmony.Patch(mDrawBatch, prefix: new HarmonyMethod(typeof(ClientSpriteBatcherOpt), nameof(Pre_SpriteBatcher_DrawBatch)) { priority = Priority.Last });
                    count++;
                }

                RefreshPatchSafety();

                if (!canFastDrawBatch && canFastFlushVertexArray && HasVertexUploadBinding && mFlush != null)
                {
                    flushTranspilerApplied = false;
                    harmony.Patch(mFlush, transpiler: new HarmonyMethod(typeof(ClientSpriteBatcherOpt), nameof(Transpile_SpriteBatcher_FlushVertexArray)));
                    if (flushTranspilerApplied) { count++; }
                }
            }

            count += ApplySubmitPatches(harmony);
        }
        catch (Exception ex)
        {
            ResetBindings();
            BaroTurboPlugin.LogWarning($"ClientSpriteBatcherOpt bind failed: {ex.Message}");
        }

        RefreshPatchSafety();
        patchedCount = count;
        patched = count > 0;
    }

    private static void RefreshPatchSafety()
    {
        canFastSpriteBatchEnd = PatchSafety.HasOnlyKnownPatches(trackedSpriteBatchEnd, PatchAllow.LuaCs);
        canFastFlushVertexArray = PatchSafety.HasOnlyKnownPatches(trackedFlushVertexArray, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers);
        canFastDrawBatch = PatchSafety.HasOnlyKnownPatches(trackedDrawBatch, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedFlushVertexArray, PatchAllow.None);
        RefreshSubmitPatchSafety();
    }

    private static void ClearSortItemScratch()
    {
        if (sortItemScratch != null)
        {
            Array.Clear(sortItemScratch, 0, sortItemScratch.Length);
            sortItemScratch = null;
        }
    }

    public void OnRoundBoundary()
    {
        if (!patched) { return; }
        ClearSortItemScratch();
        ResetEffectParamCaches();
        RefreshPatchSafety();
    }

    private static void ResetSortBuffers()
    {
        sortKeys = null;
        sortKeysTmp = null;
        sortIdx = null;
        sortIdxTmp = null;
        radixCounts = null;
        ClearSortItemScratch();
        ResetEffectParamCaches();
    }

    private static void DisposeGpuBuffers()
    {
        GraphicsDevice? dev = null;
        if (staticIbDevice != null)
        {
            staticIbDevice.TryGetTarget(out dev);
            staticIbDevice = null;
        }
        if (dev != null)
        {
            try { dev.DeviceResetting -= OnGraphicsDeviceInvalidated; dev.Disposing -= OnGraphicsDeviceInvalidated; }
            catch { }
        }

        IndexBuffer? ib = staticIndexBuffer;
        staticIndexBuffer = null;
        staticIbFailedForDevice = false;

        if (ib != null)
        {
            if (dev != null && !dev.IsDisposed)
            {
                try { if (ReferenceEquals(dev.Indices, ib)) { dev.Indices = null; } }
                catch { }
            }
            try { if (!ib.IsDisposed) { ib.Dispose(); } }
            catch { }
        }

        DisposePlatformVertexBuffers(dev);
    }

    private static void OnGraphicsDeviceInvalidated(object? sender, EventArgs e) => DisposeGpuBuffers();

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;

        DisposeGpuBuffers();

        if (spriteRuns != null)
        {
            Array.Clear(spriteRuns, 0, spriteRuns.Length);
            spriteRuns = null;
        }

        ResetBindings();
        ResetSortBuffers();
        ResetCoalesceBuffers();

        trackedSpriteBatchEnd = null;
        trackedDrawBatch = null;
        trackedFlushVertexArray = null;
        canFastSpriteBatchEnd = false;
        canFastDrawBatch = false;
        canFastFlushVertexArray = false;
        flushTranspilerApplied = false;
        ResetSubmitPatchState();
    }

    public void ResetCounters()
    {
        SkippedEmptySpriteBatches = 0;
        SingleUploadBatches = 0;
        GrownUserVertexBuffers = 0;
        StaticIndexBufferDraws = 0;
        SkippedDefaultPassApplies = 0;
        SkippedCustomPassApplies = 0;
        Dx11StreakDraws = 0;
        CoalescedBatches = 0;
        CoalescedRunsSaved = 0;
        ResetCoalesceBailCounters();
        ResetSubmitCounters();
    }

    public string GetSummary()
    {
        return $"emptySb={SkippedEmptySpriteBatches:N0}, sb1Up={SingleUploadBatches:N0}(vbGrow={GrownUserVertexBuffers:N0}), staticIb={StaticIndexBufferDraws:N0}(dx11={Dx11StreakDraws:N0}), skipPass={SkippedDefaultPassApplies:N0}(custom={SkippedCustomPassApplies:N0}), coal={CoalescedBatches:N0}(saved={CoalescedRunsSaved:N0}{FormatCoalesceBailSummary()}), fastSub={FastSubmittedSprites:N0}";
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong BuildSortKey(float sortKey, Texture2D? tex, Effect? eff, Dictionary<string, object>? prms)
    {
        uint u = BitConverter.SingleToUInt32Bits(sortKey);
        uint depthBits;
        if ((u & 0x7FFFFFFFu) > 0x7F800000u)
        {
            depthBits = 0u;
        }
        else
        {
            if (u == 0x80000000u) { u = 0u; }
            uint mask = unchecked((uint)-(int)(u >> 31)) | 0x80000000u;
            depthBits = u ^ mask;
        }

        uint texKey = tex != null ? ((uint)tex.SortingKey & 0xFFFFFu) : 0u;
        uint effKey = 0u;
        if (eff != null)
        {
            int h = RuntimeHelpers.GetHashCode(eff);
            if (prms != null) { h ^= RuntimeHelpers.GetHashCode(prms) * 397; }
            effKey = ((uint)h % 4095u) + 1u;
        }

        return ((ulong)depthBits << 32) | ((ulong)texKey << 12) | effKey;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ExtractSortKeyItem(
        ref SortExtractState state,
        int index,
        ulong[] keys,
        int[] indices,
        float sortKey,
        Texture2D? tex,
        in SpriteBatch.EffectWithParams ewp)
    {
        ulong key = BuildSortKey(sortKey, tex, ewp.Effect, ewp.Params);
        keys[index] = key;
        indices[index] = index;
        state.OrMask |= key;
        state.AndMask &= key;
        if (key < state.PrevKey) { state.AlreadySorted = false; }
        state.PrevKey = key;
    }

    private static Array EnsureSortItemScratch(int count)
    {
        Array? scratch = sortItemScratch;
        if (scratch != null && scratch.Length >= count) { return scratch; }
        int newCap = scratch == null ? 256 : Math.Max(256, scratch.Length);
        while (newCap < count) { newCap <<= 1; }
        scratch = Array.CreateInstance(cachedBatchItemType!, newCap);
        sortItemScratch = scratch;
        return scratch;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StartSpriteRun(SpriteRun[] runs, ref int runCount, int vertIdx, Texture2D? itemTex, in SpriteBatch.EffectWithParams itemEwp)
    {
        ref SpriteRun run = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(runs), runCount++);
        run.StartVert = vertIdx;
        run.QuadCount = 1;
        run.Texture = itemTex;
        run.Effect = itemEwp;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int[]? SortBatchItemsRadixIndices(object batcher, int count)
    {
        if (count <= 1) { return null; }

        ExtractSortKeysDelegate? extract = batcherExtractSortKeys;
        if (extract == null || batcherReorderItems == null) { return null; }

        ulong[]? keysA = sortKeys;
        if (keysA == null || keysA.Length < count)
        {
            int newCap = keysA == null ? 256 : keysA.Length;
            while (newCap < count) { newCap <<= 1; }
            keysA = new ulong[newCap];
            sortKeys = keysA;
            sortKeysTmp = new ulong[newCap];
            sortIdx = new int[newCap];
            sortIdxTmp = new int[newCap];
        }

        ulong[] keysB = sortKeysTmp!;
        int[] idxA = sortIdx!;
        int[] idxB = sortIdxTmp!;

        SortExtractState state = SortExtractState.Create();
        extract(batcher, count, keysA, idxA, ref state);
        if (state.AlreadySorted) { return null; }
        ulong bitsDiff = state.OrMask ^ state.AndMask;

        if (count < 96)
        {
            ref ulong kRef = ref MemoryMarshal.GetArrayDataReference(keysA);
            ref int iRef = ref MemoryMarshal.GetArrayDataReference(idxA);
            for (int i = 1; i < count; i++)
            {
                ulong k = Unsafe.Add(ref kRef, i);
                int idx = Unsafe.Add(ref iRef, i);
                int j = i - 1;
                while (j >= 0 && Unsafe.Add(ref kRef, j) > k)
                {
                    Unsafe.Add(ref kRef, j + 1) = Unsafe.Add(ref kRef, j);
                    Unsafe.Add(ref iRef, j + 1) = Unsafe.Add(ref iRef, j);
                    j--;
                }
                Unsafe.Add(ref kRef, j + 1) = k;
                Unsafe.Add(ref iRef, j + 1) = idx;
            }
            return idxA;
        }

        int[] counts = radixCounts ??= new int[2048];
        ulong[] srcKeys = keysA;
        ulong[] dstKeys = keysB;
        int[] srcIdx = idxA;
        int[] dstIdx = idxB;

        ref int cRef = ref MemoryMarshal.GetArrayDataReference(counts);

        for (int shift = 0; shift <= 55; shift += 11)
        {
            if (((bitsDiff >> shift) & 0x7FFUL) == 0UL) { continue; }

            int bucketCount = shift == 55 ? 512 : 2048;
            counts.AsSpan(0, bucketCount).Clear();

            ref ulong skRef = ref MemoryMarshal.GetArrayDataReference(srcKeys);
            for (int i = 0; i < count; i++)
            {
                int bucket = (int)((Unsafe.Add(ref skRef, i) >> shift) & 0x7FFUL);
                Unsafe.Add(ref cRef, bucket)++;
            }

            int sum = 0;
            for (int b = 0; b < bucketCount; b++)
            {
                ref int slot = ref Unsafe.Add(ref cRef, b);
                int c = slot;
                slot = sum;
                sum += c;
            }

            bool isLastPass = shift == 55 || (bitsDiff >> (shift + 11)) == 0UL;
            ref int siRef = ref MemoryMarshal.GetArrayDataReference(srcIdx);
            ref int diRef = ref MemoryMarshal.GetArrayDataReference(dstIdx);

            if (isLastPass)
            {
                for (int i = 0; i < count; i++)
                {
                    int bucket = (int)((Unsafe.Add(ref skRef, i) >> shift) & 0x7FFUL);
                    int dstPos = Unsafe.Add(ref cRef, bucket)++;
                    Unsafe.Add(ref diRef, dstPos) = Unsafe.Add(ref siRef, i);
                }
                srcIdx = dstIdx;
                break;
            }
            else
            {
                ref ulong dkRef = ref MemoryMarshal.GetArrayDataReference(dstKeys);
                for (int i = 0; i < count; i++)
                {
                    ulong k = Unsafe.Add(ref skRef, i);
                    int bucket = (int)((k >> shift) & 0x7FFUL);
                    int dstPos = Unsafe.Add(ref cRef, bucket)++;
                    Unsafe.Add(ref dkRef, dstPos) = k;
                    Unsafe.Add(ref diRef, dstPos) = Unsafe.Add(ref siRef, i);
                }
                (srcKeys, dstKeys) = (dstKeys, srcKeys);
                (srcIdx, dstIdx) = (dstIdx, srcIdx);
            }
        }

        return srcIdx;
    }

    internal static void SortBatchItemsRadix(object batcher, int count)
    {
        ReorderBatchItemsDelegate? reorder = batcherReorderItems;
        if (reorder == null) { return; }
        int[]? sortedIdx = SortBatchItemsRadixIndices(batcher, count);
        if (sortedIdx != null) { reorder(batcher, count, sortedIdx, EnsureSortItemScratch(count)); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PassHasVertexShader(EffectPass pass)
    {
        Func<EffectPass, bool>? fn = effectPassHasVertexShader;
        return fn == null || fn(pass);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PassHasDeviceState(EffectPass pass)
    {
        return EffectPassBlendState(pass) != null ||
               EffectPassDepthStencilState(pass) != null ||
               EffectPassRasterizerState(pass) != null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddSpriteCount(GraphicsDevice device, long count)
    {
        MetricsSpriteCount(ref GdGraphicsMetrics(device)) += count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddDrawMetrics(GraphicsDevice device, long draws, long prims, long texSwitches)
    {
        ref GraphicsMetrics m = ref GdGraphicsMetrics(device);
        MetricsDrawCount(ref m) += draws;
        MetricsPrimitiveCount(ref m) += prims;
        MetricsTextureCount(ref m) += texSwitches;
    }

    private static bool Pre_SpriteBatch_End(bool __runOriginal, SpriteBatch __instance)
    {
        if (!__runOriginal || !canFastSpriteBatchEnd) { return true; }
        Func<SpriteBatch, int>? getCount = getSpriteBatchItemCount;
        if (getCount == null) { return true; }

        ref bool beginCalled = ref SbBeginCalled(__instance);
        if (!beginCalled || getCount(__instance) != 0) { return true; }

        beginCalled = false;
        if (SbSortMode(__instance) != SpriteSortMode.Immediate)
        {
            GraphicsDevice? gd = __instance.GraphicsDevice;
            if (gd != null && !gd.IsDisposed)
            {
                gd.BlendState = SbBlendState(__instance);
                gd.DepthStencilState = SbDepthStencilState(__instance);
                gd.RasterizerState = SbRasterizerState(__instance);
                gd.SamplerStates[0] = SbSamplerState(__instance);
            }
        }
        SkippedEmptySpriteBatches++;
        return false;
    }

    private static IndexBuffer? GetOrCreateStaticIndexBuffer(GraphicsDevice device)
    {
        if (device.IsDisposed) { return null; }

        IndexBuffer? ib = staticIndexBuffer;
        if (ib != null && !ib.IsDisposed &&
            staticIbDevice != null && staticIbDevice.TryGetTarget(out GraphicsDevice? cachedDev) &&
            ReferenceEquals(cachedDev, device))
        {
            return ib;
        }

        if (staticIbFailedForDevice &&
            staticIbDevice != null && staticIbDevice.TryGetTarget(out GraphicsDevice? failedDev) &&
            ReferenceEquals(failedDev, device))
        {
            return null;
        }

        DisposeGpuBuffers();

        try
        {
            var indices = new short[MaxBatchIndices];
            for (int i = 0, dst = 0; i < MaxBatchQuads; i++, dst += 6)
            {
                int baseV = i * 4;
                indices[dst] = unchecked((short)baseV);
                indices[dst + 1] = unchecked((short)(baseV + 1));
                indices[dst + 2] = unchecked((short)(baseV + 2));
                indices[dst + 3] = unchecked((short)(baseV + 1));
                indices[dst + 4] = unchecked((short)(baseV + 3));
                indices[dst + 5] = unchecked((short)(baseV + 2));
            }

            var newIb = new IndexBuffer(device, IndexElementSize.SixteenBits, MaxBatchIndices, BufferUsage.WriteOnly);
            newIb.SetData(indices);

            staticIndexBuffer = newIb;
            staticIbDevice = new WeakReference<GraphicsDevice>(device);
            staticIbFailedForDevice = false;
            device.DeviceResetting += OnGraphicsDeviceInvalidated;
            device.Disposing += OnGraphicsDeviceInvalidated;
            return newIb;
        }
        catch (Exception ex)
        {
            staticIbDevice = new WeakReference<GraphicsDevice>(device);
            staticIbFailedForDevice = true;
            BaroTurboPlugin.LogWarning($"ClientSpriteBatcherOpt static IndexBuffer creation failed: {ex.Message}");
            return null;
        }
    }

    private static VertexPositionColorTexture[] EnsureBatchVertexCapacity(object batcher, int batchCount)
    {
        VertexPositionColorTexture[]? vertArray = batcherGetVertexArray!(batcher);
        int maxChunk = batchCount > MaxBatchQuads ? MaxBatchQuads : batchCount;
        int requiredVerts = maxChunk * 4;
        if (vertArray == null || vertArray.Length < requiredVerts)
        {
            int curQuads = vertArray != null ? (vertArray.Length >> 2) : 0;
            int allocQuads = maxChunk > MonoGameDefaultMaxBatchQuads ? maxChunk : MonoGameDefaultMaxBatchQuads;
            int doubled = curQuads >= MonoGameDefaultMaxBatchQuads ? curQuads * 2 : 0;
            if (doubled > allocQuads) { allocQuads = doubled; }
            if (allocQuads > MaxBatchQuads) { allocQuads = MaxBatchQuads; }
            vertArray = new VertexPositionColorTexture[allocQuads * 4];
            batcherSetVertexArray!(batcher, vertArray);
        }
        return vertArray;
    }

    private static bool Pre_SpriteBatcher_DrawBatch(bool __runOriginal, object __instance, SpriteSortMode sortMode, EffectPass defaultSpritePass)
    {
        if (!__runOriginal || !canFastDrawBatch) { return true; }

        PackSpriteBatchChunkDelegate? packChunk = batcherPackChunk;
        if (!HasVertexUploadBinding || packChunk == null || batcherGetCount == null || batcherSetCount == null ||
            batcherGetDevice == null || batcherGetVertexArray == null || batcherSetVertexArray == null ||
            batcherExtractSortKeys == null || batcherReorderItems == null)
        {
            return true;
        }

        int batchCount = batcherGetCount(__instance);
        if (batchCount == 0) { return false; }

        GraphicsDevice device = batcherGetDevice(__instance);
        IndexBuffer? ib = GetOrCreateStaticIndexBuffer(device);
        if (ib == null) { return true; }

        VertexDeclaration vdecl = VertexPositionColorTexture.VertexDeclaration;
        int initialChunkVerts = (batchCount > MaxBatchQuads ? MaxBatchQuads : batchCount) * 4;
        if (!TryPrepareVertexUpload(device, vdecl, initialChunkVerts, out VertexUploadContext uploadCtx)) { return true; }

        VertexPositionColorTexture[] vertArray = EnsureBatchVertexCapacity(__instance, batchCount);

        int[]? sortedIdx = (uint)(sortMode - 2) <= 2u ? SortBatchItemsRadixIndices(__instance, batchCount) : null;
        if (!TryCoalesceBatch(__instance, batchCount, sortMode, device, defaultSpritePass, sortedIdx) && sortedIdx != null)
        {
            batcherReorderItems?.Invoke(__instance, batchCount, sortedIdx, EnsureSortItemScratch(batchCount));
        }
        AddSpriteCount(device, batchCount);

        SpriteRun[] runs = spriteRuns ??= new SpriteRun[MaxBatchQuads];
        bool hasDx11Streak = HasDx11Streak;

        int batchIndex = 0;
        int remaining = batchCount;
        var effectTracker = new BatchEffectTracker(sortMode);

        while (remaining > 0)
        {
            int chunkCount = remaining > MaxBatchQuads ? MaxBatchQuads : remaining;
            int totalVerts = chunkCount * 4;
            int runCount = packChunk(__instance, batchIndex, chunkCount, runs);

            try
            {
                if (TryUploadVertexChunk(in uploadCtx, device, vdecl, vertArray, totalVerts, ib, out int baseVertex))
                {
                    SingleUploadBatches++;

                    for (int r = 0; r < runCount; r++)
                    {
                        ref SpriteRun run = ref runs[r];
                        if (run.QuadCount <= 0) { continue; }

                        int drawBaseVertex = baseVertex + run.StartVert;
                        int primCount = run.QuadCount * 2;
                        bool eligibleForStreak = effectTracker.DrawRun(device, defaultSpritePass, ref run, drawBaseVertex, primCount, hasDx11Streak);

                        if (eligibleForStreak && r + 1 < runCount)
                        {
                            r = ExecuteDx11Streak(device, runs, r, runCount, baseVertex, run.Texture, run.Effect.Effect);
                        }
                    }
                }
            }
            finally
            {
                EndChunkIndices(device);
                Array.Clear(runs, 0, runCount);
            }

            batchIndex += chunkCount;
            remaining -= chunkCount;
        }

        batcherSetCount(__instance, 0);
        return false;
    }

    internal static void DrawSpritesStaticIndexBuffer(
        GraphicsDevice device, PrimitiveType primitiveType, VertexPositionColorTexture[] vertexData,
        int vertexOffset, int numVertices, short[] indexData, int indexOffset, int primitiveCount, VertexDeclaration vertexDeclaration)
    {
        if (canFastFlushVertexArray && HasVertexUploadBinding && primitiveType == PrimitiveType.TriangleList &&
            vertexOffset == 0 && indexOffset == 0 &&
            primitiveCount > 0 && primitiveCount <= MaxBatchPrimitives &&
            numVertices > 0 && numVertices <= vertexData.Length)
        {
            IndexBuffer? ib = GetOrCreateStaticIndexBuffer(device);
            if (ib != null && TryDrawSingleUpload(device, vertexData, numVertices, primitiveCount, vertexDeclaration, ib))
            {
                return;
            }
        }
        device.DrawUserIndexedPrimitives(primitiveType, vertexData, vertexOffset, numVertices, indexData, indexOffset, primitiveCount, vertexDeclaration);
    }

    private static IEnumerable<CodeInstruction> Transpile_SpriteBatcher_FlushVertexArray(IEnumerable<CodeInstruction> instructions)
    {
        flushTranspilerApplied = false;
        if (!PatchSafety.HasOnlyKnownPatches(trackedFlushVertexArray, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers))
        {
            canFastFlushVertexArray = false;
            return instructions;
        }

        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mHelper = typeof(ClientSpriteBatcherOpt).GetMethod(nameof(DrawSpritesStaticIndexBuffer), AF);
        if (mHelper == null) { return list; }

        var matches = new List<int>(2);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Callvirt &&
                list[i].operand is MethodInfo mi &&
                mi.DeclaringType == typeof(GraphicsDevice) &&
                mi.Name == nameof(GraphicsDevice.DrawUserIndexedPrimitives) &&
                mi.IsGenericMethod &&
                mi.GetGenericArguments() is [var ga] && ga == typeof(VertexPositionColorTexture) &&
                mi.GetParameters() is { Length: 8 } pars && pars[4].ParameterType == typeof(short[]))
            {
                matches.Add(i);
            }
        }

        if (matches.Count == 2)
        {
            for (int m = 0; m < matches.Count; m++)
            {
                list[matches[m]].opcode = OpCodes.Call;
                list[matches[m]].operand = mHelper;
            }
            flushTranspilerApplied = true;
        }
        return list;
    }
}
#endif
