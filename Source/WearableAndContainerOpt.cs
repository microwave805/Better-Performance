using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class WearableAndContainerOpt : ITurboModule
{
    private const float AutoInjectInterval = 1.0f;

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int CompListVersion(List<ItemComponent> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isActive")]
    private static extern ref bool CompIsActiveField(ItemComponent ic);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "statusEffectLists")]
    private static extern ref Dictionary<ActionType, List<StatusEffect>>? CompStatusEffectLists(ItemComponent ic);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hasSoundsOfType")]
    private static extern ref bool[] CompHasSoundsOfType(ItemComponent ic);
#endif

    private sealed class WearableMeta
    {
        public int CompListVersion = int.MinValue;
        public Holdable? FirstHoldable;
        public ItemComponent[] OnWearingSEComps = Array.Empty<ItemComponent>();
        public bool ReqChecked;
        public bool HasContainedRequiredItems;
        public bool SpritesChecked;
        public bool HasAnySpriteConditionals;
    }

    private sealed class ItemWearableContainerMeta : ItemOwned
    {
        public int CompListVersion = int.MinValue;
        public Wearable? FirstWearable;

        public Wearable? CachedWearableOwner;
        public WearableMeta? PrimaryWearableMeta;

        public ItemContainer? CachedContainerOwner;
        public int ContainedVerSnapshot = int.MinValue;
        public bool NeedsLivePosition;
        public bool SubHullSynced;
        public Submarine? LastPropagatedSub;
        public Hull? LastPropagatedHull;

        public int ActiveContainedVerSnapshot = int.MinValue;
        public bool HasNonWearingActiveEffects;

        public ItemWearableContainerMeta(Item ownerItem) : base(ownerItem)
        {
        }
    }

    private static AccessTools.FieldRef<Pickable, Character?>? pickablePickerRef;
    private static AccessTools.FieldRef<Wearable, bool>? wearableHadRequiredItemsRef;
    private static AccessTools.FieldRef<Wearable, WearableSprite[]>? wearableSpritesRef;
    private static AccessTools.FieldRef<WearableSprite, bool>? wearableSpriteIsActiveRef;
    private static Func<WearableSprite, IReadOnlyList<PropertyConditional>?>? getIsActiveConditionals;
    private static AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]>? inventorySlotsRef;
    private static AccessTools.FieldRef<Inventory.ItemSlot, List<Item>>? itemSlotItemsRef;

    private static AccessTools.FieldRef<ItemContainer, Vector2>? prevRefreshPosRef;
    private static AccessTools.FieldRef<ItemContainer, float>? prevRefreshRotRef;
    private static AccessTools.FieldRef<ItemContainer, float>? prevTotalCondValRef;
    private static AccessTools.FieldRef<ItemContainer, float>? prevTotalCondPctRef;
    private static AccessTools.FieldRef<ItemContainer, int>? prevTotalItemsRef;
    private static AccessTools.FieldRef<ItemContainer, string>? totalCondValStrRef;
    private static AccessTools.FieldRef<ItemContainer, string>? totalCondPctStrRef;
    private static AccessTools.FieldRef<ItemContainer, string>? totalItemsStrRef;
    private static AccessTools.FieldRef<ItemContainer, bool>? subContainersAutoInjectRef;
    private static AccessTools.FieldRef<ItemContainer, float>? autoInjectCooldownRef;

    private static Action<ItemContainer>? trySpawnAlwaysContained;
    private static Func<ItemContainer, int>? getActiveContainedCount;
    private static Func<ItemContainer, int>? getActiveContainedVersion;
    private static Func<ItemContainer, bool>? scanHasNonWearingActiveEffects;
    private static Func<ItemContainer, int>? getContainedItemsCount;
    private static Func<ItemContainer, int>? getContainedItemsVersion;
    private static Action<ItemContainer, Item, ItemWearableContainerMeta>? refreshContainedItemsMeta;
    private static Action<ItemContainer, Item, Wearable?, float>? processActiveContainedItems;
    private static Func<ItemContainer, int, bool>? isSlotAutoInject;
    private static Type? geneticMaterialType;
    private static readonly ItemIdTable<ItemWearableContainerMeta> itemMetaTable = new();
    private static Dictionary<Wearable, WearableMeta>? extraWearableMeta;
    private static bool wearableDirectReady;
    private static bool containerDirectReady;
#if CLIENT
    private static MethodInfo? trackedIcPlaySound;
    private static bool canGuardPlaySound;
#endif

    private static bool patched;
    private static int patchedCount;

    internal static long WearableUpdates;
    internal static long SkippedWearableTransforms;
    internal static long WearableSpriteUpdates;
    internal static long ContainerUpdates;
    internal static long SleepingContainersSkipped;
    internal static long EmptyContainerPosSkips;
    internal static long HiddenCharContainerPosSkips;
    internal static long UnwornActiveContainerSkips;
#if CLIENT
    internal static long SkippedWearablePlaySounds;
#endif

    public string Name => "WearableAndContainerOpt";
    public int PatchedCount => patchedCount;

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;
        wearableDirectReady = false;
        containerDirectReady = false;
        itemMetaTable.Init();
        extraWearableMeta = new Dictionary<Wearable, WearableMeta>();
#if CLIENT
        trackedIcPlaySound = AccessTools.Method(typeof(ItemComponent), nameof(ItemComponent.PlaySound), new[] { typeof(ActionType), typeof(Character) });
        canGuardPlaySound = false;
#endif

        try
        {
            inventorySlotsRef = AccessTools.FieldRefAccess<Inventory, Inventory.ItemSlot[]>("slots");
            itemSlotItemsRef = AccessTools.FieldRefAccess<Inventory.ItemSlot, List<Item>>("items");
            wearableSpriteIsActiveRef = AccessTools.FieldRefAccess<WearableSprite, bool>("<IsActive>k__BackingField");
            getIsActiveConditionals = BuildGetIsActiveConditionals();

            MethodInfo? mWsUpdateIsActive = AccessTools.Method(typeof(WearableSprite), nameof(WearableSprite.UpdateIsActive), Type.EmptyTypes);
            if (mWsUpdateIsActive != null && wearableSpriteIsActiveRef != null && getIsActiveConditionals != null)
            {
                harmony.Patch(
                    mWsUpdateIsActive,
                    prefix: new HarmonyMethod(typeof(WearableAndContainerOpt), nameof(Pre_WearableSprite_UpdateIsActive)) { priority = Priority.Last });
                count++;
            }

            pickablePickerRef = AccessTools.FieldRefAccess<Pickable, Character?>("picker");
            wearableHadRequiredItemsRef = AccessTools.FieldRefAccess<Wearable, bool>("hadRequiredItems");
            wearableSpritesRef = AccessTools.FieldRefAccess<Wearable, WearableSprite[]>("wearableSprites");

            MethodInfo? mWearableUpdate = AccessTools.Method(typeof(Wearable), nameof(Wearable.Update), new[] { typeof(float), typeof(Camera) });
            if (mWearableUpdate != null &&
                pickablePickerRef != null &&
                wearableHadRequiredItemsRef != null &&
                wearableSpritesRef != null &&
                wearableSpriteIsActiveRef != null &&
                getIsActiveConditionals != null &&
                inventorySlotsRef != null &&
                itemSlotItemsRef != null)
            {
                wearableDirectReady = true;
                harmony.Patch(
                    mWearableUpdate,
                    prefix: new HarmonyMethod(typeof(WearableAndContainerOpt), nameof(Pre_Wearable_Update)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"WearableAndContainerOpt (Wearable) bind failed: {ex.Message}");
        }

        try
        {
            prevRefreshPosRef = AccessTools.FieldRefAccess<ItemContainer, Vector2>("prevContainedItemRefreshPosition");
            prevRefreshRotRef = AccessTools.FieldRefAccess<ItemContainer, float>("prevContainedItemRefreshRotation");

            FieldInfo? containedItemsField = AccessTools.Field(typeof(ItemContainer), "containedItems");
            if (containedItemsField != null)
            {
                getContainedItemsCount = BuildGetListCount(containedItemsField, "BaroTurbo_GetContainedItemsCount");
                getContainedItemsVersion = BuildGetListVersion(containedItemsField, "BaroTurbo_GetContainedItemsVersion");
                refreshContainedItemsMeta = BuildRefreshContainedItemsMeta(containedItemsField);
            }

            MethodInfo? mSetPosIfNeeded = AccessTools.Method(typeof(ItemContainer), "SetContainedItemPositionsIfNeeded", Type.EmptyTypes);
            if (mSetPosIfNeeded != null && prevRefreshPosRef != null && prevRefreshRotRef != null)
            {
                harmony.Patch(
                    mSetPosIfNeeded,
                    prefix: new HarmonyMethod(typeof(WearableAndContainerOpt), nameof(Pre_SetContainedItemPositionsIfNeeded)) { priority = Priority.Last });
                count++;
            }

            prevTotalCondValRef = AccessTools.FieldRefAccess<ItemContainer, float>("prevTotalConditionValue");
            prevTotalCondPctRef = AccessTools.FieldRefAccess<ItemContainer, float>("prevTotalConditionPercentage");
            prevTotalItemsRef = AccessTools.FieldRefAccess<ItemContainer, int>("prevTotalItems");
            totalCondValStrRef = AccessTools.FieldRefAccess<ItemContainer, string>("totalConditionValueString");
            totalCondPctStrRef = AccessTools.FieldRefAccess<ItemContainer, string>("totalConditionPercentageString");
            totalItemsStrRef = AccessTools.FieldRefAccess<ItemContainer, string>("totalItemsString");
            subContainersAutoInjectRef = AccessTools.FieldRefAccess<ItemContainer, bool>("subContainersCanAutoInject");
            autoInjectCooldownRef = AccessTools.FieldRefAccess<ItemContainer, float>("autoInjectCooldown");

            MethodInfo? mTrySpawn = AccessTools.Method(typeof(ItemContainer), "TrySpawnAlwaysContainedItems", Type.EmptyTypes);
            if (mTrySpawn != null)
            {
                trySpawnAlwaysContained = (Action<ItemContainer>)Delegate.CreateDelegate(typeof(Action<ItemContainer>), mTrySpawn);
            }

            FieldInfo? activeContainedField = AccessTools.Field(typeof(ItemContainer), "activeContainedItems");
            FieldInfo? targetsField = AccessTools.Field(typeof(ItemContainer), "targets");
            FieldInfo? slotRestrictionsField = AccessTools.Field(typeof(ItemContainer), "slotRestrictions");

            if (activeContainedField != null && targetsField != null)
            {
                getActiveContainedCount = BuildGetListCount(activeContainedField, "BaroTurbo_GetActiveContainedCount");
                getActiveContainedVersion = BuildGetListVersion(activeContainedField, "BaroTurbo_GetActiveContainedVersion");
                scanHasNonWearingActiveEffects = BuildScanHasNonWearingActiveEffects(activeContainedField);
                processActiveContainedItems = BuildProcessActiveContainedItems(activeContainedField, targetsField);
            }
            if (slotRestrictionsField != null)
            {
                isSlotAutoInject = BuildIsSlotAutoInject(slotRestrictionsField);
            }
            geneticMaterialType = AccessTools.TypeByName("Barotrauma.Items.Components.GeneticMaterial");

            MethodInfo? mContainerUpdate = AccessTools.Method(typeof(ItemContainer), nameof(ItemContainer.Update), new[] { typeof(float), typeof(Camera) });
            if (mContainerUpdate != null &&
                inventorySlotsRef != null &&
                itemSlotItemsRef != null &&
                prevRefreshPosRef != null &&
                prevRefreshRotRef != null &&
                prevTotalCondValRef != null &&
                prevTotalCondPctRef != null &&
                prevTotalItemsRef != null &&
                totalCondValStrRef != null &&
                totalCondPctStrRef != null &&
                totalItemsStrRef != null &&
                subContainersAutoInjectRef != null &&
                autoInjectCooldownRef != null &&
                trySpawnAlwaysContained != null &&
                getActiveContainedCount != null &&
                processActiveContainedItems != null &&
                isSlotAutoInject != null)
            {
                containerDirectReady = true;
                harmony.Patch(
                    mContainerUpdate,
                    prefix: new HarmonyMethod(typeof(WearableAndContainerOpt), nameof(Pre_ItemContainer_Update)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"WearableAndContainerOpt (ItemContainer) bind failed: {ex.Message}");
        }

        patchedCount = count;
        patched = count > 0;
        RefreshPlaySoundGate();
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        wearableDirectReady = false;
        containerDirectReady = false;

        pickablePickerRef = null;
        wearableHadRequiredItemsRef = null;
        wearableSpritesRef = null;
        wearableSpriteIsActiveRef = null;
        getIsActiveConditionals = null;
        inventorySlotsRef = null;
        itemSlotItemsRef = null;

        prevRefreshPosRef = null;
        prevRefreshRotRef = null;
        prevTotalCondValRef = null;
        prevTotalCondPctRef = null;
        prevTotalItemsRef = null;
        totalCondValStrRef = null;
        totalCondPctStrRef = null;
        totalItemsStrRef = null;
        subContainersAutoInjectRef = null;
        autoInjectCooldownRef = null;

        trySpawnAlwaysContained = null;
        getActiveContainedCount = null;
        getActiveContainedVersion = null;
        scanHasNonWearingActiveEffects = null;
        getContainedItemsCount = null;
        getContainedItemsVersion = null;
        refreshContainedItemsMeta = null;
        processActiveContainedItems = null;
        isSlotAutoInject = null;
        geneticMaterialType = null;
        itemMetaTable.Reset();
        extraWearableMeta?.Clear();
        extraWearableMeta = null;
#if CLIENT
        trackedIcPlaySound = null;
        canGuardPlaySound = false;
#endif
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref WearableUpdates, 0);
        Interlocked.Exchange(ref SkippedWearableTransforms, 0);
        Interlocked.Exchange(ref WearableSpriteUpdates, 0);
        Interlocked.Exchange(ref ContainerUpdates, 0);
        Interlocked.Exchange(ref SleepingContainersSkipped, 0);
        Interlocked.Exchange(ref EmptyContainerPosSkips, 0);
        Interlocked.Exchange(ref HiddenCharContainerPosSkips, 0);
        Interlocked.Exchange(ref UnwornActiveContainerSkips, 0);
#if CLIENT
        Interlocked.Exchange(ref SkippedWearablePlaySounds, 0);
#endif
    }

    public void OnRoundBoundary()
    {
        itemMetaTable.Clear();
        extraWearableMeta?.Clear();
        if (patched) { RefreshPlaySoundGate(); }
    }

    public string GetSummary() =>
#if CLIENT
        $"wearableUpd={WearableUpdates:N0}, skipTransform={SkippedWearableTransforms:N0}, skipWearSnd={SkippedWearablePlaySounds:N0}, spriteAct={WearableSpriteUpdates:N0}, containerUpd={ContainerUpdates:N0}, sleepSkip={SleepingContainersSkipped:N0}, emptyPosSkip={EmptyContainerPosSkips:N0}, hidCharPosSkip={HiddenCharContainerPosSkips:N0}, unwornActSkip={UnwornActiveContainerSkips:N0}";
#else
        $"wearableUpd={WearableUpdates:N0}, skipTransform={SkippedWearableTransforms:N0}, spriteAct={WearableSpriteUpdates:N0}, containerUpd={ContainerUpdates:N0}, sleepSkip={SleepingContainersSkipped:N0}, emptyPosSkip={EmptyContainerPosSkips:N0}, hidCharPosSkip={HiddenCharContainerPosSkips:N0}, unwornActSkip={UnwornActiveContainerSkips:N0}";
#endif

    private static void RefreshPlaySoundGate()
    {
#if CLIENT
        canGuardPlaySound = PatchSafety.HasOnlyKnownPatches(
            trackedIcPlaySound,
            PatchAllow.LuaCs | PatchAllow.SoundproofWalls);
#endif
    }

    private static Func<WearableSprite, IReadOnlyList<PropertyConditional>?>? BuildGetIsActiveConditionals()
    {
        MethodInfo? getter = AccessTools.PropertyGetter(typeof(WearableSprite), nameof(WearableSprite.IsActiveConditionals));
        if (getter == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_GetIsActiveConditionals",
            typeof(IReadOnlyList<PropertyConditional>),
            new[] { typeof(WearableSprite) },
            typeof(WearableSprite),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, getter);
        il.Emit(OpCodes.Ret);
        return (Func<WearableSprite, IReadOnlyList<PropertyConditional>?>)dm.CreateDelegate(
            typeof(Func<WearableSprite, IReadOnlyList<PropertyConditional>?>));
    }

    private static Func<ItemContainer, int>? BuildGetListCount(FieldInfo listField, string dmName)
    {
        if (listField.FieldType.IsValueType) { return null; }
        MethodInfo? listGetCount = AccessTools.PropertyGetter(listField.FieldType, "Count");
        if (listGetCount == null || listGetCount.ReturnType != typeof(int)) { return null; }

        var dm = new DynamicMethod(
            dmName,
            typeof(int),
            new[] { typeof(ItemContainer) },
            typeof(ItemContainer),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, listField);
        il.Emit(OpCodes.Callvirt, listGetCount);
        il.Emit(OpCodes.Ret);
        return (Func<ItemContainer, int>)dm.CreateDelegate(typeof(Func<ItemContainer, int>));
    }

    private static Func<ItemContainer, int>? BuildGetListVersion(FieldInfo listField, string dmName)
    {
        if (listField.FieldType.IsValueType) { return null; }
        FieldInfo? verField = AccessTools.Field(listField.FieldType, "_version");
        if (verField == null || verField.FieldType != typeof(int)) { return null; }

        var dm = new DynamicMethod(
            dmName,
            typeof(int),
            new[] { typeof(ItemContainer) },
            typeof(ItemContainer),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, listField);
        il.Emit(OpCodes.Ldfld, verField);
        il.Emit(OpCodes.Ret);
        return (Func<ItemContainer, int>)dm.CreateDelegate(typeof(Func<ItemContainer, int>));
    }

    private static Func<ItemContainer, bool>? BuildScanHasNonWearingActiveEffects(FieldInfo activeContainedField)
    {
        Type listType = activeContainedField.FieldType;
        if (listType.IsValueType || !listType.IsGenericType || listType.GetGenericTypeDefinition() != typeof(List<>))
        {
            return null;
        }
        Type aciType = listType.GetGenericArguments()[0];
        if (!aciType.IsValueType) { return null; }

        MethodInfo? listGetCount = AccessTools.PropertyGetter(listType, "Count");
        MethodInfo? listGetItem = AccessTools.Method(listType, "get_Item", new[] { typeof(int) });
        MethodInfo? aciGetStatusEffect = AccessTools.PropertyGetter(aciType, "StatusEffect");
        MethodInfo? seGetType = AccessTools.PropertyGetter(typeof(StatusEffect), nameof(StatusEffect.Type));
        if (listGetCount == null || listGetItem == null || aciGetStatusEffect == null || seGetType == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_ScanHasNonWearingActiveEffects",
            typeof(bool),
            new[] { typeof(ItemContainer) },
            typeof(ItemContainer),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locList = il.DeclareLocal(listType);
        LocalBuilder locCount = il.DeclareLocal(typeof(int));
        LocalBuilder locIdx = il.DeclareLocal(typeof(int));
        LocalBuilder locAci = il.DeclareLocal(aciType);
        LocalBuilder locSe = il.DeclareLocal(typeof(StatusEffect));
        LocalBuilder locType = il.DeclareLocal(typeof(ActionType));

        Label lblLoopBody = il.DefineLabel();
        Label lblLoopCheck = il.DefineLabel();
        Label lblNext = il.DefineLabel();
        Label lblTrue = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, activeContainedField);
        il.Emit(OpCodes.Stloc, locList);

        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Callvirt, listGetCount);
        il.Emit(OpCodes.Stloc, locCount);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br_S, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Callvirt, listGetItem);
        il.Emit(OpCodes.Stloc, locAci);

        il.Emit(OpCodes.Ldloca, locAci);
        il.Emit(OpCodes.Call, aciGetStatusEffect);
        il.Emit(OpCodes.Stloc, locSe);

        il.Emit(OpCodes.Ldloc, locSe);
        il.Emit(OpCodes.Brfalse_S, lblNext);

        il.Emit(OpCodes.Ldloc, locSe);
        il.Emit(OpCodes.Callvirt, seGetType);
        il.Emit(OpCodes.Stloc, locType);

        il.Emit(OpCodes.Ldloc, locType);
        il.Emit(OpCodes.Ldc_I4, (int)ActionType.OnActive);
        il.Emit(OpCodes.Beq_S, lblTrue);

        il.Emit(OpCodes.Ldloc, locType);
        il.Emit(OpCodes.Ldc_I4, (int)ActionType.OnContaining);
        il.Emit(OpCodes.Beq_S, lblTrue);

        il.MarkLabel(lblNext);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Blt_S, lblLoopBody);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblTrue);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        return (Func<ItemContainer, bool>)dm.CreateDelegate(typeof(Func<ItemContainer, bool>));
    }

    internal static void InspectContainedItemBridge(Item? contained, Item parentItem, ref bool needsLivePosition, ref bool subHullSynced)
    {
        if (contained == null) { return; }
        if (!ReferenceEquals(contained.Submarine, parentItem.Submarine) ||
            !ReferenceEquals(contained.CurrentHull, parentItem.CurrentHull) ||
            (contained.body != null && !ReferenceEquals(contained.body.Submarine, parentItem.Submarine)))
        {
            subHullSynced = false;
        }
        if (needsLivePosition) { return; }
        if (contained.AiTarget != null)
        {
            needsLivePosition = true;
            return;
        }
        List<ItemComponent> comps = contained.Components;
        int cCount = comps.Count;
        for (int i = 0; i < cCount; i++)
        {
            ItemComponent ic = comps[i];
            if (ic is LightComponent or ItemContainer or WifiComponent ||
                ic.HasAnyStatusEffects
#if CLIENT
                || ic.HasSounds
#endif
                )
            {
                needsLivePosition = true;
                return;
            }
        }
    }

    private static void StoreContainedMetaBridge(Item parentItem, ItemWearableContainerMeta meta, bool needsLivePosition, bool subHullSynced)
    {
        meta.NeedsLivePosition = needsLivePosition;
        meta.SubHullSynced = subHullSynced;
        if (subHullSynced)
        {
            meta.LastPropagatedSub = parentItem.Submarine;
            meta.LastPropagatedHull = parentItem.CurrentHull;
        }
        else
        {
            meta.LastPropagatedSub = null;
            meta.LastPropagatedHull = null;
        }
    }

    private static Action<ItemContainer, Item, ItemWearableContainerMeta>? BuildRefreshContainedItemsMeta(FieldInfo containedItemsField)
    {
        Type listType = containedItemsField.FieldType;
        if (listType.IsValueType || !listType.IsGenericType || listType.GetGenericTypeDefinition() != typeof(List<>))
        {
            return null;
        }
        Type ciType = listType.GetGenericArguments()[0];
        if (!ciType.IsValueType) { return null; }

        MethodInfo? listGetCount = AccessTools.PropertyGetter(listType, "Count");
        MethodInfo? listGetItem = AccessTools.Method(listType, "get_Item", new[] { typeof(int) });
        MethodInfo? ciGetItem = AccessTools.PropertyGetter(ciType, "Item");
        MethodInfo? inspectBridge = AccessTools.Method(
            typeof(WearableAndContainerOpt),
            nameof(InspectContainedItemBridge),
            new[] { typeof(Item), typeof(Item), typeof(bool).MakeByRefType(), typeof(bool).MakeByRefType() });
        MethodInfo? storeBridge = AccessTools.Method(
            typeof(WearableAndContainerOpt),
            nameof(StoreContainedMetaBridge),
            new[] { typeof(Item), typeof(ItemWearableContainerMeta), typeof(bool), typeof(bool) });

        if (listGetCount == null || listGetItem == null || ciGetItem == null ||
            inspectBridge == null || storeBridge == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_RefreshContainedItemsMeta",
            typeof(void),
            new[] { typeof(ItemContainer), typeof(Item), typeof(ItemWearableContainerMeta) },
            typeof(ItemContainer),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locList = il.DeclareLocal(listType);
        LocalBuilder locCount = il.DeclareLocal(typeof(int));
        LocalBuilder locIdx = il.DeclareLocal(typeof(int));
        LocalBuilder locCi = il.DeclareLocal(ciType);
        LocalBuilder locHasLights = il.DeclareLocal(typeof(bool));
        LocalBuilder locSynced = il.DeclareLocal(typeof(bool));

        Label lblLoopBody = il.DefineLabel();
        Label lblLoopCheck = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, containedItemsField);
        il.Emit(OpCodes.Stloc, locList);

        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Callvirt, listGetCount);
        il.Emit(OpCodes.Stloc, locCount);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locHasLights);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locSynced);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br_S, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Callvirt, listGetItem);
        il.Emit(OpCodes.Stloc, locCi);

        il.Emit(OpCodes.Ldloca, locCi);
        il.Emit(OpCodes.Call, ciGetItem);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloca, locHasLights);
        il.Emit(OpCodes.Ldloca, locSynced);
        il.Emit(OpCodes.Call, inspectBridge);

        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Blt_S, lblLoopBody);

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, locHasLights);
        il.Emit(OpCodes.Ldloc, locSynced);
        il.Emit(OpCodes.Call, storeBridge);
        il.Emit(OpCodes.Ret);

        return (Action<ItemContainer, Item, ItemWearableContainerMeta>)dm.CreateDelegate(
            typeof(Action<ItemContainer, Item, ItemWearableContainerMeta>));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PreCheckActiveContainedItem(
        Item item,
        Wearable? wearable,
        Item? contained,
        StatusEffect? effect,
        bool excludeBroken,
        bool excludeFullCondition,
        out ActionType effectType,
        out bool serverOnlyChecked)
    {
        effectType = default;
        serverOnlyChecked = false;
        if (effect == null || effect.Disabled) { return false; }
        ActionType t = effect.Type;
        if (t != ActionType.OnContaining && t != ActionType.OnActive)
        {
            if (t != ActionType.OnWearing || wearable == null || !CompIsActiveField(wearable))
            {
                return false;
            }
        }
        if (excludeBroken && (contained == null || contained.Condition <= 0.0f)) { return false; }
        if (excludeFullCondition && (contained == null || contained.IsFullCondition)) { return false; }
#if CLIENT
        if (effect.GetType() == typeof(StatusEffect))
        {
            if (StatusEffectAndConditionalOpt.ShouldSkipServerOnlyOnClient(effect, item))
            {
                StatusEffectAndConditionalOpt.ServerOnlyClientSkips++;
                return false;
            }
            serverOnlyChecked = true;
        }
#endif
        effectType = t;
        return true;
    }

    private static Action<ItemContainer, Item, Wearable?, float>? BuildProcessActiveContainedItems(
        FieldInfo activeContainedField,
        FieldInfo targetsField)
    {
        Type listType = activeContainedField.FieldType;
        if (listType.IsValueType || !listType.IsGenericType || listType.GetGenericTypeDefinition() != typeof(List<>))
        {
            return null;
        }
        if (targetsField.FieldType != typeof(List<ISerializableEntity>))
        {
            return null;
        }
        Type aciType = listType.GetGenericArguments()[0];
        if (!aciType.IsValueType)
        {
            return null;
        }
        MethodInfo? listGetCount = AccessTools.PropertyGetter(listType, "Count");
        MethodInfo? listGetItem = AccessTools.Method(listType, "get_Item", new[] { typeof(int) });
        MethodInfo? aciGetItem = AccessTools.PropertyGetter(aciType, "Item");
        MethodInfo? aciGetStatusEffect = AccessTools.PropertyGetter(aciType, "StatusEffect");
        MethodInfo? aciGetExcludeBroken = AccessTools.PropertyGetter(aciType, "ExcludeBroken");
        MethodInfo? aciGetExcludeFullCond = AccessTools.PropertyGetter(aciType, "ExcludeFullCondition");
        MethodInfo? preCheckMethod = AccessTools.Method(
            typeof(WearableAndContainerOpt),
            nameof(PreCheckActiveContainedItem),
            new[]
            {
                typeof(Item),
                typeof(Wearable),
                typeof(Item),
                typeof(StatusEffect),
                typeof(bool),
                typeof(bool),
                typeof(ActionType).MakeByRefType(),
                typeof(bool).MakeByRefType()
            });
        MethodInfo? shouldApplyEffects = AccessTools.Method(typeof(ItemContainer), "ShouldApplyEffects", new[] { aciType });
        MethodInfo? trySkipInterval = AccessTools.Method(
            typeof(StatusEffectAndConditionalOpt),
            nameof(StatusEffectAndConditionalOpt.TrySkipWaitingInterval),
            new[] { typeof(StatusEffect), typeof(Entity), typeof(float) });
        MethodInfo? seApplyDirect = AccessTools.Method(
            typeof(StatusEffectAndConditionalOpt),
            nameof(StatusEffectAndConditionalOpt.ApplyTargetsDirect),
            new[] { typeof(StatusEffect), typeof(ActionType), typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?), typeof(bool), typeof(bool) });

        if (listGetCount == null || listGetItem == null ||
            aciGetItem == null || aciGetStatusEffect == null ||
            aciGetExcludeBroken == null || aciGetExcludeFullCond == null ||
            preCheckMethod == null || shouldApplyEffects == null ||
            trySkipInterval == null || seApplyDirect == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_ProcessActiveContainedItems",
            typeof(void),
            new[] { typeof(ItemContainer), typeof(Item), typeof(Wearable), typeof(float) },
            typeof(ItemContainer),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locList = il.DeclareLocal(listType);
        LocalBuilder locIndex = il.DeclareLocal(typeof(int));
        LocalBuilder locAci = il.DeclareLocal(aciType);
        LocalBuilder locEffect = il.DeclareLocal(typeof(StatusEffect));
        LocalBuilder locType = il.DeclareLocal(typeof(ActionType));
        LocalBuilder locServerOnlyChecked = il.DeclareLocal(typeof(bool));
        LocalBuilder locTargets = il.DeclareLocal(targetsField.FieldType);
        LocalBuilder locNullPos = il.DeclareLocal(typeof(Vector2?));

        Label lblLoopBody = il.DefineLabel();
        Label lblLoopCheck = il.DefineLabel();
        Label lblNext = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, activeContainedField);
        il.Emit(OpCodes.Stloc, locList);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, targetsField);
        il.Emit(OpCodes.Stloc, locTargets);

        il.Emit(OpCodes.Ldloca, locNullPos);
        il.Emit(OpCodes.Initobj, typeof(Vector2?));

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIndex);
        il.Emit(OpCodes.Br, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Ldloc, locIndex);
        il.Emit(OpCodes.Callvirt, listGetItem);
        il.Emit(OpCodes.Stloc, locAci);

        il.Emit(OpCodes.Ldloca, locAci);
        il.Emit(OpCodes.Call, aciGetStatusEffect);
        il.Emit(OpCodes.Stloc, locEffect);

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloca, locAci);
        il.Emit(OpCodes.Call, aciGetItem);
        il.Emit(OpCodes.Ldloc, locEffect);
        il.Emit(OpCodes.Ldloca, locAci);
        il.Emit(OpCodes.Call, aciGetExcludeBroken);
        il.Emit(OpCodes.Ldloca, locAci);
        il.Emit(OpCodes.Call, aciGetExcludeFullCond);
        il.Emit(OpCodes.Ldloca, locType);
        il.Emit(OpCodes.Ldloca, locServerOnlyChecked);
        il.Emit(OpCodes.Call, preCheckMethod);
        il.Emit(OpCodes.Brfalse, lblNext);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, locAci);
        il.Emit(OpCodes.Call, shouldApplyEffects);
        il.Emit(OpCodes.Brfalse, lblNext);

        il.Emit(OpCodes.Ldloc, locEffect);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Call, trySkipInterval);
        il.Emit(OpCodes.Brtrue, lblNext);

        il.Emit(OpCodes.Ldloc, locEffect);
        il.Emit(OpCodes.Ldloc, locType);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloc, locTargets);
        il.Emit(OpCodes.Ldloc, locNullPos);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, locServerOnlyChecked);
        il.Emit(OpCodes.Call, seApplyDirect);

        il.MarkLabel(lblNext);
        il.Emit(OpCodes.Ldloc, locIndex);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locIndex);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locIndex);
        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Callvirt, listGetCount);
        il.Emit(OpCodes.Blt, lblLoopBody);

        il.Emit(OpCodes.Ret);
        return (Action<ItemContainer, Item, Wearable?, float>)dm.CreateDelegate(
            typeof(Action<ItemContainer, Item, Wearable?, float>));
    }

    private static Func<ItemContainer, int, bool>? BuildIsSlotAutoInject(FieldInfo slotRestrictionsField)
    {
        Type immArrType = slotRestrictionsField.FieldType;
        Type slotRestType = immArrType.GetGenericArguments()[0];
        MethodInfo? immGetIsDefault = AccessTools.PropertyGetter(immArrType, "IsDefault");
        MethodInfo? immGetLength = AccessTools.PropertyGetter(immArrType, "Length");
        MethodInfo? immGetItem = AccessTools.Method(immArrType, "get_Item", new[] { typeof(int) });
        FieldInfo? autoInjectField = AccessTools.Field(slotRestType, "AutoInject");

        if (immGetIsDefault == null || immGetLength == null || immGetItem == null || autoInjectField == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_IsSlotAutoInject",
            typeof(bool),
            new[] { typeof(ItemContainer), typeof(int) },
            typeof(ItemContainer),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locArr = il.DeclareLocal(immArrType);
        Label lblFalse = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Blt, lblFalse);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, slotRestrictionsField);
        il.Emit(OpCodes.Stloc, locArr);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetIsDefault);
        il.Emit(OpCodes.Brtrue, lblFalse);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetLength);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ble, lblFalse);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, immGetItem);
        il.Emit(OpCodes.Ldfld, autoInjectField);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        return (Func<ItemContainer, int, bool>)dm.CreateDelegate(typeof(Func<ItemContainer, int, bool>));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateWearableSpriteIsActive(
        WearableSprite ws,
        AccessTools.FieldRef<WearableSprite, bool> isActiveRef,
        Func<WearableSprite, IReadOnlyList<PropertyConditional>?> getConds)
    {
        IReadOnlyList<PropertyConditional>? conds = getConds(ws);
        if (conds == null || conds.Count == 0)
        {
            if (!ws.IsActive)
            {
                isActiveRef(ws) = true;
            }
            return;
        }

        Item item = ws.WearableComponent.Item;
        int count = conds.Count;
        bool active = true;
        for (int j = 0; j < count; j++)
        {
            if (!item.ConditionalMatches(conds[j]))
            {
                active = false;
                break;
            }
        }
        if (ws.IsActive != active)
        {
            isActiveRef(ws) = active;
        }
    }

    private static bool Pre_WearableSprite_UpdateIsActive(WearableSprite __instance)
    {
        var isActiveRef = wearableSpriteIsActiveRef;
        var getConds = getIsActiveConditionals;
        if (isActiveRef == null || getConds == null) { return true; }

        WearableSpriteUpdates++;
        UpdateWearableSpriteIsActive(__instance, isActiveRef, getConds);
        return false;
    }

    private static bool CheckContainedZeroAlloc(
        RelatedItem ri,
        Item parentItem,
        AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]> getSlots,
        AccessTools.FieldRef<Inventory.ItemSlot, List<Item>> getSlotItems)
    {
        ItemInventory? ownInv = parentItem.OwnInventory;
        if (ownInv == null) { return false; }

        int targetSlot = ri.TargetSlot;
        bool requireOrMatchOnEmpty = ri.MatchOnEmpty || ri.RequireEmpty;

        if (targetSlot == -1 && requireOrMatchOnEmpty)
        {
            bool isEmpty = ownInv.IsEmpty();
            if (ri.RequireEmpty) { return isEmpty; }
            if (ri.MatchOnEmpty && isEmpty) { return true; }
        }

        List<ItemComponent> comps = parentItem.Components;
        int compCount = comps.Count;
        for (int c = 0; c < compCount; c++)
        {
            if (comps[c] is not ItemContainer container) { continue; }

            Inventory.ItemSlot[] slots = getSlots(container.Inventory);
            int slotLen = slots.Length;

            if (targetSlot > -1)
            {
                if (requireOrMatchOnEmpty)
                {
                    Item? itemInSlot = null;
                    if (targetSlot < slotLen)
                    {
                        List<Item> tItems = getSlotItems(slots[targetSlot]);
                        if (tItems.Count > 0) { itemInSlot = tItems[0]; }
                    }
                    if (ri.RequireEmpty) { return itemInSlot == null; }
                    if (ri.MatchOnEmpty && itemInSlot == null) { return true; }
                }

                if (targetSlot < slotLen)
                {
                    List<Item> slotItems = getSlotItems(slots[targetSlot]);
                    int itemCount = slotItems.Count;
                    for (int k = 0; k < itemCount; k++)
                    {
                        Item contained = slotItems[k];
                        if (contained == null) { continue; }
                        if ((!ri.ExcludeBroken || contained.Condition > 0.0f) &&
                            (!ri.ExcludeFullCondition || !contained.IsFullCondition) &&
                            ri.MatchesItem(contained))
                        {
                            return true;
                        }
                        if (CheckContainedZeroAlloc(ri, contained, getSlots, getSlotItems)) { return true; }
                    }
                }
                continue;
            }

            for (int s = 0; s < slotLen; s++)
            {
                List<Item> slotItems = getSlotItems(slots[s]);
                int itemCount = slotItems.Count;
                for (int k = 0; k < itemCount; k++)
                {
                    Item contained = slotItems[k];
                    if (contained == null) { continue; }
                    if ((!ri.ExcludeBroken || contained.Condition > 0.0f) &&
                        (!ri.ExcludeFullCondition || !contained.IsFullCondition) &&
                        ri.MatchesItem(contained))
                    {
                        return true;
                    }
                    if (CheckContainedZeroAlloc(ri, contained, getSlots, getSlotItems)) { return true; }
                }
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasRequiredContainedItemsFast(
        Wearable wearable,
        Item item,
        Character picker,
        AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]> getSlots,
        AccessTools.FieldRef<Inventory.ItemSlot, List<Item>> getSlotItems)
    {
        Dictionary<RelatedItem.RelationType, List<RelatedItem>>? reqs = wearable.RequiredItems;
        if (reqs == null || reqs.Count == 0 ||
            !reqs.TryGetValue(RelatedItem.RelationType.Contained, out List<RelatedItem>? containedReqs))
        {
            return true;
        }

        if (item.OwnInventory == null) { return false; }

        int count = containedReqs.Count;
        for (int i = 0; i < count; i++)
        {
            RelatedItem ri = containedReqs[i];
            if (ri.Type == RelatedItem.RelationType.Contained)
            {
                if (!CheckContainedZeroAlloc(ri, item, getSlots, getSlotItems)) { return false; }
            }
            else if (!ri.CheckRequirements(picker, item))
            {
                return false;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ItemWearableContainerMeta GetOrCreateItemMeta(Item item) =>
        itemMetaTable.TryGet(item, out ItemWearableContainerMeta? m) ? m : CreateAndStoreItemMeta(item);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ItemWearableContainerMeta CreateAndStoreItemMeta(Item item) =>
        itemMetaTable.Set(item, new ItemWearableContainerMeta(item));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static WearableMeta GetOrCreateWearableMeta(Wearable wearable, Item item)
    {
        ItemWearableContainerMeta itemMeta = GetOrCreateItemMeta(item);
        if (ReferenceEquals(itemMeta.CachedWearableOwner, wearable) && itemMeta.PrimaryWearableMeta != null)
        {
            return itemMeta.PrimaryWearableMeta;
        }
        if (itemMeta.CachedWearableOwner == null)
        {
            var created = new WearableMeta();
            itemMeta.CachedWearableOwner = wearable;
            itemMeta.PrimaryWearableMeta = created;
            return created;
        }
        var extra = extraWearableMeta!;
        if (extra.TryGetValue(wearable, out WearableMeta? existing))
        {
            return existing;
        }
        var added = new WearableMeta();
        extra[wearable] = added;
        return added;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Wearable? GetFirstWearableCached(Item item, ItemWearableContainerMeta itemMeta)
    {
        List<ItemComponent> comps = item.Components;
        int ver = CompListVersion(comps);
        if (itemMeta.CompListVersion != ver)
        {
            Wearable? first = null;
            int compCount = comps.Count;
            for (int i = 0; i < compCount; i++)
            {
                if (comps[i] is Wearable w)
                {
                    first = w;
                    break;
                }
            }
            itemMeta.FirstWearable = first;
            itemMeta.CompListVersion = ver;
        }
        return itemMeta.FirstWearable;
    }

    private static void RefreshWearableCompCache(Wearable wearable, Item item, WearableMeta meta, int compVer)
    {
        List<ItemComponent> comps = item.Components;
        int compCount = comps.Count;
        Holdable? holdable = null;
        int onWearingCount = 0;

        for (int i = 0; i < compCount; i++)
        {
            ItemComponent ic = comps[i];
            if (holdable == null && ic is Holdable h)
            {
                holdable = h;
            }
            if (ic is Wearable && !ReferenceEquals(ic, wearable)) { continue; }
            Dictionary<ActionType, List<StatusEffect>>? seDict = CompStatusEffectLists(ic);
            if (seDict != null && seDict.ContainsKey(ActionType.OnWearing))
            {
                onWearingCount++;
            }
        }

        meta.FirstHoldable = holdable;
        if (onWearingCount == 0)
        {
            meta.OnWearingSEComps = Array.Empty<ItemComponent>();
        }
        else
        {
            var arr = new ItemComponent[onWearingCount];
            int idx = 0;
            for (int i = 0; i < compCount; i++)
            {
                ItemComponent ic = comps[i];
                if (ic is Wearable && !ReferenceEquals(ic, wearable)) { continue; }
                Dictionary<ActionType, List<StatusEffect>>? seDict = CompStatusEffectLists(ic);
                if (seDict != null && seDict.ContainsKey(ActionType.OnWearing))
                {
                    arr[idx++] = ic;
                }
            }
            meta.OnWearingSEComps = arr;
        }
        meta.CompListVersion = compVer;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool UpdateWearableDirect(Wearable wearable, Item item, float deltaTime)
    {
        if (!wearableDirectReady || !itemMetaTable.IsInitialized) { return false; }
        UpdateWearableCore(wearable, item, deltaTime);
        return true;
    }

    private static bool Pre_Wearable_Update(Wearable __instance, float deltaTime, Camera cam)
    {
        if (!wearableDirectReady || !itemMetaTable.IsInitialized)
        {
            return true;
        }
        UpdateWearableCore(__instance, __instance.Item, deltaTime);
        return false;
    }

    private static void UpdateWearableCore(Wearable wearable, Item item, float deltaTime)
    {
        WearableUpdates++;

        Character? picker = pickablePickerRef!(wearable);
        if (picker == null || picker.Removed)
        {
            wearable.IsActive = false;
            return;
        }

        WearableMeta meta = GetOrCreateWearableMeta(wearable, item);

        bool hasRequiredItems;
        if (!meta.ReqChecked)
        {
            Dictionary<RelatedItem.RelationType, List<RelatedItem>>? reqs = wearable.RequiredItems;
            meta.HasContainedRequiredItems = reqs != null && reqs.ContainsKey(RelatedItem.RelationType.Contained);
            meta.ReqChecked = true;
        }
        hasRequiredItems = !meta.HasContainedRequiredItems ||
                           HasRequiredContainedItemsFast(wearable, item, picker, inventorySlotsRef!, itemSlotItemsRef!);

        ref bool hadRequiredItems = ref wearableHadRequiredItemsRef!(wearable);
        if (hasRequiredItems != hadRequiredItems)
        {
            picker.OnWearablesChanged();
            hadRequiredItems = hasRequiredItems;
        }

        List<ItemComponent> comps = item.Components;
        int compVer = CompListVersion(comps);
        if (meta.CompListVersion != compVer)
        {
            RefreshWearableCompCache(wearable, item, meta, compVer);
        }

        Holdable? holdable = meta.FirstHoldable;
        if (holdable is not { IsActive: true })
        {
            Vector2 pickerSimPos = picker.SimPosition;
            Hull? expectedHull = picker.AnimController?.CurrentHull ?? picker.CurrentHull;
            PhysicsBody? body = item.body;
            bool canSkipTransform =
                item.ParentInventory?.Owner == picker &&
                Vector2.DistanceSquared(item.SimPosition, pickerSimPos) < 1e-6f &&
                item.CurrentHull == expectedHull &&
                item.Submarine == picker.Submarine &&
                (body == null || (MathF.Abs(body.Rotation) < 1e-4f && body.Submarine == picker.Submarine));

            if (canSkipTransform)
            {
                SkippedWearableTransforms++;
            }
            else
            {
                item.SetTransform(pickerSimPos, 0.0f);
            }
        }

        ItemComponent[] onWearingComps = meta.OnWearingSEComps;
        for (int i = 0; i < onWearingComps.Length; i++)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(onWearingComps[i], ActionType.OnWearing, deltaTime, picker);
        }

        if (!meta.SpritesChecked || meta.HasAnySpriteConditionals)
        {
            WearableSprite[]? sprites = wearableSpritesRef!(wearable);
            var getSpriteActive = wearableSpriteIsActiveRef!;
            var getConds = getIsActiveConditionals!;
            if (sprites != null)
            {
                bool anyCond = false;
                for (int i = 0; i < sprites.Length; i++)
                {
                    WearableSprite ws = sprites[i];
                    if (ws == null) { continue; }
                    if (!meta.SpritesChecked)
                    {
                        IReadOnlyList<PropertyConditional>? conds = getConds(ws);
                        if (conds != null && conds.Count > 0)
                        {
                            anyCond = true;
                        }
                    }
                    UpdateWearableSpriteIsActive(ws, getSpriteActive, getConds);
                }
                if (!meta.SpritesChecked)
                {
                    meta.HasAnySpriteConditionals = anyCond;
                    meta.SpritesChecked = true;
                }
            }
            else
            {
                meta.HasAnySpriteConditionals = false;
                meta.SpritesChecked = true;
            }
        }

#if CLIENT
        if (canGuardPlaySound)
        {
            bool[] hasSounds = CompHasSoundsOfType(wearable);
            if ((uint)(int)ActionType.OnWearing < (uint)hasSounds.Length && hasSounds[(int)ActionType.OnWearing])
            {
                wearable.PlaySound(ActionType.OnWearing, picker);
            }
            else
            {
                SkippedWearablePlaySounds++;
            }
        }
        else
        {
            wearable.PlaySound(ActionType.OnWearing, picker);
        }
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetContainedItemPositionsIfNeededFast(
        ItemContainer container,
        Item item,
        AccessTools.FieldRef<ItemContainer, Vector2> getPrevPos,
        AccessTools.FieldRef<ItemContainer, float> getPrevRot)
    {
        var getContainedCount = getContainedItemsCount;
        if (getContainedCount != null && getContainedCount(container) == 0)
        {
            EmptyContainerPosSkips++;
            return;
        }

        ref Vector2 prevPos = ref getPrevPos(container);
        ref float prevRot = ref getPrevRot(container);
        float currentRot = item.body?.Rotation ?? item.RotationRad;

        if (Vector2.DistanceSquared(prevPos, item.Position) > 10.0f ||
            Math.Abs(prevRot - currentRot) > 0.01f)
        {
            container.SetContainedItemPositions();
            prevPos = item.Position;
            prevRot = currentRot;
        }
    }

    private static bool Pre_SetContainedItemPositionsIfNeeded(ItemContainer __instance)
    {
        var getPrevPos = prevRefreshPosRef;
        var getPrevRot = prevRefreshRotRef;
        if (getPrevPos == null || getPrevRot == null) { return true; }

        SetContainedItemPositionsIfNeededFast(__instance, __instance.Item, getPrevPos, getPrevRot);
        return false;
    }

    private static void InjectItem(Item toInject, Character ownerCharacter)
    {
        toInject.ApplyStatusEffects(ActionType.OnSuccess, 1.0f, ownerCharacter, useTarget: ownerCharacter);
        toInject.ApplyStatusEffects(ActionType.OnUse, 1.0f, ownerCharacter, useTarget: ownerCharacter);
        Type? gmType = geneticMaterialType;
        if (gmType != null)
        {
            List<ItemComponent> comps = toInject.Components;
            for (int i = 0; i < comps.Count; i++)
            {
                ItemComponent ic = comps[i];
                if (gmType.IsInstanceOfType(ic))
                {
                    ic.Equip(ownerCharacter);
                    break;
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool UpdateItemContainerDirect(
        ItemContainer container,
        Item item,
        float deltaTime,
        Connection? condConn,
        Connection? condPctConn,
        Connection? itemsConn)
    {
        if (!containerDirectReady) { return false; }
        UpdateItemContainerCore(container, item, deltaTime, useCachedConns: true, condConn, condPctConn, itemsConn);
        return true;
    }

    private static bool Pre_ItemContainer_Update(ItemContainer __instance, float deltaTime, Camera cam)
    {
        if (!containerDirectReady)
        {
            return true;
        }
        UpdateItemContainerCore(__instance, __instance.Item, deltaTime, useCachedConns: false, null, null, null);
        return false;
    }

    private static void UpdateItemContainerCore(
        ItemContainer container,
        Item item,
        float deltaTime,
        bool useCachedConns,
        Connection? condConn,
        Connection? condPctConn,
        Connection? itemsConn)
    {
        var getSlots = inventorySlotsRef!;
        var getSlotItems = itemSlotItemsRef!;
        var getPrevPos = prevRefreshPosRef!;
        var getPrevRot = prevRefreshRotRef!;

        ContainerUpdates++;

        if (!container.AlwaysContainedItemsSpawned && !string.IsNullOrEmpty(container.SpawnWithId))
        {
            trySpawnAlwaysContained!(container);
        }

        bool hasSignals = container.hasSignalConnections;

        if (hasSignals)
        {
            bool needSignals = !useCachedConns || MapEntitySparseLoopOpt.NeedsAnySignalOutput(item, condConn, condPctConn, itemsConn);

            if (needSignals)
            {
                float totalConditionValue = 0f;
                float totalConditionPercentage = 0f;
                int totalItems = 0;

                Inventory.ItemSlot[] slots = getSlots(container.Inventory);
                int slotLen = slots.Length;
                for (int s = 0; s < slotLen; s++)
                {
                    List<Item> slotItems = getSlotItems(slots[s]);
                    int count = slotItems.Count;
                    for (int k = 0; k < count; k++)
                    {
                        Item contained = slotItems[k];
                        if (contained != null && !MathUtils.NearlyEqual(contained.Condition, 0))
                        {
                            totalConditionValue += contained.Condition;
                            totalConditionPercentage += contained.ConditionPercentage;
                            totalItems++;
                        }
                    }
                }

                ref float prevCondVal = ref prevTotalCondValRef!(container);
                if (!MathUtils.NearlyEqual(totalConditionValue, prevCondVal))
                {
                    totalCondValStrRef!(container) = ((int)totalConditionValue).ToString(CultureInfo.InvariantCulture);
                    prevCondVal = totalConditionValue;
                }

                ref float prevCondPct = ref prevTotalCondPctRef!(container);
                if (!MathUtils.NearlyEqual(totalConditionPercentage, prevCondPct))
                {
                    totalCondPctStrRef!(container) = ((int)totalConditionPercentage).ToString(CultureInfo.InvariantCulture);
                    prevCondPct = totalConditionPercentage;
                }

                ref int prevItems = ref prevTotalItemsRef!(container);
                if (totalItems != prevItems)
                {
                    totalItemsStrRef!(container) = totalItems.ToString(CultureInfo.InvariantCulture);
                    prevItems = totalItems;
                }

                if (useCachedConns)
                {
                    MapEntitySparseLoopOpt.SendSignalCached(item, condConn, totalCondValStrRef!(container));
                    MapEntitySparseLoopOpt.SendSignalCached(item, condPctConn, totalCondPctStrRef!(container));
                    MapEntitySparseLoopOpt.SendSignalCached(item, itemsConn, totalItemsStrRef!(container));
                }
                else
                {
                    item.SendSignal(totalCondValStrRef!(container), "contained_conditions");
                    item.SendSignal(totalCondPctStrRef!(container), "contained_conditions_percentage");
                    item.SendSignal(totalItemsStrRef!(container), "contained_items");
                }
            }
        }

        int activeCount = getActiveContainedCount!(container);
        Inventory? parentInv = item.ParentInventory;
        ItemWearableContainerMeta? itemMeta = null;

        if (parentInv is CharacterInventory ownerInventory)
        {
            var getContainedCount = getContainedItemsCount;
            int containedCount = getContainedCount != null ? getContainedCount(container) : -1;
            if (containedCount == 0)
            {
                EmptyContainerPosSkips++;
            }
            else if (container.HideItems &&
                     getContainedItemsVersion != null &&
                     refreshContainedItemsMeta != null)
            {
                itemMeta = GetOrCreateItemMeta(item);
                if (itemMeta.CachedContainerOwner == null)
                {
                    itemMeta.CachedContainerOwner = container;
                }
                if (ReferenceEquals(itemMeta.CachedContainerOwner, container))
                {
                    int cVer = getContainedItemsVersion(container);
                    if (itemMeta.ContainedVerSnapshot != cVer)
                    {
                        refreshContainedItemsMeta(container, item, itemMeta);
                        itemMeta.ContainedVerSnapshot = cVer;
                    }

                    if (!itemMeta.NeedsLivePosition)
                    {
                        Hull? curHull = item.CurrentHull;
                        if (curHull != null &&
                            curHull.WaterVolume <= 0.0f &&
                            itemMeta.SubHullSynced &&
                            ReferenceEquals(item.Submarine, itemMeta.LastPropagatedSub) &&
                            ReferenceEquals(curHull, itemMeta.LastPropagatedHull))
                        {
                            HiddenCharContainerPosSkips++;
                        }
                        else if (curHull == null || curHull.WaterVolume > 0.0f)
                        {
                            SetContainedItemPositionsIfNeededFast(container, item, getPrevPos, getPrevRot);
                            itemMeta.SubHullSynced = false;
                        }
                        else
                        {
                            container.SetContainedItemPositions();
                            getPrevPos(container) = item.Position;
                            getPrevRot(container) = item.body?.Rotation ?? item.RotationRad;
                            itemMeta.SubHullSynced = true;
                            itemMeta.LastPropagatedSub = item.Submarine;
                            itemMeta.LastPropagatedHull = curHull;
                        }
                    }
                    else
                    {
                        SetContainedItemPositionsIfNeededFast(container, item, getPrevPos, getPrevRot);
                    }
                }
                else
                {
                    SetContainedItemPositionsIfNeededFast(container, item, getPrevPos, getPrevRot);
                }
            }
            else
            {
                SetContainedItemPositionsIfNeededFast(container, item, getPrevPos, getPrevRot);
            }

            if (container.AutoInject || subContainersAutoInjectRef!(container))
            {
                ref float cooldown = ref autoInjectCooldownRef!(container);
                cooldown -= deltaTime;
                if (cooldown <= 0.0f &&
                    ownerInventory.Owner is Character ownerCharacter &&
                    !ownerCharacter.IsDead &&
                    ownerCharacter.HealthPercentage / 100f <= container.AutoInjectThreshold &&
                    ownerCharacter.HasEquippedItem(item))
                {
                    if (container.AutoInject)
                    {
                        foreach (Item toInject in container.Inventory.AllItemsMod)
                        {
                            InjectItem(toInject, ownerCharacter);
                        }
                    }
                    else
                    {
                        var checkSlotAutoInject = isSlotAutoInject!;
                        Inventory.ItemSlot[] slots = getSlots(container.Inventory);
                        for (int i = 0; i < slots.Length; i++)
                        {
                            if (!checkSlotAutoInject(container, i)) { continue; }
                            List<Item> slotItems = getSlotItems(slots[i]);
                            if (slotItems.Count == 0) { continue; }
                            Item[] snapshot = slotItems.ToArray();
                            for (int k = 0; k < snapshot.Length; k++)
                            {
                                InjectItem(snapshot[k], ownerCharacter);
                            }
                        }
                    }
                    cooldown = AutoInjectInterval;
                }
            }
        }
        else
        {
            PhysicsBody? body = item.body;
            if (body != null && body.Enabled)
            {
                if (body.FarseerBody.Awake)
                {
                    SetContainedItemPositionsIfNeededFast(container, item, getPrevPos, getPrevRot);
                }
                else if (!hasSignals && activeCount == 0)
                {
                    SleepingContainersSkipped++;
                    return;
                }
            }
            else if (!hasSignals && activeCount == 0)
            {
                container.IsActive = false;
                return;
            }
        }

        if (activeCount > 0)
        {
            itemMeta ??= GetOrCreateItemMeta(item);
            Wearable? firstWearable = GetFirstWearableCached(item, itemMeta);
            bool wearableActive = firstWearable != null && CompIsActiveField(firstWearable);

            bool shouldProcess = true;
            if (!wearableActive &&
                getActiveContainedVersion != null &&
                scanHasNonWearingActiveEffects != null)
            {
                if (itemMeta.CachedContainerOwner == null)
                {
                    itemMeta.CachedContainerOwner = container;
                }
                if (ReferenceEquals(itemMeta.CachedContainerOwner, container))
                {
                    int actVer = getActiveContainedVersion(container);
                    if (itemMeta.ActiveContainedVerSnapshot != actVer)
                    {
                        itemMeta.HasNonWearingActiveEffects = scanHasNonWearingActiveEffects(container);
                        itemMeta.ActiveContainedVerSnapshot = actVer;
                    }
                    shouldProcess = itemMeta.HasNonWearingActiveEffects;
                }
            }

            if (shouldProcess)
            {
                processActiveContainedItems!(container, item, firstWearable, deltaTime);
            }
            else
            {
                UnwornActiveContainerSkips++;
            }
        }
    }
}
