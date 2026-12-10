#if CLIENT
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace BaroTurbo;

internal sealed partial class MapEntitySparseLoopOpt
{
    private readonly struct DecoGroup
    {
        public readonly int GroupId;
        public readonly DecorativeSprite[] Sprites;
        public readonly bool[] IsStaticFlags;
        public readonly bool HasAnyDynamic;

        public DecoGroup(int groupId, DecorativeSprite[] sprites)
        {
            GroupId = groupId;
            Sprites = sprites;
            var statics = sprites.Length == 0 ? Array.Empty<bool>() : new bool[sprites.Length];
            bool anyDyn = false;
            for (int i = 0; i < sprites.Length; i++)
            {
                DecorativeSprite? ds = sprites[i];
                bool isStatic = ds == null || IsDecorativeSpriteStatic(ds);
                statics[i] = isStatic;
                if (!isStatic) { anyDyn = true; }
            }
            IsStaticFlags = statics;
            HasAnyDynamic = anyDyn;
        }
    }

    private struct FlatDecoSlot
    {
        public DecorativeSprite Sprite;
        public DecorativeSprite.State State;
        public FastActiveCond[]? ActiveConds;
        public FastActiveCond[]? AnimConds;
    }

    private struct FlatStructDecoSlot
    {
        public DecorativeSprite Sprite;
        public DecorativeSprite.State State;
        public List<PropertyConditional> ActiveConds;
        public List<PropertyConditional> AnimConds;
    }

    private sealed class StructureSpriteCache
    {
        public readonly StructurePrefabSpriteMeta Meta;
        public readonly FlatStructDecoSlot[] DynamicSlots;

        public StructureSpriteCache(StructurePrefabSpriteMeta meta, FlatStructDecoSlot[] dynamicSlots)
        {
            Meta = meta;
            DynamicSlots = dynamicSlots;
        }
    }

    private sealed class ItemPrefabSpriteMeta
    {
        public readonly DecorativeSprite[] AllDecorativeSprites;
        public readonly ContainedItemSprite[] HideWhenNotVisibleSprites;
        public readonly bool HasHideWhenVisibleSprites;
        public readonly DecoGroup[] Groups;
        public readonly bool HasAnyDynamic;

        public ItemPrefabSpriteMeta(DecorativeSprite[] all, ContainedItemSprite[] hideNotVis, bool hasHideWhenVis, DecoGroup[] groups)
        {
            AllDecorativeSprites = all;
            HideWhenNotVisibleSprites = hideNotVis;
            HasHideWhenVisibleSprites = hasHideWhenVis;
            Groups = groups;
            bool anyDyn = false;
            for (int i = 0; i < groups.Length; i++)
            {
                if (groups[i].HasAnyDynamic) { anyDyn = true; break; }
            }
            HasAnyDynamic = anyDyn;
        }
    }

    private struct WatchedContainer
    {
        public ItemContainer Container;
        public int ContainedVer;
        public bool HideItems;
    }

    private struct DynItemEntry
    {
        public Item Item;
        public ItemUltraMeta Meta;
    }

    private sealed class OpenContainerSpriteCache
    {
        public WatchedContainer[] Watches = Array.Empty<WatchedContainer>();
        public DynItemEntry[] DynTargets = Array.Empty<DynItemEntry>();
        public int UpgradeVer = int.MinValue;
        public bool HasDynamicNestedHide;
    }

    private struct DynStructEntry
    {
        public Structure Structure;
        public StructureSpriteCache Cache;
    }

    private sealed class StructurePrefabSpriteMeta
    {
        public readonly DecoGroup[] Groups;
        public readonly bool HasAnyDynamic;

        public StructurePrefabSpriteMeta(DecoGroup[] groups)
        {
            Groups = groups;
            bool anyDyn = false;
            for (int i = 0; i < groups.Length; i++)
            {
                if (groups[i].HasAnyDynamic) { anyDyn = true; break; }
            }
            HasAnyDynamic = anyDyn;
        }
    }

    private static Func<ItemPrefab, DecorativeSprite[]>? extractItemDecoSprites;
    private static Action<ItemPrefab, List<int>, List<DecorativeSprite[]>>? extractItemDecoGroups;
    private static Action<StructurePrefab, List<int>, List<DecorativeSprite[]>>? extractStructDecoGroups;
    private static Func<Item, Upgrade, DecorativeSprite[]>? extractUpgradeSprites;
    private static ConditionalWeakTable<ItemPrefab, ItemPrefabSpriteMeta>? itemPrefabSpriteCache;
    private static ConcurrentDictionary<StructurePrefab, StructurePrefabSpriteMeta>? structPrefabSpriteCache;
    private static ConditionalWeakTable<Structure, StructureSpriteCache>? structSpriteCache;
    private static int mapEntityUpgradeVersion;
    private static bool spriteCullBucketsValid;
    private static List<MapEntity>? spriteCullSourceList;
    private static int spriteCullSourceVersion;
    private static int spriteCullSourceCount;
    private static double spriteCullSourceCullTime;
    private static int spriteCullUpgradeVer;
    private static bool spriteCullFastItem;
    private static bool spriteCullFastStruct;
    private static readonly List<DynItemEntry> dynSpriteItems = new();
    private static readonly List<DynItemEntry> openContainerItems = new();
    private static readonly List<DynStructEntry> dynSpriteStructs = new();
    private static readonly List<Item> fallbackSpriteItems = new();
    private static readonly List<Structure> fallbackSpriteStructs = new();
    private static readonly List<WatchedContainer> scratchWatchedContainers = new();
    private static readonly List<DynItemEntry> scratchOpenDynTargets = new();
    private static readonly HashSet<Item> scratchVisitedOpenItems = new();

    private static MethodInfo? trackedItemSpriteStates;
    private static MethodInfo? trackedStructSpriteStates;
    private static bool canFastItemSprites;
    private static bool canFastStructSprites;
    private static bool canFastStructSpritesGameScreenOnly;

    internal static long ClientSpriteFastHits;
    internal static long ClientSpriteStaticSkips;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsDecorativeSpriteStatic(DecorativeSprite ds) =>
        DecorativeSpriteIsActiveConds(ds).Count == 0 &&
        ds.BlinkFrequency <= 0.0f &&
        ds.OffsetAnim == DecorativeSprite.AnimationType.None &&
        ds.ScaleAnim == DecorativeSprite.AnimationType.None &&
        ds.RotationAnim == DecorativeSprite.AnimationType.None &&
        ds.RotationSpeed == 0.0f;

    private static void InitSpriteStatesCaches()
    {
        itemPrefabSpriteCache = new ConditionalWeakTable<ItemPrefab, ItemPrefabSpriteMeta>();
        structPrefabSpriteCache = new ConcurrentDictionary<StructurePrefab, StructurePrefabSpriteMeta>();
        structSpriteCache = new ConditionalWeakTable<Structure, StructureSpriteCache>();
        mapEntityUpgradeVersion = 0;
        ResetSpriteCullBuckets();
    }

    private static void BindSpriteStatesAccessors()
    {
        extractItemDecoSprites = BuildExtractItemDecoSprites();
        extractItemDecoGroups = BuildExtractItemDecoGroups();
        extractStructDecoGroups = BuildExtractStructDecoGroups();
        extractUpgradeSprites = BuildExtractUpgradeSprites();
    }

    private static void RefreshSpriteStatesPatchMasks()
    {
        canFastItemSprites = PatchSafety.HasOnlyKnownPatches(trackedItemSpriteStates, PatchAllow.LuaCs) &&
                             extractItemDecoSprites != null &&
                             extractItemDecoGroups != null;
        canFastStructSprites = PatchSafety.HasOnlyKnownPatches(trackedStructSpriteStates, PatchAllow.LuaCs) &&
                               extractStructDecoGroups != null;
        canFastStructSpritesGameScreenOnly = !canFastStructSprites &&
                                             extractStructDecoGroups != null &&
                                             PatchSafety.HasOnlyKnownPatches(trackedStructSpriteStates, PatchAllow.LuaCs | PatchAllow.DhdSpriteStatesPostfix);
    }

    private static void PatchSpriteStates(Harmony harmony, ref int count)
    {
        try
        {
            trackedItemSpriteStates = AccessTools.Method(typeof(Item), nameof(Item.UpdateSpriteStates), new[] { typeof(float) });
            if (trackedItemSpriteStates != null && extractItemDecoSprites != null && extractItemDecoGroups != null)
            {
                harmony.Patch(
                    trackedItemSpriteStates,
                    prefix: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Pre_Item_UpdateSpriteStates)) { priority = Priority.Last });
                count++;
            }

            trackedStructSpriteStates = AccessTools.Method(typeof(Structure), nameof(Structure.UpdateSpriteStates), new[] { typeof(float) });
            if (trackedStructSpriteStates != null && extractStructDecoGroups != null)
            {
                harmony.Patch(
                    trackedStructSpriteStates,
                    prefix: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Pre_Structure_UpdateSpriteStates)) { priority = Priority.Last });
                count++;
            }

            MethodInfo? mAddUpgrade = AccessTools.Method(typeof(MapEntity), nameof(MapEntity.AddUpgrade), new[] { typeof(Upgrade), typeof(bool) });
            if (mAddUpgrade != null)
            {
                harmony.Patch(
                    mAddUpgrade,
                    postfix: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Post_MapEntity_AddUpgrade)));
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"MapEntitySparseLoopOpt (Client SpriteStates) patch failed: {ex.Message}");
        }
    }

    private static void UnpatchSpriteStates()
    {
        trackedItemSpriteStates = null;
        trackedStructSpriteStates = null;
        canFastItemSprites = false;
        canFastStructSprites = false;
        canFastStructSpritesGameScreenOnly = false;
        extractItemDecoSprites = null;
        extractItemDecoGroups = null;
        extractStructDecoGroups = null;
        extractUpgradeSprites = null;
        itemPrefabSpriteCache?.Clear(); itemPrefabSpriteCache = null;
        structPrefabSpriteCache?.Clear(); structPrefabSpriteCache = null;
        structSpriteCache?.Clear(); structSpriteCache = null;
        mapEntityUpgradeVersion = 0;
        ResetSpriteCullBuckets();
    }

    private static void ResetSpriteStatesOnRoundBoundary()
    {
        itemPrefabSpriteCache?.Clear();
        structPrefabSpriteCache?.Clear();
        structSpriteCache?.Clear();
        ResetSpriteCullBuckets();
    }

    private static ItemPrefabSpriteMeta GetOrCreateItemPrefabSpriteMeta(ItemPrefab prefab)
    {
        var table = itemPrefabSpriteCache!;
        if (table.TryGetValue(prefab, out ItemPrefabSpriteMeta? meta))
        {
            return meta;
        }

        DecorativeSprite[] all = extractItemDecoSprites!(prefab);
        ImmutableArray<ContainedItemSprite> contained = prefab.ContainedSprites;
        List<ContainedItemSprite>? hideNotVisList = null;
        bool hasHideWhenVis = false;
        if (!contained.IsDefaultOrEmpty)
        {
            int cLen = contained.Length;
            for (int i = 0; i < cLen; i++)
            {
                ContainedItemSprite cs = contained[i];
                if (cs == null) { continue; }
                if (cs.DecorativeSpriteBehavior == ContainedItemSprite.DecorativeSpriteBehaviorType.HideWhenNotVisible)
                {
                    (hideNotVisList ??= new List<ContainedItemSprite>()).Add(cs);
                }
                else if (cs.DecorativeSpriteBehavior == ContainedItemSprite.DecorativeSpriteBehaviorType.HideWhenVisible)
                {
                    hasHideWhenVis = true;
                }
            }
        }
        ContainedItemSprite[] hideNotVis = hideNotVisList is { Count: > 0 }
            ? hideNotVisList.ToArray()
            : Array.Empty<ContainedItemSprite>();

        var keys = new List<int>();
        var arrays = new List<DecorativeSprite[]>();
        extractItemDecoGroups!(prefab, keys, arrays);
        DecoGroup[] groups = keys.Count == 0 ? Array.Empty<DecoGroup>() : new DecoGroup[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            groups[i] = new DecoGroup(keys[i], arrays[i]);
        }

        meta = new ItemPrefabSpriteMeta(all, hideNotVis, hasHideWhenVis, groups);
        table.AddOrUpdate(prefab, meta);
        return meta;
    }

    private static StructurePrefabSpriteMeta GetOrCreateStructPrefabSpriteMeta(StructurePrefab prefab)
    {
        var table = structPrefabSpriteCache!;
        if (table.TryGetValue(prefab, out StructurePrefabSpriteMeta? meta))
        {
            return meta;
        }

        var keys = new List<int>();
        var arrays = new List<DecorativeSprite[]>();
        extractStructDecoGroups!(prefab, keys, arrays);
        DecoGroup[] groups = keys.Count == 0 ? Array.Empty<DecoGroup>() : new DecoGroup[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            groups[i] = new DecoGroup(keys[i], arrays[i]);
        }

        meta = new StructurePrefabSpriteMeta(groups);
        return table.GetOrAdd(prefab, meta);
    }

    private static void ResetSpriteCullBuckets()
    {
        spriteCullBucketsValid = false;
        spriteCullSourceList = null;
        spriteCullSourceVersion = int.MinValue;
        spriteCullSourceCount = -1;
        spriteCullSourceCullTime = double.NaN;
        spriteCullUpgradeVer = int.MinValue;
        spriteCullFastItem = false;
        spriteCullFastStruct = false;
        dynSpriteItems.Clear();
        openContainerItems.Clear();
        dynSpriteStructs.Clear();
        fallbackSpriteItems.Clear();
        fallbackSpriteStructs.Clear();
        scratchWatchedContainers.Clear();
        scratchOpenDynTargets.Clear();
        scratchVisitedOpenItems.Clear();
    }

    private static void Post_MapEntity_AddUpgrade(bool __result)
    {
        if (__result)
        {
            Interlocked.Increment(ref mapEntityUpgradeVersion);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void BuildFlatItemDecoSlots(Item item, ItemUltraMeta meta, ItemPrefabSpriteMeta pMeta)
    {
        Dictionary<DecorativeSprite, DecorativeSprite.State> animStates = ItemSpriteAnimState(item);
        DecoGroup[] groups = pMeta.Groups;
        int entityId = item.ID;
        List<FlatDecoSlot>? allActiveList = null;
        List<FlatDecoSlot>? dynList = null;

        for (int g = 0; g < groups.Length; g++)
        {
            int groupId = groups[g].GroupId;
            DecorativeSprite[] sprites = groups[g].Sprites;
            bool[] statics = groups[g].IsStaticFlags;
            int sLen = sprites.Length;
            int activeIdx = groupId > 0 && sLen > 0 ? entityId % sLen : -1;
            for (int i = 0; i < sLen; i++)
            {
                DecorativeSprite ds = sprites[i];
                if (ds == null || !animStates.TryGetValue(ds, out var st)) { continue; }
                if (groupId > 0 && i != activeIdx)
                {
                    st.IsActive = false;
                    continue;
                }

                st.IsActive = true;
                List<PropertyConditional> actConds = DecorativeSpriteIsActiveConds(ds);
                List<PropertyConditional> animConds = DecorativeSpriteAnimConds(ds);
                var slot = new FlatDecoSlot
                {
                    Sprite = ds,
                    State = st,
                    ActiveConds = actConds.Count > 0 ? BuildActiveCondEntries(item, actConds) : null,
                    AnimConds = animConds.Count > 0 ? BuildActiveCondEntries(item, animConds) : null,
                };
                (allActiveList ??= new List<FlatDecoSlot>()).Add(slot);
                if (!statics[i]) { (dynList ??= new List<FlatDecoSlot>()).Add(slot); }
            }
        }

        meta.FlatAllActiveDecoSlots = allActiveList is { Count: > 0 } ? allActiveList.ToArray() : Array.Empty<FlatDecoSlot>();
        meta.FlatDynamicDecoSlots = dynList is { Count: > 0 } ? dynList.ToArray() : Array.Empty<FlatDecoSlot>();
        meta.FlatDecoCompVer = CompListVersion(item.Components);
        meta.SpriteStatesInitialized = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EnsureFlatItemDecoSlotsReady(Item item, ItemUltraMeta meta, ItemPrefabSpriteMeta pMeta)
    {
        int cVer = CompListVersion(item.Components);
        if (meta.FlatDynamicDecoSlots == null || meta.FlatDecoCompVer != cVer)
        {
            BuildFlatItemDecoSlots(item, meta, pMeta);
        }
        else if (!meta.SpriteStatesInitialized)
        {
            FlatDecoSlot[] allActive = meta.FlatAllActiveDecoSlots!;
            for (int i = 0; i < allActive.Length; i++)
            {
                allActive[i].State.IsActive = true;
            }
            meta.SpriteStatesInitialized = true;
        }
    }

    private static bool ClassifyItemSelfSprite(Item item, ItemUltraMeta meta)
    {
        ItemPrefabSpriteMeta pMeta = meta.CachedSpriteMeta ??= GetOrCreateItemPrefabSpriteMeta(item.Prefab);
        DecorativeSprite[] allDeco = pMeta.AllDecorativeSprites;
        bool needsSelf = false;
        if (allDeco.Length > 0)
        {
            if (pMeta.HideWhenNotVisibleSprites.Length > 0 || pMeta.HasHideWhenVisibleSprites)
            {
                needsSelf = true;
            }
            else
            {
                meta.SpritesCurrentlyHidden = false;
                EnsureFlatItemDecoSlotsReady(item, meta, pMeta);
                if (meta.FlatDynamicDecoSlots!.Length > 0)
                {
                    needsSelf = true;
                }
            }
        }
        if (MapEntityUpgrades(item).Count > 0)
        {
            needsSelf = true;
        }
        return needsSelf;
    }

    private static bool UpdateItemSelfSpriteStatesFast(Item item, ItemUltraMeta meta, float deltaTime)
    {
        ItemPrefabSpriteMeta pMeta = meta.CachedSpriteMeta ??= GetOrCreateItemPrefabSpriteMeta(item.Prefab);
        DecorativeSprite[] allDeco = pMeta.AllDecorativeSprites;
        List<Upgrade> upgrades = MapEntityUpgrades(item);

        if (allDeco.Length == 0 && upgrades.Count == 0)
        {
            ClientSpriteStaticSkips++;
            return false;
        }

        if (allDeco.Length > 0)
        {
            bool hideAll = false;
            ContainedItemSprite? activeCont = ItemActiveContainedSprite(item);
            if (activeCont != null)
            {
                if (activeCont.DecorativeSpriteBehavior == ContainedItemSprite.DecorativeSpriteBehaviorType.HideWhenVisible)
                {
                    hideAll = true;
                }
            }
            else if (pMeta.HideWhenNotVisibleSprites.Length > 0)
            {
                ContainedItemSprite[] hideNotVis = pMeta.HideWhenNotVisibleSprites;
                Sprite? activeSpr = ItemActiveSprite(item);
                for (int i = 0; i < hideNotVis.Length; i++)
                {
                    if (hideNotVis[i].Sprite != activeSpr)
                    {
                        hideAll = true;
                        break;
                    }
                }
            }

            if (hideAll)
            {
                if (!meta.SpritesCurrentlyHidden)
                {
                    Dictionary<DecorativeSprite, DecorativeSprite.State> animStates = ItemSpriteAnimState(item);
                    for (int i = 0; i < allDeco.Length; i++)
                    {
                        if (animStates.TryGetValue(allDeco[i], out var st)) { st.IsActive = false; }
                    }
                    meta.SpritesCurrentlyHidden = true;
                    meta.SpriteStatesInitialized = false;
                }
                else
                {
                    ClientSpriteStaticSkips++;
                }
                return true;
            }
            meta.SpritesCurrentlyHidden = false;

            EnsureFlatItemDecoSlotsReady(item, meta, pMeta);

            FlatDecoSlot[] dynSlots = meta.FlatDynamicDecoSlots!;
            if (dynSlots.Length == 0)
            {
                if (upgrades.Count == 0)
                {
                    ClientSpriteStaticSkips++;
                    return false;
                }
            }
            else
            {
                ClientSpriteFastHits++;
                for (int i = 0; i < dynSlots.Length; i++)
                {
                    ref FlatDecoSlot slot = ref dynSlots[i];
                    DecorativeSprite ds = slot.Sprite;
                    DecorativeSprite.State spriteState = slot.State;
                    spriteState.IsActive = true;

                    FastActiveCond[]? actConds = slot.ActiveConds;
                    if (actConds != null)
                    {
                        for (int c = 0; c < actConds.Length; c++)
                        {
                            if (!EvalFastActiveCond(item, ref actConds[c]))
                            {
                                spriteState.IsActive = false;
                                break;
                            }
                        }
                        if (!spriteState.IsActive) { continue; }
                    }

                    float blinkFreq = ds.BlinkFrequency;
                    if (blinkFreq > 0.0f)
                    {
                        ref float bt = ref DecorativeSpriteBlinkTimer(ds);
                        bt += deltaTime * blinkFreq;
                        bt %= 1.0f;
                        if (bt > 0.5f)
                        {
                            spriteState.IsActive = false;
                            continue;
                        }
                    }

                    FastActiveCond[]? animConds = slot.AnimConds;
                    if (animConds != null)
                    {
                        bool animate = true;
                        for (int c = 0; c < animConds.Length; c++)
                        {
                            if (!EvalFastActiveCond(item, ref animConds[c]))
                            {
                                animate = false;
                                break;
                            }
                        }
                        if (!animate) { continue; }
                    }

                    spriteState.ScaleState += deltaTime;
                    spriteState.OffsetState += deltaTime;
                    spriteState.RotationState += deltaTime;
                }
            }
        }

        if (upgrades.Count > 0 && extractUpgradeSprites != null)
        {
            ClientSpriteFastHits++;
            Dictionary<DecorativeSprite, DecorativeSprite.State> animStates = ItemSpriteAnimState(item);
            for (int u = 0; u < upgrades.Count; u++)
            {
                DecorativeSprite[] uSprites = extractUpgradeSprites(item, upgrades[u]);
                for (int s = 0; s < uSprites.Length; s++)
                {
                    DecorativeSprite ds = uSprites[s];
                    if (!animStates.TryGetValue(ds, out var spriteState)) { continue; }
                    spriteState.IsActive = true;
                    List<PropertyConditional> actConds = DecorativeSpriteIsActiveConds(ds);
                    for (int c = 0; c < actConds.Count; c++)
                    {
                        if (!item.ConditionalMatches(actConds[c]))
                        {
                            spriteState.IsActive = false;
                            break;
                        }
                    }
                }
            }
        }

        return false;
    }

    private static void UpdateItemContainedSpritesFallback(Item item, float deltaTime)
    {
        int invCount = getOwnInventoriesCount != null ? getOwnInventoriesCount(item) : 0;
        if (invCount <= 0) { return; }
        for (int iv = 0; iv < invCount; iv++)
        {
            ItemInventory? inv = invCount == 1 ? item.OwnInventory : getOwnInventoryAt!(item, iv);
            if (inv == null || inv.Container is { HideItems: true }) { continue; }
            Inventory.ItemSlot[] slots = InventorySlots(inv);
            for (int s = 0; s < slots.Length; s++)
            {
                List<Item> slotItems = ItemSlotItems(slots[s]);
                int sc = slotItems.Count;
                for (int k = 0; k < sc; k++)
                {
                    Item contained = slotItems[k];
                    if (contained != null)
                    {
                        if (canFastItemSprites) { UpdateItemSpriteStatesFast(contained, deltaTime); }
                        else { contained.UpdateSpriteStates(deltaTime); }
                    }
                }
            }
        }
    }

    private static void UpdateItemSpriteStatesFast(Item item, float deltaTime)
    {
        ItemUltraMeta meta = GetItemMeta(item);
        if (UpdateItemSelfSpriteStatesFast(item, meta, deltaTime))
        {
            return;
        }
        UpdateItemContainedSpritesFallback(item, deltaTime);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StructureSpriteCache BuildStructSpriteCache(Structure st, StructurePrefabSpriteMeta pMeta)
    {
        Dictionary<DecorativeSprite, DecorativeSprite.State> animStates = StructureSpriteAnimState(st);
        DecoGroup[] groups = pMeta.Groups;
        int entityId = st.ID;
        List<FlatStructDecoSlot>? dynList = null;

        for (int g = 0; g < groups.Length; g++)
        {
            int groupId = groups[g].GroupId;
            DecorativeSprite[] sprites = groups[g].Sprites;
            bool[] statics = groups[g].IsStaticFlags;
            int sLen = sprites.Length;
            int activeIdx = groupId > 0 && sLen > 0 ? entityId % sLen : -1;
            for (int i = 0; i < sLen; i++)
            {
                DecorativeSprite ds = sprites[i];
                if (ds == null || !animStates.TryGetValue(ds, out var stState)) { continue; }
                if (groupId > 0 && i != activeIdx)
                {
                    stState.IsActive = false;
                    continue;
                }
                stState.IsActive = true;
                if (!statics[i])
                {
                    (dynList ??= new List<FlatStructDecoSlot>()).Add(new FlatStructDecoSlot
                    {
                        Sprite = ds,
                        State = stState,
                        ActiveConds = DecorativeSpriteIsActiveConds(ds),
                        AnimConds = DecorativeSpriteAnimConds(ds),
                    });
                }
            }
        }

        FlatStructDecoSlot[] dynSlots = dynList is { Count: > 0 } ? dynList.ToArray() : Array.Empty<FlatStructDecoSlot>();
        var cache = new StructureSpriteCache(pMeta, dynSlots);
        structSpriteCache!.AddOrUpdate(st, cache);
        return cache;
    }

    private static void UpdateStructureSpriteStatesFast(Structure st, float deltaTime)
    {
        StructurePrefabSpriteMeta pMeta = GetOrCreateStructPrefabSpriteMeta(st.Prefab);
        if (pMeta.Groups.Length == 0)
        {
            ClientSpriteStaticSkips++;
            return;
        }
        var cacheTbl = structSpriteCache;
        if (cacheTbl == null || !cacheTbl.TryGetValue(st, out StructureSpriteCache? cache))
        {
            cache = BuildStructSpriteCache(st, pMeta);
        }
        UpdateStructureSpriteStatesWithCache(st, cache, deltaTime);
    }

    private static void UpdateStructureSpriteStatesWithCache(Structure st, StructureSpriteCache cache, float deltaTime)
    {
        FlatStructDecoSlot[] dynSlots = cache.DynamicSlots;
        if (dynSlots.Length == 0)
        {
            ClientSpriteStaticSkips++;
            return;
        }

        ClientSpriteFastHits++;
        for (int i = 0; i < dynSlots.Length; i++)
        {
            ref FlatStructDecoSlot slot = ref dynSlots[i];
            DecorativeSprite ds = slot.Sprite;
            DecorativeSprite.State spriteState = slot.State;

            bool active = true;
            List<PropertyConditional> actConds = slot.ActiveConds;
            for (int c = 0; c < actConds.Count; c++)
            {
                if (!StructCondMatches(st, actConds[c])) { active = false; break; }
            }
            if (!active)
            {
                spriteState.IsActive = false;
                continue;
            }

            spriteState.IsActive = true;
            bool blinkHidden = false;
            float blinkFreq = ds.BlinkFrequency;
            if (blinkFreq > 0.0f)
            {
                ref float bt = ref DecorativeSpriteBlinkTimer(ds);
                bt += deltaTime * blinkFreq;
                bt %= 1.0f;
                if (bt > 0.5f) { blinkHidden = true; }
            }

            bool animate = true;
            List<PropertyConditional> animConds = slot.AnimConds;
            for (int c = 0; c < animConds.Count; c++)
            {
                if (!StructCondMatches(st, animConds[c])) { animate = false; break; }
            }
            if (!animate) { continue; }

            if (!blinkHidden)
            {
                spriteState.ScaleState += deltaTime;
                spriteState.OffsetState += deltaTime + deltaTime;
                spriteState.RotationState += deltaTime + deltaTime;
            }
            else
            {
                spriteState.OffsetState += deltaTime;
                spriteState.RotationState += deltaTime;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool StructCondMatches(Structure st, PropertyConditional cond)
    {
        if (!string.IsNullOrEmpty(cond.TargetItemComponent)) { return false; }
        return cond.Matches(st);
    }

    private static void WalkOpenContainerChildren(Item curItem, ref bool hasDynamicNestedHide)
    {
        if (!scratchVisitedOpenItems.Add(curItem)) { return; }
        int invCount = getOwnInventoriesCount != null ? getOwnInventoriesCount(curItem) : 0;
        if (invCount <= 0) { return; }

        for (int iv = 0; iv < invCount; iv++)
        {
            ItemInventory? inv = invCount == 1 ? curItem.OwnInventory : getOwnInventoryAt!(curItem, iv);
            if (inv == null || inv.Container is not { } cont) { continue; }
            bool hideItems = cont.HideItems;
            scratchWatchedContainers.Add(new WatchedContainer
            {
                Container = cont,
                ContainedVer = getContainerContainedVersion!(cont),
                HideItems = hideItems
            });
            if (hideItems) { continue; }

            Inventory.ItemSlot[] slots = InventorySlots(inv);
            for (int s = 0; s < slots.Length; s++)
            {
                List<Item> slotItems = ItemSlotItems(slots[s]);
                int sc = slotItems.Count;
                for (int k = 0; k < sc; k++)
                {
                    Item child = slotItems[k];
                    if (child == null || child.Removed) { continue; }
                    ItemUltraMeta childMeta = GetItemMeta(child);
                    if (ClassifyItemSelfSprite(child, childMeta))
                    {
                        scratchOpenDynTargets.Add(new DynItemEntry { Item = child, Meta = childMeta });
                    }
                    int childInvCount = getOwnInventoriesCount != null ? getOwnInventoriesCount(child) : 0;
                    if (childInvCount > 0)
                    {
                        ItemPrefabSpriteMeta childPMeta = childMeta.CachedSpriteMeta ??= GetOrCreateItemPrefabSpriteMeta(child.Prefab);
                        if (childPMeta.AllDecorativeSprites.Length > 0 &&
                            (childPMeta.HideWhenNotVisibleSprites.Length > 0 || childPMeta.HasHideWhenVisibleSprites))
                        {
                            hasDynamicNestedHide = true;
                        }
                        WalkOpenContainerChildren(child, ref hasDynamicNestedHide);
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static OpenContainerSpriteCache RebuildOpenContainerCache(Item rootItem, ItemUltraMeta meta)
    {
        scratchWatchedContainers.Clear();
        scratchOpenDynTargets.Clear();
        scratchVisitedOpenItems.Clear();

        bool hasDynamicNestedHide = false;
        WalkOpenContainerChildren(rootItem, ref hasDynamicNestedHide);

        OpenContainerSpriteCache oc = meta.OpenContCache ??= new OpenContainerSpriteCache();
        oc.Watches = scratchWatchedContainers.Count > 0
            ? scratchWatchedContainers.ToArray()
            : Array.Empty<WatchedContainer>();
        oc.DynTargets = scratchOpenDynTargets.Count > 0
            ? scratchOpenDynTargets.ToArray()
            : Array.Empty<DynItemEntry>();
        oc.UpgradeVer = mapEntityUpgradeVersion;
        oc.HasDynamicNestedHide = hasDynamicNestedHide;

        scratchWatchedContainers.Clear();
        scratchOpenDynTargets.Clear();
        scratchVisitedOpenItems.Clear();
        return oc;
    }

    private static void UpdateOpenContainerSpriteStates(Item item, ItemUltraMeta meta, float deltaTime)
    {
        if (meta.SpritesCurrentlyHidden) { return; }
        var getVer = getContainerContainedVersion;
        if (getVer == null)
        {
            UpdateItemContainedSpritesFallback(item, deltaTime);
            return;
        }

        OpenContainerSpriteCache? oc = meta.OpenContCache;
        WatchedContainer[]? watches = oc?.Watches;
        bool valid = oc != null && watches != null && oc.UpgradeVer == mapEntityUpgradeVersion;
        if (valid)
        {
            for (int w = 0; w < watches!.Length; w++)
            {
                ref WatchedContainer watch = ref watches[w];
                ItemContainer c = watch.Container;
                bool hideItems = c.HideItems;
                if (hideItems != watch.HideItems || (!hideItems && getVer(c) != watch.ContainedVer))
                {
                    valid = false;
                    break;
                }
            }
        }
        if (!valid)
        {
            oc = RebuildOpenContainerCache(item, meta);
        }

        if (oc!.HasDynamicNestedHide)
        {
            UpdateItemContainedSpritesFallback(item, deltaTime);
            return;
        }

        DynItemEntry[] targets = oc.DynTargets;
        for (int i = 0; i < targets.Length; i++)
        {
            ref DynItemEntry target = ref targets[i];
            if (!target.Item.Removed)
            {
                UpdateItemSelfSpriteStatesFast(target.Item, target.Meta, deltaTime);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RebuildSpriteCullBuckets(
        List<MapEntity> visible,
        int visVer,
        int visCount,
        double cullTime,
        int upgVer,
        bool fastItem,
        bool fastStruct)
    {
        dynSpriteItems.Clear();
        openContainerItems.Clear();
        dynSpriteStructs.Clear();
        fallbackSpriteItems.Clear();
        fallbackSpriteStructs.Clear();

        var cacheTbl = structSpriteCache;
        var getInvCount = getOwnInventoriesCount;
        var getInvAt = getOwnInventoryAt;

        for (int i = 0; i < visCount; i++)
        {
            MapEntity me = visible[i];
            if (me == null || me.Removed) { continue; }
            if (me is Item item)
            {
                if (!fastItem)
                {
                    fallbackSpriteItems.Add(item);
                    continue;
                }

                ItemUltraMeta meta = GetItemMeta(item);
                if (ClassifyItemSelfSprite(item, meta))
                {
                    dynSpriteItems.Add(new DynItemEntry { Item = item, Meta = meta });
                }

                int invCount = getInvCount != null ? getInvCount(item) : 0;
                if (invCount > 0)
                {
                    bool hasContainer = false;
                    for (int iv = 0; iv < invCount; iv++)
                    {
                        ItemInventory? inv = invCount == 1 ? item.OwnInventory : getInvAt!(item, iv);
                        if (inv?.Container != null)
                        {
                            hasContainer = true;
                            break;
                        }
                    }
                    if (hasContainer)
                    {
                        openContainerItems.Add(new DynItemEntry { Item = item, Meta = meta });
                    }
                }
            }
            else if (me is Structure st)
            {
                if (!fastStruct)
                {
                    fallbackSpriteStructs.Add(st);
                    continue;
                }

                StructurePrefabSpriteMeta pMeta = GetOrCreateStructPrefabSpriteMeta(st.Prefab);
                if (pMeta.Groups.Length == 0) { continue; }

                if (cacheTbl == null || !cacheTbl.TryGetValue(st, out StructureSpriteCache? cache))
                {
                    cache = BuildStructSpriteCache(st, pMeta);
                }
                if (cache.DynamicSlots.Length > 0)
                {
                    dynSpriteStructs.Add(new DynStructEntry { Structure = st, Cache = cache });
                }
            }
        }

        spriteCullSourceList = visible;
        spriteCullSourceVersion = visVer;
        spriteCullSourceCount = visCount;
        spriteCullSourceCullTime = cullTime;
        spriteCullUpgradeVer = upgVer;
        spriteCullFastItem = fastItem;
        spriteCullFastStruct = fastStruct;
        spriteCullBucketsValid = true;
    }

    private static void UpdateAllProjSpecificFast(float deltaTime)
    {
        bool fastItem = canFastItemSprites;
        bool fastStruct = canFastStructSprites || (canFastStructSpritesGameScreenOnly && ReferenceEquals(Screen.Selected, GameMain.GameScreen));
        List<MapEntity>? visible = SubVisibleEntities(null);
        if (visible == null)
        {
            List<MapEntity> allEntities = MapEntity.MapEntityList;
            int count = allEntities.Count;
            for (int i = 0; i < count; i++)
            {
                MapEntity me = allEntities[i];
                if (me is Item item)
                {
                    if (fastItem) { UpdateItemSpriteStatesFast(item, deltaTime); }
                    else { item.UpdateSpriteStates(deltaTime); }
                }
                else if (me is Structure structure)
                {
                    if (fastStruct) { UpdateStructureSpriteStatesFast(structure, deltaTime); }
                    else { structure.UpdateSpriteStates(deltaTime); }
                }
            }
            return;
        }

        double cullTime = SubPrevCullTime(null);
        int visVer = MapEntityListVersion(visible);
        int visCount = visible.Count;
        int upgVer = mapEntityUpgradeVersion;
        if (!spriteCullBucketsValid ||
            !ReferenceEquals(spriteCullSourceList, visible) ||
            spriteCullSourceVersion != visVer ||
            spriteCullSourceCount != visCount ||
            spriteCullSourceCullTime != cullTime ||
            spriteCullUpgradeVer != upgVer ||
            spriteCullFastItem != fastItem ||
            spriteCullFastStruct != fastStruct)
        {
            RebuildSpriteCullBuckets(visible, visVer, visCount, cullTime, upgVer, fastItem, fastStruct);
        }

        if (fastItem)
        {
            int dynItemCount = dynSpriteItems.Count;
            for (int i = 0; i < dynItemCount; i++)
            {
                DynItemEntry entry = dynSpriteItems[i];
                if (!entry.Item.Removed)
                {
                    UpdateItemSelfSpriteStatesFast(entry.Item, entry.Meta, deltaTime);
                }
            }

            int openContCount = openContainerItems.Count;
            for (int i = 0; i < openContCount; i++)
            {
                DynItemEntry entry = openContainerItems[i];
                if (!entry.Item.Removed)
                {
                    UpdateOpenContainerSpriteStates(entry.Item, entry.Meta, deltaTime);
                }
            }
        }
        else
        {
            int fbItemCount = fallbackSpriteItems.Count;
            for (int i = 0; i < fbItemCount; i++)
            {
                Item item = fallbackSpriteItems[i];
                if (!item.Removed)
                {
                    item.UpdateSpriteStates(deltaTime);
                }
            }
        }

        if (fastStruct)
        {
            int dynStructCount = dynSpriteStructs.Count;
            for (int i = 0; i < dynStructCount; i++)
            {
                DynStructEntry entry = dynSpriteStructs[i];
                if (!entry.Structure.Removed)
                {
                    UpdateStructureSpriteStatesWithCache(entry.Structure, entry.Cache, deltaTime);
                }
            }
        }
        else
        {
            int fbStructCount = fallbackSpriteStructs.Count;
            for (int i = 0; i < fbStructCount; i++)
            {
                Structure st = fallbackSpriteStructs[i];
                if (!st.Removed)
                {
                    st.UpdateSpriteStates(deltaTime);
                }
            }
        }
    }

    private static bool Pre_Item_UpdateSpriteStates(Item __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (itemPrefabSpriteCache == null || extractItemDecoSprites == null) { return true; }
        UpdateItemSpriteStatesFast(__instance, deltaTime);
        return false;
    }

    private static bool Pre_Structure_UpdateSpriteStates(Structure __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (structPrefabSpriteCache == null || extractStructDecoGroups == null) { return true; }
        UpdateStructureSpriteStatesFast(__instance, deltaTime);
        return false;
    }

    private static Func<ItemPrefab, DecorativeSprite[]>? BuildExtractItemDecoSprites()
    {
        MethodInfo? propGet = AccessTools.PropertyGetter(typeof(ItemPrefab), "DecorativeSprites");
        if (propGet == null) { return null; }
        Type immArrT = propGet.ReturnType;
        MethodInfo? mIsDef = AccessTools.PropertyGetter(immArrT, "IsDefault");
        MethodInfo? mLen = AccessTools.PropertyGetter(immArrT, "Length");
        MethodInfo? mGet = AccessTools.Method(immArrT, "get_Item", new[] { typeof(int) });
        if (mIsDef == null || mLen == null || mGet == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_ExtractItemDecoSprites",
            typeof(DecorativeSprite[]),
            new[] { typeof(ItemPrefab) },
            typeof(ItemPrefab),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locImm = il.DeclareLocal(immArrT);
        LocalBuilder locLen = il.DeclareLocal(typeof(int));
        LocalBuilder locArr = il.DeclareLocal(typeof(DecorativeSprite[]));
        LocalBuilder locI = il.DeclareLocal(typeof(int));
        Label lblEmpty = il.DefineLabel();
        Label lblCheck = il.DefineLabel();
        Label lblBody = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, propGet);
        il.Emit(OpCodes.Stloc, locImm);
        il.Emit(OpCodes.Ldloca, locImm);
        il.Emit(OpCodes.Call, mIsDef);
        il.Emit(OpCodes.Brtrue_S, lblEmpty);
        il.Emit(OpCodes.Ldloca, locImm);
        il.Emit(OpCodes.Call, mLen);
        il.Emit(OpCodes.Stloc, locLen);
        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble_S, lblEmpty);

        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Newarr, typeof(DecorativeSprite));
        il.Emit(OpCodes.Stloc, locArr);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locI);
        il.Emit(OpCodes.Br_S, lblCheck);

        il.MarkLabel(lblBody);
        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloca, locImm);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Call, mGet);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblCheck);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Blt_S, lblBody);

        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblEmpty);
        il.Emit(OpCodes.Call, typeof(Array).GetMethod(nameof(Array.Empty))!.MakeGenericMethod(typeof(DecorativeSprite)));
        il.Emit(OpCodes.Ret);

        return (Func<ItemPrefab, DecorativeSprite[]>)dm.CreateDelegate(typeof(Func<ItemPrefab, DecorativeSprite[]>));
    }

    private static Action<TPrefab, List<int>, List<DecorativeSprite[]>>? BuildExtractDecoGroupsGeneric<TPrefab>(
        MemberInfo groupsMember,
        string methodName)
    {
        Type dictT = groupsMember is PropertyInfo pi ? pi.PropertyType : ((FieldInfo)groupsMember).FieldType;
        MethodInfo? dictGetCount = AccessTools.PropertyGetter(dictT, "Count");
        MethodInfo? dictGetEnum = AccessTools.Method(dictT, "GetEnumerator", Type.EmptyTypes);
        if (dictGetCount == null || dictGetEnum == null) { return null; }

        Type enumT = dictGetEnum.ReturnType;
        MethodInfo? enumMoveNext = AccessTools.Method(enumT, "MoveNext", Type.EmptyTypes);
        MethodInfo? enumCurrent = AccessTools.PropertyGetter(enumT, "Current");
        MethodInfo? enumDispose = AccessTools.Method(enumT, "Dispose", Type.EmptyTypes);
        if (enumMoveNext == null || enumCurrent == null || enumDispose == null) { return null; }

        Type kvpT = enumCurrent.ReturnType;
        MethodInfo? kvpKey = AccessTools.PropertyGetter(kvpT, "Key");
        MethodInfo? kvpVal = AccessTools.PropertyGetter(kvpT, "Value");
        if (kvpKey == null || kvpVal == null) { return null; }

        Type immArrT = kvpVal.ReturnType;
        MethodInfo? immLen = AccessTools.PropertyGetter(immArrT, "Length");
        MethodInfo? immGet = AccessTools.Method(immArrT, "get_Item", new[] { typeof(int) });
        MethodInfo? addInt = AccessTools.Method(typeof(List<int>), nameof(List<int>.Add), new[] { typeof(int) });
        MethodInfo? addArr = AccessTools.Method(typeof(List<DecorativeSprite[]>), nameof(List<DecorativeSprite[]>.Add), new[] { typeof(DecorativeSprite[]) });
        if (immLen == null || immGet == null || addInt == null || addArr == null) { return null; }

        var dm = new DynamicMethod(
            methodName,
            typeof(void),
            new[] { typeof(TPrefab), typeof(List<int>), typeof(List<DecorativeSprite[]>) },
            typeof(TPrefab),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locDict = il.DeclareLocal(dictT);
        LocalBuilder locEnum = il.DeclareLocal(enumT);
        LocalBuilder locKvp = il.DeclareLocal(kvpT);
        LocalBuilder locImm = il.DeclareLocal(immArrT);
        LocalBuilder locLen = il.DeclareLocal(typeof(int));
        LocalBuilder locArr = il.DeclareLocal(typeof(DecorativeSprite[]));
        LocalBuilder locI = il.DeclareLocal(typeof(int));

        Label lblRet = il.DefineLabel();
        Label lblOuterCheck = il.DefineLabel();
        Label lblOuterBody = il.DefineLabel();
        Label lblInnerCheck = il.DefineLabel();
        Label lblInnerBody = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        if (groupsMember is PropertyInfo pInfo) { il.Emit(OpCodes.Callvirt, pInfo.GetGetMethod(true)!); }
        else { il.Emit(OpCodes.Ldfld, (FieldInfo)groupsMember); }
        il.Emit(OpCodes.Stloc, locDict);

        il.Emit(OpCodes.Ldloc, locDict);
        il.Emit(OpCodes.Brfalse, lblRet);
        il.Emit(OpCodes.Ldloc, locDict);
        il.Emit(OpCodes.Callvirt, dictGetCount);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble, lblRet);

        il.Emit(OpCodes.Ldloc, locDict);
        il.Emit(OpCodes.Callvirt, dictGetEnum);
        il.Emit(OpCodes.Stloc, locEnum);
        il.Emit(OpCodes.Br, lblOuterCheck);

        il.MarkLabel(lblOuterBody);
        il.Emit(OpCodes.Ldloca, locEnum);
        il.Emit(OpCodes.Call, enumCurrent);
        il.Emit(OpCodes.Stloc, locKvp);

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloca, locKvp);
        il.Emit(OpCodes.Call, kvpKey);
        il.Emit(OpCodes.Callvirt, addInt);

        il.Emit(OpCodes.Ldloca, locKvp);
        il.Emit(OpCodes.Call, kvpVal);
        il.Emit(OpCodes.Stloc, locImm);
        il.Emit(OpCodes.Ldloca, locImm);
        il.Emit(OpCodes.Call, immLen);
        il.Emit(OpCodes.Stloc, locLen);

        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Newarr, typeof(DecorativeSprite));
        il.Emit(OpCodes.Stloc, locArr);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locI);
        il.Emit(OpCodes.Br_S, lblInnerCheck);

        il.MarkLabel(lblInnerBody);
        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloca, locImm);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Call, immGet);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblInnerCheck);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Blt_S, lblInnerBody);

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Callvirt, addArr);

        il.MarkLabel(lblOuterCheck);
        il.Emit(OpCodes.Ldloca, locEnum);
        il.Emit(OpCodes.Call, enumMoveNext);
        il.Emit(OpCodes.Brtrue, lblOuterBody);

        il.Emit(OpCodes.Ldloca, locEnum);
        il.Emit(OpCodes.Call, enumDispose);

        il.MarkLabel(lblRet);
        il.Emit(OpCodes.Ret);

        return (Action<TPrefab, List<int>, List<DecorativeSprite[]>>)dm.CreateDelegate(
            typeof(Action<TPrefab, List<int>, List<DecorativeSprite[]>>));
    }

    private static Action<ItemPrefab, List<int>, List<DecorativeSprite[]>>? BuildExtractItemDecoGroups()
    {
        MemberInfo? m = (MemberInfo?)AccessTools.Property(typeof(ItemPrefab), "DecorativeSpriteGroups")
                        ?? AccessTools.Field(typeof(ItemPrefab), "DecorativeSpriteGroups");
        return m != null ? BuildExtractDecoGroupsGeneric<ItemPrefab>(m, "BaroTurbo_Sparse_ExtractItemDecoGroups") : null;
    }

    private static Action<StructurePrefab, List<int>, List<DecorativeSprite[]>>? BuildExtractStructDecoGroups()
    {
        MemberInfo? m = (MemberInfo?)AccessTools.Field(typeof(StructurePrefab), "DecorativeSpriteGroups")
                        ?? AccessTools.Property(typeof(StructurePrefab), "DecorativeSpriteGroups");
        return m != null ? BuildExtractDecoGroupsGeneric<StructurePrefab>(m, "BaroTurbo_Sparse_ExtractStructDecoGroups") : null;
    }

    private static Func<Item, Upgrade, DecorativeSprite[]>? BuildExtractUpgradeSprites()
    {
        MethodInfo? mGetUpg = AccessTools.Method(typeof(Item), "GetUpgradeSprites", new[] { typeof(Upgrade) });
        if (mGetUpg == null) { return null; }
        Type immArrT = mGetUpg.ReturnType;
        MethodInfo? mIsDef = AccessTools.PropertyGetter(immArrT, "IsDefault");
        MethodInfo? mLen = AccessTools.PropertyGetter(immArrT, "Length");
        MethodInfo? mGet = AccessTools.Method(immArrT, "get_Item", new[] { typeof(int) });
        if (mIsDef == null || mLen == null || mGet == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_ExtractUpgradeSprites",
            typeof(DecorativeSprite[]),
            new[] { typeof(Item), typeof(Upgrade) },
            typeof(Item),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locImm = il.DeclareLocal(immArrT);
        LocalBuilder locLen = il.DeclareLocal(typeof(int));
        LocalBuilder locArr = il.DeclareLocal(typeof(DecorativeSprite[]));
        LocalBuilder locI = il.DeclareLocal(typeof(int));
        Label lblEmpty = il.DefineLabel();
        Label lblCheck = il.DefineLabel();
        Label lblBody = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, mGetUpg);
        il.Emit(OpCodes.Stloc, locImm);
        il.Emit(OpCodes.Ldloca, locImm);
        il.Emit(OpCodes.Call, mIsDef);
        il.Emit(OpCodes.Brtrue_S, lblEmpty);
        il.Emit(OpCodes.Ldloca, locImm);
        il.Emit(OpCodes.Call, mLen);
        il.Emit(OpCodes.Stloc, locLen);
        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble_S, lblEmpty);

        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Newarr, typeof(DecorativeSprite));
        il.Emit(OpCodes.Stloc, locArr);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locI);
        il.Emit(OpCodes.Br_S, lblCheck);

        il.MarkLabel(lblBody);
        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloca, locImm);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Call, mGet);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblCheck);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Blt_S, lblBody);

        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblEmpty);
        il.Emit(OpCodes.Call, typeof(Array).GetMethod(nameof(Array.Empty))!.MakeGenericMethod(typeof(DecorativeSprite)));
        il.Emit(OpCodes.Ret);

        return (Func<Item, Upgrade, DecorativeSprite[]>)dm.CreateDelegate(typeof(Func<Item, Upgrade, DecorativeSprite[]>));
    }
}
#endif
