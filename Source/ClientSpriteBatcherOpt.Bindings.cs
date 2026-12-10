#if CLIENT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientSpriteBatcherOpt
{
    private delegate int PackSpriteBatchChunkDelegate(object batcher, int batchStart, int chunkCount, SpriteRun[] runs);
    private delegate void ExtractSortKeysDelegate(object batcher, int count, ulong[] keys, int[] indices, ref SortExtractState state);
    private delegate void ReorderBatchItemsDelegate(object batcher, int count, int[] finalIdx, Array scratch);
    private delegate bool ExtractCoalesceDataDelegate(object batcher, int count, ref CoalesceExtractState state);
    private delegate bool ExtractCoalesceDataIndexedDelegate(object batcher, int count, int[] orderIdx, ref CoalesceExtractState state);
    private delegate void SubmitSpriteQuadDelegate(
        SpriteBatch sb,
        Texture2D tex,
        float sortKey,
        in SpriteQuadDesc quad);
    private delegate void SubmitWireQuadDelegate(
        SpriteBatch sb,
        Texture2D tex,
        float sortKey,
        VertexPositionColorTexture[] verts,
        float offsetX,
        float offsetY,
        Color color);

    private readonly record struct BatcherFields(
        Type BatcherType, Type BatchItemType,
        FieldInfo Device, FieldInfo Count, FieldInfo List, FieldInfo VertArray,
        FieldInfo ItemTex, FieldInfo ItemEffect, FieldInfo ItemSortKey,
        FieldInfo ItemTL, FieldInfo ItemTR, FieldInfo ItemBL, FieldInfo ItemBR);

    private static Type? cachedBatchItemType;
    private static Func<SpriteBatch, int>? getSpriteBatchItemCount;

    private static Func<object, GraphicsDevice>? batcherGetDevice;
    private static Func<object, int>? batcherGetCount;
    private static Action<object, int>? batcherSetCount;
    private static Func<object, VertexPositionColorTexture[]>? batcherGetVertexArray;
    private static Action<object, VertexPositionColorTexture[]>? batcherSetVertexArray;
    private static Action<object, int>? batcherSortItems;
    private static ExtractSortKeysDelegate? batcherExtractSortKeys;
    private static ReorderBatchItemsDelegate? batcherReorderItems;
    private static ExtractCoalesceDataDelegate? batcherExtractCoalesceData;
    private static ExtractCoalesceDataIndexedDelegate? batcherExtractCoalesceDataIndexed;
    private static PackSpriteBatchChunkDelegate? batcherPackChunk;
    private static SubmitSpriteQuadDelegate? submitSpriteQuad;
    private static SubmitWireQuadDelegate? submitWireQuad;

    private static Func<EffectPass, bool>? effectPassHasVertexShader;

    private static void ResetBindings()
    {
        cachedBatchItemType = null;
        getSpriteBatchItemCount = null;
        ResetVertexUploadBindings();
        batcherGetDevice = null;
        batcherGetCount = null;
        batcherSetCount = null;
        batcherGetVertexArray = null;
        batcherSetVertexArray = null;
        batcherSortItems = null;
        batcherExtractSortKeys = null;
        batcherReorderItems = null;
        batcherExtractCoalesceData = null;
        batcherExtractCoalesceDataIndexed = null;
        batcherPackChunk = null;
        submitSpriteQuad = null;
        submitWireQuad = null;
        effectPassHasVertexShader = null;
        ResetDx11StreakBindings();
    }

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

    private static Action<object, T> EmitCastFieldSetter<T>(Type ownerType, FieldInfo field, string name)
    {
        var dm = new DynamicMethod(name, typeof(void), new[] { typeof(object), typeof(T) }, ownerType, skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, ownerType);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stfld, field);
        il.Emit(OpCodes.Ret);
        return (Action<object, T>)dm.CreateDelegate(typeof(Action<object, T>));
    }

    private static void InitReflectionHelpers()
    {
        Assembly mgAsm = typeof(SpriteBatch).Assembly;
        Type? batcherType = mgAsm.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatcher");
        Type? batchItemType = mgAsm.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatchItem");

        if (batcherType != null)
        {
            FieldInfo? fBatcher = typeof(SpriteBatch).GetField("_batcher", AF);
            FieldInfo? fCount = batcherType.GetField("_batchItemCount", AF);
            if (fBatcher != null && !fBatcher.FieldType.IsValueType && fBatcher.FieldType == batcherType && fCount?.FieldType == typeof(int))
            {
                var dm = new DynamicMethod("BaroTurbo_GetSpriteBatchItemCount", typeof(int), new[] { typeof(SpriteBatch) }, typeof(SpriteBatch), skipVisibility: true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fBatcher);
                il.Emit(OpCodes.Ldfld, fCount);
                il.Emit(OpCodes.Ret);
                getSpriteBatchItemCount = (Func<SpriteBatch, int>)dm.CreateDelegate(typeof(Func<SpriteBatch, int>));
            }
            InitSpriteBatcherHelpers(batcherType, batchItemType);
        }

        InitVertexUploadBindings();
        InitEffectPassHelpers();
        InitDx11StreakHelpers();
    }

    private static void InitSpriteBatcherHelpers(Type batcherType, Type? batchItemType)
    {
        if (batchItemType == null) { return; }

        FieldInfo? fDevice = batcherType.GetField("_device", AF);
        FieldInfo? fCount = batcherType.GetField("_batchItemCount", AF);
        FieldInfo? fList = batcherType.GetField("_batchItemList", AF);
        FieldInfo? fVertArray = batcherType.GetField("_vertexArray", AF);
        FieldInfo? fItemTex = batchItemType.GetField("Texture", AF);
        FieldInfo? fItemEffect = batchItemType.GetField("Effect", AF);
        FieldInfo? fItemSortKey = batchItemType.GetField("SortKey", AF);
        FieldInfo? fItemTL = batchItemType.GetField("vertexTL", AF);
        FieldInfo? fItemTR = batchItemType.GetField("vertexTR", AF);
        FieldInfo? fItemBL = batchItemType.GetField("vertexBL", AF);
        FieldInfo? fItemBR = batchItemType.GetField("vertexBR", AF);

        if (fDevice == null || fCount == null || fList == null ||
            fVertArray?.FieldType != typeof(VertexPositionColorTexture[]) ||
            fItemTex == null || fItemEffect == null || fItemSortKey == null ||
            fItemTL == null || fItemTR == null || fItemBL == null || fItemBR == null)
        {
            return;
        }

        var fields = new BatcherFields(
            batcherType, batchItemType, fDevice, fCount, fList, fVertArray,
            fItemTex, fItemEffect, fItemSortKey, fItemTL, fItemTR, fItemBL, fItemBR);

        cachedBatchItemType = batchItemType;
        batcherGetDevice = EmitCastFieldGetter<GraphicsDevice>(batcherType, fDevice, "BaroTurbo_BatcherGetDevice");
        batcherGetCount = EmitCastFieldGetter<int>(batcherType, fCount, "BaroTurbo_BatcherGetCount");
        batcherGetVertexArray = EmitCastFieldGetter<VertexPositionColorTexture[]>(batcherType, fVertArray, "BaroTurbo_BatcherGetVerts");
        batcherSetCount = EmitCastFieldSetter<int>(batcherType, fCount, "BaroTurbo_BatcherSetCount");
        batcherSetVertexArray = EmitCastFieldSetter<VertexPositionColorTexture[]>(batcherType, fVertArray, "BaroTurbo_BatcherSetVerts");

        batcherExtractSortKeys = EmitExtractSortKeys(in fields);
        batcherReorderItems = EmitReorderBatchItems(in fields);
        batcherSortItems = (batcherExtractSortKeys != null && batcherReorderItems != null) ? SortBatchItemsRadix : null;
        batcherPackChunk = EmitPackSpriteBatchChunk(in fields);

        InitCoalesceExtractHelper(in fields);
        InitSubmitHelpers(in fields);
    }

    private static void InitSubmitHelpers(in BatcherFields f)
    {
        FieldInfo? fSbBatcher = typeof(SpriteBatch).GetField("_batcher", AF);
        FieldInfo? fSbEffect = typeof(SpriteBatch).GetField("_effect", AF);
        MethodInfo? mCreateItem = f.BatcherType.GetMethod("CreateBatchItem", AF, null, Type.EmptyTypes, null);

        if (fSbBatcher == null || fSbBatcher.FieldType != f.BatcherType ||
            fSbEffect == null || fSbEffect.FieldType != typeof(SpriteBatch.EffectWithParams) ||
            f.ItemEffect.FieldType != typeof(SpriteBatch.EffectWithParams) ||
            mCreateItem == null || mCreateItem.ReturnType != f.BatchItemType)
        {
            return;
        }

        submitSpriteQuad = EmitSubmitSpriteQuad(in f, fSbBatcher, fSbEffect, mCreateItem);
        submitWireQuad = EmitSubmitWireQuad(in f, fSbBatcher, fSbEffect, mCreateItem);
    }

    private static void EmitAcquireBatchItem(
        ILGenerator il,
        in BatcherFields f,
        FieldInfo fSbBatcher,
        MethodInfo mCreateItem,
        LocalBuilder locItem)
    {
        LocalBuilder locBatcher = il.DeclareLocal(f.BatcherType);
        LocalBuilder locList = il.DeclareLocal(f.List.FieldType);
        LocalBuilder locCount = il.DeclareLocal(typeof(int));
        Label lblSlow = il.DefineLabel();
        Label lblDone = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fSbBatcher);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Stloc, locBatcher);
        il.Emit(OpCodes.Ldfld, f.Count);
        il.Emit(OpCodes.Stloc, locCount);

        il.Emit(OpCodes.Ldloc, locBatcher);
        il.Emit(OpCodes.Ldfld, f.List);
        il.Emit(OpCodes.Stloc, locList);

        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Bge_Un_S, lblSlow);

        il.Emit(OpCodes.Ldloc, locBatcher);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stfld, f.Count);

        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stloc, locItem);
        il.Emit(OpCodes.Br_S, lblDone);

        il.MarkLabel(lblSlow);
        il.Emit(OpCodes.Ldloc, locBatcher);
        il.Emit(OpCodes.Call, mCreateItem);
        il.Emit(OpCodes.Stloc, locItem);

        il.MarkLabel(lblDone);
    }

    private static void EmitInitSubmittedBatchItem(
        ILGenerator il,
        in BatcherFields f,
        FieldInfo fSbBatcher,
        FieldInfo fSbEffect,
        MethodInfo mCreateItem,
        LocalBuilder locItem)
    {
        EmitAcquireBatchItem(il, in f, fSbBatcher, mCreateItem, locItem);

        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stfld, f.ItemTex);

        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fSbEffect);
        il.Emit(OpCodes.Stfld, f.ItemEffect);

        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Stfld, f.ItemSortKey);
    }

    private static void EmitLoadBatchItemVertices(ILGenerator il, in BatcherFields f, LocalBuilder locItem)
    {
        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldflda, f.ItemTL);
        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldflda, f.ItemTR);
        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldflda, f.ItemBL);
        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldflda, f.ItemBR);
    }

    private static SubmitSpriteQuadDelegate? EmitSubmitSpriteQuad(
        in BatcherFields f,
        FieldInfo fSbBatcher,
        FieldInfo fSbEffect,
        MethodInfo mCreateItem)
    {
        Type vpRef = typeof(VertexPositionColorTexture).MakeByRefType();
        MethodInfo? mWriteQuad = typeof(ClientSpriteBatcherOpt).GetMethod(
            nameof(WriteSpriteQuad),
            AF,
            null,
            new[] { typeof(SpriteQuadDesc).MakeByRefType(), vpRef, vpRef, vpRef, vpRef },
            null);
        if (mWriteQuad == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_SubmitSpriteQuad",
            typeof(void),
            new[] { typeof(SpriteBatch), typeof(Texture2D), typeof(float), typeof(SpriteQuadDesc).MakeByRefType() },
            typeof(ClientSpriteBatcherOpt),
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locItem = il.DeclareLocal(f.BatchItemType);

        EmitInitSubmittedBatchItem(il, in f, fSbBatcher, fSbEffect, mCreateItem, locItem);

        il.Emit(OpCodes.Ldarg_3);
        EmitLoadBatchItemVertices(il, in f, locItem);
        il.Emit(OpCodes.Call, mWriteQuad);
        il.Emit(OpCodes.Ret);

        return (SubmitSpriteQuadDelegate)dm.CreateDelegate(typeof(SubmitSpriteQuadDelegate));
    }

    private static SubmitWireQuadDelegate? EmitSubmitWireQuad(
        in BatcherFields f,
        FieldInfo fSbBatcher,
        FieldInfo fSbEffect,
        MethodInfo mCreateItem)
    {
        Type vpRef = typeof(VertexPositionColorTexture).MakeByRefType();
        MethodInfo? mCopyWire = typeof(ClientSpriteBatcherOpt).GetMethod(
            nameof(CopyShiftedWireQuad),
            AF,
            null,
            new[] { typeof(VertexPositionColorTexture[]), typeof(float), typeof(float), typeof(Color), vpRef, vpRef, vpRef, vpRef },
            null);
        if (mCopyWire == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_SubmitWireQuad",
            typeof(void),
            new[]
            {
                typeof(SpriteBatch), typeof(Texture2D), typeof(float),
                typeof(VertexPositionColorTexture[]), typeof(float), typeof(float), typeof(Color)
            },
            typeof(ClientSpriteBatcherOpt),
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locItem = il.DeclareLocal(f.BatchItemType);

        EmitInitSubmittedBatchItem(il, in f, fSbBatcher, fSbEffect, mCreateItem, locItem);

        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Ldarg_S, (byte)5);
        il.Emit(OpCodes.Ldarg_S, (byte)6);
        EmitLoadBatchItemVertices(il, in f, locItem);
        il.Emit(OpCodes.Call, mCopyWire);
        il.Emit(OpCodes.Ret);

        return (SubmitWireQuadDelegate)dm.CreateDelegate(typeof(SubmitWireQuadDelegate));
    }

    private static ExtractSortKeysDelegate? EmitExtractSortKeys(in BatcherFields f)
    {
        MethodInfo? mStep = typeof(ClientSpriteBatcherOpt).GetMethod(
            nameof(ExtractSortKeyItem), AF, null,
            new[] { typeof(SortExtractState).MakeByRefType(), typeof(int), typeof(ulong[]), typeof(int[]), typeof(float), typeof(Texture2D), typeof(SpriteBatch.EffectWithParams).MakeByRefType() },
            null);
        if (mStep == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_ExtractSortKeys", typeof(void),
            new[] { typeof(object), typeof(int), typeof(ulong[]), typeof(int[]), typeof(SortExtractState).MakeByRefType() },
            typeof(ClientSpriteBatcherOpt), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locItems = il.DeclareLocal(f.List.FieldType);
        LocalBuilder locItem = il.DeclareLocal(f.BatchItemType);
        LocalBuilder locI = il.DeclareLocal(typeof(int));
        Label lblCond = il.DefineLabel();
        Label lblBody = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, f.BatcherType);
        il.Emit(OpCodes.Ldfld, f.List);
        il.Emit(OpCodes.Stloc, locItems);
        il.Emit(OpCodes.Br, lblCond);

        il.MarkLabel(lblBody);
        il.Emit(OpCodes.Ldloc, locItems);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stloc, locItem);

        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldfld, f.ItemSortKey);
        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldfld, f.ItemTex);
        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldflda, f.ItemEffect);
        il.Emit(OpCodes.Call, mStep);

        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblCond);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Blt, lblBody);
        il.Emit(OpCodes.Ret);

        return (ExtractSortKeysDelegate)dm.CreateDelegate(typeof(ExtractSortKeysDelegate));
    }

    private static ReorderBatchItemsDelegate? EmitReorderBatchItems(in BatcherFields f)
    {
        MethodInfo? mArrayCopy = typeof(Array).GetMethod(nameof(Array.Copy), BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Array), typeof(int), typeof(Array), typeof(int), typeof(int) }, null);
        MethodInfo? mArrayClear = typeof(Array).GetMethod(nameof(Array.Clear), BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Array), typeof(int), typeof(int) }, null);
        if (mArrayCopy == null || mArrayClear == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_ReorderBatchItems", typeof(void),
            new[] { typeof(object), typeof(int), typeof(int[]), typeof(Array) },
            f.BatcherType, skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locItems = il.DeclareLocal(f.List.FieldType);
        LocalBuilder locScratch = il.DeclareLocal(f.List.FieldType);
        LocalBuilder locI = il.DeclareLocal(typeof(int));
        Label lblCond = il.DefineLabel();
        Label lblBody = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, f.BatcherType);
        il.Emit(OpCodes.Ldfld, f.List);
        il.Emit(OpCodes.Stloc, locItems);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Castclass, f.List.FieldType);
        il.Emit(OpCodes.Stloc, locScratch);
        il.Emit(OpCodes.Br_S, lblCond);

        il.MarkLabel(lblBody);
        il.Emit(OpCodes.Ldloc, locScratch);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locItems);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldelem_I4);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblCond);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Blt_S, lblBody);

        il.Emit(OpCodes.Ldloc, locScratch);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, locItems);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, mArrayCopy);
        il.Emit(OpCodes.Ldloc, locScratch);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, mArrayClear);
        il.Emit(OpCodes.Ret);

        return (ReorderBatchItemsDelegate)dm.CreateDelegate(typeof(ReorderBatchItemsDelegate));
    }

    private static void EmitLoadEwpField(ILGenerator il, LocalBuilder locItem, FieldInfo fItemEffect, FieldInfo fSub)
    {
        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldflda, fItemEffect);
        il.Emit(OpCodes.Ldfld, fSub);
    }

    private static PackSpriteBatchChunkDelegate? EmitPackSpriteBatchChunk(in BatcherFields f)
    {
        MethodInfo? mStartRun = typeof(ClientSpriteBatcherOpt).GetMethod(
            nameof(StartSpriteRun), AF, null,
            new[] { typeof(SpriteRun[]), typeof(int).MakeByRefType(), typeof(int), typeof(Texture2D), typeof(SpriteBatch.EffectWithParams).MakeByRefType() },
            null);
        FieldInfo? fRunQuads = typeof(SpriteRun).GetField(nameof(SpriteRun.QuadCount), AF);
        FieldInfo? fEwpEff = typeof(SpriteBatch.EffectWithParams).GetField(nameof(SpriteBatch.EffectWithParams.Effect), AF);
        FieldInfo? fEwpPrms = typeof(SpriteBatch.EffectWithParams).GetField(nameof(SpriteBatch.EffectWithParams.Params), AF);
        if (mStartRun == null || fRunQuads == null || fEwpEff == null || fEwpPrms == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_PackSpriteBatchChunk", typeof(int),
            new[] { typeof(object), typeof(int), typeof(int), typeof(SpriteRun[]) },
            typeof(ClientSpriteBatcherOpt), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locItems = il.DeclareLocal(f.List.FieldType);
        LocalBuilder locVerts = il.DeclareLocal(typeof(VertexPositionColorTexture[]));
        LocalBuilder locItem = il.DeclareLocal(f.BatchItemType);
        LocalBuilder locCurTex = il.DeclareLocal(typeof(Texture2D));
        LocalBuilder locCurEff = il.DeclareLocal(typeof(Effect));
        LocalBuilder locCurParams = il.DeclareLocal(typeof(Dictionary<string, object>));
        LocalBuilder locRunCount = il.DeclareLocal(typeof(int));
        LocalBuilder locI = il.DeclareLocal(typeof(int));
        LocalBuilder locVertIdx = il.DeclareLocal(typeof(int));
        Label lblCond = il.DefineLabel(), lblBody = il.DefineLabel(), lblNewRun = il.DefineLabel(), lblCopy = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Castclass, f.BatcherType); il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, f.List); il.Emit(OpCodes.Stloc, locItems);
        il.Emit(OpCodes.Ldfld, f.VertArray); il.Emit(OpCodes.Stloc, locVerts);
        il.Emit(OpCodes.Br, lblCond);

        il.MarkLabel(lblBody);
        il.Emit(OpCodes.Ldloc, locItems); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Ldloc, locI); il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldelem_Ref); il.Emit(OpCodes.Stloc, locItem);

        il.Emit(OpCodes.Ldloc, locRunCount); il.Emit(OpCodes.Brfalse_S, lblNewRun);
        il.Emit(OpCodes.Ldloc, locItem); il.Emit(OpCodes.Ldfld, f.ItemTex); il.Emit(OpCodes.Ldloc, locCurTex); il.Emit(OpCodes.Bne_Un_S, lblNewRun);
        EmitLoadEwpField(il, locItem, f.ItemEffect, fEwpEff); il.Emit(OpCodes.Ldloc, locCurEff); il.Emit(OpCodes.Bne_Un_S, lblNewRun);
        EmitLoadEwpField(il, locItem, f.ItemEffect, fEwpPrms); il.Emit(OpCodes.Ldloc, locCurParams); il.Emit(OpCodes.Bne_Un_S, lblNewRun);

        il.Emit(OpCodes.Ldarg_3); il.Emit(OpCodes.Ldloc, locRunCount); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldelema, typeof(SpriteRun)); il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, fRunQuads); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stfld, fRunQuads);
        il.Emit(OpCodes.Br_S, lblCopy);

        il.MarkLabel(lblNewRun);
        il.Emit(OpCodes.Ldloc, locItem); il.Emit(OpCodes.Ldfld, f.ItemTex); il.Emit(OpCodes.Stloc, locCurTex);
        EmitLoadEwpField(il, locItem, f.ItemEffect, fEwpEff); il.Emit(OpCodes.Stloc, locCurEff);
        EmitLoadEwpField(il, locItem, f.ItemEffect, fEwpPrms); il.Emit(OpCodes.Stloc, locCurParams);
        il.Emit(OpCodes.Ldarg_3); il.Emit(OpCodes.Ldloca, locRunCount); il.Emit(OpCodes.Ldloc, locVertIdx);
        il.Emit(OpCodes.Ldloc, locCurTex); il.Emit(OpCodes.Ldloc, locItem); il.Emit(OpCodes.Ldflda, f.ItemEffect);
        il.Emit(OpCodes.Call, mStartRun);

        il.MarkLabel(lblCopy);
        FieldInfo[] vertFields = { f.ItemTL, f.ItemTR, f.ItemBL, f.ItemBR };
        for (int v = 0; v < 4; v++)
        {
            il.Emit(OpCodes.Ldloc, locVerts); il.Emit(OpCodes.Ldloc, locVertIdx);
            if (v != 0) { il.Emit(OpCodes.Ldc_I4, v); il.Emit(OpCodes.Add); }
            il.Emit(OpCodes.Ldelema, typeof(VertexPositionColorTexture));
            il.Emit(OpCodes.Ldloc, locItem); il.Emit(OpCodes.Ldfld, vertFields[v]);
            il.Emit(OpCodes.Stobj, typeof(VertexPositionColorTexture));
        }

        il.Emit(OpCodes.Ldloc, locItem); il.Emit(OpCodes.Ldnull); il.Emit(OpCodes.Stfld, f.ItemTex);
        il.Emit(OpCodes.Ldloc, locItem); il.Emit(OpCodes.Ldflda, f.ItemEffect); il.Emit(OpCodes.Initobj, typeof(SpriteBatch.EffectWithParams));
        il.Emit(OpCodes.Ldloc, locVertIdx); il.Emit(OpCodes.Ldc_I4_4); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, locVertIdx);
        il.Emit(OpCodes.Ldloc, locI); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblCond);
        il.Emit(OpCodes.Ldloc, locI); il.Emit(OpCodes.Ldarg_2); il.Emit(OpCodes.Blt, lblBody);
        il.Emit(OpCodes.Ldloc, locRunCount); il.Emit(OpCodes.Ret);

        return (PackSpriteBatchChunkDelegate)dm.CreateDelegate(typeof(PackSpriteBatchChunkDelegate));
    }

    private static void InitCoalesceExtractHelper(in BatcherFields f)
    {
        Type vpRef = typeof(VertexPositionColorTexture).MakeByRefType();
        MethodInfo? mExtractItem = typeof(ClientSpriteBatcherOpt).GetMethod(
            nameof(ExtractCoalesceItem), AF, null,
            new[] { typeof(CoalesceExtractState).MakeByRefType(), typeof(int), vpRef, vpRef, vpRef, vpRef, typeof(Texture2D), typeof(SpriteBatch.EffectWithParams).MakeByRefType() },
            null);
        if (mExtractItem == null) { return; }

        batcherExtractCoalesceData = (ExtractCoalesceDataDelegate)EmitCoalesceExtractMethod(in f, mExtractItem, indexed: false).CreateDelegate(typeof(ExtractCoalesceDataDelegate));
        batcherExtractCoalesceDataIndexed = (ExtractCoalesceDataIndexedDelegate)EmitCoalesceExtractMethod(in f, mExtractItem, indexed: true).CreateDelegate(typeof(ExtractCoalesceDataIndexedDelegate));
    }

    private static DynamicMethod EmitCoalesceExtractMethod(in BatcherFields f, MethodInfo mExtractItem, bool indexed)
    {
        Type[] paramTypes = indexed
            ? new[] { typeof(object), typeof(int), typeof(int[]), typeof(CoalesceExtractState).MakeByRefType() }
            : new[] { typeof(object), typeof(int), typeof(CoalesceExtractState).MakeByRefType() };
        var dm = new DynamicMethod(
            indexed ? "BaroTurbo_ExtractCoalesceDataIndexed" : "BaroTurbo_ExtractCoalesceData",
            typeof(bool), paramTypes, typeof(ClientSpriteBatcherOpt), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locItems = il.DeclareLocal(f.List.FieldType);
        LocalBuilder locItem = il.DeclareLocal(f.BatchItemType);
        LocalBuilder locI = il.DeclareLocal(typeof(int));
        Label lblCond = il.DefineLabel(), lblBody = il.DefineLabel(), lblFail = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Castclass, f.BatcherType);
        il.Emit(OpCodes.Ldfld, f.List); il.Emit(OpCodes.Stloc, locItems);
        il.Emit(OpCodes.Br, lblCond);

        il.MarkLabel(lblBody);
        il.Emit(OpCodes.Ldloc, locItems);
        if (indexed)
        {
            il.Emit(OpCodes.Ldarg_2); il.Emit(OpCodes.Ldloc, locI); il.Emit(OpCodes.Ldelem_I4);
        }
        else
        {
            il.Emit(OpCodes.Ldloc, locI);
        }
        il.Emit(OpCodes.Ldelem_Ref); il.Emit(OpCodes.Stloc, locItem);

        il.Emit(indexed ? OpCodes.Ldarg_3 : OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, locI);
        EmitLoadBatchItemVertices(il, in f, locItem);
        il.Emit(OpCodes.Ldloc, locItem); il.Emit(OpCodes.Ldfld, f.ItemTex);
        il.Emit(OpCodes.Ldloc, locItem); il.Emit(OpCodes.Ldflda, f.ItemEffect);
        il.Emit(OpCodes.Call, mExtractItem);
        il.Emit(OpCodes.Brfalse, lblFail);

        il.Emit(OpCodes.Ldloc, locI); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblCond);
        il.Emit(OpCodes.Ldloc, locI); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Blt, lblBody);
        il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Ret);

        il.MarkLabel(lblFail);
        il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ret);
        return dm;
    }

    private static void InitEffectPassHelpers()
    {
        try
        {
            FieldInfo? fVs = typeof(EffectPass).GetField("_vertexShader", AF);
            if (fVs == null || fVs.FieldType.IsValueType) { return; }

            var dm = new DynamicMethod("BaroTurbo_EffectPassHasVs", typeof(bool), new[] { typeof(EffectPass) }, typeof(EffectPass), skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fVs);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Cgt_Un);
            il.Emit(OpCodes.Ret);
            effectPassHasVertexShader = (Func<EffectPass, bool>)dm.CreateDelegate(typeof(Func<EffectPass, bool>));
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientSpriteBatcherOpt effect pass bind failed: {ex.Message}");
        }
    }
}
#endif
