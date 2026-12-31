#if CLIENT
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientSpriteBatcherOpt
{
    private const int CoalesceGridWShift = 7;
    private const int CoalesceGridW = 1 << CoalesceGridWShift;
    private const int CoalesceGridH = 64;
    private const int CoalesceGridMaxX = CoalesceGridW - 1;
    private const int CoalesceGridMaxY = CoalesceGridH - 1;
    private const int CoalesceGridCells = CoalesceGridW * CoalesceGridH;
    private const int CoalesceLargeSpriteCellThreshold = 48;
    private const int MaxCoalesceLargeSprites = 256;
    private const int InitialCoalesceKeyTableCap = 2048;
    private const int InitialCoalesceKeyCap = 1024;
    private const int CoalesceTexCacheSize = 256;
    private const int CoalesceTexCacheMask = CoalesceTexCacheSize - 1;
    private const int InitialCoalesceEffectTableCap = 32;
    private const int InitialCoalesceEffectCap = 16;

    [StructLayout(LayoutKind.Sequential)]
    internal struct CoalesceBounds
    {
        public float MinX;
        public float MaxX;
        public float MinY;
        public float MaxY;
    }

    private struct CoalesceExtractState
    {
        public CoalesceBounds[] Bounds;
        public int[] KeyIds;
        public Vector128<float> SceneLo;
        public Vector128<float> SceneHi;
        public float SceneMinX;
        public float SceneMaxX;
        public float SceneMinY;
        public float SceneMaxY;
        public Texture2D? PrevTex;
        public Effect? PrevEff;
        public Dictionary<string, object>? PrevParams;
        public int PrevKeyId;
        public int ExistingRuns;

        public static CoalesceExtractState Create(CoalesceBounds[] bounds, int[] keyIds) => new()
        {
            Bounds = bounds,
            KeyIds = keyIds,
            SceneLo = Vector128.Create(float.PositiveInfinity),
            SceneHi = Vector128.Create(float.NegativeInfinity),
            SceneMinX = float.PositiveInfinity,
            SceneMaxX = float.NegativeInfinity,
            SceneMinY = float.PositiveInfinity,
            SceneMaxY = float.NegativeInfinity,
            PrevKeyId = -1
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CoalesceBatch
    {
        public int Key;
        public int Head;
        public int Tail;
        public int PrevSameKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CoalesceKeySpan
    {
        public int First;
        public int Last;
    }

    private struct CoalesceKeyEntry
    {
        public Texture2D? Tex;
        public Effect? Eff;
        public Dictionary<string, object>? Params;
        public int Slot;
        public int EffectIdx;
    }

    private struct CoalesceEffectEntry
    {
        public Effect? Eff;
        public Dictionary<string, object>? FirstParams;
        public string? SingleParamKey;
        public int BarrierId;
        public int Slot;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LargeSpriteEntry
    {
        public CoalesceBounds Bounds;
        public int BatchId;
    }

    private static CoalesceBounds[]? coalesceBounds;
    private static int[]? coalesceSpriteKeyIds;
    private static int[]? coalesceSpriteNext;
    private static CoalesceBatch[]? coalesceBatches;
    private static int[]? coalesceReorderIdx;
    private static int[]? coalesceCellLastBatch;
    private static LargeSpriteEntry[]? coalesceLargeSprites;

    private static int[]? coalesceKeyTable;
    private static CoalesceKeyEntry[]? coalesceKeyEntries;
    private static CoalesceKeySpan[]? coalesceKeySpans;
    private static int[]? coalesceKeyBarrierSlot;
    private static Texture2D?[]? coalesceTexCacheTex;
    private static int[]? coalesceTexCacheId;
    private static int coalesceKeyCount;

    private static int[]? coalesceEffectTable;
    private static CoalesceEffectEntry[]? coalesceEffectEntries;
    private static int[]? coalesceEffectLastBatch;

    internal static long CoalesceBailState;
    internal static long CoalesceBailPad;
    internal static long CoalesceBailExtract;
    internal static long CoalesceBailEffect;
    internal static long CoalesceBailNoGain;

    private static void ResetCoalesceBailCounters() =>
        CoalesceBailState = CoalesceBailPad = CoalesceBailExtract = CoalesceBailEffect = CoalesceBailNoGain = 0;

    private static string FormatCoalesceBailSummary()
    {
        if ((CoalesceBailState | CoalesceBailPad | CoalesceBailExtract | CoalesceBailEffect | CoalesceBailNoGain) == 0)
        {
            return "";
        }

        var sb = new StringBuilder(64);
        sb.Append(", bail(");
        bool first = true;
        AppendBailSlot(sb, ref first, "state", CoalesceBailState);
        AppendBailSlot(sb, ref first, "pad", CoalesceBailPad);
        AppendBailSlot(sb, ref first, "extract", CoalesceBailExtract);
        AppendBailSlot(sb, ref first, "effect", CoalesceBailEffect);
        AppendBailSlot(sb, ref first, "noGain", CoalesceBailNoGain);
        sb.Append(')');
        return sb.ToString();
    }

    private static void AppendBailSlot(StringBuilder sb, ref bool first, string label, long count)
    {
        if (count == 0) { return; }
        if (!first) { sb.Append(','); }
        first = false;
        sb.Append(label).Append('=').Append(count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ComputeQuadBoundsScalar(
        ref CoalesceExtractState state,
        ref CoalesceBounds bounds,
        float tlX, float tlY, float trX, float trY,
        float blX, float blY, float brX, float brY)
    {
        float minX0 = tlX < trX ? tlX : trX;
        float maxX0 = tlX > trX ? tlX : trX;
        float minX1 = blX < brX ? blX : brX;
        float maxX1 = blX > brX ? blX : brX;
        float minY0 = tlY < trY ? tlY : trY;
        float maxY0 = tlY > trY ? tlY : trY;
        float minY1 = blY < brY ? blY : brY;
        float maxY1 = blY > brY ? blY : brY;
        bounds.MinX = minX0 < minX1 ? minX0 : minX1;
        bounds.MaxX = maxX0 > maxX1 ? maxX0 : maxX1;
        bounds.MinY = minY0 < minY1 ? minY0 : minY1;
        bounds.MaxY = maxY0 > maxY1 ? maxY0 : maxY1;
        if (bounds.MinX < state.SceneMinX) { state.SceneMinX = bounds.MinX; }
        if (bounds.MaxX > state.SceneMaxX) { state.SceneMaxX = bounds.MaxX; }
        if (bounds.MinY < state.SceneMinY) { state.SceneMinY = bounds.MinY; }
        if (bounds.MaxY > state.SceneMaxY) { state.SceneMaxY = bounds.MaxY; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ExtractCoalesceItem(
        ref CoalesceExtractState state,
        int index,
        in VertexPositionColorTexture tl,
        in VertexPositionColorTexture tr,
        in VertexPositionColorTexture bl,
        in VertexPositionColorTexture br,
        Texture2D? tex,
        in SpriteBatch.EffectWithParams ewp)
    {
        float tlX = tl.Position.X, tlY = tl.Position.Y;
        float trX = tr.Position.X, trY = tr.Position.Y;
        float blX = bl.Position.X, blY = bl.Position.Y;
        float brX = br.Position.X, brY = br.Position.Y;
        if (!float.IsFinite(((tlX + trX) + (blX + brX)) + ((tlY + trY) + (blY + brY)))) { return false; }

        ref CoalesceBounds bounds = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(state.Bounds), index);
        if (Sse.IsSupported)
        {
            Vector128<float> v0 = Vector128.Create(tlX, tlY, trX, trY);
            Vector128<float> v1 = Vector128.Create(blX, blY, brX, brY);
            Vector128<float> lo = Sse.Min(v0, v1);
            Vector128<float> hi = Sse.Max(v0, v1);
            lo = Sse.Min(lo, Sse.MoveHighToLow(lo, lo));
            hi = Sse.Max(hi, Sse.MoveHighToLow(hi, hi));
            Unsafe.As<CoalesceBounds, Vector128<float>>(ref bounds) = Sse.UnpackLow(lo, hi);
            state.SceneLo = Sse.Min(state.SceneLo, lo);
            state.SceneHi = Sse.Max(state.SceneHi, hi);
        }
        else
        {
            ComputeQuadBoundsScalar(ref state, ref bounds, tlX, tlY, trX, trY, blX, blY, brX, brY);
        }

        Effect? eff = ewp.Effect;
        Dictionary<string, object>? prms = ewp.Params;
        if (!ReferenceEquals(tex, state.PrevTex) ||
            !ReferenceEquals(eff, state.PrevEff) ||
            !ReferenceEquals(prms, state.PrevParams) ||
            state.ExistingRuns == 0)
        {
            state.ExistingRuns++;
            state.PrevTex = tex;
            state.PrevEff = eff;
            state.PrevParams = prms;
            state.PrevKeyId = InternCoalesceKey(tex, eff, prms);
        }

        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(state.KeyIds), index) = state.PrevKeyId;
        return true;
    }

    private static void ResetCoalesceBuffers()
    {
        ClearCoalesceKeyTable();
        coalesceBounds = null;
        coalesceSpriteKeyIds = coalesceSpriteNext = coalesceReorderIdx = coalesceCellLastBatch = null;
        coalesceBatches = null;
        coalesceLargeSprites = null;
        coalesceKeyTable = coalesceKeyBarrierSlot = coalesceTexCacheId = null;
        coalesceKeyEntries = null;
        coalesceKeySpans = null;
        coalesceTexCacheTex = null;
        coalesceEffectTable = coalesceEffectLastBatch = null;
        coalesceEffectEntries = null;
        coalesceKeyCount = 0;
    }

    private static void EnsureCoalesceBuffers(int count)
    {
        CoalesceBounds[]? bounds = coalesceBounds;
        if (bounds == null || bounds.Length < count)
        {
            int cap = bounds == null ? 256 : bounds.Length;
            while (cap < count) { cap <<= 1; }
            coalesceBounds = new CoalesceBounds[cap];
            coalesceSpriteKeyIds = new int[cap];
            coalesceSpriteNext = new int[cap];
            coalesceBatches = new CoalesceBatch[cap + 1];
            coalesceReorderIdx = new int[cap];
        }

        coalesceCellLastBatch ??= new int[CoalesceGridCells];
        coalesceLargeSprites ??= new LargeSpriteEntry[MaxCoalesceLargeSprites];

        if (coalesceKeyTable == null)
        {
            coalesceKeyTable = new int[InitialCoalesceKeyTableCap];
            coalesceKeyEntries = new CoalesceKeyEntry[InitialCoalesceKeyCap];
            coalesceKeySpans = new CoalesceKeySpan[InitialCoalesceKeyCap];
            coalesceKeyBarrierSlot = new int[InitialCoalesceKeyCap];
            coalesceTexCacheTex = new Texture2D?[CoalesceTexCacheSize];
            coalesceTexCacheId = new int[CoalesceTexCacheSize];
        }

        if (coalesceEffectTable == null)
        {
            coalesceEffectTable = new int[InitialCoalesceEffectTableCap];
            coalesceEffectEntries = new CoalesceEffectEntry[InitialCoalesceEffectCap];
            coalesceEffectLastBatch = new int[InitialCoalesceEffectCap];
        }
    }

    private static void EnsureCoalesceKeySpanBuffers(int keyCount)
    {
        CoalesceKeySpan[]? spans = coalesceKeySpans;
        if (spans == null || spans.Length < keyCount)
        {
            int cap = spans == null ? InitialCoalesceKeyCap : spans.Length;
            while (cap < keyCount) { cap <<= 1; }
            coalesceKeySpans = new CoalesceKeySpan[cap];
            coalesceKeyBarrierSlot = new int[cap];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int MixHash(uint h)
    {
        h ^= h >> 16;
        h *= 0x85EBCA6Bu;
        h ^= h >> 13;
        return (int)h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeCoalesceKeyHash(Texture2D? tex, Effect? eff, Dictionary<string, object>? prms)
    {
        uint h = tex != null ? (uint)tex.SortingKey : 0u;
        if (eff != null) { h = (h * 397u) ^ (uint)RuntimeHelpers.GetHashCode(eff); }
        if (prms != null) { h = (h * 397u) ^ (uint)RuntimeHelpers.GetHashCode(prms); }
        return MixHash(h);
    }

    private static void GrowCoalesceKeyTable()
    {
        int newCap = coalesceKeyTable!.Length << 1;
        int[] newTable = new int[newCap];
        int mask = newCap - 1;
        CoalesceKeyEntry[] entries = coalesceKeyEntries!;
        int kc = coalesceKeyCount;

        ref int newTableRef = ref MemoryMarshal.GetArrayDataReference(newTable);
        ref CoalesceKeyEntry entryRef = ref MemoryMarshal.GetArrayDataReference(entries);
        for (int id = 0; id < kc; id++)
        {
            ref CoalesceKeyEntry entry = ref Unsafe.Add(ref entryRef, id);
            int slot = ComputeCoalesceKeyHash(entry.Tex, entry.Eff, entry.Params) & mask;
            while (Unsafe.Add(ref newTableRef, slot) != 0) { slot = (slot + 1) & mask; }
            Unsafe.Add(ref newTableRef, slot) = id + 1;
            entry.Slot = slot;
        }
        coalesceKeyTable = newTable;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int InternCoalesceKey(Texture2D? tex, Effect? eff, Dictionary<string, object>? prms)
    {
        if (eff == null && prms == null && tex != null)
        {
            int cSlot = tex.SortingKey & CoalesceTexCacheMask;
            if (ReferenceEquals(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(coalesceTexCacheTex!), cSlot), tex))
            {
                return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(coalesceTexCacheId!), cSlot);
            }
        }

        int hash = ComputeCoalesceKeyHash(tex, eff, prms);
        int[] table = coalesceKeyTable!;
        CoalesceKeyEntry[] entries = coalesceKeyEntries!;
        int mask = table.Length - 1;
        int slot = hash & mask;

        ref int tableRef = ref MemoryMarshal.GetArrayDataReference(table);
        ref CoalesceKeyEntry entryRef = ref MemoryMarshal.GetArrayDataReference(entries);
        while (true)
        {
            int entryIdx = Unsafe.Add(ref tableRef, slot);
            if (entryIdx == 0) { break; }
            int id = entryIdx - 1;
            ref CoalesceKeyEntry existing = ref Unsafe.Add(ref entryRef, id);
            if (ReferenceEquals(existing.Tex, tex) && ReferenceEquals(existing.Eff, eff) && ReferenceEquals(existing.Params, prms))
            {
                if (eff == null && prms == null && tex != null)
                {
                    int cSlot = tex.SortingKey & CoalesceTexCacheMask;
                    coalesceTexCacheTex![cSlot] = tex;
                    coalesceTexCacheId![cSlot] = id;
                }
                return id;
            }
            slot = (slot + 1) & mask;
        }

        int newId = coalesceKeyCount;
        if ((newId + 1) * 2 > table.Length)
        {
            GrowCoalesceKeyTable();
            table = coalesceKeyTable!;
            mask = table.Length - 1;
            slot = hash & mask;
            tableRef = ref MemoryMarshal.GetArrayDataReference(table);
            while (Unsafe.Add(ref tableRef, slot) != 0) { slot = (slot + 1) & mask; }
        }

        if (newId >= entries.Length)
        {
            Array.Resize(ref coalesceKeyEntries, entries.Length << 1);
            entries = coalesceKeyEntries!;
        }

        entries[newId] = new CoalesceKeyEntry { Tex = tex, Eff = eff, Params = prms, Slot = slot, EffectIdx = -1 };
        Unsafe.Add(ref tableRef, slot) = newId + 1;
        coalesceKeyCount = newId + 1;
        if (eff == null && prms == null && tex != null)
        {
            int cSlot = tex.SortingKey & CoalesceTexCacheMask;
            coalesceTexCacheTex![cSlot] = tex;
            coalesceTexCacheId![cSlot] = newId;
        }
        return newId;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ClearCoalesceKeyTable()
    {
        int kc = coalesceKeyCount;
        if (kc <= 0) { return; }

        int[]? table = coalesceKeyTable;
        CoalesceKeyEntry[]? entries = coalesceKeyEntries;
        if (table != null && entries != null)
        {
            ref int tableRef = ref MemoryMarshal.GetArrayDataReference(table);
            ref CoalesceKeyEntry entryRef = ref MemoryMarshal.GetArrayDataReference(entries);
            for (int k = 0; k < kc; k++)
            {
                Unsafe.Add(ref tableRef, Unsafe.Add(ref entryRef, k).Slot) = 0;
            }
            Array.Clear(entries, 0, kc);
        }
        if (coalesceTexCacheTex != null)
        {
            Array.Clear(coalesceTexCacheTex, 0, coalesceTexCacheTex.Length);
        }
        coalesceKeyCount = 0;
    }

    private static void GrowCoalesceEffectTable(int effectCount)
    {
        int newCap = coalesceEffectTable!.Length << 1;
        int[] newTable = new int[newCap];
        int mask = newCap - 1;
        CoalesceEffectEntry[] entries = coalesceEffectEntries!;

        for (int i = 0; i < effectCount; i++)
        {
            int slot = MixHash((uint)RuntimeHelpers.GetHashCode(entries[i].Eff!)) & mask;
            while (newTable[slot] != 0) { slot = (slot + 1) & mask; }
            newTable[slot] = i + 1;
            entries[i].Slot = slot;
        }
        coalesceEffectTable = newTable;
    }

    private static bool IsCleanSinglePassEffect(Effect eff, bool validateGpuEffects)
    {
        if (eff.GetType() != typeof(Effect)) { return false; }
        EffectTechnique? tech = eff.CurrentTechnique;
        if (tech == null) { return !validateGpuEffects; }
        EffectPassCollection? passes = tech.Passes;
        if (passes == null || passes.Count != 1) { return false; }
        EffectPass pass0 = passes[0];
        return !PassHasVertexShader(pass0) && !PassHasDeviceState(pass0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string? GetSingleParamKey(Dictionary<string, object>? dict)
    {
        if (dict == null || dict.Count != 1) { return null; }
        Dictionary<string, object>.Enumerator e = dict.GetEnumerator();
        return e.MoveNext() ? e.Current.Key : null;
    }

    private static bool ParamSchemasMatch(in CoalesceEffectEntry ee, Dictionary<string, object>? b)
    {
        Dictionary<string, object>? a = ee.FirstParams;
        if (ReferenceEquals(a, b)) { return true; }
        if (a == null || b == null || a.Count != b.Count) { return false; }

        if (ee.SingleParamKey != null)
        {
            Dictionary<string, object>.Enumerator e = b.GetEnumerator();
            if (!e.MoveNext()) { return false; }
            string keyB = e.Current.Key;
            if (ReferenceEquals(ee.SingleParamKey, keyB)) { return true; }
            return a.Comparer.Equals(ee.SingleParamKey, keyB) && b.Comparer.Equals(ee.SingleParamKey, keyB);
        }

        foreach (string key in b.Keys)
        {
            if (!a.ContainsKey(key)) { return false; }
        }
        if (!ReferenceEquals(a.Comparer, b.Comparer) && !a.Comparer.Equals(b.Comparer))
        {
            foreach (string key in a.Keys)
            {
                if (!b.ContainsKey(key)) { return false; }
            }
        }
        return true;
    }

    private static bool ValidateAndClassifyCoalesceEffects(int keyCount, bool validateGpuEffects, out int barrierCount)
    {
        barrierCount = 0;
        int effectCount = 0;
        bool usingHashTable = false;
        CoalesceKeyEntry[] keys = coalesceKeyEntries!;
        int[] effTable = coalesceEffectTable!;
        CoalesceEffectEntry[] effEntries = coalesceEffectEntries!;
        ref CoalesceKeyEntry keysRef = ref MemoryMarshal.GetArrayDataReference(keys);
        ref CoalesceEffectEntry effEntriesRef = ref MemoryMarshal.GetArrayDataReference(effEntries);

        try
        {
            for (int k = 0; k < keyCount; k++)
            {
                ref CoalesceKeyEntry ke = ref Unsafe.Add(ref keysRef, k);
                Effect? eff = ke.Eff;
                if (eff == null)
                {
                    ke.EffectIdx = -1;
                    continue;
                }

                int foundIdx = -1;
                if (!usingHashTable)
                {
                    for (int e = 0; e < effectCount; e++)
                    {
                        if (ReferenceEquals(Unsafe.Add(ref effEntriesRef, e).Eff, eff))
                        {
                            foundIdx = e;
                            break;
                        }
                    }
                }
                else
                {
                    int hash = MixHash((uint)RuntimeHelpers.GetHashCode(eff));
                    int mask = effTable.Length - 1;
                    int slot = hash & mask;
                    while (true)
                    {
                        int entry = effTable[slot];
                        if (entry == 0) { break; }
                        int idx = entry - 1;
                        if (ReferenceEquals(Unsafe.Add(ref effEntriesRef, idx).Eff, eff))
                        {
                            foundIdx = idx;
                            break;
                        }
                        slot = (slot + 1) & mask;
                    }
                }

                if (foundIdx >= 0)
                {
                    ke.EffectIdx = foundIdx;
                    ref CoalesceEffectEntry ee = ref Unsafe.Add(ref effEntriesRef, foundIdx);
                    if (ee.BarrierId < 0 && !ReferenceEquals(ee.FirstParams, ke.Params) && !ParamSchemasMatch(in ee, ke.Params))
                    {
                        ee.BarrierId = barrierCount++;
                    }
                }
                else
                {
                    if (!IsCleanSinglePassEffect(eff, validateGpuEffects)) { return false; }

                    if (effectCount >= effEntries.Length)
                    {
                        Array.Resize(ref coalesceEffectEntries, effEntries.Length << 1);
                        effEntries = coalesceEffectEntries!;
                        effEntriesRef = ref MemoryMarshal.GetArrayDataReference(effEntries);
                    }

                    int newIdx = effectCount;
                    int nextCount = newIdx + 1;
                    int slot = -1;
                    if (!usingHashTable && nextCount > 8)
                    {
                        usingHashTable = true;
                        for (int i = 0; i < newIdx; i++)
                        {
                            int s = MixHash((uint)RuntimeHelpers.GetHashCode(effEntries[i].Eff!)) & (effTable.Length - 1);
                            while (effTable[s] != 0) { s = (s + 1) & (effTable.Length - 1); }
                            effTable[s] = i + 1;
                            effEntries[i].Slot = s;
                        }
                    }
                    if (usingHashTable)
                    {
                        if (nextCount * 2 > effTable.Length)
                        {
                            GrowCoalesceEffectTable(newIdx);
                            effTable = coalesceEffectTable!;
                        }
                        int mask = effTable.Length - 1;
                        slot = MixHash((uint)RuntimeHelpers.GetHashCode(eff)) & mask;
                        while (effTable[slot] != 0) { slot = (slot + 1) & mask; }
                        effTable[slot] = nextCount;
                    }

                    effEntries[newIdx] = new CoalesceEffectEntry
                    {
                        Eff = eff,
                        FirstParams = ke.Params,
                        SingleParamKey = GetSingleParamKey(ke.Params),
                        BarrierId = -1,
                        Slot = slot
                    };
                    effectCount = nextCount;
                    ke.EffectIdx = newIdx;
                }
            }

            EnsureCoalesceKeySpanBuffers(keyCount);
            CoalesceKeySpan[] keySpans = coalesceKeySpans!;
            keySpans.AsSpan(0, keyCount).Clear();

            if (barrierCount > 0)
            {
                if (coalesceEffectLastBatch == null || coalesceEffectLastBatch.Length < barrierCount)
                {
                    int cap = coalesceEffectLastBatch == null ? InitialCoalesceEffectCap : coalesceEffectLastBatch.Length;
                    while (cap < barrierCount) { cap <<= 1; }
                    coalesceEffectLastBatch = new int[cap];
                }
                coalesceEffectLastBatch.AsSpan(0, barrierCount).Clear();

                int[] keyBarriers = coalesceKeyBarrierSlot!;
                keyBarriers.AsSpan(0, keyCount).Clear();
                for (int k = 0; k < keyCount; k++)
                {
                    int eIdx = keys[k].EffectIdx;
                    if (eIdx >= 0 && effEntries[eIdx].BarrierId >= 0)
                    {
                        keyBarriers[k] = effEntries[eIdx].BarrierId + 1;
                    }
                }
            }

            return true;
        }
        finally
        {
            if (effectCount > 0)
            {
                if (usingHashTable)
                {
                    int[] t = coalesceEffectTable!;
                    for (int i = 0; i < effectCount; i++)
                    {
                        int s = effEntries[i].Slot;
                        if (s >= 0) { t[s] = 0; }
                    }
                }
                Array.Clear(effEntries, 0, effectCount);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ClampGridCell(float v, int maxCell) => v <= 0f ? 0 : (v >= maxCell ? maxCell : (int)v);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void QuantizeBoundsScalar(
        in CoalesceBounds cb,
        float sceneMinX, float sceneMinY, float invW, float invH, float padCellsX, float padCellsY,
        out Vector128<int> qIdx, out Vector128<int> uIdx)
    {
        float fux0 = (cb.MinX - sceneMinX) * invW;
        float fux1 = (cb.MaxX - sceneMinX) * invW;
        float fuy0 = (cb.MinY - sceneMinY) * invH;
        float fuy1 = (cb.MaxY - sceneMinY) * invH;

        qIdx = Vector128.Create(
            ClampGridCell(fux0 - padCellsX, CoalesceGridMaxX),
            ClampGridCell(fux1 + padCellsX, CoalesceGridMaxX),
            ClampGridCell(fuy0 - padCellsY, CoalesceGridMaxY),
            ClampGridCell(fuy1 + padCellsY, CoalesceGridMaxY));
        uIdx = Vector128.Create(
            ClampGridCell(fux0, CoalesceGridMaxX),
            ClampGridCell(fux1, CoalesceGridMaxX),
            ClampGridCell(fuy0, CoalesceGridMaxY),
            ClampGridCell(fuy1, CoalesceGridMaxY));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void QuantizeBoundsSse2(
        in CoalesceBounds cb,
        Vector128<float> vSceneMin, Vector128<float> vInv, Vector128<float> vPad, Vector128<float> vZero, Vector128<float> vMaxCell,
        out Vector128<int> qIdx, out Vector128<int> uIdx)
    {
        Vector128<float> v = Unsafe.As<CoalesceBounds, Vector128<float>>(ref Unsafe.AsRef(in cb));
        Vector128<float> u = Sse.Multiply(Sse.Subtract(v, vSceneMin), vInv);
        qIdx = Sse2.ConvertToVector128Int32WithTruncation(Sse.Min(Sse.Max(Sse.Add(u, vPad), vZero), vMaxCell));
        uIdx = Sse2.ConvertToVector128Int32WithTruncation(Sse.Min(Sse.Max(u, vZero), vMaxCell));
    }

    internal static void CoalesceBatchItems(object batcher, int count) =>
        CoalesceBatchItemsCore(batcher, count, 2.0f, 2.0f, validateGpuEffects: false, hasViewport: false, viewportBounds: default, orderIdx: null);

    private static bool TryComputeCoalesceTransform(
        GraphicsDevice device, EffectPass? defaultSpritePass,
        out float padX, out float padY, out bool hasViewport, out CoalesceBounds viewportBounds)
    {
        padX = padY = 0f;
        hasViewport = false;
        viewportBounds = default;
        if (defaultSpritePass == null) { return false; }

        Effect? eff = EffectPassEffect(defaultSpritePass);
        EffectParameterCollection? pars = eff?.Parameters;
        if (pars == null || pars.Count == 0) { return false; }

        EffectParameter? matParam = pars[0];
        if (matParam == null || matParam.Name != "MatrixTransform") { matParam = pars["MatrixTransform"]; }
        if (matParam is not { ParameterClass: EffectParameterClass.Matrix, ParameterType: EffectParameterType.Single, RowCount: 4, ColumnCount: 4 })
        {
            return false;
        }

        Viewport vp = device.Viewport;
        if (vp.Width <= 0 || vp.Height <= 0) { return false; }

        Matrix m;
        try { m = matParam.GetValueMatrix(); }
        catch { return false; }

        if (!float.IsFinite(m.M11) || !float.IsFinite(m.M12) || !float.IsFinite(m.M21) || !float.IsFinite(m.M22)) { return false; }

        float halfW = vp.Width * 0.5f, halfH = vp.Height * 0.5f;
        float sx0 = m.M11 * halfW, sx1 = m.M12 * halfH;
        float sy0 = m.M21 * halfW, sy1 = m.M22 * halfH;
        float scaleX = MathF.Sqrt(sx0 * sx0 + sx1 * sx1);
        float scaleY = MathF.Sqrt(sy0 * sy0 + sy1 * sy1);
        if (!float.IsFinite(scaleX) || !float.IsFinite(scaleY)) { return false; }

        padX = scaleX > 1e-4f ? Math.Clamp(2.0f / scaleX, 2.0f, 64.0f) : 64.0f;
        padY = scaleY > 1e-4f ? Math.Clamp(2.0f / scaleY, 2.0f, 64.0f) : 64.0f;

        if (m.M14 == 0f && m.M24 == 0f && m.M34 == 0f && m.M44 == 1f && m.M31 == 0f && m.M32 == 0f)
        {
            Matrix inv = Matrix.Invert(m);
            if (float.IsFinite(inv.M11) && float.IsFinite(inv.M12) &&
                float.IsFinite(inv.M21) && float.IsFinite(inv.M22) &&
                float.IsFinite(inv.M41) && float.IsFinite(inv.M42))
            {
                float ex = MathF.Abs(inv.M11) + MathF.Abs(inv.M21);
                float ey = MathF.Abs(inv.M12) + MathF.Abs(inv.M22);
                viewportBounds = new CoalesceBounds { MinX = inv.M41 - ex, MaxX = inv.M41 + ex, MinY = inv.M42 - ey, MaxY = inv.M42 + ey };
                hasViewport = float.IsFinite(viewportBounds.MinX) && float.IsFinite(viewportBounds.MaxX) &&
                              float.IsFinite(viewportBounds.MinY) && float.IsFinite(viewportBounds.MaxY);
            }
        }
        return true;
    }

    private static bool TryCoalesceBatch(
        object batcher, int count, SpriteSortMode sortMode,
        GraphicsDevice device, EffectPass? defaultSpritePass, int[]? orderIdx)
    {
        if (count < 24 || sortMode == SpriteSortMode.Immediate) { return false; }

        DepthStencilState? dss = device.DepthStencilState;
        if (dss == null ||
            (!ReferenceEquals(dss, DepthStencilState.None) &&
             !ReferenceEquals(dss, DepthStencilState.DepthRead) &&
             GdActiveDepthFormat(device) != DepthFormat.None))
        {
            CoalesceBailState++;
            return false;
        }

        BlendState? bs = device.BlendState;
        if (ClientStaticWallsOpt.IsArranged(bs)) { return false; }
        if (!ReferenceEquals(bs, BlendState.NonPremultiplied) &&
            !ReferenceEquals(bs, BlendState.Additive) &&
            !ReferenceEquals(bs, BlendState.Opaque))
        {
            CoalesceBailState++;
            return false;
        }

        if (!TryComputeCoalesceTransform(device, defaultSpritePass, out float padX, out float padY, out bool hasViewport, out CoalesceBounds viewportBounds))
        {
            CoalesceBailPad++;
            return false;
        }
        return CoalesceBatchItemsCore(batcher, count, padX, padY, validateGpuEffects: true, hasViewport, viewportBounds, orderIdx);
    }

    private static bool TryResolveGridBounds(
        in CoalesceExtractState state, bool hasViewport, in CoalesceBounds vp, float padX, float padY,
        out float minX, out float maxX, out float minY, out float maxY, out float spanX, out float spanY)
    {
        minX = Sse.IsSupported ? state.SceneLo.GetElement(0) : state.SceneMinX;
        maxX = Sse.IsSupported ? state.SceneHi.GetElement(0) : state.SceneMaxX;
        minY = Sse.IsSupported ? state.SceneLo.GetElement(1) : state.SceneMinY;
        maxY = Sse.IsSupported ? state.SceneHi.GetElement(1) : state.SceneMaxY;
        spanX = maxX - minX;
        spanY = maxY - minY;
        if (!float.IsFinite(spanX) || !float.IsFinite(spanY) || (spanX <= 1e-3f && spanY <= 1e-3f)) { return false; }

        if (hasViewport)
        {
            float cMinX = MathF.Max(minX, vp.MinX - padX), cMaxX = MathF.Min(maxX, vp.MaxX + padX);
            float cMinY = MathF.Max(minY, vp.MinY - padY), cMaxY = MathF.Min(maxY, vp.MaxY + padY);
            float cSpanX = cMaxX - cMinX, cSpanY = cMaxY - cMinY;
            if (cSpanX > 1e-3f && cSpanY > 1e-3f && float.IsFinite(cSpanX) && float.IsFinite(cSpanY))
            {
                minX = cMinX; maxX = cMaxX; spanX = cSpanX;
                minY = cMinY; maxY = cMaxY; spanY = cSpanY;
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ScanLargeSpriteBlockers(
        ref LargeSpriteEntry largeRef, int largeCount, int maxLargeBatchId,
        in CoalesceBounds cb, float exactPadX, float exactPadY, int blocker)
    {
        float cbMinX = cb.MinX, cbMaxXP = cb.MaxX + exactPadX;
        float cbMinY = cb.MinY, cbMaxYP = cb.MaxY + exactPadY;
        for (int li = 0; li < largeCount; li++)
        {
            ref LargeSpriteEntry ls = ref Unsafe.Add(ref largeRef, li);
            if (ls.BatchId <= blocker) { continue; }
            if (cbMaxXP >= ls.Bounds.MinX && ls.Bounds.MaxX + exactPadX >= cbMinX &&
                cbMaxYP >= ls.Bounds.MinY && ls.Bounds.MaxY + exactPadY >= cbMinY)
            {
                blocker = ls.BatchId;
                if (blocker >= maxLargeBatchId) { break; }
            }
        }
        return blocker;
    }

    private static void BuildCoalescedOrder(
        ref CoalesceBatch batchRef, ref int sNextRef, int batchCount, int[]? orderIdx, int[] reorderIdx)
    {
        ref int outIdxRef = ref MemoryMarshal.GetArrayDataReference(reorderIdx);
        int outPos = 0;
        if (orderIdx != null)
        {
            ref int orderRef = ref MemoryMarshal.GetArrayDataReference(orderIdx);
            for (int b = 1; b <= batchCount; b++)
            {
                for (int idx = Unsafe.Add(ref batchRef, b).Head; idx >= 0; idx = Unsafe.Add(ref sNextRef, idx))
                {
                    Unsafe.Add(ref outIdxRef, outPos++) = Unsafe.Add(ref orderRef, idx);
                }
            }
        }
        else
        {
            for (int b = 1; b <= batchCount; b++)
            {
                for (int idx = Unsafe.Add(ref batchRef, b).Head; idx >= 0; idx = Unsafe.Add(ref sNextRef, idx))
                {
                    Unsafe.Add(ref outIdxRef, outPos++) = idx;
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool CoalesceBatchItemsCore(
        object batcher, int count, float padX, float padY, bool validateGpuEffects,
        bool hasViewport, CoalesceBounds viewportBounds, int[]? orderIdx)
    {
        if (count <= 2) { return false; }
        if (!float.IsFinite(padX) || !float.IsFinite(padY) || padX < 0f || padY < 0f) { CoalesceBailPad++; return false; }

        ReorderBatchItemsDelegate? reorder = batcherReorderItems;
        if (reorder == null || (orderIdx != null ? batcherExtractCoalesceDataIndexed == null : batcherExtractCoalesceData == null))
        {
            CoalesceBailExtract++;
            return false;
        }

        EnsureCoalesceBuffers(count);

        CoalesceBounds[] bounds = coalesceBounds!;
        int[] spriteKeyIds = coalesceSpriteKeyIds!;

        try
        {
            CoalesceExtractState state = CoalesceExtractState.Create(bounds, spriteKeyIds);
            bool extracted = orderIdx != null
                ? batcherExtractCoalesceDataIndexed!(batcher, count, orderIdx, ref state)
                : batcherExtractCoalesceData!(batcher, count, ref state);
            if (!extracted) { CoalesceBailExtract++; return false; }

            int existingRuns = state.ExistingRuns;
            if (existingRuns <= 1) { return false; }
            int keyCount = coalesceKeyCount;
            if (existingRuns <= keyCount) { CoalesceBailNoGain++; return false; }

            if (!TryResolveGridBounds(in state, hasViewport, in viewportBounds, padX, padY,
                    out float sceneMinX, out float sceneMaxX, out float sceneMinY, out float sceneMaxY, out float spanX, out float spanY))
            { CoalesceBailExtract++; return false; }

            if (!ValidateAndClassifyCoalesceEffects(keyCount, validateGpuEffects, out int barrierCount)) { CoalesceBailEffect++; return false; }

            int[] cellLastBatch = coalesceCellLastBatch!;
            cellLastBatch.AsSpan().Clear();

            CoalesceBatch[] batches = coalesceBatches!;
            batches[0].Key = -1;
            int[]? keyBarriers = barrierCount > 0 ? coalesceKeyBarrierSlot : null;
            int[]? effLastBatch = barrierCount > 0 ? coalesceEffectLastBatch : null;

            float invW = spanX > 1e-3f ? (CoalesceGridW - 0.001f) / spanX : 0f;
            float invH = spanY > 1e-3f ? (CoalesceGridH - 0.001f) / spanY : 0f;
            float exactPadX = padX + MathF.Max(1e-3f, MathF.Max(MathF.Abs(sceneMinX), MathF.Abs(sceneMaxX)) * 1e-5f);
            float exactPadY = padY + MathF.Max(1e-3f, MathF.Max(MathF.Abs(sceneMinY), MathF.Abs(sceneMaxY)) * 1e-5f);
            float padCellsX = exactPadX * invW;
            float padCellsY = exactPadY * invH;

            ref CoalesceBounds boundsRef = ref MemoryMarshal.GetArrayDataReference(bounds);
            ref int keyIdRef = ref MemoryMarshal.GetArrayDataReference(spriteKeyIds);
            ref int cellRef = ref MemoryMarshal.GetArrayDataReference(cellLastBatch);
            ref CoalesceKeySpan kSpanRef = ref MemoryMarshal.GetArrayDataReference(coalesceKeySpans!);
            ref CoalesceBatch batchRef = ref MemoryMarshal.GetArrayDataReference(batches);
            ref int sNextRef = ref MemoryMarshal.GetArrayDataReference(coalesceSpriteNext!);
            ref LargeSpriteEntry largeRef = ref MemoryMarshal.GetArrayDataReference(coalesceLargeSprites!);

            Vector128<float> vSceneMin = Sse2.IsSupported ? Vector128.Create(sceneMinX, sceneMinX, sceneMinY, sceneMinY) : default;
            Vector128<float> vInv = Sse2.IsSupported ? Vector128.Create(invW, invW, invH, invH) : default;
            Vector128<float> vPad = Sse2.IsSupported ? Vector128.Create(-padCellsX, padCellsX, -padCellsY, padCellsY) : default;
            Vector128<float> vZero = Vector128<float>.Zero;
            Vector128<float> vMaxCell = Sse2.IsSupported
                ? Vector128.Create((float)CoalesceGridMaxX, (float)CoalesceGridMaxX, (float)CoalesceGridMaxY, (float)CoalesceGridMaxY)
                : default;

            int batchCount = 0, largeCount = 0, maxLargeBatchId = 0;

            for (int i = 0; i < count; i++)
            {
                ref readonly CoalesceBounds cb = ref Unsafe.Add(ref boundsRef, i);
                Vector128<int> qIdx, uIdx;
                if (Sse2.IsSupported) { QuantizeBoundsSse2(in cb, vSceneMin, vInv, vPad, vZero, vMaxCell, out qIdx, out uIdx); }
                else { QuantizeBoundsScalar(in cb, sceneMinX, sceneMinY, invW, invH, padCellsX, padCellsY, out qIdx, out uIdx); }
                ulong qLo = qIdx.AsUInt64().ToScalar();
                ulong qHi = Sse2.IsSupported ? Sse2.ShiftRightLogical128BitLane(qIdx, 8).AsUInt64().ToScalar() : qIdx.AsUInt64().GetElement(1);
                int qx0 = (int)qLo, qx1 = (int)(qLo >> 32), qy0 = (int)qHi, qy1 = (int)(qHi >> 32);

                int blocker = 0;
                for (int gy = qy0; gy <= qy1; gy++)
                {
                    ref int row = ref Unsafe.Add(ref cellRef, gy << CoalesceGridWShift);
                    for (int gx = qx0; gx <= qx1; gx++)
                    {
                        blocker = Math.Max(blocker, Unsafe.Add(ref row, gx));
                    }
                }

                if (largeCount > 0 && blocker < maxLargeBatchId) { blocker = ScanLargeSpriteBlockers(ref largeRef, largeCount, maxLargeBatchId, in cb, exactPadX, exactPadY, blocker); }

                int k = Unsafe.Add(ref keyIdRef, i);
                int barrierSlot = keyBarriers != null ? Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(keyBarriers), k) : 0;
                if (barrierSlot > 0) { blocker = Math.Max(blocker, Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(effLastBatch!), barrierSlot - 1)); }

                int minAllowed = blocker + (Unsafe.Add(ref batchRef, blocker).Key == k ? 0 : 1);

                ref CoalesceKeySpan ks = ref Unsafe.Add(ref kSpanRef, k);
                int lastSameKey = ks.Last;
                int b;
                if (lastSameKey < minAllowed)
                {
                    b = batchCount + 1;
                    if (b >= existingRuns) { CoalesceBailNoGain++; return false; }
                    batchCount = b;
                    ref CoalesceBatch nb = ref Unsafe.Add(ref batchRef, b);
                    nb.Key = k; nb.Head = i; nb.Tail = i; nb.PrevSameKey = lastSameKey;
                    Unsafe.Add(ref sNextRef, i) = -1;
                    if (lastSameKey == 0) { ks.First = b; }
                    ks.Last = b;
                }
                else
                {
                    int firstSameKey = ks.First;
                    if (firstSameKey >= minAllowed) { b = firstSameKey; }
                    else
                    {
                        b = lastSameKey;
                        for (int prev = Unsafe.Add(ref batchRef, b).PrevSameKey; prev >= minAllowed; prev = Unsafe.Add(ref batchRef, b).PrevSameKey) { b = prev; }
                    }
                    ref CoalesceBatch eb = ref Unsafe.Add(ref batchRef, b);
                    Unsafe.Add(ref sNextRef, eb.Tail) = i;
                    eb.Tail = i;
                    Unsafe.Add(ref sNextRef, i) = -1;
                }

                if (barrierSlot > 0) { Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(effLastBatch!), barrierSlot - 1) = b; }

                ulong uLo = uIdx.AsUInt64().ToScalar();
                ulong uHi = Sse2.IsSupported ? Sse2.ShiftRightLogical128BitLane(uIdx, 8).AsUInt64().ToScalar() : uIdx.AsUInt64().GetElement(1);
                int ux0 = (int)uLo, ux1 = (int)(uLo >> 32), uy0 = (int)uHi, uy1 = (int)(uHi >> 32);

                if ((ux1 - ux0 + 1) * (uy1 - uy0 + 1) > CoalesceLargeSpriteCellThreshold && largeCount < MaxCoalesceLargeSprites)
                {
                    ref LargeSpriteEntry ls = ref Unsafe.Add(ref largeRef, largeCount++);
                    ls.Bounds = cb; ls.BatchId = b;
                    if (b > maxLargeBatchId) { maxLargeBatchId = b; }
                }
                else
                {
                    for (int gy = uy0; gy <= uy1; gy++)
                    {
                        ref int row = ref Unsafe.Add(ref cellRef, gy << CoalesceGridWShift);
                        for (int gx = ux0; gx <= ux1; gx++) { Unsafe.Add(ref row, gx) = b; }
                    }
                }
            }

            int[] reorderIdx = coalesceReorderIdx!;
            BuildCoalescedOrder(ref batchRef, ref sNextRef, batchCount, orderIdx, reorderIdx);
            reorder(batcher, count, reorderIdx, EnsureSortItemScratch(count));
            CoalescedBatches++;
            CoalescedRunsSaved += existingRuns - batchCount;
            return true;
        }
        finally { ClearCoalesceKeyTable(); }
    }
}
#endif
