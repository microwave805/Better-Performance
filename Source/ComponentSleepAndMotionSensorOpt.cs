using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Extensions;
using Barotrauma.Items.Components;
#if CLIENT
using Barotrauma.Lights;
using Barotrauma.Particles;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework.Graphics;
#endif
using FarseerPhysics;
using FarseerPhysics.Dynamics;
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
#endif

    private const double LoopingSoundRetryBackoffSeconds = 0.5;
    private const float SoundPosEpsSq = 1e-4f;
    private const float SoundGainEps = 1e-4f;

    private enum FastCondKind : byte
    {
        Fallback = 0,
        PowerTransferOverload = 1,
        ItemConditionPercentage = 2,
        PoweredVoltage = 3,
        DockingPortDocked = 4,
        PowerContainerRechargeRatio = 5,
        PowerContainerCurrPower = 6,
        ItemContainerNonBrokenCount = 7,
        ItemCondition = 8,
        ContainedItemConditionPercentage = 9,
        ContainedItemCondition = 10,
        ControllerState = 11,
        EngineCurrentVolume = 12,
        RepairableStressMult = 13,
    }

    private enum UpdateCompKind : byte
    {
        Other = 0,
        Light = 1,
        Repairable = 2,
        Door = 3,
        Vent = 4,
        PowerTransfer = 5,
        Relay = 6,
        PowerContainer = 7,
        MotionSensor = 8,
        WaterDetector = 9,
        Delay = 10,
        BoolOp = 11,
    }

    private enum SignalRecvKind : byte
    {
        Generic = 0,
        Door = 1,
        Light = 2,
        BoolOp = 3,
        Not = 4,
    }

    private struct SignalRecvSlot
    {
        public ItemComponent Comp;
        public SignalRecvKind Kind;
    }

    private struct FastActiveCond
    {
        public FastCondKind Kind;
        public PropertyConditional Cond;
        public ItemComponent? TargetComp;
        public PropertyConditional.ComparisonOperatorType Op;
        public float FloatVal;
        public bool BoolVal;
        public bool IsNotEquals;
    }

    private sealed class ItemFastMeta : ItemOwned
    {
        // Cached output connections (Item.connections dictionary is immutable after Item ctor)
        public readonly Connection? StateOutConn;
        public readonly Connection? ConditionOutConn;
        public readonly Connection? SignalOutConn;
        public readonly Connection? PowerValOutConn;
        public readonly Connection? LoadValOutConn;
        public readonly Connection? WaterPctConn;
        public readonly Connection? HighPressureConn;
        public readonly Connection? ChargeConn;
        public readonly Connection? ChargePctConn;
        public readonly Connection? ChargeRateConn;
        public readonly Connection? FuelOutConn;
        public readonly Connection? FuelPctLeftConn;

        public ItemComponent[] StressComponents = Array.Empty<ItemComponent>();
        public int StressCompCountSnapshot = -1;

        public Vent[] IntakeVents = Array.Empty<Vent>();
        public int LinkedListVersion = int.MinValue;

        public bool PtNeedsRefreshConnections = true;
        public int PrevRelayPowerInt = int.MinValue;
        public string? PrevRelayPowerStr;
        public int PrevRelayLoadInt = int.MinValue;
        public string? PrevRelayLoadStr;

        public int PrevPcPower = int.MinValue;
        public string? PrevPcPowerStr;
        public int PrevPcLoad = int.MinValue;
        public string? PrevPcLoadStr;
        public int PrevPcCharge = int.MinValue;
        public string? PrevPcChargeStr;
        public int PrevPcChargePct = int.MinValue;
        public string? PrevPcChargePctStr;
        public int PrevPcChargeRate = int.MinValue;
        public string? PrevPcChargeRateStr;

        public int PrevReactorPower = int.MinValue;
        public string? PrevReactorPowerStr;
        public int PrevReactorLoad = int.MinValue;
        public string? PrevReactorLoadStr;
        public int PrevReactorFuel = int.MinValue;
        public string? PrevReactorFuelStr;
        public int PrevReactorFuelPct = int.MinValue;
        public string? PrevReactorFuelPctStr;

        public FastActiveCond[]?[]? ActiveCondsBySlot;
        public int ActiveCondCompCountSnapshot = -1;

        public byte[] UpdateCompKinds = Array.Empty<byte>();
        public int UpdateCompListVersion = int.MinValue;

        // Pre-filtered & classified Signal receivers (skips Holdable/ConnectionPanel/Repairable no-ops)
        public SignalRecvSlot[] SignalReceivers = Array.Empty<SignalRecvSlot>();
        public int AllCompListVersion = int.MinValue;

#if CLIENT
        public LightComponent? CachedLightOwner;
        public bool LightTransformInitialized;
        public Vector2 LastLightItemPos;
        public float LastLightItemRot;
        public float LastLightRot;
        public float LastLightScale;
        public SpriteEffects LastLightSpriteEffects;
        public Vector2 LastLightOffset;
        public bool LastLightFlippedX;
        public bool LastLightFlippedY;
        public Color LastAppliedLightColor;
        public float LastAppliedBrightness = -1f;
        public bool LastAppliedLightEnabled;

        public bool RepEmitterRangeComputed;
        public float RepMinEmitterCond;
        public float RepMaxEmitterCond;
        public int RepEmitterCountSnapshot = -1;
#endif

        public ItemFastMeta(Item item, Dictionary<string, Connection>? conns) : base(item)
        {
            if (conns != null)
            {
                conns.TryGetValue("state_out", out StateOutConn);
                conns.TryGetValue("condition_out", out ConditionOutConn);
                conns.TryGetValue("signal_out", out SignalOutConn);
                conns.TryGetValue("power_value_out", out PowerValOutConn);
                conns.TryGetValue("load_value_out", out LoadValOutConn);
                conns.TryGetValue("water_%", out WaterPctConn);
                conns.TryGetValue("high_pressure", out HighPressureConn);
                conns.TryGetValue("charge", out ChargeConn);
                conns.TryGetValue("charge_%", out ChargePctConn);
                conns.TryGetValue("charge_rate", out ChargeRateConn);
                conns.TryGetValue("fuel_out", out FuelOutConn);
                conns.TryGetValue("fuel_percentage_left", out FuelPctLeftConn);
            }
        }
    }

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
    private delegate bool MsStepAndReadAllDelegate(ItemComponent ms, float deltaTime, out string? signalOut, out bool motionDetected, ref MotionSensorScanState scan);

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

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "connectedSubs")]
    private static extern ref HashSet<Submarine> SubConnectedSubs(Submarine sub);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevAvailableFuel")]
    private static extern ref float ReactorPrevAvailableFuel(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastUserWasTryingToBlowUpReactor")]
    private static extern ref bool ReactorLastUserTryingToBlowUp(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "unsentChanges")]
    private static extern ref bool ReactorUnsentChanges(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastUser")]
    private static extern ref Character? ReactorLastUser(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "autoTemp")]
    private static extern ref bool ReactorAutoTemp(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_LastAIUser")]
    private static extern void ReactorSetLastAIUser(ReactorBase reactor, Character? value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_PowerGenerationRate")]
    private static extern float ReactorGetPowerGenRate(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_PowerGenerationRate")]
    private static extern void ReactorSetPowerGenRate(ReactorBase reactor, float value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_OutputControlRate")]
    private static extern float ReactorGetOutputControlRate(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_OutputControlRate")]
    private static extern void ReactorSetOutputControlRate(ReactorBase reactor, float value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_TargetPowerGenerationRate")]
    private static extern float ReactorGetTargetPowerGenRate(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_TargetPowerGenerationRate")]
    private static extern void ReactorSetTargetPowerGenRate(ReactorBase reactor, float value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_TargetOutputControlRate")]
    private static extern float ReactorGetTargetOutputControlRate(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_TargetOutputControlRate")]
    private static extern void ReactorSetTargetOutputControlRate(ReactorBase reactor, float value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_PowerGenerationRateWhenPoweredDown")]
    private static extern float ReactorGetPowerGenRateWhenDown(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_OutputRateWhenPoweredDown")]
    private static extern float ReactorGetOutputRateWhenDown(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetCurrentFuelConsumption")]
    private static extern float ReactorGetCurrentFuelConsumption(ReactorBase reactor, float deltaTime);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetMaxOutput")]
    private static extern float ReactorGetMaxOutput(ReactorBase reactor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateNetworkEvents")]
    private static extern void ReactorUpdateNetworkEvents(ReactorBase reactor, float deltaTime);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateGraphs")]
    private static extern void ReactorUpdateGraphs(ReactorBase reactor, float deltaTime);
#endif

    private static readonly string[] SmallIntStrings = BuildSmallIntStrings(101);

    private static string[] BuildSmallIntStrings(int count)
    {
        var arr = new string[count];
        for (int i = 0; i < count; i++) { arr[i] = i.ToString(); }
        return arr;
    }

    private delegate Signal SignalFactoryDelegate(string value, int stepsTaken, Character? sender, Item? source, float power, float strength);
    private static SignalFactoryDelegate? makeSignal;

    private static bool noExternalSignalPatches;
    private static bool canDirectItemApplySE;
    private static bool canDirectItemApplySEs;
    private static bool canDirectItemCompApplySEs;
    private static uint directUpdateMask;
    private static uint directRecvMask;

    private static MethodInfo? trackedItemSendMethod;
    private static MethodInfo? trackedConnSendMethod;
    private static MethodInfo? trackedItemApplySEMethod;
    private static MethodInfo? trackedItemApplySEsMethod;
    private static MethodInfo? trackedItemCompApplySEsMethod;
    private static MethodInfo? trackedReactorBaseUpdateMethod;
    private static bool canFastReactorBase;
    private static readonly MethodInfo?[] trackedCompUpdateMethods = new MethodInfo?[12];
    private static readonly MethodInfo?[] trackedCompRecvMethods = new MethodInfo?[5];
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

    private static AccessTools.FieldRef<Item, Dictionary<string, Connection>?>? itemConnectionsRef;
    private static AccessTools.FieldRef<Item, bool[]>? itemHasStatusEffectsRef;
    private static AccessTools.FieldRef<Item, List<ItemComponent>>? itemUpdateableCompsRef;
    private static AccessTools.FieldRef<Item, ConcurrentQueue<float>?>? itemImpactQueueRef;
    private static AccessTools.FieldRef<Item, bool>? itemIsDroppedStackOwnerRef;
    private static AccessTools.FieldRef<Item, List<Item>?>? itemDroppedStackRef;
    private static AccessTools.FieldRef<Item, AITarget?>? itemAiTargetRef;
    private static AccessTools.FieldRef<Item, Inventory?>? itemParentInventoryRef;
    private static AccessTools.FieldRef<Item, bool>? itemHasInWaterSERef;
    private static AccessTools.FieldRef<Item, bool>? itemHasNotInWaterSERef;
    private static AccessTools.FieldRef<Item, bool>? itemInWaterRef;
    private static AccessTools.FieldRef<Item, bool>? itemInWaterProofContainerRef;
    private static AccessTools.FieldRef<Item, bool>? itemTransformDirtyRef;
    private static AccessTools.FieldRef<Item, float>? itemConditionRef;
    private static AccessTools.FieldRef<Item, List<ISerializableEntity>>? itemTargetsRef;
    private static AccessTools.FieldRef<Item, List<ISerializableEntity>>? itemAllPropertyObjectsRef;
    private static AccessTools.FieldRef<Item, Dictionary<ActionType, List<StatusEffect>>?>? itemStatusEffectListsRef;
    private static AccessTools.FieldRef<ItemComponent, Dictionary<ActionType, List<StatusEffect>>?>? icStatusEffectListsRef;
    private static Action<Item, float>? callItemUpdateNetPosition;
    private static Action<Item>? callItemApplyWaterForces;
#if CLIENT
    private static Action<Item>? callItemSplash;
    private static Action<Item>? callItemClearPositionBuffer;
#endif

    private static AccessTools.FieldRef<Connection, HashSet<Wire>>? connectionWiresRef;
    private static AccessTools.FieldRef<Connection, Signal>? connectionLastSentRef;
    private static AccessTools.FieldRef<Connection, Signal>? connectionLastRecvRef;
    private static AccessTools.FieldRef<Connection, bool>? connectionEnumeratingWiresRef;
    private static AccessTools.FieldRef<Connection, HashSet<Wire>>? connectionRemovedWiresRef;

    private static AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]>? inventorySlotsRef;
    private static AccessTools.FieldRef<Inventory.ItemSlot, List<Item>>? itemSlotItemsRef;
    private static Func<Item, int>? getOwnInventoriesCount;
    private static Func<Item, int, ItemInventory>? getOwnInventoryAt;

    private static Func<StatusEffect, object?>? getTargetIdentifiers;
    private static Func<object, Identifier, bool>? targetIdSetContains;

    private static AccessTools.FieldRef<Powered, Connection?>? poweredPowerInRef;
    private static AccessTools.FieldRef<Powered, List<Connection>>? poweredPowerOutsRef;
    private static AccessTools.FieldRef<Powered, float>? poweredVoltageRef;
    private static AccessTools.FieldRef<Powered, float>? poweredMinVoltageRef;
    private static AccessTools.FieldRef<Powered, float>? poweredCurrPowerConsumptionRef;
#if CLIENT
    private static AccessTools.FieldRef<Powered, RoundSound?>? poweredPowerOnSoundRef;
    private static AccessTools.FieldRef<Powered, bool>? poweredPowerOnSoundPlayedRef;
#endif

    private static AccessTools.FieldRef<List<MapEntity>, int>? linkedListVersionRef;
    private static AccessTools.FieldRef<List<ItemComponent>, int>? compListVersionRef;

    private static AccessTools.FieldRef<Door, bool>? doorIsBrokenRef;
    private static AccessTools.FieldRef<Door, bool>? doorIsOpenRef;
    private static AccessTools.FieldRef<Door, float>? doorOpenStateRef;
    private static AccessTools.FieldRef<Door, float>? doorLastOpenStateRef;
    private static AccessTools.FieldRef<Door, float>? doorToggleCooldownRef;
    private static AccessTools.FieldRef<Door, float>? doorDamageSoundCooldownRef;
    private static AccessTools.FieldRef<Door, Gap?>? doorLinkedGapRef;
#if CLIENT
    private static AccessTools.FieldRef<Door, float>? doorShakeTimerRef;
    private static AccessTools.FieldRef<Door, Vector2>? doorShakePosRef;
    private static AccessTools.FieldRef<Door, float>? doorLastConvexHullStateRef;
#endif

    private static AccessTools.FieldRef<LightComponent, float>? lightBrightnessRef;
    private static AccessTools.FieldRef<LightComponent, Turret?>? lightTurretRef;
#if CLIENT
    private static AccessTools.FieldRef<LightComponent, float>? lightColorMultiplierRef;
    private static Action<LightComponent>? callLightSetTransform;
    private static Action<LightComponent, bool, float>? callLightSetState;
#endif

    private static AccessTools.FieldRef<Repairable, bool>? repairableIsTinkeringRef;
    private static AccessTools.FieldRef<Repairable, int>? repairablePrevSentCondRef;
    private static AccessTools.FieldRef<Repairable, string?>? repairableCondSignalRef;
    private static AccessTools.FieldRef<Repairable, int>? repairableUpdateDetCounterRef;
    private static AccessTools.FieldRef<Repairable, float>? repairableForceDetTimerRef;
    private static AccessTools.FieldRef<Repairable, float>? repairableStressMultRef;
    private static Action<Repairable, float>? callRepairableUpdateDeterioration;
    private static Type? deteriorateUnderStressType;
    private static Func<ItemComponent, float>? getStressCurrentStress;
#if CLIENT
    private static Type? tutorialModeType;
    private static AccessTools.FieldRef<Repairable, List<ParticleEmitter>>? repairableEmittersRef;
    private static AccessTools.FieldRef<Repairable, List<Vector2>>? repairableEmitterRangesRef;
    private static AccessTools.FieldRef<Repairable, SoundChannel?>? repairableSoundChannelRef;
    private static AccessTools.FieldRef<Repairable, Repairable.FixActions>? repairableReqActionRef;
#endif

    private static Type? motionSensorType;
    private static MsReadSignalDelegate? msReadSignal;
    private static MsStepTimerAndReadScanDelegate? msStepTimerAndReadScan;
    private static MsStepAndReadAllDelegate? msStepAndReadAll;
    private static Action<ItemComponent, bool>? msSetMotionDetected;

    private static AccessTools.FieldRef<Vent, float>? ventOxygenFlowRef;
    private static AccessTools.FieldRef<Vent, float>? ventOxygenFlowFromOthersRef;
    private static AccessTools.FieldRef<Vent, bool>? ventHasAutoLinkedRef;
    private static AccessTools.FieldRef<Vent, double>? ventLastOxygenFlowTimeRef;
    private static AccessTools.FieldRef<Vent, float>? ventSmoothedFlowRef;
    private static Action<Vent>? callVentLinkToVents;

    private static AccessTools.FieldRef<PowerTransfer, Dictionary<Connection, bool>>? ptConnDirtyRef;
    private static AccessTools.FieldRef<PowerTransfer, bool>? ptIsBrokenRef;
    private static AccessTools.FieldRef<PowerTransfer, float>? ptPowerLoadRef;
    private static AccessTools.FieldRef<PowerTransfer, float>? ptExtraLoadRef;
    private static AccessTools.FieldRef<PowerTransfer, float>? ptExtraLoadSetTimeRef;
    private static AccessTools.FieldRef<PowerTransfer, int>? ptPrevSentPowerRef;
    private static AccessTools.FieldRef<PowerTransfer, string?>? ptPowerSignalRef;
    private static AccessTools.FieldRef<PowerTransfer, int>? ptPrevSentLoadRef;
    private static AccessTools.FieldRef<PowerTransfer, string?>? ptLoadSignalRef;
    private static Action<PowerTransfer>? callPtRefreshConnections;
    private static Action<PowerTransfer, float>? callPtUpdateOvervoltage;

    private static Type? relayType;
    private static Func<PowerTransfer, bool>? relayGetIsOn;

    private static Type? waterDetectorType;
    private static Func<ItemComponent, int>? wdGetPrevPct;
    private static Action<ItemComponent, int>? wdSetPrevPct;
    private static Func<ItemComponent, string?>? wdGetPctSig;
    private static Action<ItemComponent, string?>? wdSetPctSig;
    private static Func<ItemComponent, bool>? wdGetIsInWater;
    private static Action<ItemComponent, bool>? wdSetIsInWater;
    private static Func<ItemComponent, float>? wdGetDelay;
    private static Action<ItemComponent, float>? wdSetDelay;
    private static Func<ItemComponent, string?>? wdGetOutput;
    private static Func<ItemComponent, string?>? wdGetFalseOutput;

    private static AccessTools.FieldRef<PowerContainer, float>? pcAdjustedCapRef;
    private static AccessTools.FieldRef<PowerContainer, float>? pcChargeRef;
    private static AccessTools.FieldRef<PowerContainer, float>? pcLastSentChargeRef;
    private static AccessTools.FieldRef<PowerContainer, float>? pcRechargeSpeedRef;
    private static AccessTools.FieldRef<PowerContainer, float>? pcMaxRechargeSpeedRef;
    private static AccessTools.FieldRef<PowerContainer, bool>? pcIsRunningRef;

    private static Type? delayType;
    private static Func<ItemComponent, int>? delayGetQueueCount;
    private static Action<ItemComponent, Connection>? delayStepAndSend;

    private static Type? boolOpType;
    private static Func<ItemComponent, float[]>? boolOpGetTimeSince;
    private static Func<ItemComponent, float>? boolOpGetTimeFrame;
    private static Func<ItemComponent, Character?[]>? boolOpGetSenders;
    private static Func<ItemComponent, string?>? boolOpGetOutput;
    private static Func<ItemComponent, string?>? boolOpGetFalseOutput;
    private static Func<ItemComponent, int, bool>? boolOpCallGetOutput;
    private static Type? notCompType;
    private static Action<ItemComponent, bool>? notSetSignalReceived;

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

    private static readonly ItemIdTable<ItemFastMeta> itemMetaTable = new();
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

    internal static int PtDirtyEpoch;
    internal static long DoorSteadyHits;
    internal static long LightSteadyHits;
    internal static long RepairableFastHits;
    internal static long MotionSensorFastScans;
    internal static long MotionSensorBroadphaseSkips;
    internal static long VentCachedHits;
    internal static long PowerTransferFastHits;
    internal static long RelayFastHits;
    internal static long WaterDetectorFastHits;
    internal static long PowerContainerFastHits;
    internal static long BoolDelayFastHits;
    internal static long ConnFastSends;
    internal static long DirectSignalBypasses;
    internal static long NoopReceiverSkips;
    internal static long ItemApplySEFastHits;
    internal static long ItemCompApplySEsFastHits;
    internal static long ItemFastCondHits;
    internal static long ExplosionItemLoopSkips;
    internal static long ReactorBaseFastHits;
    internal static bool ExplosionTranspilerApplied;
#if CLIENT
    internal static long ClientSoundRetryThrottled;
    internal static long ClientSoundOpenAlSkips;
    internal static long ClientSoundRangeCulled;
    internal static long ItemLabelScrollCacheHits;
#endif

    public string Name => "ComponentSleepAndMotionSensorOpt";
    public int PatchedCount => patchedCount;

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
        noExternalSignalPatches = trackedItemSendMethod != null &&
                                  trackedConnSendMethod != null &&
                                  PatchSafety.HasOnlyKnownPatches(trackedItemSendMethod, PatchAllow.LuaCs) &&
                                  PatchSafety.HasOnlyKnownPatches(trackedConnSendMethod, PatchAllow.LuaCs);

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

        uint uMask = 0;
        for (int k = 1; k < trackedCompUpdateMethods.Length; k++)
        {
            MethodInfo? m = trackedCompUpdateMethods[k];
#if CLIENT
            PatchAllow allow = k == (int)UpdateCompKind.Light
                ? PatchAllow.LuaCs | PatchAllow.RadioSelfLight
                : PatchAllow.LuaCs;
            bool allowed = PatchSafety.HasOnlyKnownPatches(m, allow);
#else
            bool allowed = PatchSafety.HasOnlyKnownPatches(m, PatchAllow.LuaCs);
#endif
            if (m != null && allowed)
            {
                uMask |= 1u << k;
            }
        }
        directUpdateMask = uMask;

        uint rMask = 0;
        for (int k = 1; k < trackedCompRecvMethods.Length; k++)
        {
            MethodInfo? m = trackedCompRecvMethods[k];
            if (m != null && PatchSafety.HasOnlyKnownPatches(m, PatchAllow.LuaCs))
            {
                rMask |= 1u << k;
            }
        }
        directRecvMask = rMask;
        canFastReactorBase = PatchSafety.HasOnlyKnownPatches(trackedReactorBaseUpdateMethod, PatchAllow.LuaCs);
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

        itemMetaTable.Init();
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
            makeSignal = BuildMakeSignal();

            itemConnectionsRef = AccessTools.FieldRefAccess<Item, Dictionary<string, Connection>?>("connections");
            connectionWiresRef = AccessTools.FieldRefAccess<Connection, HashSet<Wire>>("wires");
            connectionLastSentRef = AccessTools.FieldRefAccess<Connection, Signal>("<LastSentSignal>k__BackingField");
            connectionLastRecvRef = AccessTools.FieldRefAccess<Connection, Signal>("<LastReceivedSignal>k__BackingField");
            connectionEnumeratingWiresRef = AccessTools.FieldRefAccess<Connection, bool>("enumeratingWires");
            connectionRemovedWiresRef = AccessTools.FieldRefAccess<Connection, HashSet<Wire>>("removedWires");

            inventorySlotsRef = AccessTools.FieldRefAccess<Inventory, Inventory.ItemSlot[]>("slots");
            itemSlotItemsRef = AccessTools.FieldRefAccess<Inventory.ItemSlot, List<Item>>("items");
            FieldInfo? ownInvField = AccessTools.Field(typeof(Item), nameof(Item.OwnInventories));
            if (ownInvField != null)
            {
                getOwnInventoriesCount = BuildGetOwnInventoriesCount(ownInvField);
                getOwnInventoryAt = BuildGetOwnInventoryAt(ownInvField);
            }

            poweredPowerInRef = AccessTools.FieldRefAccess<Powered, Connection?>("powerIn");
            poweredPowerOutsRef = AccessTools.FieldRefAccess<Powered, List<Connection>>("powerOuts");
            poweredVoltageRef = AccessTools.FieldRefAccess<Powered, float>("voltage");
            poweredMinVoltageRef = AccessTools.FieldRefAccess<Powered, float>("minVoltage");
            poweredCurrPowerConsumptionRef = AccessTools.FieldRefAccess<Powered, float>("currPowerConsumption");
            compListVersionRef = AccessTools.FieldRefAccess<List<ItemComponent>, int>("_version");
#if CLIENT
            poweredPowerOnSoundRef = AccessTools.FieldRefAccess<Powered, RoundSound?>("powerOnSound");
            poweredPowerOnSoundPlayedRef = AccessTools.FieldRefAccess<Powered, bool>("powerOnSoundPlayed");
#endif
            linkedListVersionRef = AccessTools.FieldRefAccess<List<MapEntity>, int>("_version");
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
            doorIsBrokenRef = AccessTools.FieldRefAccess<Door, bool>("isBroken");
            doorIsOpenRef = AccessTools.FieldRefAccess<Door, bool>("isOpen");
            doorOpenStateRef = AccessTools.FieldRefAccess<Door, float>("openState");
            doorLastOpenStateRef = AccessTools.FieldRefAccess<Door, float>("lastOpenState");
            doorToggleCooldownRef = AccessTools.FieldRefAccess<Door, float>("toggleCooldownTimer");
            doorDamageSoundCooldownRef = AccessTools.FieldRefAccess<Door, float>("damageSoundCooldown");
            doorLinkedGapRef = AccessTools.FieldRefAccess<Door, Gap?>("linkedGap");
#if CLIENT
            doorShakeTimerRef = AccessTools.FieldRefAccess<Door, float>("shakeTimer");
            doorShakePosRef = AccessTools.FieldRefAccess<Door, Vector2>("shakePos");
            doorLastConvexHullStateRef = AccessTools.FieldRefAccess<Door, float>("lastConvexHullState");
#endif
            MethodInfo? mDoorUpdate = AccessTools.Method(typeof(Door), nameof(Door.Update), new[] { typeof(float), typeof(Camera) });
            if (mDoorUpdate != null && makeSignal != null && itemConnectionsRef != null && connectionWiresRef != null && connectionLastSentRef != null)
            {
                harmony.Patch(mDoorUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_Door_Update)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Door) bind failed: {ex.Message}");
        }

        try
        {
            lightBrightnessRef = AccessTools.FieldRefAccess<LightComponent, float>("lightBrightness");
            lightTurretRef = AccessTools.FieldRefAccess<LightComponent, Turret?>("turret");
            bool lightClientReady = true;
#if CLIENT
            lightColorMultiplierRef = AccessTools.FieldRefAccess<LightComponent, float>("lightColorMultiplier");
            MethodInfo? mLightTransform = AccessTools.Method(typeof(LightComponent), "SetLightSourceTransformProjSpecific", Type.EmptyTypes);
            MethodInfo? mLightState = AccessTools.Method(typeof(LightComponent), "SetLightSourceState", new[] { typeof(bool), typeof(float) });
            if (mLightTransform != null) { callLightSetTransform = (Action<LightComponent>)Delegate.CreateDelegate(typeof(Action<LightComponent>), mLightTransform); }
            if (mLightState != null) { callLightSetState = (Action<LightComponent, bool, float>)Delegate.CreateDelegate(typeof(Action<LightComponent, bool, float>), mLightState); }
            lightClientReady = lightColorMultiplierRef != null && callLightSetTransform != null && callLightSetState != null &&
                               poweredPowerOnSoundRef != null && poweredPowerOnSoundPlayedRef != null;
#endif
            MethodInfo? mLightUpdate = AccessTools.Method(typeof(LightComponent), nameof(LightComponent.Update), new[] { typeof(float), typeof(Camera) });
            if (mLightUpdate != null && lightBrightnessRef != null && lightTurretRef != null && lightClientReady)
            {
                harmony.Patch(mLightUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_LightComponent_Update)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (LightComponent) bind failed: {ex.Message}");
        }

        try
        {
            repairableIsTinkeringRef = AccessTools.FieldRefAccess<Repairable, bool>("isTinkering");
            repairablePrevSentCondRef = AccessTools.FieldRefAccess<Repairable, int>("prevSentConditionValue");
            repairableCondSignalRef = AccessTools.FieldRefAccess<Repairable, string?>("conditionSignal");
            repairableUpdateDetCounterRef = AccessTools.FieldRefAccess<Repairable, int>("updateDeteriorationCounter");
            repairableForceDetTimerRef = AccessTools.FieldRefAccess<Repairable, float>("<ForceDeteriorationTimer>k__BackingField");
            repairableStressMultRef = AccessTools.FieldRefAccess<Repairable, float>("<StressDeteriorationMultiplier>k__BackingField");
            MethodInfo? mUpdateDet = AccessTools.Method(typeof(Repairable), "UpdateDeterioration", new[] { typeof(float) });
            if (mUpdateDet != null)
            {
                callRepairableUpdateDeterioration = (Action<Repairable, float>)Delegate.CreateDelegate(typeof(Action<Repairable, float>), mUpdateDet);
            }
            deteriorateUnderStressType = AccessTools.TypeByName("Barotrauma.Items.Components.IDeteriorateUnderStress");
            if (deteriorateUnderStressType != null)
            {
                getStressCurrentStress = BuildGetCurrentStress(deteriorateUnderStressType);
            }
            bool repClientReady = true;
#if CLIENT
            tutorialModeType = AccessTools.TypeByName("Barotrauma.TutorialMode");
            repairableEmittersRef = AccessTools.FieldRefAccess<Repairable, List<ParticleEmitter>>("particleEmitters");
            repairableEmitterRangesRef = AccessTools.FieldRefAccess<Repairable, List<Vector2>>("particleEmitterConditionRanges");
            repairableSoundChannelRef = AccessTools.FieldRefAccess<Repairable, SoundChannel?>("repairSoundChannel");
            repairableReqActionRef = AccessTools.FieldRefAccess<Repairable, Repairable.FixActions>("requestStartFixAction");
            repClientReady = repairableEmittersRef != null && repairableEmitterRangesRef != null && repairableSoundChannelRef != null && repairableReqActionRef != null;
#endif
            MethodInfo? mRepUpdate = AccessTools.Method(typeof(Repairable), nameof(Repairable.Update), new[] { typeof(float), typeof(Camera) });
            if (mRepUpdate != null && callRepairableUpdateDeterioration != null && deteriorateUnderStressType != null && getStressCurrentStress != null && repClientReady)
            {
                harmony.Patch(mRepUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_Repairable_Update)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Repairable) bind failed: {ex.Message}");
        }

        try
        {
            motionSensorType = AccessTools.TypeByName("Barotrauma.Items.Components.MotionSensor");
            if (motionSensorType != null)
            {
                BindMotionSensorDelegates(motionSensorType);
                msSetMotionDetected = MakeFieldSetter<ItemComponent, bool>(motionSensorType, "<MotionDetected>k__BackingField");

                MethodInfo? mMsUpdate = AccessTools.Method(motionSensorType, nameof(ItemComponent.Update), new[] { typeof(float), typeof(Camera) });
                if (mMsUpdate != null && msReadSignal != null && msStepTimerAndReadScan != null && msSetMotionDetected != null)
                {
                    harmony.Patch(mMsUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_MotionSensor_Update)) { priority = Priority.Last });
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (MotionSensor) bind failed: {ex.Message}");
        }

        try
        {
            ventOxygenFlowRef = AccessTools.FieldRefAccess<Vent, float>("oxygenFlow");
            ventOxygenFlowFromOthersRef = AccessTools.FieldRefAccess<Vent, float>("oxygenFlowFromOtherVents");
            ventHasAutoLinkedRef = AccessTools.FieldRefAccess<Vent, bool>("hasAutomaticallyLinkedToVents");
            ventLastOxygenFlowTimeRef = AccessTools.FieldRefAccess<Vent, double>("LastOxygenFlowTime");
            ventSmoothedFlowRef = AccessTools.FieldRefAccess<Vent, float>("<SmoothedTotalOxygenFlow>k__BackingField");
            MethodInfo? mLinkToVents = AccessTools.Method(typeof(Vent), "LinkToVents", Type.EmptyTypes);
            if (mLinkToVents != null)
            {
                callVentLinkToVents = (Action<Vent>)Delegate.CreateDelegate(typeof(Action<Vent>), mLinkToVents);
            }
            MethodInfo? mVentUpdate = AccessTools.Method(typeof(Vent), nameof(Vent.Update), new[] { typeof(float), typeof(Camera) });
            if (mVentUpdate != null && callVentLinkToVents != null && linkedListVersionRef != null)
            {
                harmony.Patch(mVentUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_Vent_Update)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Vent) bind failed: {ex.Message}");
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
            ptConnDirtyRef = AccessTools.FieldRefAccess<PowerTransfer, Dictionary<Connection, bool>>("connectionDirty");
            ptIsBrokenRef = AccessTools.FieldRefAccess<PowerTransfer, bool>("isBroken");
            ptPowerLoadRef = AccessTools.FieldRefAccess<PowerTransfer, float>("powerLoad");
            ptExtraLoadRef = AccessTools.FieldRefAccess<PowerTransfer, float>("extraLoad");
            ptExtraLoadSetTimeRef = AccessTools.FieldRefAccess<PowerTransfer, float>("extraLoadSetTime");
            ptPrevSentPowerRef = AccessTools.FieldRefAccess<PowerTransfer, int>("prevSentPowerValue");
            ptPowerSignalRef = AccessTools.FieldRefAccess<PowerTransfer, string?>("powerSignal");
            ptPrevSentLoadRef = AccessTools.FieldRefAccess<PowerTransfer, int>("prevSentLoadValue");
            ptLoadSignalRef = AccessTools.FieldRefAccess<PowerTransfer, string?>("loadSignal");

            MethodInfo? mRefresh = AccessTools.Method(typeof(PowerTransfer), "RefreshConnections", Type.EmptyTypes);
            if (mRefresh != null) { callPtRefreshConnections = (Action<PowerTransfer>)Delegate.CreateDelegate(typeof(Action<PowerTransfer>), mRefresh); }
            MethodInfo? mOvervoltage = AccessTools.Method(typeof(PowerTransfer), "UpdateOvervoltage", new[] { typeof(float) });
            if (mOvervoltage != null) { callPtUpdateOvervoltage = (Action<PowerTransfer, float>)Delegate.CreateDelegate(typeof(Action<PowerTransfer, float>), mOvervoltage); }

            MethodInfo? mSetAllDirty = AccessTools.Method(typeof(PowerTransfer), nameof(PowerTransfer.SetAllConnectionsDirty), Type.EmptyTypes);
            MethodInfo? mSetOneDirty = AccessTools.Method(typeof(PowerTransfer), nameof(PowerTransfer.SetConnectionDirty), new[] { typeof(Connection) });
            MethodInfo? mPtUpdate = AccessTools.Method(typeof(PowerTransfer), nameof(PowerTransfer.Update), new[] { typeof(float), typeof(Camera) });

            if (mSetAllDirty != null && mSetOneDirty != null && mPtUpdate != null &&
                callPtRefreshConnections != null && callPtUpdateOvervoltage != null)
            {
                harmony.Patch(mSetAllDirty, postfix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Post_PowerTransfer_MarkDirty)));
                harmony.Patch(mSetOneDirty, postfix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Post_PowerTransfer_MarkDirty)));
                harmony.Patch(mPtUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_PowerTransfer_Update)) { priority = Priority.Last });
                count += 3;
            }

            relayType = AccessTools.TypeByName("Barotrauma.Items.Components.RelayComponent");
            if (relayType != null && callPtRefreshConnections != null && mSetAllDirty != null && mSetOneDirty != null)
            {
                relayGetIsOn = MakeFieldGetter<PowerTransfer, bool>(relayType, "isOn");
                MethodInfo? mRelayUpdate = AccessTools.Method(relayType, nameof(ItemComponent.Update), new[] { typeof(float), typeof(Camera) });
                if (mRelayUpdate != null && relayGetIsOn != null)
                {
                    harmony.Patch(mRelayUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_RelayComponent_Update)) { priority = Priority.Last });
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (PowerTransfer/Relay) bind failed: {ex.Message}");
        }

        try
        {
            waterDetectorType = AccessTools.TypeByName("Barotrauma.Items.Components.WaterDetector");
            if (waterDetectorType != null)
            {
                wdGetPrevPct = MakeFieldGetter<ItemComponent, int>(waterDetectorType, "prevSentWaterPercentageValue");
                wdSetPrevPct = MakeFieldSetter<ItemComponent, int>(waterDetectorType, "prevSentWaterPercentageValue");
                wdGetPctSig = MakeFieldGetter<ItemComponent, string?>(waterDetectorType, "waterPercentageSignal");
                wdSetPctSig = MakeFieldSetter<ItemComponent, string?>(waterDetectorType, "waterPercentageSignal");
                wdGetIsInWater = MakeFieldGetter<ItemComponent, bool>(waterDetectorType, "isInWater");
                wdSetIsInWater = MakeFieldSetter<ItemComponent, bool>(waterDetectorType, "isInWater");
                wdGetDelay = MakeFieldGetter<ItemComponent, float>(waterDetectorType, "stateSwitchDelay");
                wdSetDelay = MakeFieldSetter<ItemComponent, float>(waterDetectorType, "stateSwitchDelay");
                wdGetOutput = MakeFieldGetter<ItemComponent, string?>(waterDetectorType, "output");
                wdGetFalseOutput = MakeFieldGetter<ItemComponent, string?>(waterDetectorType, "falseOutput");

                MethodInfo? mWdUpdate = AccessTools.Method(waterDetectorType, nameof(ItemComponent.Update), new[] { typeof(float), typeof(Camera) });
                if (mWdUpdate != null && wdGetPrevPct != null && wdSetPrevPct != null && wdGetPctSig != null && wdSetPctSig != null &&
                    wdGetIsInWater != null && wdSetIsInWater != null && wdGetDelay != null && wdSetDelay != null &&
                    wdGetOutput != null && wdGetFalseOutput != null)
                {
                    harmony.Patch(mWdUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_WaterDetector_Update)) { priority = Priority.Last });
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (WaterDetector) bind failed: {ex.Message}");
        }

        try
        {
            pcAdjustedCapRef = AccessTools.FieldRefAccess<PowerContainer, float>("adjustedCapacity");
            pcChargeRef = AccessTools.FieldRefAccess<PowerContainer, float>("charge");
            pcLastSentChargeRef = AccessTools.FieldRefAccess<PowerContainer, float>("lastSentCharge");
            pcRechargeSpeedRef = AccessTools.FieldRefAccess<PowerContainer, float>("rechargeSpeed");
            pcMaxRechargeSpeedRef = AccessTools.FieldRefAccess<PowerContainer, float>("maxRechargeSpeed");
            pcIsRunningRef = AccessTools.FieldRefAccess<PowerContainer, bool>("isRunning");

            MethodInfo? mPcUpdate = AccessTools.Method(typeof(PowerContainer), nameof(PowerContainer.Update), new[] { typeof(float), typeof(Camera) });
            if (mPcUpdate != null)
            {
                harmony.Patch(mPcUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_PowerContainer_Update)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (PowerContainer) bind failed: {ex.Message}");
        }

        try
        {
            delayType = AccessTools.TypeByName("Barotrauma.Items.Components.DelayComponent");
            if (delayType != null)
            {
                FieldInfo? qField = AccessTools.Field(delayType, "signalQueue");
                MethodInfo? mDelayUpdate = AccessTools.Method(delayType, nameof(ItemComponent.Update), new[] { typeof(float), typeof(Camera) });
                if (qField != null && mDelayUpdate != null)
                {
                    delayGetQueueCount = BuildDelayGetQueueCount(delayType, qField);
                    delayStepAndSend = BuildDelayStepAndSend(delayType, qField);
                    if (delayGetQueueCount != null && delayStepAndSend != null)
                    {
                        harmony.Patch(mDelayUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_DelayComponent_Update)) { priority = Priority.Last });
                        count++;
                    }
                }
            }

            boolOpType = AccessTools.TypeByName("Barotrauma.Items.Components.BooleanOperatorComponent");
            if (boolOpType != null)
            {
                boolOpGetTimeSince = MakeFieldGetter<ItemComponent, float[]>(boolOpType, "timeSinceReceived");
                boolOpGetTimeFrame = MakeFieldGetter<ItemComponent, float>(boolOpType, "timeFrame");
                boolOpGetSenders = MakeFieldGetter<ItemComponent, Character?[]>(boolOpType, "signalSender");
                boolOpGetOutput = MakeFieldGetter<ItemComponent, string?>(boolOpType, "output");
                boolOpGetFalseOutput = MakeFieldGetter<ItemComponent, string?>(boolOpType, "falseOutput");
                MethodInfo? mGetOut = AccessTools.Method(boolOpType, "GetOutput", new[] { typeof(int) });
                if (mGetOut != null) { boolOpCallGetOutput = BuildBoolOpCallGetOutput(boolOpType, mGetOut); }
                MethodInfo? mBoolOpUpdate = AccessTools.Method(boolOpType, nameof(ItemComponent.Update), new[] { typeof(float), typeof(Camera) });
                if (mBoolOpUpdate != null && boolOpGetTimeSince != null && boolOpGetTimeFrame != null &&
                    boolOpGetSenders != null && boolOpGetOutput != null && boolOpGetFalseOutput != null && boolOpCallGetOutput != null)
                {
                    harmony.Patch(mBoolOpUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_BooleanOperator_Update)) { priority = Priority.Last });
                    count++;
                }
            }

            notCompType = AccessTools.TypeByName("Barotrauma.Items.Components.NotComponent");
            if (notCompType != null)
            {
                notSetSignalReceived = MakeFieldSetter<ItemComponent, bool>(notCompType, "signalReceived");
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Delay/BoolOp) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mConnSend = AccessTools.Method(typeof(Connection), nameof(Connection.SendSignal), new[] { typeof(Signal) });
            MethodInfo? mItemSend = AccessTools.Method(typeof(Item), nameof(Item.SendSignal), new[] { typeof(Signal), typeof(Connection) });
            if (mConnSend != null && connectionWiresRef != null && connectionLastSentRef != null &&
                connectionLastRecvRef != null && connectionEnumeratingWiresRef != null && connectionRemovedWiresRef != null)
            {
                harmony.Patch(mConnSend, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_Connection_SendSignal)) { priority = Priority.Last });
                count++;
                trackedItemSendMethod = mItemSend;
                trackedConnSendMethod = mConnSend;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Connection.SendSignal) bind failed: {ex.Message}");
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

        try
        {
            itemHasStatusEffectsRef = AccessTools.FieldRefAccess<Item, bool[]>("hasStatusEffectsOfType");
            itemUpdateableCompsRef = AccessTools.FieldRefAccess<Item, List<ItemComponent>>("updateableComponents");
            itemImpactQueueRef = AccessTools.FieldRefAccess<Item, ConcurrentQueue<float>?>("impactQueue");
            itemIsDroppedStackOwnerRef = AccessTools.FieldRefAccess<Item, bool>("isDroppedStackOwner");
            itemDroppedStackRef = AccessTools.FieldRefAccess<Item, List<Item>?>("droppedStack");
            itemAiTargetRef = AccessTools.FieldRefAccess<Item, AITarget?>("aiTarget");
            itemParentInventoryRef = AccessTools.FieldRefAccess<Item, Inventory?>("parentInventory");
            itemHasInWaterSERef = AccessTools.FieldRefAccess<Item, bool>("hasInWaterStatusEffects");
            itemHasNotInWaterSERef = AccessTools.FieldRefAccess<Item, bool>("hasNotInWaterStatusEffects");
            itemInWaterRef = AccessTools.FieldRefAccess<Item, bool>("inWater");
            itemInWaterProofContainerRef = AccessTools.FieldRefAccess<Item, bool>("inWaterProofContainer");
            itemTransformDirtyRef = AccessTools.FieldRefAccess<Item, bool>("transformDirty");
            itemConditionRef ??= AccessTools.FieldRefAccess<Item, float>("condition");

            MethodInfo? mUpdNetPos = AccessTools.Method(typeof(Item), "UpdateNetPosition", new[] { typeof(float) });
            if (mUpdNetPos != null) { callItemUpdateNetPosition = (Action<Item, float>)Delegate.CreateDelegate(typeof(Action<Item, float>), mUpdNetPos); }
            MethodInfo? mApplyWater = AccessTools.Method(typeof(Item), "ApplyWaterForces", Type.EmptyTypes);
            if (mApplyWater != null) { callItemApplyWaterForces = (Action<Item>)Delegate.CreateDelegate(typeof(Action<Item>), mApplyWater); }

            bool itemClientReady = true;
#if CLIENT
            MethodInfo? mSplash = AccessTools.Method(typeof(Item), "Splash", Type.EmptyTypes);
            if (mSplash != null) { callItemSplash = (Action<Item>)Delegate.CreateDelegate(typeof(Action<Item>), mSplash); }
            FieldInfo? posBufField = AccessTools.Field(typeof(Item), "positionBuffer");
            if (posBufField != null) { callItemClearPositionBuffer = BuildClearListField<Item>(posBufField, "BaroTurbo_ClearItemPositionBuffer"); }
            itemClientReady = callItemSplash != null && callItemClearPositionBuffer != null;
#endif
            MethodInfo? mItemUpdate = AccessTools.Method(typeof(Item), nameof(Item.Update), new[] { typeof(float), typeof(Camera) });
            if (mItemUpdate != null && callItemUpdateNetPosition != null && callItemApplyWaterForces != null && itemClientReady)
            {
                harmony.Patch(mItemUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_Item_Update)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (Item.Update) bind failed: {ex.Message}");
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

        try
        {
            MethodInfo? mReactorUpdate = AccessTools.Method(typeof(ReactorBase), nameof(ReactorBase.Update), new[] { typeof(float), typeof(Camera) });
            if (mReactorUpdate != null && inventorySlotsRef != null && itemSlotItemsRef != null &&
                poweredCurrPowerConsumptionRef != null && makeSignal != null)
            {
                trackedReactorBaseUpdateMethod = mReactorUpdate;
                harmony.Patch(mReactorUpdate, prefix: new HarmonyMethod(typeof(ComponentSleepAndMotionSensorOpt), nameof(Pre_ReactorBase_Update)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ComponentSleepAndMotionSensorOpt (ReactorBase) bind failed: {ex.Message}");
        }

        var updSig = new[] { typeof(float), typeof(Camera) };
        var recvSig = new[] { typeof(Signal), typeof(Connection) };
        trackedCompUpdateMethods[(int)UpdateCompKind.Light] = AccessTools.Method(typeof(LightComponent), nameof(LightComponent.Update), updSig);
        trackedCompUpdateMethods[(int)UpdateCompKind.Repairable] = AccessTools.Method(typeof(Repairable), nameof(Repairable.Update), updSig);
        trackedCompUpdateMethods[(int)UpdateCompKind.Door] = AccessTools.Method(typeof(Door), nameof(Door.Update), updSig);
        trackedCompUpdateMethods[(int)UpdateCompKind.Vent] = AccessTools.Method(typeof(Vent), nameof(Vent.Update), updSig);
        trackedCompUpdateMethods[(int)UpdateCompKind.PowerTransfer] = AccessTools.Method(typeof(PowerTransfer), nameof(PowerTransfer.Update), updSig);
        trackedCompUpdateMethods[(int)UpdateCompKind.Relay] = relayType != null ? AccessTools.Method(relayType, nameof(ItemComponent.Update), updSig) : null;
        trackedCompUpdateMethods[(int)UpdateCompKind.PowerContainer] = AccessTools.Method(typeof(PowerContainer), nameof(PowerContainer.Update), updSig);
        trackedCompUpdateMethods[(int)UpdateCompKind.MotionSensor] = motionSensorType != null ? AccessTools.Method(motionSensorType, nameof(ItemComponent.Update), updSig) : null;
        trackedCompUpdateMethods[(int)UpdateCompKind.WaterDetector] = waterDetectorType != null ? AccessTools.Method(waterDetectorType, nameof(ItemComponent.Update), updSig) : null;
        trackedCompUpdateMethods[(int)UpdateCompKind.Delay] = delayType != null ? AccessTools.Method(delayType, nameof(ItemComponent.Update), updSig) : null;
        trackedCompUpdateMethods[(int)UpdateCompKind.BoolOp] = boolOpType != null ? AccessTools.Method(boolOpType, nameof(ItemComponent.Update), updSig) : null;

        trackedCompRecvMethods[(int)SignalRecvKind.Door] = AccessTools.Method(typeof(Door), nameof(Door.ReceiveSignal), recvSig);
        trackedCompRecvMethods[(int)SignalRecvKind.Light] = AccessTools.Method(typeof(LightComponent), nameof(LightComponent.ReceiveSignal), recvSig);
        trackedCompRecvMethods[(int)SignalRecvKind.BoolOp] = boolOpType != null ? AccessTools.Method(boolOpType, nameof(ItemComponent.ReceiveSignal), recvSig) : null;
        trackedCompRecvMethods[(int)SignalRecvKind.Not] = notCompType != null ? AccessTools.Method(notCompType, nameof(ItemComponent.ReceiveSignal), recvSig) : null;

        RefreshExternalPatchMasks();

        patchedCount = count;
        patched = count > 0;
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        PtDirtyEpoch = 0;
        noExternalSignalPatches = false;
        canDirectItemApplySE = false;
        canDirectItemApplySEs = false;
        canDirectItemCompApplySEs = false;
        directUpdateMask = 0;
        directRecvMask = 0;
        trackedItemSendMethod = null;
        trackedConnSendMethod = null;
        trackedItemApplySEMethod = null;
        trackedItemApplySEsMethod = null;
        trackedItemCompApplySEsMethod = null;
        trackedReactorBaseUpdateMethod = null;
        canFastReactorBase = false;
        ExplosionTranspilerApplied = false;
        Array.Clear(trackedCompUpdateMethods, 0, trackedCompUpdateMethods.Length);
        Array.Clear(trackedCompRecvMethods, 0, trackedCompRecvMethods.Length);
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

        itemMetaTable.Reset();

        targetIdTagCache?.Clear(); targetIdTagCache = null;
#if CLIENT
        soundRetryCache?.Clear(); soundRetryCache = null;
        itemLabelScrollCache?.Clear(); itemLabelScrollCache = null;
        onActiveSoundMetaCache?.Clear(); onActiveSoundMetaCache = null;
#endif

        makeSignal = null;

        itemConnectionsRef = null;
        itemHasStatusEffectsRef = null;
        itemUpdateableCompsRef = null;
        itemImpactQueueRef = null;
        itemIsDroppedStackOwnerRef = null;
        itemDroppedStackRef = null;
        itemAiTargetRef = null;
        itemParentInventoryRef = null;
        itemHasInWaterSERef = null;
        itemHasNotInWaterSERef = null;
        itemInWaterRef = null;
        itemInWaterProofContainerRef = null;
        itemTransformDirtyRef = null;
        itemConditionRef = null;
        itemTargetsRef = null;
        itemAllPropertyObjectsRef = null;
        itemStatusEffectListsRef = null;
        icStatusEffectListsRef = null;
        callItemUpdateNetPosition = null;
        callItemApplyWaterForces = null;
#if CLIENT
        callItemSplash = null;
        callItemClearPositionBuffer = null;
#endif

        connectionWiresRef = null;
        connectionLastSentRef = null;
        connectionLastRecvRef = null;
        connectionEnumeratingWiresRef = null;
        connectionRemovedWiresRef = null;

        inventorySlotsRef = null;
        itemSlotItemsRef = null;
        getOwnInventoriesCount = null;
        getOwnInventoryAt = null;
        getTargetIdentifiers = null;
        targetIdSetContains = null;

        poweredPowerInRef = null;
        poweredPowerOutsRef = null;
        poweredVoltageRef = null;
        poweredMinVoltageRef = null;
        poweredCurrPowerConsumptionRef = null;
#if CLIENT
        poweredPowerOnSoundRef = null;
        poweredPowerOnSoundPlayedRef = null;
#endif
        linkedListVersionRef = null;
        compListVersionRef = null;

        doorIsBrokenRef = null;
        doorIsOpenRef = null;
        doorOpenStateRef = null;
        doorLastOpenStateRef = null;
        doorToggleCooldownRef = null;
        doorDamageSoundCooldownRef = null;
        doorLinkedGapRef = null;
#if CLIENT
        doorShakeTimerRef = null;
        doorShakePosRef = null;
        doorLastConvexHullStateRef = null;
#endif

        lightBrightnessRef = null;
        lightTurretRef = null;
#if CLIENT
        lightColorMultiplierRef = null;
        callLightSetTransform = null;
        callLightSetState = null;
#endif

        repairableIsTinkeringRef = null;
        repairablePrevSentCondRef = null;
        repairableCondSignalRef = null;
        repairableUpdateDetCounterRef = null;
        repairableForceDetTimerRef = null;
        repairableStressMultRef = null;
        callRepairableUpdateDeterioration = null;
        deteriorateUnderStressType = null;
        getStressCurrentStress = null;
#if CLIENT
        tutorialModeType = null;
        repairableEmittersRef = null;
        repairableEmitterRangesRef = null;
        repairableSoundChannelRef = null;
        repairableReqActionRef = null;
#endif

        motionSensorType = null;
        msReadSignal = null;
        msStepTimerAndReadScan = null;
        msStepAndReadAll = null;
        msSetMotionDetected = null;

        ventOxygenFlowRef = null;
        ventOxygenFlowFromOthersRef = null;
        ventHasAutoLinkedRef = null;
        ventLastOxygenFlowTimeRef = null;
        ventSmoothedFlowRef = null;
        callVentLinkToVents = null;

        ptConnDirtyRef = null;
        ptIsBrokenRef = null;
        ptPowerLoadRef = null;
        ptExtraLoadRef = null;
        ptExtraLoadSetTimeRef = null;
        ptPrevSentPowerRef = null;
        ptPowerSignalRef = null;
        ptPrevSentLoadRef = null;
        ptLoadSignalRef = null;
        callPtRefreshConnections = null;
        callPtUpdateOvervoltage = null;
        relayType = null;
        relayGetIsOn = null;

        waterDetectorType = null;
        wdGetPrevPct = null;
        wdSetPrevPct = null;
        wdGetPctSig = null;
        wdSetPctSig = null;
        wdGetIsInWater = null;
        wdSetIsInWater = null;
        wdGetDelay = null;
        wdSetDelay = null;
        wdGetOutput = null;
        wdGetFalseOutput = null;

        pcAdjustedCapRef = null;
        pcChargeRef = null;
        pcLastSentChargeRef = null;
        pcRechargeSpeedRef = null;
        pcMaxRechargeSpeedRef = null;
        pcIsRunningRef = null;

        delayType = null;
        delayGetQueueCount = null;
        delayStepAndSend = null;
        boolOpType = null;
        boolOpGetTimeSince = null;
        boolOpGetTimeFrame = null;
        boolOpGetSenders = null;
        boolOpGetOutput = null;
        boolOpGetFalseOutput = null;
        boolOpCallGetOutput = null;
        notCompType = null;
        notSetSignalReceived = null;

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
        Interlocked.Exchange(ref DoorSteadyHits, 0);
        Interlocked.Exchange(ref LightSteadyHits, 0);
        Interlocked.Exchange(ref RepairableFastHits, 0);
        Interlocked.Exchange(ref MotionSensorFastScans, 0);
        Interlocked.Exchange(ref MotionSensorBroadphaseSkips, 0);
        Interlocked.Exchange(ref VentCachedHits, 0);
        Interlocked.Exchange(ref PowerTransferFastHits, 0);
        Interlocked.Exchange(ref RelayFastHits, 0);
        Interlocked.Exchange(ref WaterDetectorFastHits, 0);
        Interlocked.Exchange(ref PowerContainerFastHits, 0);
        Interlocked.Exchange(ref BoolDelayFastHits, 0);
        Interlocked.Exchange(ref ConnFastSends, 0);
        Interlocked.Exchange(ref DirectSignalBypasses, 0);
        Interlocked.Exchange(ref NoopReceiverSkips, 0);
        Interlocked.Exchange(ref ItemApplySEFastHits, 0);
        Interlocked.Exchange(ref ItemCompApplySEsFastHits, 0);
        Interlocked.Exchange(ref ItemFastCondHits, 0);
        Interlocked.Exchange(ref ExplosionItemLoopSkips, 0);
        Interlocked.Exchange(ref ReactorBaseFastHits, 0);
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

        itemMetaTable.Clear();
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
        $"door={DoorSteadyHits:N0}, light={LightSteadyHits:N0}, rep={RepairableFastHits:N0}, ms={MotionSensorFastScans:N0} (skip={MotionSensorBroadphaseSkips:N0}), vent={VentCachedHits:N0}, pt={PowerTransferFastHits:N0}, relay={RelayFastHits:N0}, wd={WaterDetectorFastHits:N0}, pc={PowerContainerFastHits:N0}, directSig={DirectSignalBypasses:N0}, noopRecv={NoopReceiverSkips:N0}, itemSE={ItemApplySEFastHits:N0}, compSE={ItemCompApplySEsFastHits:N0}, fastCond={ItemFastCondHits:N0}, label={ItemLabelScrollCacheHits:N0}, sndCull={ClientSoundRangeCulled:N0}, explSkip={ExplosionItemLoopSkips:N0}, reactor={ReactorBaseFastHits:N0}";
#else
        $"door={DoorSteadyHits:N0}, light={LightSteadyHits:N0}, rep={RepairableFastHits:N0}, ms={MotionSensorFastScans:N0} (skip={MotionSensorBroadphaseSkips:N0}), vent={VentCachedHits:N0}, pt={PowerTransferFastHits:N0}, relay={RelayFastHits:N0}, wd={WaterDetectorFastHits:N0}, pc={PowerContainerFastHits:N0}, directSig={DirectSignalBypasses:N0}, noopRecv={NoopReceiverSkips:N0}, itemSE={ItemApplySEFastHits:N0}, compSE={ItemCompApplySEsFastHits:N0}, fastCond={ItemFastCondHits:N0}, explSkip={ExplosionItemLoopSkips:N0}, reactor={ReactorBaseFastHits:N0}";
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ItemFastMeta GetItemMeta(Item item) =>
        itemMetaTable.TryGet(item, out ItemFastMeta? m) ? m : CreateAndStoreItemMeta(item);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ItemFastMeta CreateAndStoreItemMeta(Item item) =>
        itemMetaTable.Set(item, new ItemFastMeta(item, itemConnectionsRef!(item)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float FastGetVoltage(Powered powered)
    {
        if (powered.PoweredByTinkering) { return 1.0f; }

        Connection? pIn = poweredPowerInRef!(powered);
        if (pIn != null)
        {
            GridInfo? g = pIn.Grid;
            if (g != null) { return g.Voltage; }
        }
        else
        {
            List<Connection> pOuts = poweredPowerOutsRef!(powered);
            int outCount = pOuts.Count;
            if (outCount > 0)
            {
                double sum = 0.0;
                int gCount = 0;
                for (int i = 0; i < outCount; i++)
                {
                    GridInfo? g = pOuts[i].Grid;
                    if (g != null)
                    {
                        sum += g.Voltage;
                        gCount++;
                    }
                }
                if (gCount > 0) { return (float)(sum / gCount); }
            }
        }

        if (powered is PowerTransfer && powered.Item.Condition <= 0.0f)
        {
            return 0.0f;
        }
        return powered.PowerConsumption <= 0.0f ? 1.0f : poweredVoltageRef!(powered);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Connection? GetSinglePowerOut(Powered powered)
    {
        List<Connection> pOuts = poweredPowerOutsRef!(powered);
        return pOuts.Count > 0 ? pOuts[0] : null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SendSignalDirect(Item item, Signal signal, Connection conn)
    {
        if (noExternalSignalPatches &&
            signal.stepsTaken < 5 &&
            conn.Effects == null &&
            conn.CircuitBoxConnections.Count == 0 &&
            LuaCsFastPath.CanBypassSignalLua(out HashSet<Identifier>? luaSigIds))
        {
            if (item.LastSentSignalRecipients.Count > 0)
            {
                item.LastSentSignalRecipients.Clear();
            }
            signal.stepsTaken++;
            signal.source ??= item;
            bool dispatchedLuaPrefabHook = SendConnectionSignalBodyFast(conn, signal, luaSigIds);
            DirectSignalBypasses++;
            if (LuaCsFastPath.IsBound && !dispatchedLuaPrefabHook)
            {
                LuaCsFastPath.SkippedSendSignal++;
            }
            return;
        }

        signal.source ??= item;
        item.SendSignal(signal, conn);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SendSignalCached(Item item, Connection? conn, string value, int stepsTaken = 0, Character? sender = null)
    {
        if (conn == null) { return; }
        if (MapEntitySparseLoopOpt.IsConnectionWired(conn))
        {
            SendSignalDirect(item, makeSignal!(value, stepsTaken, sender, item, 0.0f, 1.0f), conn);
            return;
        }

        if (item.LastSentSignalRecipients.Count > 0)
        {
            item.LastSentSignalRecipients.Clear();
        }
        ref Signal lastSent = ref connectionLastSentRef!(conn);
        if (MapEntitySparseLoopOpt.ShouldUpdateUnwiredSignal(item) || !string.Equals(lastSent.value, value, StringComparison.Ordinal))
        {
            lastSent = makeSignal!(value, stepsTaken, sender, item, 0.0f, 1.0f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SendIntSignalCached(Item item, Connection? conn, int roundedValue, ref int prevInt, ref string? prevStr)
    {
        if (conn == null || !MapEntitySparseLoopOpt.NeedsSignalOutput(item, conn, out bool wired)) { return; }

        if (prevInt != roundedValue || prevStr == null)
        {
            prevInt = roundedValue;
            prevStr = (uint)roundedValue < (uint)SmallIntStrings.Length
                ? SmallIntStrings[roundedValue]
                : roundedValue.ToString();
        }

        if (wired)
        {
            SendSignalDirect(item, makeSignal!(prevStr, 0, null, item, 0.0f, 1.0f), conn);
        }
        else
        {
            if (item.LastSentSignalRecipients.Count > 0)
            {
                item.LastSentSignalRecipients.Clear();
            }
            connectionLastSentRef!(conn) = makeSignal!(prevStr, 0, null, item, 0.0f, 1.0f);
        }
    }

    private static void Pre_MapEntity_UpdateAll()
    {
        inMapUpdate = true;
        mapUpdateGen++;
    }

    private static void Fin_MapEntity_UpdateAll()
    {
        inMapUpdate = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateDoorFast(Door door, Item item, ItemFastMeta meta, float deltaTime)
    {
        if (doorIsBrokenRef!(door) || door.PredictedState != null)
        {
            return false;
        }

        Gap? gap = doorLinkedGapRef!(door);
        PhysicsBody? body = door.Body;
        if (gap == null || body == null)
        {
            return false;
        }

        bool isOpen = doorIsOpenRef!(door);
        if ((door.IsStuck || door.IsJammed) && isOpen)
        {
            return false;
        }

        float openState = doorOpenStateRef!(door);
        float lastOpenState = doorLastOpenStateRef!(door);
        bool steadyOpen = isOpen && openState >= 1.0f && lastOpenState >= 1.0f && door.OpeningSpeed >= 0.0f;
        bool steadyClosed = !isOpen && openState <= 0.0f && lastOpenState <= 0.0f && door.ClosingSpeed >= 0.0f;
        if (!steadyOpen && !steadyClosed)
        {
            return false;
        }

        float targetOpen = steadyOpen ? 1.0f : 0.0f;
        if (gap.Open != targetOpen)
        {
            return false;
        }

        bool targetBodyEnabled = door.Impassable || openState < 1.0f;
        if (body.Enabled != targetBodyEnabled)
        {
            return false;
        }

        Fixture? outsideFixture = door.OutsideSubmarineFixture;
        if (outsideFixture != null)
        {
            Category expectedCat = targetBodyEnabled ? SubmarineBody.CollidesWith : Category.None;
            if (outsideFixture.CollidesWith != expectedCat)
            {
                return false;
            }
        }

#if CLIENT
        if (doorShakeTimerRef!(door) > 0.0f || doorShakePosRef!(door) != Vector2.Zero)
        {
            return false;
        }
        float lastCh = doorLastConvexHullStateRef!(door);
        if (steadyOpen ? lastCh < 1.0f : lastCh > 0.0f)
        {
            return false;
        }
#endif

        ref float toggleCd = ref doorToggleCooldownRef!(door);
        if (toggleCd > 0.0f) { toggleCd -= deltaTime; }
        ref float dmgSndCd = ref doorDamageSoundCooldownRef!(door);
        if (dmgSndCd > 0.0f) { dmgSndCd -= deltaTime; }

        SendSignalCached(item, meta.StateOutConn, isOpen ? "1" : "0");
        DoorSteadyHits++;
        return true;
    }

    private static bool Pre_Door_Update(Door __instance, float deltaTime)
    {
        if (doorIsBrokenRef == null) { return true; }
        Item item = __instance.Item;
        return !TryUpdateDoorFast(__instance, item, GetItemMeta(item), deltaTime);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateLightFast(LightComponent lc, Item item, ItemFastMeta meta)
    {
        if (lc.HasAnyStatusEffects || lc.TemporaryFlickerTimer > 0.0f)
        {
            return false;
        }

        if (item.ParentInventory != null || lc.ParentBody != null ||
            (item.body != null && item.body.Enabled) || lightTurretRef!(lc) != null)
        {
            return false;
        }

        float powerCons = lc.PowerConsumption;
        float minVoltage = poweredMinVoltageRef!(lc);
        float voltage = FastGetVoltage(lc);

#if CLIENT
        RoundSound? powerOnSnd = poweredPowerOnSoundRef!(lc);
        if (powerOnSnd != null && (poweredCurrPowerConsumptionRef!(lc) > 0.0f || powerCons > 0.0f))
        {
            bool played = poweredPowerOnSoundPlayedRef!(lc);
            if ((voltage > minVoltage && !played) || (voltage < 0.1f && played))
            {
                return false;
            }
        }
#endif

        ref float brightness = ref lightBrightnessRef!(lc);
        bool steadyPowered = powerCons <= 0.0f || (voltage >= minVoltage && voltage >= 0.0f);
        bool steadyDark = !steadyPowered && voltage <= 0.0f && brightness == 0.0f;
#if CLIENT
        if (!steadyPowered && !steadyDark)
        {
            return false;
        }
#endif

        if (item.AiTarget != null)
        {
            if (item.AiTarget.MaxSightRange <= 0)
            {
                item.AiTarget.MaxSightRange = lc.Range * 5;
            }
            item.AiTarget.SightRange = Math.Max(item.AiTarget.SightRange, item.AiTarget.MaxSightRange * brightness);
        }

        if (steadyPowered)
        {
            float target = powerCons <= 0.0f ? 1.0f : (voltage > 1.0f ? 1.0f : voltage);
            if (brightness != target)
            {
                brightness = MathHelper.Lerp(brightness, target, 0.1f);
            }
        }
#if SERVER
        else if (!steadyDark)
        {
            if (Rand.Range(0.0f, 1.0f) < 0.05f && voltage < Rand.Range(0.0f, minVoltage))
            {
                brightness = 0.0f;
            }
            else
            {
                float target = voltage > 1.0f ? 1.0f : voltage;
                brightness = MathHelper.Lerp(brightness, target, 0.1f);
            }
        }
#endif

#if CLIENT
        LightSource? light = lc.Light;
        if (light != null)
        {
            if (!ReferenceEquals(light.ParentSub, item.Submarine))
            {
                light.ParentSub = item.Submarine;
            }

            if (meta.CachedLightOwner == null) { meta.CachedLightOwner = lc; }
            if (ReferenceEquals(meta.CachedLightOwner, lc))
            {
                if (item.body != null || !meta.LightTransformInitialized ||
                    meta.LastLightItemPos != item.Position ||
                    meta.LastLightItemRot != item.RotationRad ||
                    meta.LastLightRot != lc.Rotation ||
                    meta.LastLightScale != item.Scale ||
                    meta.LastLightSpriteEffects != item.SpriteEffects ||
                    meta.LastLightOffset != lc.LightOffset ||
                    meta.LastLightFlippedX != item.FlippedX ||
                    meta.LastLightFlippedY != item.FlippedY)
                {
                    callLightSetTransform!(lc);
                    meta.LightTransformInitialized = true;
                    meta.LastLightItemPos = item.Position;
                    meta.LastLightItemRot = item.RotationRad;
                    meta.LastLightRot = lc.Rotation;
                    meta.LastLightScale = item.Scale;
                    meta.LastLightSpriteEffects = item.SpriteEffects;
                    meta.LastLightOffset = lc.LightOffset;
                    meta.LastLightFlippedX = item.FlippedX;
                    meta.LastLightFlippedY = item.FlippedY;
                }

                bool targetEnabled = !item.IsHidden;
                Color lcol = lc.LightColor;
                if (meta.LastAppliedLightEnabled != targetEnabled ||
                    light.Enabled != targetEnabled ||
                    meta.LastAppliedBrightness != brightness ||
                    lightColorMultiplierRef!(lc) != brightness ||
                    meta.LastAppliedLightColor != lcol)
                {
                    callLightSetState!(lc, true, brightness);
                    meta.LastAppliedLightEnabled = targetEnabled;
                    meta.LastAppliedBrightness = brightness;
                    meta.LastAppliedLightColor = lcol;
                }
            }
            else
            {
                callLightSetTransform!(lc);
                callLightSetState!(lc, true, brightness);
            }
        }
#endif

        LightSteadyHits++;
        return true;
    }

    private static bool Pre_LightComponent_Update(LightComponent __instance)
    {
        if (lightBrightnessRef == null) { return true; }
        Item item = __instance.Item;
        return !TryUpdateLightFast(__instance, item, GetItemMeta(item));
    }

    private static bool TryUpdateRepairableFast(Repairable rep, Item item, ItemFastMeta meta, float deltaTime)
    {
        if (rep.CurrentFixer != null || repairableIsTinkeringRef!(rep))
        {
            return false;
        }

#if CLIENT
        if (!item.IsHidden)
        {
            if (rep.FakeBrokenTimer > 0.0f) { return false; }
            if (item.FakeBroken) { item.FakeBroken = false; }
            if (!GameMain.IsMultiplayer && repairableReqActionRef!(rep) != Repairable.FixActions.None)
            {
                return false;
            }

            List<ParticleEmitter> emitters = repairableEmittersRef!(rep);
            int emitterCount = emitters.Count;
            if (emitterCount > 0)
            {
                List<Vector2> ranges = repairableEmitterRangesRef!(rep);
                if (!meta.RepEmitterRangeComputed || meta.RepEmitterCountSnapshot != emitterCount)
                {
                    float minC = float.MaxValue;
                    float maxC = float.MinValue;
                    for (int i = 0; i < emitterCount; i++)
                    {
                        Vector2 r = ranges[i];
                        if (r.X < minC) { minC = r.X; }
                        if (r.Y > maxC) { maxC = r.Y; }
                    }
                    meta.RepMinEmitterCond = minC;
                    meta.RepMaxEmitterCond = maxC;
                    meta.RepEmitterCountSnapshot = emitterCount;
                    meta.RepEmitterRangeComputed = true;
                }

                float condPct = item.ConditionPercentageRelativeToDefaultMaxCondition;
                if (condPct >= meta.RepMinEmitterCond && condPct <= meta.RepMaxEmitterCond)
                {
                    for (int i = 0; i < emitterCount; i++)
                    {
                        Vector2 r = ranges[i];
                        if (condPct >= r.X && condPct <= r.Y)
                        {
                            emitters[i].Emit(deltaTime, item.WorldPosition, item.CurrentHull);
                        }
                    }
                }
            }

            ref SoundChannel? repSnd = ref repairableSoundChannelRef!(rep);
            if (repSnd != null)
            {
                repSnd.FadeOutAndDispose();
                repSnd = null;
            }
        }
#endif

        Connection? condConn = meta.ConditionOutConn;
        if (condConn != null)
        {
            bool wired = MapEntitySparseLoopOpt.IsConnectionWired(condConn);
            if (wired || MapEntitySparseLoopOpt.ShouldUpdateUnwiredSignal(item))
            {
                int cond = (int)(item.Condition / (item.MaxCondition / item.MaxRepairConditionMultiplier) * 100f);
                ref int prevSent = ref repairablePrevSentCondRef!(rep);
                ref string? condSig = ref repairableCondSignalRef!(rep);
                if (prevSent != cond || condSig == null)
                {
                    prevSent = cond;
                    condSig = cond.ToString();
                }
                if (wired)
                {
                    SendSignalDirect(item, makeSignal!(condSig, 0, null, item, 0.0f, 1.0f), condConn);
                }
                else
                {
                    if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
                    connectionLastSentRef!(condConn) = makeSignal!(condSig, 0, null, item, 0.0f, 1.0f);
                }
            }
            else if (item.LastSentSignalRecipients.Count > 0)
            {
                item.LastSentSignalRecipients.Clear();
            }
        }

        List<ItemComponent> comps = item.Components;
        int compCount = comps.Count;
        if (meta.StressCompCountSnapshot != compCount)
        {
            Type stressT = deteriorateUnderStressType!;
            int stressCount = 0;
            for (int i = 0; i < compCount; i++)
            {
                if (stressT.IsInstanceOfType(comps[i])) { stressCount++; }
            }
            if (stressCount == 0)
            {
                meta.StressComponents = Array.Empty<ItemComponent>();
            }
            else
            {
                var arr = new ItemComponent[stressCount];
                int idx = 0;
                for (int i = 0; i < compCount; i++)
                {
                    if (stressT.IsInstanceOfType(comps[i])) { arr[idx++] = comps[i]; }
                }
                meta.StressComponents = arr;
            }
            meta.StressCompCountSnapshot = compCount;
        }

        ItemComponent[] stressComps = meta.StressComponents;
        if (stressComps.Length > 0)
        {
            var getStress = getStressCurrentStress!;
            float threshold = rep.StressDeteriorationThreshold;
            float inc = deltaTime * rep.StressDeteriorationIncreaseSpeed;
            float dec = deltaTime * rep.StressDeteriorationDecreaseSpeed;
            float maxMult = rep.MaxStressDeteriorationMultiplier;
            ref float mult = ref repairableStressMultRef!(rep);
            for (int i = 0; i < stressComps.Length; i++)
            {
                if (getStress(stressComps[i]) >= threshold)
                {
                    mult = Math.Min(mult + inc, maxMult);
                }
                else
                {
                    mult = Math.Max(mult - dec, 1.0f);
                }
            }
        }

        ref float forceTimer = ref repairableForceDetTimerRef!(rep);
        if (forceTimer > 0.0f)
        {
            forceTimer -= deltaTime;
            if (forceTimer <= 0.0f)
            {
#if SERVER
                item.CreateServerEvent(rep);
#endif
            }
        }

        ref int detCounter = ref repairableUpdateDetCounterRef!(rep);
        detCounter++;
        if (detCounter >= 10)
        {
            detCounter = 0;
            if (item.Condition > 0.0f)
            {
                bool canDeteriorate = forceTimer > 0.0f;
                if (!canDeteriorate && !Level.IsLoadedFriendlyOutpost
#if CLIENT
                    && !(tutorialModeType != null && tutorialModeType.IsInstanceOfType(GameMain.GameSession?.GameMode))
#endif
                    )
                {
                    if (rep.LastActiveTime > Timing.TotalTime)
                    {
                        canDeteriorate = true;
                    }
                    else
                    {
                        for (int i = 0; i < compCount; i++)
                        {
                            if (comps[i].ShouldCauseDeterioration)
                            {
                                canDeteriorate = true;
                                break;
                            }
                        }
                    }
                }

                if (canDeteriorate)
                {
                    callRepairableUpdateDeterioration!(rep, deltaTime * 10.0f);
                }
            }
        }

        RepairableFastHits++;
        return true;
    }

    private static bool Pre_Repairable_Update(Repairable __instance, float deltaTime)
    {
        if (repairableIsTinkeringRef == null) { return true; }
        Item item = __instance.Item;
        return !TryUpdateRepairableFast(__instance, item, GetItemMeta(item), deltaTime);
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SendMotionSensorSignal(Item item, Connection? stateOutConn, string signalOut, bool useUltraSignal)
    {
        if (useUltraSignal)
        {
            MapEntitySparseLoopOpt.SendSignalCached(item, stateOutConn, signalOut, stepsTaken: 1);
        }
        else
        {
            SendSignalCached(item, stateOutConn, signalOut, stepsTaken: 1);
        }
    }

    private static void UpdateMotionSensorCore(
        ItemComponent ms,
        Item item,
        Connection? stateOutConn,
        bool hasOnUse,
        float deltaTime,
        bool useUltraSignal)
    {
        bool needSig = MapEntitySparseLoopOpt.NeedsSignalOutput(item, stateOutConn);

        if (needSig && !hasOnUse && msStepAndReadAll != null)
        {
            Unsafe.SkipInit(out MotionSensorScanState scanAll);
            bool needScan = msStepAndReadAll(ms, deltaTime, out string? sigAll, out _, ref scanAll);
            if (!string.IsNullOrEmpty(sigAll))
            {
                SendMotionSensorSignal(item, stateOutConn, sigAll, useUltraSignal);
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
                SendMotionSensorSignal(item, stateOutConn, signalOut, useUltraSignal);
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

    private static void UpdateMotionSensorFast(ItemComponent ms, Item item, ItemFastMeta meta, float deltaTime) =>
        UpdateMotionSensorCore(ms, item, meta.StateOutConn, ms.HasAnyStatusEffects, deltaTime, useUltraSignal: false);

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
        UpdateMotionSensorCore(ms, item, stateOutConn, hasOnUseSE, deltaTime, useUltraSignal: true);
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

    internal static void UpdateMotionSensorFastDirect(ItemComponent ms, Item item, float deltaTime, Camera cam)
    {
        if (msReadSignal == null || msStepTimerAndReadScan == null || msSetMotionDetected == null)
        {
            ms.Update(deltaTime, cam);
            return;
        }
        UpdateMotionSensorFast(ms, item, GetItemMeta(item), deltaTime);
    }

    private static bool Pre_MotionSensor_Update(ItemComponent __instance, float deltaTime)
    {
        if (msReadSignal == null || msStepTimerAndReadScan == null || msSetMotionDetected == null) { return true; }
        Item item = __instance.Item;
        UpdateMotionSensorFast(__instance, item, GetItemMeta(item), deltaTime);
        return false;
    }

#if CLIENT
    internal static bool TryUpdateItemLabelScrollDirect(ItemLabel label, float deltaTime)
    {
        if (!canFastItemLabelScroll || itemLabelScrollCache == null) { return false; }
        string? sText = ItemLabelScrollingText(label);
        GUITextBlock? tb = ItemLabelTextBlock(label);
        float[]? widths = ItemLabelCharWidths(label);
        if (sText == null || tb == null || widths == null || widths.Length < sText.Length) { return false; }

        ref int scrollIdx = ref ItemLabelScrollIndex(label);
        if (scrollIdx < 0) { return false; }
        ref float scrollAmt = ref ItemLabelScrollAmount(label);
        scrollAmt -= deltaTime * label.ScrollSpeed;
        UpdateItemLabelScrollCore(label, sText, tb, widths, ref scrollIdx, ref scrollAmt);
        return true;
    }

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

    private static bool Pre_ReactorBase_Update(ReactorBase __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastReactorBase || inventorySlotsRef == null || itemSlotItemsRef == null ||
            poweredCurrPowerConsumptionRef == null || makeSignal == null ||
            itemConnectionsRef == null || connectionWiresRef == null || connectionLastSentRef == null)
        {
            return true;
        }

        Item item = __instance.Item;
        ReactorPrevAvailableFuel(__instance) = __instance.AvailableFuel;

        Character? lastAi = __instance.LastAIUser;
        if (lastAi != null && lastAi.SelectedItem != item && lastAi.CanInteractWith(item))
        {
            ref bool tryingBlowUp = ref ReactorLastUserTryingToBlowUp(__instance);
            if (!tryingBlowUp) { __instance.AutoTemp = true; }
            if (GameMain.NetworkMember?.IsServer ?? false) { ReactorUnsentChanges(__instance) = true; }
            tryingBlowUp = false;
            ReactorSetLastAIUser(__instance, null);
        }

        if (GameMain.GameSession is { RoundDuration: < 5 } &&
            ReactorLastUser(__instance) is not { IsPlayer: true } &&
            __instance.PowerOn && __instance.AutoTemp &&
            !__instance.CurrentlyControlledBySignals)
        {
            __instance.UpdateAutoTemp(100.0f, (float)(Timing.Step * 10.0f));
        }

        ApplyItemComponentStatusEffectsDirect(__instance, ActionType.OnActive, deltaTime);

        if (!__instance.PowerOn)
        {
            ReactorSetTargetPowerGenRate(__instance, ReactorGetPowerGenRateWhenDown(__instance));
            ReactorSetTargetOutputControlRate(__instance, ReactorGetOutputRateWhenDown(__instance));
        }
        else if (ReactorAutoTemp(__instance))
        {
            __instance.UpdateAutoTemp(speed: 2.0f, deltaTime, operatingCharacter: __instance.LastAIUser);
        }

        float powerGenRate = MathHelper.Lerp(
            ReactorGetPowerGenRate(__instance),
            Math.Min(ReactorGetTargetPowerGenRate(__instance), __instance.AvailableFuel),
            deltaTime);
        ReactorSetPowerGenRate(__instance, powerGenRate);
        ReactorSetOutputControlRate(
            __instance,
            MathHelper.Lerp(ReactorGetOutputControlRate(__instance), ReactorGetTargetOutputControlRate(__instance), deltaTime));

        float fuelLeft = 0.0f;
        ItemInventory? ownInv = item.OwnInventory;
        if (ownInv != null)
        {
            Inventory.ItemSlot[] slots = inventorySlotsRef(ownInv);
            int friendlyOutpostState = -1;
            for (int s = 0; s < slots.Length; s++)
            {
                List<Item> slotItems = itemSlotItemsRef(slots[s]);
                for (int k = 0; k < slotItems.Count; k++)
                {
                    Item fuelItem = slotItems[k];
                    if (!fuelItem.HasTag(Tags.ReactorFuel)) { continue; }
                    if (ReactorGetPowerGenRate(__instance) > 0.0f)
                    {
                        if (friendlyOutpostState < 0)
                        {
                            friendlyOutpostState = 0;
                            Submarine? sub = item.Submarine;
                            if (Level.IsLoadedOutpost && sub != null && sub.TeamID == CharacterTeamType.Team1)
                            {
                                foreach (Submarine connSub in SubConnectedSubs(sub))
                                {
                                    if (connSub.Info.IsOutpost && connSub.TeamID == CharacterTeamType.FriendlyNPC)
                                    {
                                        friendlyOutpostState = 1;
                                        break;
                                    }
                                }
                            }
                        }
                        if (friendlyOutpostState == 0)
                        {
                            fuelItem.Condition -= ReactorGetCurrentFuelConsumption(__instance, deltaTime);
                        }
                    }
                    fuelLeft += fuelItem.ConditionPercentage;
                }
            }
        }

        if (ReactorGetPowerGenRate(__instance) > 0.0f)
        {
            float maxPowerOut = ReactorGetMaxOutput(__instance);
            AITarget? aiTarget = item.AiTarget;
            if (aiTarget != null && maxPowerOut > 0.0f)
            {
                float range = Math.Abs(poweredCurrPowerConsumptionRef(__instance)) / maxPowerOut;
                aiTarget.SoundRange = MathHelper.Lerp(aiTarget.MinSoundRange, aiTarget.MaxSoundRange, range);
                Hull? hull = item.CurrentHull;
                if (hull != null)
                {
                    AITarget? hullAITarget = hull.AiTarget;
                    if (hullAITarget != null)
                    {
                        hullAITarget.SoundRange = Math.Max(hullAITarget.SoundRange, aiTarget.SoundRange);
                    }
                }
            }
        }

        ItemFastMeta meta = GetItemMeta(item);
        SendIntSignalCached(item, meta.PowerValOutConn, (int)-__instance.CurrPowerConsumption, ref meta.PrevReactorPower, ref meta.PrevReactorPowerStr);
        SendIntSignalCached(item, meta.LoadValOutConn, (int)__instance.Load, ref meta.PrevReactorLoad, ref meta.PrevReactorLoadStr);
        SendIntSignalCached(item, meta.FuelOutConn, (int)__instance.AvailableFuel, ref meta.PrevReactorFuel, ref meta.PrevReactorFuelStr);
        SendIntSignalCached(item, meta.FuelPctLeftConn, (int)fuelLeft, ref meta.PrevReactorFuelPct, ref meta.PrevReactorFuelPctStr);

#if CLIENT
        ReactorUpdateGraphs(__instance, deltaTime);
#endif
        ReactorUpdateNetworkEvents(__instance, deltaTime);

        ReactorBaseFastHits++;
        return false;
    }

    private static void UpdateVentFast(Vent vent, Item item, ItemFastMeta meta, float deltaTime)
    {
        vent.OxygenFlowBlockedTime -= deltaTime;

        Hull? hull = item.CurrentHull;
        if (hull == null || item.InWater) { return; }

        if (!ventHasAutoLinkedRef!(vent) && !string.IsNullOrEmpty(vent.LinkWithOtherVentsIdOrTag))
        {
            callVentLinkToVents!(vent);
        }

        ref float oxygenFlow = ref ventOxygenFlowRef!(vent);
        ref float oxygenFlowFromOthers = ref ventOxygenFlowFromOthersRef!(vent);

        float totalFlowBefore = vent.OxygenFlowBlockedTime > 0f ? 0f : oxygenFlow + oxygenFlowFromOthers;
        if (totalFlowBefore > 0.0f && vent.HasAnyStatusEffects)
        {
            ApplyItemComponentStatusEffectsDirect(vent, ActionType.OnActive, deltaTime);
        }

        oxygenFlowFromOthers = 0.0f;

        List<MapEntity> linked = item.linkedTo;
        if (linked.Count > 0)
        {
            int ver = linkedListVersionRef!(linked);
            if (meta.LinkedListVersion != ver)
            {
                int vCount = 0;
                int lCount = linked.Count;
                for (int i = 0; i < lCount; i++)
                {
                    if (linked[i] is Item li && li.GetComponent<Vent>() != null)
                    {
                        vCount++;
                    }
                }
                if (vCount == 0)
                {
                    meta.IntakeVents = Array.Empty<Vent>();
                }
                else
                {
                    var arr = new Vent[vCount];
                    int idx = 0;
                    for (int i = 0; i < lCount; i++)
                    {
                        if (linked[i] is Item li && li.GetComponent<Vent>() is Vent lv)
                        {
                            arr[idx++] = lv;
                        }
                    }
                    meta.IntakeVents = arr;
                }
                meta.LinkedListVersion = ver;
            }

            Vent[] intakeVents = meta.IntakeVents;
            float fixedCons = vent.FixedOxygenConsumptionFromOtherVents;
            bool shouldFlowToHull = vent.ShouldOxygenFlowToHull;
            for (int i = 0; i < intakeVents.Length; i++)
            {
                Vent linkedVent = intakeVents[i];
                float maxFlow = linkedVent.MaxOxygenFlowToOtherVents;
                if (maxFlow <= 0.0f) { continue; }
                Hull? linkedHull = linkedVent.Item.CurrentHull;
                if (linkedHull == null) { continue; }

                float oxygenDelta = 0.0f;
                if (fixedCons > 0.0f)
                {
                    if (linkedHull.Oxygen > fixedCons * deltaTime)
                    {
                        oxygenDelta = fixedCons;
                    }
                }
                else if (shouldFlowToHull)
                {
                    if (linkedHull.OxygenPercentage > hull.OxygenPercentage)
                    {
                        oxygenDelta = linkedHull.Oxygen;
                    }
                }

                if (oxygenDelta > maxFlow) { oxygenDelta = maxFlow; }
                if (oxygenDelta > 0.0f)
                {
                    linkedHull.Oxygen -= oxygenDelta * deltaTime;
                    oxygenFlowFromOthers += oxygenDelta;
                }
            }
        }

        float totalFlow = vent.OxygenFlowBlockedTime > 0f ? 0f : oxygenFlow + oxygenFlowFromOthers;
        ref float smoothed = ref ventSmoothedFlowRef!(vent);
        ref double lastTime = ref ventLastOxygenFlowTimeRef!(vent);

        if (totalFlow > 0.0f)
        {
            smoothed = totalFlow;
            lastTime = Timing.TotalTime;
        }
        else if (Timing.TotalTime > lastTime + 1.0)
        {
            if (smoothed > 1.0f)
            {
                smoothed = MathHelper.Lerp(smoothed, 0.0f, deltaTime * 10.0f);
            }
            else
            {
                smoothed = Math.Max(smoothed - deltaTime, 0.0f);
            }
        }

        if (vent.ShouldOxygenFlowToHull)
        {
            hull.Oxygen += totalFlow * deltaTime;
        }

        oxygenFlow = Math.Max(oxygenFlow - deltaTime * 1000.0f, 0.0f);
        VentCachedHits++;
    }

    private static bool Pre_Vent_Update(Vent __instance, float deltaTime)
    {
        if (ventOxygenFlowRef == null || linkedListVersionRef == null) { return true; }
        Item item = __instance.Item;
        UpdateVentFast(__instance, item, GetItemMeta(item), deltaTime);
        return false;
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

    private static void Post_PowerTransfer_MarkDirty(PowerTransfer __instance)
    {
        PtDirtyEpoch++;
        Item? item = __instance.Item;
        if (item != null && itemMetaTable.TryGet(item, out ItemFastMeta? meta))
        {
            meta.PtNeedsRefreshConnections = true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RefreshConnectionsIfDirty(PowerTransfer pt, Item item, ItemFastMeta meta)
    {
        List<Connection>? conns = item.Connections;
        if (conns == null) { return; }
        if (meta.PtNeedsRefreshConnections || ptConnDirtyRef!(pt).Count != conns.Count)
        {
            callPtRefreshConnections!(pt);
            meta.PtNeedsRefreshConnections = false;
        }
    }

    private static void UpdatePowerTransferFast(PowerTransfer pt, Item item, ItemFastMeta meta, float deltaTime)
    {
        RefreshConnectionsIfDirty(pt, item, meta);

        if (Timing.TotalTime > ptExtraLoadSetTimeRef!(pt) + 1.0)
        {
            ref float extraLoad = ref ptExtraLoadRef!(pt);
            if (extraLoad > 0.0f)
            {
                extraLoad = Math.Max(extraLoad - 1000.0f * deltaTime, 0.0f);
            }
            else if (extraLoad < 0.0f)
            {
                extraLoad = Math.Min(extraLoad + 1000.0f * deltaTime, 0.0f);
            }
        }

        if (!pt.CanTransfer)
        {
            PowerTransferFastHits++;
            return;
        }

        ref bool isBroken = ref ptIsBrokenRef!(pt);
        if (isBroken)
        {
            pt.SetAllConnectionsDirty();
            isBroken = false;
        }

        if (pt.HasAnyStatusEffects)
        {
            ApplyItemComponentStatusEffectsDirect(pt, ActionType.OnActive, deltaTime);
        }

        Connection? pwrConn = meta.PowerValOutConn;
        Connection? loadConn = meta.LoadValOutConn;
        bool pwrWired = pwrConn != null && MapEntitySparseLoopOpt.IsConnectionWired(pwrConn);
        bool loadWired = loadConn != null && MapEntitySparseLoopOpt.IsConnectionWired(loadConn);
        bool uiSelected = MapEntitySparseLoopOpt.ShouldUpdateUnwiredSignal(item);

        if (pwrWired || loadWired || uiSelected)
        {
            float powerReadingOut = 0.0f;
            float loadReadingOut = ptExtraLoadRef!(pt);
            float pLoad = ptPowerLoadRef!(pt);
            if (pLoad < 0.0f)
            {
                powerReadingOut = -pLoad;
                loadReadingOut = 0.0f;
            }
            Connection? pOut = GetSinglePowerOut(pt);
            if (pOut != null && pOut.Grid != null)
            {
                powerReadingOut = pOut.Grid.Power;
                loadReadingOut = pOut.Grid.Load;
            }

            if (pwrConn != null && (pwrWired || uiSelected))
            {
                int roundedPwr = (int)Math.Round(powerReadingOut);
                ref int prevPwr = ref ptPrevSentPowerRef!(pt);
                ref string? pwrSig = ref ptPowerSignalRef!(pt);
                if (prevPwr != roundedPwr || pwrSig == null)
                {
                    prevPwr = roundedPwr;
                    pwrSig = roundedPwr.ToString();
                }
                if (pwrWired) { SendSignalDirect(item, makeSignal!(pwrSig, 0, null, item, 0.0f, 1.0f), pwrConn); }
                else
                {
                    if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
                    connectionLastSentRef!(pwrConn) = makeSignal!(pwrSig, 0, null, item, 0.0f, 1.0f);
                }
            }

            if (loadConn != null && (loadWired || uiSelected))
            {
                int roundedLoad = (int)Math.Round(loadReadingOut);
                ref int prevLoad = ref ptPrevSentLoadRef!(pt);
                ref string? loadSig = ref ptLoadSignalRef!(pt);
                if (prevLoad != roundedLoad || loadSig == null)
                {
                    prevLoad = roundedLoad;
                    loadSig = roundedLoad.ToString();
                }
                if (loadWired) { SendSignalDirect(item, makeSignal!(loadSig, 0, null, item, 0.0f, 1.0f), loadConn); }
                else
                {
                    if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
                    connectionLastSentRef!(loadConn) = makeSignal!(loadSig, 0, null, item, 0.0f, 1.0f);
                }
            }
        }
        else if (item.LastSentSignalRecipients.Count > 0)
        {
            item.LastSentSignalRecipients.Clear();
        }

        if (pt.CanBeOverloaded && item.Repairables.Count > 0)
        {
            float maxOverVoltage = Math.Max(pt.OverloadVoltage, 1.0f);
            bool overload = FastGetVoltage(pt) > maxOverVoltage && GameMain.GameSession is not { RoundDuration: < 5 };
            pt.Overload = overload;
            if (overload && GameMain.NetworkMember is not { IsClient: true })
            {
                callPtUpdateOvervoltage!(pt, deltaTime);
            }
        }

        PowerTransferFastHits++;
    }

    private static bool Pre_PowerTransfer_Update(PowerTransfer __instance, float deltaTime)
    {
        if (ptConnDirtyRef == null || __instance.GetType() != typeof(PowerTransfer))
        {
            return true;
        }
        Item item = __instance.Item;
        UpdatePowerTransferFast(__instance, item, GetItemMeta(item), deltaTime);
        return false;
    }

    private static void UpdateRelayFast(PowerTransfer relay, Item item, ItemFastMeta meta, float deltaTime)
    {
        RefreshConnectionsIfDirty(relay, item, meta);

        bool isOn = relayGetIsOn!(relay);
        SendSignalCached(item, meta.StateOutConn, isOn ? "1" : "0");

        Connection? pwrConn = meta.PowerValOutConn;
        if (pwrConn != null && MapEntitySparseLoopOpt.NeedsSignalOutput(item, pwrConn))
        {
            int roundedPwr = (int)Math.Round(-ptPowerLoadRef!(relay));
            SendIntSignalCached(item, pwrConn, roundedPwr, ref meta.PrevRelayPowerInt, ref meta.PrevRelayPowerStr);
        }

        Connection? loadConn = meta.LoadValOutConn;
        if (loadConn != null && MapEntitySparseLoopOpt.NeedsSignalOutput(item, loadConn))
        {
            Connection? pOut = GetSinglePowerOut(relay);
            float dispLoad = (pOut != null && pOut.Grid != null) ? pOut.Grid.Load : 0.0f;
            int roundedLoad = (int)Math.Round(dispLoad);
            SendIntSignalCached(item, loadConn, roundedLoad, ref meta.PrevRelayLoadInt, ref meta.PrevRelayLoadStr);
        }

        ref bool isBroken = ref ptIsBrokenRef!(relay);
        if (isBroken)
        {
            relay.SetAllConnectionsDirty();
            isBroken = false;
        }

        if (relay.HasAnyStatusEffects)
        {
            ApplyItemComponentStatusEffectsDirect(relay, ActionType.OnActive, deltaTime);
        }

        if (relay.CanBeOverloaded && item.Repairables.Count > 0 && FastGetVoltage(relay) > relay.OverloadVoltage)
        {
            item.Condition = 0.0f;
        }

        RelayFastHits++;
    }

    private static bool Pre_RelayComponent_Update(PowerTransfer __instance, float deltaTime)
    {
        if (ptConnDirtyRef == null || relayGetIsOn == null) { return true; }
        Item item = __instance.Item;
        UpdateRelayFast(__instance, item, GetItemMeta(item), deltaTime);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetHullWaterPercentage(Hull hull)
    {
        return hull.WaterVolume / hull.Rect.Width > 1.0f
            ? MathHelper.Clamp((int)Math.Ceiling(hull.WaterPercentage), 0, 100)
            : 0;
    }

    private static void UpdateWaterDetectorFast(ItemComponent wd, Item item, ItemFastMeta meta, float deltaTime)
    {
        Hull? hull = item.CurrentHull;
        int waterPct = hull != null ? GetHullWaterPercentage(hull) : 0;

        float delay = wdGetDelay!(wd);
        bool isInWater = wdGetIsInWater!(wd);
        if (delay > 0.0f)
        {
            wdSetDelay!(wd, delay - deltaTime);
        }
        else
        {
            bool prevState = isInWater;
            isInWater = false;
            if (item.InWater)
            {
                isInWater = true;
            }
            else if (hull != null && waterPct > 0)
            {
                if (hull.Surface > item.Rect.Y - item.Rect.Height)
                {
                    isInWater = true;
                }
            }
            if (prevState != isInWater)
            {
                wdSetIsInWater!(wd, isInWater);
                wdSetDelay!(wd, 1.0f);
            }
        }

        string? signalOut = isInWater ? wdGetOutput!(wd) : wdGetFalseOutput!(wd);
        if (!string.IsNullOrEmpty(signalOut))
        {
            SendSignalCached(item, meta.SignalOutConn, signalOut);
        }

        if (hull != null)
        {
            Connection? pctConn = meta.WaterPctConn;
            if (pctConn != null && MapEntitySparseLoopOpt.NeedsSignalOutput(item, pctConn, out bool wired))
            {
                int prevPct = wdGetPrevPct!(wd);
                string? pctSig = wdGetPctSig!(wd);
                if (prevPct != waterPct || pctSig == null)
                {
                    wdSetPrevPct!(wd, waterPct);
                    pctSig = waterPct.ToString();
                    wdSetPctSig!(wd, pctSig);
                }
                if (wired) { SendSignalDirect(item, makeSignal!(pctSig, 0, null, item, 0.0f, 1.0f), pctConn); }
                else
                {
                    if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
                    connectionLastSentRef!(pctConn) = makeSignal!(pctSig, 0, null, item, 0.0f, 1.0f);
                }
            }
        }

        Connection? hpConn = meta.HighPressureConn;
        if (hpConn != null)
        {
            SendSignalCached(item, hpConn, (hull == null || hull.LethalPressure > 5.0f) ? "1" : "0");
        }

        WaterDetectorFastHits++;
    }

    private static bool Pre_WaterDetector_Update(ItemComponent __instance, float deltaTime)
    {
        if (wdGetDelay == null) { return true; }
        Item item = __instance.Item;
        UpdateWaterDetectorFast(__instance, item, GetItemMeta(item), deltaTime);
        return false;
    }

    private static void UpdatePowerContainerFast(PowerContainer pc, Item item, ItemFastMeta meta, float deltaTime)
    {
        float charge = pcChargeRef!(pc);
        ref float adjustedCap = ref pcAdjustedCapRef!(pc);
        ref float lastSentCharge = ref pcLastSentChargeRef!(pc);

        if (Math.Abs(charge - lastSentCharge) / adjustedCap > 0.05f)
        {
#if SERVER
            if (GameMain.Server != null && item.FullyInitialized)
            {
                item.CreateServerEvent(pc);
            }
#endif
            lastSentCharge = charge;
        }

        if (item.Connections == null)
        {
            PowerContainerFastHits++;
            return;
        }

        adjustedCap = pc.GetCapacity();
        pcIsRunningRef!(pc) = true;

        if (charge > 0.0f && pc.HasAnyStatusEffects)
        {
            ApplyItemComponentStatusEffectsDirect(pc, ActionType.OnActive, deltaTime);
        }

        if (meta.PowerValOutConn != null && MapEntitySparseLoopOpt.NeedsSignalOutput(item, meta.PowerValOutConn))
        {
            SendIntSignalCached(item, meta.PowerValOutConn, (int)Math.Round(pc.CurrPowerOutput), ref meta.PrevPcPower, ref meta.PrevPcPowerStr);
        }

        if (meta.LoadValOutConn != null && MapEntitySparseLoopOpt.NeedsSignalOutput(item, meta.LoadValOutConn))
        {
            Connection? pOut = GetSinglePowerOut(pc);
            float loadReading = (pOut != null && pOut.Grid != null) ? pOut.Grid.Load : 0.0f;
            SendIntSignalCached(item, meta.LoadValOutConn, (int)Math.Round(loadReading), ref meta.PrevPcLoad, ref meta.PrevPcLoadStr);
        }

        if (meta.ChargeConn != null && MapEntitySparseLoopOpt.NeedsSignalOutput(item, meta.ChargeConn))
        {
            SendIntSignalCached(item, meta.ChargeConn, (int)Math.Round(charge), ref meta.PrevPcCharge, ref meta.PrevPcChargeStr);
        }

        if (meta.ChargePctConn != null && MapEntitySparseLoopOpt.NeedsSignalOutput(item, meta.ChargePctConn))
        {
            SendIntSignalCached(item, meta.ChargePctConn, (int)Math.Round(charge / adjustedCap * 100.0f), ref meta.PrevPcChargePct, ref meta.PrevPcChargePctStr);
        }

        if (meta.ChargeRateConn != null && MapEntitySparseLoopOpt.NeedsSignalOutput(item, meta.ChargeRateConn))
        {
            SendIntSignalCached(item, meta.ChargeRateConn, (int)Math.Round(pcRechargeSpeedRef!(pc) / pcMaxRechargeSpeedRef!(pc) * 100.0f), ref meta.PrevPcChargeRate, ref meta.PrevPcChargeRateStr);
        }

        PowerContainerFastHits++;
    }

    private static bool Pre_PowerContainer_Update(PowerContainer __instance, float deltaTime)
    {
        if (pcChargeRef == null) { return true; }
        Item item = __instance.Item;
        UpdatePowerContainerFast(__instance, item, GetItemMeta(item), deltaTime);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateDelayFast(ItemComponent delay, ItemFastMeta meta)
    {
        if (delayGetQueueCount!(delay) == 0)
        {
            delay.IsActive = false;
            BoolDelayFastHits++;
            return true;
        }

        Connection? outConn = meta.SignalOutConn;
        if (outConn == null) { return false; }

        delayStepAndSend!(delay, outConn);
        BoolDelayFastHits++;
        return true;
    }

    private static bool Pre_DelayComponent_Update(ItemComponent __instance)
    {
        if (delayGetQueueCount == null || delayStepAndSend == null) { return true; }
        return !TryUpdateDelayFast(__instance, GetItemMeta(__instance.Item));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateBoolOpFast(ItemComponent bo, Item item, ItemFastMeta meta, float deltaTime)
    {
        float[] timeSince = boolOpGetTimeSince!(bo);
        float timeFrame = boolOpGetTimeFrame!(bo);
        int receivedInputs = 0;
        bool allInputsTimedOut = true;
        for (int i = 0; i < timeSince.Length; i++)
        {
            if (timeSince[i] <= timeFrame)
            {
                allInputsTimedOut = false;
                receivedInputs++;
            }
            timeSince[i] += deltaTime;
        }

        bool state = boolOpCallGetOutput!(bo, receivedInputs);
        string? signalOut = state ? boolOpGetOutput!(bo) : boolOpGetFalseOutput!(bo);
        if (string.IsNullOrEmpty(signalOut))
        {
            if (!state && allInputsTimedOut) { bo.IsActive = false; }
            BoolDelayFastHits++;
            return;
        }

        Character?[] senders = boolOpGetSenders!(bo);
        SendSignalCached(item, meta.SignalOutConn, signalOut, stepsTaken: 0, sender: senders[0] ?? senders[1]);
        BoolDelayFastHits++;
    }

    private static bool Pre_BooleanOperator_Update(ItemComponent __instance, float deltaTime)
    {
        if (boolOpGetTimeSince == null || boolOpCallGetOutput == null) { return true; }
        Item item = __instance.Item;
        UpdateBoolOpFast(__instance, item, GetItemMeta(item), deltaTime);
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static SignalRecvSlot[] BuildSignalReceivers(List<ItemComponent> comps)
    {
        int count = comps.Count;
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            Type t = comps[i].GetType();
            if (t == typeof(ConnectionPanel) || t == typeof(Repairable) || t == typeof(Holdable))
            {
                continue;
            }
            kept++;
        }
        if (kept == 0) { return Array.Empty<SignalRecvSlot>(); }

        var slots = new SignalRecvSlot[kept];
        int idx = 0;
        for (int i = 0; i < count; i++)
        {
            ItemComponent ic = comps[i];
            Type t = ic.GetType();
            if (t == typeof(ConnectionPanel) || t == typeof(Repairable) || t == typeof(Holdable))
            {
                continue;
            }
            SignalRecvKind kind = SignalRecvKind.Generic;
            if (t == typeof(Door)) { kind = SignalRecvKind.Door; }
            else if (t == typeof(LightComponent)) { kind = SignalRecvKind.Light; }
            else if (boolOpType != null && boolOpType.IsAssignableFrom(t) &&
                     boolOpGetTimeSince != null && boolOpGetSenders != null &&
                     t.GetMethod(nameof(ItemComponent.ReceiveSignal), BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly) == null)
            {
                kind = SignalRecvKind.BoolOp;
            }
            else if (ReferenceEquals(t, notCompType) && notSetSignalReceived != null)
            {
                kind = SignalRecvKind.Not;
            }
            slots[idx++] = new SignalRecvSlot { Comp = ic, Kind = kind };
        }
        return slots;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SendSignalIntoConnectionFast(Signal signal, Connection conn)
    {
        connectionLastRecvRef!(conn) = signal;
        Item targetItem = conn.Item;
        string connName = conn.Name;
        string sigVal = signal.value;

        ItemFastMeta targetMeta = GetItemMeta(targetItem);
        List<ItemComponent> comps = targetItem.Components;
        int ver = compListVersionRef!(comps);
        if (targetMeta.AllCompListVersion != ver)
        {
            targetMeta.SignalReceivers = BuildSignalReceivers(comps);
            targetMeta.AllCompListVersion = ver;
        }

        SignalRecvSlot[] slots = targetMeta.SignalReceivers;
        uint rMask = directRecvMask;
        for (int i = 0; i < slots.Length; i++)
        {
            ItemComponent ic = slots[i].Comp;
            if (ic.IgnoreSignals) { continue; }

            SignalRecvKind kind = slots[i].Kind;
            if (kind == SignalRecvKind.Generic || (rMask & (1u << (int)kind)) == 0)
            {
                ic.ReceiveSignal(signal, conn);
                continue;
            }

            switch (kind)
            {
                case SignalRecvKind.Door:
                {
                    Door door = (Door)ic;
                    if (door.IsStuck || door.IsJammed) { NoopReceiverSkips++; continue; }
                    if (connName == "set_state" && door.PredictedState == null && doorIsOpenRef!(door) == (sigVal != "0"))
                    {
                        NoopReceiverSkips++;
                        continue;
                    }
                    if (connName == "toggle" && sigVal == "0")
                    {
                        NoopReceiverSkips++;
                        continue;
                    }
                    door.ReceiveSignal(signal, conn);
                    break;
                }
                case SignalRecvKind.Light:
                {
                    LightComponent lc = (LightComponent)ic;
                    if (connName == "set_state")
                    {
                        bool want = sigVal != "0";
                        if (lc.IsOn == want && lc.IsActive == want)
                        {
                            NoopReceiverSkips++;
                            continue;
                        }
                    }
                    else if (connName == "toggle" && sigVal == "0")
                    {
                        NoopReceiverSkips++;
                        continue;
                    }
                    lc.ReceiveSignal(signal, conn);
                    break;
                }
                case SignalRecvKind.BoolOp:
                {
                    if (connName == "signal_in1")
                    {
                        if (sigVal == "0") { NoopReceiverSkips++; continue; }
                        boolOpGetTimeSince!(ic)[0] = 0.0f;
                        boolOpGetSenders!(ic)[0] = signal.sender;
                        ic.IsActive = true;
                        MapEntitySparseLoopOpt.NotifyBoolOpWoke(targetItem, ic);
                        continue;
                    }
                    if (connName == "signal_in2")
                    {
                        if (sigVal == "0") { NoopReceiverSkips++; continue; }
                        boolOpGetTimeSince!(ic)[1] = 0.0f;
                        boolOpGetSenders!(ic)[1] = signal.sender;
                        ic.IsActive = true;
                        MapEntitySparseLoopOpt.NotifyBoolOpWoke(targetItem, ic);
                        continue;
                    }
                    ic.ReceiveSignal(signal, conn);
                    break;
                }
                case SignalRecvKind.Not:
                {
                    if (connName != "signal_in") { NoopReceiverSkips++; continue; }
                    Signal outSig = signal;
                    outSig.value = string.IsNullOrEmpty(sigVal) || sigVal == "0" ? "1" : "0";
                    outSig.power = 0.0f;
                    Connection? notOut = targetMeta.SignalOutConn;
                    if (notOut != null)
                    {
                        if (outSig.stepsTaken < 5)
                        {
                            if (MapEntitySparseLoopOpt.IsConnectionWired(notOut))
                            {
                                SendSignalDirect(targetItem, outSig, notOut);
                            }
                            else
                            {
                                if (targetItem.LastSentSignalRecipients.Count > 0)
                                {
                                    targetItem.LastSentSignalRecipients.Clear();
                                }
                                ref Signal lastSent = ref connectionLastSentRef!(notOut);
                                if (MapEntitySparseLoopOpt.ShouldUpdateUnwiredSignal(targetItem) || !string.Equals(lastSent.value, outSig.value, StringComparison.Ordinal))
                                {
                                    lastSent = outSig;
                                }
                            }
                        }
                        else
                        {
                            outSig.source ??= targetItem;
                            targetItem.SendSignal(outSig, notOut);
                        }
                    }
                    notSetSignalReceived!(ic, true);
                    continue;
                }
                default:
                    ic.ReceiveSignal(signal, conn);
                    break;
            }
        }

        List<StatusEffect>? effects = conn.Effects;
        if (effects == null || sigVal == "0") { return; }
        int eCount = effects.Count;
        float step = (float)Timing.Step;
        for (int i = 0; i < eCount; i++)
        {
            ApplyItemStatusEffectDirect(targetItem, effects[i], ActionType.OnUse, step);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool SendConnectionSignalBodyFast(Connection conn, Signal signal, HashSet<Identifier>? luaSigIds)
    {
        connectionLastSentRef!(conn) = signal;
        ref bool enumWires = ref connectionEnumeratingWiresRef!(conn);
        enumWires = true;

        Item thisItem = conn.Item;
        List<Connection>? srcRecips = signal.source?.LastSentSignalRecipients;
        bool checkPrefabSig = luaSigIds != null;
        bool anyPrefabSigMatch = false;

#if SERVER
        List<Connection> recips = conn.Recipients;
        for (int i = 0; i < recips.Count; i++)
        {
            Connection recipient = recips[i];
            if (recipient == null) { continue; }
            if (checkPrefabSig && recipient.Item?.Prefab is { } rPrefab && luaSigIds!.Contains(rPrefab.Identifier))
            {
                anyPrefabSigMatch = true;
            }
            if (ReferenceEquals(recipient.Item, thisItem)) { continue; }
            if (srcRecips != null)
            {
                int srCount = srcRecips.Count;
                if (srCount > 0 && ReferenceEquals(srcRecips[srCount - 1], recipient)) { continue; }
                srcRecips.Add(recipient);
            }
            SendSignalIntoConnectionFast(signal, recipient);
        }
#else
        HashSet<Wire> wires = connectionWiresRef!(conn);
        if (wires.Count > 0)
        {
            if (MapEntitySparseLoopOpt.CanFastWireRegister)
            {
                bool colorComputed = false;
                Color signalColor = default;
                float nowUnpaused = (float)Timing.TotalTimeUnpaused;
                foreach (Wire wire in wires)
                {
                    Connection[] wConns = wire.Connections;
                    bool fromFirst = ReferenceEquals(conn, wConns[0]);
                    Connection? recipient = fromFirst
                        ? wConns[1]
                        : (ReferenceEquals(conn, wConns[1]) ? wConns[0] : null);
                    if (recipient == null) { continue; }
                    if (checkPrefabSig && recipient.Item?.Prefab is { } rPrefab && luaSigIds!.Contains(rPrefab.Identifier))
                    {
                        anyPrefabSigMatch = true;
                    }
                    if (ReferenceEquals(recipient.Item, thisItem)) { continue; }
                    if (srcRecips != null)
                    {
                        int srCount = srcRecips.Count;
                        if (srCount > 0 && ReferenceEquals(srcRecips[srCount - 1], recipient)) { continue; }
                        srcRecips.Add(recipient);
                    }
                    if (!colorComputed)
                    {
                        signalColor = MapEntitySparseLoopOpt.GetWireSignalColorFast(signal.value);
                        colorComputed = true;
                    }
                    MapEntitySparseLoopOpt.RegisterWireSignalFast(wire, conn, signalColor, nowUnpaused);
                    SendSignalIntoConnectionFast(signal, recipient);
                }
            }
            else
            {
                foreach (Wire wire in wires)
                {
                    Connection? recipient = wire.OtherConnection(conn);
                    if (recipient == null) { continue; }
                    if (checkPrefabSig && recipient.Item?.Prefab is { } rPrefab && luaSigIds!.Contains(rPrefab.Identifier))
                    {
                        anyPrefabSigMatch = true;
                    }
                    if (ReferenceEquals(recipient.Item, thisItem)) { continue; }
                    if (srcRecips != null)
                    {
                        int srCount = srcRecips.Count;
                        if (srCount > 0 && ReferenceEquals(srcRecips[srCount - 1], recipient)) { continue; }
                        srcRecips.Add(recipient);
                    }
                    wire.RegisterSignal(signal, source: conn);
                    SendSignalIntoConnectionFast(signal, recipient);
                }
            }
        }
#endif

        List<CircuitBoxConnection> cbConns = conn.CircuitBoxConnections;
        int cbCount = cbConns.Count;
        for (int i = 0; i < cbCount; i++)
        {
            cbConns[i].ReceiveSignal(signal);
        }

        enumWires = false;

        HashSet<Wire> removedWires = connectionRemovedWiresRef!(conn);
        if (removedWires.Count > 0)
        {
            HashSet<Wire> w = connectionWiresRef!(conn);
            foreach (Wire rw in removedWires)
            {
                w.Remove(rw);
            }
            removedWires.Clear();
        }

        ConnFastSends++;
        if (anyPrefabSigMatch)
        {
            LuaCsFastPath.DispatchPrefabSignalHooks(conn, signal, luaSigIds!);
            return true;
        }
        return false;
    }

    private static bool Pre_Connection_SendSignal(Connection __instance, Signal signal)
    {
        if (connectionLastSentRef == null || connectionWiresRef == null) { return true; }
        SendConnectionSignalBodyFast(__instance, signal, luaSigIds: null);
        return false;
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

    private static FastActiveCond[] BuildActiveCondEntries(Item item, List<PropertyConditional> conds)
    {
        int count = conds.Count;
        var entries = new FastActiveCond[count];
        List<ItemComponent> comps = item.Components;

        for (int i = 0; i < count; i++)
        {
            PropertyConditional cond = conds[i];
            var entry = new FastActiveCond
            {
                Kind = FastCondKind.Fallback,
                Cond = cond,
                Op = cond.ComparisonOperator,
                FloatVal = cond.FloatValue ?? 0.0f,
                BoolVal = cond.AttributeValue != null && cond.AttributeValue.IsTrueString(),
                IsNotEquals = cond.ComparisonOperator == PropertyConditional.ComparisonOperatorType.NotEquals
            };

            if (!cond.TargetContainer &&
                cond.Type == PropertyConditional.ConditionType.PropertyValueOrAffliction)
            {
                string? targetCompName = cond.TargetItemComponent;
                Identifier attr = cond.AttributeName;

                if (cond.TargetContainedItem)
                {
                    if (string.IsNullOrEmpty(targetCompName) && cond.FloatValue.HasValue &&
                        getOwnInventoriesCount != null && getOwnInventoryAt != null &&
                        inventorySlotsRef != null && itemSlotItemsRef != null)
                    {
                        if (attr == "conditionpercentage") { entry.Kind = FastCondKind.ContainedItemConditionPercentage; }
                        else if (attr == "condition") { entry.Kind = FastCondKind.ContainedItemCondition; }
                    }
                }
                else if (string.IsNullOrEmpty(targetCompName))
                {
                    if (cond.FloatValue.HasValue)
                    {
                        if (attr == "conditionpercentage") { entry.Kind = FastCondKind.ItemConditionPercentage; }
                        else if (attr == "condition") { entry.Kind = FastCondKind.ItemCondition; }
                    }
                }
                else
                {
                    ItemComponent? matched = null;
                    int matchCount = 0;
                    for (int c = 0; c < comps.Count; c++)
                    {
                        if (comps[c].Name == targetCompName)
                        {
                            matched = comps[c];
                            matchCount++;
                        }
                    }

                    if (matchCount == 1 && matched != null)
                    {
                        entry.TargetComp = matched;
                        bool isEqOrNeq = cond.ComparisonOperator == PropertyConditional.ComparisonOperatorType.Equals ||
                                         cond.ComparisonOperator == PropertyConditional.ComparisonOperatorType.NotEquals;

                        if (matched is PowerTransfer && isEqOrNeq && attr == "overload")
                        {
                            entry.Kind = FastCondKind.PowerTransferOverload;
                        }
                        else if (matched is Powered && cond.FloatValue.HasValue && attr == "voltage")
                        {
                            entry.Kind = FastCondKind.PoweredVoltage;
                        }
                        else if (matched is DockingPort && isEqOrNeq && attr == "docked")
                        {
                            entry.Kind = FastCondKind.DockingPortDocked;
                        }
                        else if (matched is PowerContainer && cond.FloatValue.HasValue)
                        {
                            if (attr == "rechargeratio") { entry.Kind = FastCondKind.PowerContainerRechargeRatio; }
                            else if (attr == "currpowerconsumption") { entry.Kind = FastCondKind.PowerContainerCurrPower; }
                        }
                        else if (matched is ItemContainer && cond.FloatValue.HasValue && attr == "containednonbrokenitemcount")
                        {
                            entry.Kind = FastCondKind.ItemContainerNonBrokenCount;
                        }
                        else if (matched is Controller && isEqOrNeq && attr == "state")
                        {
                            entry.Kind = FastCondKind.ControllerState;
                        }
                        else if (matched is Engine && cond.FloatValue.HasValue && attr == "currentvolume")
                        {
                            entry.Kind = FastCondKind.EngineCurrentVolume;
                        }
                        else if (matched is Repairable && cond.FloatValue.HasValue && attr == "stressdeteriorationmultiplier")
                        {
                            entry.Kind = FastCondKind.RepairableStressMult;
                        }
                    }
                }
            }

            entries[i] = entry;
        }

        return entries;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EvalFastActiveCond(Item item, ref FastActiveCond e)
    {
        switch (e.Kind)
        {
            case FastCondKind.PowerTransferOverload:
                ItemFastCondHits++;
                return (((PowerTransfer)e.TargetComp!).Overload == e.BoolVal) != e.IsNotEquals;

            case FastCondKind.ItemConditionPercentage:
                ItemFastCondHits++;
                return PropertyConditional.CompareFloat(item.ConditionPercentage, e.FloatVal, e.Op);

            case FastCondKind.PoweredVoltage:
                ItemFastCondHits++;
                return PropertyConditional.CompareFloat(FastGetVoltage((Powered)e.TargetComp!), e.FloatVal, e.Op);

            case FastCondKind.DockingPortDocked:
                ItemFastCondHits++;
                return (((DockingPort)e.TargetComp!).Docked == e.BoolVal) != e.IsNotEquals;

            case FastCondKind.PowerContainerRechargeRatio:
                ItemFastCondHits++;
                return PropertyConditional.CompareFloat(((PowerContainer)e.TargetComp!).RechargeRatio, e.FloatVal, e.Op);

            case FastCondKind.PowerContainerCurrPower:
                ItemFastCondHits++;
                return PropertyConditional.CompareFloat(((PowerContainer)e.TargetComp!).CurrPowerConsumption, e.FloatVal, e.Op);

            case FastCondKind.ItemContainerNonBrokenCount:
                ItemFastCondHits++;
                return PropertyConditional.CompareFloat(CountNonBrokenItemsFast((ItemContainer)e.TargetComp!), e.FloatVal, e.Op);

            case FastCondKind.ItemCondition:
                ItemFastCondHits++;
                return PropertyConditional.CompareFloat(item.Condition, e.FloatVal, e.Op);

            case FastCondKind.ContainedItemConditionPercentage:
            case FastCondKind.ContainedItemCondition:
            {
                ItemFastCondHits++;
                bool pct = e.Kind == FastCondKind.ContainedItemConditionPercentage;
                int invCount = getOwnInventoriesCount!(item);
                var getSlots = inventorySlotsRef!;
                var getSlotItems = itemSlotItemsRef!;
                for (int iv = 0; iv < invCount; iv++)
                {
                    ItemInventory inv = getOwnInventoryAt!(item, iv);
                    Inventory.ItemSlot[] slots = getSlots(inv);
                    for (int s = 0; s < slots.Length; s++)
                    {
                        List<Item> slotItems = getSlotItems(slots[s]);
                        int sc = slotItems.Count;
                        for (int k = 0; k < sc; k++)
                        {
                            Item ci = slotItems[k];
                            float val = pct ? ci.ConditionPercentage : ci.Condition;
                            if (PropertyConditional.CompareFloat(val, e.FloatVal, e.Op))
                            {
                                return true;
                            }
                        }
                    }
                }
                return false;
            }

            case FastCondKind.ControllerState:
                ItemFastCondHits++;
                return (((Controller)e.TargetComp!).State == e.BoolVal) != e.IsNotEquals;

            case FastCondKind.EngineCurrentVolume:
                ItemFastCondHits++;
                return PropertyConditional.CompareFloat(((Engine)e.TargetComp!).CurrentVolume, e.FloatVal, e.Op);

            case FastCondKind.RepairableStressMult:
                ItemFastCondHits++;
                return PropertyConditional.CompareFloat(((Repairable)e.TargetComp!).StressDeteriorationMultiplier, e.FloatVal, e.Op);

            default:
                return item.ConditionalMatches(e.Cond);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[] BuildUpdateCompKinds(List<ItemComponent> uComps)
    {
        int n = uComps.Count;
        var kinds = new byte[n];
        for (int i = 0; i < n; i++)
        {
            ItemComponent ic = uComps[i];
            byte k = (byte)UpdateCompKind.Other;
            if (ic is LightComponent) { k = (byte)UpdateCompKind.Light; }
            else if (ic is Repairable) { k = (byte)UpdateCompKind.Repairable; }
            else if (ic is Door) { k = (byte)UpdateCompKind.Door; }
            else if (ic is Vent) { k = (byte)UpdateCompKind.Vent; }
            else if (ic is PowerTransfer pt)
            {
                Type ptT = pt.GetType();
                if (ptT == typeof(PowerTransfer)) { k = (byte)UpdateCompKind.PowerTransfer; }
                else if (ReferenceEquals(ptT, relayType)) { k = (byte)UpdateCompKind.Relay; }
            }
            else if (ic is PowerContainer) { k = (byte)UpdateCompKind.PowerContainer; }
            else
            {
                Type icT = ic.GetType();
                if (ReferenceEquals(icT, motionSensorType)) { k = (byte)UpdateCompKind.MotionSensor; }
                else if (ReferenceEquals(icT, waterDetectorType)) { k = (byte)UpdateCompKind.WaterDetector; }
                else if (ReferenceEquals(icT, delayType)) { k = (byte)UpdateCompKind.Delay; }
                else if (boolOpType != null && boolOpType.IsAssignableFrom(icT)) { k = (byte)UpdateCompKind.BoolOp; }
            }
            kinds[i] = k;
        }
        return kinds;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryDispatchComponentByKind(byte kind, ItemComponent ic, Item item, ItemFastMeta meta, float deltaTime)
    {
        if ((directUpdateMask & (1u << kind)) == 0)
        {
            return false;
        }
        switch ((UpdateCompKind)kind)
        {
            case UpdateCompKind.Light:
                return lightBrightnessRef != null && TryUpdateLightFast((LightComponent)ic, item, meta);
            case UpdateCompKind.Repairable:
                return repairableIsTinkeringRef != null && TryUpdateRepairableFast((Repairable)ic, item, meta, deltaTime);
            case UpdateCompKind.Door:
                return doorIsBrokenRef != null && TryUpdateDoorFast((Door)ic, item, meta, deltaTime);
            case UpdateCompKind.Vent:
                if (ventOxygenFlowRef != null && linkedListVersionRef != null)
                {
                    UpdateVentFast((Vent)ic, item, meta, deltaTime);
                    return true;
                }
                return false;
            case UpdateCompKind.PowerTransfer:
                if (ptConnDirtyRef != null)
                {
                    UpdatePowerTransferFast((PowerTransfer)ic, item, meta, deltaTime);
                    return true;
                }
                return false;
            case UpdateCompKind.Relay:
                if (ptConnDirtyRef != null && relayGetIsOn != null)
                {
                    UpdateRelayFast((PowerTransfer)ic, item, meta, deltaTime);
                    return true;
                }
                return false;
            case UpdateCompKind.PowerContainer:
                if (pcChargeRef != null)
                {
                    UpdatePowerContainerFast((PowerContainer)ic, item, meta, deltaTime);
                    return true;
                }
                return false;
            case UpdateCompKind.MotionSensor:
                if (msReadSignal != null && msStepTimerAndReadScan != null && msSetMotionDetected != null)
                {
                    UpdateMotionSensorFast(ic, item, meta, deltaTime);
                    return true;
                }
                return false;
            case UpdateCompKind.WaterDetector:
                if (wdGetDelay != null)
                {
                    UpdateWaterDetectorFast(ic, item, meta, deltaTime);
                    return true;
                }
                return false;
            case UpdateCompKind.Delay:
                return delayGetQueueCount != null && delayStepAndSend != null && TryUpdateDelayFast(ic, meta);
            case UpdateCompKind.BoolOp:
                if (boolOpGetTimeSince != null && boolOpCallGetOutput != null)
                {
                    UpdateBoolOpFast(ic, item, meta, deltaTime);
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Pre_Item_Update(Item __instance, float deltaTime, Camera cam)
    {
        if (!__instance.IsActive || __instance.IsDisabled || __instance.IsInRemoveQueue)
        {
            return false;
        }
        return UpdateActiveItemFast(__instance, deltaTime, cam);
    }

    internal static bool UpdateActiveItemFast(Item item, float deltaTime, Camera cam)
    {
        var hasSEArr = itemHasStatusEffectsRef;
        if (hasSEArr == null) { return true; }

        ConcurrentQueue<float>? iq = itemImpactQueueRef!(item);
        if (iq != null)
        {
            while (iq.TryDequeue(out float impact))
            {
                item.ReceiveImpact(impact);
            }
        }

        if (itemIsDroppedStackOwnerRef!(item) && item.body != null)
        {
            List<Item>? ds = itemDroppedStackRef!(item);
            if (ds != null)
            {
                Vector2 simPos = item.SimPosition;
                float rot = item.body.Rotation;
                for (int i = 0; i < ds.Count; i++)
                {
                    Item sub = ds[i];
                    if (!ReferenceEquals(sub, item))
                    {
                        sub.body.Enabled = false;
                        sub.body.SetTransformIgnoreContacts(simPos, rot);
                    }
                }
            }
        }

        AITarget? aiTgt = itemAiTargetRef!(item);
        if (aiTgt != null && aiTgt.NeedsUpdate)
        {
            aiTgt.Update(deltaTime);
        }

        bool[] hasSE = hasSEArr(item);
        Inventory? parentInv = itemParentInventoryRef!(item);
        ActionType containedType = parentInv == null ? ActionType.OnNotContained : ActionType.OnContained;
        bool hasAlways = hasSE[(int)ActionType.Always];
        bool hasContained = hasSE[(int)containedType];
        if (hasAlways || hasContained)
        {
            Character? ownerChar = (parentInv as CharacterInventory)?.Owner as Character;
            if (hasAlways)
            {
                ApplyItemStatusEffectsDirect(item, ActionType.Always, deltaTime, character: ownerChar);
            }
            if (hasContained)
            {
                ApplyItemStatusEffectsDirect(item, containedType, deltaTime, character: ownerChar);
            }
        }

        List<ItemComponent> uComps = itemUpdateableCompsRef!(item);
        int uCount = uComps.Count;
        if (uCount > 0)
        {
            ItemFastMeta meta = GetItemMeta(item);
            float condVal = itemConditionRef!(item);
            int uVer = compListVersionRef!(uComps);
            if (meta.UpdateCompListVersion != uVer)
            {
                meta.UpdateCompKinds = BuildUpdateCompKinds(uComps);
                meta.UpdateCompListVersion = uVer;
                meta.ActiveCondCompCountSnapshot = -1;
            }
            byte[] uKinds = meta.UpdateCompKinds;
            int maxSteps = Math.Max(item.Components.Count, uCount);

            for (int i = 0, steps = 0; i < uCount && steps < maxSteps; i++, steps++)
            {
                ItemComponent ic = uComps[i];
                bool isParentInactive = ic.InheritParentIsActive && ic.Parent is { IsActive: false };

                List<PropertyConditional>? actConds = ic.IsActiveConditionals;
                if (actConds != null && !isParentInactive)
                {
                    if (meta.ActiveCondsBySlot == null || meta.ActiveCondCompCountSnapshot != uCount)
                    {
                        meta.ActiveCondsBySlot = new FastActiveCond[]?[uCount];
                        meta.ActiveCondCompCountSnapshot = uCount;
                    }
                    FastActiveCond[]? entries = meta.ActiveCondsBySlot[i];
                    if (entries == null || entries.Length != actConds.Count)
                    {
                        entries = BuildActiveCondEntries(item, actConds);
                        meta.ActiveCondsBySlot[i] = entries;
                    }

                    if (ic.IsActiveConditionalComparison == PropertyConditional.LogicalOperatorType.And)
                    {
                        bool shouldBeActive = true;
                        for (int c = 0; c < entries.Length; c++)
                        {
                            if (!EvalFastActiveCond(item, ref entries[c]))
                            {
                                shouldBeActive = false;
                                break;
                            }
                        }
                        ic.IsActive = shouldBeActive;
                    }
                    else
                    {
                        bool shouldBeActive = false;
                        for (int c = 0; c < entries.Length; c++)
                        {
                            if (EvalFastActiveCond(item, ref entries[c]))
                            {
                                shouldBeActive = true;
                                break;
                            }
                        }
                        ic.IsActive = shouldBeActive;
                    }
                }

#if CLIENT
                if (ic.HasSounds)
                {
                    ic.PlaySound(ActionType.Always);
                    ic.UpdateSounds();
                    if (!ic.WasUsed) { ic.StopSounds(ActionType.OnUse); }
                    if (!ic.WasSecondaryUsed) { ic.StopSounds(ActionType.OnSecondaryUse); }
                }
#endif
                ic.WasUsed = false;
                ic.WasSecondaryUsed = false;

                if (ic.IsActive || ic.UpdateWhenInactive)
                {
                    if (!ic.UpdateWhenBroken && condVal <= 0.0f)
                    {
                        ic.UpdateBroken(deltaTime, cam);
                    }
                    else
                    {
                        byte kind = (uint)i < (uint)uKinds.Length ? uKinds[i] : (byte)UpdateCompKind.Other;
                        if (kind == (byte)UpdateCompKind.Other || !TryDispatchComponentByKind(kind, ic, item, meta, deltaTime))
                        {
                            ic.Update(deltaTime, cam);
                        }
#if CLIENT
                        if (ic.IsActive)
                        {
                            if (ic.IsActiveTimer > 0.02f)
                            {
                                ic.PlaySound(ActionType.OnActive);
                            }
                            ic.IsActiveTimer += deltaTime;
                        }
#endif
                    }
                    condVal = itemConditionRef!(item);
                }

                int newUVer = compListVersionRef!(uComps);
                if (newUVer != uVer)
                {
                    uVer = newUVer;
                    uCount = uComps.Count;
                    meta.UpdateCompKinds = BuildUpdateCompKinds(uComps);
                    meta.UpdateCompListVersion = uVer;
                    meta.ActiveCondCompCountSnapshot = -1;
                    uKinds = meta.UpdateCompKinds;
                    if (!((uint)i < (uint)uCount && ReferenceEquals(uComps[i], ic)))
                    {
                        int newIdx = uComps.IndexOf(ic);
                        i = newIdx >= 0 ? newIdx : i - 1;
                    }
                }
            }
        }

        if (item.Removed) { return false; }

        bool hasInW = itemHasInWaterSERef!(item);
        bool hasNotInW = itemHasNotInWaterSERef!(item);
        bool needsWaterCheck = hasInW || hasNotInW;

        PhysicsBody? body = item.body;
        if (body != null && body.Enabled)
        {
            Vector2 lv = body.LinearVelocity;
            if (Math.Abs(lv.X) > 0.01f || Math.Abs(lv.Y) > 0.01f || itemTransformDirtyRef!(item))
            {
                if (body.CollisionCategories != Category.None)
                {
                    item.UpdateTransform();
                }
                if (item.CurrentHull == null && Level.Loaded != null && body.SimPosition.Y < ConvertUnits.ToSimUnits(Level.MaxEntityDepth))
                {
                    Entity.Spawner?.AddItemToRemoveQueue(item);
                    return false;
                }
            }
            needsWaterCheck = true;
            callItemUpdateNetPosition!(item, deltaTime);
            if (itemInWaterRef!(item))
            {
                callItemApplyWaterForces!(item);
                item.CurrentHull?.ApplyFlowForces(deltaTime, item);
            }
        }

        if (needsWaterCheck)
        {
            ref bool inWater = ref itemInWaterRef!(item);
            bool wasInWater = inWater;
            bool inWaterProof = itemInWaterProofContainerRef!(item);
            if (inWaterProof)
            {
                inWater = false;
            }
            else
            {
                Hull? ch = item.CurrentHull;
                inWater = ch == null || (ch.WaterVolume > 0.0f && item.Position.Y < ch.Surface);
            }

            if (inWater && !wasInWater && item.CurrentHull != null && body != null && body.LinearVelocity.Y < -1.0f)
            {
#if CLIENT
                callItemSplash!(item);
#endif
                if (item.GetComponent<Projectile>() is not { IsActive: true })
                {
                    body.LinearVelocity *= 0.2f;
                }
            }

            if (itemConditionRef!(item) > 0.0f)
            {
                if (inWater)
                {
                    if (hasInW)
                    {
                        ApplyItemStatusEffectsDirect(item, ActionType.InWater, deltaTime, character: item.GetRootInventoryOwner() as Character);
                    }
                }
                else if (hasNotInW)
                {
                    ApplyItemStatusEffectsDirect(item, ActionType.NotInWater, deltaTime, character: item.GetRootInventoryOwner() as Character);
                }
            }

            if (inWaterProof && !hasNotInW)
            {
                needsWaterCheck = false;
            }
        }

        if (uComps.Count == 0 &&
            !needsWaterCheck &&
            (aiTgt == null || !aiTgt.NeedsUpdate) &&
            !hasSE[(int)ActionType.Always] &&
            !hasSE[(int)(itemParentInventoryRef(item) == null ? ActionType.OnNotContained : ActionType.OnContained)] &&
            (body == null || !body.Enabled))
        {
#if CLIENT
            callItemClearPositionBuffer!(item);
#endif
            item.IsActive = false;
        }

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

    private static SignalFactoryDelegate? BuildMakeSignal()
    {
        ConstructorInfo? ctor = AccessTools.Constructor(
            typeof(Signal),
            new[] { typeof(string), typeof(int), typeof(Character), typeof(Item), typeof(float), typeof(float) });
        if (ctor == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_MakeSignal",
            typeof(Signal),
            new[] { typeof(string), typeof(int), typeof(Character), typeof(Item), typeof(float), typeof(float) },
            typeof(Item),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Ldarg_S, (byte)5);
        il.Emit(OpCodes.Newobj, ctor);
        il.Emit(OpCodes.Ret);
        return (SignalFactoryDelegate)dm.CreateDelegate(typeof(SignalFactoryDelegate));
    }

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

    private static Func<ItemComponent, float>? BuildGetCurrentStress(Type ifaceType)
    {
        MethodInfo? getter = AccessTools.PropertyGetter(ifaceType, "CurrentStress");
        if (getter == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_GetCurrentStress",
            typeof(float),
            new[] { typeof(ItemComponent) },
            typeof(Repairable),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, ifaceType);
        il.Emit(OpCodes.Callvirt, getter);
        il.Emit(OpCodes.Ret);
        return (Func<ItemComponent, float>)dm.CreateDelegate(typeof(Func<ItemComponent, float>));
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

    private static Func<ItemComponent, int>? BuildDelayGetQueueCount(Type delayT, FieldInfo qField)
    {
        MethodInfo? getCount = AccessTools.PropertyGetter(qField.FieldType, "Count");
        if (getCount == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_DelayGetQueueCount",
            typeof(int),
            new[] { typeof(ItemComponent) },
            delayT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, delayT);
        il.Emit(OpCodes.Ldfld, qField);
        il.Emit(OpCodes.Callvirt, getCount);
        il.Emit(OpCodes.Ret);
        return (Func<ItemComponent, int>)dm.CreateDelegate(typeof(Func<ItemComponent, int>));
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
                typeof(bool).MakeByRefType(),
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
        ilAll.Emit(OpCodes.Ldarg_3);
        ilAll.Emit(OpCodes.Ldloc, locDetAll);
        ilAll.Emit(OpCodes.Stind_I1);
        EmitMsLoadSignal(ilAll, f, locMsAll, locDetAll, outSignalArgIdx: 2);
        EmitMsStepTimerAndPackScan(ilAll, f, locMsAll, scanArgIdx: 4);
        msStepAndReadAll = (MsStepAndReadAllDelegate)dmAll.CreateDelegate(typeof(MsStepAndReadAllDelegate));
    }

    private static Action<ItemComponent, Connection>? BuildDelayStepAndSend(Type delayT, FieldInfo qField)
    {
        Type qType = qField.FieldType;
        if (!qType.IsGenericType) { return null; }
        Type elemType = qType.GetGenericArguments()[0];
        if (elemType.IsValueType) { return null; }
        MethodInfo? qGetEnum = AccessTools.Method(qType, "GetEnumerator", Type.EmptyTypes);
        if (qGetEnum == null) { return null; }
        Type enumType = qGetEnum.ReturnType;
        MethodInfo? enumMoveNext = AccessTools.Method(enumType, "MoveNext", Type.EmptyTypes);
        MethodInfo? enumCurrent = AccessTools.PropertyGetter(enumType, "Current");
        MethodInfo? enumDispose = AccessTools.Method(enumType, "Dispose", Type.EmptyTypes);
        MethodInfo? qGetCount = AccessTools.PropertyGetter(qType, "Count");
        MethodInfo? qPeek = AccessTools.Method(qType, "Peek", Type.EmptyTypes);
        MethodInfo? qTryDequeue = AccessTools.Method(qType, "TryDequeue", new[] { elemType.MakeByRefType() });

        FieldInfo? fSignal = AccessTools.Field(elemType, "Signal");
        FieldInfo? fTimer = AccessTools.Field(elemType, "SendTimer");
        FieldInfo? fDur = AccessTools.Field(elemType, "SendDuration");

        FieldInfo? fSigVal = AccessTools.Field(typeof(Signal), nameof(Signal.value));
        FieldInfo? fSigSender = AccessTools.Field(typeof(Signal), nameof(Signal.sender));
        FieldInfo? fSigStrength = AccessTools.Field(typeof(Signal), nameof(Signal.strength));
        ConstructorInfo? sigCtor = AccessTools.Constructor(
            typeof(Signal),
            new[] { typeof(string), typeof(int), typeof(Character), typeof(Item), typeof(float), typeof(float) });

        MethodInfo? icGetItem = AccessTools.PropertyGetter(typeof(ItemComponent), nameof(ItemComponent.Item));
        MethodInfo? sendDirectM = AccessTools.Method(typeof(ComponentSleepAndMotionSensorOpt), nameof(SendSignalDirect), new[] { typeof(Item), typeof(Signal), typeof(Connection) });

        if (enumMoveNext == null || enumCurrent == null || enumDispose == null ||
            qGetCount == null || qPeek == null || qTryDequeue == null ||
            fSignal == null || fSignal.FieldType != typeof(Signal) ||
            fTimer == null || fTimer.FieldType != typeof(int) ||
            fDur == null || fDur.FieldType != typeof(int) ||
            fSigVal == null || fSigSender == null || fSigStrength == null || sigCtor == null ||
            icGetItem == null || sendDirectM == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_DelayStepAndSend",
            typeof(void),
            new[] { typeof(ItemComponent), typeof(Connection) },
            delayT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locQ = il.DeclareLocal(qType);
        LocalBuilder locEnum = il.DeclareLocal(enumType);
        LocalBuilder locElem = il.DeclareLocal(elemType);
        LocalBuilder locItem = il.DeclareLocal(typeof(Item));
        LocalBuilder locDummy = il.DeclareLocal(elemType);

        Label lblMultiElem = il.DefineLabel();
        Label lblDecCheck = il.DefineLabel();
        Label lblDecBody = il.DefineLabel();
        Label lblWhileCheck = il.DefineLabel();
        Label lblWhileBody = il.DefineLabel();
        Label lblExit = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, delayT);
        il.Emit(OpCodes.Ldfld, qField);
        il.Emit(OpCodes.Stloc, locQ);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, icGetItem);
        il.Emit(OpCodes.Stloc, locItem);

        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qGetCount);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Bne_Un, lblMultiElem);

        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qPeek);
        il.Emit(OpCodes.Stloc, locElem);
        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, fTimer);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stfld, fTimer);
        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Ldfld, fTimer);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Bgt, lblExit);
        il.Emit(OpCodes.Br, lblWhileBody);

        il.MarkLabel(lblMultiElem);
        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qGetEnum);
        il.Emit(OpCodes.Stloc, locEnum);
        il.Emit(OpCodes.Br, lblDecCheck);

        il.MarkLabel(lblDecBody);
        il.Emit(OpCodes.Ldloca, locEnum);
        il.Emit(OpCodes.Call, enumCurrent);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, fTimer);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stfld, fTimer);

        il.MarkLabel(lblDecCheck);
        il.Emit(OpCodes.Ldloca, locEnum);
        il.Emit(OpCodes.Call, enumMoveNext);
        il.Emit(OpCodes.Brtrue, lblDecBody);

        il.Emit(OpCodes.Ldloca, locEnum);
        il.Emit(OpCodes.Call, enumDispose);

        il.Emit(OpCodes.Br, lblWhileCheck);

        il.MarkLabel(lblWhileBody);
        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, fDur);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stfld, fDur);

        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Ldflda, fSignal);
        il.Emit(OpCodes.Ldfld, fSigVal);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Ldflda, fSignal);
        il.Emit(OpCodes.Ldfld, fSigSender);
        il.Emit(OpCodes.Ldloc, locItem);
        il.Emit(OpCodes.Ldc_R4, 0.0f);
        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Ldflda, fSignal);
        il.Emit(OpCodes.Ldfld, fSigStrength);
        il.Emit(OpCodes.Newobj, sigCtor);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, sendDirectM);

        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Ldfld, fDur);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Bgt, lblExit);

        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Ldloca, locDummy);
        il.Emit(OpCodes.Callvirt, qTryDequeue);
        il.Emit(OpCodes.Pop);

        il.MarkLabel(lblWhileCheck);
        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qGetCount);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble, lblExit);

        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qPeek);
        il.Emit(OpCodes.Stloc, locElem);
        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Ldfld, fTimer);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble, lblWhileBody);

        il.MarkLabel(lblExit);
        il.Emit(OpCodes.Ret);
        return (Action<ItemComponent, Connection>)dm.CreateDelegate(typeof(Action<ItemComponent, Connection>));
    }

    private static Func<ItemComponent, int, bool> BuildBoolOpCallGetOutput(Type boolOpT, MethodInfo mGetOut)
    {
        var dm = new DynamicMethod(
            "BaroTurbo_BoolOpGetOutput",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(int) },
            boolOpT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, boolOpT);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, mGetOut);
        il.Emit(OpCodes.Ret);
        return (Func<ItemComponent, int, bool>)dm.CreateDelegate(typeof(Func<ItemComponent, int, bool>));
    }

#if CLIENT
    private static Action<T>? BuildClearListField<T>(FieldInfo listField, string name)
    {
        MethodInfo? clearM = AccessTools.Method(listField.FieldType, "Clear", Type.EmptyTypes);
        if (clearM == null) { return null; }

        var dm = new DynamicMethod(
            name,
            typeof(void),
            new[] { typeof(T) },
            typeof(T),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, listField);
        il.Emit(OpCodes.Callvirt, clearM);
        il.Emit(OpCodes.Ret);
        return (Action<T>)dm.CreateDelegate(typeof(Action<T>));
    }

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
