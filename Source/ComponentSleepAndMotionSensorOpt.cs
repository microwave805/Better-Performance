using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
#if CLIENT
using Barotrauma.Particles;
using Barotrauma.Sounds;
#endif
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class ComponentSleepAndMotionSensorOpt : ITurboModule
{
#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "loopingSoundChannel")]
    private static extern ref SoundChannel? IcLoopingSoundChannel(ItemComponent ic);

    private struct SoundTickSnapshot
    {
        public int Gen;
        public bool MidRoundSyncing;
        public bool BypassCull;
        public bool SpwEnabled;
        public object? SpwConfig;
        public float SpwLoopRangeMult;
        public bool SpwListenerOutside;
        public float SpwOutdoorMult;
        public float ListenerX;
        public float ListenerY;
    }

    private const double LoopingSoundRetryBackoffSeconds = 0.5;
    private const float SoundPosEpsSq = 1e-4f;
    private const float SoundGainEps = 1e-4f;
#endif

    private sealed class TargetIdTagCache
    {
        public readonly object RawSet;
        public readonly Identifier[] Identifiers;

        public TargetIdTagCache(object rawSet, Identifier[] identifiers)
        {
            RawSet = rawSet;
            Identifiers = identifiers;
        }
    }

    [Flags]
    private enum CharSnapFlags : byte
    {
        None = 0,
        Dead = 1,
        Pet = 2,
        HumanOrGroup = 4,
        SimplePhysics = 8,
        MaxVelReady = 16,
        HasActiveLimb = 32,
    }

    private struct CharSnap
    {
        public Character Char;
        public float WorldX;
        public float WorldY;
        public float MaxLimbVelSq;
        public CharSnapFlags Flags;
    }

    [Flags]
    internal enum MotionSensorFlags : byte
    {
        None = 0,
        DetectOwnMotion = 1 << 0,
        TriggerWalls = 1 << 1,
        TriggerSubs = 1 << 2,
        TriggerOutposts = 1 << 3,
        TriggerHumans = 1 << 4,
        TriggerPets = 1 << 5,
        TriggerMonsters = 1 << 6,
        IgnoreDead = 1 << 7,
    }

    private readonly struct MotionSensorScanState
    {
        public readonly float RangeX;
        public readonly float RangeY;
        public readonly Vector2 DetectOffset;
        public readonly float MinVelocity;
        public readonly HashSet<Identifier>? TargetChars;
        public readonly MotionSensorFlags Flags;

        public MotionSensorScanState(
            float rangeX,
            float rangeY,
            Vector2 detectOffset,
            float minVelocity,
            HashSet<Identifier>? targetChars,
            MotionSensorFlags flags)
        {
            RangeX = rangeX;
            RangeY = rangeY;
            DetectOffset = detectOffset;
            MinVelocity = minVelocity;
            TargetChars = targetChars;
            Flags = flags;
        }
    }

    private struct SimplePhysVelEntry
    {
        public Character? Owner;
        public Submarine? LastSub;
        public Vector2 LastColVel;
        public float MaxLimbVelSq;
        public bool HasActiveLimb;
        public bool WasSimple;
    }

    private delegate bool MsReadSignalDelegate(ItemComponent ms, out string? signalOut);
    private delegate bool MsStepTimerAndReadScanDelegate(ItemComponent ms, float deltaTime, ref MotionSensorScanState scan);
    private delegate bool MsStepAndReadAllDelegate(ItemComponent ms, float deltaTime, out string? signalOut, ref MotionSensorScanState scan);

#if CLIENT
    private sealed class SoundRetryState
    {
        public double NextLoopRetryTime;
    }

    internal sealed class OnActiveSoundMeta
    {
        public readonly float VanillaMaxRange;
        public readonly bool AllLooping;
        public readonly Sound?[] Sounds;
        public readonly float[] Ranges;
        public object? CachedSpwConfig;
        public float CachedSpwBaseMaxRange;

        public OnActiveSoundMeta(float vanillaMaxRange, bool allLooping, Sound?[] sounds, float[] ranges)
        {
            VanillaMaxRange = vanillaMaxRange;
            AllLooping = allLooping;
            Sounds = sounds;
            Ranges = ranges;
        }
    }

    private sealed class ItemLabelScrollCache
    {
        public GUITextBlock? LastTextBlock;
        public string? LastScrollingText;
        public int LastStartIdx = -1;
        public int LastDisplayCount = -1;
        public RichString? LastAppliedText;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "scrollable")]
    private static extern ref bool ItemLabelScrollable(ItemLabel label);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "needsScrolling")]
    private static extern ref bool ItemLabelNeedsScrolling(ItemLabel label);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "scrollingText")]
    private static extern ref string? ItemLabelScrollingText(ItemLabel label);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "scrollIndex")]
    private static extern ref int ItemLabelScrollIndex(ItemLabel label);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "scrollAmount")]
    private static extern ref float ItemLabelScrollAmount(ItemLabel label);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "charWidths")]
    private static extern ref float[]? ItemLabelCharWidths(ItemLabel label);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "scrollPadding")]
    private static extern ref float ItemLabelScrollPadding(ItemLabel label);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "textBlock")]
    private static extern ref GUITextBlock? ItemLabelTextBlock(ItemLabel label);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "force")]
    private static extern ref float ExplosionForce(Explosion explosion);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "applyFireEffects")]
    private static extern ref bool ExplosionApplyFireEffects(Explosion explosion);

    private static bool canDirectItemApplySE;
    private static bool canDirectItemApplySEs;
    private static bool canDirectItemCompApplySEs;

    private static MethodInfo? trackedItemApplySEMethod;
    private static MethodInfo? trackedItemApplySEsMethod;
    private static MethodInfo? trackedItemCompApplySEsMethod;
#if CLIENT
    private static MethodInfo? trackedPlaySoundMethod;
    private static MethodInfo? trackedUpdateSoundsMethod;
    private static MethodInfo? trackedSoundSetPosMethod;
    private static MethodInfo? trackedItemLabelScrollMethod;
    private static bool canFastClientPlaySound;
    private static bool canFastClientUpdateSounds;
    private static bool canFastSoundSetPosition;
    private static bool canFastItemLabelScroll;
#endif

    private static AccessTools.FieldRef<Item, float>? itemConditionRef;
    private static AccessTools.FieldRef<Item, List<ISerializableEntity>>? itemTargetsRef;
    private static AccessTools.FieldRef<Item, List<ISerializableEntity>>? itemAllPropertyObjectsRef;
    private static AccessTools.FieldRef<Item, Dictionary<ActionType, List<StatusEffect>>?>? itemStatusEffectListsRef;
    private static AccessTools.FieldRef<ItemComponent, Dictionary<ActionType, List<StatusEffect>>?>? icStatusEffectListsRef;

    private static AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]>? inventorySlotsRef;
    private static AccessTools.FieldRef<Inventory.ItemSlot, List<Item>>? itemSlotItemsRef;
    private static Func<Item, int>? getOwnInventoriesCount;
    private static Func<Item, int, ItemInventory>? getOwnInventoryAt;

    private static Func<StatusEffect, object?>? getTargetIdentifiers;
    private static Func<object, Identifier, bool>? targetIdSetContains;

    private static MsReadSignalDelegate? msReadSignal;
    private static MsStepTimerAndReadScanDelegate? msStepTimerAndReadScan;
    private static MsStepAndReadAllDelegate? msStepAndReadAll;
    private static Action<ItemComponent, bool>? msSetMotionDetected;

#if CLIENT
    private static AccessTools.FieldRef<ItemComponent, bool[]>? icHasSoundsOfTypeRef;
    private static AccessTools.FieldRef<ItemComponent, bool>? icShouldMuffleLoopingRef;
    private static AccessTools.FieldRef<ItemComponent, float>? icLastMuffleCheckTimeRef;
    private static AccessTools.FieldRef<ItemComponent, List<SoundChannel>>? icPlayingOneshotsRef;
    private static Func<ItemComponent, object?>? icGetLoopingSound;
    private static Action<ItemComponent, object?>? icSetLoopingSound;
    private static Func<object, RoundSound>? itemSoundGetRoundSound;
    private static Func<object, float>? itemSoundGetRange;
    private static Func<object, bool>? itemSoundGetLoop;
    private static Func<object, bool>? itemSoundGetOnlySameSub;
    private static Func<ItemComponent, ActionType, bool>? icIsManualSelectionMode;
    private static Func<ItemComponent, ActionType, object, bool>? icManualSoundIndexChanged;
    private static Func<ItemComponent, ActionType, Character?, object?>? icPickSoundOrPlayAll;
    private static FieldInfo? icSoundsField;
    private static AccessTools.FieldRef<SoundChannel, Vector3?>? scPositionRef;

    private static bool hasSpwOnPlaySound;
    private static bool canCullOnActiveSound;
    private static bool spwRangeBindingsReady;
    private static WeakReference<Assembly>? spwBoundAssembly;
    private static Func<bool>? spwGetIsUsingHydrophones;
    private static Func<Hull?>? spwGetListenerHull;
    private static Func<object?>? spwGetConfig;
    private static Func<object, bool>? spwConfigGetEnabled;
    private static Func<object, float>? spwConfigGetLoopRangeMult;
    private static Func<object, float>? spwConfigGetOutdoorMult;
    private static Func<Sound, float>? spwGetSoundRangeMult;
    private static ConditionalWeakTable<ItemComponent, OnActiveSoundMeta>? onActiveSoundMetaCache;
    private static SoundTickSnapshot soundTickSnap = new SoundTickSnapshot { Gen = -1 };
#endif

    private static SimplePhysVelEntry[] simplePhysVelByCharId = Array.Empty<SimplePhysVelEntry>();
    private static ConditionalWeakTable<object, TargetIdTagCache>? targetIdTagCache;
#if CLIENT
    private static ConditionalWeakTable<ItemComponent, SoundRetryState>? soundRetryCache;
    private static ConditionalWeakTable<ItemLabel, ItemLabelScrollCache>? itemLabelScrollCache;
#endif

    private static bool inMapUpdate;
    private static int mapUpdateGen;
    private static int charSnapGen = -1;
    private static int charSnapListCount = -1;
    private static CharSnap[] charSnapBuf = Array.Empty<CharSnap>();
    private static int charSnapCount;

    private static bool patched;
    private static int patchedCount;
    private static MethodInfo? trackedMotionSensorUpdate;

    internal static int PtDirtyEpoch;
    internal static long MotionSensorFastScans;
    internal static long MotionSensorBroadphaseSkips;
    internal static long DirectSignalBypasses;
    internal static long ItemApplySEFastHits;
    internal static long ItemCompApplySEsFastHits;
    internal static long ExplosionItemLoopSkips;
    internal static bool ExplosionTranspilerApplied;
#if CLIENT
    internal static long ClientSoundRetryThrottled;
    internal static long ClientSoundOpenAlSkips;
    internal static long ClientSoundRangeCulled;
    internal static long ItemLabelScrollCacheHits;
#endif

    public string Name => "ComponentSleepAndMotionSensorOpt";
    public int PatchedCount => patchedCount;

    public IEnumerable<MethodBase> GetExtraFingerprintedMethods()
    {
        if (trackedMotionSensorUpdate != null) { yield return trackedMotionSensorUpdate; }
    }

#if CLIENT
    private static void ClearSoundproofWallsRangeBindings()
    {
        spwRangeBindingsReady = false;
        spwBoundAssembly = null;
        spwGetIsUsingHydrophones = null;
        spwGetListenerHull = null;
        spwGetConfig = null;
        spwConfigGetEnabled = null;
        spwConfigGetLoopRangeMult = null;
        spwConfigGetOutdoorMult = null;
        spwGetSoundRangeMult = null;
        onActiveSoundMetaCache?.Clear();
        soundTickSnap = new SoundTickSnapshot { Gen = -1 };
    }

    private static void TryBindSoundproofWallsRange(Assembly? spwAsm)
    {
        ClearSoundproofWallsRangeBindings();
        if (spwAsm == null) { return; }
        try
        {
            Type? listenerT = spwAsm.GetType("SoundproofWalls.Listener", throwOnError: false);
            Type? configMgrT = spwAsm.GetType("SoundproofWalls.ConfigManager", throwOnError: false);
            Type? configT = spwAsm.GetType("SoundproofWalls.Config", throwOnError: false);
            Type? soundInfoMgrT = spwAsm.GetType("SoundproofWalls.SoundInfoManager", throwOnError: false);
            Type? soundInfoT = spwAsm.GetType("SoundproofWalls.SoundInfo", throwOnError: false);
            if (listenerT == null || configMgrT == null || configT == null || soundInfoMgrT == null || soundInfoT == null)
            {
                return;
            }

            FieldInfo? fHydro = AccessTools.Field(listenerT, "IsUsingHydrophones");
            FieldInfo? fHull = AccessTools.Field(listenerT, "CurrentHull");
            PropertyInfo? pConfig = AccessTools.Property(configMgrT, "Config");
            MethodInfo? mGetConfig = pConfig?.GetGetMethod(nonPublic: true);
            PropertyInfo? pEnabled = AccessTools.Property(configT, "Enabled");
            PropertyInfo? pLoopMult = AccessTools.Property(configT, "LoopingSoundRangeMultiplierMaster");
            PropertyInfo? pOutdoorMult = AccessTools.Property(configT, "OutdoorSoundRangeMultiplier");
            MethodInfo? mGetEnabled = pEnabled?.GetGetMethod(nonPublic: true);
            MethodInfo? mGetLoopMult = pLoopMult?.GetGetMethod(nonPublic: true);
            MethodInfo? mGetOutdoorMult = pOutdoorMult?.GetGetMethod(nonPublic: true);
            MethodInfo? mEnsureInfo = AccessTools.Method(soundInfoMgrT, "EnsureGetSoundInfo", new[] { typeof(Sound) });
            FieldInfo? fRangeMult = AccessTools.Field(soundInfoT, "RangeMult");

            if (fHydro == null || !fHydro.IsStatic || fHydro.FieldType != typeof(bool) ||
                fHull == null || !fHull.IsStatic || fHull.FieldType != typeof(Hull) ||
                mGetConfig == null || !mGetConfig.IsStatic ||
                mGetEnabled == null || mGetEnabled.ReturnType != typeof(bool) ||
                mGetLoopMult == null || mGetLoopMult.ReturnType != typeof(float) ||
                mGetOutdoorMult == null || mGetOutdoorMult.ReturnType != typeof(float) ||
                mEnsureInfo == null || !mEnsureInfo.IsStatic ||
                fRangeMult == null || fRangeMult.FieldType != typeof(float))
            {
                return;
            }

            spwGetIsUsingHydrophones = MakeStaticFieldGetter<bool>(listenerT, "IsUsingHydrophones");
            spwGetListenerHull = MakeStaticFieldGetter<Hull?>(listenerT, "CurrentHull");

            var dmCfg = new DynamicMethod("BaroTurbo_Spw_GetConfig", typeof(object), Type.EmptyTypes, configMgrT, skipVisibility: true);
            ILGenerator ilCfg = dmCfg.GetILGenerator();
            ilCfg.Emit(OpCodes.Call, mGetConfig);
            ilCfg.Emit(OpCodes.Ret);
            spwGetConfig = (Func<object?>)dmCfg.CreateDelegate(typeof(Func<object?>));

            var dmEn = new DynamicMethod("BaroTurbo_Spw_GetEnabled", typeof(bool), new[] { typeof(object) }, configT, skipVisibility: true);
            ILGenerator ilEn = dmEn.GetILGenerator();
            ilEn.Emit(OpCodes.Ldarg_0);
            ilEn.Emit(OpCodes.Castclass, configT);
            ilEn.Emit(OpCodes.Callvirt, mGetEnabled);
            ilEn.Emit(OpCodes.Ret);
            spwConfigGetEnabled = (Func<object, bool>)dmEn.CreateDelegate(typeof(Func<object, bool>));

            var dmLm = new DynamicMethod("BaroTurbo_Spw_GetLoopMult", typeof(float), new[] { typeof(object) }, configT, skipVisibility: true);
            ILGenerator ilLm = dmLm.GetILGenerator();
            ilLm.Emit(OpCodes.Ldarg_0);
            ilLm.Emit(OpCodes.Castclass, configT);
            ilLm.Emit(OpCodes.Callvirt, mGetLoopMult);
            ilLm.Emit(OpCodes.Ret);
            spwConfigGetLoopRangeMult = (Func<object, float>)dmLm.CreateDelegate(typeof(Func<object, float>));

            var dmOm = new DynamicMethod("BaroTurbo_Spw_GetOutdoorMult", typeof(float), new[] { typeof(object) }, configT, skipVisibility: true);
            ILGenerator ilOm = dmOm.GetILGenerator();
            ilOm.Emit(OpCodes.Ldarg_0);
            ilOm.Emit(OpCodes.Castclass, configT);
            ilOm.Emit(OpCodes.Callvirt, mGetOutdoorMult);
            ilOm.Emit(OpCodes.Ret);
            spwConfigGetOutdoorMult = (Func<object, float>)dmOm.CreateDelegate(typeof(Func<object, float>));

            var dmRm = new DynamicMethod("BaroTurbo_Spw_GetSoundRangeMult", typeof(float), new[] { typeof(Sound) }, soundInfoMgrT, skipVisibility: true);
            ILGenerator ilRm = dmRm.GetILGenerator();
            Label lblDef = ilRm.DefineLabel();
            ilRm.Emit(OpCodes.Ldarg_0);
            ilRm.Emit(OpCodes.Brfalse_S, lblDef);
            ilRm.Emit(OpCodes.Ldarg_0);
            ilRm.Emit(OpCodes.Call, mEnsureInfo);
            ilRm.Emit(OpCodes.Dup);
            Label lblPopDef = ilRm.DefineLabel();
            ilRm.Emit(OpCodes.Brfalse_S, lblPopDef);
            ilRm.Emit(OpCodes.Ldfld, fRangeMult);
            ilRm.Emit(OpCodes.Ret);
            ilRm.MarkLabel(lblPopDef);
            ilRm.Emit(OpCodes.Pop);
            ilRm.MarkLabel(lblDef);
            ilRm.Emit(OpCodes.Ldc_R4, 1.0f);
            ilRm.Emit(OpCodes.Ret);
            spwGetSoundRangeMult = (Func<Sound, float>)dmRm.CreateDelegate(typeof(Func<Sound, float>));

            bool ready =
                spwGetIsUsingHydrophones != null &&
                spwGetListenerHull != null &&
                spwGetConfig != null &&
                spwConfigGetEnabled != null &&
                spwConfigGetLoopRangeMult != null &&
                spwConfigGetOutdoorMult != null &&
                spwGetSoundRangeMult != null;
            if (ready)
            {
                spwBoundAssembly = new WeakReference<Assembly>(spwAsm);
                spwRangeBindingsReady = true;
            }
            else
            {
                ClearSoundproofWallsRangeBindings();
            }
        }
        catch (Exception ex)
        {
            ClearSoundproofWallsRangeBindings();
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (SPW range bind) failed: {ex.Message}");
        }
    }
#endif

    private static void RefreshExternalPatchMasks()
    {
        canDirectItemApplySE = trackedItemApplySEMethod != null &&
                               PatchSafety.HasOnlyKnownPatches(trackedItemApplySEMethod, PatchAllow.LuaCs) &&
                               itemTargetsRef != null &&
                               itemAllPropertyObjectsRef != null &&
                               itemConditionRef != null &&
                               getOwnInventoriesCount != null &&
                               getOwnInventoryAt != null &&
                               inventorySlotsRef != null &&
                               itemSlotItemsRef != null &&
                               getTargetIdentifiers != null &&
                               targetIdSetContains != null &&
                               targetIdTagCache != null;

        canDirectItemApplySEs = canDirectItemApplySE &&
                                trackedItemApplySEsMethod != null &&
                                PatchSafety.HasOnlyKnownPatches(trackedItemApplySEsMethod, PatchAllow.LuaCs) &&
                                itemStatusEffectListsRef != null;

        canDirectItemCompApplySEs = trackedItemCompApplySEsMethod != null &&
                                    PatchSafety.HasOnlyKnownPatches(trackedItemCompApplySEsMethod, PatchAllow.LuaCs) &&
                                    icStatusEffectListsRef != null &&
                                    itemConditionRef != null;
#if CLIENT
        canFastClientPlaySound = PatchSafety.HasOnlyKnownPatches(
            trackedPlaySoundMethod,
            PatchAllow.LuaCs | PatchAllow.SoundproofWalls,
            out bool spwPlay,
            out Assembly? spwAsm);
        canFastClientUpdateSounds = PatchSafety.HasOnlyKnownPatches(
            trackedUpdateSoundsMethod,
            PatchAllow.LuaCs | PatchAllow.SoundproofWalls);
        hasSpwOnPlaySound = spwPlay;
        bool spwSameAsm = spwBoundAssembly != null &&
                          spwBoundAssembly.TryGetTarget(out Assembly? boundAsm) &&
                          ReferenceEquals(boundAsm, spwAsm);
        if (!spwPlay || !spwSameAsm)
        {
            ClearSoundproofWallsRangeBindings();
            if (spwPlay && spwAsm != null)
            {
                TryBindSoundproofWallsRange(spwAsm);
            }
        }
        bool noLuaOrUnknownOnPlay = PatchSafety.HasOnlyKnownPatches(trackedPlaySoundMethod, PatchAllow.SoundproofWalls);
        canCullOnActiveSound =
            noLuaOrUnknownOnPlay &&
            icGetLoopingSound != null &&
            icSoundsField != null &&
            itemSoundGetRoundSound != null &&
            itemSoundGetRange != null &&
            itemSoundGetLoop != null &&
            onActiveSoundMetaCache != null &&
            (!spwPlay || spwRangeBindingsReady);
        canFastSoundSetPosition = PatchSafety.HasOnlyKnownPatches(trackedSoundSetPosMethod, PatchAllow.LuaCs);
        canFastItemLabelScroll = PatchSafety.HasOnlyKnownPatches(trackedItemLabelScrollMethod, PatchAllow.LuaCs);
#endif
    }

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;

        simplePhysVelByCharId = new SimplePhysVelEntry[512];
        targetIdTagCache = new ConditionalWeakTable<object, TargetIdTagCache>();
#if CLIENT
        soundRetryCache = new ConditionalWeakTable<ItemComponent, SoundRetryState>();
        itemLabelScrollCache = new ConditionalWeakTable<ItemLabel, ItemLabelScrollCache>();
        onActiveSoundMetaCache = new ConditionalWeakTable<ItemComponent, OnActiveSoundMeta>();
        hasSpwOnPlaySound = false;
        canCullOnActiveSound = false;
        ClearSoundproofWallsRangeBindings();
#endif
        inMapUpdate = false;
        mapUpdateGen = 0;
        charSnapGen = -1;
        charSnapListCount = -1;
        charSnapCount = 0;

        try
        {
            inventorySlotsRef = AccessTools.FieldRefAccess<Inventory, Inventory.ItemSlot[]>("slots");
            itemSlotItemsRef = AccessTools.FieldRefAccess<Inventory.ItemSlot, List<Item>>("items");
            FieldInfo? ownInvField = AccessTools.Field(typeof(Item), nameof(Item.OwnInventories));
            if (ownInvField != null)
            {
                getOwnInventoriesCount = BuildGetOwnInventoriesCount(ownInvField);
                getOwnInventoryAt = BuildGetOwnInventoryAt(ownInvField);
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt shared bind failed: {ex.Message}");
            OnUnpatched();
            return;
        }

        try
        {
            MethodInfo? mMapUpdateAll = AccessTools.Method(typeof(MapEntity), nameof(MapEntity.UpdateAll), new[] { typeof(float), typeof(Camera) });
            if (mMapUpdateAll != null)
            {
                harmony.Patch(
                    mMapUpdateAll,
                    prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_MapEntity_UpdateAll)) { priority = Priority.First },
                    finalizer: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Fin_MapEntity_UpdateAll)));
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (MapEntity.UpdateAll) bind failed: {ex.Message}");
        }

        try
        {
            Type? motionSensorType = AccessTools.TypeByName("Barotrauma.Items.Components.MotionSensor");
            if (motionSensorType != null)
            {
                trackedMotionSensorUpdate = AccessTools.Method(motionSensorType, nameof(ItemComponent.Update), new[] { typeof(float), typeof(Camera) });
                BindMotionSensorDelegates(motionSensorType);
                msSetMotionDetected = MakeFieldSetter<ItemComponent, bool>(motionSensorType, "<MotionDetected>k__BackingField");
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (MotionSensor) bind failed: {ex.Message}");
        }

        try
        {
            itemTargetsRef = AccessTools.FieldRefAccess<Item, List<ISerializableEntity>>("targets");
            itemAllPropertyObjectsRef = AccessTools.FieldRefAccess<Item, List<ISerializableEntity>>("allPropertyObjects");
            itemConditionRef = AccessTools.FieldRefAccess<Item, float>("condition");
            itemStatusEffectListsRef = AccessTools.FieldRefAccess<Item, Dictionary<ActionType, List<StatusEffect>>?>("statusEffectLists");
            icStatusEffectListsRef = AccessTools.FieldRefAccess<ItemComponent, Dictionary<ActionType, List<StatusEffect>>?>("statusEffectLists");
            PropertyInfo? targetIdsProp = AccessTools.Property(typeof(StatusEffect), nameof(StatusEffect.TargetIdentifiers));
            MethodInfo? targetIdsGetter = targetIdsProp?.GetGetMethod(nonPublic: true);
            if (targetIdsProp != null && targetIdsGetter != null)
            {
                getTargetIdentifiers = BuildGetTargetIdentifiers(targetIdsGetter);
                targetIdSetContains = BuildImmutableHashSetContains(targetIdsProp.PropertyType, typeof(StatusEffect), "BaroTurbo_ItemSE_TargetIdsContains");
            }

            MethodInfo? mItemApplySE = AccessTools.Method(
                typeof(Item),
                nameof(Item.ApplyStatusEffect),
                new[]
                {
                    typeof(StatusEffect), typeof(ActionType), typeof(float), typeof(Character),
                    typeof(Limb), typeof(Entity), typeof(bool), typeof(bool), typeof(Vector2?)
                });
            trackedItemApplySEMethod = mItemApplySE;

            trackedItemApplySEsMethod = AccessTools.Method(
                typeof(Item),
                nameof(Item.ApplyStatusEffects),
                new[]
                {
                    typeof(ActionType), typeof(float), typeof(Character),
                    typeof(Limb), typeof(Entity), typeof(bool), typeof(Vector2?)
                });

            if (mItemApplySE != null && itemTargetsRef != null && itemAllPropertyObjectsRef != null &&
                itemConditionRef != null && getOwnInventoriesCount != null && getOwnInventoryAt != null &&
                inventorySlotsRef != null && itemSlotItemsRef != null &&
                getTargetIdentifiers != null && targetIdSetContains != null)
            {
                harmony.Patch(mItemApplySE, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_Item_ApplyStatusEffect)) { priority = Priority.Last });
                count++;
            }

            MethodInfo? mItemCompApplySEs = AccessTools.Method(
                typeof(ItemComponent),
                nameof(ItemComponent.ApplyStatusEffects),
                new[]
                {
                    typeof(ActionType), typeof(float), typeof(Character), typeof(Limb),
                    typeof(Entity), typeof(Character), typeof(Vector2?), typeof(float)
                });
            trackedItemCompApplySEsMethod = mItemCompApplySEs;

            if (mItemCompApplySEs != null &&
                PatchSafety.HasOnlyKnownPatches(mItemCompApplySEs, PatchAllow.LuaCs) &&
                icStatusEffectListsRef != null &&
                itemConditionRef != null)
            {
                harmony.Patch(mItemCompApplySEs, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_ItemComponent_ApplyStatusEffects)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Item.ApplyStatusEffect) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mSetAllDirty = AccessTools.Method(typeof(PowerTransfer), nameof(PowerTransfer.SetAllConnectionsDirty), Type.EmptyTypes);
            MethodInfo? mSetOneDirty = AccessTools.Method(typeof(PowerTransfer), nameof(PowerTransfer.SetConnectionDirty), new[] { typeof(Connection) });
            if (mSetAllDirty != null)
            {
                harmony.Patch(mSetAllDirty, postfix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Post_PowerTransfer_MarkDirty)));
                count++;
            }
            if (mSetOneDirty != null)
            {
                harmony.Patch(mSetOneDirty, postfix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Post_PowerTransfer_MarkDirty)));
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (PowerTransfer) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mNonBroken = AccessTools.PropertyGetter(typeof(ItemContainer), nameof(ItemContainer.ContainedNonBrokenItemCount));
            if (mNonBroken != null && inventorySlotsRef != null && itemSlotItemsRef != null)
            {
                harmony.Patch(mNonBroken, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_ItemContainer_ContainedNonBrokenItemCount)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (ContainedNonBrokenItemCount) bind failed: {ex.Message}");
        }

#if SERVER
        try
        {
            MethodInfo? mHullUpdProj = AccessTools.Method(typeof(Hull), "UpdateProjSpecific", new[] { typeof(float), typeof(Camera) });
            if (mHullUpdProj != null)
            {
                harmony.Patch(mHullUpdProj, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_Hull_UpdateProjSpecific)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Hull.UpdateProjSpecific) bind failed: {ex.Message}");
        }
#endif

#if CLIENT
        try
        {
            icHasSoundsOfTypeRef = AccessTools.FieldRefAccess<ItemComponent, bool[]>("hasSoundsOfType");
            icShouldMuffleLoopingRef = AccessTools.FieldRefAccess<ItemComponent, bool>("shouldMuffleLooping");
            icLastMuffleCheckTimeRef = AccessTools.FieldRefAccess<ItemComponent, float>("lastMuffleCheckTime");
            icPlayingOneshotsRef = AccessTools.FieldRefAccess<ItemComponent, List<SoundChannel>>("playingOneshotSoundChannels");

            FieldInfo? fLoopSound = AccessTools.Field(typeof(ItemComponent), "loopingSound");
            FieldInfo? fSounds = AccessTools.Field(typeof(ItemComponent), "sounds");
            FieldInfo? fSelModes = AccessTools.Field(typeof(ItemComponent), "soundSelectionModes");
            Type? itemSoundType = fLoopSound?.FieldType;
            if (fLoopSound != null && fSounds != null && fSelModes != null && itemSoundType != null)
            {
                icGetLoopingSound = MakeFieldGetter<ItemComponent, object?>(typeof(ItemComponent), "loopingSound");
                icSetLoopingSound = MakeFieldSetter<ItemComponent, object?>(typeof(ItemComponent), "loopingSound");
                itemSoundGetRoundSound = MakeFieldGetter<object, RoundSound>(itemSoundType, "RoundSound");
                itemSoundGetRange = BuildItemSoundGetRange(itemSoundType);
                itemSoundGetLoop = MakeFieldGetter<object, bool>(itemSoundType, "Loop");
                itemSoundGetOnlySameSub = MakeFieldGetter<object, bool>(itemSoundType, "OnlyPlayInSameSub");
                icIsManualSelectionMode = BuildIsManualSelectionMode(fSelModes);
                icManualSoundIndexChanged = BuildManualSoundIndexChanged(fSounds, itemSoundType);
                icPickSoundOrPlayAll = BuildPickSoundOrPlayAll(fSounds, fSelModes, itemSoundType);
                icSoundsField = fSounds;

                MethodInfo? mPlaySound = AccessTools.Method(typeof(ItemComponent), nameof(ItemComponent.PlaySound), new[] { typeof(ActionType), typeof(Character) });
                if (mPlaySound != null && icGetLoopingSound != null && icSetLoopingSound != null &&
                    itemSoundGetRoundSound != null && itemSoundGetRange != null && itemSoundGetLoop != null &&
                    itemSoundGetOnlySameSub != null && icIsManualSelectionMode != null &&
                    icManualSoundIndexChanged != null && icPickSoundOrPlayAll != null)
                {
                    trackedPlaySoundMethod = mPlaySound;
                    harmony.Patch(mPlaySound, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_ItemComponent_PlaySound)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mUpdateSounds = AccessTools.Method(typeof(ItemComponent), nameof(ItemComponent.UpdateSounds), Type.EmptyTypes);
                if (mUpdateSounds != null && icGetLoopingSound != null && itemSoundGetRoundSound != null && itemSoundGetRange != null)
                {
                    trackedUpdateSoundsMethod = mUpdateSounds;
                    harmony.Patch(mUpdateSounds, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_ItemComponent_UpdateSounds)) { priority = Priority.Last });
                    count++;
                }
            }

            scPositionRef = AccessTools.FieldRefAccess<SoundChannel, Vector3?>("position");
            MethodInfo? mScSetPos = AccessTools.PropertySetter(typeof(SoundChannel), nameof(SoundChannel.Position));
            if (mScSetPos != null && scPositionRef != null)
            {
                trackedSoundSetPosMethod = mScSetPos;
                harmony.Patch(mScSetPos, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_SoundChannel_SetPosition)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Client Sound) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mLabelScroll = AccessTools.Method(typeof(ItemLabel), "UpdateScrollingText", Type.EmptyTypes);
            if (mLabelScroll != null)
            {
                trackedItemLabelScrollMethod = mLabelScroll;
                harmony.Patch(mLabelScroll, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_ItemLabel_UpdateScrollingText)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (ItemLabel) bind failed: {ex.Message}");
        }
#endif

        try
        {
            MethodInfo? mExplode = AccessTools.Method(typeof(Explosion), nameof(Explosion.Explode), new[] { typeof(Vector2), typeof(Entity), typeof(Character) });
            if (mExplode != null)
            {
                harmony.Patch(mExplode, transpiler: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Transpile_Explosion_Explode)));
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Explosion.Explode) bind failed: {ex.Message}");
        }

        RefreshExternalPatchMasks();

        patchedCount = count;
        patched = count > 0;
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        PtDirtyEpoch = 0;
        canDirectItemApplySE = false;
        canDirectItemApplySEs = false;
        canDirectItemCompApplySEs = false;
        trackedItemApplySEMethod = null;
        trackedItemApplySEsMethod = null;
        trackedItemCompApplySEsMethod = null;
        trackedMotionSensorUpdate = null;
        ExplosionTranspilerApplied = false;
#if CLIENT
        canFastClientPlaySound = false;
        canFastClientUpdateSounds = false;
        canFastSoundSetPosition = false;
        canFastItemLabelScroll = false;
        hasSpwOnPlaySound = false;
        canCullOnActiveSound = false;
        ClearSoundproofWallsRangeBindings();
        icSoundsField = null;
        trackedPlaySoundMethod = null;
        trackedUpdateSoundsMethod = null;
        trackedSoundSetPosMethod = null;
        trackedItemLabelScrollMethod = null;
#endif

        inMapUpdate = false;
        mapUpdateGen = 0;
        charSnapGen = -1;
        charSnapListCount = -1;
        if (charSnapBuf.Length > 0) { Array.Clear(charSnapBuf, 0, charSnapBuf.Length); }
        charSnapBuf = Array.Empty<CharSnap>();
        charSnapCount = 0;
        if (simplePhysVelByCharId.Length > 0) { Array.Clear(simplePhysVelByCharId, 0, simplePhysVelByCharId.Length); }
        simplePhysVelByCharId = Array.Empty<SimplePhysVelEntry>();

        targetIdTagCache?.Clear(); targetIdTagCache = null;
#if CLIENT
        soundRetryCache?.Clear(); soundRetryCache = null;
        itemLabelScrollCache?.Clear(); itemLabelScrollCache = null;
        onActiveSoundMetaCache?.Clear(); onActiveSoundMetaCache = null;
#endif

        itemConditionRef = null;
        itemTargetsRef = null;
        itemAllPropertyObjectsRef = null;
        itemStatusEffectListsRef = null;
        icStatusEffectListsRef = null;

        inventorySlotsRef = null;
        itemSlotItemsRef = null;
        getOwnInventoriesCount = null;
        getOwnInventoryAt = null;
        getTargetIdentifiers = null;
        targetIdSetContains = null;

        msReadSignal = null;
        msStepTimerAndReadScan = null;
        msStepAndReadAll = null;
        msSetMotionDetected = null;

#if CLIENT
        icHasSoundsOfTypeRef = null;
        icShouldMuffleLoopingRef = null;
        icLastMuffleCheckTimeRef = null;
        icPlayingOneshotsRef = null;
        icGetLoopingSound = null;
        icSetLoopingSound = null;
        itemSoundGetRoundSound = null;
        itemSoundGetRange = null;
        itemSoundGetLoop = null;
        itemSoundGetOnlySameSub = null;
        icIsManualSelectionMode = null;
        icManualSoundIndexChanged = null;
        icPickSoundOrPlayAll = null;
        scPositionRef = null;
#endif
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref MotionSensorFastScans, 0);
        Interlocked.Exchange(ref MotionSensorBroadphaseSkips, 0);
        Interlocked.Exchange(ref DirectSignalBypasses, 0);
        Interlocked.Exchange(ref ItemApplySEFastHits, 0);
        Interlocked.Exchange(ref ItemCompApplySEsFastHits, 0);
        Interlocked.Exchange(ref ExplosionItemLoopSkips, 0);
#if CLIENT
        Interlocked.Exchange(ref ClientSoundRetryThrottled, 0);
        Interlocked.Exchange(ref ClientSoundOpenAlSkips, 0);
        Interlocked.Exchange(ref ClientSoundRangeCulled, 0);
        Interlocked.Exchange(ref ItemLabelScrollCacheHits, 0);
#endif
    }

    public void OnRoundBoundary()
    {
        PtDirtyEpoch = 0;
        inMapUpdate = false;
        charSnapGen = -1;
        charSnapListCount = -1;
        if (charSnapCount > 0) { Array.Clear(charSnapBuf, 0, charSnapCount); }
        charSnapCount = 0;
        if (simplePhysVelByCharId.Length > 0) { Array.Clear(simplePhysVelByCharId, 0, simplePhysVelByCharId.Length); }

        targetIdTagCache?.Clear();
#if CLIENT
        soundRetryCache?.Clear();
        itemLabelScrollCache?.Clear();
        onActiveSoundMetaCache?.Clear();
        soundTickSnap = new SoundTickSnapshot { Gen = -1 };
#endif
        if (patched) { RefreshExternalPatchMasks(); }
    }

    public string GetSummary() =>
#if CLIENT
        $"ms={MotionSensorFastScans:N0} (skip={MotionSensorBroadphaseSkips:N0}), directSig={DirectSignalBypasses:N0}, itemSE={ItemApplySEFastHits:N0}, compSE={ItemCompApplySEsFastHits:N0}, label={ItemLabelScrollCacheHits:N0}, sndCull={ClientSoundRangeCulled:N0}, explSkip={ExplosionItemLoopSkips:N0}";
#else
        $"ms={MotionSensorFastScans:N0} (skip={MotionSensorBroadphaseSkips:N0}), directSig={DirectSignalBypasses:N0}, itemSE={ItemApplySEFastHits:N0}, compSE={ItemCompApplySEsFastHits:N0}, explSkip={ExplosionItemLoopSkips:N0}";
#endif

    private static void Pre_MapEntity_UpdateAll()
    {
        inMapUpdate = true;
        mapUpdateGen++;
    }

    private static void Fin_MapEntity_UpdateAll()
    {
        inMapUpdate = false;
    }

    private static void EnsureCharSnapForCurrentTick()
    {
        var list = Character.CharacterList;
        int listCount = list.Count;
        if (charSnapGen == mapUpdateGen && charSnapListCount == listCount)
        {
            return;
        }

        if (charSnapBuf.Length < listCount)
        {
            charSnapBuf = new CharSnap[Math.Max(listCount, 64)];
        }

        double spawnCutoff = Timing.TotalTime - 1.0;
        int n = 0;
        for (int i = 0; i < listCount; i++)
        {
            Character c = list[i];
            if (c.SpawnTime > spawnCutoff) { continue; }
            Vector2 wp = c.WorldPosition;
            CharSnapFlags flags = CharSnapFlags.None;
            if (c.IsDead) { flags |= CharSnapFlags.Dead; }
            if (c.IsPet) { flags |= CharSnapFlags.Pet; }
            else if (c.IsHuman || CharacterParams.CompareGroup(c.Group, CharacterPrefab.HumanGroup)) { flags |= CharSnapFlags.HumanOrGroup; }
            float maxVelSq = -1.0f;
            AnimController? anim = c.AnimController;
            if (anim != null && anim.SimplePhysicsEnabled)
            {
                flags |= CharSnapFlags.SimplePhysics;
                int cid = c.ID;
                if (!c.InWater && c.Submarine != null && (uint)cid < (uint)simplePhysVelByCharId.Length)
                {
                    ref SimplePhysVelEntry sv = ref simplePhysVelByCharId[cid];
                    PhysicsBody? col = anim.Collider;
                    Vector2 colVel = col != null ? col.LinearVelocity : Vector2.Zero;
                    if (ReferenceEquals(sv.Owner, c) && sv.WasSimple && ReferenceEquals(sv.LastSub, c.Submarine) &&
                        sv.LastColVel == colVel && sv.MaxLimbVelSq >= 0.0f)
                    {
                        maxVelSq = sv.MaxLimbVelSq;
                        flags |= CharSnapFlags.MaxVelReady | (sv.HasActiveLimb ? CharSnapFlags.HasActiveLimb : CharSnapFlags.None);
                    }
                    else
                    {
                        sv.Owner = c;
                        sv.LastSub = c.Submarine;
                        sv.LastColVel = colVel;
                        sv.MaxLimbVelSq = -1.0f;
                        sv.HasActiveLimb = false;
                        sv.WasSimple = true;
                    }
                }
                else if ((uint)cid < (uint)simplePhysVelByCharId.Length && ReferenceEquals(simplePhysVelByCharId[cid].Owner, c))
                {
                    simplePhysVelByCharId[cid].WasSimple = false;
                }
            }
            else
            {
                int cid = c.ID;
                if ((uint)cid < (uint)simplePhysVelByCharId.Length && ReferenceEquals(simplePhysVelByCharId[cid].Owner, c))
                {
                    simplePhysVelByCharId[cid].WasSimple = false;
                }
            }

            charSnapBuf[n++] = new CharSnap
            {
                Char = c,
                WorldX = wp.X,
                WorldY = wp.Y,
                MaxLimbVelSq = maxVelSq,
                Flags = flags
            };
        }

        if (n < charSnapCount)
        {
            Array.Clear(charSnapBuf, n, charSnapCount - n);
        }
        charSnapCount = n;

        for (int i = 1; i < n; i++)
        {
            CharSnap key = charSnapBuf[i];
            float kx = key.WorldX;
            int j = i - 1;
            while (j >= 0 && charSnapBuf[j].WorldX > kx)
            {
                charSnapBuf[j + 1] = charSnapBuf[j];
                j--;
            }
            charSnapBuf[j + 1] = key;
        }

        charSnapGen = mapUpdateGen;
        charSnapListCount = listCount;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MatchesTargetCharacters(Character character, HashSet<Identifier>? targetChars)
    {
        if (targetChars == null || targetChars.Count == 0) { return true; }
        foreach (Identifier target in targetChars)
        {
            if (character.MatchesSpeciesNameOrGroup(target) || character.Params.HasTag(target))
            {
                return true;
            }
        }
        return false;
    }

    private static void UpdateMotionSensorCore(
        ItemComponent ms,
        Item item,
        Connection? stateOutConn,
        bool hasOnUse,
        float deltaTime)
    {
        bool needSig = MapEntitySparseLoopOpt.NeedsSignalOutput(item, stateOutConn);

        if (needSig && !hasOnUse && msStepAndReadAll != null)
        {
            Unsafe.SkipInit(out MotionSensorScanState scanAll);
            bool needScan = msStepAndReadAll(ms, deltaTime, out string? sigAll, ref scanAll);
            if (!string.IsNullOrEmpty(sigAll))
            {
                MapEntitySparseLoopOpt.SendSignalCached(item, stateOutConn, sigAll, stepsTaken: 1);
            }
            if (needScan)
            {
                UpdateMotionSensorScanBody(ms, item, ref scanAll);
            }
            return;
        }

        if (needSig || hasOnUse)
        {
            bool motionDetected = msReadSignal!(ms, out string? signalOut);
            if (needSig && !string.IsNullOrEmpty(signalOut))
            {
                MapEntitySparseLoopOpt.SendSignalCached(item, stateOutConn, signalOut, stepsTaken: 1);
            }
            if (motionDetected && hasOnUse)
            {
                ApplyItemComponentStatusEffectsDirect(ms, ActionType.OnUse, deltaTime);
            }
        }

        Unsafe.SkipInit(out MotionSensorScanState scan);
        if (msStepTimerAndReadScan!(ms, deltaTime, ref scan))
        {
            UpdateMotionSensorScanBody(ms, item, ref scan);
        }
    }

    internal static void UpdateMotionSensorFromUltraFast(
        ItemComponent ms,
        Item item,
        Connection? stateOutConn,
        bool hasOnUseSE,
        float deltaTime,
        Camera cam)
    {
        if (msSetMotionDetected == null || msStepTimerAndReadScan == null ||
            (!hasOnUseSE && msStepAndReadAll == null) ||
            (hasOnUseSE && msReadSignal == null))
        {
            ms.Update(deltaTime, cam);
            return;
        }
        UpdateMotionSensorCore(ms, item, stateOutConn, hasOnUseSE, deltaTime);
    }

    private static void UpdateMotionSensorScanBody(ItemComponent ms, Item item, ref MotionSensorScanState scan)
    {
        MotionSensorFastScans++;

        float minVel = scan.MinVelocity;
        MotionSensorFlags msFlags = scan.Flags;
        if (item.body != null && item.body.Enabled && (msFlags & MotionSensorFlags.DetectOwnMotion) != 0)
        {
            Vector2 vel = item.body.LinearVelocity;
            if (Math.Abs(vel.X) > minVel || Math.Abs(vel.Y) > minVel)
            {
                msSetMotionDetected!(ms, true);
                return;
            }
        }

        float rangeX = scan.RangeX;
        float rangeY = scan.RangeY;
        Vector2 offset = scan.DetectOffset;
        if (item.FlippedX) { offset.X = -offset.X; }
        if (item.FlippedY) { offset.Y = -offset.Y; }
        Vector2 detectPos = item.WorldPosition + offset;
        Rectangle detectRect = new Rectangle((int)(detectPos.X - rangeX), (int)(detectPos.Y - rangeY), (int)(rangeX * 2), (int)(rangeY * 2));
        float broadRangeX = Math.Max(rangeX * 2, 500);
        float broadRangeY = Math.Max(rangeY * 2, 500);

        bool triggerWalls = (msFlags & MotionSensorFlags.TriggerWalls) != 0;
        bool triggerSubs = (msFlags & MotionSensorFlags.TriggerSubs) != 0;
        bool triggerOutposts = (msFlags & MotionSensorFlags.TriggerOutposts) != 0;

        if (item.CurrentHull == null && item.Submarine != null &&
            (triggerWalls || triggerSubs || triggerOutposts))
        {
            if (Level.Loaded != null && (Math.Abs(item.Submarine.Velocity.X) > minVel || Math.Abs(item.Submarine.Velocity.Y) > minVel))
            {
                var cells = Level.Loaded.GetCells(item.WorldPosition, 1);
                for (int ci = 0; ci < cells.Count; ci++)
                {
                    var cell = cells[ci];
                    if (cell.IsPointInside(item.WorldPosition))
                    {
                        msSetMotionDetected!(ms, true);
                        return;
                    }
                    var edges = cell.Edges;
                    Vector2 rTL = new Vector2(detectRect.X, detectRect.Y);
                    Vector2 rTR = new Vector2(detectRect.Right, detectRect.Y);
                    Vector2 rBL = new Vector2(detectRect.X, detectRect.Bottom);
                    Vector2 rBR = new Vector2(detectRect.Right, detectRect.Bottom);
                    for (int ei = 0; ei < edges.Count; ei++)
                    {
                        var edge = edges[ei];
                        Vector2 e1 = edge.Point1 + cell.Translation;
                        Vector2 e2 = edge.Point2 + cell.Translation;
                        if (MathUtils.LineSegmentsIntersect(e1, e2, rTL, rTR) ||
                            MathUtils.LineSegmentsIntersect(e1, e2, rBL, rBR) ||
                            MathUtils.LineSegmentsIntersect(e1, e2, rTL, rBL) ||
                            MathUtils.LineSegmentsIntersect(e1, e2, rTR, rBR))
                        {
                            msSetMotionDetected!(ms, true);
                            return;
                        }
                    }
                }
            }

            var loadedSubs = Submarine.Loaded;
            for (int si = 0; si < loadedSubs.Count; si++)
            {
                Submarine sub = loadedSubs[si];
                if (sub == item.Submarine) { continue; }
                if (!triggerWalls)
                {
                    if (!triggerOutposts && sub.Info.IsOutpost) { continue; }
                    if (!triggerSubs && sub.Info.Type is SubmarineType.Player or SubmarineType.AIControlled) { continue; }
                }

                Vector2 relVel = item.Submarine.Velocity - sub.Velocity;
                if (Math.Abs(relVel.X) < minVel && Math.Abs(relVel.Y) < minVel) { continue; }

                Rectangle worldBorders = new Rectangle(
                    sub.Borders.X + (int)sub.WorldPosition.X,
                    sub.Borders.Y + (int)sub.WorldPosition.Y - sub.Borders.Height,
                    sub.Borders.Width,
                    sub.Borders.Height);

                if (worldBorders.Intersects(detectRect))
                {
                    var walls = Structure.WallList;
                    for (int wi = 0; wi < walls.Count; wi++)
                    {
                        Structure wall = walls[wi];
                        if (wall.Submarine == sub && wall.WorldRect.Intersects(detectRect))
                        {
                            msSetMotionDetected!(ms, true);
                            return;
                        }
                    }
                }
            }
        }

        bool triggerHumans = (msFlags & MotionSensorFlags.TriggerHumans) != 0;
        bool triggerPets = (msFlags & MotionSensorFlags.TriggerPets) != 0;
        bool triggerMonsters = (msFlags & MotionSensorFlags.TriggerMonsters) != 0;
        if (!(triggerHumans || triggerPets || triggerMonsters))
        {
            return;
        }

        bool ignoreDead = (msFlags & MotionSensorFlags.IgnoreDead) != 0;
        HashSet<Identifier>? targetChars = scan.TargetChars;
        float minVelSq = minVel * minVel;

        if (inMapUpdate)
        {
            EnsureCharSnapForCurrentTick();
            int n = charSnapCount;
            if (n == 0) { return; }

            float minX = detectPos.X - broadRangeX;
            float maxX = detectPos.X + broadRangeX;

            int lo = 0, hi = n;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (charSnapBuf[mid].WorldX < minX) { lo = mid + 1; }
                else { hi = mid; }
            }

            MotionSensorBroadphaseSkips += lo;

            for (int i = lo; i < n; i++)
            {
                ref CharSnap snap = ref charSnapBuf[i];
                if (snap.WorldX > maxX)
                {
                    MotionSensorBroadphaseSkips += (n - i);
                    break;
                }
                if (Math.Abs(snap.WorldX - detectPos.X) > broadRangeX ||
                    Math.Abs(snap.WorldY - detectPos.Y) > broadRangeY)
                {
                    MotionSensorBroadphaseSkips++;
                    continue;
                }

                CharSnapFlags flags = snap.Flags;
                if (ignoreDead && (flags & CharSnapFlags.Dead) != 0) { continue; }
                if ((flags & CharSnapFlags.Pet) != 0) { if (!triggerPets) { continue; } }
                else if ((flags & CharSnapFlags.HumanOrGroup) != 0) { if (!triggerHumans) { continue; } }
                else { if (!triggerMonsters) { continue; } }

                Character character = snap.Char;
                if (!MatchesTargetCharacters(character, targetChars)) { continue; }

                if ((flags & CharSnapFlags.MaxVelReady) != 0)
                {
                    if ((flags & CharSnapFlags.HasActiveLimb) == 0 || snap.MaxLimbVelSq < minVelSq)
                    {
                        continue;
                    }

                    Limb[] limbs = character.AnimController.Limbs;
                    bool simplePhys = (flags & CharSnapFlags.SimplePhysics) != 0;
                    Vector2 colliderSimPos = default;
                    Vector2 colliderWorldPos = default;
                    if (simplePhys)
                    {
                        PhysicsBody? col = character.AnimController.Collider;
                        if (col != null)
                        {
                            colliderSimPos = col.SimPosition;
                            Vector2 subPos = character.Submarine != null ? character.Submarine.Position : Vector2.Zero;
                            colliderWorldPos = ConvertUnits.ToDisplayUnits(colliderSimPos) + subPos;
                        }
                        else { simplePhys = false; }
                    }

                    for (int l = 0; l < limbs.Length; l++)
                    {
                        Limb limb = limbs[l];
                        if (limb.IsSevered) { continue; }
                        if (limb.LinearVelocity.LengthSquared() < minVelSq) { continue; }
                        PhysicsBody? lb = limb.body;
                        Vector2 lwp = (simplePhys && lb != null && lb.SimPosition == colliderSimPos)
                            ? colliderWorldPos
                            : limb.WorldPosition;
                        if (MathUtils.CircleIntersectsRectangle(lwp, ConvertUnits.ToDisplayUnits(lb!.GetMaxExtent()), detectRect))
                        {
                            msSetMotionDetected!(ms, true);
                            return;
                        }
                    }
                }
                else
                {
                    Limb[] limbs = character.AnimController.Limbs;
                    bool simplePhys = (flags & CharSnapFlags.SimplePhysics) != 0;
                    Vector2 colliderSimPos = default;
                    Vector2 colliderWorldPos = default;
                    if (simplePhys)
                    {
                        PhysicsBody? col = character.AnimController.Collider;
                        if (col != null)
                        {
                            colliderSimPos = col.SimPosition;
                            Vector2 subPos = character.Submarine != null ? character.Submarine.Position : Vector2.Zero;
                            colliderWorldPos = ConvertUnits.ToDisplayUnits(colliderSimPos) + subPos;
                        }
                        else { simplePhys = false; }
                    }

                    float maxVelSq = -1.0f;
                    bool hasActive = false;
                    for (int l = 0; l < limbs.Length; l++)
                    {
                        Limb limb = limbs[l];
                        if (limb.IsSevered) { continue; }
                        hasActive = true;
                        float velSq = limb.LinearVelocity.LengthSquared();
                        if (velSq > maxVelSq) { maxVelSq = velSq; }
                        if (velSq < minVelSq) { continue; }
                        PhysicsBody? lb = limb.body;
                        Vector2 lwp = (simplePhys && lb != null && lb.SimPosition == colliderSimPos)
                            ? colliderWorldPos
                            : limb.WorldPosition;
                        if (MathUtils.CircleIntersectsRectangle(lwp, ConvertUnits.ToDisplayUnits(lb!.GetMaxExtent()), detectRect))
                        {
                            msSetMotionDetected!(ms, true);
                            return;
                        }
                    }
                    snap.MaxLimbVelSq = maxVelSq;
                    snap.Flags = flags | CharSnapFlags.MaxVelReady | (hasActive ? CharSnapFlags.HasActiveLimb : CharSnapFlags.None);
                    if ((flags & CharSnapFlags.SimplePhysics) != 0)
                    {
                        int cid = character.ID;
                        if (cid >= simplePhysVelByCharId.Length)
                        {
                            Array.Resize(ref simplePhysVelByCharId, Math.Max(simplePhysVelByCharId.Length * 2, cid + 128));
                        }
                        if (cid >= 0 && !character.InWater && character.Submarine != null)
                        {
                            PhysicsBody? col = character.AnimController?.Collider;
                            simplePhysVelByCharId[cid] = new SimplePhysVelEntry
                            {
                                Owner = character,
                                LastSub = character.Submarine,
                                LastColVel = col != null ? col.LinearVelocity : Vector2.Zero,
                                MaxLimbVelSq = maxVelSq,
                                HasActiveLimb = hasActive,
                                WasSimple = true
                            };
                        }
                    }
                }
            }
        }
        else
        {
            var chars = Character.CharacterList;
            double spawnCutoff = Timing.TotalTime - 1.0;
            for (int i = 0; i < chars.Count; i++)
            {
                Character character = chars[i];
                if (character.SpawnTime > spawnCutoff) { continue; }

                Vector2 wp = character.WorldPosition;
                if (Math.Abs(wp.X - detectPos.X) > broadRangeX || Math.Abs(wp.Y - detectPos.Y) > broadRangeY)
                {
                    MotionSensorBroadphaseSkips++;
                    continue;
                }

                if (ignoreDead && character.IsDead) { continue; }
                if (character.IsPet) { if (!triggerPets) { continue; } }
                else if (character.IsHuman || CharacterParams.CompareGroup(character.Group, CharacterPrefab.HumanGroup)) { if (!triggerHumans) { continue; } }
                else { if (!triggerMonsters) { continue; } }

                if (!MatchesTargetCharacters(character, targetChars)) { continue; }

                Limb[] limbs = character.AnimController.Limbs;
                for (int l = 0; l < limbs.Length; l++)
                {
                    Limb limb = limbs[l];
                    if (limb.IsSevered) { continue; }
                    if (limb.LinearVelocity.LengthSquared() < minVelSq) { continue; }
                    if (MathUtils.CircleIntersectsRectangle(limb.WorldPosition, ConvertUnits.ToDisplayUnits(limb.body.GetMaxExtent()), detectRect))
                    {
                        msSetMotionDetected!(ms, true);
                        return;
                    }
                }
            }
        }
    }

#if CLIENT
    private static bool Pre_ItemLabel_UpdateScrollingText(ItemLabel __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastItemLabelScroll || itemLabelScrollCache == null) { return true; }
        if (!ItemLabelScrollable(__instance) || !ItemLabelNeedsScrolling(__instance)) { return false; }

        string? sText = ItemLabelScrollingText(__instance);
        GUITextBlock? tb = ItemLabelTextBlock(__instance);
        float[]? widths = ItemLabelCharWidths(__instance);
        if (sText == null || tb == null || widths == null || widths.Length < sText.Length) { return true; }

        ref int scrollIdx = ref ItemLabelScrollIndex(__instance);
        if (scrollIdx < 0) { return true; }
        ref float scrollAmt = ref ItemLabelScrollAmount(__instance);
        UpdateItemLabelScrollCore(__instance, sText, tb, widths, ref scrollIdx, ref scrollAmt);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateItemLabelScrollCore(
        ItemLabel label,
        string sText,
        GUITextBlock tb,
        float[] widths,
        ref int scrollIdx,
        ref float scrollAmt)
    {
        float pad = ItemLabelScrollPadding(label);
        float textAreaWidth = tb.Rect.Width - tb.Padding.X - tb.Padding.Z;

        int len = sText.Length;
        int startIdx = scrollIdx;
        int charCount = 0;
        float currLength = 0.0f;
        for (int i = scrollIdx; i < len; i++)
        {
            if (i == scrollIdx && scrollAmt < -widths[i])
            {
                scrollIdx++;
                scrollAmt = 0.0f;
                if (scrollIdx >= len)
                {
                    scrollIdx = 0;
                    break;
                }
                startIdx = scrollIdx;
                continue;
            }

            if (scrollAmt + (currLength + widths[i] + pad) >= textAreaWidth)
            {
                break;
            }
            else
            {
                currLength += widths[i];
                charCount++;
            }
        }

        ItemLabelScrollCache cache = itemLabelScrollCache!.GetOrCreateValue(label);
        if (ReferenceEquals(cache.LastTextBlock, tb) &&
            ReferenceEquals(cache.LastScrollingText, sText) &&
            cache.LastStartIdx == startIdx &&
            cache.LastDisplayCount == charCount &&
            ReferenceEquals(tb.Text, cache.LastAppliedText))
        {
            ItemLabelScrollCacheHits++;
            return;
        }

        string displayText = charCount == 0 ? string.Empty : sText.Substring(startIdx, charCount);
        tb.Text = displayText;
        cache.LastTextBlock = tb;
        cache.LastScrollingText = sText;
        cache.LastStartIdx = startIdx;
        cache.LastDisplayCount = charCount;
        cache.LastAppliedText = tb.Text;
    }
#endif

    public static bool ShouldSkipExplosionItemLoop(Explosion explosion)
    {
        if (explosion.Attack.ItemDamage == 0.0f &&
            MathUtils.NearlyEqual(ExplosionForce(explosion), 0.0f) &&
            !ExplosionApplyFireEffects(explosion))
        {
            ExplosionItemLoopSkips++;
            return true;
        }
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpile_Explosion_Explode(IEnumerable<CodeInstruction> instructions)
    {
        var codes = new List<CodeInstruction>(instructions);
        MethodInfo? mDamageChars = AccessTools.Method(typeof(Explosion), "DamageCharacters");
        MethodInfo? mGetIsClient = AccessTools.PropertyGetter(typeof(Barotrauma.Networking.NetworkMember), nameof(Barotrauma.Networking.NetworkMember.IsClient));
        FieldInfo? fItemList = AccessTools.Field(typeof(Item), nameof(Item.ItemList));
        MethodInfo? mShouldSkip = AccessTools.Method(typeof(ComponentSleepAndMotionSensorOpt), nameof(ShouldSkipExplosionItemLoop));

        if (mDamageChars == null || mGetIsClient == null || fItemList == null || mShouldSkip == null)
        {
            return codes;
        }

        for (int i = 0; i < codes.Count - 6; i++)
        {
            if (codes[i].Calls(mDamageChars))
            {
                int insertIdx = i + 1;
                Label? retLabel = null;
                bool sawItemList = false;
                int limit = Math.Min(codes.Count, insertIdx + 8);
                for (int j = insertIdx; j < limit; j++)
                {
                    if (codes[j].Calls(mGetIsClient) && j + 1 < codes.Count &&
                        (codes[j + 1].opcode == OpCodes.Brtrue || codes[j + 1].opcode == OpCodes.Brtrue_S) &&
                        codes[j + 1].operand is Label lbl)
                    {
                        retLabel = lbl;
                    }
                    else if (codes[j].LoadsField(fItemList))
                    {
                        sawItemList = true;
                        break;
                    }
                }

                if (retLabel.HasValue && sawItemList)
                {
                    var injected = new List<CodeInstruction>(3)
                    {
                        new CodeInstruction(OpCodes.Ldarg_0),
                        new CodeInstruction(OpCodes.Call, mShouldSkip),
                        new CodeInstruction(OpCodes.Brtrue, retLabel.Value),
                    };
                    if (codes[insertIdx].labels.Count > 0)
                    {
                        injected[0].labels.AddRange(codes[insertIdx].labels);
                        codes[insertIdx].labels.Clear();
                    }
                    codes.InsertRange(insertIdx, injected);
                    ExplosionTranspilerApplied = true;
                    break;
                }
            }
        }

        return codes;
    }

    private static TargetIdTagCache GetOrCreateTagCache(object rawSet)
    {
        var table = targetIdTagCache!;
        if (table.TryGetValue(rawSet, out TargetIdTagCache? cached) && ReferenceEquals(cached.RawSet, rawSet))
        {
            return cached;
        }
        var temp = new List<Identifier>();
        if (rawSet is IEnumerable<Identifier> enumerable)
        {
            foreach (Identifier id in enumerable)
            {
                temp.Add(id);
            }
        }
        var created = new TargetIdTagCache(rawSet, temp.Count == 0 ? Array.Empty<Identifier>() : temp.ToArray());
        table.AddOrUpdate(rawSet, created);
        return created;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ContainedItemMatchesTargetIds(Item containedItem, object? rawTargetIds)
    {
        if (rawTargetIds == null) { return true; }
        if (targetIdSetContains!(rawTargetIds, ((MapEntity)containedItem).Prefab.Identifier))
        {
            return true;
        }
        Identifier[] ids = GetOrCreateTagCache(rawTargetIds).Identifiers;
        for (int i = 0; i < ids.Length; i++)
        {
            if (containedItem.HasTag(ids[i])) { return true; }
        }
        return false;
    }

    private static void AddContainedTargetsZeroAlloc(
        Item rootItem,
        Item currentItem,
        object? rawTargetIds,
        bool recursive,
        int targetSlot,
        List<ISerializableEntity> targets,
        ref bool hasTargets)
    {
        int invCount = getOwnInventoriesCount!(currentItem);
        if (invCount == 0) { return; }

        var getSlots = inventorySlotsRef!;
        var getSlotItems = itemSlotItemsRef!;
        var getAllProps = itemAllPropertyObjectsRef!;
        ItemInventory? rootOwnInv = targetSlot > -1 ? rootItem.OwnInventory : null;

        for (int invIdx = 0; invIdx < invCount; invIdx++)
        {
            ItemInventory? inv = invCount == 1 ? currentItem.OwnInventory : getOwnInventoryAt!(currentItem, invIdx);
            if (inv == null) { continue; }

            Inventory.ItemSlot[] slots = getSlots(inv);
            for (int s = 0; s < slots.Length; s++)
            {
                List<Item> slotItems = getSlotItems(slots[s]);
                int count = slotItems.Count;
                for (int k = 0; k < count; k++)
                {
                    Item contained = slotItems[k];
                    if (contained == null) { continue; }

                    bool matches = ContainedItemMatchesTargetIds(contained, rawTargetIds);
                    if (matches && targetSlot > -1)
                    {
                        matches = false;
                        if (rootOwnInv != null)
                        {
                            Inventory.ItemSlot[] rootSlots = getSlots(rootOwnInv);
                            if (targetSlot < rootSlots.Length)
                            {
                                List<Item> rootSlotItems = getSlotItems(rootSlots[targetSlot]);
                                for (int r = 0; r < rootSlotItems.Count; r++)
                                {
                                    if (ReferenceEquals(rootSlotItems[r], contained))
                                    {
                                        matches = true;
                                        break;
                                    }
                                }
                            }
                        }
                    }

                    if (matches)
                    {
                        hasTargets = true;
                        List<ISerializableEntity> props = getAllProps(contained);
                        int pCount = props.Count;
                        for (int p = 0; p < pCount; p++)
                        {
                            targets.Add(props[p]);
                        }
                    }

                    if (recursive)
                    {
                        AddContainedTargetsZeroAlloc(rootItem, contained, rawTargetIds, true, targetSlot, targets, ref hasTargets);
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static StatusEffect GetActiveStatusEffectFast(Item item, StatusEffect effect)
    {
        if (effect.Identifier.IsEmpty || effect.IsOverride) { return effect; }
        return item.GetActiveStatusEffect(effect);
    }

    internal static void ApplyItemStatusEffectDirect(
        Item item,
        StatusEffect effect,
        ActionType type,
        float deltaTime,
        Character? character = null,
        Limb? limb = null,
        Entity? useTarget = null,
        bool isNetworkEvent = false,
        bool checkCondition = true,
        Vector2? worldPosition = null)
    {
        if (!canDirectItemApplySE)
        {
            item.ApplyStatusEffect(effect, type, deltaTime, character, limb, useTarget, isNetworkEvent, checkCondition, worldPosition);
            return;
        }
        StatusEffect activeEffect = GetActiveStatusEffectFast(item, effect);
        ApplyItemStatusEffectResolvedFast(
            item, effect, activeEffect, type, deltaTime, character, limb, useTarget, isNetworkEvent, checkCondition, worldPosition);
    }

    internal static void ApplyItemStatusEffectsDirect(
        Item item,
        ActionType type,
        float deltaTime,
        Character? character = null,
        Limb? limb = null,
        Entity? useTarget = null,
        bool isNetworkEvent = false,
        Vector2? worldPosition = null)
    {
        if (!canDirectItemApplySEs)
        {
            item.ApplyStatusEffects(type, deltaTime, character, limb, useTarget, isNetworkEvent, worldPosition);
            return;
        }
        Dictionary<ActionType, List<StatusEffect>>? lists = itemStatusEffectListsRef!(item);
        if (lists == null || !lists.TryGetValue(type, out List<StatusEffect>? seList))
        {
            return;
        }
        bool prof = PerfProfiler.IsCapturing;
        long t0 = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        long a0 = prof ? GC.GetAllocatedBytesForCurrentThread() : 0;
        if (!StatusEffectAndConditionalOpt.TryApplyItemStatusEffectsCompiled(
            item, type, seList, deltaTime, character, limb, useTarget, isNetworkEvent, worldPosition))
        {
            int count = seList.Count;
            for (int i = 0; i < count; i++)
            {
                StatusEffect activeEffect = GetActiveStatusEffectFast(item, seList[i]);
                ApplyItemStatusEffectResolvedFast(
                    item,
                    activeEffect,
                    activeEffect,
                    type,
                    deltaTime,
                    character,
                    limb,
                    useTarget,
                    isNetworkEvent,
                    checkCondition: false,
                    worldPosition);
            }
        }
        if (prof)
        {
            PerfProfiler.RecordDirectItemSe(type, System.Diagnostics.Stopwatch.GetTimestamp() - t0, GC.GetAllocatedBytesForCurrentThread() - a0);
        }
    }

    internal static void ApplyItemComponentStatusEffectsDirect(
        ItemComponent comp,
        ActionType type,
        float deltaTime,
        Character? character = null,
        Limb? targetLimb = null,
        Entity? useTarget = null,
        Character? user = null,
        Vector2? worldPosition = null,
        float attackMultiplier = 1.0f)
    {
        if (!canDirectItemCompApplySEs)
        {
            comp.ApplyStatusEffects(type, deltaTime, character, targetLimb, useTarget, user, worldPosition, attackMultiplier);
            return;
        }
        bool prof = PerfProfiler.IsCapturing;
        long t0 = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        long a0 = prof ? GC.GetAllocatedBytesForCurrentThread() : 0;
        ApplyItemComponentStatusEffectsFast(
            comp, type, deltaTime, character, targetLimb, useTarget, user, worldPosition, attackMultiplier);
        if (prof)
        {
            PerfProfiler.RecordDirectCompSe(type, System.Diagnostics.Stopwatch.GetTimestamp() - t0, GC.GetAllocatedBytesForCurrentThread() - a0);
        }
    }

    private static bool Pre_ItemComponent_ApplyStatusEffects(
        ItemComponent __instance,
        ActionType type,
        float deltaTime,
        Character? character,
        Limb? targetLimb,
        Entity? useTarget,
        Character? user,
        Vector2? worldPosition,
        float attackMultiplier)
    {
        if (!canDirectItemCompApplySEs || icStatusEffectListsRef == null || itemConditionRef == null)
        {
            return true;
        }
        ApplyItemComponentStatusEffectsFast(
            __instance, type, deltaTime, character, targetLimb, useTarget, user, worldPosition, attackMultiplier);
        return false;
    }

    private static void ApplyItemComponentStatusEffectsFast(
        ItemComponent comp,
        ActionType type,
        float deltaTime,
        Character? character,
        Limb? targetLimb,
        Entity? useTarget,
        Character? user,
        Vector2? worldPosition,
        float attackMultiplier)
    {
        Dictionary<ActionType, List<StatusEffect>>? lists = icStatusEffectListsRef!(comp);
        if (lists == null || !lists.TryGetValue(type, out List<StatusEffect>? statusEffects))
        {
            return;
        }

        Item item = comp.Item;
        bool directItemSE = canDirectItemApplySE;

        if (user == null && attackMultiplier == 1.0f && directItemSE &&
            StatusEffectAndConditionalOpt.TryApplyCompStatusEffectsCompiled(
                comp, item, type, statusEffects, deltaTime, character, targetLimb, useTarget, worldPosition))
        {
#if CLIENT
            if (character != null && type == ActionType.OnFailure)
            {
                HintManager.OnStatusEffectApplied(comp, type, character);
            }
#endif
            ItemCompApplySEsFastHits++;
            return;
        }

        bool broken = itemConditionRef!(item) <= 0.0f;
        bool needReducesCheck = user != null && type != ActionType.OnBroken;
        bool reducesCondition = false;

        int count = statusEffects.Count;
        for (int i = 0; i < count; i++)
        {
            StatusEffect effect = statusEffects[i];
            StatusEffect activeEffect = GetActiveStatusEffectFast(item, effect);
            if (broken && !activeEffect.AllowWhenBroken && activeEffect.Type != ActionType.OnBroken)
            {
                continue;
            }

            if (user != null) { activeEffect.SetUser(user); }
            activeEffect.AttackMultiplier = attackMultiplier;

            Character? c = character;
            if (user != null &&
                activeEffect.HasTargetType(StatusEffect.TargetType.Character) &&
                !activeEffect.HasTargetType(StatusEffect.TargetType.UseTarget))
            {
                c = user;
            }

            if (directItemSE)
            {
                ApplyItemStatusEffectResolvedFast(
                    item,
                    activeEffect,
                    activeEffect,
                    type,
                    deltaTime,
                    c,
                    targetLimb,
                    useTarget,
                    isNetworkEvent: false,
                    checkCondition: false,
                    worldPosition);
            }
            else
            {
                item.ApplyStatusEffect(
                    activeEffect,
                    type,
                    deltaTime,
                    c,
                    targetLimb,
                    useTarget,
                    isNetworkEvent: false,
                    checkCondition: false,
                    worldPosition);
            }

            activeEffect.AttackMultiplier = 1.0f;
            if (needReducesCheck && !reducesCondition)
            {
                reducesCondition = activeEffect.ReducesItemCondition();
            }
        }

        if (reducesCondition && user != null && type != ActionType.OnBroken)
        {
            List<ItemComponent> comps = item.Components;
            int compCount = comps.Count;
            for (int i = 0; i < compCount; i++)
            {
                Dictionary<ActionType, List<StatusEffect>>? compLists = icStatusEffectListsRef(comps[i]);
                if (compLists == null || !compLists.TryGetValue(ActionType.OnBroken, out List<StatusEffect>? brokenEffects))
                {
                    continue;
                }
                int bCount = brokenEffects.Count;
                for (int j = 0; j < bCount; j++)
                {
                    StatusEffect activeEffect = GetActiveStatusEffectFast(item, brokenEffects[j]);
                    activeEffect.SetUser(user);
                }
            }
        }

#if CLIENT
        HintManager.OnStatusEffectApplied(comp, type, character);
#endif
        ItemCompApplySEsFastHits++;
    }

    private static bool Pre_Item_ApplyStatusEffect(
        Item __instance,
        StatusEffect effect,
        ActionType type,
        float deltaTime,
        Character? character,
        Limb? limb,
        Entity? useTarget,
        bool isNetworkEvent,
        bool checkCondition,
        Vector2? worldPosition)
    {
        if (itemTargetsRef == null || itemAllPropertyObjectsRef == null || targetIdTagCache == null)
        {
            return true;
        }

        StatusEffect activeEffect = GetActiveStatusEffectFast(__instance, effect);
        ApplyItemStatusEffectResolvedFast(
            __instance,
            effect,
            activeEffect,
            type,
            deltaTime,
            character,
            limb,
            useTarget,
            isNetworkEvent,
            checkCondition,
            worldPosition);
        return false;
    }

    internal static void ApplyItemStatusEffectResolvedFast(
        Item __instance,
        StatusEffect effect,
        StatusEffect activeEffect,
        ActionType type,
        float deltaTime,
        Character? character,
        Limb? limb,
        Entity? useTarget,
        bool isNetworkEvent,
        bool checkCondition,
        Vector2? worldPosition,
        bool intervalAlreadyChecked = false)
    {
        if (activeEffect.Disabled)
        {
            ItemApplySEFastHits++;
            return;
        }
#if CLIENT
        if (StatusEffectAndConditionalOpt.ShouldSkipServerOnlyOnClient(activeEffect, __instance))
        {
            StatusEffectAndConditionalOpt.ServerOnlyClientSkips++;
            ItemApplySEFastHits++;
            return;
        }
#endif
        if (!intervalAlreadyChecked && StatusEffectAndConditionalOpt.ShouldWaitForIntervalDirect(activeEffect, __instance, deltaTime)) { return; }

#if SERVER
        if (!activeEffect.TargetParticleEmitter.IsEmpty)
        {
            return;
        }
#endif

        if (!isNetworkEvent && checkCondition)
        {
            if (itemConditionRef!(__instance) == 0.0f && !activeEffect.AllowWhenBroken && activeEffect.Type != ActionType.OnBroken)
            {
                return;
            }
        }
        if (activeEffect.Type != type) { return; }

        object? origTargetIds = getTargetIdentifiers!(effect);
        bool hasTargets = origTargetIds == null;

        List<ISerializableEntity> targets = itemTargetsRef!(__instance);
        targets.Clear();

        if (activeEffect.HasTargetType(StatusEffect.TargetType.Contained))
        {
            object? activeTargetIds = ReferenceEquals(activeEffect, effect) ? origTargetIds : getTargetIdentifiers(activeEffect);
            AddContainedTargetsZeroAlloc(
                __instance,
                __instance,
                activeTargetIds,
                activeEffect.TargetContainedRecursively,
                activeEffect.TargetSlot,
                targets,
                ref hasTargets);
        }

        if (activeEffect.HasTargetType(StatusEffect.TargetType.NearbyCharacters) ||
            activeEffect.HasTargetType(StatusEffect.TargetType.NearbyItems))
        {
            StatusEffectAndConditionalOpt.AddNearbyTargetsDirect(activeEffect, __instance.WorldPosition, targets);
            if (targets.Count > 0)
            {
                hasTargets = true;
            }
            else if (character == null &&
                     limb == null &&
                     StatusEffectAndConditionalOpt.CanBailEmptyCharLimbTarget(activeEffect, __instance))
            {
                ItemApplySEFastHits++;
                return;
            }
        }

        if (activeEffect.HasTargetType(StatusEffect.TargetType.UseTarget) && useTarget is ISerializableEntity serializableTarget)
        {
            hasTargets = true;
            targets.Add(serializableTarget);
        }

        bool targetsLinkedItemComponents = activeEffect.HasTargetType(StatusEffect.TargetType.LinkedItemComponent);
        bool targetsParentItemComponents = activeEffect.HasTargetType(StatusEffect.TargetType.ParentLinkedItemComponent);
        bool targetLinkedEntities = activeEffect.HasTargetType(StatusEffect.TargetType.LinkedEntities);
        if (targetLinkedEntities || targetsLinkedItemComponents || targetsParentItemComponents)
        {
            List<MapEntity> linkedEntities = (targetsParentItemComponents && __instance.Container != null)
                ? __instance.Container.linkedTo
                : __instance.linkedTo;
            int lCount = linkedEntities.Count;
            Identifier targetCompName = activeEffect.TargetItemComponent;
            for (int i = 0; i < lCount; i++)
            {
                MapEntity linkedEntity = linkedEntities[i];
                if (linkedEntity is Item linkedItem)
                {
                    if (targetsLinkedItemComponents || targetsParentItemComponents)
                    {
                        List<ItemComponent> lComps = linkedItem.Components;
                        for (int c = 0; c < lComps.Count; c++)
                        {
                            if (lComps[c].Name == targetCompName)
                            {
                                targets.Add(lComps[c]);
                                break;
                            }
                        }
                    }
                    else
                    {
                        List<ISerializableEntity> props = itemAllPropertyObjectsRef!(linkedItem);
                        for (int p = 0; p < props.Count; p++) { targets.Add(props[p]); }
                    }
                }
                else if (linkedEntity is ISerializableEntity serializableEntity && !targetsLinkedItemComponents)
                {
                    targets.Add(serializableEntity);
                }
            }
        }

        if (!hasTargets)
        {
            ItemApplySEFastHits++;
            return;
        }

        if (activeEffect.HasTargetType(StatusEffect.TargetType.Hull) && __instance.CurrentHull != null)
        {
            targets.Add(__instance.CurrentHull);
        }

        if (activeEffect.HasTargetType(StatusEffect.TargetType.This))
        {
            List<ISerializableEntity> props = itemAllPropertyObjectsRef!(__instance);
            int pCount = props.Count;
            for (int i = 0; i < pCount; i++)
            {
                targets.Add(props[i]);
            }
        }

        if (character != null)
        {
            if (activeEffect.HasTargetType(StatusEffect.TargetType.Character))
            {
                if (type == ActionType.OnContained && __instance.ParentInventory is CharacterInventory characterInventory)
                {
                    if (characterInventory.Owner is ISerializableEntity ownerEntity)
                    {
                        targets.Add(ownerEntity);
                    }
                    else
                    {
                        targets.Add(null!);
                    }
                }
                else
                {
                    targets.Add(character);
                }
            }
            if (activeEffect.HasTargetType(StatusEffect.TargetType.AllLimbs))
            {
                Limb[] cLimbs = character.AnimController.Limbs;
                for (int i = 0; i < cLimbs.Length; i++) { targets.Add(cLimbs[i]); }
            }
            if (activeEffect.HasTargetType(StatusEffect.TargetType.Limb) && limb == null && activeEffect.targetLimbs is { Length: > 0 } targetLimbs)
            {
                Limb[] cLimbs = character.AnimController.Limbs;
                for (int i = 0; i < cLimbs.Length; i++)
                {
                    LimbType lType = cLimbs[i].type;
                    for (int t = 0; t < targetLimbs.Length; t++)
                    {
                        if (targetLimbs[t] == lType)
                        {
                            targets.Add(cLimbs[i]);
                            break;
                        }
                    }
                }
            }
        }

        if (activeEffect.HasTargetType(StatusEffect.TargetType.Limb) && limb != null)
        {
            targets.Add(limb);
        }

        if (__instance.Container != null && activeEffect.HasTargetType(StatusEffect.TargetType.Parent))
        {
            List<ISerializableEntity> pProps = itemAllPropertyObjectsRef!(__instance.Container);
            for (int i = 0; i < pProps.Count; i++) { targets.Add(pProps[i]); }
        }

#if CLIENT
        if (!activeEffect.TargetParticleEmitter.IsEmpty)
        {
            for (int i = targets.Count - 1; i >= 0; i--)
            {
                if (targets[i] is not ItemComponent itemComponent ||
                    itemComponent.Name != activeEffect.TargetItemComponent)
                {
                    targets.RemoveAt(i);
                }
                else if (itemComponent.TryGetParticleEmitter(activeEffect.TargetParticleEmitter, out ParticleEmitter matchingEmitter))
                {
                    targets[i] = matchingEmitter.Prefab.Properties;
                }
                else
                {
                    targets.RemoveAt(i);
                    BaroTurboPlugin.ConsoleService?.AddWarning($"Could not find a matching particle emitter from {activeEffect.TargetItemComponent} by the name {activeEffect.TargetParticleEmitter}!");
                }
            }
        }
#endif

        StatusEffectAndConditionalOpt.ApplyTargetsDirect(
            activeEffect,
            type,
            deltaTime,
            __instance,
            targets,
            worldPosition,
            intervalAlreadyChecked: true,
            serverOnlyChecked: true);
        ItemApplySEFastHits++;
    }

    private static void Post_PowerTransfer_MarkDirty()
    {
        PtDirtyEpoch++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountNonBrokenItemsFast(ItemContainer container)
    {
        Inventory? inv = container.Inventory;
        if (inv == null) { return 0; }
        Inventory.ItemSlot[] slots = inventorySlotsRef!(inv);
        var getSlotItems = itemSlotItemsRef!;
        int total = 0;
        for (int s = 0; s < slots.Length; s++)
        {
            List<Item> items = getSlotItems(slots[s]);
            int c = items.Count;
            for (int k = 0; k < c; k++)
            {
                if (items[k].Condition > 0.0f) { total++; }
            }
        }
        return total;
    }

    private static bool Pre_ItemContainer_ContainedNonBrokenItemCount(ItemContainer __instance, ref int __result)
    {
        if (inventorySlotsRef == null || itemSlotItemsRef == null) { return true; }
        __result = CountNonBrokenItemsFast(__instance);
        return false;
    }

#if SERVER
    private static bool Pre_Hull_UpdateProjSpecific(Hull __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (__instance.IdFreed || GameMain.Server == null) { return false; }

        var clients = GameMain.Server.ConnectedClients;
        int clientCount = clients.Count;
        if (clientCount == 0) { return false; }

        float distSq = Barotrauma.Networking.NetConfig.HullUpdateDistance * Barotrauma.Networking.NetConfig.HullUpdateDistance;
        Vector2 worldPos = __instance.WorldPosition;
        for (int i = 0; i < clientCount; i++)
        {
            var c = clients[i];
            if ((c.Character != null && Vector2.DistanceSquared(c.Character.WorldPosition, worldPos) < distSq) ||
                (c.SpectatePos != null && Vector2.DistanceSquared(c.SpectatePos.Value, worldPos) < distSq))
            {
                if (MapEntitySparseLoopOpt.TryInlineServerHullUpdateProjSpecific(__instance, deltaTime))
                {
                    return false;
                }
                return true;
            }
        }
        return false;
    }
#endif

#if CLIENT
    private static bool Pre_SoundChannel_SetPosition(SoundChannel __instance, Vector3? value, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastSoundSetPosition) { return true; }
        if (scPositionRef == null || __instance.ALSourceIndex < 0) { return true; }
        Vector3? cur = scPositionRef(__instance);
        if (cur.HasValue && value.HasValue && Vector3.DistanceSquared(cur.Value, value.Value) < SoundPosEpsSq)
        {
            ClientSoundOpenAlSkips++;
            return false;
        }
        return true;
    }

    private static bool Pre_ItemComponent_UpdateSounds(ItemComponent __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastClientUpdateSounds) { return true; }
        if (icGetLoopingSound == null || icPlayingOneshotsRef == null)
        {
            return true;
        }

        object? loopSnd = icGetLoopingSound(__instance);
        SoundChannel? loopCh = IcLoopingSoundChannel(__instance);
        Item item = __instance.Item;
        Vector2 itemWorldPos = item.WorldPosition;

        if (loopSnd != null && loopCh != null && loopCh.IsPlaying)
        {
            RoundSound roundSound = itemSoundGetRoundSound!(loopSnd);
            ref float lastMuffleTime = ref icLastMuffleCheckTimeRef!(__instance);
            ref bool shouldMuffle = ref icShouldMuffleLoopingRef!(__instance);

            if (Timing.TotalTime > lastMuffleTime + 0.2f)
            {
                shouldMuffle = !roundSound.IgnoreMuffling &&
                               SoundPlayer.ShouldMuffleSound(Character.Controlled, itemWorldPos, itemSoundGetRange!(loopSnd), Character.Controlled?.CurrentHull);
                lastMuffleTime = (float)Timing.TotalTime;
            }

            if (loopCh.Muffled != shouldMuffle)
            {
                loopCh.Muffled = shouldMuffle;
            }

            float targetGain = roundSound.GetSoundVolume(__instance);
            float curGain = loopCh.Gain;
            float gainDiff = targetGain - curGain;
            if (Math.Abs(gainDiff) > SoundGainEps)
            {
                loopCh.Gain = curGain + (Math.Abs(gainDiff) < 0.1f ? gainDiff : Math.Sign(gainDiff) * 0.1f);
            }
            else
            {
                ClientSoundOpenAlSkips++;
            }

            Vector3 newPos = new Vector3(itemWorldPos, 0.0f);
            Vector3? curPos = loopCh.Position;
            if (!canFastSoundSetPosition || !curPos.HasValue || Vector3.DistanceSquared(curPos.Value, newPos) >= SoundPosEpsSq)
            {
                loopCh.Position = newPos;
            }
            else
            {
                ClientSoundOpenAlSkips++;
            }

            if (loopCh.IsStream)
            {
                roundSound.LastStreamSeekPos = loopCh.StreamSeekPos;
            }
        }

        List<SoundChannel> oneshots = icPlayingOneshotsRef(__instance);
        int oneshotCount = oneshots.Count;
        if (oneshotCount > 0)
        {
            Vector3 newPos = new Vector3(itemWorldPos, 0.0f);
            for (int i = oneshotCount - 1; i >= 0; i--)
            {
                SoundChannel ch = oneshots[i];
                if (!ch.IsPlaying)
                {
                    ch.Dispose();
                    oneshots.RemoveAt(i);
                }
                else
                {
                    Vector3? curPos = ch.Position;
                    if (!canFastSoundSetPosition || !curPos.HasValue || Vector3.DistanceSquared(curPos.Value, newPos) >= SoundPosEpsSq)
                    {
                        ch.Position = newPos;
                    }
                    else
                    {
                        ClientSoundOpenAlSkips++;
                    }
                }
            }
        }

        return false;
    }

    internal static OnActiveSoundMeta? GetOrCreateOnActiveSoundMeta(ItemComponent ic)
    {
        if (!canCullOnActiveSound) { return null; }
        var cache = onActiveSoundMetaCache;
        if (cache == null || icSoundsField == null) { return null; }
        if (cache.TryGetValue(ic, out OnActiveSoundMeta? existing))
        {
            return existing;
        }
        OnActiveSoundMeta? created = ExtractOnActiveSoundMeta(ic);
        if (created != null)
        {
            cache.AddOrUpdate(ic, created);
        }
        return created;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReadSoundTickSnapshot(out SoundTickSnapshot snap)
    {
        snap = default;
        if (GameMain.Client?.MidRoundSyncing ?? false)
        {
            snap.MidRoundSyncing = true;
            return;
        }
        SoundManager? sm = GameMain.SoundManager;
        if (sm == null)
        {
            snap.BypassCull = true;
            return;
        }
        Vector3 listenerPos = sm.ListenerPosition;
        snap.ListenerX = listenerPos.X;
        snap.ListenerY = listenerPos.Y;

        if (hasSpwOnPlaySound)
        {
            object? cfg = spwGetConfig!();
            if (cfg == null)
            {
                snap.BypassCull = true;
                return;
            }
            bool enabled = spwConfigGetEnabled!(cfg);
            snap.SpwEnabled = enabled;
            snap.SpwConfig = cfg;
            if (enabled)
            {
                if (spwGetIsUsingHydrophones!())
                {
                    snap.BypassCull = true;
                    return;
                }
                float loopMult = spwConfigGetLoopRangeMult!(cfg);
                if (loopMult < 0.0f)
                {
                    snap.BypassCull = true;
                    return;
                }
                snap.SpwLoopRangeMult = loopMult;
                bool listenerOutside = spwGetListenerHull!() == null;
                snap.SpwListenerOutside = listenerOutside;
                snap.SpwOutdoorMult = listenerOutside ? spwConfigGetOutdoorMult!(cfg) : 1.0f;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ShouldCullOutOfRangeOnActiveSound(ItemComponent ic, Item item, OnActiveSoundMeta? soundMeta)
    {
        if (!canCullOnActiveSound || soundMeta == null || !soundMeta.AllLooping || soundMeta.VanillaMaxRange <= 0.0f)
        {
            return false;
        }
        SoundChannel? loopCh = IcLoopingSoundChannel(ic);
        if (loopCh != null && loopCh.IsPlaying) { return false; }
        if (icGetLoopingSound!(ic) != null) { return false; }

        if (inMapUpdate)
        {
            if (soundTickSnap.Gen != mapUpdateGen)
            {
                ReadSoundTickSnapshot(out soundTickSnap);
                soundTickSnap.Gen = mapUpdateGen;
            }
        }
        else
        {
            ReadSoundTickSnapshot(out soundTickSnap);
            soundTickSnap.Gen = -1;
        }

        if (soundTickSnap.MidRoundSyncing) { return true; }
        if (item.Submarine != null && item.Submarine.IsAboveLevel) { return true; }
        if (soundTickSnap.BypassCull) { return false; }

        float effRange;
        if (hasSpwOnPlaySound)
        {
            if (soundTickSnap.SpwEnabled)
            {
                object cfg = soundTickSnap.SpwConfig!;
                if (!ReferenceEquals(soundMeta.CachedSpwConfig, cfg))
                {
                    float maxBase = 0.0f;
                    Sound?[] sounds = soundMeta.Sounds;
                    float[] ranges = soundMeta.Ranges;
                    var getRangeMult = spwGetSoundRangeMult!;
                    for (int i = 0; i < sounds.Length; i++)
                    {
                        float rm = sounds[i] != null ? getRangeMult(sounds[i]!) : 1.0f;
                        float r = ranges[i] * rm;
                        if (r > maxBase) { maxBase = r; }
                    }
                    soundMeta.CachedSpwBaseMaxRange = maxBase;
                    soundMeta.CachedSpwConfig = cfg;
                }
                effRange = soundMeta.CachedSpwBaseMaxRange * soundTickSnap.SpwLoopRangeMult;
                if (soundTickSnap.SpwListenerOutside && item.CurrentHull == null && soundTickSnap.SpwOutdoorMult > 1.0f)
                {
                    effRange *= soundTickSnap.SpwOutdoorMult;
                }
                effRange += 16.0f;
            }
            else
            {
                effRange = soundMeta.VanillaMaxRange + 16.0f;
            }
        }
        else
        {
            effRange = soundMeta.VanillaMaxRange;
        }

        Vector2 pos = item.WorldPosition;
        float dx = soundTickSnap.ListenerX - pos.X;
        float dy = soundTickSnap.ListenerY - pos.Y;
        if (dx * dx + dy * dy > effRange * effRange)
        {
            ClientSoundRangeCulled++;
            return true;
        }
        return false;
    }

    private static bool Pre_ItemComponent_PlaySound(ItemComponent __instance, ActionType type, Character? user, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastClientPlaySound) { return true; }
        if (icHasSoundsOfTypeRef == null || icGetLoopingSound == null || soundRetryCache == null)
        {
            return true;
        }

        if (!icHasSoundsOfTypeRef(__instance)[(int)type]) { return false; }
        if (GameMain.Client?.MidRoundSyncing ?? false) { return false; }

        Item item = __instance.Item;
        if (item.Submarine != null && item.Submarine.IsAboveLevel) { return false; }

        if (type == ActionType.OnActive && canCullOnActiveSound && !hasSpwOnPlaySound)
        {
            OnActiveSoundMeta? meta = GetOrCreateOnActiveSoundMeta(__instance);
            if (ShouldCullOutOfRangeOnActiveSound(__instance, item, meta))
            {
                return false;
            }
        }

        Vector2 itemWorldPos = item.WorldPosition;
        Vector3 listenerPos = GameMain.SoundManager.ListenerPosition;
        object? loopSnd = icGetLoopingSound(__instance);
        ref SoundChannel? loopCh = ref IcLoopingSoundChannel(__instance);

        if (loopSnd != null)
        {
            float range = itemSoundGetRange!(loopSnd);
            RoundSound roundSound = itemSoundGetRoundSound!(loopSnd);
            float dx = listenerPos.X - itemWorldPos.X;
            float dy = listenerPos.Y - itemWorldPos.Y;
            float dz = listenerPos.Z;
            if (dx * dx + dy * dy + dz * dz > range * range || roundSound.GetSoundVolume(__instance) <= 0.0001f)
            {
                if (loopCh != null)
                {
                    loopCh.FadeOutAndDispose();
                    loopCh = null;
                }
                icSetLoopingSound!(__instance, null);
                return false;
            }

            if (loopCh != null && loopCh.Sound != roundSound.Sound)
            {
                loopCh.FadeOutAndDispose();
                loopCh = null;
                icSetLoopingSound!(__instance, null);
                return false;
            }

            if (loopCh == null || !loopCh.IsPlaying)
            {
                if (soundRetryCache.TryGetValue(__instance, out SoundRetryState? retrySt) &&
                    Timing.TotalTime < retrySt.NextLoopRetryTime)
                {
                    ClientSoundRetryThrottled++;
                    return false;
                }

                if (roundSound.Sound == null)
                {
                    icSetLoopingSound!(__instance, null);
                    return false;
                }

                bool muffle = !roundSound.IgnoreMuffling &&
                              SoundPlayer.ShouldMuffleSound(Character.Controlled, itemWorldPos, range, Character.Controlled?.CurrentHull);
                SoundChannel? ch = roundSound.Sound.Play(
                    new Vector3(itemWorldPos, 0.0f),
                    0.01f,
                    roundSound.GetRandomFrequencyMultiplier(),
                    muffle);

                if (ch != null && ch.ALSourceIndex >= 0)
                {
                    loopCh = ch;
                    ch.Looping = true;
                    item.CheckNeedsSoundUpdate(__instance);
                    ch.Near = range * 0.4f;
                    ch.Far = range;
                }
                else
                {
                    ch?.Dispose();
                    loopCh = null;
                    icSetLoopingSound!(__instance, null);
                    if (retrySt == null)
                    {
                        retrySt = new SoundRetryState();
                        soundRetryCache.AddOrUpdate(__instance, retrySt);
                    }
                    retrySt.NextLoopRetryTime = Timing.TotalTime + LoopingSoundRetryBackoffSeconds;
                    ClientSoundRetryThrottled++;
                    return false;
                }
            }

            if (loopCh != null && loopCh.IsPlaying && icIsManualSelectionMode!(__instance, type) &&
                icManualSoundIndexChanged!(__instance, type, loopSnd))
            {
                loopCh.FadeOutAndDispose();
                loopCh = null;
                icSetLoopingSound!(__instance, null);
            }
            return false;
        }

        if (loopCh == null || !loopCh.IsPlaying)
        {
            object? picked = icPickSoundOrPlayAll!(__instance, type, user);
            if (picked != null)
            {
                PlaySingleItemSoundSafe(__instance, item, picked, itemWorldPos, listenerPos);
                item.CheckNeedsSoundUpdate(__instance);
            }
        }

        return false;
    }

    private static void PlaySingleItemSoundSafe(
        ItemComponent ic,
        Item item,
        object itemSound,
        Vector2 position,
        Vector3 listenerPos)
    {
        float range = itemSoundGetRange!(itemSound);
        float dx = listenerPos.X - position.X;
        float dy = listenerPos.Y - position.Y;
        if (dx * dx + dy * dy > range * range) { return; }

        if (itemSoundGetOnlySameSub!(itemSound) && item.Submarine != null && Character.Controlled != null)
        {
            if (Character.Controlled.Submarine == null ||
                !Character.Controlled.Submarine.IsEntityFoundOnThisSub(item, includingConnectedSubs: true))
            {
                return;
            }
        }

        RoundSound roundSound = itemSoundGetRoundSound!(itemSound);
        if (roundSound.Sound == null) { return; }

        if (itemSoundGetLoop!(itemSound))
        {
            if (soundRetryCache!.TryGetValue(ic, out SoundRetryState? retrySt) &&
                Timing.TotalTime < retrySt.NextLoopRetryTime)
            {
                ClientSoundRetryThrottled++;
                return;
            }

            ref SoundChannel? loopCh = ref IcLoopingSoundChannel(ic);
            if (loopCh != null && loopCh.Sound != roundSound.Sound)
            {
                loopCh.FadeOutAndDispose();
                loopCh = null;
            }

            if (loopCh == null || !loopCh.IsPlaying)
            {
                float volume = roundSound.GetSoundVolume(ic);
                if (volume <= 0.0001f) { return; }

                SoundChannel? ch = SoundPlayer.PlaySound(roundSound, position, volume: 0.01f, hullGuess: item.CurrentHull);
                if (ch != null && ch.ALSourceIndex >= 0)
                {
                    icSetLoopingSound!(ic, itemSound);
                    loopCh = ch;
                    ch.Looping = true;
                    ch.Near = range * 0.4f;
                    ch.Far = range;
                    if (roundSound.Stream)
                    {
                        ch.StreamSeekPos = roundSound.LastStreamSeekPos;
                    }
                }
                else
                {
                    ch?.Dispose();
                    loopCh = null;
                    icSetLoopingSound!(ic, null);
                    if (retrySt == null)
                    {
                        retrySt = new SoundRetryState();
                        soundRetryCache.AddOrUpdate(ic, retrySt);
                    }
                    retrySt.NextLoopRetryTime = Timing.TotalTime + LoopingSoundRetryBackoffSeconds;
                    ClientSoundRetryThrottled++;
                }
            }
        }
        else
        {
            float volume = roundSound.GetSoundVolume(ic);
            if (volume <= 0.0001f) { return; }
            SoundChannel? ch = SoundPlayer.PlaySound(roundSound, position, volume, hullGuess: item.CurrentHull);
            if (ch != null)
            {
                icPlayingOneshotsRef!(ic).Add(ch);
            }
        }
    }
#endif

#if CLIENT
    private static Func<TField>? MakeStaticFieldGetter<TField>(Type declaringType, string fieldName)
    {
        FieldInfo? f = AccessTools.Field(declaringType, fieldName);
        if (f == null || !f.IsStatic) { return null; }
        bool compatible = f.FieldType.IsValueType
            ? f.FieldType == typeof(TField)
            : !typeof(TField).IsValueType && typeof(TField).IsAssignableFrom(f.FieldType);
        if (!compatible)
        {
            BaroTurboPlugin.LogWarning($"Field type mismatch for {declaringType.Name}.{fieldName}: actual {f.FieldType.FullName}, expected {typeof(TField).FullName}.");
            return null;
        }

        var dm = new DynamicMethod(
            $"BaroTurbo_GetStatic_{declaringType.Name}_{fieldName}",
            typeof(TField),
            Type.EmptyTypes,
            typeof(Item),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldsfld, f);
        il.Emit(OpCodes.Ret);
        return (Func<TField>)dm.CreateDelegate(typeof(Func<TField>));
    }

    private static Func<TTarget, TField>? MakeFieldGetter<TTarget, TField>(Type declaringType, string fieldName)
    {
        FieldInfo? f = AccessTools.Field(declaringType, fieldName);
        if (f == null || f.IsStatic || typeof(TTarget).IsValueType) { return null; }
        bool compatible = f.FieldType.IsValueType
            ? f.FieldType == typeof(TField)
            : !typeof(TField).IsValueType && typeof(TField).IsAssignableFrom(f.FieldType);
        if (!compatible)
        {
            BaroTurboPlugin.LogWarning($"Field type mismatch for {declaringType.Name}.{fieldName}: actual {f.FieldType.FullName}, expected {typeof(TField).FullName}.");
            return null;
        }

        var dm = new DynamicMethod(
            $"BaroTurbo_Get_{declaringType.Name}_{fieldName}",
            typeof(TField),
            new[] { typeof(TTarget) },
            declaringType,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        if (typeof(TTarget) != declaringType)
        {
            il.Emit(OpCodes.Castclass, declaringType);
        }
        il.Emit(OpCodes.Ldfld, f);
        il.Emit(OpCodes.Ret);
        return (Func<TTarget, TField>)dm.CreateDelegate(typeof(Func<TTarget, TField>));
    }
#endif

    private static Action<TTarget, TField>? MakeFieldSetter<TTarget, TField>(Type declaringType, string fieldName)
    {
        FieldInfo? f = AccessTools.Field(declaringType, fieldName);
        if (f == null || f.IsStatic || typeof(TTarget).IsValueType) { return null; }
        bool compatible = f.FieldType.IsValueType
            ? f.FieldType == typeof(TField)
            : !typeof(TField).IsValueType && (f.FieldType.IsAssignableFrom(typeof(TField)) || typeof(TField).IsAssignableFrom(f.FieldType));
        if (!compatible)
        {
            BaroTurboPlugin.LogWarning($"Field type mismatch for {declaringType.Name}.{fieldName}: actual {f.FieldType.FullName}, expected {typeof(TField).FullName}.");
            return null;
        }

        var dm = new DynamicMethod(
            $"BaroTurbo_Set_{declaringType.Name}_{fieldName}",
            typeof(void),
            new[] { typeof(TTarget), typeof(TField) },
            declaringType,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        if (typeof(TTarget) != declaringType)
        {
            il.Emit(OpCodes.Castclass, declaringType);
        }
        il.Emit(OpCodes.Ldarg_1);
        if (typeof(TField) != f.FieldType && !f.FieldType.IsValueType)
        {
            il.Emit(OpCodes.Castclass, f.FieldType);
        }
        il.Emit(OpCodes.Stfld, f);
        il.Emit(OpCodes.Ret);
        return (Action<TTarget, TField>)dm.CreateDelegate(typeof(Action<TTarget, TField>));
    }

    private static Func<Item, int>? BuildGetOwnInventoriesCount(FieldInfo ownInvField)
    {
        Type immArrType = ownInvField.FieldType;
        MethodInfo? immIsDefault = AccessTools.PropertyGetter(immArrType, "IsDefault");
        MethodInfo? immLen = AccessTools.PropertyGetter(immArrType, "Length");
        if (immIsDefault == null || immLen == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_CompOpt_GetOwnInvCount",
            typeof(int),
            new[] { typeof(Item) },
            typeof(Item),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locArr = il.DeclareLocal(immArrType);
        Label lblZero = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, ownInvField);
        il.Emit(OpCodes.Stloc, locArr);
        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immIsDefault);
        il.Emit(OpCodes.Brtrue, lblZero);
        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immLen);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblZero);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        return (Func<Item, int>)dm.CreateDelegate(typeof(Func<Item, int>));
    }

    private static Func<Item, int, ItemInventory>? BuildGetOwnInventoryAt(FieldInfo ownInvField)
    {
        Type immArrType = ownInvField.FieldType;
        MethodInfo? immGetItem = AccessTools.Method(immArrType, "get_Item", new[] { typeof(int) });
        if (immGetItem == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_CompOpt_GetOwnInvAt",
            typeof(ItemInventory),
            new[] { typeof(Item), typeof(int) },
            typeof(Item),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locArr = il.DeclareLocal(immArrType);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, ownInvField);
        il.Emit(OpCodes.Stloc, locArr);
        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, immGetItem);
        il.Emit(OpCodes.Ret);
        return (Func<Item, int, ItemInventory>)dm.CreateDelegate(typeof(Func<Item, int, ItemInventory>));
    }

    private static Func<StatusEffect, object?> BuildGetTargetIdentifiers(MethodInfo targetIdsGetter)
    {
        var dm = new DynamicMethod(
            "BaroTurbo_CompOpt_GetTargetIds",
            typeof(object),
            new[] { typeof(StatusEffect) },
            typeof(StatusEffect),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, targetIdsGetter);
        il.Emit(OpCodes.Ret);
        return (Func<StatusEffect, object?>)dm.CreateDelegate(typeof(Func<StatusEffect, object?>));
    }

    private static Func<object, Identifier, bool>? BuildImmutableHashSetContains(Type immHashSetType, Type ownerType, string name)
    {
        MethodInfo? containsMethod = AccessTools.Method(immHashSetType, "Contains", new[] { typeof(Identifier) });
        if (containsMethod == null) { return null; }

        var dm = new DynamicMethod(
            name,
            typeof(bool),
            new[] { typeof(object), typeof(Identifier) },
            ownerType,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, immHashSetType);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, containsMethod);
        il.Emit(OpCodes.Ret);
        return (Func<object, Identifier, bool>)dm.CreateDelegate(typeof(Func<object, Identifier, bool>));
    }

    private sealed class MotionSensorFields
    {
        public readonly FieldInfo Timer, Det, Out, FalseOut, Interval, RangeX, RangeY, Offset, MinVel, TargetChars;
        public readonly FieldInfo DetectOwn, Walls, Subs, Outposts, Humans, Pets, Monsters, IgnoreDead;
        public readonly ConstructorInfo ScanCtor;

        private MotionSensorFields(
            FieldInfo timer, FieldInfo det, FieldInfo @out, FieldInfo falseOut, FieldInfo interval,
            FieldInfo rangeX, FieldInfo rangeY, FieldInfo offset, FieldInfo minVel, FieldInfo targetChars,
            FieldInfo detectOwn, FieldInfo walls, FieldInfo subs, FieldInfo outposts,
            FieldInfo humans, FieldInfo pets, FieldInfo monsters, FieldInfo ignoreDead,
            ConstructorInfo scanCtor)
        {
            Timer = timer; Det = det; Out = @out; FalseOut = falseOut; Interval = interval;
            RangeX = rangeX; RangeY = rangeY; Offset = offset; MinVel = minVel; TargetChars = targetChars;
            DetectOwn = detectOwn; Walls = walls; Subs = subs; Outposts = outposts;
            Humans = humans; Pets = pets; Monsters = monsters; IgnoreDead = ignoreDead;
            ScanCtor = scanCtor;
        }

        private static bool IsInstField(FieldInfo? f, Type expected) =>
            f != null && !f.IsStatic && f.FieldType == expected;

        public static MotionSensorFields? TryResolve(Type msType)
        {
            FieldInfo? fTimer = AccessTools.Field(msType, "updateTimer");
            FieldInfo? fDet = AccessTools.Field(msType, "<MotionDetected>k__BackingField");
            FieldInfo? fOut = AccessTools.Field(msType, "output");
            FieldInfo? fFalseOut = AccessTools.Field(msType, "falseOutput");
            FieldInfo? fInterval = AccessTools.Field(msType, "<UpdateInterval>k__BackingField");
            FieldInfo? fRangeX = AccessTools.Field(msType, "rangeX");
            FieldInfo? fRangeY = AccessTools.Field(msType, "rangeY");
            FieldInfo? fOffset = AccessTools.Field(msType, "detectOffset");
            FieldInfo? fMinVel = AccessTools.Field(msType, "<MinimumVelocity>k__BackingField");
            FieldInfo? fTargetChars = AccessTools.Field(msType, "targetCharacters");
            FieldInfo? fDetectOwn = AccessTools.Field(msType, "<DetectOwnMotion>k__BackingField");
            FieldInfo? fWalls = AccessTools.Field(msType, "triggerFromWalls");
            FieldInfo? fSubs = AccessTools.Field(msType, "triggerFromSubs");
            FieldInfo? fOutposts = AccessTools.Field(msType, "triggerFromOutposts");
            FieldInfo? fHumans = AccessTools.Field(msType, "triggerFromHumans");
            FieldInfo? fPets = AccessTools.Field(msType, "triggerFromPets");
            FieldInfo? fMonsters = AccessTools.Field(msType, "triggerFromMonsters");
            FieldInfo? fIgnoreDead = AccessTools.Field(msType, "<IgnoreDead>k__BackingField");
            ConstructorInfo? scanCtor = typeof(MotionSensorScanState).GetConstructor(
                new[] { typeof(float), typeof(float), typeof(Vector2), typeof(float), typeof(HashSet<Identifier>), typeof(MotionSensorFlags) });

            if (!IsInstField(fTimer, typeof(float)) || !IsInstField(fDet, typeof(bool)) ||
                !IsInstField(fOut, typeof(string)) || !IsInstField(fFalseOut, typeof(string)) ||
                !IsInstField(fInterval, typeof(float)) || !IsInstField(fRangeX, typeof(float)) ||
                !IsInstField(fRangeY, typeof(float)) || !IsInstField(fOffset, typeof(Vector2)) ||
                !IsInstField(fMinVel, typeof(float)) || !IsInstField(fTargetChars, typeof(HashSet<Identifier>)) ||
                !IsInstField(fDetectOwn, typeof(bool)) || !IsInstField(fWalls, typeof(bool)) ||
                !IsInstField(fSubs, typeof(bool)) || !IsInstField(fOutposts, typeof(bool)) ||
                !IsInstField(fHumans, typeof(bool)) || !IsInstField(fPets, typeof(bool)) ||
                !IsInstField(fMonsters, typeof(bool)) || !IsInstField(fIgnoreDead, typeof(bool)) ||
                scanCtor == null)
            {
                return null;
            }

            return new MotionSensorFields(
                fTimer!, fDet!, fOut!, fFalseOut!, fInterval!,
                fRangeX!, fRangeY!, fOffset!, fMinVel!, fTargetChars!,
                fDetectOwn!, fWalls!, fSubs!, fOutposts!,
                fHumans!, fPets!, fMonsters!, fIgnoreDead!,
                scanCtor);
        }
    }

    private static void EmitMsLoadSignal(ILGenerator il, MotionSensorFields f, LocalBuilder locMs, LocalBuilder locDet, byte outSignalArgIdx)
    {
        Label lblFalse = il.DefineLabel();
        Label lblStore = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_S, outSignalArgIdx);
        il.Emit(OpCodes.Ldloc, locDet);
        il.Emit(OpCodes.Brfalse_S, lblFalse);
        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldfld, f.Out);
        il.Emit(OpCodes.Br_S, lblStore);
        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldfld, f.FalseOut);
        il.MarkLabel(lblStore);
        il.Emit(OpCodes.Stind_Ref);
    }

    private static void EmitMsStepTimerAndPackScan(ILGenerator il, MotionSensorFields f, LocalBuilder locMs, byte scanArgIdx)
    {
        LocalBuilder locTimer = il.DeclareLocal(typeof(float));
        LocalBuilder locFlags = il.DeclareLocal(typeof(int));
        Label lblRetFalse = il.DefineLabel();

        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldfld, f.Timer);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stloc, locTimer);

        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldloc, locTimer);
        il.Emit(OpCodes.Stfld, f.Timer);

        il.Emit(OpCodes.Ldloc, locTimer);
        il.Emit(OpCodes.Ldc_R4, 0.0f);
        il.Emit(OpCodes.Bgt, lblRetFalse);

        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stfld, f.Det);

        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldfld, f.Interval);
        il.Emit(OpCodes.Stfld, f.Timer);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locFlags);

        void EmitFlag(FieldInfo fBool, MotionSensorFlags bit)
        {
            Label lblNext = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, locMs);
            il.Emit(OpCodes.Ldfld, fBool);
            il.Emit(OpCodes.Brfalse_S, lblNext);
            il.Emit(OpCodes.Ldloc, locFlags);
            il.Emit(OpCodes.Ldc_I4, (int)bit);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, locFlags);
            il.MarkLabel(lblNext);
        }

        EmitFlag(f.DetectOwn, MotionSensorFlags.DetectOwnMotion);
        EmitFlag(f.Walls, MotionSensorFlags.TriggerWalls);
        EmitFlag(f.Subs, MotionSensorFlags.TriggerSubs);
        EmitFlag(f.Outposts, MotionSensorFlags.TriggerOutposts);
        EmitFlag(f.Humans, MotionSensorFlags.TriggerHumans);
        EmitFlag(f.Pets, MotionSensorFlags.TriggerPets);
        EmitFlag(f.Monsters, MotionSensorFlags.TriggerMonsters);
        EmitFlag(f.IgnoreDead, MotionSensorFlags.IgnoreDead);

        il.Emit(OpCodes.Ldarg_S, scanArgIdx);
        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldfld, f.RangeX);
        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldfld, f.RangeY);
        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldfld, f.Offset);
        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldfld, f.MinVel);
        il.Emit(OpCodes.Ldloc, locMs);
        il.Emit(OpCodes.Ldfld, f.TargetChars);
        il.Emit(OpCodes.Ldloc, locFlags);
        il.Emit(OpCodes.Conv_U1);
        il.Emit(OpCodes.Newobj, f.ScanCtor);
        il.Emit(OpCodes.Stobj, typeof(MotionSensorScanState));

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblRetFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
    }

    private static void BindMotionSensorDelegates(Type msType)
    {
        MotionSensorFields? f = MotionSensorFields.TryResolve(msType);
        if (f == null)
        {
            msReadSignal = null;
            msStepTimerAndReadScan = null;
            msStepAndReadAll = null;
            return;
        }

        var dmRead = new DynamicMethod(
            "BaroTurbo_MsReadSignal",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(string).MakeByRefType() },
            msType,
            skipVisibility: true);
        ILGenerator ilRead = dmRead.GetILGenerator();
        LocalBuilder locMsRead = ilRead.DeclareLocal(msType);
        LocalBuilder locDetRead = ilRead.DeclareLocal(typeof(bool));
        ilRead.Emit(OpCodes.Ldarg_0);
        ilRead.Emit(OpCodes.Castclass, msType);
        ilRead.Emit(OpCodes.Stloc, locMsRead);
        ilRead.Emit(OpCodes.Ldloc, locMsRead);
        ilRead.Emit(OpCodes.Ldfld, f.Det);
        ilRead.Emit(OpCodes.Stloc, locDetRead);
        EmitMsLoadSignal(ilRead, f, locMsRead, locDetRead, outSignalArgIdx: 1);
        ilRead.Emit(OpCodes.Ldloc, locDetRead);
        ilRead.Emit(OpCodes.Ret);
        msReadSignal = (MsReadSignalDelegate)dmRead.CreateDelegate(typeof(MsReadSignalDelegate));

        var dmStep = new DynamicMethod(
            "BaroTurbo_MsStepTimerAndReadScan",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(float), typeof(MotionSensorScanState).MakeByRefType() },
            msType,
            skipVisibility: true);
        ILGenerator ilStep = dmStep.GetILGenerator();
        LocalBuilder locMsStep = ilStep.DeclareLocal(msType);
        ilStep.Emit(OpCodes.Ldarg_0);
        ilStep.Emit(OpCodes.Castclass, msType);
        ilStep.Emit(OpCodes.Stloc, locMsStep);
        EmitMsStepTimerAndPackScan(ilStep, f, locMsStep, scanArgIdx: 2);
        msStepTimerAndReadScan = (MsStepTimerAndReadScanDelegate)dmStep.CreateDelegate(typeof(MsStepTimerAndReadScanDelegate));

        var dmAll = new DynamicMethod(
            "BaroTurbo_MsStepAndReadAll",
            typeof(bool),
            new[]
            {
                typeof(ItemComponent),
                typeof(float),
                typeof(string).MakeByRefType(),
                typeof(MotionSensorScanState).MakeByRefType(),
            },
            msType,
            skipVisibility: true);
        ILGenerator ilAll = dmAll.GetILGenerator();
        LocalBuilder locMsAll = ilAll.DeclareLocal(msType);
        LocalBuilder locDetAll = ilAll.DeclareLocal(typeof(bool));
        ilAll.Emit(OpCodes.Ldarg_0);
        ilAll.Emit(OpCodes.Castclass, msType);
        ilAll.Emit(OpCodes.Stloc, locMsAll);
        ilAll.Emit(OpCodes.Ldloc, locMsAll);
        ilAll.Emit(OpCodes.Ldfld, f.Det);
        ilAll.Emit(OpCodes.Stloc, locDetAll);
        EmitMsLoadSignal(ilAll, f, locMsAll, locDetAll, outSignalArgIdx: 2);
        EmitMsStepTimerAndPackScan(ilAll, f, locMsAll, scanArgIdx: 3);
        msStepAndReadAll = (MsStepAndReadAllDelegate)dmAll.CreateDelegate(typeof(MsStepAndReadAllDelegate));
    }

#if CLIENT
    private static Func<object, float>? BuildItemSoundGetRange(Type itemSoundType)
    {
        MethodInfo? getter = AccessTools.PropertyGetter(itemSoundType, "Range");
        if (getter == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_ItemSoundGetRange",
            typeof(float),
            new[] { typeof(object) },
            itemSoundType,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, itemSoundType);
        il.Emit(OpCodes.Callvirt, getter);
        il.Emit(OpCodes.Ret);
        return (Func<object, float>)dm.CreateDelegate(typeof(Func<object, float>));
    }

    private static Func<ItemComponent, ActionType, bool>? BuildIsManualSelectionMode(FieldInfo fSelModes)
    {
        Type dictType = fSelModes.FieldType;
        Type enumType = dictType.GetGenericArguments()[1];
        MethodInfo? getItem = AccessTools.Method(dictType, "get_Item", new[] { typeof(ActionType) });
        if (getItem == null) { return null; }
        int manualVal = Convert.ToInt32(Enum.Parse(enumType, "Manual"));

        var dm = new DynamicMethod(
            "BaroTurbo_IsManualSoundMode",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(ActionType) },
            typeof(ItemComponent),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fSelModes);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, getItem);
        il.Emit(OpCodes.Ldc_I4, manualVal);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);
        return (Func<ItemComponent, ActionType, bool>)dm.CreateDelegate(typeof(Func<ItemComponent, ActionType, bool>));
    }

    private static Func<ItemComponent, ActionType, object, bool>? BuildManualSoundIndexChanged(FieldInfo fSounds, Type itemSoundType)
    {
        Type dictType = fSounds.FieldType;
        Type listType = dictType.GetGenericArguments()[1];
        MethodInfo? dictGet = AccessTools.Method(dictType, "get_Item", new[] { typeof(ActionType) });
        MethodInfo? listIndexOf = AccessTools.Method(listType, "IndexOf", new[] { itemSoundType });
        MethodInfo? listGetCount = AccessTools.PropertyGetter(listType, "Count");
        MethodInfo? getManual = AccessTools.PropertyGetter(typeof(ItemComponent), nameof(ItemComponent.ManuallySelectedSound));
        MethodInfo? mathClamp = AccessTools.Method(typeof(Math), nameof(Math.Clamp), new[] { typeof(int), typeof(int), typeof(int) });
        if (dictGet == null || listIndexOf == null || listGetCount == null || getManual == null || mathClamp == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_ManualSoundIndexChanged",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(ActionType), typeof(object) },
            typeof(ItemComponent),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locList = il.DeclareLocal(listType);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fSounds);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, dictGet);
        il.Emit(OpCodes.Stloc, locList);

        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Castclass, itemSoundType);
        il.Emit(OpCodes.Callvirt, listIndexOf);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, getManual);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Callvirt, listGetCount);
        il.Emit(OpCodes.Call, mathClamp);

        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);
        return (Func<ItemComponent, ActionType, object, bool>)dm.CreateDelegate(typeof(Func<ItemComponent, ActionType, object, bool>));
    }

    private static Func<ItemComponent, ActionType, Character?, object?>? BuildPickSoundOrPlayAll(
        FieldInfo fSounds,
        FieldInfo fSelModes,
        Type itemSoundType)
    {
        Type soundsDictType = fSounds.FieldType;
        Type listType = soundsDictType.GetGenericArguments()[1];
        Type modesDictType = fSelModes.FieldType;
        Type modeEnumType = modesDictType.GetGenericArguments()[1];

        MethodInfo? soundsGet = AccessTools.Method(soundsDictType, "get_Item", new[] { typeof(ActionType) });
        MethodInfo? modesGet = AccessTools.Method(modesDictType, "get_Item", new[] { typeof(ActionType) });
        MethodInfo? listCount = AccessTools.PropertyGetter(listType, "Count");
        MethodInfo? listGetItem = AccessTools.Method(listType, "get_Item", new[] { typeof(int) });
        MethodInfo? getManual = AccessTools.PropertyGetter(typeof(ItemComponent), nameof(ItemComponent.ManuallySelectedSound));
        MethodInfo? icGetItem = AccessTools.PropertyGetter(typeof(ItemComponent), nameof(ItemComponent.Item));
        FieldInfo? entityIdField = AccessTools.Field(typeof(Entity), nameof(Entity.ID));
        MethodInfo? randInt = AccessTools.Method(typeof(Rand), nameof(Rand.Int), new[] { typeof(int), typeof(Rand.RandSync) });
        MethodInfo? mathClamp = AccessTools.Method(typeof(Math), nameof(Math.Clamp), new[] { typeof(int), typeof(int), typeof(int) });
        MethodInfo? playSingleHelper = AccessTools.Method(typeof(ComponentSleepAndMotionSensorOpt), nameof(PlayAllElementBridge));

        if (soundsGet == null || modesGet == null || listCount == null || listGetItem == null ||
            getManual == null || icGetItem == null || entityIdField == null || randInt == null ||
            mathClamp == null || playSingleHelper == null)
        {
            return null;
        }

        int modeCharSpec = Convert.ToInt32(Enum.Parse(modeEnumType, "CharacterSpecific"));
        int modeItemSpec = Convert.ToInt32(Enum.Parse(modeEnumType, "ItemSpecific"));
        int modeAll = Convert.ToInt32(Enum.Parse(modeEnumType, "All"));
        int modeManual = Convert.ToInt32(Enum.Parse(modeEnumType, "Manual"));

        var dm = new DynamicMethod(
            "BaroTurbo_PickItemSoundOrPlayAll",
            typeof(object),
            new[] { typeof(ItemComponent), typeof(ActionType), typeof(Character) },
            typeof(ItemComponent),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locList = il.DeclareLocal(listType);
        LocalBuilder locCount = il.DeclareLocal(typeof(int));
        LocalBuilder locMode = il.DeclareLocal(typeof(int));
        LocalBuilder locIdx = il.DeclareLocal(typeof(int));

        Label lblCheckItemSpec = il.DefineLabel();
        Label lblCheckAll = il.DefineLabel();
        Label lblCheckManual = il.DefineLabel();
        Label lblRandom = il.DefineLabel();
        Label lblReturnIndex = il.DefineLabel();
        Label lblAllLoop = il.DefineLabel();
        Label lblAllCheck = il.DefineLabel();
        Label lblReturnNull = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fSounds);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, soundsGet);
        il.Emit(OpCodes.Stloc, locList);

        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Callvirt, listCount);
        il.Emit(OpCodes.Stloc, locCount);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble, lblReturnNull);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fSelModes);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, modesGet);
        il.Emit(OpCodes.Stloc, locMode);

        il.Emit(OpCodes.Ldloc, locMode);
        il.Emit(OpCodes.Ldc_I4, modeCharSpec);
        il.Emit(OpCodes.Bne_Un, lblCheckItemSpec);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Brfalse, lblCheckItemSpec);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldfld, entityIdField);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Rem);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br, lblReturnIndex);

        il.MarkLabel(lblCheckItemSpec);
        il.Emit(OpCodes.Ldloc, locMode);
        il.Emit(OpCodes.Ldc_I4, modeItemSpec);
        il.Emit(OpCodes.Bne_Un, lblCheckAll);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, icGetItem);
        il.Emit(OpCodes.Ldfld, entityIdField);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Rem);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br, lblReturnIndex);

        il.MarkLabel(lblCheckAll);
        il.Emit(OpCodes.Ldloc, locMode);
        il.Emit(OpCodes.Ldc_I4, modeAll);
        il.Emit(OpCodes.Bne_Un, lblCheckManual);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br, lblAllCheck);

        il.MarkLabel(lblAllLoop);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Callvirt, listGetItem);
        il.Emit(OpCodes.Call, playSingleHelper);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblAllCheck);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Blt, lblAllLoop);
        il.Emit(OpCodes.Br, lblReturnNull);

        il.MarkLabel(lblCheckManual);
        il.Emit(OpCodes.Ldloc, locMode);
        il.Emit(OpCodes.Ldc_I4, modeManual);
        il.Emit(OpCodes.Bne_Un, lblRandom);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, getManual);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Call, mathClamp);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br, lblReturnIndex);

        il.MarkLabel(lblRandom);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, randInt);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblReturnIndex);
        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Callvirt, listGetItem);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblReturnNull);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);

        return (Func<ItemComponent, ActionType, Character?, object?>)dm.CreateDelegate(
            typeof(Func<ItemComponent, ActionType, Character?, object?>));
    }

    internal static void PlayAllElementBridge(ItemComponent ic, object itemSound)
    {
        Item item = ic.Item;
        PlaySingleItemSoundSafe(ic, item, itemSound, item.WorldPosition, GameMain.SoundManager.ListenerPosition);
    }

    private static OnActiveSoundMeta? ExtractOnActiveSoundMeta(ItemComponent ic)
    {
        if (icSoundsField?.GetValue(ic) is not System.Collections.IDictionary dict ||
            !dict.Contains(ActionType.OnActive) ||
            dict[ActionType.OnActive] is not System.Collections.IList list)
        {
            return null;
        }
        int count = list.Count;
        if (count <= 0) { return null; }

        var getRoundSound = itemSoundGetRoundSound;
        var getRange = itemSoundGetRange;
        var getLoop = itemSoundGetLoop;
        if (getRoundSound == null || getRange == null || getLoop == null) { return null; }

        float maxRange = 0.0f;
        bool allLoop = true;
        var sounds = new Sound?[count];
        var ranges = new float[count];

        for (int i = 0; i < count; i++)
        {
            object? elem = list[i];
            if (elem == null) { continue; }
            float range = getRange(elem);
            ranges[i] = range;
            if (range > maxRange) { maxRange = range; }
            if (!getLoop(elem)) { allLoop = false; }
            sounds[i] = getRoundSound(elem)?.Sound;
        }

        return new OnActiveSoundMeta(maxRange, allLoop, sounds, ranges);
    }
#endif
}
