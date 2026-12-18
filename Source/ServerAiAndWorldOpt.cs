using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Extensions;
using Barotrauma.Items.Components;
#if SERVER
using Barotrauma.MapCreatures.Behavior;
using Barotrauma.Networking;
#endif
using FarseerPhysics;
using FarseerPhysics.Collision;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class ServerAiAndWorldOpt : ITurboModule
{
    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "lastPickedPosition")]
    private static extern ref Vector2 SubLastPickedPosition(Submarine? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "lastPickedFraction")]
    private static extern ref float SubLastPickedFraction(Submarine? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "lastPickedFixture")]
    private static extern ref Fixture? SubLastPickedFixture(Submarine? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "lastPickedNormal")]
    private static extern ref Vector2 SubLastPickedNormal(Submarine? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "bodyDist")]
    private static extern ref Dictionary<Body, float> SubBodyDist(Submarine? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "bodies")]
    private static extern ref List<Body> SubBodies(Submarine? _);

#if SERVER
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int CharListVersion(List<Character> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int ItemListVersion(List<Item> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int HullListVersion(List<Hull> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int GapListVersion(List<Gap> list);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_dangerousItems")]
    private static extern ref HashSet<Item> ItemDangerousItems(Item? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_repairableItems")]
    private static extern ref List<Item> ItemRepairableItems(Item? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_chairItems")]
    private static extern ref List<Item> ItemChairItems(Item? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_cleanableItems")]
    private static extern ref List<Item> ItemCleanableItems(Item? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_entityList")]
    private static extern ref List<BallastFloraBehavior> BallastFloraEntityList(BallastFloraBehavior? _);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "character")]
    private static extern ref Character ObjMgrCharacter(AIObjectiveManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<CurrentObjective>k__BackingField")]
    private static extern ref AIObjective? ObjMgrCurrentObjectiveField(AIObjectiveManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currentOrder")]
    private static extern ref AIObjective? ObjMgrCurrentOrderField(AIObjectiveManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<FailedAutonomousObjectives>k__BackingField")]
    private static extern ref bool ObjMgrFailedAutonomousField(AIObjectiveManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetCurrentObjective")]
    private static extern AIObjective? CallObjMgrGetCurrentObjective(AIObjectiveManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "all")]
    private static extern ref List<AIObjective> ObjectiveAll(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_cumulatedDevotion")]
    private static extern ref float ObjectiveCumulatedDevotion(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "resetPriorityTimer")]
    private static extern ref float ObjectiveResetPriorityTimer(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isCompleted")]
    private static extern ref bool ObjectiveIsCompleted(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hasBeenChecked")]
    private static extern ref bool ObjectiveHasBeenChecked(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_abandon")]
    private static extern ref bool ObjectiveAbandonField(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_MaxDevotion")]
    private static extern float CallObjectiveGetMaxDevotion(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_ConcurrentObjectives")]
    private static extern bool CallObjectiveGetConcurrentObjectives(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetPriority")]
    private static extern float CallObjectiveGetPriority(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CheckSubObjectives")]
    private static extern void CallObjectiveCheckSubObjectives(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Check")]
    private static extern bool CallObjectiveCheck(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_IsCompleted")]
    private static extern void CallObjectiveSetIsCompleted(AIObjective obj, bool value);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "host")]
    private static extern ref ISteerable SteeringHost(SteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "steering")]
    private static extern ref Vector2 SteeringVector(SteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "crouchRaycastTimer")]
    private static extern ref float HumanAICrouchRaycastTimer(HumanAIController ai);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "shouldCrouch")]
    private static extern ref bool HumanAIShouldCrouch(HumanAIController ai);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "itemIndex")]
    private static extern ref int HumanAIItemIndex(HumanAIController ai);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hostileTeams")]
    private static extern ref HashSet<CharacterTeamType> HumanAIHostileTeams(HumanAIController ai);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "matchingItems")]
    private static extern ref List<Item> HumanAIMatchingItems(HumanAIController? _);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CalculateHullSafety")]
    private static extern float CallCalculateHullSafetyInstance(HumanAIController ai, Hull? hull, Character character, IEnumerable<Hull>? visibleHulls);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "CalculateHullSafety")]
    private static extern float CallCalculateHullSafetyStatic(
        HumanAIController? _,
        Hull? hull,
        IEnumerable<Hull>? visibleHulls,
        Character character,
        bool ignoreWater,
        bool ignoreOxygen,
        bool ignoreFire,
        bool ignoreEnemies,
        bool ignorePressureProtection);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "checkItemsInterval")]
    private static extern ref float IdleCheckItemsInterval(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "checkItemsTimer")]
    private static extern ref float IdleCheckItemsTimer(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "itemsToClean")]
    private static extern ref List<Item> IdleItemsToClean(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "ignoredItems")]
    private static extern ref List<Item> IdleIgnoredItems(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "visibleHulls")]
    private static extern ref List<Hull> CharVisibleHulls(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "tempList")]
    private static extern ref HashSet<Hull> CharTempList(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "moduleTags")]
    private static extern ref HashSet<Identifier> HullModuleTags(Hull h);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "slots")]
    private static extern ref Inventory.ItemSlot[] InventorySlots(Inventory inv);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "items")]
    private static extern ref List<Item> ItemSlotItems(Inventory.ItemSlot slot);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateEntityEvent")]
    private static extern void CallNetworkCreateEntityEvent(NetworkMember nm, INetSerializable entity, NetEntityEvent.IData? extraData, Option<uint> pluginContentPackageHash);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RefreshHullSafety")]
    private static extern void CallRefreshHullSafety(HumanAIController ai, Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CheckForDraggedCorpses")]
    private static extern void CallCheckForDraggedCorpses(HumanAIController ai);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ShouldActOffensivelyAgainstTarget")]
    private static extern bool CallShouldActOffensivelyAgainstTarget(HumanAIController ai, Character target);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "subObjectives")]
    private static extern ref List<AIObjective> ObjectiveSubObjectives(AIObjective obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "behavior")]
    private static extern ref AIObjectiveIdle.BehaviorType IdleBehavior(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currentTarget")]
    private static extern ref Hull? IdleCurrentTarget(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "newTargetTimer")]
    private static extern ref float IdleNewTargetTimer(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "searchingNewHull")]
    private static extern ref bool IdleSearchingNewHull(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "standStillTimer")]
    private static extern ref float IdleStandStillTimer(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "walkDuration")]
    private static extern ref float IdleWalkDuration(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "tooCloseCharacter")]
    private static extern ref Character? IdleTooCloseCharacter(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "chairCheckTimer")]
    private static extern ref float IdleChairCheckTimer(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "autonomousObjectiveRetryTimer")]
    private static extern ref float IdleAutonomousRetryTimer(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "timerMargin")]
    private static extern ref float IdleTimerMargin(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "walkDurationMin")]
    private static extern ref float IdleWalkDurationMin(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "walkDurationMax")]
    private static extern ref float IdleWalkDurationMax(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "standStillMin")]
    private static extern ref float IdleStandStillMin(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "standStillMax")]
    private static extern ref float IdleStandStillMax(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "targetHulls")]
    private static extern ref List<Hull> IdleTargetHulls(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hullWeights")]
    private static extern ref List<float> IdleHullWeights(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CleanupItems")]
    private static extern void CallIdleCleanupItems(AIObjectiveIdle obj, float deltaTime);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "FindTargetHulls")]
    private static extern void CallIdleFindTargetHulls(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "IsSuitableSubmarine")]
    private static extern bool CallIdleIsSuitableSubmarine(AIObjectiveIdle obj, Submarine sub);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetTargetTimerLow")]
    private static extern void CallIdleSetTargetTimerLow(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetTargetTimerHigh")]
    private static extern void CallIdleSetTargetTimerHigh(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetTargetTimerNormal")]
    private static extern void CallIdleSetTargetTimerNormal(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "IsSteeringFinished")]
    private static extern bool CallIdleIsSteeringFinished(AIObjectiveIdle obj);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "character")]
    private static extern ref Character IndoorsCharacter(IndoorsSteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "canOpenDoors")]
    private static extern ref bool IndoorsCanOpenDoors(IndoorsSteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currentPath")]
    private static extern ref SteeringPath? IndoorsCurrentPath(IndoorsSteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "checkDoorsTimer")]
    private static extern ref float IndoorsCheckDoorsTimer(IndoorsSteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "buttonPressTimer")]
    private static extern ref float IndoorsButtonPressTimer(IndoorsSteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastDoor")]
    private static extern ref ValueTuple<Door?, bool> IndoorsLastDoor(IndoorsSteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetDoorCheckTime")]
    private static extern float CallIndoorsGetDoorCheckTime(IndoorsSteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetColliderLength")]
    private static extern float CallIndoorsGetColliderLength(IndoorsSteeringManager mgr);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ShouldBreakDoor")]
    private static extern bool CallIndoorsShouldBreakDoor(IndoorsSteeringManager mgr, Door door);
#endif

    private struct PickContext
    {
        public Vector2 RayStart;
        public Vector2 RayEnd;
        public IEnumerable<Body>? IgnoredBodies;
        public Category? CollisionCategory;
        public Predicate<Fixture>? CustomPredicate;
        public float ClosestFraction;
        public Vector2 ClosestNormal;
        public Fixture? ClosestFixture;
        public Body? ClosestBody;
        public bool IgnoreSensors;
        public bool IgnoreLevel;
        public bool IgnoreSubs;
        public bool IgnoreDisabledWalls;
        public bool IgnoreBranches;
    }

    private static int CompareBodyDist(Body? x, Body? y)
    {
        Dictionary<Body, float> dist = SubBodyDist(null);
        return dist[x!].CompareTo(dist[y!]);
    }

    [ThreadStatic]
    private static PickContext tlsPickCtx;

    private static readonly Func<Fixture, bool> pickBodyAabbCallback = PickBodyAabbCallback;
    private static readonly Func<Fixture, Vector2, Vector2, float, float> pickBodyRayCallback = PickBodyRayCallback;
    private static readonly Func<Fixture, Vector2, Vector2, float, float> pickBodiesRayCallback = PickBodiesRayCallback;
    private static readonly Func<Fixture, bool> pickBodiesAabbCallback = PickBodiesAabbCallback;
    private static readonly Func<Fixture, Vector2, Vector2, float, float> checkVisibilityRayCallback = CheckVisibilityRayCallback;
    private static readonly Comparison<Body> compareBodyDist = CompareBodyDist;

    private static MethodInfo? trackedPickBody;
    private static MethodInfo? trackedPickBodies;
    private static MethodInfo? trackedCheckVisibility;

    private static bool canFastPickBody;
    private static bool canFastPickBodies;
    private static bool canFastCheckVisibility;

#if SERVER
    private const float ChairCheckInterval = 5.0f;
    private const float ButtonPressCooldown = 1.0f;
    private const double DoorCacheTtlSeconds = 2.0;
    private const float CrouchRaycastInterval = 1.0f;
    private const double HullSafetyStaleSeconds = 0.5;

    private struct FastHullSafetyEntry
    {
        public float Safety;
        public double ExpireTime;
    }

    private sealed class BotAiState
    {
        public double AiTime;
        public readonly Dictionary<Hull, FastHullSafetyEntry> KnownHulls = new(16);
        public bool HasCrouchCache;
        public Vector2 LastCrouchStartPos;
        public float LastCrouchCeilingDist;
        public Hull? LastCrouchHull;
        public Submarine? LastCrouchSub;
        public uint LastCrouchDoorBits;
        public int LastCrouchGapCount;
        public bool LastCrouchResult;
    }

    private struct IdlePathFilterContext
    {
        public Hull? CharacterCurrentHull;
        public HashSet<Hull>? UnsafeHulls;
        public Hull? ChosenTarget;
        public bool IsCurrentHullAllowed;
    }

    private enum WorldProblemKind : byte
    {
        Fire,
        Leak,
        Intruder,
        Repairable,
        AlwaysScan,
    }

    private sealed class LoopDelegates<T> where T : notnull
    {
        public readonly AccessTools.FieldRef<AIObjectiveLoop<T>, HashSet<T>> IgnoreList;
        public readonly AccessTools.FieldRef<AIObjectiveLoop<T>, float> IgnoreListClearTimer;
        public readonly AccessTools.FieldRef<AIObjectiveLoop<T>, float> TargetUpdateTimer;
        public readonly AccessTools.FieldRef<AIObjectiveLoop<T>, float> SyncTimer;
        public readonly AccessTools.FieldRef<AIObjectiveLoop<T>, float> SyncTime;
        public readonly Func<AIObjectiveLoop<T>, float> GetIgnoreListClearInterval;
        public readonly Func<AIObjectiveLoop<T>, bool> GetResetWhenClearingIgnoreList;
        public readonly Func<AIObjectiveLoop<T>, float> GetTargetUpdateTimeMultiplier;
        public readonly Func<AIObjectiveLoop<T>, bool> GetRequireReports;
        public readonly Action<AIObjectiveLoop<T>> CallFindTargets;
        public readonly Action<AIObjectiveLoop<T>> CallCreateObjectives;
        public readonly Func<AIObjectiveLoop<T>, IEnumerable<T>> CallGetList;
        public readonly Action<AIObjectiveLoop<T>, Dictionary<T, AIObjective>, IEnumerable<T>> CallSyncRemovedObjectives;

        public LoopDelegates(
            AccessTools.FieldRef<AIObjectiveLoop<T>, HashSet<T>> ignoreList,
            AccessTools.FieldRef<AIObjectiveLoop<T>, float> ignoreListClearTimer,
            AccessTools.FieldRef<AIObjectiveLoop<T>, float> targetUpdateTimer,
            AccessTools.FieldRef<AIObjectiveLoop<T>, float> syncTimer,
            AccessTools.FieldRef<AIObjectiveLoop<T>, float> syncTime,
            Func<AIObjectiveLoop<T>, float> getIgnoreListClearInterval,
            Func<AIObjectiveLoop<T>, bool> getResetWhenClearingIgnoreList,
            Func<AIObjectiveLoop<T>, float> getTargetUpdateTimeMultiplier,
            Func<AIObjectiveLoop<T>, bool> getRequireReports,
            Action<AIObjectiveLoop<T>> callFindTargets,
            Action<AIObjectiveLoop<T>> callCreateObjectives,
            Func<AIObjectiveLoop<T>, IEnumerable<T>> callGetList,
            Action<AIObjectiveLoop<T>, Dictionary<T, AIObjective>, IEnumerable<T>> callSyncRemovedObjectives)
        {
            IgnoreList = ignoreList;
            IgnoreListClearTimer = ignoreListClearTimer;
            TargetUpdateTimer = targetUpdateTimer;
            SyncTimer = syncTimer;
            SyncTime = syncTime;
            GetIgnoreListClearInterval = getIgnoreListClearInterval;
            GetResetWhenClearingIgnoreList = getResetWhenClearingIgnoreList;
            GetTargetUpdateTimeMultiplier = getTargetUpdateTimeMultiplier;
            GetRequireReports = getRequireReports;
            CallFindTargets = callFindTargets;
            CallCreateObjectives = callCreateObjectives;
            CallGetList = callGetList;
            CallSyncRemovedObjectives = callSyncRemovedObjectives;
        }
    }

    private struct DoorControllersEntry
    {
        public Controller[] ConnectedControllers;
        public ItemComponent? DirectMotionSensor;
        public double CachedTime;
    }

    private static Type? motionSensorType;
    private static Type? aiObjectiveRescueType;
    private static Func<ItemComponent, Character, bool>? callMotionSensorTriggersOn;
    private static Func<HumanAIController, int>? getFindItemState;
    private static Action<HumanAIController, int>? setFindItemState;
    private static int findItemStateNone;
    private static int findItemStateDivingSuit = 1;
    private static int findItemStateDivingMask = 2;
    private static int findItemStateOtherItem = 3;

    private static ConditionalWeakTable<HumanAIController, BotAiState>? botAiStates;

    private static LoopDelegates<Hull>? hullLoopDelegates;
    private static LoopDelegates<Gap>? gapLoopDelegates;
    private static LoopDelegates<Character>? charLoopDelegates;
    private static LoopDelegates<Item>? itemLoopDelegates;

    private static double worldProblemsTickTime = double.NaN;
    private static int worldProblemsHullVer = int.MinValue;
    private static int worldProblemsGapVer = int.MinValue;
    private static int worldProblemsCharVer = int.MinValue;
    private static int worldProblemsRepairVer = int.MinValue;
    private static bool worldHasAnyFire;
    private static bool worldHasAnyLeak;
    private static bool worldHasPotentialIntruder;
    private static bool worldHasAnyDamagedRepairable;

    private static readonly Dictionary<Hull, List<Character>> hullCharsMap = new(64);
    private static readonly List<List<Character>> hullCharsActiveBuckets = new(64);
    private static readonly Stack<List<Character>> hullCharsBucketPool = new(64);
    private static readonly Dictionary<Hull, List<Character>> hullLinkedCharsMap = new(32);
    private static readonly List<List<Character>> hullLinkedActiveBuckets = new(32);
    private static readonly Stack<List<Character>> hullLinkedBucketPool = new(32);
    private static double hullCharsTickTime = double.NaN;
    private static int hullCharsListVersion = int.MinValue;

    private static readonly Dictionary<Hull, List<Item>> damagedRepairablesMap = new(32);
    private static readonly List<List<Item>> repairActiveBuckets = new(32);
    private static readonly Stack<List<Item>> repairBucketPool = new(32);
    private static double repairTickTime = double.NaN;
    private static int repairListVersion = int.MinValue;

    private static readonly HashSet<Hull> scratchSeenHulls = new(16);
    private static readonly HashSet<Hull> scratchIdleSeenHulls = new(64);

    private static readonly Dictionary<Item, DoorControllersEntry> doorControllersCache = new(64);
    private static int wiringGeneration;
    private static int cachedWiringGen;

    [ThreadStatic]
    private static IdlePathFilterContext tlsIdleFilterCtx;

    private static readonly Func<PathNode, bool> idlePathToNodeFilter = static node => node.Waypoint.CurrentHull != null;
    private static readonly Func<PathNode, bool> idlePathToEndNodeFilter = static node => node.Waypoint.Ladders == null && node.Waypoint.Stairs == null;
    private static readonly Func<PathNode, bool> idleFindPathNodeFilter = IdleFindPathNodeFilter;
    private static readonly Func<PathNode, bool> idleFindPathEndNodeFilter = IdleFindPathEndNodeFilter;
    private static readonly Predicate<Fixture> checkCrouchPredicate = static fixture => fixture.Body.UserData is not Submarine;
    private static readonly Comparison<AIObjective> compareObjectivePriorityDesc = static (x, y) => y.Priority.CompareTo(x.Priority);
    private static readonly Identifier invertControlsAfflictionType = "invertcontrols".ToIdentifier();

    private static MethodInfo? trackedCalculateHullSafety;
    private static MethodInfo? trackedPropagateHullSafety;
    private static MethodInfo? trackedReportProblems;
    private static MethodInfo? trackedIdleAct;
    private static MethodInfo? trackedIdleWander;
    private static MethodInfo? trackedIdleFindTargetHulls;
    private static MethodInfo? trackedIdleCleanupItems;
    private static MethodInfo? trackedCanAccessDoor;
    private static MethodInfo? trackedCheckDoorsInPath;
    private static MethodInfo? trackedGetSingleNodePenalty;
    private static MethodInfo? trackedObjMgrGetCurrentObjective;
    private static MethodInfo? trackedObjMgrGetCurrentPriority;
    private static MethodInfo? trackedObjMgrUpdateObjectives;
    private static MethodInfo? trackedObjMgrSortObjectives;
    private static MethodInfo? trackedObjMgrHasOrders;
    private static MethodInfo? trackedObjMgrGetOrderPriority;
    private static MethodInfo? trackedObjMgrGetOrder;
    private static MethodInfo? trackedObjMgrGetCurrentOrderInfo;
    private static MethodInfo? trackedObjUpdate;
    private static MethodInfo? trackedObjSortSubObjectives;
    private static MethodInfo? trackedObjGetSubObjectivesRecursive;
    private static MethodInfo? trackedObjCheckState;
    private static MethodInfo? trackedSteeringUpdate;
    private static MethodInfo? trackedGetHullSafetyInstance;
    private static MethodInfo? trackedGetHullSafetyStatic;
    private static MethodInfo? trackedUnequipUnnecessaryItems;
    private static MethodInfo? trackedNeedsDivingGear;
    private static MethodInfo? trackedHasDivingSuit;
    private static MethodInfo? trackedHasItem;
    private static MethodInfo? trackedCheckCrouching;
    private static MethodInfo? trackedCharGetVisibleHulls;
    private static MethodInfo? trackedFireGetTargetPriority;
    private static MethodInfo? trackedFightGetTargetPriority;
    private static MethodInfo? trackedRepairGetTargetPriority;
    private static MethodInfo? trackedRescueGetTargetPriority;
    private static MethodInfo? trackedCleanupGetTargetPriority;

    private static MethodInfo? objMgrHasActiveOpen;
    private static MethodInfo? objMgrGetObjOpen;
    private static MethodInfo? objMgrHasObjOrOrderOpen;
    private static MethodInfo? objMgrGetFirstActiveOpen;
    private static MethodInfo? objMgrGetLastActiveOpen;
    private static MethodInfo? objMgrHasOrderOpen;
    private static MethodInfo? fastHasActiveOpen;
    private static MethodInfo? fastGetObjOpen;
    private static MethodInfo? fastHasObjOrOrderOpen;
    private static MethodInfo? fastGetFirstActiveOpen;
    private static MethodInfo? fastGetLastActiveOpen;
    private static MethodInfo? fastHasOrderOpen;
    private static int lastGenericRewriteCount;

    private static bool canFastCalculateHullSafety;
    private static bool canFastPropagateHullSafety;
    private static bool canFastReportProblems;
    private static bool canFastIdleAct;
    private static bool canFastIdleWander;
    private static bool canFastIdleFindTargetHulls;
    private static bool canFastIdleCleanup;
    private static bool canFastCanAccessDoor;
    private static bool canInlineCanAccessDoor;
    private static bool canFastCheckDoorsInPath;
    private static bool canFastGetSingleNodePenalty;
    private static bool canFastObjMgrGetCurrent;
    private static bool canFastObjMgrGetPriority;
    private static bool canFastObjMgrUpdate;
    private static bool canFastObjMgrSort;
    private static bool canFastObjMgrOrders;
    private static bool canFastObjUpdate;
    private static bool canFastObjSortSub;
    private static bool canFastObjGetSubRec;
    private static bool canFastObjCheckState;
    private static bool canFastSteeringUpdate;
    private static bool canFastKnownHulls;
    private static bool canFastUnequip;
    private static bool canFastNeedsDivingGear;
    private static bool canFastHasDivingSuit;
    private static bool canFastHasItem;
    private static bool canFastCheckCrouching;
    private static bool canFastVisibleHulls;
    private static bool canFastLoopTargetPrio;
    private static bool gameServerUpdateTranspilerApplied;
    private static bool humanAiUpdateTranspilerApplied;
    private static int objMgrGenericRewriteMethods;
#endif

    private static bool patched;
    private static int patchedCount;

    internal static long FastPickBodyCalls;
    internal static long FastPickBodiesCalls;
    internal static long FastCheckVisibilityCalls;
#if SERVER
    internal static long FastCalcHullSafetyCalls;
    internal static long FastReportProblemsCalls;
    internal static long FastIdleActCalls;
    internal static long FastIdleWanderCalls;
    internal static long FastDoorCacheHits;
    internal static long FastDoorCacheMisses;
    internal static long FastServerOwnerChecks;
    internal static long FastObjMgrCalls;
    internal static long FastKnownHullsHits;
    internal static long FastUnequipCalls;
    internal static long FastVisibleHullsCalls;
    internal static long FastLoopFindSkips;
    internal static long FastCrouchCacheHits;
#endif

    public string Name => "ServerAiAndWorldOpt";
    public int PatchedCount => patchedCount;

#if SERVER
    private static bool HasNoExternalTranspilers(MethodBase? method)
    {
        if (method == null) { return false; }
        Patches? info = Harmony.GetPatchInfo(method);
        if (info == null) { return true; }
        for (int i = 0; i < info.Transpilers.Count; i++)
        {
            if (!info.Transpilers[i].owner.StartsWith("BaroTurbo.", StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }
#endif

    private static void RefreshExternalPatchSafety()
    {
        canFastPickBody = PatchSafety.HasOnlyKnownPatches(trackedPickBody, PatchAllow.LuaCs);
        canFastPickBodies = PatchSafety.HasOnlyKnownPatches(trackedPickBodies, PatchAllow.LuaCs);
        canFastCheckVisibility = PatchSafety.HasOnlyKnownPatches(trackedCheckVisibility, PatchAllow.LuaCs);
#if SERVER
        canFastCalculateHullSafety = PatchSafety.HasOnlyKnownPatches(trackedCalculateHullSafety, PatchAllow.LuaCs);
        canFastPropagateHullSafety = PatchSafety.HasOnlyKnownPatches(trackedPropagateHullSafety, PatchAllow.LuaCs);
        canFastReportProblems = PatchSafety.HasOnlyKnownPatches(trackedReportProblems, PatchAllow.LuaCs);
        canFastIdleAct = PatchSafety.HasOnlyKnownPatches(trackedIdleAct, PatchAllow.LuaCs);
        canFastIdleWander = PatchSafety.HasOnlyKnownPatches(trackedIdleWander, PatchAllow.LuaCs);
        canFastIdleFindTargetHulls = PatchSafety.HasOnlyKnownPatches(trackedIdleFindTargetHulls, PatchAllow.LuaCs);
        canFastIdleCleanup = PatchSafety.HasOnlyKnownPatches(trackedIdleCleanupItems, PatchAllow.LuaCs);
        canFastCanAccessDoor = PatchSafety.HasOnlyKnownPatches(trackedCanAccessDoor, PatchAllow.LuaCs);
        canInlineCanAccessDoor = PatchSafety.HasOnlyKnownPatches(trackedCanAccessDoor, PatchAllow.None);
        canFastCheckDoorsInPath = PatchSafety.HasOnlyKnownPatches(trackedCheckDoorsInPath, PatchAllow.LuaCs);
        canFastGetSingleNodePenalty = PatchSafety.HasOnlyKnownPatches(trackedGetSingleNodePenalty, PatchAllow.LuaCs);
        canFastObjMgrGetCurrent = PatchSafety.HasOnlyKnownPatches(trackedObjMgrGetCurrentObjective, PatchAllow.LuaCs);
        canFastObjMgrGetPriority = PatchSafety.HasOnlyKnownPatches(trackedObjMgrGetCurrentPriority, PatchAllow.LuaCs);
        canFastObjMgrUpdate = PatchSafety.HasOnlyKnownPatches(trackedObjMgrUpdateObjectives, PatchAllow.LuaCs);
        canFastObjMgrSort = PatchSafety.HasOnlyKnownPatches(trackedObjMgrSortObjectives, PatchAllow.LuaCs);
        canFastObjMgrOrders = PatchSafety.HasOnlyKnownPatches(trackedObjMgrHasOrders, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedObjMgrGetOrderPriority, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedObjMgrGetOrder, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedObjMgrGetCurrentOrderInfo, PatchAllow.LuaCs);
        canFastObjUpdate = PatchSafety.HasOnlyKnownPatches(trackedObjUpdate, PatchAllow.LuaCs);
        canFastObjSortSub = PatchSafety.HasOnlyKnownPatches(trackedObjSortSubObjectives, PatchAllow.LuaCs);
        canFastObjGetSubRec = PatchSafety.HasOnlyKnownPatches(trackedObjGetSubObjectivesRecursive, PatchAllow.LuaCs);
        canFastObjCheckState = PatchSafety.HasOnlyKnownPatches(trackedObjCheckState, PatchAllow.LuaCs);
        canFastSteeringUpdate = CharacterAndAfflictionOpt.CanUseFastAfflictionOfType
            && PatchSafety.HasOnlyKnownPatches(trackedSteeringUpdate, PatchAllow.LuaCs);
        canFastKnownHulls = botAiStates != null
            && humanAiUpdateTranspilerApplied
            && PatchSafety.HasOnlyKnownPatches(trackedGetHullSafetyInstance, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedGetHullSafetyStatic, PatchAllow.LuaCs);
        canFastUnequip = getFindItemState != null
            && setFindItemState != null
            && PatchSafety.HasOnlyKnownPatches(trackedUnequipUnnecessaryItems, PatchAllow.LuaCs);
        canFastNeedsDivingGear = PatchSafety.HasOnlyKnownPatches(trackedNeedsDivingGear, PatchAllow.LuaCs);
        canFastHasDivingSuit = PatchSafety.HasOnlyKnownPatches(trackedHasDivingSuit, PatchAllow.LuaCs);
        canFastHasItem = PatchSafety.HasOnlyKnownPatches(trackedHasItem, PatchAllow.LuaCs);
        canFastCheckCrouching = botAiStates != null && PatchSafety.HasOnlyKnownPatches(trackedCheckCrouching, PatchAllow.LuaCs);
        canFastVisibleHulls = PatchSafety.HasOnlyKnownPatches(trackedCharGetVisibleHulls, PatchAllow.LuaCs);
        canFastLoopTargetPrio = PatchSafety.HasOnlyKnownPatches(trackedFireGetTargetPriority, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedFightGetTargetPriority, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedRepairGetTargetPriority, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedRescueGetTargetPriority, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedCleanupGetTargetPriority, PatchAllow.LuaCs);
#endif
    }

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;

        try
        {
            trackedPickBody = typeof(Submarine).GetMethod(
                nameof(Submarine.PickBody),
                AF,
                null,
                new[]
                {
                    typeof(Vector2),
                    typeof(Vector2),
                    typeof(IEnumerable<Body>),
                    typeof(Category?),
                    typeof(bool),
                    typeof(Predicate<Fixture>),
                    typeof(bool),
                },
                null);
            if (trackedPickBody != null)
            {
                harmony.Patch(trackedPickBody, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_Submarine_PickBody)) { priority = Priority.Last });
                count++;
            }

            trackedPickBodies = typeof(Submarine).GetMethod(
                nameof(Submarine.PickBodies),
                AF,
                null,
                new[]
                {
                    typeof(Vector2),
                    typeof(Vector2),
                    typeof(IEnumerable<Body>),
                    typeof(Category?),
                    typeof(bool),
                    typeof(Predicate<Fixture>),
                    typeof(bool),
                },
                null);
            if (trackedPickBodies != null)
            {
                harmony.Patch(trackedPickBodies, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_Submarine_PickBodies)) { priority = Priority.Last });
                count++;
            }

            trackedCheckVisibility = typeof(Submarine).GetMethod(
                nameof(Submarine.CheckVisibility),
                AF,
                null,
                new[]
                {
                    typeof(Vector2),
                    typeof(Vector2),
                    typeof(bool),
                    typeof(bool),
                    typeof(bool),
                    typeof(bool),
                    typeof(bool),
                    typeof(Predicate<Fixture>),
                },
                null);
            if (trackedCheckVisibility != null)
            {
                harmony.Patch(trackedCheckVisibility, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_Submarine_CheckVisibility)) { priority = Priority.Last });
                count++;
            }

#if SERVER
            trackedCalculateHullSafety = typeof(HumanAIController).GetMethod(
                "CalculateHullSafety",
                BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new[]
                {
                    typeof(Hull),
                    typeof(IEnumerable<Hull>),
                    typeof(Character),
                    typeof(bool),
                    typeof(bool),
                    typeof(bool),
                    typeof(bool),
                    typeof(bool),
                },
                null);
            if (trackedCalculateHullSafety != null)
            {
                harmony.Patch(trackedCalculateHullSafety, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_CalculateHullSafety)) { priority = Priority.Last });
                count++;
            }

            trackedPropagateHullSafety = typeof(HumanAIController).GetMethod(
                "PropagateHullSafety",
                BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new[] { typeof(Character), typeof(Hull) },
                null);
            if (trackedPropagateHullSafety != null)
            {
                harmony.Patch(trackedPropagateHullSafety, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_PropagateHullSafety)) { priority = Priority.Last });
                count++;
            }

            trackedReportProblems = typeof(HumanAIController).GetMethod(
                "ReportProblems",
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            aiObjectiveRescueType = typeof(AIObjective).Assembly.GetType("Barotrauma.AIObjectiveRescue");
            if (trackedReportProblems != null && aiObjectiveRescueType != null && !aiObjectiveRescueType.IsValueType && typeof(AIObjective).IsAssignableFrom(aiObjectiveRescueType))
            {
                harmony.Patch(trackedReportProblems, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_ReportProblems)) { priority = Priority.Last });
                count++;
            }

            trackedIdleAct = typeof(AIObjectiveIdle).GetMethod(
                "Act",
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                new[] { typeof(float) },
                null);
            if (trackedIdleAct != null)
            {
                harmony.Patch(trackedIdleAct, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveIdle_Act)) { priority = Priority.Last });
                count++;
            }

            trackedIdleWander = typeof(AIObjectiveIdle).GetMethod(
                nameof(AIObjectiveIdle.Wander),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(float) },
                null);
            if (trackedIdleWander != null)
            {
                harmony.Patch(trackedIdleWander, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveIdle_Wander)) { priority = Priority.Last });
                count++;
            }

            trackedIdleFindTargetHulls = typeof(AIObjectiveIdle).GetMethod(
                "FindTargetHulls",
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (trackedIdleFindTargetHulls != null)
            {
                harmony.Patch(trackedIdleFindTargetHulls, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveIdle_FindTargetHulls)) { priority = Priority.Last });
                count++;
            }

            trackedIdleCleanupItems = typeof(AIObjectiveIdle).GetMethod(
                "CleanupItems",
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                new[] { typeof(float) },
                null);
            if (trackedIdleCleanupItems != null)
            {
                harmony.Patch(trackedIdleCleanupItems, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveIdle_CleanupItems)) { priority = Priority.Last });
                count++;
            }

            botAiStates = new ConditionalWeakTable<HumanAIController, BotAiState>();
            BuildFindItemStateAccessors();
            hullLoopDelegates = BuildLoopDelegates<Hull>();
            gapLoopDelegates = BuildLoopDelegates<Gap>();
            charLoopDelegates = BuildLoopDelegates<Character>();
            itemLoopDelegates = BuildLoopDelegates<Item>();

            trackedObjMgrGetCurrentObjective = typeof(AIObjectiveManager).GetMethod(
                "GetCurrentObjective",
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (trackedObjMgrGetCurrentObjective != null)
            {
                harmony.Patch(trackedObjMgrGetCurrentObjective, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveManager_GetCurrentObjective)) { priority = Priority.Last });
                count++;
            }

            trackedObjMgrGetCurrentPriority = typeof(AIObjectiveManager).GetMethod(
                nameof(AIObjectiveManager.GetCurrentPriority),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (trackedObjMgrGetCurrentPriority != null)
            {
                harmony.Patch(trackedObjMgrGetCurrentPriority, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveManager_GetCurrentPriority)) { priority = Priority.Last });
                count++;
            }

            trackedObjMgrUpdateObjectives = typeof(AIObjectiveManager).GetMethod(
                nameof(AIObjectiveManager.UpdateObjectives),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(float) },
                null);
            if (trackedObjMgrUpdateObjectives != null)
            {
                harmony.Patch(trackedObjMgrUpdateObjectives, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveManager_UpdateObjectives)) { priority = Priority.Last });
                count++;
            }

            trackedObjMgrSortObjectives = typeof(AIObjectiveManager).GetMethod(
                nameof(AIObjectiveManager.SortObjectives),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (trackedObjMgrSortObjectives != null)
            {
                harmony.Patch(trackedObjMgrSortObjectives, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveManager_SortObjectives)) { priority = Priority.Last });
                count++;
            }

            trackedObjMgrHasOrders = typeof(AIObjectiveManager).GetMethod(
                nameof(AIObjectiveManager.HasOrders),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            trackedObjMgrGetOrderPriority = typeof(AIObjectiveManager).GetMethod(
                nameof(AIObjectiveManager.GetOrderPriority),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(AIObjective) },
                null);
            trackedObjMgrGetOrder = typeof(AIObjectiveManager).GetMethod(
                nameof(AIObjectiveManager.GetOrder),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(AIObjective) },
                null);
            trackedObjMgrGetCurrentOrderInfo = typeof(AIObjectiveManager).GetMethod(
                nameof(AIObjectiveManager.GetCurrentOrderInfo),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (trackedObjMgrHasOrders != null && trackedObjMgrGetOrderPriority != null
                && trackedObjMgrGetOrder != null && trackedObjMgrGetCurrentOrderInfo != null)
            {
                harmony.Patch(trackedObjMgrHasOrders, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveManager_HasOrders)) { priority = Priority.Last });
                harmony.Patch(trackedObjMgrGetOrderPriority, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveManager_GetOrderPriority)) { priority = Priority.Last });
                harmony.Patch(trackedObjMgrGetOrder, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveManager_GetOrder)) { priority = Priority.Last });
                harmony.Patch(trackedObjMgrGetCurrentOrderInfo, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjectiveManager_GetCurrentOrderInfo)) { priority = Priority.Last });
                count += 4;
            }

            trackedObjUpdate = typeof(AIObjective).GetMethod(
                nameof(AIObjective.Update),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(float) },
                null);
            if (trackedObjUpdate != null)
            {
                harmony.Patch(trackedObjUpdate, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjective_Update)) { priority = Priority.Last });
                count++;
            }

            trackedObjSortSubObjectives = typeof(AIObjective).GetMethod(
                nameof(AIObjective.SortSubObjectives),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (trackedObjSortSubObjectives != null)
            {
                harmony.Patch(trackedObjSortSubObjectives, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjective_SortSubObjectives)) { priority = Priority.Last });
                count++;
            }

            trackedObjGetSubObjectivesRecursive = typeof(AIObjective).GetMethod(
                nameof(AIObjective.GetSubObjectivesRecursive),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(bool) },
                null);
            if (trackedObjGetSubObjectivesRecursive != null)
            {
                harmony.Patch(trackedObjGetSubObjectivesRecursive, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjective_GetSubObjectivesRecursive)) { priority = Priority.Last });
                count++;
            }

            trackedObjCheckState = typeof(AIObjective).GetMethod(
                "CheckState",
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (trackedObjCheckState != null)
            {
                harmony.Patch(trackedObjCheckState, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_AIObjective_CheckState)) { priority = Priority.Last });
                count++;
            }

            trackedSteeringUpdate = typeof(SteeringManager).GetMethod(
                nameof(SteeringManager.Update),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(float) },
                null);
            if (trackedSteeringUpdate != null && CharacterAndAfflictionOpt.CanUseFastAfflictionOfType)
            {
                harmony.Patch(trackedSteeringUpdate, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_SteeringManager_Update)) { priority = Priority.Last });
                count++;
            }

            // Rewrite generic AIObjectiveManager call sites in non-generic hot callers instead of
            // Harmony-patching open reference-type generic methods (shared __Canon JIT body on .NET 8).
            objMgrHasActiveOpen = FindGenericMethodDef(typeof(AIObjectiveManager), nameof(AIObjectiveManager.HasActiveObjective), 0);
            objMgrGetObjOpen = FindGenericMethodDef(typeof(AIObjectiveManager), nameof(AIObjectiveManager.GetObjective), 0);
            objMgrHasObjOrOrderOpen = FindGenericMethodDef(typeof(AIObjectiveManager), nameof(AIObjectiveManager.HasObjectiveOrOrder), 0);
            objMgrGetFirstActiveOpen = FindGenericMethodDef(typeof(AIObjectiveManager), nameof(AIObjectiveManager.GetFirstActiveObjective), 0);
            objMgrGetLastActiveOpen = FindGenericMethodDef(typeof(AIObjectiveManager), nameof(AIObjectiveManager.GetLastActiveObjective), 0);
            objMgrHasOrderOpen = FindGenericMethodDef(typeof(AIObjectiveManager), nameof(AIObjectiveManager.HasOrder), 1);
            fastHasActiveOpen = FindGenericMethodDef(typeof(ServerAiAndWorldOpt), nameof(HasActiveObjectiveFast), 1);
            fastGetObjOpen = FindGenericMethodDef(typeof(ServerAiAndWorldOpt), nameof(GetObjectiveFast), 1);
            fastHasObjOrOrderOpen = FindGenericMethodDef(typeof(ServerAiAndWorldOpt), nameof(HasObjectiveOrOrderFast), 1);
            fastGetFirstActiveOpen = FindGenericMethodDef(typeof(ServerAiAndWorldOpt), nameof(GetFirstActiveObjectiveFast), 1);
            fastGetLastActiveOpen = FindGenericMethodDef(typeof(ServerAiAndWorldOpt), nameof(GetLastActiveObjectiveFast), 1);
            fastHasOrderOpen = FindGenericMethodDef(typeof(ServerAiAndWorldOpt), nameof(HasOrderFast), 2);
            objMgrGenericRewriteMethods = 0;

            if (objMgrHasActiveOpen != null && fastHasActiveOpen != null)
            {
                MethodBase?[] genericCallers =
                {
                    typeof(HumanAIController).GetMethod("CalculateHullSafety", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(Hull), typeof(Character), typeof(IEnumerable<Hull>) }, null),
                    typeof(HumanAIController).GetMethod("SpotEnemies", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null),
                    typeof(HumanAIController).GetMethod("ShouldActOffensivelyAgainstTarget", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(Character) }, null),
                    typeof(AIObjectiveFindSafety).GetMethod("GetPriority", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null),
                    typeof(AIObjectiveRescueAll).GetMethod("IsValidTargetForAI", BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(Character), typeof(HumanAIController), typeof(bool) }, null),
                    typeof(AIObjectiveRescueAll).GetMethod("IsValidTarget", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(Character) }, null),
                    typeof(AIObjectiveRescueAll).GetMethod(nameof(AIObjectiveRescueAll.GetVitalityThreshold), BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(AIObjectiveManager), typeof(Character), typeof(Character) }, null),
                    typeof(AIObjectiveRepairItems).GetMethod(nameof(AIObjectiveRepairItems.IsItemRepairedByAnother), BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Character), typeof(Item) }, null),
                    typeof(AIObjectiveRepairItem).GetMethod("GetPriority", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null),
                    typeof(AIObjectiveCombat).GetMethod("OnCompleted", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null),
                    typeof(AIObjectiveGetItem).GetMethod("Act", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(float) }, null),
                    typeof(AIObjectiveLoadItem).GetMethod("Act", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(float) }, null),
                    typeof(AIObjectiveFixLeak).GetMethod("GetPriority", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null),
                };
                for (int i = 0; i < genericCallers.Length; i++)
                {
                    MethodBase? target = genericCallers[i];
                    if (target == null || !HasNoExternalTranspilers(target)) { continue; }
                    lastGenericRewriteCount = 0;
                    harmony.Patch(target, transpiler: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Transpile_RewriteObjectiveManagerGenerics)));
                    if (lastGenericRewriteCount > 0)
                    {
                        objMgrGenericRewriteMethods++;
                        count++;
                    }
                }
            }

            MethodInfo? mHumanAiUpdate = typeof(HumanAIController).GetMethod(
                nameof(HumanAIController.Update),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(float) },
                null);
            trackedGetHullSafetyInstance = typeof(HumanAIController).GetMethod(
                nameof(HumanAIController.GetHullSafety),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(Hull), typeof(Character), typeof(IEnumerable<Hull>) },
                null);
            trackedGetHullSafetyStatic = typeof(HumanAIController).GetMethod(
                nameof(HumanAIController.GetHullSafety),
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(Hull), typeof(IEnumerable<Hull>), typeof(Character), typeof(bool), typeof(bool), typeof(bool), typeof(bool) },
                null);
            if (mHumanAiUpdate != null && trackedGetHullSafetyInstance != null && trackedGetHullSafetyStatic != null
                && HasNoExternalTranspilers(mHumanAiUpdate))
            {
                humanAiUpdateTranspilerApplied = false;
                lastGenericRewriteCount = 0;
                harmony.Patch(mHumanAiUpdate, transpiler: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Transpile_HumanAIController_Update)));
                if (humanAiUpdateTranspilerApplied)
                {
                    if (lastGenericRewriteCount > 0)
                    {
                        objMgrGenericRewriteMethods++;
                    }
                    harmony.Patch(trackedGetHullSafetyInstance, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_GetHullSafety_Instance)) { priority = Priority.Last });
                    harmony.Patch(trackedGetHullSafetyStatic, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_GetHullSafety_Static)) { priority = Priority.Last });
                    count += 3;
                }
            }

            trackedUnequipUnnecessaryItems = typeof(HumanAIController).GetMethod(
                "UnequipUnnecessaryItems",
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (trackedUnequipUnnecessaryItems != null && getFindItemState != null && setFindItemState != null)
            {
                harmony.Patch(trackedUnequipUnnecessaryItems, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_UnequipUnnecessaryItems)) { priority = Priority.Last });
                count++;
            }

            trackedNeedsDivingGear = typeof(HumanAIController).GetMethod(
                nameof(HumanAIController.NeedsDivingGear),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(Hull), typeof(bool).MakeByRefType(), typeof(AIObjectiveManager) },
                null);
            if (trackedNeedsDivingGear != null)
            {
                harmony.Patch(trackedNeedsDivingGear, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_NeedsDivingGear)) { priority = Priority.Last });
                count++;
            }

            trackedHasDivingSuit = typeof(HumanAIController).GetMethod(
                nameof(HumanAIController.HasDivingSuit),
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(Character), typeof(Item).MakeByRefType(), typeof(float), typeof(bool), typeof(bool) },
                null);
            if (trackedHasDivingSuit != null)
            {
                harmony.Patch(trackedHasDivingSuit, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_HasDivingSuit)) { priority = Priority.Last });
                count++;
            }

            trackedHasItem = typeof(HumanAIController).GetMethod(
                nameof(HumanAIController.HasItem),
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(Character), typeof(Identifier), typeof(IEnumerable<Item>).MakeByRefType(), typeof(Identifier), typeof(float), typeof(bool), typeof(bool), typeof(Func<Item, bool>) },
                null);
            if (trackedHasItem != null)
            {
                harmony.Patch(trackedHasItem, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_HasItem)) { priority = Priority.Last });
                count++;
            }

            trackedCheckCrouching = typeof(HumanAIController).GetMethod(
                "CheckCrouching",
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                new[] { typeof(float) },
                null);
            if (trackedCheckCrouching != null)
            {
                harmony.Patch(trackedCheckCrouching, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_HumanAI_CheckCrouching)) { priority = Priority.Last });
                count++;
            }

            trackedCharGetVisibleHulls = typeof(Character).GetMethod(
                nameof(Character.GetVisibleHulls),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (trackedCharGetVisibleHulls != null)
            {
                harmony.Patch(trackedCharGetVisibleHulls, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_Character_GetVisibleHulls)) { priority = Priority.Last });
                count++;
            }

            trackedFireGetTargetPriority = typeof(AIObjectiveExtinguishFires).GetMethod("GetTargetPriority", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            trackedFightGetTargetPriority = typeof(AIObjectiveFightIntruders).GetMethod("GetTargetPriority", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            trackedRepairGetTargetPriority = typeof(AIObjectiveRepairItems).GetMethod("GetTargetPriority", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            trackedRescueGetTargetPriority = typeof(AIObjectiveRescueAll).GetMethod("GetTargetPriority", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            trackedCleanupGetTargetPriority = typeof(AIObjectiveCleanupItems).GetMethod("GetTargetPriority", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (trackedFireGetTargetPriority != null && trackedFightGetTargetPriority != null
                && trackedRepairGetTargetPriority != null && trackedRescueGetTargetPriority != null
                && trackedCleanupGetTargetPriority != null)
            {
                harmony.Patch(trackedFireGetTargetPriority, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_FireLoop_GetTargetPriority)) { priority = Priority.Last });
                harmony.Patch(trackedFightGetTargetPriority, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_FightLoop_GetTargetPriority)) { priority = Priority.Last });
                harmony.Patch(trackedRepairGetTargetPriority, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_RepairLoop_GetTargetPriority)) { priority = Priority.Last });
                harmony.Patch(trackedRescueGetTargetPriority, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_RescueLoop_GetTargetPriority)) { priority = Priority.Last });
                harmony.Patch(trackedCleanupGetTargetPriority, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_CleanupLoop_GetTargetPriority)) { priority = Priority.Last });
                count += 5;
            }

            var bumpWiringPostfix = new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Post_Connection_WiringMutated));
            MethodInfo? mConnectWire = typeof(Connection).GetMethod(nameof(Connection.ConnectWire), AF, null, new[] { typeof(Wire) }, null);
            MethodInfo? mDisconnectWire = typeof(Connection).GetMethod(nameof(Connection.DisconnectWire), AF, null, new[] { typeof(Wire) }, null);
            MethodInfo? mClearConnections = typeof(Connection).GetMethod(nameof(Connection.ClearConnections), AF, null, Type.EmptyTypes, null);
            if (mConnectWire != null && mDisconnectWire != null && mClearConnections != null)
            {
                harmony.Patch(mConnectWire, postfix: bumpWiringPostfix);
                harmony.Patch(mDisconnectWire, postfix: bumpWiringPostfix);
                harmony.Patch(mClearConnections, postfix: bumpWiringPostfix);
                count += 3;

                trackedCanAccessDoor = typeof(IndoorsSteeringManager).GetMethod(
                    nameof(IndoorsSteeringManager.CanAccessDoor),
                    AF,
                    null,
                    new[] { typeof(Door), typeof(Func<Controller, bool>) },
                    null);
                if (trackedCanAccessDoor != null)
                {
                    harmony.Patch(trackedCanAccessDoor, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_Indoors_CanAccessDoor)) { priority = Priority.Last });
                    count++;
                }

                trackedCheckDoorsInPath = typeof(IndoorsSteeringManager).GetMethod(
                    "CheckDoorsInPath",
                    BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    Type.EmptyTypes,
                    null);
                if (trackedCheckDoorsInPath != null)
                {
                    harmony.Patch(trackedCheckDoorsInPath, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_Indoors_CheckDoorsInPath)) { priority = Priority.Last });
                    count++;
                }

                trackedGetSingleNodePenalty = typeof(IndoorsSteeringManager).GetMethod(
                    "GetSingleNodePenalty",
                    BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    new[] { typeof(PathNode) },
                    null);
                motionSensorType = typeof(Item).Assembly.GetType("Barotrauma.Items.Components.MotionSensor");
                callMotionSensorTriggersOn = BuildMotionSensorTriggersOnInvoker(motionSensorType);
                if (trackedGetSingleNodePenalty != null && motionSensorType != null && callMotionSensorTriggersOn != null)
                {
                    harmony.Patch(trackedGetSingleNodePenalty, prefix: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Pre_Indoors_GetSingleNodePenalty)) { priority = Priority.Last });
                    count++;
                }
            }

            MethodInfo? mGameServerUpdate = typeof(GameServer).GetMethod(
                nameof(GameServer.Update),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(float) },
                null);
            if (mGameServerUpdate != null && HasNoExternalTranspilers(mGameServerUpdate))
            {
                gameServerUpdateTranspilerApplied = false;
                harmony.Patch(mGameServerUpdate, transpiler: new HarmonyMethod(typeof(ServerAiAndWorldOpt), nameof(Transpile_GameServer_Update)));
                if (gameServerUpdateTranspilerApplied)
                {
                    count++;
                }
            }
#endif
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ServerAiAndWorldOpt failed to patch: {ex.Message}");
        }

        RefreshExternalPatchSafety();
        patchedCount = count;
        patched = count > 0;
    }

    public void OnRoundBoundary()
    {
        ClearRoundCaches();
        RefreshExternalPatchSafety();
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;

        canFastPickBody = false;
        canFastPickBodies = false;
        canFastCheckVisibility = false;
        trackedPickBody = null;
        trackedPickBodies = null;
        trackedCheckVisibility = null;
        tlsPickCtx = default;

#if SERVER
        canFastCalculateHullSafety = false;
        canFastPropagateHullSafety = false;
        canFastReportProblems = false;
        canFastIdleAct = false;
        canFastIdleWander = false;
        canFastIdleFindTargetHulls = false;
        canFastIdleCleanup = false;
        canFastCanAccessDoor = false;
        canInlineCanAccessDoor = false;
        canFastCheckDoorsInPath = false;
        canFastGetSingleNodePenalty = false;
        canFastObjMgrGetCurrent = false;
        canFastObjMgrGetPriority = false;
        canFastObjMgrUpdate = false;
        canFastObjMgrSort = false;
        canFastObjMgrOrders = false;
        canFastObjUpdate = false;
        canFastObjSortSub = false;
        canFastObjGetSubRec = false;
        canFastObjCheckState = false;
        canFastSteeringUpdate = false;
        canFastKnownHulls = false;
        canFastUnequip = false;
        canFastNeedsDivingGear = false;
        canFastHasDivingSuit = false;
        canFastHasItem = false;
        canFastCheckCrouching = false;
        canFastVisibleHulls = false;
        canFastLoopTargetPrio = false;
        gameServerUpdateTranspilerApplied = false;
        humanAiUpdateTranspilerApplied = false;
        objMgrGenericRewriteMethods = 0;

        trackedCalculateHullSafety = null;
        trackedPropagateHullSafety = null;
        trackedReportProblems = null;
        trackedIdleAct = null;
        trackedIdleWander = null;
        trackedIdleFindTargetHulls = null;
        trackedIdleCleanupItems = null;
        trackedCanAccessDoor = null;
        trackedCheckDoorsInPath = null;
        trackedGetSingleNodePenalty = null;
        trackedObjMgrGetCurrentObjective = null;
        trackedObjMgrGetCurrentPriority = null;
        trackedObjMgrUpdateObjectives = null;
        trackedObjMgrSortObjectives = null;
        trackedObjMgrHasOrders = null;
        trackedObjMgrGetOrderPriority = null;
        trackedObjMgrGetOrder = null;
        trackedObjMgrGetCurrentOrderInfo = null;
        trackedObjUpdate = null;
        trackedObjSortSubObjectives = null;
        trackedObjGetSubObjectivesRecursive = null;
        trackedObjCheckState = null;
        trackedSteeringUpdate = null;
        trackedGetHullSafetyInstance = null;
        trackedGetHullSafetyStatic = null;
        trackedUnequipUnnecessaryItems = null;
        trackedNeedsDivingGear = null;
        trackedHasDivingSuit = null;
        trackedHasItem = null;
        trackedCheckCrouching = null;
        trackedCharGetVisibleHulls = null;
        trackedFireGetTargetPriority = null;
        trackedFightGetTargetPriority = null;
        trackedRepairGetTargetPriority = null;
        trackedRescueGetTargetPriority = null;
        trackedCleanupGetTargetPriority = null;
        objMgrHasActiveOpen = null;
        objMgrGetObjOpen = null;
        objMgrHasObjOrOrderOpen = null;
        objMgrGetFirstActiveOpen = null;
        objMgrGetLastActiveOpen = null;
        objMgrHasOrderOpen = null;
        fastHasActiveOpen = null;
        fastGetObjOpen = null;
        fastHasObjOrOrderOpen = null;
        fastGetFirstActiveOpen = null;
        fastGetLastActiveOpen = null;
        fastHasOrderOpen = null;
        motionSensorType = null;
        aiObjectiveRescueType = null;
        callMotionSensorTriggersOn = null;
        getFindItemState = null;
        setFindItemState = null;
        hullLoopDelegates = null;
        gapLoopDelegates = null;
        charLoopDelegates = null;
        itemLoopDelegates = null;
        botAiStates?.Clear();
        botAiStates = null;
        tlsIdleFilterCtx = default;
#endif

        ClearRoundCaches();
    }

    public void ResetCounters()
    {
        FastPickBodyCalls = 0;
        FastPickBodiesCalls = 0;
        FastCheckVisibilityCalls = 0;
#if SERVER
        FastCalcHullSafetyCalls = 0;
        FastReportProblemsCalls = 0;
        FastIdleActCalls = 0;
        FastIdleWanderCalls = 0;
        FastDoorCacheHits = 0;
        FastDoorCacheMisses = 0;
        FastServerOwnerChecks = 0;
        FastObjMgrCalls = 0;
        FastKnownHullsHits = 0;
        FastUnequipCalls = 0;
        FastVisibleHullsCalls = 0;
        FastLoopFindSkips = 0;
        FastCrouchCacheHits = 0;
#endif
    }

    public string GetSummary()
    {
#if SERVER
        return $"pickBody={FastPickBodyCalls:N0}, pickBodies={FastPickBodiesCalls:N0}, checkVis={FastCheckVisibilityCalls:N0}, hullSafety={FastCalcHullSafetyCalls:N0}, report={FastReportProblemsCalls:N0}, idleAct={FastIdleActCalls:N0}, idleWander={FastIdleWanderCalls:N0}, doorHit={FastDoorCacheHits:N0}/{FastDoorCacheMisses:N0}, svOwner={FastServerOwnerChecks:N0} (svT={gameServerUpdateTranspilerApplied}, haiT={humanAiUpdateTranspilerApplied}, genRW={objMgrGenericRewriteMethods}), objMgr={FastObjMgrCalls:N0}, knownHulls={FastKnownHullsHits:N0}, unequip={FastUnequipCalls:N0}, visHulls={FastVisibleHullsCalls:N0}, loopSkip={FastLoopFindSkips:N0}, crouchHit={FastCrouchCacheHits:N0}";
#else
        return $"pickBody={FastPickBodyCalls:N0}, pickBodies={FastPickBodiesCalls:N0}, checkVis={FastCheckVisibilityCalls:N0}";
#endif
    }

    private static void ClearRoundCaches()
    {
        tlsPickCtx = default;
#if SERVER
        for (int i = 0; i < hullCharsActiveBuckets.Count; i++)
        {
            hullCharsActiveBuckets[i].Clear();
        }
        hullCharsActiveBuckets.Clear();
        hullCharsBucketPool.Clear();
        hullCharsMap.Clear();

        for (int i = 0; i < hullLinkedActiveBuckets.Count; i++)
        {
            hullLinkedActiveBuckets[i].Clear();
        }
        hullLinkedActiveBuckets.Clear();
        hullLinkedBucketPool.Clear();
        hullLinkedCharsMap.Clear();

        hullCharsTickTime = double.NaN;
        hullCharsListVersion = int.MinValue;

        for (int i = 0; i < repairActiveBuckets.Count; i++)
        {
            repairActiveBuckets[i].Clear();
        }
        repairActiveBuckets.Clear();
        repairBucketPool.Clear();
        damagedRepairablesMap.Clear();
        repairTickTime = double.NaN;
        repairListVersion = int.MinValue;

        scratchSeenHulls.Clear();
        scratchIdleSeenHulls.Clear();
        tlsIdleFilterCtx = default;
        botAiStates?.Clear();
        worldProblemsTickTime = double.NaN;
        worldProblemsHullVer = int.MinValue;
        worldProblemsGapVer = int.MinValue;
        worldProblemsCharVer = int.MinValue;
        worldProblemsRepairVer = int.MinValue;
        worldHasAnyFire = false;
        worldHasAnyLeak = false;
        worldHasPotentialIntruder = false;
        worldHasAnyDamagedRepairable = false;

        doorControllersCache.Clear();
        wiringGeneration++;
        cachedWiringGen = wiringGeneration;
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ContainsBodyFast(IEnumerable<Body> ignoredBodies, Body? body)
    {
        if (ignoredBodies is List<Body> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == body) { return true; }
            }
            return false;
        }
        if (ignoredBodies is Body[] arr)
        {
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] == body) { return true; }
            }
            return false;
        }
        if (ignoredBodies is HashSet<Body> set)
        {
            return set.Contains(body!);
        }
        return ignoredBodies.Contains(body);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CheckFixtureCollisionFast(
        Fixture? fixture,
        IEnumerable<Body>? ignoredBodies,
        Category? collisionCategory,
        bool ignoreSensors,
        Predicate<Fixture>? customPredicate)
    {
        if (fixture == null || (ignoreSensors && fixture.IsSensor))
        {
            return false;
        }

        Category cats = fixture.CollisionCategories;
        if (cats == Category.None || cats == Physics.CollisionItem)
        {
            return false;
        }

        if (customPredicate != null && !customPredicate(fixture))
        {
            return false;
        }

        if (collisionCategory.HasValue)
        {
            Category req = collisionCategory.Value;
            if ((cats & req) != req && (req & cats) != cats)
            {
                return false;
            }
        }

        Body? body = fixture.Body;
        if (ignoredBodies != null && ContainsBodyFast(ignoredBodies, body))
        {
            return false;
        }

        if (body?.UserData is Structure structure)
        {
            if (structure.IsPlatform && collisionCategory.HasValue && (collisionCategory.Value & Physics.CollisionPlatform) != Physics.CollisionPlatform)
            {
                return false;
            }
        }

        return true;
    }

    private static bool PickBodyAabbCallback(Fixture fixture)
    {
        ref PickContext ctx = ref tlsPickCtx;
        if (!CheckFixtureCollisionFast(fixture, ctx.IgnoredBodies, ctx.CollisionCategory, ctx.IgnoreSensors, ctx.CustomPredicate))
        {
            return true;
        }

        fixture.Body.GetTransform(out FarseerPhysics.Common.Transform transform);
        if (!fixture.Shape.TestPoint(ref transform, ref ctx.RayStart))
        {
            return true;
        }

        ctx.ClosestFraction = 0.0f;
        ctx.ClosestNormal = Vector2.Normalize(ctx.RayEnd - ctx.RayStart);
        ctx.ClosestFixture = fixture;
        if (fixture.Body != null) { ctx.ClosestBody = fixture.Body; }
        return false;
    }

    private static float PickBodyRayCallback(Fixture fixture, Vector2 point, Vector2 normal, float fraction)
    {
        ref PickContext ctx = ref tlsPickCtx;
        if (!CheckFixtureCollisionFast(fixture, ctx.IgnoredBodies, ctx.CollisionCategory, ctx.IgnoreSensors, ctx.CustomPredicate))
        {
            return -1.0f;
        }

        if (fraction < ctx.ClosestFraction)
        {
            ctx.ClosestFraction = fraction;
            ctx.ClosestNormal = normal;
            ctx.ClosestFixture = fixture;
            if (fixture.Body != null) { ctx.ClosestBody = fixture.Body; }
        }
        return fraction;
    }

    private static bool Pre_Submarine_PickBody(
        Vector2 rayStart,
        Vector2 rayEnd,
        IEnumerable<Body>? ignoredBodies,
        Category? collisionCategory,
        bool ignoreSensors,
        Predicate<Fixture>? customPredicate,
        bool allowInsideFixture,
        ref Body? __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastPickBody || GameMain.World == null) { return true; }

        FastPickBodyCalls++;

        if (Vector2.DistanceSquared(rayStart, rayEnd) < 0.0001f)
        {
            __result = null;
            return false;
        }

        PickContext saved = tlsPickCtx;
        try
        {
            tlsPickCtx = new PickContext
            {
                RayStart = rayStart,
                RayEnd = rayEnd,
                IgnoredBodies = ignoredBodies,
                CollisionCategory = collisionCategory,
                CustomPredicate = customPredicate,
                ClosestFraction = 1.0f,
                ClosestNormal = Vector2.Zero,
                ClosestFixture = null,
                ClosestBody = null,
                IgnoreSensors = ignoreSensors,
            };

            if (allowInsideFixture)
            {
                var aabb = new AABB(rayStart - Vector2.One * 0.001f, rayStart + Vector2.One * 0.001f);
                GameMain.World.QueryAABB(pickBodyAabbCallback, ref aabb);
                if (tlsPickCtx.ClosestFraction <= 0.0f)
                {
                    SubLastPickedPosition(null) = rayStart;
                    SubLastPickedFraction(null) = tlsPickCtx.ClosestFraction;
                    SubLastPickedFixture(null) = tlsPickCtx.ClosestFixture;
                    SubLastPickedNormal(null) = tlsPickCtx.ClosestNormal;
                    __result = tlsPickCtx.ClosestBody;
                    return false;
                }
            }

            GameMain.World.RayCast(pickBodyRayCallback, rayStart, rayEnd, collisionCategory ?? Category.All);

            float closestFraction = tlsPickCtx.ClosestFraction;
            SubLastPickedPosition(null) = rayStart + (rayEnd - rayStart) * closestFraction;
            SubLastPickedFraction(null) = closestFraction;
            SubLastPickedFixture(null) = tlsPickCtx.ClosestFixture;
            SubLastPickedNormal(null) = tlsPickCtx.ClosestNormal;
            __result = tlsPickCtx.ClosestBody;
            return false;
        }
        finally
        {
            tlsPickCtx = saved;
        }
    }

    private static float PickBodiesRayCallback(Fixture fixture, Vector2 point, Vector2 normal, float fraction)
    {
        ref PickContext ctx = ref tlsPickCtx;
        if (!CheckFixtureCollisionFast(fixture, ctx.IgnoredBodies, ctx.CollisionCategory, ctx.IgnoreSensors, ctx.CustomPredicate))
        {
            return -1.0f;
        }

        if (fixture.Body != null)
        {
            SubBodies(null).Add(fixture.Body);
            SubBodyDist(null)[fixture.Body] = fraction;
        }

        if (fraction < ctx.ClosestFraction)
        {
            ctx.ClosestFraction = fraction;
            SubLastPickedPosition(null) = ctx.RayStart + (ctx.RayEnd - ctx.RayStart) * fraction;
            SubLastPickedFraction(null) = fraction;
            SubLastPickedNormal(null) = normal;
            SubLastPickedFixture(null) = fixture;
        }

        return -1.0f;
    }

    private static bool PickBodiesAabbCallback(Fixture fixture)
    {
        Body? body = fixture?.Body;
        if (body == null) { return true; }
        List<Body> bodies = SubBodies(null);
        if (bodies.Contains(body)) { return true; }

        ref PickContext ctx = ref tlsPickCtx;
        if (!CheckFixtureCollisionFast(fixture, ctx.IgnoredBodies, ctx.CollisionCategory, ctx.IgnoreSensors, ctx.CustomPredicate))
        {
            return true;
        }

        body.GetTransform(out FarseerPhysics.Common.Transform transform);
        if (!fixture!.Shape.TestPoint(ref transform, ref ctx.RayStart))
        {
            return true;
        }

        ctx.ClosestFraction = 0.0f;
        SubLastPickedPosition(null) = ctx.RayStart;
        SubLastPickedFraction(null) = 0.0f;
        SubLastPickedNormal(null) = Vector2.Normalize(ctx.RayEnd - ctx.RayStart);
        SubLastPickedFixture(null) = fixture;
        bodies.Add(body);
        SubBodyDist(null)[body] = 0.0f;
        return false;
    }

    private static bool Pre_Submarine_PickBodies(
        Vector2 rayStart,
        Vector2 rayEnd,
        IEnumerable<Body>? ignoredBodies,
        Category? collisionCategory,
        bool ignoreSensors,
        Predicate<Fixture>? customPredicate,
        bool allowInsideFixture,
        ref IEnumerable<Body> __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastPickBodies || GameMain.World == null) { return true; }

        FastPickBodiesCalls++;

        if (Vector2.DistanceSquared(rayStart, rayEnd) < 0.00001f)
        {
            rayEnd += Vector2.UnitX * 0.001f;
        }

        List<Body> bodies = SubBodies(null);
        Dictionary<Body, float> bodyDist = SubBodyDist(null);
        bodies.Clear();
        bodyDist.Clear();

        PickContext saved = tlsPickCtx;
        try
        {
            tlsPickCtx = new PickContext
            {
                RayStart = rayStart,
                RayEnd = rayEnd,
                IgnoredBodies = ignoredBodies,
                CollisionCategory = collisionCategory,
                CustomPredicate = customPredicate,
                ClosestFraction = 1.0f,
                IgnoreSensors = ignoreSensors,
            };

            GameMain.World.RayCast(pickBodiesRayCallback, rayStart, rayEnd, collisionCategory ?? Category.All);

            if (allowInsideFixture)
            {
                var aabb = new AABB(rayStart - Vector2.One * 0.001f, rayStart + Vector2.One * 0.001f);
                GameMain.World.QueryAABB(pickBodiesAabbCallback, ref aabb);
            }
        }
        finally
        {
            tlsPickCtx = saved;
        }

        if (bodies.Count > 1)
        {
            bodies.Sort(compareBodyDist);
        }

        __result = bodies;
        return false;
    }

    private static float CheckVisibilityRayCallback(Fixture fixture, Vector2 point, Vector2 normal, float fraction)
    {
        if (fixture == null) { return -1.0f; }

        ref PickContext ctx = ref tlsPickCtx;
        if (ctx.IgnoreSensors && fixture.IsSensor) { return -1.0f; }

        Category cats = fixture.CollisionCategories;
        bool isLevel = (cats & Physics.CollisionLevel) == Physics.CollisionLevel;
        if (ctx.IgnoreLevel && isLevel) { return -1.0f; }
        if (!isLevel
            && (cats & Physics.CollisionWall) != Physics.CollisionWall
            && (cats & Physics.CollisionRepairableWall) != Physics.CollisionRepairableWall)
        {
            return -1.0f;
        }

        Body body = fixture.Body;
        object? userData = body.UserData;
        if (ctx.IgnoreSubs && userData is Submarine) { return -1.0f; }
        if (ctx.IgnoreBranches && userData is VineTile) { return -1.0f; }
        if (userData as string == "ruinroom") { return -1.0f; }
        if (fixture.UserData is Hull) { return -1.0f; }

        if (userData is Structure structure)
        {
            if (structure.IsPlatform || structure.StairDirection != Direction.None) { return -1.0f; }
            if (ctx.IgnoreDisabledWalls)
            {
                int sectionIndex = structure.FindSectionIndex(ConvertUnits.ToDisplayUnits(point));
                if (sectionIndex > -1 && structure.SectionBodyDisabled(sectionIndex)) { return -1.0f; }
            }
        }

        if (ctx.CustomPredicate != null && !ctx.CustomPredicate(fixture))
        {
            return -1.0f;
        }

        if (fraction < ctx.ClosestFraction)
        {
            ctx.ClosestBody = body;
            ctx.ClosestFraction = fraction;
            ctx.ClosestFixture = fixture;
            ctx.ClosestNormal = normal;
        }
        return ctx.ClosestFraction;
    }

    private static bool Pre_Submarine_CheckVisibility(
        Vector2 rayStart,
        Vector2 rayEnd,
        bool ignoreLevel,
        bool ignoreSubs,
        bool ignoreSensors,
        bool ignoreDisabledWalls,
        bool ignoreBranches,
        Predicate<Fixture>? blocksVisibilityPredicate,
        ref Body? __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastCheckVisibility || GameMain.World == null) { return true; }

        FastCheckVisibilityCalls++;

        if (Vector2.DistanceSquared(rayStart, rayEnd) < 0.01f)
        {
            SubLastPickedPosition(null) = rayEnd;
            __result = null;
            return false;
        }

        PickContext saved = tlsPickCtx;
        try
        {
            tlsPickCtx = new PickContext
            {
                RayStart = rayStart,
                RayEnd = rayEnd,
                CustomPredicate = blocksVisibilityPredicate,
                ClosestFraction = 1.0f,
                ClosestNormal = Vector2.Zero,
                ClosestFixture = null,
                ClosestBody = null,
                IgnoreSensors = ignoreSensors,
                IgnoreLevel = ignoreLevel,
                IgnoreSubs = ignoreSubs,
                IgnoreDisabledWalls = ignoreDisabledWalls,
                IgnoreBranches = ignoreBranches,
            };

            GameMain.World.RayCast(checkVisibilityRayCallback, rayStart, rayEnd);

            float closestFraction = tlsPickCtx.ClosestFraction;
            SubLastPickedPosition(null) = rayStart + (rayEnd - rayStart) * closestFraction;
            SubLastPickedFraction(null) = closestFraction;
            SubLastPickedFixture(null) = tlsPickCtx.ClosestFixture;
            SubLastPickedNormal(null) = tlsPickCtx.ClosestNormal;
            __result = tlsPickCtx.ClosestBody;
            return false;
        }
        finally
        {
            tlsPickCtx = saved;
        }
    }

#if SERVER
    private static void EnsureHullCharsIndex()
    {
        List<Character> chars = Character.CharacterList;
        double now = Timing.TotalTime;
        int ver = CharListVersion(chars);
        if (hullCharsTickTime == now && hullCharsListVersion == ver)
        {
            return;
        }

        for (int i = 0; i < hullCharsActiveBuckets.Count; i++)
        {
            List<Character> bucket = hullCharsActiveBuckets[i];
            bucket.Clear();
            hullCharsBucketPool.Push(bucket);
        }
        hullCharsActiveBuckets.Clear();
        hullCharsMap.Clear();

        for (int i = 0; i < hullLinkedActiveBuckets.Count; i++)
        {
            List<Character> bucket = hullLinkedActiveBuckets[i];
            bucket.Clear();
            hullLinkedBucketPool.Push(bucket);
        }
        hullLinkedActiveBuckets.Clear();
        hullLinkedCharsMap.Clear();

        for (int i = 0; i < chars.Count; i++)
        {
            Character c = chars[i];
            Hull? h = c.CurrentHull;
            if (h == null) { continue; }

            if (!hullCharsMap.TryGetValue(h, out List<Character>? bucket))
            {
                bucket = hullCharsBucketPool.Count > 0 ? hullCharsBucketPool.Pop() : new List<Character>(8);
                hullCharsMap.Add(h, bucket);
                hullCharsActiveBuckets.Add(bucket);
            }
            bucket.Add(c);

            List<MapEntity> linked = h.linkedTo;
            for (int j = 0; j < linked.Count; j++)
            {
                if (linked[j] is Hull linkedHull && linkedHull != h)
                {
                    if (!hullLinkedCharsMap.TryGetValue(linkedHull, out List<Character>? linkedBucket))
                    {
                        linkedBucket = hullLinkedBucketPool.Count > 0 ? hullLinkedBucketPool.Pop() : new List<Character>(8);
                        hullLinkedCharsMap.Add(linkedHull, linkedBucket);
                        hullLinkedActiveBuckets.Add(linkedBucket);
                    }
                    if (linkedBucket.Count == 0 || linkedBucket[linkedBucket.Count - 1] != c)
                    {
                        linkedBucket.Add(c);
                    }
                }
            }
        }

        hullCharsTickTime = now;
        hullCharsListVersion = ver;
    }

    private static void EnsureDamagedRepairablesIndex()
    {
        List<Item> repairables = ItemRepairableItems(null);
        double now = Timing.TotalTime;
        int ver = ItemListVersion(repairables);
        if (repairTickTime == now && repairListVersion == ver)
        {
            return;
        }

        for (int i = 0; i < repairActiveBuckets.Count; i++)
        {
            List<Item> bucket = repairActiveBuckets[i];
            bucket.Clear();
            repairBucketPool.Push(bucket);
        }
        repairActiveBuckets.Clear();
        damagedRepairablesMap.Clear();

        for (int i = 0; i < repairables.Count; i++)
        {
            Item item = repairables[i];
            Hull? h = item.CurrentHull;
            if (h == null || item.IsFullCondition) { continue; }

            if (!HasRepairableBelowIconThreshold(item)) { continue; }

            if (!damagedRepairablesMap.TryGetValue(h, out List<Item>? bucket))
            {
                bucket = repairBucketPool.Count > 0 ? repairBucketPool.Pop() : new List<Item>(4);
                damagedRepairablesMap.Add(h, bucket);
                repairActiveBuckets.Add(bucket);
            }
            bucket.Add(item);
        }

        repairTickTime = now;
        repairListVersion = ver;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasRepairableBelowIconThreshold(Item item)
    {
        List<Repairable>? comps = item.Repairables;
        if (comps == null) { return false; }
        for (int i = 0; i < comps.Count; i++)
        {
            if (comps[i].IsBelowRepairIconThreshold)
            {
                return true;
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float CalculateFireFast(Hull h, Character character)
    {
        List<FireSource> fireSources = h.FireSources;
        int count = fireSources.Count;
        if (count == 0) { return 0.0f; }

        double rangeSum = 0.0;
        for (int i = 0; i < count; i++)
        {
            FireSource fs = fireSources[i];
            if (fs.IsInDamageRange(character, fs.DamageRange))
            {
                return 1.0f;
            }
            rangeSum += fs.DamageRange;
        }
        return count * 0.5f + (float)rangeSum / h.Size.X;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HullLinkedContains(Hull source, Hull target)
    {
        List<MapEntity> linked = source.linkedTo;
        for (int i = 0; i < linked.Count; i++)
        {
            if (linked[i] == target) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CountEnemiesInVisibleHull(Hull vh, Hull targetHull, Character character, ref float enemyCount)
    {
        if (!hullCharsMap.TryGetValue(vh, out List<Character>? bucket)) { return false; }

        float countModifier = (vh == targetHull || HullLinkedContains(vh, targetHull)) ? 1.0f : 0.25f;
        for (int k = 0; k < bucket.Count; k++)
        {
            Character c = bucket[k];
            if (c.CurrentHull == vh && HumanAIController.IsActive(c) && !HumanAIController.IsFriendly(character, c) && !c.IsHandcuffed)
            {
                enemyCount += countModifier;
                if (enemyCount * 0.9f >= 1.0f) { return true; }
            }
        }
        return false;
    }

    private static bool Pre_HumanAI_CalculateHullSafety(
        Hull? hull,
        IEnumerable<Hull>? visibleHulls,
        Character character,
        bool ignoreWater,
        bool ignoreOxygen,
        bool ignoreFire,
        bool ignoreEnemies,
        bool ignorePressureProtection,
        ref float __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastCalculateHullSafety) { return true; }

        FastCalcHullSafetyCalls++;

        bool isProtectedFromPressure = character.IsProtectedFromPressure;
        if (!ignorePressureProtection)
        {
            if (hull == null)
            {
                __result = isProtectedFromPressure ? 100.0f : 0.0f;
                return false;
            }
            if (hull.LethalPressure > 0.0f && !isProtectedFromPressure)
            {
                __result = 0.0f;
                return false;
            }
        }
        else if (hull == null)
        {
            __result = 0.0f;
            return false;
        }

        float oxygenFactor = ignoreOxygen
            ? 1.0f
            : MathHelper.Lerp(
                (HumanAIController.HULL_SAFETY_THRESHOLD - 1.0f) / 100.0f,
                1.0f,
                MathUtils.InverseLerp(HumanAIController.HULL_LOW_OXYGEN_PERCENTAGE, 100.0f - HumanAIController.HULL_LOW_OXYGEN_PERCENTAGE, hull.OxygenPercentage));

        float waterFactor = 1.0f;
        if (!ignoreWater && !isProtectedFromPressure)
        {
            float relativeWaterVolume;
            if (visibleHulls != null)
            {
                double totalWater = 0.0;
                double totalVol = 0.0;
                if (visibleHulls is List<Hull> visList)
                {
                    for (int i = 0; i < visList.Count; i++)
                    {
                        Hull s = visList[i];
                        totalWater += s.WaterVolume;
                        totalVol += s.Volume;
                    }
                }
                else
                {
                    foreach (Hull s in visibleHulls)
                    {
                        totalWater += s.WaterVolume;
                        totalVol += s.Volume;
                    }
                }
                relativeWaterVolume = (float)totalWater / (float)totalVol;
            }
            else
            {
                relativeWaterVolume = hull.WaterVolume / hull.Volume;
            }
            waterFactor = MathHelper.Lerp(1.0f, HumanAIController.HULL_SAFETY_THRESHOLD / 2.0f / 100.0f, relativeWaterVolume);
        }

        if (!ignoreOxygen)
        {
            if (!character.NeedsOxygen || character.CharacterHealth.OxygenLowResistance >= 1.0f)
            {
                oxygenFactor = 1.0f;
            }
        }

        float fireFactor = 1.0f;
        if (!ignoreFire)
        {
            float baseFire = CalculateFireFast(hull, character);
            double linkedFire = 0.0;
            if (baseFire < 1.0f)
            {
                List<MapEntity> linked = hull.linkedTo;
                for (int i = 0; i < linked.Count; i++)
                {
                    if (linked[i] is Hull linkedHull)
                    {
                        linkedFire += CalculateFireFast(linkedHull, character);
                        if (baseFire + linkedFire >= 1.0)
                        {
                            break;
                        }
                    }
                }
            }
            float fire = baseFire + (float)linkedFire;
            fireFactor = MathHelper.Lerp(1.0f, 0.0f, MathHelper.Clamp(fire, 0.0f, 1.0f));
        }

        float enemyFactor = 1.0f;
        if (!ignoreEnemies)
        {
            EnsureHullCharsIndex();
            float enemyCount = 0.0f;

            if (visibleHulls == null)
            {
                if (hullCharsMap.TryGetValue(hull, out List<Character>? directBucket))
                {
                    for (int i = 0; i < directBucket.Count; i++)
                    {
                        Character c = directBucket[i];
                        if (c.CurrentHull == hull && HumanAIController.IsActive(c) && !HumanAIController.IsFriendly(character, c) && !c.IsHandcuffed)
                        {
                            enemyCount += 1.0f;
                            if (enemyCount * 0.9f >= 1.0f) { break; }
                        }
                    }
                }
                if (enemyCount * 0.9f < 1.0f && hullLinkedCharsMap.TryGetValue(hull, out List<Character>? linkedBucket))
                {
                    for (int i = 0; i < linkedBucket.Count; i++)
                    {
                        Character c = linkedBucket[i];
                        if (c.CurrentHull != null && c.CurrentHull != hull && HumanAIController.IsActive(c) && !HumanAIController.IsFriendly(character, c) && !c.IsHandcuffed)
                        {
                            enemyCount += 1.0f;
                            if (enemyCount * 0.9f >= 1.0f) { break; }
                        }
                    }
                }
            }
            else if (visibleHulls is List<Hull> visList)
            {
                int visCount = visList.Count;
                if (visCount <= 16)
                {
                    for (int i = 0; i < visCount; i++)
                    {
                        Hull vh = visList[i];
                        if (vh == null) { continue; }
                        bool dup = false;
                        for (int j = 0; j < i; j++)
                        {
                            if (visList[j] == vh)
                            {
                                dup = true;
                                break;
                            }
                        }
                        if (!dup && CountEnemiesInVisibleHull(vh, hull, character, ref enemyCount)) { break; }
                    }
                }
                else
                {
                    scratchSeenHulls.Clear();
                    try
                    {
                        for (int i = 0; i < visCount; i++)
                        {
                            Hull vh = visList[i];
                            if (vh != null && scratchSeenHulls.Add(vh) && CountEnemiesInVisibleHull(vh, hull, character, ref enemyCount)) { break; }
                        }
                    }
                    finally
                    {
                        scratchSeenHulls.Clear();
                    }
                }
            }
            else
            {
                scratchSeenHulls.Clear();
                try
                {
                    foreach (Hull vh in visibleHulls)
                    {
                        if (vh != null && scratchSeenHulls.Add(vh) && CountEnemiesInVisibleHull(vh, hull, character, ref enemyCount)) { break; }
                    }
                }
                finally
                {
                    scratchSeenHulls.Clear();
                }
            }

            enemyFactor = MathHelper.Lerp(1.0f, 0.0f, MathHelper.Clamp(enemyCount * 0.9f, 0.0f, 1.0f));
        }

        float dangerousItemsFactor = 1.0f;
        HashSet<Item> dangerousItems = ItemDangerousItems(null);
        if (dangerousItems.Count > 0)
        {
            foreach (Item item in dangerousItems)
            {
                if (item.CurrentHull == hull)
                {
                    dangerousItemsFactor = 0.0f;
                    break;
                }
            }
        }

        float safety = oxygenFactor * waterFactor * fireFactor * enemyFactor * dangerousItemsFactor;
        __result = MathHelper.Clamp(safety * 100.0f, 0.0f, 100.0f);
        return false;
    }

    private static bool Pre_HumanAI_PropagateHullSafety(Character? character, Hull hull, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastPropagateHullSafety) { return true; }
        if (character == null) { return false; }

        CharacterTeamType team = character.TeamID;
        List<Character> chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            Character c = chars[i];
            if (c.Enabled && !c.IsUnconscious && c.TeamID == team && !c.IsIncapacitated && c.IsBot && c.AIController is HumanAIController humanAi)
            {
                CallRefreshHullSafety(humanAi, hull);
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CheckReportRangeFast(Character character, Character target, float range, float rangeSqr)
    {
        if (character.CurrentHull == null || target.CurrentHull == null)
        {
            return Vector2.DistanceSquared(character.WorldPosition, target.WorldPosition) <= rangeSqr;
        }
        return character.CurrentHull.GetApproximateDistance(character.WorldPosition, target.WorldPosition, target.CurrentHull, range, distanceMultiplierPerClosedDoor: 2) <= range;
    }

    private static bool AddTargetsFast<T1, T2>(Character caller, T2 target) where T1 : AIObjectiveLoop<T2>
    {
        if (caller == null) { return false; }
        float range = (caller.AIController as HumanAIController)?.ReportRange ?? float.PositiveInfinity;
        bool checkRange = !float.IsPositiveInfinity(range);
        float rangeSqr = range * range;
        bool mute = caller.SpeechImpediment >= 100;
        CharacterTeamType team = caller.TeamID;
        List<Character> chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            Character c = chars[i];
            if (!c.Enabled || c.IsUnconscious || c.TeamID != team || c.IsIncapacitated || !c.IsBot) { continue; }
            if (c.AIController is not HumanAIController humanAI) { continue; }
            if (checkRange && !CheckReportRangeFast(caller, c, range, rangeSqr)) { continue; }
            if (caller != c && mute) { continue; }
            T1? objective = GetObjectiveFast<T1>(humanAI.ObjectiveManager);
            if (objective != null && objective.AddTarget(target))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsBallastFloraNoticeableFast(Character character, Hull hull)
    {
        List<BallastFloraBehavior> floras = BallastFloraEntityList(null);
        int count = floras.Count;
        if (count == 0) { return false; }

        Submarine? charSub = character.Submarine;
        for (int i = 0; i < count; i++)
        {
            BallastFloraBehavior bf = floras[i];
            if (bf.Parent?.Submarine != charSub || !bf.HasBrokenThrough) { continue; }
            List<BallastFloraBranch> branches = bf.Branches;
            int valid = 0;
            for (int j = 0; j < branches.Count; j++)
            {
                BallastFloraBranch b = branches[j];
                if (!b.Removed && b.Health > 0.0f && b.CurrentHull == hull)
                {
                    valid++;
                    if (valid > 2) { return true; }
                }
            }
        }
        return false;
    }

    private static bool HasSubObjectiveRecursive<T>(AIObjective obj) where T : AIObjective
    {
        List<AIObjective> subs = ObjectiveSubObjectives(obj);
        for (int i = 0; i < subs.Count; i++)
        {
            AIObjective sub = subs[i];
            if (sub is T || HasSubObjectiveRecursive<T>(sub))
            {
                return true;
            }
        }
        return false;
    }

    public static bool HasActiveObjectiveFast<T>(AIObjectiveManager mgr) where T : AIObjective
    {
        AIObjective? current = mgr.CurrentObjective;
        if (current == null) { return false; }
        if (current is T) { return true; }
        return HasSubObjectiveRecursive<T>(current);
    }

    public static T? GetObjectiveFast<T>(AIObjectiveManager mgr) where T : AIObjective
    {
        List<AIObjective> objectives = mgr.Objectives;
        for (int i = 0; i < objectives.Count; i++)
        {
            if (objectives[i] is T matched)
            {
                return matched;
            }
        }
        return null;
    }

    public static bool HasOrderFast<T>(AIObjectiveManager mgr, Func<T, bool>? predicate = null) where T : AIObjective
    {
        if (mgr.ForcedOrder is T forcedOrder && (predicate == null || predicate(forcedOrder)))
        {
            return true;
        }
        List<Order> orders = mgr.CurrentOrders;
        for (int i = 0; i < orders.Count; i++)
        {
            if (orders[i].Objective is T orderObj && (predicate == null || predicate(orderObj)))
            {
                return true;
            }
        }
        return false;
    }

    public static bool HasObjectiveOrOrderFast<T>(AIObjectiveManager mgr) where T : AIObjective
    {
        List<AIObjective> objectives = mgr.Objectives;
        for (int i = 0; i < objectives.Count; i++)
        {
            if (objectives[i] is T)
            {
                return true;
            }
        }
        return HasOrderFast<T>(mgr, null);
    }

    private static T? GetFirstActiveSubRecursive<T>(AIObjective obj) where T : AIObjective
    {
        if (obj is T matched) { return matched; }
        List<AIObjective> subs = ObjectiveSubObjectives(obj);
        for (int i = 0; i < subs.Count; i++)
        {
            T? found = GetFirstActiveSubRecursive<T>(subs[i]);
            if (found != null) { return found; }
        }
        return null;
    }

    public static T? GetFirstActiveObjectiveFast<T>(AIObjectiveManager mgr) where T : AIObjective
    {
        AIObjective? current = mgr.CurrentObjective;
        return current == null ? null : GetFirstActiveSubRecursive<T>(current);
    }

    private static T? GetLastActiveSubRecursive<T>(AIObjective obj) where T : AIObjective
    {
        List<AIObjective> subs = ObjectiveSubObjectives(obj);
        for (int i = subs.Count - 1; i >= 0; i--)
        {
            T? found = GetLastActiveSubRecursive<T>(subs[i]);
            if (found != null) { return found; }
        }
        return obj as T;
    }

    public static T? GetLastActiveObjectiveFast<T>(AIObjectiveManager mgr) where T : AIObjective
    {
        AIObjective? current = mgr.CurrentObjective;
        return current == null ? null : GetLastActiveSubRecursive<T>(current);
    }

    private static bool HasSubObjectiveRecursiveByType(AIObjective obj, Type targetType)
    {
        List<AIObjective> subs = ObjectiveSubObjectives(obj);
        for (int i = 0; i < subs.Count; i++)
        {
            AIObjective sub = subs[i];
            if (targetType.IsInstanceOfType(sub) || HasSubObjectiveRecursiveByType(sub, targetType))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasActiveObjectiveByType(AIObjectiveManager mgr, Type? targetType)
    {
        if (targetType == null) { return false; }
        AIObjective? current = mgr.CurrentObjective;
        if (current == null) { return false; }
        if (targetType.IsInstanceOfType(current)) { return true; }
        return HasSubObjectiveRecursiveByType(current, targetType);
    }

    private static void ReportProblemsForHull(
        HumanAIController ai,
        Character character,
        AIObjectiveManager objectiveManager,
        Hull hull,
        bool isFighting,
        bool isFleeing,
        ref Order? newOrder,
        ref Hull? targetHull,
        ref bool speak,
        ref bool checkedDraggedCorpses)
    {
        hullCharsMap.TryGetValue(hull, out List<Character>? hullChars);
        if (hullChars != null)
        {
            for (int i = 0; i < hullChars.Count; i++)
            {
                Character target = hullChars[i];
                if (target.CurrentHull != hull || !target.Enabled || target.InDetectable) { continue; }
                if (AIObjectiveFightIntruders.IsValidTarget(target, character, targetCharactersInOtherSubs: false))
                {
                    if (AddTargetsFast<AIObjectiveFightIntruders, Character>(character, target) && newOrder == null)
                    {
                        OrderPrefab orderPrefab = OrderPrefab.Prefabs["reportintruders"];
                        newOrder = new Order(orderPrefab, hull, targetItem: null, orderGiver: character);
                        targetHull = hull;
                        if (target.IsEscorted)
                        {
                            if (!character.IsPrisoner && target.IsPrisoner)
                            {
                                LocalizedString msg = TextManager.GetWithVariables("orderdialog.prisonerescaped", ("[roomname]", targetHull.DisplayName, FormatCapitals.No));
                                character.Speak(msg.Value, ChatMessageType.Order);
                                speak = false;
                            }
                            else if (!ai.IsMentallyUnstable && target.AIController.IsMentallyUnstable)
                            {
                                LocalizedString msg = TextManager.GetWithVariables("orderdialog.mentalcase", ("[roomname]", targetHull.DisplayName, FormatCapitals.No));
                                character.Speak(msg.Value, ChatMessageType.Order);
                                speak = false;
                            }
                        }
                    }
                    if (character.CombatAction == null && !isFighting)
                    {
                        ai.AddCombatObjective(
                            CallShouldActOffensivelyAgainstTarget(ai, target)
                                ? AIObjectiveCombat.CombatMode.Offensive
                                : AIObjectiveCombat.CombatMode.Defensive,
                            target);
                    }
                }
            }
        }

        if (hull.FireSources.Count > 0 && AIObjectiveExtinguishFires.IsValidTarget(hull, character))
        {
            if (AddTargetsFast<AIObjectiveExtinguishFires, Hull>(character, hull) && newOrder == null)
            {
                OrderPrefab orderPrefab = OrderPrefab.Prefabs["reportfire"];
                newOrder = new Order(orderPrefab, hull, targetItem: null, orderGiver: character);
                targetHull = hull;
            }
        }

        if (newOrder == null && IsBallastFloraNoticeableFast(character, hull))
        {
            OrderPrefab orderPrefab = OrderPrefab.Prefabs["reportballastflora"];
            newOrder = new Order(orderPrefab, hull, targetItem: null, orderGiver: character);
            targetHull = hull;
        }

        if (!isFighting)
        {
            List<Gap> gaps = hull.ConnectedGaps;
            for (int i = 0; i < gaps.Count; i++)
            {
                Gap gap = gaps[i];
                if (gap == null || gap.ConnectedWall == null || gap.ConnectedDoor != null || gap.Open <= 0.0f) { continue; }
                if (AIObjectiveFixLeaks.IsValidTarget(gap, character))
                {
                    if (AddTargetsFast<AIObjectiveFixLeaks, Gap>(character, gap) && newOrder == null && !gap.IsRoomToRoom)
                    {
                        OrderPrefab orderPrefab = OrderPrefab.Prefabs["reportbreach"];
                        newOrder = new Order(orderPrefab, hull, targetItem: null, orderGiver: character);
                        targetHull = hull;
                    }
                }
            }

            if (!isFleeing)
            {
                if (!checkedDraggedCorpses)
                {
                    checkedDraggedCorpses = true;
                    CallCheckForDraggedCorpses(ai);
                }

                if (hullChars != null)
                {
                    for (int i = 0; i < hullChars.Count; i++)
                    {
                        Character target = hullChars[i];
                        if (target.CurrentHull != hull) { continue; }
                        if (AIObjectiveRescueAll.IsValidTarget(target, character, out _))
                        {
                            if (AddTargetsFast<AIObjectiveRescueAll, Character>(character, target)
                                && newOrder == null
                                && (!character.IsMedic || character == target)
                                && !HasActiveObjectiveByType(objectiveManager, aiObjectiveRescueType))
                            {
                                OrderPrefab orderPrefab = OrderPrefab.Prefabs["requestfirstaid"];
                                newOrder = new Order(orderPrefab, hull, targetItem: null, orderGiver: character);
                                targetHull = hull;
                            }
                        }
                    }
                }

                EnsureDamagedRepairablesIndex();
                if (damagedRepairablesMap.Count > 0 && damagedRepairablesMap.TryGetValue(hull, out List<Item>? hullRepairables))
                {
                    for (int i = 0; i < hullRepairables.Count; i++)
                    {
                        Item item = hullRepairables[i];
                        if (item.CurrentHull != hull) { continue; }
                        if (AIObjectiveRepairItems.IsValidTarget(item, character))
                        {
                            if (!HasRepairableBelowIconThreshold(item)) { continue; }
                            if (AddTargetsFast<AIObjectiveRepairItems, Item>(character, item)
                                && newOrder == null
                                && !HasActiveObjectiveFast<AIObjectiveRepairItem>(objectiveManager))
                            {
                                OrderPrefab orderPrefab = OrderPrefab.Prefabs["reportbrokendevices"];
                                Repairable? firstRepairable = item.Repairables is { Count: > 0 } ? item.Repairables[0] : null;
                                newOrder = new Order(orderPrefab, hull, firstRepairable, orderGiver: character);
                                targetHull = hull;
                            }
                        }
                    }
                }
            }
        }
    }

    private static bool Pre_HumanAI_ReportProblems(HumanAIController __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastReportProblems) { return true; }

        FastReportProblemsCalls++;

        Order? newOrder = null;
        Hull? targetHull = null;
        Character character = __instance.Character;
        bool speak = character.SpeechImpediment < 100 && !character.IsEscorted;

        if (character.CurrentHull != null)
        {
            AIObjectiveManager objectiveManager = __instance.ObjectiveManager;
            bool isFighting = HasActiveObjectiveFast<AIObjectiveCombat>(objectiveManager);
            bool isFleeing = HasActiveObjectiveFast<AIObjectiveFindSafety>(objectiveManager);
            bool checkedDraggedCorpses = false;

            EnsureHullCharsIndex();

            IEnumerable<Hull> vis = __instance.VisibleHulls;
            if (vis is List<Hull> visList)
            {
                for (int i = 0; i < visList.Count; i++)
                {
                    Hull hull = visList[i];
                    if (hull == null) { continue; }
                    ReportProblemsForHull(__instance, character, objectiveManager, hull, isFighting, isFleeing, ref newOrder, ref targetHull, ref speak, ref checkedDraggedCorpses);
                }
            }
            else if (vis != null)
            {
                foreach (Hull hull in vis)
                {
                    if (hull == null) { continue; }
                    ReportProblemsForHull(__instance, character, objectiveManager, hull, isFighting, isFleeing, ref newOrder, ref targetHull, ref speak, ref checkedDraggedCorpses);
                }
            }
        }

        if (newOrder != null && speak)
        {
            string msg = newOrder.GetChatMessage(string.Empty, targetHull?.DisplayName?.Value ?? string.Empty, givingOrderToSelf: false);
            if (character.TeamID == CharacterTeamType.FriendlyNPC)
            {
                character.Speak(msg, ChatMessageType.Default, identifier: $"{newOrder.Prefab.Identifier}{targetHull?.RoomName ?? "null"}".ToIdentifier(), minDurationBetweenSimilar: 60f);
            }
            else if (character.IsOnPlayerTeam && GameMain.GameSession?.CrewManager != null && GameMain.GameSession.CrewManager.AddOrder(newOrder, newOrder.FadeOutTime))
            {
                character.Speak(msg, messageType: ChatMessageType.Order);
                GameMain.Server?.SendOrderChatMessage(new OrderChatMessage(newOrder
                    .WithManualPriority(CharacterInfo.HighestManualOrderPriority)
                    .WithTargetEntity(targetHull)
                    .WithOrderGiver(character), msg, targetCharacter: null, sender: character));
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PathHasUnsafeHull(SteeringPath? path, HashSet<Hull> unsafeHulls)
    {
        if (path == null || unsafeHulls.Count == 0) { return false; }
        List<WayPoint> nodes = path.Nodes;
        for (int i = 0; i < nodes.Count; i++)
        {
            Hull? nodeHull = nodes[i].CurrentHull;
            if (nodeHull != null && unsafeHulls.Contains(nodeHull))
            {
                return true;
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void NavigateToIdle(
        AIObjectiveIdle instance,
        Character character,
        HumanAIController humanAI,
        IndoorsSteeringManager pathSteering,
        Hull? target,
        float deltaTime)
    {
        bool isAtTarget = character.CurrentHull == target && CallIdleIsSteeringFinished(instance);
        if (isAtTarget)
        {
            if (character.IsClimbing)
            {
                humanAI.SteeringManager.Reset();
                pathSteering.ResetPath();
                if (character.AnimController.GetHeightFromFloor() < character.AnimController.ImpactTolerance / 2.0f)
                {
                    character.StopClimbing();
                }
            }
            else
            {
                instance.Wander(deltaTime);
            }
        }
        else if (target != null)
        {
            pathSteering.SteeringSeek(
                character.GetRelativeSimPosition(target),
                weight: 1.0f,
                nodeFilter: idlePathToNodeFilter,
                endNodeFilter: idlePathToEndNodeFilter);
            if (pathSteering.CurrentPath is { Unreachable: true })
            {
                humanAI.SteeringManager.Reset();
            }
        }
        else
        {
            humanAI.SteeringManager.Reset();
            pathSteering.ResetPath();
        }
    }

    private static bool Pre_AIObjectiveIdle_Act(AIObjectiveIdle __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastIdleAct) { return true; }

        FastIdleActCalls++;

        Character character = __instance.character;
        HumanAIController? humanAI = character.AIController as HumanAIController;
        IndoorsSteeringManager? pathSteering = humanAI?.PathSteering;
        if (humanAI == null || pathSteering == null) { return false; }

        AIObjectiveManager objectiveManager = __instance.objectiveManager;
        if (objectiveManager.FailedAutonomousObjectives)
        {
            ref float retryTimer = ref IdleAutonomousRetryTimer(__instance);
            if (retryTimer > 0.0f)
            {
                retryTimer -= deltaTime;
            }
            else
            {
                objectiveManager.CreateAutonomousObjectives();
            }
        }

        if (character.SelectedCharacter != null)
        {
            character.DeselectCharacter();
        }
        if (character.SelectedItem != null)
        {
            if (character.SelectedItem.Prefab.AllowDeselectWhenIdling)
            {
                character.SelectedItem = null;
            }
            else
            {
                return false;
            }
        }

        if (!character.IsClimbing)
        {
            if (canFastIdleCleanup)
            {
                CleanupItemsFast(__instance, deltaTime);
            }
            else
            {
                CallIdleCleanupItems(__instance, deltaTime);
            }
        }

        AIObjectiveIdle.BehaviorType behavior = IdleBehavior(__instance);
        if (behavior == AIObjectiveIdle.BehaviorType.StayInHull
            && __instance.TargetHull == null
            && character.CurrentHull != null
            && !AIObjectiveIdle.IsForbidden(character.CurrentHull))
        {
            __instance.TargetHull = character.CurrentHull;
        }

        ref Hull? currentTarget = ref IdleCurrentTarget(__instance);
        bool currentTargetIsInvalid =
            currentTarget == null
            || AIObjectiveIdle.IsForbidden(currentTarget)
            || PathHasUnsafeHull(pathSteering.CurrentPath, humanAI.UnsafeHulls);

        if (behavior == AIObjectiveIdle.BehaviorType.StayInHull
            && __instance.TargetHull != null
            && !currentTargetIsInvalid
            && !AIObjectiveIdle.IsForbidden(__instance.TargetHull))
        {
            if (humanAI.UnsafeHulls.Contains(__instance.TargetHull))
            {
                humanAI.AskToRecalculateHullSafety(__instance.TargetHull);
            }
            else
            {
                currentTarget = __instance.TargetHull;
                NavigateToIdle(__instance, character, humanAI, pathSteering, currentTarget, deltaTime);
                return false;
            }
        }

        if (currentTarget != null && !currentTargetIsInvalid)
        {
            if (!CallIdleIsSuitableSubmarine(__instance, currentTarget.Submarine))
            {
                currentTargetIsInvalid = true;
            }
        }

        ref float newTargetTimer = ref IdleNewTargetTimer(__instance);
        if (currentTargetIsInvalid || currentTarget == null || (AIObjectiveIdle.IsForbidden(character.CurrentHull) && CallIdleIsSteeringFinished(__instance)))
        {
            if (newTargetTimer > IdleTimerMargin(__instance))
            {
                CallIdleSetTargetTimerLow(__instance);
            }
        }
        else if (character.IsClimbing && Math.Abs(character.AnimController.TargetMovement.Y) > 0.9f)
        {
            CallIdleSetTargetTimerHigh(__instance);
        }

        if (newTargetTimer <= 0.0f)
        {
            ref bool searchingNewHull = ref IdleSearchingNewHull(__instance);
            List<Hull> targetHulls = IdleTargetHulls(__instance);
            if (!searchingNewHull)
            {
                searchingNewHull = true;
                if (canFastIdleFindTargetHulls)
                {
                    FindTargetHullsFast(__instance);
                }
                else
                {
                    CallIdleFindTargetHulls(__instance);
                }
            }
            else if (targetHulls.Count > 0)
            {
                List<float> hullWeights = IdleHullWeights(__instance);
                Hull chosenTarget = ToolBox.SelectWeightedRandom(targetHulls, hullWeights, Rand.RandSync.Unsynced);
                currentTarget = chosenTarget;
                bool isCurrentHullAllowed = CallIdleIsSuitableSubmarine(__instance, character.Submarine) && !AIObjectiveIdle.IsForbidden(character.CurrentHull);
                Vector2 targetPos = character.GetRelativeSimPosition(chosenTarget);

                SteeringPath path;
                IdlePathFilterContext savedCtx = tlsIdleFilterCtx;
                try
                {
                    tlsIdleFilterCtx = new IdlePathFilterContext
                    {
                        CharacterCurrentHull = character.CurrentHull,
                        UnsafeHulls = humanAI.UnsafeHulls,
                        ChosenTarget = chosenTarget,
                        IsCurrentHullAllowed = isCurrentHullAllowed,
                    };
                    path = pathSteering.PathFinder.FindPath(
                        character.SimPosition,
                        targetPos,
                        character.Submarine,
                        startHull: character.CurrentHull,
                        nodeFilter: idleFindPathNodeFilter,
                        endNodeFilter: idleFindPathEndNodeFilter);
                }
                finally
                {
                    tlsIdleFilterCtx = savedCtx;
                }

                if (path.Unreachable)
                {
                    int index = targetHulls.IndexOf(chosenTarget);
                    if (index >= 0)
                    {
                        targetHulls.RemoveAt(index);
                        hullWeights.RemoveAt(index);
                    }
                    pathSteering.Reset();
                    currentTarget = null;
                    CallIdleSetTargetTimerLow(__instance);
                    return false;
                }
                character.AIController.SelectTarget(chosenTarget.AiTarget);
                pathSteering.SetPath(targetPos, path);
                CallIdleSetTargetTimerNormal(__instance);
                searchingNewHull = false;
            }
            else
            {
                CallIdleSetTargetTimerHigh(__instance);
                searchingNewHull = false;
            }
        }

        newTargetTimer -= deltaTime;
        if (currentTarget == null || pathSteering.CurrentPath == null)
        {
            __instance.Wander(deltaTime);
        }
        else
        {
            NavigateToIdle(__instance, character, humanAI, pathSteering, currentTarget, deltaTime);
        }

        return false;
    }

    private static bool Pre_AIObjectiveIdle_Wander(AIObjectiveIdle __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastIdleWander) { return true; }

        FastIdleWanderCalls++;

        Character character = __instance.character;
        HumanAIController? selfHumanAI = character.AIController as HumanAIController;
        IndoorsSteeringManager? pathSteering = selfHumanAI?.PathSteering;
        if (selfHumanAI == null || pathSteering == null) { return false; }

        if (character.IsClimbing)
        {
            pathSteering.Reset();
            character.StopClimbing();
        }

        Hull? currentHull = character.CurrentHull;
        if (!character.AnimController.InWater && currentHull != null)
        {
            ref float standStillTimer = ref IdleStandStillTimer(__instance);
            ref float walkDuration = ref IdleWalkDuration(__instance);
            standStillTimer -= deltaTime;
            if (standStillTimer > 0.0f)
            {
                walkDuration = Rand.Range(IdleWalkDurationMin(__instance), IdleWalkDurationMax(__instance));
                ref Character? tooCloseCharacter = ref IdleTooCloseCharacter(__instance);

                if (currentHull.Rect.Width > IndoorsSteeringManager.smallRoomSize / 2.0f && tooCloseCharacter == null)
                {
                    EnsureHullCharsIndex();
                    if (hullCharsMap.TryGetValue(currentHull, out List<Character>? hullChars))
                    {
                        Vector2 myWorldPos = character.WorldPosition;
                        for (int i = 0; i < hullChars.Count; i++)
                        {
                            Character c = hullChars[i];
                            if (c == character || !c.IsBot || c.CurrentHull != currentHull || c.AIController is not HumanAIController humanAI) { continue; }
                            if (Vector2.DistanceSquared(c.WorldPosition, myWorldPos) > 60.0f * 60.0f) { continue; }
                            AIObjective? currentObj = humanAI.ObjectiveManager.CurrentObjective;
                            if ((currentObj is AIObjectiveIdle idleObjective && IdleStandStillTimer(idleObjective) > 0.0f)
                                || (currentObj is AIObjectiveGoTo gotoObjective && gotoObjective.IsCloseEnough))
                            {
                                if (tooCloseCharacter != null
                                    && Math.Sign(tooCloseCharacter.WorldPosition.X - myWorldPos.X) != Math.Sign(c.WorldPosition.X - myWorldPos.X))
                                {
                                    tooCloseCharacter = null;
                                    break;
                                }
                                tooCloseCharacter = c;
                            }
                            selfHumanAI.FaceTarget(c);
                        }
                    }
                }

                if (tooCloseCharacter != null && !tooCloseCharacter.Removed && Vector2.DistanceSquared(tooCloseCharacter.WorldPosition, character.WorldPosition) < 50.0f * 50.0f)
                {
                    Vector2 diff = character.WorldPosition - tooCloseCharacter.WorldPosition;
                    if (diff.LengthSquared() < 0.0001f) { diff = Rand.Vector(1.0f); }
                    if (Math.Abs(diff.X) > 0.0f
                        && (character.WorldPosition.X > currentHull.WorldRect.Right - 50.0f || character.WorldPosition.X < currentHull.WorldRect.Left + 50.0f))
                    {
                        tooCloseCharacter = null;
                        pathSteering.Reset();
                        standStillTimer = 0.0f;
                        walkDuration = Math.Min(walkDuration, IdleWalkDurationMin(__instance));
                        if (__instance.Behavior != AIObjectiveIdle.BehaviorType.StayInHull)
                        {
                            bool smallRoom = currentHull.Size.X < IndoorsSteeringManager.smallRoomSize;
                            if (!smallRoom)
                            {
                                EnsureHullCharsIndex();
                                int charsInHull = 0;
                                if (hullCharsMap.TryGetValue(currentHull, out List<Character>? hullChars))
                                {
                                    for (int i = 0; i < hullChars.Count; i++)
                                    {
                                        if (hullChars[i].CurrentHull == currentHull) { charsInHull++; }
                                    }
                                }
                                smallRoom = currentHull.Size.X < (IndoorsSteeringManager.smallRoomSize / 2.0f * charsInHull);
                            }
                            if (smallRoom)
                            {
                                ref float newTargetTimer = ref IdleNewTargetTimer(__instance);
                                newTargetTimer = Math.Min(newTargetTimer, 1.0f);
                            }
                        }
                    }
                    else
                    {
                        character.ReleaseSecondaryItem();
                        pathSteering.SteeringManual(deltaTime, Vector2.Normalize(diff));
                    }
                    return false;
                }
                else
                {
                    pathSteering.Reset();
                    tooCloseCharacter = null;
                }

                ref float chairCheckTimer = ref IdleChairCheckTimer(__instance);
                chairCheckTimer -= deltaTime;
                if (chairCheckTimer <= 0.0f && character.SelectedSecondaryItem == null)
                {
                    List<Item> chairs = ItemChairItems(null);
                    for (int i = 0; i < chairs.Count; i++)
                    {
                        Item chair = chairs[i];
                        if (chair.CurrentHull != currentHull) { continue; }
                        if (chair.ParentInventory != null || chair.body is { Enabled: true }) { continue; }
                        Controller? controller = chair.GetComponent<Controller>();
                        if (controller == null || controller.User != null) { continue; }
                        chair.TryInteract(character, forceSelectKey: true);
                    }
                    chairCheckTimer = ChairCheckInterval;
                }
                return false;
            }
            if (standStillTimer < -walkDuration)
            {
                standStillTimer = Rand.Range(IdleStandStillMin(__instance), IdleStandStillMax(__instance));
            }
        }

        pathSteering.Wander(deltaTime);
        return false;
    }

    private static Func<ItemComponent, Character, bool>? BuildMotionSensorTriggersOnInvoker(Type? msType)
    {
        if (msType == null || msType.IsValueType || !typeof(ItemComponent).IsAssignableFrom(msType))
        {
            return null;
        }
        MethodInfo? mTriggersOn = msType.GetMethod("TriggersOn", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(Character) }, null);
        if (mTriggersOn == null || mTriggersOn.ReturnType != typeof(bool))
        {
            return null;
        }
        var dm = new DynamicMethod(
            "BaroTurbo_MotionSensor_TriggersOn",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(Character) },
            typeof(ServerAiAndWorldOpt).Module,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, msType);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, mTriggersOn);
        il.Emit(OpCodes.Ret);
        return (Func<ItemComponent, Character, bool>)dm.CreateDelegate(typeof(Func<ItemComponent, Character, bool>));
    }

    private static ItemComponent? FindDirectMotionSensor(Item doorItem)
    {
        Type? msType = motionSensorType;
        if (msType == null) { return null; }
        ConnectionPanel? panel = doorItem.GetComponent<ConnectionPanel>();
        if (panel == null) { return null; }
        List<Connection> connections = panel.Connections;
        for (int i = 0; i < connections.Count; i++)
        {
            List<Connection> recipients = connections[i].Recipients;
            for (int j = 0; j < recipients.Count; j++)
            {
                List<ItemComponent> comps = recipients[j].Item.Components;
                for (int k = 0; k < comps.Count; k++)
                {
                    if (msType.IsInstanceOfType(comps[k]))
                    {
                        return comps[k];
                    }
                }
            }
        }
        return null;
    }

    private static void Post_Connection_WiringMutated()
    {
        wiringGeneration++;
    }

    private static DoorControllersEntry GetDoorControllersEntry(Item doorItem)
    {
        if (cachedWiringGen != wiringGeneration)
        {
            doorControllersCache.Clear();
            cachedWiringGen = wiringGeneration;
        }

        double now = Timing.TotalTime;
        if (doorControllersCache.TryGetValue(doorItem, out DoorControllersEntry entry))
        {
            if (Math.Abs(now - entry.CachedTime) <= DoorCacheTtlSeconds)
            {
                bool valid = entry.DirectMotionSensor == null || !entry.DirectMotionSensor.Item.Removed;
                if (valid)
                {
                    Controller[] controllers = entry.ConnectedControllers;
                    for (int i = 0; i < controllers.Length; i++)
                    {
                        if (controllers[i].Item == null || controllers[i].Item.Removed)
                        {
                            valid = false;
                            break;
                        }
                    }
                }
                if (valid)
                {
                    FastDoorCacheHits++;
                    return entry;
                }
            }
        }

        FastDoorCacheMisses++;
        List<Controller> connectedList = doorItem.GetConnectedComponents<Controller>(recursive: true);
        Controller[] arr = connectedList.Count == 0 ? Array.Empty<Controller>() : connectedList.ToArray();
        ItemComponent? directSensor = FindDirectMotionSensor(doorItem);
        entry = new DoorControllersEntry
        {
            ConnectedControllers = arr,
            DirectMotionSensor = directSensor,
            CachedTime = now,
        };
        doorControllersCache[doorItem] = entry;
        return entry;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryCheckDoorAccessPrologue(
        IndoorsSteeringManager mgr,
        Character character,
        Door door,
        bool hasButtonFilter,
        out bool result)
    {
        if (door.CanBeTraversed && (!hasButtonFilter || door.IsBroken))
        {
            result = true;
            return true;
        }
        if (door.IsClosed)
        {
            if (!door.Item.IsInteractable(character))
            {
                result = false;
                return true;
            }
            if (!CallIndoorsShouldBreakDoor(mgr, door))
            {
                if (door.IsStuck || door.IsJammed || !IndoorsCanOpenDoors(mgr) || character.BothHandsDisabled)
                {
                    result = false;
                    return true;
                }
            }
        }
        if (door.HasIntegratedButtons)
        {
            result = door.IsOpen || door.HasAccess(character) || CallIndoorsShouldBreakDoor(mgr, door);
            return true;
        }
        result = false;
        return false;
    }

    private static bool Pre_Indoors_CanAccessDoor(
        IndoorsSteeringManager __instance,
        Door door,
        Func<Controller, bool>? buttonFilter,
        ref bool __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastCanAccessDoor) { return true; }

        Character character = IndoorsCharacter(__instance);
        if (TryCheckDoorAccessPrologue(__instance, character, door, buttonFilter != null, out bool earlyResult))
        {
            __result = earlyResult;
            return false;
        }

        bool canAccessButtons = false;
        bool buttonsFound = false;
        DoorControllersEntry entry = GetDoorControllersEntry(door.Item);
        Controller[] controllers = entry.ConnectedControllers;
        for (int i = 0; i < controllers.Length; i++)
        {
            Controller button = controllers[i];
            buttonsFound = true;
            if (button.HasAccess(character) && (buttonFilter == null || buttonFilter(button)))
            {
                canAccessButtons = true;
            }
        }
        if (!canAccessButtons)
        {
            List<MapEntity> linkedTo = door.Item.linkedTo;
            for (int i = 0; i < linkedTo.Count; i++)
            {
                if (linkedTo[i] is not Item linkedItem) { continue; }
                Controller? button = linkedItem.GetComponent<Controller>();
                if (button == null) { continue; }
                buttonsFound = true;
                if (button.HasAccess(character) && (buttonFilter == null || buttonFilter(button)))
                {
                    canAccessButtons = true;
                }
            }
        }

        if (door.IsOpen || CallIndoorsShouldBreakDoor(__instance, door))
        {
            __result = true;
            return false;
        }

        __result = buttonsFound ? canAccessButtons : door.HasAccess(character);
        return false;
    }

    private static bool HasFriendlyConsciousInVisibleHulls(Character character, HumanAIController humanAI)
    {
        EnsureHullCharsIndex();
        IEnumerable<Hull> vis = humanAI.VisibleHulls;
        if (vis is List<Hull> visList)
        {
            for (int i = 0; i < visList.Count; i++)
            {
                Hull h = visList[i];
                if (h == null) { continue; }
                if (!hullCharsMap.TryGetValue(h, out List<Character>? bucket)) { continue; }
                for (int j = 0; j < bucket.Count; j++)
                {
                    Character c = bucket[j];
                    if (c != character && !c.IsUnconscious && c.CurrentHull == h && humanAI.IsFriendly(c))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        if (vis == null) { return false; }
        List<Character> chars = Character.CharacterList;
        for (int i = 0; i < chars.Count; i++)
        {
            Character c = chars[i];
            if (c != character && !c.IsUnconscious && humanAI.IsFriendly(c) && vis.Contains(c.CurrentHull))
            {
                return true;
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EvalCheckDoorsButtonFilter(
        IndoorsSteeringManager mgr,
        Character character,
        Door door,
        WayPoint? nextWaypoint,
        Controller button,
        ref Controller? closestButton,
        ref float closestDist)
    {
        if (nextWaypoint != null)
        {
            if (door.LinkedGap.IsHorizontal)
            {
                int dir = Math.Sign(nextWaypoint.WorldPosition.X - door.Item.WorldPosition.X);
                if (button.Item.WorldPosition.X * dir > door.Item.WorldPosition.X * dir) { return false; }
            }
            else
            {
                int dir = Math.Sign(nextWaypoint.WorldPosition.Y - door.Item.WorldPosition.Y);
                if (button.Item.WorldPosition.Y * dir > door.Item.WorldPosition.Y * dir) { return false; }
            }
        }

        float distance = Vector2.DistanceSquared(button.Item.WorldPosition, character.WorldPosition);
        if (door.Item.linkedTo.Contains(button.Item)) { distance *= 0.1f; }
        if (closestButton == null || distance < closestDist)
        {
            float maxDist = button.Item.InteractDistance + CallIndoorsGetColliderLength(mgr);
            if (distance < maxDist * maxDist && character.CanSeeTarget(button.Item))
            {
                closestButton = button;
                closestDist = distance;
            }
        }
        return closestButton != null;
    }

    private static bool CanAccessDoorForCheckDoorsInPath(
        IndoorsSteeringManager mgr,
        Character character,
        Door door,
        WayPoint? nextWaypoint,
        out Controller? closestButton)
    {
        closestButton = null;
        float closestDist = 0.0f;

        if (TryCheckDoorAccessPrologue(mgr, character, door, hasButtonFilter: true, out bool earlyResult))
        {
            return earlyResult;
        }

        bool canAccessButtons = false;
        bool buttonsFound = false;
        DoorControllersEntry entry = GetDoorControllersEntry(door.Item);
        Controller[] controllers = entry.ConnectedControllers;
        for (int i = 0; i < controllers.Length; i++)
        {
            Controller button = controllers[i];
            buttonsFound = true;
            if (button.HasAccess(character) && EvalCheckDoorsButtonFilter(mgr, character, door, nextWaypoint, button, ref closestButton, ref closestDist))
            {
                canAccessButtons = true;
            }
        }
        if (!canAccessButtons)
        {
            List<MapEntity> linkedTo = door.Item.linkedTo;
            for (int i = 0; i < linkedTo.Count; i++)
            {
                if (linkedTo[i] is not Item linkedItem) { continue; }
                Controller? button = linkedItem.GetComponent<Controller>();
                if (button == null) { continue; }
                buttonsFound = true;
                if (button.HasAccess(character) && EvalCheckDoorsButtonFilter(mgr, character, door, nextWaypoint, button, ref closestButton, ref closestDist))
                {
                    canAccessButtons = true;
                }
            }
        }
        if (door.IsOpen || CallIndoorsShouldBreakDoor(mgr, door))
        {
            return true;
        }
        return buttonsFound ? canAccessButtons : door.HasAccess(character);
    }

    private static bool Pre_Indoors_CheckDoorsInPath(IndoorsSteeringManager __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastCheckDoorsInPath) { return true; }

        IndoorsCheckDoorsTimer(__instance) = CallIndoorsGetDoorCheckTime(__instance);
        if (!IndoorsCanOpenDoors(__instance)) { return false; }

        SteeringPath? currentPath = IndoorsCurrentPath(__instance);
        if (currentPath == null) { return false; }
        Character character = IndoorsCharacter(__instance);

        for (int i = 0; i < 5; i++)
        {
            WayPoint? currentWaypoint = null;
            WayPoint? nextWaypoint = null;
            Door? door = null;
            bool shouldBeOpen = false;

            Door? nextDoorOnPath = currentPath.NextNode?.ConnectedDoor;
            if (currentPath.Nodes.Count == 1 || nextDoorOnPath != null)
            {
                door = currentPath.Nodes.Count == 1
                    ? currentPath.Nodes[0].ConnectedDoor
                    : nextDoorOnPath;
                shouldBeOpen = door != null;
                if (i > 0) { break; }
            }
            else
            {
                if (i == 0)
                {
                    currentWaypoint = currentPath.CurrentNode;
                    nextWaypoint = currentPath.NextNode;
                }
                else
                {
                    int previousIndex = currentPath.CurrentIndex - i;
                    if (previousIndex < 0) { break; }
                    currentWaypoint = currentPath.Nodes[previousIndex];
                    nextWaypoint = currentPath.CurrentNode;
                }
                if (currentWaypoint?.ConnectedDoor == null) { continue; }

                if (nextWaypoint == null)
                {
                    if (currentWaypoint.ConnectedDoor.LinkedGap is Gap linkedGap)
                    {
                        if (currentWaypoint.Submarine == null
                            || currentWaypoint.Submarine.Info is { IsPlayer: false }
                            || !linkedGap.IsRoomToRoom
                            || (linkedGap.IsRoomToRoom && currentWaypoint.CurrentHull is { IsWetRoom: false }))
                        {
                            shouldBeOpen = true;
                            door = currentWaypoint.ConnectedDoor;
                        }
                    }
                }
                else
                {
                    float colliderLength = CallIndoorsGetColliderLength(__instance);
                    door = currentWaypoint.ConnectedDoor;
                    if (door.LinkedGap.IsHorizontal)
                    {
                        int dir = Math.Sign(nextWaypoint.WorldPosition.X - door.Item.WorldPosition.X);
                        float size = character.AnimController.InWater ? colliderLength : ConvertUnits.ToDisplayUnits(character.AnimController.Collider.GetSize()).X;
                        shouldBeOpen = (door.Item.WorldPosition.X - character.WorldPosition.X) * dir > -size;
                    }
                    else
                    {
                        int dir = Math.Sign(nextWaypoint.WorldPosition.Y - door.Item.WorldPosition.Y);
                        shouldBeOpen = (door.Item.WorldPosition.Y - character.WorldPosition.Y) * dir > -colliderLength;
                    }
                }
            }

            if (door == null) { return false; }

            if (door.BotsShouldKeepOpen) { shouldBeOpen = true; }

            if ((door.IsOpen || door.IsBroken) != shouldBeOpen)
            {
                if (!shouldBeOpen)
                {
                    if (character.AIController is HumanAIController humanAI)
                    {
                        bool keepDoorsClosed =
                            (character.IsBot && (door.Item.Submarine != null && character.IsOnFriendlyTeam(door.Item.Submarine.TeamID)))
                            || (character.Params.AI != null && character.Params.AI.KeepDoorsClosed);
                        if (!keepDoorsClosed) { return false; }
                        bool isInAirlock = door.Item.CurrentHull is { IsWetRoom: true } || character.CurrentHull is { IsWetRoom: true };
                        if (!isInAirlock && HasFriendlyConsciousInVisibleHulls(character, humanAI))
                        {
                            return false;
                        }
                    }
                }

                Controller? closestButton;
                bool canAccess;
                if (canInlineCanAccessDoor)
                {
                    canAccess = CanAccessDoorForCheckDoorsInPath(__instance, character, door, nextWaypoint, out closestButton);
                }
                else
                {
                    Controller? fallbackClosest = null;
                    float fallbackClosestDist = 0.0f;
                    canAccess = __instance.CanAccessDoor(
                        door,
                        button => EvalCheckDoorsButtonFilter(__instance, character, door, nextWaypoint, button, ref fallbackClosest, ref fallbackClosestDist));
                    closestButton = fallbackClosest;
                }
                if (canAccess)
                {
                    ref float buttonPressTimer = ref IndoorsButtonPressTimer(__instance);
                    ref ValueTuple<Door?, bool> lastDoor = ref IndoorsLastDoor(__instance);
                    bool pressButton = buttonPressTimer <= 0.0f || lastDoor.Item1 != door || lastDoor.Item2 != shouldBeOpen;
                    if (door.HasIntegratedButtons)
                    {
                        if (pressButton && character.CanInteractWith(door.Item))
                        {
                            if (door.Item.TryInteract(character, forceSelectKey: true))
                            {
                                lastDoor = (door, shouldBeOpen);
                                buttonPressTimer = shouldBeOpen ? ButtonPressCooldown : 0.0f;
                            }
                            else
                            {
                                buttonPressTimer = 0.0f;
                            }
                        }
                        break;
                    }
                    else if (closestButton != null)
                    {
                        if (pressButton)
                        {
                            if (closestButton.Item.TryInteract(character, forceSelectKey: true))
                            {
                                lastDoor = (door, shouldBeOpen);
                                buttonPressTimer = shouldBeOpen ? ButtonPressCooldown : 0.0f;
                            }
                            else
                            {
                                buttonPressTimer = 0.0f;
                            }
                        }
                        break;
                    }
                }
                else if (shouldBeOpen)
                {
                    currentPath.Unreachable = true;
                    return false;
                }
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EvalNodePenaltyButtonFilter(
        IndoorsSteeringManager mgr,
        Character character,
        Door door,
        Controller button,
        ItemComponent? directMotionSensor)
    {
        float maxDist = button.Item.InteractDistance + CallIndoorsGetColliderLength(mgr);
        if (Vector2.DistanceSquared(door.Item.WorldPosition, button.Item.WorldPosition) > maxDist * maxDist)
        {
            return false;
        }
        if (!ISpatialEntity.IsTargetVisible(button.Item, door.Item))
        {
            return false;
        }
        if (door.IsHorizontal)
        {
            if (Math.Sign(button.Item.WorldPosition.Y - door.Item.WorldPosition.Y) != Math.Sign(character.WorldPosition.Y - door.Item.WorldPosition.Y))
            {
                return directMotionSensor != null && callMotionSensorTriggersOn != null && callMotionSensorTriggersOn(directMotionSensor, character);
            }
        }
        else
        {
            if (Math.Sign(button.Item.WorldPosition.X - door.Item.WorldPosition.X) != Math.Sign(character.WorldPosition.X - door.Item.WorldPosition.X))
            {
                return directMotionSensor != null && callMotionSensorTriggersOn != null && callMotionSensorTriggersOn(directMotionSensor, character);
            }
        }
        return true;
    }

    private static bool CanAccessDoorForNodePenalty(IndoorsSteeringManager mgr, Character character, Door door)
    {
        if (TryCheckDoorAccessPrologue(mgr, character, door, hasButtonFilter: true, out bool earlyResult))
        {
            return earlyResult;
        }
        if (door.IsOpen || CallIndoorsShouldBreakDoor(mgr, door))
        {
            return true;
        }

        bool buttonsFound = false;
        DoorControllersEntry entry = GetDoorControllersEntry(door.Item);
        Controller[] controllers = entry.ConnectedControllers;
        ItemComponent? directSensor = entry.DirectMotionSensor;

        for (int i = 0; i < controllers.Length; i++)
        {
            Controller button = controllers[i];
            buttonsFound = true;
            if (button.HasAccess(character) && EvalNodePenaltyButtonFilter(mgr, character, door, button, directSensor))
            {
                return true;
            }
        }

        List<MapEntity> linkedTo = door.Item.linkedTo;
        for (int i = 0; i < linkedTo.Count; i++)
        {
            if (linkedTo[i] is not Item linkedItem) { continue; }
            Controller? button = linkedItem.GetComponent<Controller>();
            if (button == null) { continue; }
            buttonsFound = true;
            if (button.HasAccess(character) && EvalNodePenaltyButtonFilter(mgr, character, door, button, directSensor))
            {
                return true;
            }
        }

        return buttonsFound ? false : door.HasAccess(character);
    }

    private static bool CanAccessDoorViaInstanceForNodePenalty(IndoorsSteeringManager mgr, Character character, Door door)
    {
        ItemComponent? directSensor = GetDoorControllersEntry(door.Item).DirectMotionSensor;
        return mgr.CanAccessDoor(door, button => EvalNodePenaltyButtonFilter(mgr, character, door, button, directSensor));
    }

    private static bool Pre_Indoors_GetSingleNodePenalty(IndoorsSteeringManager __instance, PathNode node, ref float? __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastGetSingleNodePenalty) { return true; }

        if (!node.Waypoint.IsTraversable || node.IsBlocked())
        {
            __result = null;
            return false;
        }

        float penalty = 0.0f;
        if (node.Waypoint.ConnectedGap is { Open: < 0.9f })
        {
            Door? door = node.Waypoint.ConnectedDoor;
            if (door == null)
            {
                penalty = 100.0f;
            }
            else if (!(canInlineCanAccessDoor
                ? CanAccessDoorForNodePenalty(__instance, IndoorsCharacter(__instance), door)
                : CanAccessDoorViaInstanceForNodePenalty(__instance, IndoorsCharacter(__instance), door)))
            {
                __result = null;
                return false;
            }
        }

        __result = penalty;
        return false;
    }

    private static Client? FindCharacterOwnerFast(List<Client>? clients, Character? character)
    {
        FastServerOwnerChecks++;
        if (clients == null || character == null) { return null; }
        int count = clients.Count;
        for (int i = 0; i < count; i++)
        {
            Client c = clients[i];
            Character? cc = c.Character;
            if ((cc == null || cc == character) && character.IsClientOwner(c))
            {
                return c;
            }
        }
        return null;
    }

    private static IEnumerable<CodeInstruction> Transpile_GameServer_Update(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        List<CodeInstruction> codes = new(instructions);
        MethodInfo? mFindClient = typeof(List<Client>).GetMethod(nameof(List<Client>.Find), new[] { typeof(Predicate<Client>) });
        MethodInfo? mIsClientOwner = typeof(Character).GetMethod(nameof(Character.IsClientOwner), BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(Client) }, null);
        MethodInfo? mListCharGetItem = typeof(List<Character>).GetMethod("get_Item", new[] { typeof(int) });
        FieldInfo? fCharList = typeof(Character).GetField(nameof(Character.CharacterList), BindingFlags.Public | BindingFlags.Static);
        MethodInfo? mHelper = typeof(ServerAiAndWorldOpt).GetMethod(nameof(FindCharacterOwnerFast), BindingFlags.NonPublic | BindingFlags.Static);

        if (mFindClient == null || mIsClientOwner == null || mListCharGetItem == null || fCharList == null || mHelper == null)
        {
            return codes;
        }

        int findIdx = -1;
        object? dcLocal = null;
        Type? dcType = null;
        FieldInfo? dcCharField = null;
        ConstructorInfo? dcCtor = null;

        for (int i = 3; i < codes.Count; i++)
        {
            if (codes[i].opcode != OpCodes.Callvirt || !Equals(codes[i].operand, mFindClient)) { continue; }
            if (codes[i - 1].opcode != OpCodes.Newobj || codes[i - 1].operand is not ConstructorInfo predCtor || predCtor.DeclaringType != typeof(Predicate<Client>)) { continue; }
            if (codes[i - 2].opcode != OpCodes.Ldftn || codes[i - 2].operand is not MethodInfo lambdaMi) { continue; }
            if (!codes[i - 3].IsLdloc()) { continue; }

            Type? candidateDcType = lambdaMi.DeclaringType;
            if (candidateDcType == null || candidateDcType.IsValueType || !candidateDcType.Name.Contains("DisplayClass", StringComparison.Ordinal)) { continue; }

            FieldInfo[] dcFields = candidateDcType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (dcFields.Length != 1 || dcFields[0].FieldType != typeof(Character)) { continue; }

            bool callsIsClientOwner = false;
            List<CodeInstruction> lambdaCodes = PatchProcessor.GetOriginalInstructions(lambdaMi);
            for (int k = 0; k < lambdaCodes.Count; k++)
            {
                if (Equals(lambdaCodes[k].operand, mIsClientOwner))
                {
                    callsIsClientOwner = true;
                    break;
                }
            }
            if (!callsIsClientOwner) { continue; }

            findIdx = i;
            dcLocal = codes[i - 3].operand;
            dcType = candidateDcType;
            dcCharField = dcFields[0];
            dcCtor = candidateDcType.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            break;
        }

        if (findIdx < 0 || dcLocal == null || dcType == null || dcCharField == null || dcCtor == null)
        {
            return codes;
        }

        int ctorIdx = -1;
        int storeCharLdlocIdx = -1;
        int storeCharStfldIdx = -1;
        var ldfldPairIndices = new List<int>(16);

        for (int i = 0; i < codes.Count; i++)
        {
            CodeInstruction ci = codes[i];
            if (ci.opcode == OpCodes.Newobj && Equals(ci.operand, dcCtor))
            {
                if (ctorIdx >= 0 || i + 1 >= codes.Count || !codes[i + 1].IsStloc() || !Equals(codes[i + 1].operand, dcLocal) || codes[i + 1].labels.Count > 0 || codes[i + 1].blocks.Count > 0)
                {
                    return codes;
                }
                ctorIdx = i;
                i++;
                continue;
            }

            bool isDcLocalRef = (ci.IsLdloc() || ci.IsStloc() || ci.opcode == OpCodes.Ldloca || ci.opcode == OpCodes.Ldloca_S) && Equals(ci.operand, dcLocal);
            if (!isDcLocalRef)
            {
                if (Equals(ci.operand, dcCharField))
                {
                    return codes;
                }
                continue;
            }

            if (i == findIdx - 3)
            {
                if (codes[i + 1].labels.Count > 0 || codes[i + 2].labels.Count > 0 || codes[i + 3].labels.Count > 0)
                {
                    return codes;
                }
                continue;
            }

            if (ci.IsLdloc()
                && i + 4 < codes.Count
                && codes[i + 1].opcode == OpCodes.Ldsfld && Equals(codes[i + 1].operand, fCharList)
                && codes[i + 2].IsLdloc()
                && codes[i + 3].opcode == OpCodes.Callvirt && Equals(codes[i + 3].operand, mListCharGetItem)
                && codes[i + 4].opcode == OpCodes.Stfld && Equals(codes[i + 4].operand, dcCharField))
            {
                if (storeCharLdlocIdx >= 0 || codes[i + 4].labels.Count > 0 || codes[i + 4].blocks.Count > 0)
                {
                    return codes;
                }
                storeCharLdlocIdx = i;
                storeCharStfldIdx = i + 4;
                i += 4;
                continue;
            }

            if (ci.IsLdloc() && i + 1 < codes.Count && codes[i + 1].opcode == OpCodes.Ldfld && Equals(codes[i + 1].operand, dcCharField))
            {
                if (codes[i + 1].labels.Count > 0 || codes[i + 1].blocks.Count > 0)
                {
                    return codes;
                }
                ldfldPairIndices.Add(i);
                i++;
                continue;
            }

            return codes;
        }

        if (ctorIdx < 0 || storeCharLdlocIdx < 0 || storeCharStfldIdx < 0 || ldfldPairIndices.Count == 0)
        {
            return codes;
        }

        LocalBuilder charLocal = il.DeclareLocal(typeof(Character));

        codes[ctorIdx].opcode = OpCodes.Nop;
        codes[ctorIdx].operand = null;
        codes[ctorIdx + 1].opcode = OpCodes.Nop;
        codes[ctorIdx + 1].operand = null;

        codes[storeCharLdlocIdx].opcode = OpCodes.Nop;
        codes[storeCharLdlocIdx].operand = null;
        codes[storeCharStfldIdx].opcode = OpCodes.Stloc;
        codes[storeCharStfldIdx].operand = charLocal;

        codes[findIdx - 3].opcode = OpCodes.Ldloc;
        codes[findIdx - 3].operand = charLocal;
        codes[findIdx - 2].opcode = OpCodes.Call;
        codes[findIdx - 2].operand = mHelper;
        codes[findIdx - 1].opcode = OpCodes.Nop;
        codes[findIdx - 1].operand = null;
        codes[findIdx].opcode = OpCodes.Nop;
        codes[findIdx].operand = null;

        for (int k = 0; k < ldfldPairIndices.Count; k++)
        {
            int idx = ldfldPairIndices[k];
            codes[idx].opcode = OpCodes.Ldloc;
            codes[idx].operand = charLocal;
            codes[idx + 1].opcode = OpCodes.Nop;
            codes[idx + 1].operand = null;
        }

        gameServerUpdateTranspilerApplied = true;
        return codes;
    }

    private static bool IdleFindPathNodeFilter(PathNode node)
    {
        Hull? nodeHull = node.Waypoint.CurrentHull;
        if (nodeHull == null) { return false; }
        ref IdlePathFilterContext ctx = ref tlsIdleFilterCtx;
        if (nodeHull != ctx.CharacterCurrentHull && ctx.UnsafeHulls != null && ctx.UnsafeHulls.Contains(nodeHull))
        {
            return false;
        }
        return true;
    }

    private static bool IdleFindPathEndNodeFilter(PathNode node)
    {
        WayPoint wp = node.Waypoint;
        if (wp.Stairs != null || wp.Ladders != null) { return false; }
        ref IdlePathFilterContext ctx = ref tlsIdleFilterCtx;
        if (wp.CurrentHull != ctx.ChosenTarget) { return false; }
        return !ctx.IsCurrentHullAllowed || !AIObjectiveIdle.IsForbidden(wp.CurrentHull);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HullMatchesPreferredOutpostTags(Hull hull, HashSet<Identifier> preferred)
    {
        HashSet<Identifier> moduleTags = HullModuleTags(hull);
        if (moduleTags.Count > 0)
        {
            foreach (Identifier tag in moduleTags)
            {
                if (preferred.Contains(tag)) { return true; }
            }
            return false;
        }

        IEnumerable<Identifier>? fallbackFlags = hull.Submarine?.Info?.OutpostModuleInfo?.ModuleFlags;
        if (fallbackFlags == null) { return false; }
        if (fallbackFlags is HashSet<Identifier> flagSet)
        {
            foreach (Identifier tag in flagSet)
            {
                if (preferred.Contains(tag)) { return true; }
            }
            return false;
        }
        foreach (Identifier tag in fallbackFlags)
        {
            if (preferred.Contains(tag)) { return true; }
        }
        return false;
    }

    private static void FindTargetHullsFast(AIObjectiveIdle instance)
    {
        List<Hull> targetHulls = IdleTargetHulls(instance);
        List<float> hullWeights = IdleHullWeights(instance);
        targetHulls.Clear();
        hullWeights.Clear();

        Character character = instance.character;
        Submarine? charSub = character.Submarine;
        if (charSub == null) { return; }

        HumanAIController? humanAI = character.AIController as HumanAIController;
        if (humanAI == null) { return; }
        HashSet<Hull> unsafeHulls = humanAI.UnsafeHulls;

        bool hasHeadHeight = false;
        float minHeadHeight = 0.0f;
        if (character.AnimController is HumanoidAnimController animController && animController.HeadPosition.HasValue)
        {
            hasHeadHeight = true;
            minHeadHeight = ConvertUnits.ToDisplayUnits(animController.HeadPosition.Value);
        }

        bool isPatrol = IdleBehavior(instance) == AIObjectiveIdle.BehaviorType.Patrol;
        Vector2 charWorldPos = character.WorldPosition;
        List<Hull> allHulls = Hull.HullList;

        scratchIdleSeenHulls.Clear();
        try
        {
            for (int i = 0; i < allHulls.Count; i++)
            {
                Hull hull = allHulls[i];
                if (unsafeHulls.Contains(hull)) { continue; }
                Submarine? hullSub = hull.Submarine;
                if (hullSub == null || hullSub.Info.IsRuin || hullSub.Info.IsWreck) { continue; }
                if (!CallIdleIsSuitableSubmarine(instance, hullSub)) { continue; }
                if (AIObjectiveIdle.IsForbidden(hull)) { continue; }
                if (!charSub.IsConnectedTo(hullSub)) { continue; }
                if (hull.RectWidth < 200) { continue; }
                if (hasHeadHeight && hull.CeilingHeight < minHeadHeight) { continue; }

                if (scratchIdleSeenHulls.Add(hull))
                {
                    targetHulls.Add(hull);
                    float weight = hull.RectWidth;
                    float distanceFactor = AIObjective.GetDistanceFactor(
                        charWorldPos,
                        hull.WorldPosition,
                        factorAtMaxDistance: 0.0f,
                        verticalDistanceMultiplier: 5.0f,
                        maxDistance: 2500.0f,
                        factorAtMinDistance: 1.0f);
                    if (isPatrol)
                    {
                        distanceFactor = 1.0f - distanceFactor;
                    }
                    float waterFactor = MathHelper.Lerp(1.0f, 0.0f, MathUtils.InverseLerp(0.0f, 100.0f, hull.WaterPercentage * 2.0f));
                    weight *= distanceFactor * waterFactor;
                    hullWeights.Add(weight);
                }
            }
        }
        finally
        {
            scratchIdleSeenHulls.Clear();
        }

        HashSet<Identifier> preferred = instance.PreferredOutpostModuleTypes;
        if (preferred.Count > 0 && character.CurrentHull != null)
        {
            for (int i = 0; i < targetHulls.Count; i++)
            {
                if (HullMatchesPreferredOutpostTags(targetHulls[i], preferred))
                {
                    hullWeights[i] *= Rand.Range(10.0f, 100.0f);
                }
            }
        }
    }

    private static bool Pre_AIObjectiveIdle_FindTargetHulls(AIObjectiveIdle __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastIdleFindTargetHulls) { return true; }

        FindTargetHullsFast(__instance);
        return false;
    }

    private static void CleanupItemsFast(AIObjectiveIdle instance, float deltaTime)
    {
        ref float checkItemsTimer = ref IdleCheckItemsTimer(instance);
        if (checkItemsTimer > 0.0f)
        {
            checkItemsTimer -= deltaTime;
            return;
        }

        checkItemsTimer = IdleCheckItemsInterval(instance) * Rand.Range(0.9f, 1.1f);
        Character character = instance.character;
        if (character.Submarine is not Submarine sub) { return; }
        if (!character.IsAllowedToInteractWithItemsOnSub(sub)) { return; }
        if (character.CurrentHull is not Hull currentHull) { return; }
        if (!character.HasBothHands) { return; }

        List<Item> itemsToClean = IdleItemsToClean(instance);
        itemsToClean.Clear();

        List<Item> cleanables = ItemCleanableItems(null);
        int cleanCount = cleanables.Count;
        if (cleanCount == 0) { return; }

        List<Item> ignored = IdleIgnoredItems(instance);
        float charX = character.WorldPosition.X;
        Item? bestItem = null;
        float bestDistX = float.MaxValue;

        for (int i = 0; i < cleanCount; i++)
        {
            Item item = cleanables[i];
            if (item.CurrentHull != currentHull) { continue; }
            if (AIObjectiveCleanupItems.IsValidTarget(item, character, checkInventory: true, allowUnloading: false) && !ignored.Contains(item))
            {
                itemsToClean.Add(item);
                float distX = Math.Abs(charX - item.WorldPosition.X);
                if (bestItem == null || distX < bestDistX)
                {
                    bestItem = item;
                    bestDistX = distX;
                }
            }
        }

        if (bestItem != null)
        {
            var cleanupObjective = new AIObjectiveCleanupItem(bestItem, character, instance.objectiveManager, instance.PriorityModifier);
            cleanupObjective.Abandoned += () => ignored.Add(bestItem);
            ObjectiveSubObjectives(instance).Add(cleanupObjective);
        }
    }

    private static bool Pre_AIObjectiveIdle_CleanupItems(AIObjectiveIdle __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastIdleCleanup) { return true; }

        CleanupItemsFast(__instance, deltaTime);
        return false;
    }

    private static MethodInfo? FindGenericMethodDef(Type type, string name, int paramCount)
    {
        MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        for (int i = 0; i < methods.Length; i++)
        {
            MethodInfo m = methods[i];
            if (m.Name == name && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1 && m.GetParameters().Length == paramCount)
            {
                return m;
            }
        }
        return null;
    }

    private static int RewriteObjectiveManagerGenericCalls(List<CodeInstruction> codes)
    {
        int rewrites = 0;

        for (int i = 0; i < codes.Count; i++)
        {
            CodeInstruction ci = codes[i];
            if ((ci.opcode != OpCodes.Call && ci.opcode != OpCodes.Callvirt) || ci.operand is not MethodInfo mi)
            {
                continue;
            }
            if (!mi.IsGenericMethod || mi.IsGenericMethodDefinition) { continue; }

            MethodInfo def = mi.GetGenericMethodDefinition();
            MethodInfo? replacementOpen = null;
            if (Equals(def, objMgrHasActiveOpen)) { replacementOpen = fastHasActiveOpen; }
            else if (Equals(def, objMgrGetObjOpen)) { replacementOpen = fastGetObjOpen; }
            else if (Equals(def, objMgrHasObjOrOrderOpen)) { replacementOpen = fastHasObjOrOrderOpen; }
            else if (Equals(def, objMgrGetFirstActiveOpen)) { replacementOpen = fastGetFirstActiveOpen; }
            else if (Equals(def, objMgrGetLastActiveOpen)) { replacementOpen = fastGetLastActiveOpen; }
            else if (Equals(def, objMgrHasOrderOpen)) { replacementOpen = fastHasOrderOpen; }

            if (replacementOpen == null) { continue; }

            ci.opcode = OpCodes.Call;
            ci.operand = replacementOpen.MakeGenericMethod(mi.GetGenericArguments());
            rewrites++;
        }

        return rewrites;
    }

    private static IEnumerable<CodeInstruction> Transpile_RewriteObjectiveManagerGenerics(IEnumerable<CodeInstruction> instructions)
    {
        var codes = new List<CodeInstruction>(instructions);
        lastGenericRewriteCount = RewriteObjectiveManagerGenericCalls(codes);
        return codes;
    }

    private static void BuildFindItemStateAccessors()
    {
        getFindItemState = null;
        setFindItemState = null;

        Type? fisType = typeof(HumanAIController).GetNestedType("FindItemState", AF);
        FieldInfo? field = typeof(HumanAIController).GetField("findItemState", AF);
        if (fisType == null || !fisType.IsEnum || field == null || field.FieldType != fisType)
        {
            return;
        }

        try
        {
            findItemStateNone = Convert.ToInt32(Enum.Parse(fisType, "None"));
            findItemStateDivingSuit = Convert.ToInt32(Enum.Parse(fisType, "DivingSuit"));
            findItemStateDivingMask = Convert.ToInt32(Enum.Parse(fisType, "DivingMask"));
            findItemStateOtherItem = Convert.ToInt32(Enum.Parse(fisType, "OtherItem"));
        }
        catch
        {
            return;
        }

        var dmGet = new DynamicMethod(
            "BaroTurbo_GetFindItemState",
            typeof(int),
            new[] { typeof(HumanAIController) },
            typeof(HumanAIController),
            skipVisibility: true);
        ILGenerator ilGet = dmGet.GetILGenerator();
        ilGet.Emit(OpCodes.Ldarg_0);
        ilGet.Emit(OpCodes.Ldfld, field);
        ilGet.Emit(OpCodes.Ret);

        var dmSet = new DynamicMethod(
            "BaroTurbo_SetFindItemState",
            typeof(void),
            new[] { typeof(HumanAIController), typeof(int) },
            typeof(HumanAIController),
            skipVisibility: true);
        ILGenerator ilSet = dmSet.GetILGenerator();
        ilSet.Emit(OpCodes.Ldarg_0);
        ilSet.Emit(OpCodes.Ldarg_1);
        ilSet.Emit(OpCodes.Stfld, field);
        ilSet.Emit(OpCodes.Ret);

        getFindItemState = (Func<HumanAIController, int>)dmGet.CreateDelegate(typeof(Func<HumanAIController, int>));
        setFindItemState = (Action<HumanAIController, int>)dmSet.CreateDelegate(typeof(Action<HumanAIController, int>));
    }

    private static LoopDelegates<T>? BuildLoopDelegates<T>() where T : notnull
    {
        Type loopType = typeof(AIObjectiveLoop<T>);
        FieldInfo? fIgnoreList = loopType.GetField("ignoreList", AF);
        FieldInfo? fIgnoreClearTimer = loopType.GetField("ignoreListClearTimer", AF);
        FieldInfo? fTargetUpdateTimer = loopType.GetField("targetUpdateTimer", AF);
        FieldInfo? fSyncTimer = loopType.GetField("syncTimer", AF);
        FieldInfo? fSyncTime = loopType.GetField("syncTime", AF);

        MethodInfo? mGetIgnoreInterval = loopType.GetMethod("get_IgnoreListClearInterval", AF);
        MethodInfo? mGetResetOnClear = loopType.GetMethod("get_ResetWhenClearingIgnoreList", AF);
        MethodInfo? mGetTargetMult = loopType.GetMethod("get_TargetUpdateTimeMultiplier", AF);
        MethodInfo? mGetRequireReports = loopType.GetMethod("get_RequireReports", AF);
        MethodInfo? mFindTargets = loopType.GetMethod("FindTargets", AF);
        MethodInfo? mCreateObjectives = loopType.GetMethod("CreateObjectives", AF);
        MethodInfo? mGetList = loopType.GetMethod("GetList", AF);

        MethodInfo? mSyncRemovedOpen = null;
        MethodInfo[] objMethods = typeof(AIObjective).GetMethods(AF);
        for (int i = 0; i < objMethods.Length; i++)
        {
            if (objMethods[i].Name == "SyncRemovedObjectives" && objMethods[i].IsGenericMethodDefinition && objMethods[i].GetParameters().Length == 2)
            {
                mSyncRemovedOpen = objMethods[i];
                break;
            }
        }

        if (fIgnoreList == null || fIgnoreClearTimer == null || fTargetUpdateTimer == null
            || fSyncTimer == null || fSyncTime == null
            || mGetIgnoreInterval == null || mGetResetOnClear == null || mGetTargetMult == null
            || mGetRequireReports == null || mFindTargets == null || mCreateObjectives == null
            || mGetList == null || mSyncRemovedOpen == null)
        {
            return null;
        }

        MethodInfo mSyncRemoved = mSyncRemovedOpen.MakeGenericMethod(typeof(T), typeof(AIObjective));
        var dmSync = new DynamicMethod(
            $"BT_SyncRemoved_{typeof(T).Name}",
            typeof(void),
            new[] { loopType, typeof(Dictionary<T, AIObjective>), typeof(IEnumerable<T>) },
            loopType,
            skipVisibility: true);
        ILGenerator ilSync = dmSync.GetILGenerator();
        ilSync.Emit(OpCodes.Ldarg_0);
        ilSync.Emit(OpCodes.Ldarg_1);
        ilSync.Emit(OpCodes.Ldarg_2);
        ilSync.Emit(OpCodes.Callvirt, mSyncRemoved);
        ilSync.Emit(OpCodes.Ret);
        var callSync = (Action<AIObjectiveLoop<T>, Dictionary<T, AIObjective>, IEnumerable<T>>)dmSync.CreateDelegate(
            typeof(Action<AIObjectiveLoop<T>, Dictionary<T, AIObjective>, IEnumerable<T>>));

        return new LoopDelegates<T>(
            AccessTools.FieldRefAccess<AIObjectiveLoop<T>, HashSet<T>>(fIgnoreList),
            AccessTools.FieldRefAccess<AIObjectiveLoop<T>, float>(fIgnoreClearTimer),
            AccessTools.FieldRefAccess<AIObjectiveLoop<T>, float>(fTargetUpdateTimer),
            AccessTools.FieldRefAccess<AIObjectiveLoop<T>, float>(fSyncTimer),
            AccessTools.FieldRefAccess<AIObjectiveLoop<T>, float>(fSyncTime),
            (Func<AIObjectiveLoop<T>, float>)Delegate.CreateDelegate(typeof(Func<AIObjectiveLoop<T>, float>), mGetIgnoreInterval),
            (Func<AIObjectiveLoop<T>, bool>)Delegate.CreateDelegate(typeof(Func<AIObjectiveLoop<T>, bool>), mGetResetOnClear),
            (Func<AIObjectiveLoop<T>, float>)Delegate.CreateDelegate(typeof(Func<AIObjectiveLoop<T>, float>), mGetTargetMult),
            (Func<AIObjectiveLoop<T>, bool>)Delegate.CreateDelegate(typeof(Func<AIObjectiveLoop<T>, bool>), mGetRequireReports),
            (Action<AIObjectiveLoop<T>>)Delegate.CreateDelegate(typeof(Action<AIObjectiveLoop<T>>), mFindTargets),
            (Action<AIObjectiveLoop<T>>)Delegate.CreateDelegate(typeof(Action<AIObjectiveLoop<T>>), mCreateObjectives),
            (Func<AIObjectiveLoop<T>, IEnumerable<T>>)Delegate.CreateDelegate(typeof(Func<AIObjectiveLoop<T>, IEnumerable<T>>), mGetList),
            callSync);
    }

    private static AIObjective? GetCurrentObjectiveFast(AIObjectiveManager mgr)
    {
        FastObjMgrCalls++;
        List<AIObjective> objectives = mgr.Objectives;
        AIObjective? previousObjective = mgr.CurrentObjective;
        AIObjective? firstObjective = objectives.Count > 0 ? objectives[0] : null;
        AIObjective? currentOrder = mgr.CurrentOrder;

        bool currentObjectiveIsOrder = currentOrder != null && firstObjective != null && currentOrder.Priority > firstObjective.Priority;
        AIObjective? next = currentObjectiveIsOrder ? currentOrder : firstObjective;
        ObjMgrCurrentObjectiveField(mgr) = next;

        if (previousObjective == next)
        {
            return next;
        }

        previousObjective?.OnDeselected();
        if (next != null)
        {
            next.OnSelected();
            AIObjectiveIdle? idle = GetObjectiveFast<AIObjectiveIdle>(mgr);
            idle?.CalculatePriority(Math.Max(next.Priority - 10.0f, 0.0f));
        }

        if (GameMain.NetworkMember is { IsServer: true } netMember)
        {
            CallNetworkCreateEntityEvent(
                netMember,
                ObjMgrCharacter(mgr),
                new Character.ObjectiveManagerStateEventData(currentObjectiveIsOrder ? AIObjectiveManager.ObjectiveType.Order : AIObjectiveManager.ObjectiveType.Objective),
                default);
        }

        return next;
    }

    private static bool Pre_AIObjectiveManager_GetCurrentObjective(AIObjectiveManager __instance, ref AIObjective? __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjMgrGetCurrent) { return true; }

        __result = GetCurrentObjectiveFast(__instance);
        return false;
    }

    private static bool Pre_AIObjectiveManager_GetCurrentPriority(AIObjectiveManager __instance, ref float __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjMgrGetPriority) { return true; }

        FastObjMgrCalls++;
        AIObjective? current = __instance.CurrentObjective;
        if (current == null)
        {
            __result = 0.0f;
            return false;
        }

        List<AIObjective> subs = ObjectiveSubObjectives(current);
        int count = subs.Count;
        float subPrio;
        if (count > 0)
        {
            subPrio = subs[0].Priority;
            for (int i = 1; i < count; i++)
            {
                float p = subs[i].Priority;
                if (p > subPrio || float.IsNaN(p)) { subPrio = p; }
            }
        }
        else
        {
            subPrio = 0.0f;
        }

        __result = Math.Max(current.Priority, subPrio);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSortedDescending(List<AIObjective> list)
    {
        int count = list.Count;
        for (int i = 1; i < count; i++)
        {
            float prev = list[i - 1].Priority;
            float curr = list[i].Priority;
            if (prev < curr || float.IsNaN(prev) || float.IsNaN(curr))
            {
                return false;
            }
        }
        return true;
    }

    private static void UpdateObjectiveBaseFast(AIObjective obj, float deltaTime)
    {
        ref float resetTimer = ref ObjectiveResetPriorityTimer(obj);
        if (resetTimer > 0.0f)
        {
            resetTimer -= deltaTime;
        }
        else
        {
            obj.ForceHighestPriority = false;
        }

        AIObjectiveManager mgr = obj.objectiveManager;
        if (!mgr.IsOrder(obj) && mgr.WaitTimer <= 0.0f)
        {
            AIObjective? current = mgr.CurrentObjective;
            if (current != null)
            {
                bool isActive = current == obj;
                if (!isActive)
                {
                    List<AIObjective> curSubs = ObjectiveSubObjectives(current);
                    isActive = curSubs.Count > 0 && curSubs[0] == obj;
                }
                if (isActive)
                {
                    ref float devotion = ref ObjectiveCumulatedDevotion(obj);
                    devotion = MathHelper.Clamp(devotion + obj.Devotion * deltaTime, 0.0f, CallObjectiveGetMaxDevotion(obj));
                }
            }
        }

        List<AIObjective> subs = ObjectiveSubObjectives(obj);
        for (int i = 0; i < subs.Count; i++)
        {
            DispatchObjectiveUpdateFast(subs[i], deltaTime);
        }
    }

    private static void EnsureWorldProblemSnapshot()
    {
        double now = Timing.TotalTime;
        List<Hull> hulls = Hull.HullList;
        List<Gap> gaps = Gap.GapList;
        List<Character> chars = Character.CharacterList;
        List<Item> repairables = ItemRepairableItems(null);

        int hullVer = HullListVersion(hulls);
        int gapVer = GapListVersion(gaps);
        int charVer = CharListVersion(chars);
        int repairVer = ItemListVersion(repairables);

        if (worldProblemsTickTime == now
            && worldProblemsHullVer == hullVer
            && worldProblemsGapVer == gapVer
            && worldProblemsCharVer == charVer
            && worldProblemsRepairVer == repairVer)
        {
            return;
        }

        bool anyFire = false;
        for (int i = 0; i < hulls.Count; i++)
        {
            if (hulls[i].FireSources.Count > 0)
            {
                anyFire = true;
                break;
            }
        }

        bool anyLeak = false;
        for (int i = 0; i < gaps.Count; i++)
        {
            Gap g = gaps[i];
            if (g.ConnectedWall != null && g.ConnectedDoor == null && g.Open > 0.0f && g.Submarine != null)
            {
                anyLeak = true;
                break;
            }
        }

        bool anyDamagedRepairable = false;
        for (int i = 0; i < repairables.Count; i++)
        {
            Item item = repairables[i];
            if (!item.Removed && !item.IsFullCondition && item.Submarine != null)
            {
                anyDamagedRepairable = true;
                break;
            }
        }

        bool potentialIntruder = false;
        for (int i = 0; i < chars.Count; i++)
        {
            Character c = chars[i];
            if (c.Removed || c.IsDead || c.InDetectable || c.CurrentHull == null || c.Submarine == null) { continue; }
            if (c.IsUnconscious && c.Params.Health.ConstantHealthRegeneration <= 0.0f) { continue; }
            if (c.SpeciesName != CharacterPrefab.HumanSpeciesName
                || (c.TeamID != CharacterTeamType.Team1 && c.TeamID != CharacterTeamType.FriendlyNPC)
                || c.IsHusk
                || c.IsPrisoner
                || c.IsHostileEscortee
                || c.IsInstigator
                || c.IsFriendlyNPCTurnedHostile
                || c.CombatAction != null)
            {
                potentialIntruder = true;
                break;
            }
            if (c.AIController is HumanAIController hai
                && (HumanAIHostileTeams(hai).Count > 0 || hai.IsAggressiveDueToHostileFaction()))
            {
                potentialIntruder = true;
                break;
            }
        }

        worldHasAnyFire = anyFire;
        worldHasAnyLeak = anyLeak;
        worldHasAnyDamagedRepairable = anyDamagedRepairable;
        worldHasPotentialIntruder = potentialIntruder;

        worldProblemsTickTime = now;
        worldProblemsHullVer = hullVer;
        worldProblemsGapVer = gapVer;
        worldProblemsCharVer = charVer;
        worldProblemsRepairVer = repairVer;
    }

    private static void UpdateLoopTargetsFast<T>(AIObjectiveLoop<T> loop, LoopDelegates<T> del, bool worldCanHaveTargets) where T : notnull
    {
        del.TargetUpdateTimer(loop) = 1.0f / MathHelper.Clamp(loop.PriorityModifier * Rand.Range(0.75f, 1.25f), 0.1f, 1.0f) * del.GetTargetUpdateTimeMultiplier(loop);
        loop.Targets.Clear();

        bool isOrder = loop.objectiveManager.IsOrder(loop);
        if (!isOrder && del.GetRequireReports(loop) && loop.ReportedTargets.Count == 0)
        {
            FastLoopFindSkips++;
            return;
        }

        if (!worldCanHaveTargets)
        {
            FastLoopFindSkips++;
            return;
        }

        del.CallFindTargets(loop);
        if (loop.Targets.Count > 0)
        {
            del.CallCreateObjectives(loop);
        }
    }

    private static void UpdateLoopObjectiveFast<T>(AIObjectiveLoop<T> loop, LoopDelegates<T> del, float deltaTime, WorldProblemKind problemKind) where T : notnull
    {
        if (canFastObjUpdate)
        {
            UpdateObjectiveBaseFast(loop, deltaTime);
        }
        else
        {
            loop.Update(deltaTime);
            return;
        }

        float ignoreInterval = del.GetIgnoreListClearInterval(loop);
        if (ignoreInterval > 0.0f)
        {
            ref float clearTimer = ref del.IgnoreListClearTimer(loop);
            if (clearTimer > ignoreInterval)
            {
                if (del.GetResetWhenClearingIgnoreList(loop))
                {
                    ObjectiveSubObjectives(loop).Clear();
                    ObjectiveIsCompleted(loop) = false;
                    ObjectiveHasBeenChecked(loop) = false;
                    ObjectiveAbandonField(loop) = false;
                    ObjectiveCumulatedDevotion(loop) = 0.0f;
                    del.IgnoreList(loop).Clear();
                    clearTimer = 0.0f;
                    UpdateLoopTargetsFast(loop, del, CanWorldHaveLoopTargets(problemKind));
                }
                else
                {
                    del.IgnoreList(loop).Clear();
                    clearTimer = 0.0f;
                }
            }
            else
            {
                clearTimer += deltaTime;
            }
        }

        ref float targetUpdateTimer = ref del.TargetUpdateTimer(loop);
        if (targetUpdateTimer <= 0.0f)
        {
            UpdateLoopTargetsFast(loop, del, CanWorldHaveLoopTargets(problemKind));
        }
        else
        {
            targetUpdateTimer -= deltaTime;
        }

        ref float syncTimer = ref del.SyncTimer(loop);
        if (syncTimer <= 0.0f)
        {
            syncTimer = Math.Min(del.SyncTime(loop) * Rand.Range(0.9f, 1.1f), targetUpdateTimer);
            Dictionary<T, AIObjective> objectives = loop.Objectives;
            if (objectives.Count > 0)
            {
                HashSet<T> targets = loop.Targets;
                List<AIObjective> subs = ObjectiveSubObjectives(loop);
                foreach (KeyValuePair<T, AIObjective> kv in objectives)
                {
                    if (!targets.Contains(kv.Key))
                    {
                        subs.Remove(kv.Value);
                    }
                }
                del.CallSyncRemovedObjectives(loop, objectives, del.CallGetList(loop));
            }
            else
            {
                FastLoopFindSkips++;
            }
        }
        else
        {
            syncTimer -= deltaTime;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanWorldHaveLoopTargets(WorldProblemKind problemKind)
    {
        if (problemKind == WorldProblemKind.AlwaysScan) { return true; }
        EnsureWorldProblemSnapshot();
        return problemKind switch
        {
            WorldProblemKind.Fire => worldHasAnyFire,
            WorldProblemKind.Leak => worldHasAnyLeak,
            WorldProblemKind.Intruder => worldHasPotentialIntruder,
            WorldProblemKind.Repairable => worldHasAnyDamagedRepairable,
            _ => true,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DispatchObjectiveUpdateFast(AIObjective objective, float deltaTime)
    {
        Type t = objective.GetType();
        if (t == typeof(AIObjectiveExtinguishFires) && hullLoopDelegates != null)
        {
            UpdateLoopObjectiveFast((AIObjectiveExtinguishFires)objective, hullLoopDelegates, deltaTime, WorldProblemKind.Fire);
            return;
        }
        if (t == typeof(AIObjectiveFixLeaks) && gapLoopDelegates != null)
        {
            UpdateLoopObjectiveFast((AIObjectiveFixLeaks)objective, gapLoopDelegates, deltaTime, WorldProblemKind.Leak);
            return;
        }
        if (t == typeof(AIObjectiveFightIntruders) && charLoopDelegates != null)
        {
            UpdateLoopObjectiveFast((AIObjectiveFightIntruders)objective, charLoopDelegates, deltaTime, WorldProblemKind.Intruder);
            return;
        }
        if (t == typeof(AIObjectiveRepairItems) && itemLoopDelegates != null)
        {
            UpdateLoopObjectiveFast((AIObjectiveRepairItems)objective, itemLoopDelegates, deltaTime, WorldProblemKind.Repairable);
            return;
        }
        if (t == typeof(AIObjectiveRescueAll) && charLoopDelegates != null)
        {
            UpdateLoopObjectiveFast((AIObjectiveRescueAll)objective, charLoopDelegates, deltaTime, WorldProblemKind.AlwaysScan);
            return;
        }

        objective.Update(deltaTime);
    }

    private static bool Pre_AIObjectiveManager_UpdateObjectives(AIObjectiveManager __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjMgrUpdate) { return true; }

        FastObjMgrCalls++;

        AIObjective? forcedOrder = __instance.ForcedOrder;
        if (forcedOrder != null)
        {
            DispatchObjectiveUpdateFast(forcedOrder, deltaTime);
        }

        List<Order> orders = __instance.CurrentOrders;
        for (int i = 0; i < orders.Count; i++)
        {
            AIObjective? orderObj = orders[i].Objective;
            if (orderObj != null)
            {
                DispatchObjectiveUpdateFast(orderObj, deltaTime);
            }
        }

        if (__instance.WaitTimer > 0.0f)
        {
            __instance.WaitTimer -= deltaTime;
            return false;
        }

        List<AIObjective> objectives = __instance.Objectives;
        for (int i = 0; i < objectives.Count; i++)
        {
            AIObjective objective = objectives[i];
            if (objective.IsCompleted)
            {
                objectives.Remove(objective);
            }
            else if (!objective.CanBeCompleted)
            {
                objectives.Remove(objective);
                ObjMgrFailedAutonomousField(__instance) = true;
            }
            else
            {
                DispatchObjectiveUpdateFast(objective, deltaTime);
            }
        }

        if (canFastObjMgrGetCurrent)
        {
            GetCurrentObjectiveFast(__instance);
        }
        else
        {
            CallObjMgrGetCurrentObjective(__instance);
        }

        return false;
    }

    private static bool Pre_AIObjectiveManager_SortObjectives(AIObjectiveManager __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjMgrSort) { return true; }

        FastObjMgrCalls++;
        __instance.ForcedOrder?.CalculatePriority();

        List<Order> orders = __instance.CurrentOrders;
        AIObjective? orderWithHighestPriority = null;
        float highestPriority = 0.0f;
        for (int i = orders.Count - 1; i >= 0; i--)
        {
            if (orders.Count <= i) { break; }
            AIObjective? orderObjective = orders[i].Objective;
            if (orderObjective == null) { continue; }
            orderObjective.CalculatePriority();
            if (orderWithHighestPriority == null || orderObjective.Priority > highestPriority)
            {
                orderWithHighestPriority = orderObjective;
                highestPriority = orderObjective.Priority;
            }
        }
        ObjMgrCurrentOrderField(__instance) = orderWithHighestPriority;

        List<AIObjective> objectives = __instance.Objectives;
        for (int i = objectives.Count - 1; i >= 0; i--)
        {
            objectives[i].CalculatePriority();
        }
        if (objectives.Count > 1 && !IsSortedDescending(objectives))
        {
            objectives.Sort(compareObjectivePriorityDesc);
        }

        AIObjective? current = canFastObjMgrGetCurrent
            ? GetCurrentObjectiveFast(__instance)
            : CallObjMgrGetCurrentObjective(__instance);
        current?.SortSubObjectives();
        return false;
    }

    private static bool Pre_AIObjectiveManager_HasOrders(AIObjectiveManager __instance, ref bool __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjMgrOrders) { return true; }

        __result = __instance.ForcedOrder != null || __instance.CurrentOrders.Count > 0;
        return false;
    }

    private static bool Pre_AIObjectiveManager_GetOrder(AIObjectiveManager __instance, AIObjective objective, ref Order? __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjMgrOrders) { return true; }

        List<Order> orders = __instance.CurrentOrders;
        for (int i = 0; i < orders.Count; i++)
        {
            Order o = orders[i];
            if (o.Objective == objective)
            {
                __result = o;
                return false;
            }
        }
        __result = null;
        return false;
    }

    private static bool Pre_AIObjectiveManager_GetCurrentOrderInfo(AIObjectiveManager __instance, ref Order? __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjMgrOrders) { return true; }

        if (ObjMgrCurrentOrderField(__instance) == null)
        {
            __result = null;
            return false;
        }
        AIObjective? currentOrder = __instance.CurrentOrder;
        List<Order> orders = __instance.CurrentOrders;
        for (int i = 0; i < orders.Count; i++)
        {
            Order o = orders[i];
            if (o.Objective == currentOrder)
            {
                __result = o;
                return false;
            }
        }
        __result = null;
        return false;
    }

    private static bool Pre_AIObjectiveManager_GetOrderPriority(AIObjectiveManager __instance, AIObjective objective, ref float __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjMgrOrders) { return true; }

        if (objective == __instance.ForcedOrder)
        {
            __result = AIObjectiveManager.HighestOrderPriority;
            return false;
        }

        Order? currentOrder = null;
        List<Order> orders = __instance.CurrentOrders;
        for (int i = 0; i < orders.Count; i++)
        {
            if (orders[i].Objective == objective)
            {
                currentOrder = orders[i];
                break;
            }
        }

        if (currentOrder?.Objective == null)
        {
            __result = AIObjectiveManager.HighestOrderPriority;
            return false;
        }
        if (currentOrder.ManualPriority > 0)
        {
            if (objective.ForceHighestPriority)
            {
                __result = AIObjectiveManager.HighestOrderPriority;
                return false;
            }
            if (objective.PrioritizeIfSubObjectivesActive && ObjectiveSubObjectives(objective).Count > 0)
            {
                __result = AIObjectiveManager.HighestOrderPriority;
                return false;
            }
            __result = MathHelper.Lerp(
                AIObjectiveManager.LowestOrderPriority,
                AIObjectiveManager.HighestOrderPriority - 1.0f,
                MathUtils.InverseLerp(1.0f, CharacterInfo.HighestManualOrderPriority, currentOrder.ManualPriority));
            return false;
        }

        __result = 0.0f;
        return false;
    }

    private static bool Pre_AIObjective_Update(AIObjective __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjUpdate) { return true; }

        UpdateObjectiveBaseFast(__instance, deltaTime);
        return false;
    }

    private static bool Pre_AIObjective_SortSubObjectives(AIObjective __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjSortSub) { return true; }

        if (!__instance.AllowSubObjectiveSorting) { return false; }
        List<AIObjective> subs = ObjectiveSubObjectives(__instance);
        int count = subs.Count;
        if (count == 0) { return false; }

        AIObjective previousSubObjective = subs[0];
        for (int i = 0; i < count; i++)
        {
            CallObjectiveGetPriority(subs[i]);
        }
        if (count > 1 && !IsSortedDescending(subs))
        {
            subs.Sort(compareObjectivePriorityDesc);
        }

        if (CallObjectiveGetConcurrentObjectives(__instance))
        {
            for (int i = 0; i < subs.Count; i++)
            {
                subs[i].SortSubObjectives();
            }
        }
        else
        {
            AIObjective currentSubObjective = subs[0];
            if (previousSubObjective != currentSubObjective)
            {
                previousSubObjective.OnDeselected();
                currentSubObjective.OnSelected();
            }
            currentSubObjective.SortSubObjectives();
        }
        return false;
    }

    private static void CollectSubObjectivesRecursive(AIObjective node, List<AIObjective> dest)
    {
        List<AIObjective> subs = ObjectiveSubObjectives(node);
        for (int i = 0; i < subs.Count; i++)
        {
            AIObjective sub = subs[i];
            dest.Add(sub);
            if (ObjectiveSubObjectives(sub).Count > 0)
            {
                CollectSubObjectivesRecursive(sub, dest);
            }
        }
    }

    private static bool Pre_AIObjective_GetSubObjectivesRecursive(AIObjective __instance, bool includingSelf, ref IEnumerable<AIObjective> __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjGetSubRec) { return true; }

        List<AIObjective> all = ObjectiveAll(__instance);
        all.Clear();
        if (includingSelf)
        {
            all.Add(__instance);
        }
        CollectSubObjectivesRecursive(__instance, all);
        __result = all;
        return false;
    }

    private static bool Pre_AIObjective_CheckState(AIObjective __instance, ref bool __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastObjCheckState) { return true; }

        ObjectiveHasBeenChecked(__instance) = true;
        CallObjectiveCheckSubObjectives(__instance);
        if (ObjectiveSubObjectives(__instance).Count == 0 || CallObjectiveGetConcurrentObjectives(__instance))
        {
            if (CallObjectiveCheck(__instance))
            {
                CallObjectiveSetIsCompleted(__instance, true);
            }
        }
        __result = ObjectiveIsCompleted(__instance);
        return false;
    }

    private static bool Pre_SteeringManager_Update(SteeringManager __instance, float speed, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastSteeringUpdate) { return true; }

        ISteerable host = SteeringHost(__instance);
        ref Vector2 steering = ref SteeringVector(__instance);
        if (steering == Vector2.Zero || !MathUtils.IsValid(steering))
        {
            steering = Vector2.Zero;
            host.Steering = Vector2.Zero;
            return false;
        }
        if (steering.LengthSquared() > speed * speed)
        {
            steering = Vector2.Normalize(steering) * Math.Abs(speed);
        }
        if (host is AIController aiController
            && aiController.Character.CharacterHealth is CharacterHealth ch
            && CharacterAndAfflictionOpt.HasAfflictionOfTypeFast(ch, invertControlsAfflictionType))
        {
            steering = -steering;
        }
        host.Steering = steering;
        return false;
    }

    private static bool Pre_FireLoop_GetTargetPriority(AIObjectiveExtinguishFires __instance, ref float __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastLoopTargetPrio || __instance.Targets.Count > 0) { return true; }
        __result = 0.0f;
        return false;
    }

    private static bool Pre_FightLoop_GetTargetPriority(AIObjectiveFightIntruders __instance, ref float __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastLoopTargetPrio || __instance.Targets.Count > 0) { return true; }
        __result = 0.0f;
        return false;
    }

    private static bool Pre_RepairLoop_GetTargetPriority(AIObjectiveRepairItems __instance, ref float __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastLoopTargetPrio || __instance.Targets.Count > 0) { return true; }
        Item? selectedItem = __instance.character.SelectedItem;
        if (selectedItem != null && AIObjectiveRepairItem.IsRepairing(__instance.character, selectedItem) && selectedItem.ConditionPercentage < 100.0f)
        {
            __result = 100.0f;
            return false;
        }
        __result = 0.0f;
        return false;
    }

    private static bool Pre_RescueLoop_GetTargetPriority(AIObjectiveRescueAll __instance, ref float __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastLoopTargetPrio || __instance.Targets.Count > 0) { return true; }
        __result = 100.0f;
        return false;
    }

    private static bool Pre_CleanupLoop_GetTargetPriority(AIObjectiveCleanupItems __instance, ref float __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastLoopTargetPrio || __instance.Targets.Count > 0) { return true; }
        __result = 0.0f;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static BotAiState? GetOrCreateBotState(HumanAIController ai)
    {
        ConditionalWeakTable<HumanAIController, BotAiState>? table = botAiStates;
        if (table == null) { return null; }
        if (!table.TryGetValue(ai, out BotAiState? state))
        {
            state = new BotAiState();
            table.Add(ai, state);
        }
        return state;
    }

    public static bool TryAdvanceKnownHullsFast(HumanAIController ai, float deltaTime)
    {
        if (!canFastKnownHulls) { return false; }
        BotAiState? state = GetOrCreateBotState(ai);
        if (state == null) { return false; }
        state.AiTime += deltaTime;
        return true;
    }

    private static IEnumerable<CodeInstruction> Transpile_HumanAIController_Update(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        var codes = new List<CodeInstruction>(instructions);
        FieldInfo? fKnownHulls = typeof(HumanAIController).GetField("knownHulls", AF);
        MethodInfo? mTryAdvance = typeof(ServerAiAndWorldOpt).GetMethod(nameof(TryAdvanceKnownHullsFast), BindingFlags.Public | BindingFlags.Static);
        if (fKnownHulls == null || mTryAdvance == null)
        {
            return codes;
        }

        int loadIdx = -1;
        for (int i = 1; i < codes.Count - 5; i++)
        {
            if (codes[i].opcode == OpCodes.Ldfld && Equals(codes[i].operand, fKnownHulls)
                && codes[i - 1].opcode == OpCodes.Ldarg_0)
            {
                loadIdx = i - 1;
                break;
            }
        }
        if (loadIdx < 0)
        {
            return codes;
        }

        int endFinallyIdx = -1;
        for (int i = loadIdx + 2; i < Math.Min(codes.Count - 1, loadIdx + 40); i++)
        {
            if (codes[i].opcode == OpCodes.Endfinally)
            {
                endFinallyIdx = i;
                break;
            }
        }
        if (endFinallyIdx < 0 || endFinallyIdx + 1 >= codes.Count)
        {
            return codes;
        }

        Label skipLoopLabel;
        if (codes[endFinallyIdx + 1].labels.Count > 0)
        {
            skipLoopLabel = codes[endFinallyIdx + 1].labels[0];
        }
        else
        {
            skipLoopLabel = il.DefineLabel();
            codes[endFinallyIdx + 1].labels.Add(skipLoopLabel);
        }

        var ldThis = new CodeInstruction(OpCodes.Ldarg_0);
        if (codes[loadIdx].labels.Count > 0)
        {
            ldThis.labels.AddRange(codes[loadIdx].labels);
            codes[loadIdx].labels.Clear();
        }

        codes.InsertRange(loadIdx, new[]
        {
            ldThis,
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Call, mTryAdvance),
            new CodeInstruction(OpCodes.Brtrue, skipLoopLabel),
        });

        humanAiUpdateTranspilerApplied = true;
        lastGenericRewriteCount = RewriteObjectiveManagerGenericCalls(codes);
        return codes;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetCachedHullSafety(HumanAIController controller, Hull hull, out BotAiState? state, out float safety)
    {
        state = GetOrCreateBotState(controller);
        if (state != null && state.KnownHulls.TryGetValue(hull, out FastHullSafetyEntry entry) && state.AiTime < entry.ExpireTime)
        {
            FastKnownHullsHits++;
            safety = entry.Safety;
            return true;
        }
        safety = 0.0f;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreCachedHullSafety(BotAiState state, Hull hull, float safety)
    {
        state.KnownHulls[hull] = new FastHullSafetyEntry
        {
            Safety = safety,
            ExpireTime = state.AiTime + HullSafetyStaleSeconds,
        };
    }

    private static bool Pre_HumanAI_GetHullSafety_Instance(
        HumanAIController __instance,
        Hull? hull,
        Character character,
        IEnumerable<Hull>? visibleHulls,
        ref float __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastKnownHulls) { return true; }

        if (hull == null)
        {
            __result = CallCalculateHullSafetyInstance(__instance, null, character, visibleHulls);
            return false;
        }

        if (TryGetCachedHullSafety(__instance, hull, out BotAiState? state, out float cached))
        {
            __result = cached;
            return false;
        }
        if (state == null) { return true; }

        float safety = CallCalculateHullSafetyInstance(__instance, hull, character, visibleHulls);
        StoreCachedHullSafety(state, hull, safety);
        __result = safety;
        return false;
    }

    private static bool Pre_HumanAI_GetHullSafety_Static(
        Hull? hull,
        IEnumerable<Hull>? visibleHulls,
        Character character,
        bool ignoreWater,
        bool ignoreOxygen,
        bool ignoreFire,
        bool ignoreEnemies,
        ref float __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastKnownHulls) { return true; }

        if (hull == null || character.AIController is not HumanAIController controller)
        {
            __result = CallCalculateHullSafetyStatic(null, hull, visibleHulls, character, ignoreWater, ignoreOxygen, ignoreFire, ignoreEnemies, false);
            return false;
        }

        if (TryGetCachedHullSafety(controller, hull, out BotAiState? state, out float cached))
        {
            __result = cached;
            return false;
        }
        if (state == null) { return true; }

        float safety = CallCalculateHullSafetyStatic(null, hull, visibleHulls, character, ignoreWater, ignoreOxygen, ignoreFire, ignoreEnemies, false);
        StoreCachedHullSafety(state, hull, safety);
        __result = safety;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ComputeHorizontalDoorBits(Hull hull)
    {
        uint bits = 0u;
        List<Gap> gaps = hull.ConnectedGaps;
        int count = Math.Min(gaps.Count, 32);
        for (int i = 0; i < count; i++)
        {
            Door? door = gaps[i].ConnectedDoor;
            if (door != null && door.IsHorizontal && (door.IsOpen || door.IsBroken))
            {
                bits |= 1u << i;
            }
        }
        return bits;
    }

    private static bool Pre_HumanAI_CheckCrouching(HumanAIController __instance, float deltaTime, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastCheckCrouching) { return true; }

        ref float crouchRaycastTimer = ref HumanAICrouchRaycastTimer(__instance);
        crouchRaycastTimer -= deltaTime;
        if (crouchRaycastTimer > 0.0f) { return false; }

        crouchRaycastTimer = CrouchRaycastInterval;

        Character character = __instance.Character;
        AnimController animController = character.AnimController;
        Vector2 startPos = character.SimPosition;
        startPos.X += MathHelper.Clamp(animController.TargetMovement.X, -1.0f, 1.0f);

        if (!animController.TryGetCollider(0, out PhysicsBody mainCollider))
        {
            mainCollider = animController.Collider;
        }

        ref bool shouldCrouch = ref HumanAIShouldCrouch(__instance);
        float margin = shouldCrouch ? 0.2f : 0.1f;
        float minCeilingDist = mainCollider.Height / 2.0f + mainCollider.Radius + margin;

        Submarine? sub = character.Submarine;
        Hull? hull = character.CurrentHull;
        BotAiState? state = (sub != null && hull != null) ? GetOrCreateBotState(__instance) : null;
        if (state != null)
        {
            uint doorBits = ComputeHorizontalDoorBits(hull!);
            int gapCount = hull!.ConnectedGaps.Count;
            if (state.HasCrouchCache
                && state.LastCrouchSub == sub
                && state.LastCrouchHull == hull
                && state.LastCrouchGapCount == gapCount
                && state.LastCrouchDoorBits == doorBits
                && state.LastCrouchResult == shouldCrouch
                && Math.Abs(minCeilingDist - state.LastCrouchCeilingDist) <= 0.001f
                && Vector2.DistanceSquared(startPos, state.LastCrouchStartPos) <= 0.0025f)
            {
                FastCrouchCacheHits++;
                return false;
            }

            bool crouchResult = Submarine.PickBody(startPos, startPos + Vector2.UnitY * minCeilingDist, null, Physics.CollisionWall, customPredicate: checkCrouchPredicate) != null;
            shouldCrouch = crouchResult;
            state.HasCrouchCache = true;
            state.LastCrouchStartPos = startPos;
            state.LastCrouchCeilingDist = minCeilingDist;
            state.LastCrouchHull = hull;
            state.LastCrouchSub = sub;
            state.LastCrouchDoorBits = doorBits;
            state.LastCrouchGapCount = gapCount;
            state.LastCrouchResult = crouchResult;
            return false;
        }

        shouldCrouch = Submarine.PickBody(startPos, startPos + Vector2.UnitY * minCeilingDist, null, Physics.CollisionWall, customPredicate: checkCrouchPredicate) != null;
        return false;
    }

    private static bool HullHasOpenOuterLeak(Hull hull)
    {
        List<Gap> gaps = hull.ConnectedGaps;
        for (int i = 0; i < gaps.Count; i++)
        {
            Gap gap = gaps[i];
            if (!gap.IsRoomToRoom && gap.Open > 0.55f)
            {
                return true;
            }
        }
        return false;
    }

    private static bool NeedsDivingGearFast(HumanAIController ai, Hull? hull, out bool needsSuit, AIObjectiveManager? objectiveManager = null)
    {
        needsSuit = false;
        Character character = ai.Character;
        bool needsAir = character.NeedsAir && character.CharacterHealth.OxygenLowResistance < 1.0f;
        bool hasOpenOuterLeak = false;
        if (hull != null)
        {
            IEnumerable<Hull> connectedHulls = hull.GetConnectedHulls(includingThis: true, searchDepth: 5, ignoreClosedGaps: true);
            if (connectedHulls is HashSet<Hull> connectedSet)
            {
                foreach (Hull connectedHull in connectedSet)
                {
                    if (HullHasOpenOuterLeak(connectedHull))
                    {
                        hasOpenOuterLeak = true;
                        break;
                    }
                }
            }
            else
            {
                foreach (Hull connectedHull in connectedHulls)
                {
                    if (HullHasOpenOuterLeak(connectedHull))
                    {
                        hasOpenOuterLeak = true;
                        break;
                    }
                }
            }
        }

        if (hull == null || hull.WaterPercentage > 90.0f || hull.LethalPressure > 0.0f || hasOpenOuterLeak)
        {
            if (!character.IsImmuneToPressure)
            {
                needsSuit = hull == null
                    || hull.LethalPressure > 0.0f
                    || hasOpenOuterLeak
                    || (objectiveManager?.CurrentOrder is AIObjectiveOperateItem operateItem && operateItem.GetTarget()?.Item.CurrentHull == hull);
            }
            return needsAir || needsSuit;
        }

        if (hull.WaterPercentage > 60.0f || (hull.IsWetRoom && hull.WaterPercentage > 10.0f) || hull.OxygenPercentage < HumanAIController.HULL_LOW_OXYGEN_PERCENTAGE + 1.0f)
        {
            return needsAir;
        }
        return false;
    }

    private static bool Pre_HumanAI_NeedsDivingGear(
        HumanAIController __instance,
        Hull? hull,
        ref bool needsSuit,
        AIObjectiveManager? objectiveManager,
        ref bool __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastNeedsDivingGear) { return true; }

        __result = NeedsDivingGearFast(__instance, hull, out needsSuit, objectiveManager);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsDuplicateInEarlierSlot(Inventory.ItemSlot[] slots, int currentSlot, Item item)
    {
        for (int s = 0; s < currentSlot; s++)
        {
            List<Item> prevItems = ItemSlotItems(slots[s]);
            for (int k = 0; k < prevItems.Count; k++)
            {
                if (prevItems[k] == item) { return true; }
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool InventoryHasMatchingContainedTag(ItemInventory inv, int? suitableSlot, Identifier containedTag, float conditionPercentage)
    {
        Inventory.ItemSlot[] ownSlots = InventorySlots(inv);
        int cap = Math.Min(inv.Capacity, ownSlots.Length);
        if (!suitableSlot.HasValue)
        {
            for (int s = 0; s < cap; s++)
            {
                List<Item> subItems = ItemSlotItems(ownSlots[s]);
                for (int k = 0; k < subItems.Count; k++)
                {
                    Item subItem = subItems[k];
                    if (subItem != null && subItem.HasTag(containedTag) && subItem.ConditionPercentage > conditionPercentage)
                    {
                        return true;
                    }
                }
            }
            return false;
        }
        int slotIdx = suitableSlot.Value;
        if ((uint)slotIdx >= (uint)cap) { return false; }
        List<Item> slotItems = ItemSlotItems(ownSlots[slotIdx]);
        for (int k = 0; k < slotItems.Count; k++)
        {
            Item subItem = slotItems[k];
            if (subItem != null && subItem.HasTag(containedTag) && subItem.ConditionPercentage > conditionPercentage)
            {
                return true;
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CheckFirstMatchingContainedTag(List<Item> matchingItems, Identifier containedTag, float conditionPercentage)
    {
        for (int i = 0; i < matchingItems.Count; i++)
        {
            Item? item = matchingItems[i];
            if (item == null) { continue; }
            if (containedTag.IsEmpty || item.OwnInventory == null)
            {
                return true;
            }
            ItemContainer? container = item.GetComponent<ItemContainer>();
            if (container == null) { return false; }
            int? suitableSlot = container.FindSuitableSubContainerIndex(containedTag);
            List<ItemComponent> comps = item.Components;
            for (int c = 0; c < comps.Count; c++)
            {
                if (comps[c] is ItemContainer ic && ic.Inventory is { } inv &&
                    InventoryHasMatchingContainedTag(inv, suitableSlot, containedTag, conditionPercentage))
                {
                    return true;
                }
            }
            return false;
        }
        return false;
    }

    private static void ScanInventoryItemsFast(
        Inventory inv,
        bool checkDupes,
        Identifier tagOrIdentifier,
        float conditionPercentage,
        bool recursive,
        Func<Item, bool>? predicate,
        List<Item> dest)
    {
        Inventory.ItemSlot[] slots = InventorySlots(inv);
        int cap = Math.Min(inv.Capacity, slots.Length);
        for (int i = 0; i < cap; i++)
        {
            List<Item> slotItems = ItemSlotItems(slots[i]);
            for (int j = 0; j < slotItems.Count; j++)
            {
                Item item = slotItems[j];
                if (item == null) { continue; }
                if (checkDupes && IsDuplicateInEarlierSlot(slots, i, item)) { continue; }

                if ((item.Prefab.Identifier == tagOrIdentifier || item.HasTag(tagOrIdentifier))
                    && item.ConditionPercentage >= conditionPercentage
                    && (predicate == null || predicate(item)))
                {
                    dest.Add(item);
                }
                if (recursive && item.OwnInventory != null)
                {
                    ScanInventoryItemsFast(item.OwnInventory, checkDupes: false, tagOrIdentifier, conditionPercentage, recursive: true, predicate, dest);
                }
            }
        }
    }

    private static bool Pre_HumanAI_HasDivingSuit(
        Character? character,
        ref Item? suit,
        float conditionPercentage,
        bool requireOxygenTank,
        bool requireSuitablePressureProtection,
        ref bool __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastHasDivingSuit) { return true; }

        List<Item> matchingItems = HumanAIMatchingItems(null);
        matchingItems.Clear();
        suit = null;

        CharacterInventory? inv = character?.Inventory;
        if (inv == null)
        {
            __result = false;
            return false;
        }

        const InvSlotType suitMask = InvSlotType.OuterClothes | InvSlotType.InnerClothes;
        Inventory.ItemSlot[] slots = InventorySlots(inv);
        InvSlotType[] slotTypes = inv.SlotTypes;
        int cap = Math.Min(inv.Capacity, Math.Min(slots.Length, slotTypes.Length));

        for (int i = 0; i < cap; i++)
        {
            InvSlotType st = slotTypes[i];
            if ((suitMask & st) != st) { continue; }
            List<Item> slotItems = ItemSlotItems(slots[i]);
            if (slotItems.Count == 0) { continue; }
            Item item = slotItems[0];
            if (item == null) { continue; }
            if (matchingItems.Count > 0 && matchingItems.Contains(item)) { continue; }

            if ((item.Prefab.Identifier == Tags.HeavyDivingGear || item.HasTag(Tags.HeavyDivingGear))
                && item.ConditionPercentage >= conditionPercentage
                && (!requireSuitablePressureProtection || AIObjectiveFindDivingGear.IsSuitablePressureProtection(item, Tags.HeavyDivingGear, character!)))
            {
                matchingItems.Add(item);
            }
        }

        bool hasSuit = matchingItems.Count > 0
            && CheckFirstMatchingContainedTag(matchingItems, requireOxygenTank ? Tags.OxygenSource : Identifier.Empty, conditionPercentage);
        suit = hasSuit ? matchingItems[0] : null;
        __result = hasSuit;
        return false;
    }

    private static bool Pre_HumanAI_HasItem(
        Character? character,
        Identifier tagOrIdentifier,
        ref IEnumerable<Item> items,
        Identifier containedTag,
        float conditionPercentage,
        bool requireEquipped,
        bool recursive,
        Func<Item, bool>? predicate,
        ref bool __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastHasItem) { return true; }

        List<Item> matchingItems = HumanAIMatchingItems(null);
        matchingItems.Clear();
        items = matchingItems;

        CharacterInventory? inv = character?.Inventory;
        if (inv == null)
        {
            __result = false;
            return false;
        }

        if (requireEquipped)
        {
            Inventory.ItemSlot[] slots = InventorySlots(inv);
            InvSlotType[] slotTypes = inv.SlotTypes;
            int cap = Math.Min(inv.Capacity, Math.Min(slots.Length, slotTypes.Length));
            for (int i = 0; i < cap; i++)
            {
                if (slotTypes[i] == InvSlotType.Any) { continue; }
                List<Item> slotItems = ItemSlotItems(slots[i]);
                if (slotItems.Count == 0) { continue; }
                Item item = slotItems[0];
                if (item == null) { continue; }
                if (matchingItems.Count > 0 && matchingItems.Contains(item)) { continue; }

                if ((item.Prefab.Identifier == tagOrIdentifier || item.HasTag(tagOrIdentifier))
                    && item.ConditionPercentage >= conditionPercentage
                    && (predicate == null || predicate(item)))
                {
                    matchingItems.Add(item);
                }
            }
        }
        else
        {
            ScanInventoryItemsFast(inv, checkDupes: true, tagOrIdentifier, conditionPercentage, recursive, predicate, matchingItems);
        }

        __result = matchingItems.Count > 0 && CheckFirstMatchingContainedTag(matchingItems, containedTag, conditionPercentage);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Item? FindEquippedItemByTagFast(CharacterInventory? inv, Identifier tag)
    {
        if (inv == null || tag.IsEmpty) { return null; }
        Inventory.ItemSlot[] slots = InventorySlots(inv);
        InvSlotType[] slotTypes = inv.SlotTypes;
        int cap = Math.Min(inv.Capacity, Math.Min(slots.Length, slotTypes.Length));
        for (int i = 0; i < cap; i++)
        {
            if (slotTypes[i] == InvSlotType.Any) { continue; }
            List<Item> slotItems = ItemSlotItems(slots[i]);
            if (slotItems.Count > 0 && slotItems[0] != null && slotItems[0].HasTag(tag))
            {
                return slotItems[0];
            }
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Item? GetItemInLimbSlotFast(CharacterInventory inv, InvSlotType limbSlot)
    {
        Inventory.ItemSlot[] slots = InventorySlots(inv);
        InvSlotType[] slotTypes = inv.SlotTypes;
        int cap = Math.Min(inv.Capacity, Math.Min(slots.Length, slotTypes.Length));
        for (int i = 0; i < cap; i++)
        {
            if (slotTypes[i] == limbSlot)
            {
                List<Item> slotItems = ItemSlotItems(slots[i]);
                return slotItems.Count > 0 ? slotItems[0] : null;
            }
        }
        return null;
    }

    private static bool HasKeepDivingGearOnRecursive(AIObjective obj)
    {
        if (obj.KeepDivingGearOn) { return true; }
        List<AIObjective> subs = ObjectiveSubObjectives(obj);
        for (int i = 0; i < subs.Count; i++)
        {
            if (HasKeepDivingGearOnRecursive(subs[i])) { return true; }
        }
        return false;
    }

    private static bool NeedsDivingGearOnPathFast(HumanAIController ai, AIObjectiveGoTo gotoObjective)
    {
        IndoorsSteeringManager? pathSteering = ai.PathSteering;
        bool insideSteering = ai.SteeringManager == pathSteering && pathSteering?.CurrentPath != null && !pathSteering.IsPathDirty;
        Hull? targetHull = gotoObjective.GetTargetHull();
        if (gotoObjective.Target != null && targetHull == null && !ai.Character.IsImmuneToPressure)
        {
            return true;
        }
        if (NeedsDivingGearFast(ai, targetHull, out _))
        {
            return true;
        }
        if (insideSteering)
        {
            SteeringPath path = pathSteering!.CurrentPath!;
            if (path.HasOutdoorsNodes && !ai.Character.IsImmuneToPressure)
            {
                return true;
            }
            List<WayPoint> nodes = path.Nodes;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (NeedsDivingGearFast(ai, nodes[i].CurrentHull, out _))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool CheckGoToDivingGearRecursive(
        HumanAIController ai,
        AIObjective obj,
        ref bool removeDivingSuit,
        ref bool takeMaskOff,
        ref bool removeSuit,
        ref bool removeMask)
    {
        if (obj is AIObjectiveGoTo gotoObjective)
        {
            if (NeedsDivingGearOnPathFast(ai, gotoObjective))
            {
                removeDivingSuit = false;
                takeMaskOff = false;
                return true;
            }
            if (gotoObjective.Mimic)
            {
                bool targetHasDivingGear = HumanAIController.HasDivingGear(gotoObjective.Target as Character, requireOxygenTank: false);
                if (!removeSuit)
                {
                    removeDivingSuit = !targetHasDivingGear;
                    if (removeDivingSuit) { removeSuit = true; }
                }
                if (!removeMask)
                {
                    takeMaskOff = !targetHasDivingGear;
                    if (takeMaskOff) { removeMask = true; }
                }
            }
        }

        List<AIObjective> subs = ObjectiveSubObjectives(obj);
        for (int i = 0; i < subs.Count; i++)
        {
            if (CheckGoToDivingGearRecursive(ai, subs[i], ref removeDivingSuit, ref takeMaskOff, ref removeSuit, ref removeMask))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryStoreOrDropUnequippedItem(
        HumanAIController ai,
        Character character,
        AIObjectiveManager objectiveManager,
        AIObjective currentObjective,
        Item item,
        int searchState,
        ref int state,
        bool isDivingGear,
        bool dropIfFails = true)
    {
        setFindItemState!(ai, searchState);
        state = searchState;
        if (!ai.FindSuitableContainer(item, out Item targetContainer))
        {
            return false;
        }

        setFindItemState!(ai, findItemStateNone);
        state = findItemStateNone;
        HumanAIItemIndex(ai) = 0;

        if (targetContainer != null)
        {
            var moveItemObjective = new AIObjectiveMoveItem(character, item, objectiveManager, targetContainer: targetContainer.GetComponent<ItemContainer>())
            {
                DropIfFails = dropIfFails,
            };
            moveItemObjective.Abandoned += () =>
            {
                ai.ReequipUnequipped();
                ai.IgnoredItems.Add(targetContainer);
            };
            if (isDivingGear)
            {
                moveItemObjective.Completed += ai.ReequipUnequipped;
            }
            currentObjective.AddSubObjective(moveItemObjective, addFirst: true);
            if (isDivingGear)
            {
                ai.HandleRelocation(item, includeOwnOutpost: true);
            }
            return true;
        }

        item.Drop(character);
        ai.HandleRelocation(item, includeOwnOutpost: isDivingGear);
        if (isDivingGear)
        {
            ai.ReequipUnequipped();
        }
        return false;
    }

    private static bool TryUnequipHeldItemFast(
        HumanAIController ai,
        Character character,
        AIObjectiveManager objectiveManager,
        AIObjective currentObjective,
        Item item,
        ref int state)
    {
        if (!item.IsInteractable(character) || !item.CanBeUnheld) { return false; }
        if (!item.UnequipAutomatically) { return false; }
        if (currentObjective is AIObjectiveOperateItem operateItem
            && (operateItem.OperateTarget == item || operateItem.Component?.Item == item))
        {
            return false;
        }
        if (character.TryPutItemInAnySlot(item)) { return false; }
        if (character.TryPutItemInBag(item)) { return false; }
        if (item.HasTag(Tags.Weapon)) { return false; }

        return TryStoreOrDropUnequippedItem(
            ai,
            character,
            objectiveManager,
            currentObjective,
            item,
            findItemStateOtherItem,
            ref state,
            isDivingGear: false);
    }

    private static bool Pre_HumanAI_UnequipUnnecessaryItems(HumanAIController __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastUnequip) { return true; }

        FastUnequipCalls++;

        Character character = __instance.Character;
        if (character.BothHandsDisabled) { return false; }
        AIObjectiveManager objectiveManager = __instance.ObjectiveManager;
        AIObjective? currentObjective = objectiveManager.CurrentObjective;
        if (currentObjective == null) { return false; }
        Hull? currentHull = character.CurrentHull;
        if (currentHull == null) { return false; }

        bool shouldActOnSuffocation = character.IsLowInOxygen
            && !character.AnimController.HeadInWater
            && HumanAIController.HasDivingSuit(character, requireOxygenTank: false)
            && !HumanAIController.HasItem(character, Tags.OxygenSource, out _, conditionPercentage: 1.0f);

        bool isCarrying = HasActiveObjectiveFast<AIObjectiveContainItem>(objectiveManager)
            || HasActiveObjectiveFast<AIObjectiveMoveItem>(objectiveManager);

        int state = getFindItemState!(__instance);

        if (isCarrying)
        {
            if (state != findItemStateOtherItem)
            {
                AIObjectiveMoveItem? moveItemObjective = GetLastActiveObjectiveFast<AIObjectiveMoveItem>(objectiveManager);
                if (moveItemObjective is { TargetItem: not null }
                    && moveItemObjective.TargetItem.HasTag(Tags.HeavyDivingGear)
                    && objectiveManager.GetActiveObjective() is AIObjectiveGoTo gotoObjective
                    && NeedsDivingGearOnPathFast(__instance, gotoObjective))
                {
                    gotoObjective.Abandon = true;
                }
            }
            if (!shouldActOnSuffocation)
            {
                return false;
            }
        }

        if (shouldActOnSuffocation || state != findItemStateOtherItem)
        {
            bool needsGear = NeedsDivingGearFast(__instance, currentHull, out _);
            if (!needsGear || shouldActOnSuffocation)
            {
                bool isCurrentObjectiveFindSafety = currentObjective is AIObjectiveFindSafety;
                bool keepOrderGear = false;
                List<Order> orders = objectiveManager.CurrentOrders;
                for (int i = 0; i < orders.Count; i++)
                {
                    if (orders[i].Objective.KeepDivingGearOnAlsoWhenInactive)
                    {
                        keepOrderGear = true;
                        break;
                    }
                }

                bool shouldKeepTheGearOn =
                    isCurrentObjectiveFindSafety
                    || character.AnimController.InWater
                    || character.AnimController.HeadInWater
                    || character.IsClimbing
                    || character.Submarine == null
                    || character.Submarine.Info.HasTag(SubmarineTag.Shuttle)
                    || (!Character.IsOnFriendlyTeam(character.TeamID, character.Submarine.TeamID) && !character.IsEscorted)
                    || keepOrderGear
                    || HasKeepDivingGearOnRecursive(currentObjective)
                    || currentHull.OxygenPercentage < HumanAIController.HULL_LOW_OXYGEN_PERCENTAGE + 10.0f
                    || currentHull.IsWetRoom;

                bool isOrderedToWait = character.IsOnPlayerTeam && objectiveManager.CurrentOrder is AIObjectiveGoTo { IsWaitOrder: true };
                bool removeDivingSuit = !shouldKeepTheGearOn && !isOrderedToWait;
                if (shouldActOnSuffocation && currentHull.Oxygen > 0.0f && (!isCurrentObjectiveFindSafety || character.OxygenAvailable < 1.0f))
                {
                    shouldKeepTheGearOn = false;
                    removeDivingSuit = true;
                }

                bool takeMaskOff = !shouldKeepTheGearOn;
                if (!shouldKeepTheGearOn && !shouldActOnSuffocation)
                {
                    if (currentObjective is AIObjectiveIdle)
                    {
                        removeDivingSuit = true;
                        takeMaskOff = true;
                    }
                    else
                    {
                        bool removeSuit = false;
                        bool removeMask = false;
                        CheckGoToDivingGearRecursive(__instance, currentObjective, ref removeDivingSuit, ref takeMaskOff, ref removeSuit, ref removeMask);
                    }
                }

                if (removeDivingSuit)
                {
                    Item? divingSuit = FindEquippedItemByTagFast(character.Inventory, Tags.HeavyDivingGear);
                    if (divingSuit != null && !divingSuit.HasTag(Tags.DivingGearWearableIndoors) && divingSuit.IsInteractable(character))
                    {
                        if (shouldActOnSuffocation || character.Submarine == null || !character.IsAllowedToInteractWithItemsOnSub(character.Submarine) || objectiveManager.GetCurrentPriority() >= AIObjectiveManager.RunPriority)
                        {
                            divingSuit.Drop(character);
                            __instance.HandleRelocation(divingSuit, includeOwnOutpost: true);
                            __instance.ReequipUnequipped();
                        }
                        else if (state == findItemStateNone || state == findItemStateDivingSuit)
                        {
                            if (TryStoreOrDropUnequippedItem(__instance, character, objectiveManager, currentObjective, divingSuit, findItemStateDivingSuit, ref state, isDivingGear: true, dropIfFails: false))
                            {
                                return false;
                            }
                        }
                    }
                }

                if (takeMaskOff)
                {
                    Item? mask = FindEquippedItemByTagFast(character.Inventory, Tags.LightDivingGear);
                    if (mask != null)
                    {
                        if (!mask.AllowedSlots.Contains(InvSlotType.Any) || !character.Inventory.TryPutItem(mask, character, CharacterInventory.AnySlot))
                        {
                            if (character.Submarine == null || !character.IsAllowedToInteractWithItemsOnSub(character.Submarine) || objectiveManager.GetCurrentPriority() >= AIObjectiveManager.RunPriority)
                            {
                                mask.Drop(character);
                                __instance.HandleRelocation(mask, includeOwnOutpost: true);
                                __instance.ReequipUnequipped();
                            }
                            else if (state == findItemStateNone || state == findItemStateDivingMask)
                            {
                                if (TryStoreOrDropUnequippedItem(__instance, character, objectiveManager, currentObjective, mask, findItemStateDivingMask, ref state, isDivingGear: true))
                                {
                                    return false;
                                }
                            }
                        }
                        else
                        {
                            __instance.ReequipUnequipped();
                        }
                    }
                }
            }
        }

        if (isCarrying) { return false; }
        if (!currentObjective.AllowAutomaticItemUnequipping || !objectiveManager.GetActiveObjective().AllowAutomaticItemUnequipping) { return false; }

        if (character.Submarine != null
            && character.IsAllowedToInteractWithItemsOnSub(character.Submarine)
            && (state == findItemStateNone || state == findItemStateOtherItem))
        {
            CharacterInventory? inv = character.Inventory;
            if (inv != null)
            {
                Item? rightItem = GetItemInLimbSlotFast(inv, InvSlotType.RightHand);
                Item? leftItem = GetItemInLimbSlotFast(inv, InvSlotType.LeftHand);
                if (rightItem != null && TryUnequipHeldItemFast(__instance, character, objectiveManager, currentObjective, rightItem, ref state))
                {
                    return false;
                }
                if (leftItem != null && leftItem != rightItem && TryUnequipHeldItemFast(__instance, character, objectiveManager, currentObjective, leftItem, ref state))
                {
                    return false;
                }
            }
        }

        return false;
    }

    private static void CollectVisibleLinkedHulls(
        Character character,
        Vector2 worldPos,
        Hull source,
        HashSet<Hull> adjSet,
        HashSet<Hull> tempList)
    {
        const float halfMaxDistSqr = 500.0f * 500.0f;
        const float maxDistSqr = 1000.0f * 1000.0f;

        List<MapEntity> linked = source.linkedTo;
        for (int i = 0; i < linked.Count; i++)
        {
            if (linked[i] is not Hull h || tempList.Contains(h) || adjSet.Contains(h)) { continue; }
            if (Vector2.DistanceSquared(h.WorldPosition, worldPos) >= maxDistSqr) { continue; }

            bool gapVisible = false;
            List<Gap> gaps = h.ConnectedGaps;
            for (int j = 0; j < gaps.Count; j++)
            {
                Gap g = gaps[j];
                if (g.Open > 0.9f
                    && Vector2.DistanceSquared(g.WorldPosition, worldPos) < halfMaxDistSqr
                    && character.CanSeeTarget(g))
                {
                    gapVisible = true;
                    break;
                }
            }

            if (gapVisible)
            {
                tempList.Add(h);
                CollectVisibleLinkedHulls(character, worldPos, h, adjSet, tempList);
            }
        }
    }

    private static bool Pre_Character_GetVisibleHulls(Character __instance, ref List<Hull> __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastVisibleHulls) { return true; }

        FastVisibleHullsCalls++;

        List<Hull> visibleHulls = CharVisibleHulls(__instance);
        HashSet<Hull> tempList = CharTempList(__instance);
        visibleHulls.Clear();
        tempList.Clear();

        Hull? currentHull = __instance.CurrentHull;
        if (currentHull != null)
        {
            visibleHulls.Add(currentHull);
            IEnumerable<Hull> adjacentEnum = currentHull.GetConnectedHulls(includingThis: true, searchDepth: 1);
            if (adjacentEnum is HashSet<Hull> adjSet)
            {
                Vector2 worldPos = __instance.WorldPosition;
                const float halfMaxDistSqr = 500.0f * 500.0f;
                const float maxDistSqr = 1000.0f * 1000.0f;

                foreach (Hull hull in adjSet)
                {
                    if (Vector2.DistanceSquared(hull.WorldPosition, worldPos) >= maxDistSqr) { continue; }
                    List<Gap> gaps = hull.ConnectedGaps;
                    for (int i = 0; i < gaps.Count; i++)
                    {
                        Gap g = gaps[i];
                        if (g.Open > 0.9f
                            && Vector2.DistanceSquared(g.WorldPosition, worldPos) < halfMaxDistSqr
                            && g.linkedTo.Contains(currentHull))
                        {
                            visibleHulls.Add(hull);
                            break;
                        }
                    }
                }

                if (currentHull.linkedTo.Count > 0)
                {
                    CollectVisibleLinkedHulls(__instance, worldPos, currentHull, adjSet, tempList);
                    foreach (Hull h in tempList)
                    {
                        visibleHulls.Add(h);
                    }
                }
            }
            else
            {
                return true;
            }
        }

        __result = visibleHulls;
        return false;
    }
#endif
}
