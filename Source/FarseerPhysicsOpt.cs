using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Barotrauma;
using FarseerPhysics;
using FarseerPhysics.Collision;
using FarseerPhysics.Collision.Shapes;
using FarseerPhysics.Common;
using FarseerPhysics.Controllers;
using FarseerPhysics.Dynamics;
using FarseerPhysics.Dynamics.Contacts;
using FarseerPhysics.Dynamics.Joints;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class FarseerPhysicsOpt : ITurboModule
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int BodyListVersion(List<Body> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_invocationList")]
    private static extern ref object? MulticastInvocationList(MulticastDelegate d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_invocationCount")]
    private static extern ref nint MulticastInvocationCount(MulticastDelegate d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_stepComplete")]
    private static extern ref bool WorldStepComplete(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_invDt0")]
    private static extern ref float WorldInvDt0(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_stack")]
    private static extern ref Body[] WorldStack(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_input")]
    private static extern ref TOIInput WorldToiInput(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_watch")]
    private static extern ref Stopwatch WorldWatch(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_worldHasNewFixture")]
    private static extern ref bool WorldHasNewFixture(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<IsLocked>k__BackingField")]
    private static extern ref bool WorldIsLocked(World w);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<UpdateTime>k__BackingField")]
    private static extern ref TimeSpan WorldUpdateTime(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<ContinuousPhysicsTime>k__BackingField")]
    private static extern ref TimeSpan WorldContinuousPhysicsTime(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<ControllersUpdateTime>k__BackingField")]
    private static extern ref TimeSpan WorldControllersUpdateTime(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<AddRemoveTime>k__BackingField")]
    private static extern ref TimeSpan WorldAddRemoveTime(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<NewContactsTime>k__BackingField")]
    private static extern ref TimeSpan WorldNewContactsTime(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<ContactsUpdateTime>k__BackingField")]
    private static extern ref TimeSpan WorldContactsUpdateTime(World w);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<SolveUpdateTime>k__BackingField")]
    private static extern ref TimeSpan WorldSolveUpdateTime(World w);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_bodyType")]
    private static extern ref BodyType BodyTypeField(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sleepingAllowed")]
    private static extern ref bool BodySleepingAllowedField(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_awake")]
    private static extern ref bool BodyAwakeField(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_enabled")]
    private static extern ref bool BodyEnabledField(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_angularVelocity")]
    private static extern ref float BodyAngularVelocity(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_linearVelocity")]
    private static extern ref Vector2 BodyLinearVelocity(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_force")]
    private static extern ref Vector2 BodyForce(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_invI")]
    private static extern ref float BodyInvI(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_invMass")]
    private static extern ref float BodyInvMass(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sleepTime")]
    private static extern ref float BodySleepTime(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sweep")]
    private static extern ref Sweep BodySweep(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_torque")]
    private static extern ref float BodyTorque(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_world")]
    private static extern ref World? BodyWorldField(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_xf")]
    private static extern ref Transform BodyXf(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_island")]
    private static extern ref bool BodyIsland(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "onCollisionEventHandler")]
    private static extern ref OnCollisionEventHandler? BodyOnCollision(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "onSeparationEventHandler")]
    private static extern ref OnSeparationEventHandler? BodyOnSeparation(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SynchronizeTransform")]
    private static extern void CallBodySyncTransform(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SynchronizeFixtures")]
    private static extern void CallBodySyncFixtures(Body b);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ShouldCollide")]
    private static extern bool CallBodyShouldCollide(Body b, Body other);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Advance")]
    private static extern void CallBodyAdvance(Body b, float alpha);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Destroy")]
    private static extern void CallContactManagerDestroy(ContactManager cm, Contact c);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Collide")]
    private static extern void CallContactManagerCollide(ContactManager cm);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "FindNewContacts")]
    private static extern void CallContactManagerFindNewContacts(ContactManager cm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<IslandFlag>k__BackingField")]
    private static extern ref bool ContactIslandFlag(Contact c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<TOIFlag>k__BackingField")]
    private static extern ref bool ContactToiFlag(Contact c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<FilterFlag>k__BackingField")]
    private static extern ref bool ContactFilterFlag(Contact c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_toiCount")]
    private static extern ref int ContactToiCount(Contact c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_toi")]
    private static extern ref float ContactToi(Contact c);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Update")]
    private static extern void CallContactUpdate(Contact c, ContactManager cm);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Evaluate")]
    private static extern void CallContactEvaluate(Contact c, ref Manifold manifold, ref Transform xfA, ref Transform xfB);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_isSensor")]
    private static extern ref bool FixtureIsSensorField(Fixture f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_collisionGroup")]
    private static extern ref short FixtureCollisionGroupField(Fixture f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_collidesWith")]
    private static extern ref Category FixtureCollidesWithField(Fixture f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_collisionCategories")]
    private static extern ref Category FixtureCollisionCategoriesField(Fixture f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "IslandFlag")]
    private static extern ref bool JointIslandFlag(Joint j);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InitVelocityConstraints")]
    private static extern void CallJointInitVelocityConstraints(Joint j, ref SolverData data);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SolveVelocityConstraints")]
    private static extern void CallJointSolveVelocityConstraints(Joint j, ref SolverData data);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SolvePositionConstraints")]
    private static extern bool CallJointSolvePositionConstraints(Joint j, ref SolverData data);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Validate")]
    private static extern void CallJointValidate(Joint j, float invDt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_contactManager")]
    private static extern ref ContactManager IslandContactManager(Island island);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_contactSolver")]
    private static extern ref ContactSolver IslandContactSolver(Island island);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_contacts")]
    private static extern ref Contact[] IslandContacts(Island island);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_joints")]
    private static extern ref Joint[] IslandJoints(Island island);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SolveTOI")]
    private static extern void CallIslandSolveTOI(Island island, ref TimeStep subStep, int toiIndexA, int toiIndexB);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Report")]
    private static extern void CallIslandReport(Island island, ContactVelocityConstraint[] constraints);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_moveBuffer")]
    private static extern ref int[] BpMoveBuffer(DynamicTreeBroadPhase bp);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_moveCount")]
    private static extern ref int BpMoveCount(DynamicTreeBroadPhase bp);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_pairCount")]
    private static extern ref int BpPairCount(DynamicTreeBroadPhase bp);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_tree")]
    private static extern ref DynamicTree<FixtureProxy> BpTree(DynamicTreeBroadPhase bp);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "processedPairs")]
    private static extern ref HashSet<int> BpProcessedPairs(DynamicTreeBroadPhase bp);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Radius")]
    private static extern ref float DistanceProxyRadius(ref DistanceProxy proxy);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Vertices")]
    private static extern ref Vertices DistanceProxyVertices(ref DistanceProxy proxy);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_position")]
    private static extern ref Vector2 CircleShapePosition(CircleShape circle);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_vertices")]
    private static extern ref Vertices PolygonShapeVertices(PolygonShape poly);

    private delegate bool FastTestFatOverlapDelegate(DynamicTree<FixtureProxy> tree, int proxyIdA, int proxyIdB);
    private delegate void FastContainsOrMoveDelegate(DynamicTreeBroadPhase bp, DynamicTree<FixtureProxy> tree, int proxyId, ref AABB aabb, Vector2 displacement);
    private delegate int FastQueryMovedProxiesDelegate(DynamicTree<FixtureProxy> tree, int[] moveBuffer, int moveCount, ref int[] queryStack, ref int[] pairOut);

    private static FastTestFatOverlapDelegate? fastTestFatOverlap;
    private static FastContainsOrMoveDelegate? fastContainsOrMove;
    private static FastQueryMovedProxiesDelegate? fastQueryMovedProxies;

    private static readonly float LinTolSqr = Settings.LinearSleepTolerance * Settings.LinearSleepTolerance;
    private static readonly float AngTolSqr = Settings.AngularSleepTolerance * Settings.AngularSleepTolerance;

    private struct ContactEvalStamp
    {
        public Fixture? FixtureA;
        public Fixture? FixtureB;
        public int ChildIndexA;
        public int ChildIndexB;
        public Transform XfA;
        public Transform XfB;
        public bool IsSensor;
        public bool WasTouching;
        public int PointCount;
    }

    private sealed class WorldState
    {
        public readonly List<Body> EnabledNonStaticBodies = new(320);
        public readonly List<Body> DirtyDisabledForceBodies = new(16);
        public readonly List<Body> ToiTouchedStatics = new(16);
        public readonly Dictionary<Contact, ContactEvalStamp> ContactStamps = new(1024);
        public int BodyListVersion = int.MinValue;
        public bool NeedsRebuild = true;
        public bool FlagsDirty = true;
        public bool ToiFlagsDirty = true;
    }

    private static readonly ConditionalWeakTable<World, WorldState> worldStates = new();
    private static World? lastWorld;
    private static WorldState? lastWorldState;

    private static Vertices? scratchVertsA;
    private static Vertices? scratchVertsB;
    private static int[]? queryStackBuf;
    private static int[]? pairOutBuf;

    private static MethodInfo? trackedWorldStep;
    private static MethodInfo? trackedWorldSolve;
    private static MethodInfo? trackedWorldSolveTOI;
    private static MethodInfo? trackedWorldClearForces;
    private static MethodInfo? trackedCollide;
    private static MethodInfo? trackedFindNewContacts;
    private static MethodInfo? trackedUpdatePairs;
    private static MethodInfo? trackedIslandSolve;
    private static MethodInfo? trackedContactUpdate;
    private static MethodInfo? trackedBodySyncFixtures;
    private static MethodInfo? trackedTestOverlap;

    private static bool canFastWorldStep;
    private static bool canFastCollide;
    private static bool canFastContactUpdate;
    private static bool canFastIslandSolve;
    private static bool canFastSyncFixtures;
    private static bool canFastUpdatePairs;
    private static bool canFastTestOverlap;
    private static bool canFastClearForces;
    private static bool forceTrackingPatched;

    private static bool patched;
    private static int patchedCount;

    internal static long FastStepCalls;
    internal static long FastSolveCalls;
    internal static long FastToiCalls;
    internal static long FastCollideCalls;
    internal static long FastTestOverlapCalls;
    internal static long FastUpdatePairsCalls;
    internal static long FastSyncFixtureBodies;
    internal static long FastSyncSkippedUnmoved;
    internal static long FastCollideCacheHits;
    internal static long FastClearForcesCalls;
    internal static long WorldRebuilds;
    internal static long SleepingBodiesSkipped;
    internal static long FastToiAsleepSkips;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsBodyAwake(Body b) => BodyAwakeField(b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool HasZeroForceAndTorque(Body b)
    {
        Vector2 f = BodyForce(b);
        return f.X == 0.0f && f.Y == 0.0f && BodyTorque(b) == 0.0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SetBodyAsleepSilent(Body b)
    {
        BodyAwakeField(b) = false;
        BodySleepTime(b) = 0.0f;
        BodyLinearVelocity(b) = Vector2.Zero;
        BodyAngularVelocity(b) = 0.0f;
        BodyForce(b) = Vector2.Zero;
        BodyTorque(b) = 0.0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void WakeBodyIfAsleep(Body b)
    {
        if (!BodyAwakeField(b))
        {
            BodySleepTime(b) = 0.0f;
            BodyAwakeField(b) = true;
        }
    }

    public string Name => "FarseerPhysicsOpt";
    public int PatchedCount => patchedCount;

    private static bool HasOnlyKnownPatches(MethodBase? method)
    {
        if (method == null) { return false; }
        Patches? info = Harmony.GetPatchInfo(method);
        if (info == null) { return true; }
        if (info.Transpilers.Count > 0 || info.Finalizers.Count > 0) { return false; }
        for (int i = 0; i < info.Prefixes.Count; i++)
        {
            string owner = info.Prefixes[i].owner;
            if (!owner.StartsWith("BaroTurbo.", StringComparison.Ordinal) && owner != "LuaCsForBarotrauma.Events")
            {
                return false;
            }
        }
        for (int i = 0; i < info.Postfixes.Count; i++)
        {
            string owner = info.Postfixes[i].owner;
            if (!owner.StartsWith("BaroTurbo.", StringComparison.Ordinal) && owner != "LuaCsForBarotrauma.Events")
            {
                return false;
            }
        }
        return true;
    }

    private static void RefreshExternalPatchSafety()
    {
        canFastTestOverlap = HasOnlyKnownPatches(trackedTestOverlap);
        canFastContactUpdate = HasOnlyKnownPatches(trackedContactUpdate);
        canFastCollide = HasOnlyKnownPatches(trackedCollide);
        canFastIslandSolve = HasOnlyKnownPatches(trackedIslandSolve);
        canFastSyncFixtures = HasOnlyKnownPatches(trackedBodySyncFixtures);
        canFastUpdatePairs = HasOnlyKnownPatches(trackedUpdatePairs) && HasOnlyKnownPatches(trackedFindNewContacts);
        canFastClearForces = HasOnlyKnownPatches(trackedWorldClearForces);
        canFastWorldStep = HasOnlyKnownPatches(trackedWorldStep)
            && HasOnlyKnownPatches(trackedWorldSolve)
            && HasOnlyKnownPatches(trackedWorldSolveTOI);
    }

    private static void GrowIntArray(ref int[] arr)
    {
        int newLen = arr.Length < 256 ? 256 : arr.Length * 2;
        var next = new int[newLen];
        Array.Copy(arr, next, arr.Length);
        arr = next;
    }

    private static void InitDynamicTreeHelpers()
    {
        const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        Type treeType = typeof(DynamicTree<FixtureProxy>);
        FieldInfo fNodes = treeType.GetField("_nodes", AF)!;
        FieldInfo fRoot = treeType.GetField("_root", AF)!;
        Type nodeType = fNodes.FieldType.GetElementType()!;
        FieldInfo fNodeAABB = nodeType.GetField("AABB", AF)!;
        FieldInfo fNodeChild1 = nodeType.GetField("Child1", AF)!;
        FieldInfo fNodeChild2 = nodeType.GetField("Child2", AF)!;
        FieldInfo fNodeBody = nodeType.GetField("Body", AF)!;

        FieldInfo fBodyCollidesMatch = typeof(Body).GetField("<CollidesWithMatchesBetweenFixtures>k__BackingField", AF)!;
        FieldInfo fBodyCatsMatch = typeof(Body).GetField("<CollisionCategoriesMatchBetweenFixtures>k__BackingField", AF)!;
        FieldInfo fBodyCollidesWith = typeof(Body).GetField("_collidesWith", AF)!;
        FieldInfo fBodyCollisionCats = typeof(Body).GetField("_collisionCategories", AF)!;

        MethodInfo mTestOverlap = typeof(AABB).GetMethod(nameof(AABB.TestOverlap), new[] { typeof(AABB).MakeByRefType(), typeof(AABB).MakeByRefType() })!;
        MethodInfo mContains = typeof(AABB).GetMethod(nameof(AABB.Contains), new[] { typeof(AABB).MakeByRefType() })!;
        MethodInfo mMoveProxy = typeof(DynamicTreeBroadPhase).GetMethod(nameof(DynamicTreeBroadPhase.MoveProxy), new[] { typeof(int), typeof(AABB).MakeByRefType(), typeof(Vector2) })!;
        MethodInfo mGrowIntArray = typeof(FarseerPhysicsOpt).GetMethod(nameof(GrowIntArray), AF)!;

        {
            var dm = new DynamicMethod(
                "BaroTurbo_FastTestFatOverlap",
                typeof(bool),
                new[] { treeType, typeof(int), typeof(int) },
                typeof(FarseerPhysicsOpt).Module,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            LocalBuilder locNodes = il.DeclareLocal(fNodes.FieldType);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fNodes);
            il.Emit(OpCodes.Stloc, locNodes);

            il.Emit(OpCodes.Ldloc, locNodes);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldelema, nodeType);
            il.Emit(OpCodes.Ldflda, fNodeAABB);

            il.Emit(OpCodes.Ldloc, locNodes);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldelema, nodeType);
            il.Emit(OpCodes.Ldflda, fNodeAABB);

            il.Emit(OpCodes.Call, mTestOverlap);
            il.Emit(OpCodes.Ret);

            fastTestFatOverlap = (FastTestFatOverlapDelegate)dm.CreateDelegate(typeof(FastTestFatOverlapDelegate));
        }

        {
            var dm = new DynamicMethod(
                "BaroTurbo_FastContainsOrMoveProxy",
                typeof(void),
                new[] { typeof(DynamicTreeBroadPhase), treeType, typeof(int), typeof(AABB).MakeByRefType(), typeof(Vector2) },
                typeof(FarseerPhysicsOpt).Module,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            Label lblDone = il.DefineLabel();

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, fNodes);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldelema, nodeType);
            il.Emit(OpCodes.Ldflda, fNodeAABB);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Call, mContains);
            il.Emit(OpCodes.Brtrue_S, lblDone);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg_S, (byte)4);
            il.Emit(OpCodes.Callvirt, mMoveProxy);

            il.MarkLabel(lblDone);
            il.Emit(OpCodes.Ret);

            fastContainsOrMove = (FastContainsOrMoveDelegate)dm.CreateDelegate(typeof(FastContainsOrMoveDelegate));
        }

        {
            var dm = new DynamicMethod(
                "BaroTurbo_FastQueryMovedProxies",
                typeof(int),
                new[] { treeType, typeof(int[]), typeof(int), typeof(int[]).MakeByRefType(), typeof(int[]).MakeByRefType() },
                typeof(FarseerPhysicsOpt).Module,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();

            LocalBuilder locNodes = il.DeclareLocal(fNodes.FieldType);
            LocalBuilder locRoot = il.DeclareLocal(typeof(int));
            LocalBuilder locStack = il.DeclareLocal(typeof(int[]));
            LocalBuilder locPairs = il.DeclareLocal(typeof(int[]));
            LocalBuilder locPairCount = il.DeclareLocal(typeof(int));
            LocalBuilder locJ = il.DeclareLocal(typeof(int));
            LocalBuilder locQueryId = il.DeclareLocal(typeof(int));
            LocalBuilder locFatAABB = il.DeclareLocal(typeof(AABB));
            LocalBuilder locBody = il.DeclareLocal(typeof(Body));
            LocalBuilder locSp = il.DeclareLocal(typeof(int));
            LocalBuilder locNodeId = il.DeclareLocal(typeof(int));
            LocalBuilder locNodeRef = il.DeclareLocal(nodeType.MakeByRefType());
            LocalBuilder locNodeBody = il.DeclareLocal(typeof(Body));
            LocalBuilder locChild1 = il.DeclareLocal(typeof(int));
            LocalBuilder locChild2 = il.DeclareLocal(typeof(int));
            LocalBuilder locMinId = il.DeclareLocal(typeof(int));
            LocalBuilder locMaxId = il.DeclareLocal(typeof(int));
            LocalBuilder locIdx = il.DeclareLocal(typeof(int));

            Label lblReturnZero = il.DefineLabel();
            Label lblOuterCond = il.DefineLabel();
            Label lblOuterBody = il.DefineLabel();
            Label lblOuterNext = il.DefineLabel();
            Label lblWhileCond = il.DefineLabel();
            Label lblWhileBody = il.DefineLabel();
            Label lblNotLeaf = il.DefineLabel();
            Label lblEmitPair = il.DefineLabel();
            Label lblNodeGeQuery = il.DefineLabel();
            Label lblHaveMinMax = il.DefineLabel();
            Label lblPairsOk = il.DefineLabel();
            Label lblStackOk = il.DefineLabel();

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fRoot);
            il.Emit(OpCodes.Stloc, locRoot);
            il.Emit(OpCodes.Ldloc, locRoot);
            il.Emit(OpCodes.Ldc_I4_M1);
            il.Emit(OpCodes.Beq, lblReturnZero);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fNodes);
            il.Emit(OpCodes.Stloc, locNodes);

            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldind_Ref);
            il.Emit(OpCodes.Stloc, locStack);

            il.Emit(OpCodes.Ldarg_S, (byte)4);
            il.Emit(OpCodes.Ldind_Ref);
            il.Emit(OpCodes.Stloc, locPairs);

            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, locPairCount);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, locJ);
            il.Emit(OpCodes.Br, lblOuterCond);

            il.MarkLabel(lblOuterBody);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, locJ);
            il.Emit(OpCodes.Ldelem_I4);
            il.Emit(OpCodes.Stloc, locQueryId);
            il.Emit(OpCodes.Ldloc, locQueryId);
            il.Emit(OpCodes.Ldc_I4_M1);
            il.Emit(OpCodes.Beq, lblOuterNext);

            il.Emit(OpCodes.Ldloc, locNodes);
            il.Emit(OpCodes.Ldloc, locQueryId);
            il.Emit(OpCodes.Ldelema, nodeType);
            il.Emit(OpCodes.Stloc, locNodeRef);

            il.Emit(OpCodes.Ldloc, locNodeRef);
            il.Emit(OpCodes.Ldfld, fNodeAABB);
            il.Emit(OpCodes.Stloc, locFatAABB);

            il.Emit(OpCodes.Ldloc, locNodeRef);
            il.Emit(OpCodes.Ldfld, fNodeBody);
            il.Emit(OpCodes.Stloc, locBody);

            il.Emit(OpCodes.Ldloc, locStack);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldloc, locRoot);
            il.Emit(OpCodes.Stelem_I4);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Stloc, locSp);
            il.Emit(OpCodes.Br, lblWhileCond);

            il.MarkLabel(lblWhileBody);
            il.Emit(OpCodes.Ldloc, locSp);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Stloc, locSp);
            il.Emit(OpCodes.Ldloc, locStack);
            il.Emit(OpCodes.Ldloc, locSp);
            il.Emit(OpCodes.Ldelem_I4);
            il.Emit(OpCodes.Stloc, locNodeId);

            il.Emit(OpCodes.Ldloc, locNodeId);
            il.Emit(OpCodes.Ldc_I4_M1);
            il.Emit(OpCodes.Beq, lblWhileCond);

            il.Emit(OpCodes.Ldloc, locNodes);
            il.Emit(OpCodes.Ldloc, locNodeId);
            il.Emit(OpCodes.Ldelema, nodeType);
            il.Emit(OpCodes.Stloc, locNodeRef);

            il.Emit(OpCodes.Ldloc, locNodeRef);
            il.Emit(OpCodes.Ldfld, fNodeBody);
            il.Emit(OpCodes.Stloc, locNodeBody);

            il.Emit(OpCodes.Ldloc, locNodeBody);
            il.Emit(OpCodes.Ldloc, locBody);
            il.Emit(OpCodes.Beq, lblWhileCond);

            il.Emit(OpCodes.Ldloc, locNodeRef);
            il.Emit(OpCodes.Ldflda, fNodeAABB);
            il.Emit(OpCodes.Ldloca, locFatAABB);
            il.Emit(OpCodes.Call, mTestOverlap);
            il.Emit(OpCodes.Brfalse, lblWhileCond);

            il.Emit(OpCodes.Ldloc, locNodeRef);
            il.Emit(OpCodes.Ldfld, fNodeChild1);
            il.Emit(OpCodes.Stloc, locChild1);
            il.Emit(OpCodes.Ldloc, locChild1);
            il.Emit(OpCodes.Ldc_I4_M1);
            il.Emit(OpCodes.Bne_Un, lblNotLeaf);

            il.Emit(OpCodes.Ldloc, locNodeBody);
            il.Emit(OpCodes.Brfalse, lblEmitPair);
            il.Emit(OpCodes.Ldloc, locBody);
            il.Emit(OpCodes.Brfalse, lblEmitPair);

            il.Emit(OpCodes.Ldloc, locNodeBody);
            il.Emit(OpCodes.Ldfld, fBodyCollidesMatch);
            il.Emit(OpCodes.Brfalse, lblEmitPair);
            il.Emit(OpCodes.Ldloc, locBody);
            il.Emit(OpCodes.Ldfld, fBodyCatsMatch);
            il.Emit(OpCodes.Brfalse, lblEmitPair);

            il.Emit(OpCodes.Ldloc, locNodeBody);
            il.Emit(OpCodes.Ldfld, fBodyCollidesWith);
            il.Emit(OpCodes.Ldloc, locBody);
            il.Emit(OpCodes.Ldfld, fBodyCollisionCats);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Brfalse, lblWhileCond);

            il.Emit(OpCodes.Ldloc, locBody);
            il.Emit(OpCodes.Ldfld, fBodyCollidesWith);
            il.Emit(OpCodes.Ldloc, locNodeBody);
            il.Emit(OpCodes.Ldfld, fBodyCollisionCats);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Brfalse, lblWhileCond);

            il.MarkLabel(lblEmitPair);
            il.Emit(OpCodes.Ldloc, locNodeId);
            il.Emit(OpCodes.Ldloc, locQueryId);
            il.Emit(OpCodes.Beq, lblWhileCond);

            il.Emit(OpCodes.Ldloc, locNodeId);
            il.Emit(OpCodes.Ldloc, locQueryId);
            il.Emit(OpCodes.Bge_S, lblNodeGeQuery);
            il.Emit(OpCodes.Ldloc, locNodeId);
            il.Emit(OpCodes.Stloc, locMinId);
            il.Emit(OpCodes.Ldloc, locQueryId);
            il.Emit(OpCodes.Stloc, locMaxId);
            il.Emit(OpCodes.Br_S, lblHaveMinMax);

            il.MarkLabel(lblNodeGeQuery);
            il.Emit(OpCodes.Ldloc, locQueryId);
            il.Emit(OpCodes.Stloc, locMinId);
            il.Emit(OpCodes.Ldloc, locNodeId);
            il.Emit(OpCodes.Stloc, locMaxId);

            il.MarkLabel(lblHaveMinMax);
            il.Emit(OpCodes.Ldloc, locPairCount);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Stloc, locIdx);

            il.Emit(OpCodes.Ldloc, locIdx);
            il.Emit(OpCodes.Ldc_I4_2);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldloc, locPairs);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Ble_S, lblPairsOk);

            il.Emit(OpCodes.Ldarg_S, (byte)4);
            il.Emit(OpCodes.Call, mGrowIntArray);
            il.Emit(OpCodes.Ldarg_S, (byte)4);
            il.Emit(OpCodes.Ldind_Ref);
            il.Emit(OpCodes.Stloc, locPairs);

            il.MarkLabel(lblPairsOk);
            il.Emit(OpCodes.Ldloc, locPairs);
            il.Emit(OpCodes.Ldloc, locIdx);
            il.Emit(OpCodes.Ldloc, locMinId);
            il.Emit(OpCodes.Stelem_I4);

            il.Emit(OpCodes.Ldloc, locPairs);
            il.Emit(OpCodes.Ldloc, locIdx);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldloc, locMaxId);
            il.Emit(OpCodes.Stelem_I4);

            il.Emit(OpCodes.Ldloc, locPairCount);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, locPairCount);
            il.Emit(OpCodes.Br, lblWhileCond);

            il.MarkLabel(lblNotLeaf);
            il.Emit(OpCodes.Ldloc, locNodeRef);
            il.Emit(OpCodes.Ldfld, fNodeChild2);
            il.Emit(OpCodes.Stloc, locChild2);

            il.Emit(OpCodes.Ldloc, locSp);
            il.Emit(OpCodes.Ldc_I4_2);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldloc, locStack);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Ble_S, lblStackOk);

            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Call, mGrowIntArray);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldind_Ref);
            il.Emit(OpCodes.Stloc, locStack);

            il.MarkLabel(lblStackOk);
            il.Emit(OpCodes.Ldloc, locStack);
            il.Emit(OpCodes.Ldloc, locSp);
            il.Emit(OpCodes.Ldloc, locChild1);
            il.Emit(OpCodes.Stelem_I4);

            il.Emit(OpCodes.Ldloc, locStack);
            il.Emit(OpCodes.Ldloc, locSp);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ldloc, locChild2);
            il.Emit(OpCodes.Stelem_I4);

            il.Emit(OpCodes.Ldloc, locSp);
            il.Emit(OpCodes.Ldc_I4_2);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, locSp);

            il.MarkLabel(lblWhileCond);
            il.Emit(OpCodes.Ldloc, locSp);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Bgt, lblWhileBody);

            il.MarkLabel(lblOuterNext);
            il.Emit(OpCodes.Ldloc, locJ);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, locJ);

            il.MarkLabel(lblOuterCond);
            il.Emit(OpCodes.Ldloc, locJ);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Blt, lblOuterBody);

            il.Emit(OpCodes.Ldloc, locPairCount);
            il.Emit(OpCodes.Ret);

            il.MarkLabel(lblReturnZero);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);

            fastQueryMovedProxies = (FastQueryMovedProxiesDelegate)dm.CreateDelegate(typeof(FastQueryMovedProxiesDelegate));
        }
    }

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;
        forceTrackingPatched = false;

        try
        {
            InitDynamicTreeHelpers();
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"FarseerPhysicsOpt DynamicMethod init failed: {ex.Message}");
            OnUnpatched();
            return;
        }

        trackedWorldStep = AccessTools.Method(typeof(World), nameof(World.Step), new[] { typeof(float), typeof(SolverIterations).MakeByRefType() });
        trackedWorldSolve = AccessTools.Method(typeof(World), "Solve", new[] { typeof(TimeStep).MakeByRefType() });
        trackedWorldSolveTOI = AccessTools.Method(typeof(World), "SolveTOI", new[] { typeof(TimeStep).MakeByRefType(), typeof(SolverIterations).MakeByRefType() });
        trackedWorldClearForces = AccessTools.Method(typeof(World), nameof(World.ClearForces), Type.EmptyTypes);
        trackedCollide = AccessTools.Method(typeof(ContactManager), "Collide", Type.EmptyTypes);
        trackedFindNewContacts = AccessTools.Method(typeof(ContactManager), "FindNewContacts", Type.EmptyTypes);
        trackedUpdatePairs = AccessTools.Method(typeof(DynamicTreeBroadPhase), nameof(DynamicTreeBroadPhase.UpdatePairs), new[] { typeof(BroadphaseDelegate) });
        trackedIslandSolve = AccessTools.Method(typeof(Island), nameof(Island.Solve), new[] { typeof(TimeStep).MakeByRefType(), typeof(Vector2).MakeByRefType() });
        trackedContactUpdate = AccessTools.Method(typeof(Contact), "Update", new[] { typeof(ContactManager) });
        trackedBodySyncFixtures = AccessTools.Method(typeof(Body), "SynchronizeFixtures", Type.EmptyTypes);
        trackedTestOverlap = AccessTools.Method(typeof(Collision), nameof(Collision.TestOverlap),
            new[] { typeof(Shape), typeof(int), typeof(Shape), typeof(int), typeof(Transform).MakeByRefType(), typeof(Transform).MakeByRefType() });

        RefreshExternalPatchSafety();

        try
        {
            MethodInfo? mAdd = AccessTools.Method(typeof(World), nameof(World.Add), new[] { typeof(Body), typeof(bool) });
            MethodInfo? mRemove = AccessTools.Method(typeof(World), nameof(World.Remove), new[] { typeof(Body) });
            MethodInfo? mClear = AccessTools.Method(typeof(World), nameof(World.Clear), Type.EmptyTypes);
            MethodInfo? mSetBodyType = AccessTools.PropertySetter(typeof(Body), nameof(Body.BodyType));
            MethodInfo? mSetEnabled = AccessTools.PropertySetter(typeof(Body), nameof(Body.Enabled));
            MethodInfo? mClone = AccessTools.Method(typeof(Body), nameof(Body.Clone), new[] { typeof(World) });

            if (mAdd != null)
            {
                harmony.Patch(mAdd, postfix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Post_World_AddBody)));
                count++;
            }
            if (mRemove != null)
            {
                harmony.Patch(mRemove, postfix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Post_World_RemoveBody)));
                count++;
            }
            if (mClear != null)
            {
                harmony.Patch(mClear, postfix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Post_World_Clear)));
                count++;
            }
            if (mSetBodyType != null)
            {
                harmony.Patch(mSetBodyType, postfix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Post_Body_SetBodyType)));
                count++;
            }
            if (mSetEnabled != null)
            {
                harmony.Patch(mSetEnabled, postfix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Post_Body_SetEnabled)));
                count++;
            }
            if (mClone != null)
            {
                harmony.Patch(mClone, postfix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Post_Body_Clone)));
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"FarseerPhysicsOpt tracking hooks failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mAf1 = AccessTools.Method(typeof(Body), nameof(Body.ApplyForce), new[] { typeof(Vector2) });
            MethodInfo? mAf2 = AccessTools.Method(typeof(Body), nameof(Body.ApplyForce), new[] { typeof(Vector2), typeof(Vector2) });
            MethodInfo? mAf3 = AccessTools.Method(typeof(Body), nameof(Body.ApplyForce), new[] { typeof(Vector2).MakeByRefType() });
            MethodInfo? mAf4 = AccessTools.Method(typeof(Body), nameof(Body.ApplyForce), new[] { typeof(Vector2).MakeByRefType(), typeof(Vector2).MakeByRefType() });
            MethodInfo? mAt = AccessTools.Method(typeof(Body), nameof(Body.ApplyTorque), new[] { typeof(float) });

            if (mAf1 != null && mAf2 != null && mAf3 != null && mAf4 != null && mAt != null &&
                HasOnlyKnownPatches(mAf1) && HasOnlyKnownPatches(mAf2) && HasOnlyKnownPatches(mAf3) &&
                HasOnlyKnownPatches(mAf4) && HasOnlyKnownPatches(mAt))
            {
                harmony.Patch(mAf1, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_Body_ApplyForce1)) { priority = Priority.Last });
                harmony.Patch(mAf2, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_Body_ApplyForce2)) { priority = Priority.Last });
                harmony.Patch(mAf3, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_Body_ApplyForceRef1)) { priority = Priority.Last });
                harmony.Patch(mAf4, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_Body_ApplyForceRef2)) { priority = Priority.Last });
                harmony.Patch(mAt, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_Body_ApplyTorque)) { priority = Priority.Last });
                count += 5;
                forceTrackingPatched = true;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"FarseerPhysicsOpt force hooks failed: {ex.Message}");
            forceTrackingPatched = false;
        }

        if (trackedTestOverlap != null && canFastTestOverlap)
        {
            try
            {
                harmony.Patch(trackedTestOverlap, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_Collision_TestOverlap)) { priority = Priority.Last });
                count++;
            }
            catch (Exception ex)
            {
                BaroTurboPlugin.LogWarning($"FarseerPhysicsOpt TestOverlap patch failed: {ex.Message}");
            }
        }

        if (trackedContactUpdate != null && canFastContactUpdate)
        {
            try
            {
                harmony.Patch(trackedContactUpdate, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_Contact_Update)) { priority = Priority.Last });
                count++;
            }
            catch (Exception ex)
            {
                BaroTurboPlugin.LogWarning($"FarseerPhysicsOpt Contact.Update patch failed: {ex.Message}");
            }
        }

        if (trackedUpdatePairs != null && canFastUpdatePairs)
        {
            try
            {
                harmony.Patch(trackedUpdatePairs, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_BroadPhase_UpdatePairs)) { priority = Priority.Last });
                count++;
            }
            catch (Exception ex)
            {
                BaroTurboPlugin.LogWarning($"FarseerPhysicsOpt UpdatePairs patch failed: {ex.Message}");
            }
        }

        if (trackedWorldClearForces != null && canFastClearForces)
        {
            try
            {
                harmony.Patch(trackedWorldClearForces, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_World_ClearForces)) { priority = Priority.Last });
                count++;
            }
            catch (Exception ex)
            {
                BaroTurboPlugin.LogWarning($"FarseerPhysicsOpt ClearForces patch failed: {ex.Message}");
            }
        }

        if (trackedWorldStep != null && canFastWorldStep)
        {
            try
            {
                harmony.Patch(trackedWorldStep, prefix: new HarmonyMethod(typeof(FarseerPhysicsOpt), nameof(Pre_World_Step)) { priority = Priority.Last });
                count++;
            }
            catch (Exception ex)
            {
                BaroTurboPlugin.LogWarning($"FarseerPhysicsOpt World.Step patch failed: {ex.Message}");
            }
        }

        RefreshExternalPatchSafety();
        patchedCount = count;
        patched = count > 0;
    }

    public void OnRoundBoundary()
    {
        lastWorld = null;
        lastWorldState = null;
        worldStates.Clear();
        RefreshExternalPatchSafety();
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        forceTrackingPatched = false;

        lastWorld = null;
        lastWorldState = null;
        worldStates.Clear();

        scratchVertsA = null;
        scratchVertsB = null;
        queryStackBuf = null;
        pairOutBuf = null;

        fastTestFatOverlap = null;
        fastContainsOrMove = null;
        fastQueryMovedProxies = null;

        trackedWorldStep = null;
        trackedWorldSolve = null;
        trackedWorldSolveTOI = null;
        trackedWorldClearForces = null;
        trackedCollide = null;
        trackedFindNewContacts = null;
        trackedUpdatePairs = null;
        trackedIslandSolve = null;
        trackedContactUpdate = null;
        trackedBodySyncFixtures = null;
        trackedTestOverlap = null;

        canFastWorldStep = false;
        canFastCollide = false;
        canFastContactUpdate = false;
        canFastIslandSolve = false;
        canFastSyncFixtures = false;
        canFastUpdatePairs = false;
        canFastTestOverlap = false;
        canFastClearForces = false;
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref FastStepCalls, 0);
        Interlocked.Exchange(ref FastSolveCalls, 0);
        Interlocked.Exchange(ref FastToiCalls, 0);
        Interlocked.Exchange(ref FastCollideCalls, 0);
        Interlocked.Exchange(ref FastTestOverlapCalls, 0);
        Interlocked.Exchange(ref FastUpdatePairsCalls, 0);
        Interlocked.Exchange(ref FastSyncFixtureBodies, 0);
        Interlocked.Exchange(ref FastSyncSkippedUnmoved, 0);
        Interlocked.Exchange(ref FastCollideCacheHits, 0);
        Interlocked.Exchange(ref FastClearForcesCalls, 0);
        Interlocked.Exchange(ref WorldRebuilds, 0);
        Interlocked.Exchange(ref SleepingBodiesSkipped, 0);
        Interlocked.Exchange(ref FastToiAsleepSkips, 0);
    }

    public string GetSummary() =>
        $"steps={FastStepCalls:N0}, solves={FastSolveCalls:N0} (sleepSkip={SleepingBodiesSkipped:N0}), toi={FastToiCalls:N0} (asleepSkip={FastToiAsleepSkips:N0}), collide={FastCollideCalls:N0} (cacheHit={FastCollideCacheHits:N0}), overlap={FastTestOverlapCalls:N0}, bpPairs={FastUpdatePairsCalls:N0}, syncBodies={FastSyncFixtureBodies:N0} (unmovedSkip={FastSyncSkippedUnmoved:N0}), clearF={FastClearForcesCalls:N0}, rebuilds={WorldRebuilds:N0}";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static WorldState GetWorldState(World world)
    {
        if (ReferenceEquals(world, lastWorld) && lastWorldState != null)
        {
            return lastWorldState;
        }
        WorldState state = worldStates.GetOrCreateValue(world);
        lastWorld = world;
        lastWorldState = state;
        return state;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static WorldState EnsureSynced(World world)
    {
        WorldState state = GetWorldState(world);
        int ver = BodyListVersion(world.BodyList);
        if (state.NeedsRebuild || state.BodyListVersion != ver)
        {
            RebuildWorldState(world, state, ver);
        }
        return state;
    }

    private static void RebuildWorldState(World world, WorldState state, int ver)
    {
        WorldRebuilds++;
        List<Body> allBodies = world.BodyList;
        List<Body> active = state.EnabledNonStaticBodies;
        List<Body> dirtyDisabled = state.DirtyDisabledForceBodies;
        active.Clear();
        dirtyDisabled.Clear();
        state.ToiTouchedStatics.Clear();
        state.ContactStamps.Clear();

        int n = allBodies.Count;
        if (active.Capacity < 64) { active.Capacity = 64; }

        for (int i = 0; i < n; i++)
        {
            Body b = allBodies[i];
            BodyType bt = BodyTypeField(b);
            if (bt != BodyType.Static)
            {
                if (BodyEnabledField(b))
                {
                    active.Add(b);
                }
                else if (bt == BodyType.Dynamic && (BodyForce(b) != Vector2.Zero || BodyTorque(b) != 0.0f))
                {
                    dirtyDisabled.Add(b);
                }
            }
        }

        state.BodyListVersion = ver;
        state.NeedsRebuild = false;
        state.FlagsDirty = true;
        state.ToiFlagsDirty = true;
    }

    private static void Post_World_AddBody(World __instance, Body body)
    {
        if (body == null) { return; }
        WorldState state = GetWorldState(__instance);
        if (state.NeedsRebuild) { return; }

        int curVer = BodyListVersion(__instance.BodyList);
        if (state.BodyListVersion != curVer - 1)
        {
            state.NeedsRebuild = true;
            return;
        }

        state.BodyListVersion = curVer;
        BodyType bt = BodyTypeField(body);
        if (bt != BodyType.Static)
        {
            if (BodyEnabledField(body))
            {
                // World.Add always appends to the end of BodyList, preserving exact ascending order.
                state.EnabledNonStaticBodies.Add(body);
            }
            else if (bt == BodyType.Dynamic && (BodyForce(body) != Vector2.Zero || BodyTorque(body) != 0.0f))
            {
                state.DirtyDisabledForceBodies.Add(body);
            }
        }
        else
        {
            BodyIsland(body) = false;
            BodySweep(body).Alpha0 = 0.0f;
        }
    }

    private static void Post_World_RemoveBody(World __instance, Body body)
    {
        if (body == null) { return; }
        WorldState state = GetWorldState(__instance);
        if (state.NeedsRebuild) { return; }

        int curVer = BodyListVersion(__instance.BodyList);
        if (state.BodyListVersion != curVer - 1)
        {
            state.NeedsRebuild = true;
            return;
        }

        state.BodyListVersion = curVer;
        if (state.ContactStamps.Count > 0) { state.ContactStamps.Clear(); }
        if (BodyTypeField(body) != BodyType.Static)
        {
            if (BodyEnabledField(body))
            {
                state.EnabledNonStaticBodies.Remove(body);
            }
            else if (state.DirtyDisabledForceBodies.Count > 0)
            {
                state.DirtyDisabledForceBodies.Remove(body);
            }
        }
    }

    private static void Post_World_Clear(World __instance)
    {
        WorldState state = GetWorldState(__instance);
        state.EnabledNonStaticBodies.Clear();
        state.DirtyDisabledForceBodies.Clear();
        state.ToiTouchedStatics.Clear();
        state.ContactStamps.Clear();
        state.BodyListVersion = BodyListVersion(__instance.BodyList);
        state.NeedsRebuild = false;
        state.FlagsDirty = true;
        state.ToiFlagsDirty = true;
    }

    private static void Post_Body_SetBodyType(Body __instance)
    {
        World? w = BodyWorldField(__instance);
        if (w == null) { return; }
        WorldState state = GetWorldState(w);
        if (state.NeedsRebuild) { return; }

        if (BodyTypeField(__instance) == BodyType.Static)
        {
            if (state.ContactStamps.Count > 0) { state.ContactStamps.Clear(); }
            state.EnabledNonStaticBodies.Remove(__instance);
            if (state.DirtyDisabledForceBodies.Count > 0)
            {
                state.DirtyDisabledForceBodies.Remove(__instance);
            }
            BodyIsland(__instance) = false;
            BodySweep(__instance).Alpha0 = 0.0f;
        }
        else if (BodyEnabledField(__instance))
        {
            state.NeedsRebuild = true;
        }
    }

    private static void Post_Body_SetEnabled(Body __instance)
    {
        World? w = BodyWorldField(__instance);
        if (w == null) { return; }
        if (BodyTypeField(__instance) == BodyType.Static) { return; }

        WorldState state = GetWorldState(w);
        if (state.NeedsRebuild) { return; }

        if (BodyEnabledField(__instance))
        {
            state.NeedsRebuild = true;
        }
        else
        {
            if (state.ContactStamps.Count > 0) { state.ContactStamps.Clear(); }
            state.EnabledNonStaticBodies.Remove(__instance);
            BodyIsland(__instance) = false;
            BodySweep(__instance).Alpha0 = 0.0f;
            if (BodyTypeField(__instance) == BodyType.Dynamic &&
                (BodyForce(__instance) != Vector2.Zero || BodyTorque(__instance) != 0.0f))
            {
                state.DirtyDisabledForceBodies.Add(__instance);
            }
        }
    }

    private static void Post_Body_Clone(Body __result)
    {
        if (__result == null) { return; }
        World? w = BodyWorldField(__result);
        if (w != null)
        {
            GetWorldState(w).NeedsRebuild = true;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordDirtyDisabledForce(Body body)
    {
        World? w = BodyWorldField(body);
        if (w == null) { return; }
        WorldState state = GetWorldState(w);
        if (!state.NeedsRebuild)
        {
            state.DirtyDisabledForceBodies.Add(body);
        }
    }

    private static bool Pre_Body_ApplyForce1(Body __instance, Vector2 force)
    {
        if (BodyTypeField(__instance) == BodyType.Dynamic)
        {
            if (!BodyAwakeField(__instance))
            {
                BodySleepTime(__instance) = 0.0f;
                BodyAwakeField(__instance) = true;
            }
            ref Vector2 f = ref BodyForce(__instance);
            f.X += force.X;
            f.Y += force.Y;
            ref Transform xf = ref BodyXf(__instance);
            ref Sweep sw = ref BodySweep(__instance);
            BodyTorque(__instance) += (xf.p.X - sw.C.X) * force.Y - (xf.p.Y - sw.C.Y) * force.X;
            if (!BodyEnabledField(__instance))
            {
                RecordDirtyDisabledForce(__instance);
            }
        }
        return false;
    }

    private static bool Pre_Body_ApplyForce2(Body __instance, Vector2 force, Vector2 point)
    {
        if (BodyTypeField(__instance) == BodyType.Dynamic)
        {
            if (!BodyAwakeField(__instance))
            {
                BodySleepTime(__instance) = 0.0f;
                BodyAwakeField(__instance) = true;
            }
            ref Vector2 f = ref BodyForce(__instance);
            f.X += force.X;
            f.Y += force.Y;
            ref Sweep sw = ref BodySweep(__instance);
            BodyTorque(__instance) += (point.X - sw.C.X) * force.Y - (point.Y - sw.C.Y) * force.X;
            if (!BodyEnabledField(__instance))
            {
                RecordDirtyDisabledForce(__instance);
            }
        }
        return false;
    }

    private static bool Pre_Body_ApplyForceRef1(Body __instance, ref Vector2 force)
    {
        if (BodyTypeField(__instance) == BodyType.Dynamic)
        {
            if (!BodyAwakeField(__instance))
            {
                BodySleepTime(__instance) = 0.0f;
                BodyAwakeField(__instance) = true;
            }
            ref Vector2 f = ref BodyForce(__instance);
            f.X += force.X;
            f.Y += force.Y;
            ref Transform xf = ref BodyXf(__instance);
            ref Sweep sw = ref BodySweep(__instance);
            BodyTorque(__instance) += (xf.p.X - sw.C.X) * force.Y - (xf.p.Y - sw.C.Y) * force.X;
            if (!BodyEnabledField(__instance))
            {
                RecordDirtyDisabledForce(__instance);
            }
        }
        return false;
    }

    private static bool Pre_Body_ApplyForceRef2(Body __instance, ref Vector2 force, ref Vector2 point)
    {
        if (BodyTypeField(__instance) == BodyType.Dynamic)
        {
            if (!BodyAwakeField(__instance))
            {
                BodySleepTime(__instance) = 0.0f;
                BodyAwakeField(__instance) = true;
            }
            ref Vector2 f = ref BodyForce(__instance);
            f.X += force.X;
            f.Y += force.Y;
            ref Sweep sw = ref BodySweep(__instance);
            BodyTorque(__instance) += (point.X - sw.C.X) * force.Y - (point.Y - sw.C.Y) * force.X;
            if (!BodyEnabledField(__instance))
            {
                RecordDirtyDisabledForce(__instance);
            }
        }
        return false;
    }

    private static bool Pre_Body_ApplyTorque(Body __instance, float torque)
    {
        if (BodyTypeField(__instance) == BodyType.Dynamic)
        {
            if (!BodyAwakeField(__instance))
            {
                BodySleepTime(__instance) = 0.0f;
                BodyAwakeField(__instance) = true;
            }
            BodyTorque(__instance) += torque;
            if (!BodyEnabledField(__instance))
            {
                RecordDirtyDisabledForce(__instance);
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FillDistanceProxy(ref DistanceProxy proxy, Shape shape, int index, ref Vertices? scratch)
    {
        switch (shape.ShapeType)
        {
            case ShapeType.Polygon:
            {
                var poly = (PolygonShape)shape;
                // Distance.ComputeDistance only reads Vertices; never mutates.
                DistanceProxyVertices(ref proxy) = PolygonShapeVertices(poly);
                DistanceProxyRadius(ref proxy) = poly.Radius;
                return;
            }
            case ShapeType.Circle:
            {
                var circle = (CircleShape)shape;
                Vertices verts = scratch ??= new Vertices(2);
                verts.Clear();
                verts.Add(CircleShapePosition(circle));
                DistanceProxyVertices(ref proxy) = verts;
                DistanceProxyRadius(ref proxy) = circle.Radius;
                return;
            }
            case ShapeType.Chain:
            {
                var chain = (ChainShape)shape;
                Vertices verts = scratch ??= new Vertices(2);
                verts.Clear();
                verts.Add(chain.Vertices[index]);
                verts.Add(index + 1 < chain.Vertices.Count ? chain.Vertices[index + 1] : chain.Vertices[0]);
                DistanceProxyVertices(ref proxy) = verts;
                DistanceProxyRadius(ref proxy) = chain.Radius;
                return;
            }
            case ShapeType.Edge:
            {
                var edge = (EdgeShape)shape;
                Vertices verts = scratch ??= new Vertices(2);
                verts.Clear();
                verts.Add(edge.Vertex1);
                verts.Add(edge.Vertex2);
                DistanceProxyVertices(ref proxy) = verts;
                DistanceProxyRadius(ref proxy) = edge.Radius;
                return;
            }
            default:
            {
                proxy = new DistanceProxy(shape, index);
                return;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TestOverlapFast(Shape shapeA, int indexA, Shape shapeB, int indexB, ref Transform xfA, ref Transform xfB)
    {
        FastTestOverlapCalls++;
        if (shapeA.ShapeType == ShapeType.Circle && shapeB.ShapeType == ShapeType.Circle)
        {
            var cA = (CircleShape)shapeA;
            var cB = (CircleShape)shapeB;
            ref Vector2 posA = ref CircleShapePosition(cA);
            ref Vector2 posB = ref CircleShapePosition(cB);
            Vector2 pA = Transform.Multiply(ref posA, ref xfA);
            Vector2 pB = Transform.Multiply(ref posB, ref xfB);
            float dist = (pA - pB).Length();
            float rSum = cA.Radius + cB.Radius;
            float outDist = (dist > rSum && dist > Settings.Epsilon) ? (dist - rSum) : 0.0f;
            return outDist < 10.0f * Settings.Epsilon;
        }

        DistanceInput input = default;
        FillDistanceProxy(ref input.ProxyA, shapeA, indexA, ref scratchVertsA);
        FillDistanceProxy(ref input.ProxyB, shapeB, indexB, ref scratchVertsB);
        input.TransformA = xfA;
        input.TransformB = xfB;
        input.UseRadii = true;

        Distance.ComputeDistance(out DistanceOutput output, out _, input);
        return output.Distance < 10.0f * Settings.Epsilon;
    }

    private static bool Pre_Collision_TestOverlap(Shape shapeA, int indexA, Shape shapeB, int indexB, ref Transform xfA, ref Transform xfB, ref bool __result)
    {
        __result = TestOverlapFast(shapeA, indexA, shapeB, indexB, ref xfA, ref xfB);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool InvokeOnCollision(OnCollisionEventHandler handler, Fixture f1, Fixture f2, Contact contact, bool currentEnabled)
    {
        object? invListObj = MulticastInvocationList(handler);
        if (invListObj is object[] invList)
        {
            int count = (int)MulticastInvocationCount(handler);
            for (int i = 0; i < count; i++)
            {
                var single = (OnCollisionEventHandler)invList[i];
                currentEnabled = single(f1, f2, contact) && currentEnabled;
            }
            return currentEnabled;
        }
        return handler(f1, f2, contact) && currentEnabled;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FastContactUpdate(Contact contact, ContactManager contactManager)
    {
        Fixture? fixtureA = contact.FixtureA;
        Fixture? fixtureB = contact.FixtureB;
        if (fixtureA == null || fixtureB == null)
        {
            return;
        }

        Body bodyA = fixtureA.Body;
        Body bodyB = fixtureB.Body;

        contact.Enabled = true;

        bool touching;
        bool wasTouching = contact.IsTouching;
        bool sensor = FixtureIsSensorField(fixtureA) || FixtureIsSensorField(fixtureB);

        if (sensor)
        {
            touching = canFastTestOverlap
                ? TestOverlapFast(fixtureA.Shape, contact.ChildIndexA, fixtureB.Shape, contact.ChildIndexB, ref BodyXf(bodyA), ref BodyXf(bodyB))
                : Collision.TestOverlap(fixtureA.Shape, contact.ChildIndexA, fixtureB.Shape, contact.ChildIndexB, ref BodyXf(bodyA), ref BodyXf(bodyB));
            contact.Manifold.PointCount = 0;

            contact.IsTouching = touching;
            if (!wasTouching)
            {
                if (touching)
                {
                    FireOnCollision(contact, contactManager, fixtureA, fixtureB);
                }
            }
            else if (!touching)
            {
                FireOnSeparation(contact, contactManager, fixtureA, fixtureB);
            }
            return;
        }

        Manifold oldManifold = contact.Manifold;
        CallContactEvaluate(contact, ref contact.Manifold, ref BodyXf(bodyA), ref BodyXf(bodyB));
        int newPointCount = contact.Manifold.PointCount;
        touching = newPointCount > 0;

        int oldPointCount = oldManifold.PointCount;
        for (int i = 0; i < newPointCount; ++i)
        {
            ManifoldPoint mp2 = contact.Manifold.Points[i];
            mp2.NormalImpulse = 0.0f;
            mp2.TangentImpulse = 0.0f;
            uint key2 = mp2.Id.Key;

            for (int j = 0; j < oldPointCount; ++j)
            {
                ManifoldPoint mp1 = oldManifold.Points[j];
                if (mp1.Id.Key == key2)
                {
                    mp2.NormalImpulse = mp1.NormalImpulse;
                    mp2.TangentImpulse = mp1.TangentImpulse;
                    break;
                }
            }

            contact.Manifold.Points[i] = mp2;
        }

        if (touching != wasTouching)
        {
            if (!BodyAwakeField(bodyA))
            {
                BodySleepTime(bodyA) = 0.0f;
                BodyAwakeField(bodyA) = true;
            }
            if (!BodyAwakeField(bodyB))
            {
                BodySleepTime(bodyB) = 0.0f;
                BodyAwakeField(bodyB) = true;
            }
        }

        contact.IsTouching = touching;

        if (!wasTouching)
        {
            if (touching)
            {
                FireOnCollision(contact, contactManager, fixtureA, fixtureB);
            }
        }
        else if (!touching)
        {
            FireOnSeparation(contact, contactManager, fixtureA, fixtureB);
        }

        if (contactManager.PreSolve != null)
        {
            contactManager.PreSolve(contact, ref oldManifold);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FireOnCollision(Contact contact, ContactManager contactManager, Fixture fixtureA, Fixture fixtureB)
    {
        bool enabledA = true, enabledB = true;

        OnCollisionEventHandler? fxColA = fixtureA.OnCollision;
        if (fxColA != null)
        {
            enabledA = InvokeOnCollision(fxColA, fixtureA, fixtureB, contact, enabledA);
        }

        OnCollisionEventHandler? fxColB = fixtureB.OnCollision;
        if (fxColB != null)
        {
            enabledB = InvokeOnCollision(fxColB, fixtureB, fixtureA, contact, enabledB);
        }

        Body? bA = fixtureA.Body;
        if (bA != null)
        {
            OnCollisionEventHandler? bodyColA = BodyOnCollision(bA);
            if (bodyColA != null)
            {
                enabledA = InvokeOnCollision(bodyColA, fixtureA, fixtureB, contact, enabledA);
            }
        }

        Body? bB = fixtureB.Body;
        if (bB != null)
        {
            OnCollisionEventHandler? bodyColB = BodyOnCollision(bB);
            if (bodyColB != null)
            {
                enabledB = InvokeOnCollision(bodyColB, fixtureB, fixtureA, contact, enabledB);
            }
        }

        bool enabled = enabledA && enabledB;
        contact.Enabled = enabled;

        if (enabled && contactManager.BeginContact != null)
        {
            contact.Enabled = contactManager.BeginContact(contact);
        }

        if (!contact.Enabled)
        {
            contact.IsTouching = false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FireOnSeparation(Contact contact, ContactManager contactManager, Fixture? fixtureA, Fixture? fixtureB)
    {
        if (fixtureA != null && fixtureA.OnSeparation != null)
        {
            fixtureA.OnSeparation(fixtureA, fixtureB, contact);
        }
        if (fixtureB != null && fixtureB.OnSeparation != null)
        {
            fixtureB.OnSeparation(fixtureB, fixtureA, contact);
        }
        if (fixtureA != null && fixtureA.Body != null)
        {
            OnSeparationEventHandler? sepA = BodyOnSeparation(fixtureA.Body);
            if (sepA != null) { sepA(fixtureA, fixtureB, contact); }
        }
        if (fixtureB != null && fixtureB.Body != null)
        {
            OnSeparationEventHandler? sepB = BodyOnSeparation(fixtureB.Body);
            if (sepB != null) { sepB(fixtureB, fixtureA, contact); }
        }
        if (contactManager.EndContact != null)
        {
            contactManager.EndContact(contact);
        }
    }

    private static bool Pre_Contact_Update(Contact __instance, ContactManager contactManager)
    {
        FastContactUpdate(__instance, contactManager);
        Body? bA = __instance.FixtureA?.Body;
        World? w = bA != null ? BodyWorldField(bA) : null;
        if (w != null)
        {
            GetWorldState(w).ContactStamps.Remove(__instance);
        }
        return false;
    }

    private static void FastUpdatePairs(DynamicTreeBroadPhase bp, BroadphaseDelegate callback)
    {
        FastUpdatePairsCalls++;
        ref int moveCount = ref BpMoveCount(bp);
        if (moveCount == 0)
        {
            BpPairCount(bp) = 0;
            return;
        }

        var queryFn = fastQueryMovedProxies;
        if (queryFn == null)
        {
            bp.UpdatePairs(callback);
            return;
        }

        int[] stack = queryStackBuf ??= new int[512];
        int[] pairs = pairOutBuf ??= new int[256];

        int pairCount = queryFn(BpTree(bp), BpMoveBuffer(bp), moveCount, ref stack, ref pairs);
        queryStackBuf = stack;
        pairOutBuf = pairs;

        moveCount = 0;
        BpPairCount(bp) = pairCount;

        if (pairCount == 0)
        {
            return;
        }

        HashSet<int> processed = BpProcessedPairs(bp);
        processed.Clear();

        for (int i = 0; i < pairCount; i++)
        {
            int idx = i << 1;
            int proxyA = pairs[idx];
            int proxyB = pairs[idx + 1];
            int pairId = proxyA + (proxyB << 16);
            if (processed.Add(pairId))
            {
                callback(proxyA, proxyB);
            }
        }
    }

    private static bool Pre_BroadPhase_UpdatePairs(DynamicTreeBroadPhase __instance, BroadphaseDelegate callback)
    {
        if (fastQueryMovedProxies == null) { return true; }
        FastUpdatePairs(__instance, callback);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ShouldFixturesCollide(Fixture fixtureA, Fixture fixtureB)
    {
        short groupA = FixtureCollisionGroupField(fixtureA);
        if (groupA != 0 && groupA == FixtureCollisionGroupField(fixtureB))
        {
            return groupA > 0;
        }
        return ((FixtureCollidesWithField(fixtureA) & FixtureCollisionCategoriesField(fixtureB)) != 0) &&
               ((FixtureCollidesWithField(fixtureB) & FixtureCollisionCategoriesField(fixtureA)) != 0);
    }

    private static void FastCollide(ContactManager cm, WorldState state)
    {
        FastCollideCalls++;
        ContactListHead head = cm.ContactList;
        IBroadPhase broadPhase = cm.BroadPhase;
        DynamicTree<FixtureProxy>? tree = broadPhase is DynamicTreeBroadPhase dtbp ? BpTree(dtbp) : null;
        var testOverlapTree = tree != null ? fastTestFatOverlap : null;
        CollisionFilterDelegate? filter = cm.ContactFilter;
        bool inlineUpdate = canFastContactUpdate;
        bool canUseCache = inlineUpdate && cm.PreSolve == null;
        Dictionary<Contact, ContactEvalStamp> stamps = state.ContactStamps;

        for (Contact c = head.Next; c != head;)
        {
            Fixture fixtureA = c.FixtureA;
            Fixture fixtureB = c.FixtureB;
            Body bodyA = fixtureA.Body;
            Body bodyB = fixtureB.Body;

            if (!BodyEnabledField(bodyA) || !BodyEnabledField(bodyB))
            {
                c = c.Next;
                continue;
            }

            if (ContactFilterFlag(c))
            {
                if (!CallBodyShouldCollide(bodyB, bodyA) ||
                    !ShouldFixturesCollide(fixtureA, fixtureB) ||
                    (filter != null && !filter(fixtureA, fixtureB)))
                {
                    Contact cNuke = c;
                    c = c.Next;
                    if (stamps.Count > 0) { stamps.Remove(cNuke); }
                    CallContactManagerDestroy(cm, cNuke);
                    continue;
                }
                ContactFilterFlag(c) = false;
            }

            bool activeA = BodyAwakeField(bodyA) && BodyTypeField(bodyA) != BodyType.Static;
            bool activeB = BodyAwakeField(bodyB) && BodyTypeField(bodyB) != BodyType.Static;
            if (!activeA && !activeB)
            {
                c = c.Next;
                continue;
            }

            int childA = c.ChildIndexA;
            int childB = c.ChildIndexB;
            int proxyIdA = fixtureA.Proxies[childA].ProxyId;
            int proxyIdB = fixtureB.Proxies[childB].ProxyId;

            bool overlap = testOverlapTree != null
                ? testOverlapTree(tree!, proxyIdA, proxyIdB)
                : broadPhase.TestOverlap(proxyIdA, proxyIdB);

            if (!overlap)
            {
                Contact cNuke = c;
                c = c.Next;
                if (stamps.Count > 0) { stamps.Remove(cNuke); }
                CallContactManagerDestroy(cm, cNuke);
                continue;
            }

            if (canUseCache)
            {
                ref Transform xfA = ref BodyXf(bodyA);
                ref Transform xfB = ref BodyXf(bodyB);
                bool sensor = FixtureIsSensorField(fixtureA) || FixtureIsSensorField(fixtureB);
                int ptCount = c.Manifold.PointCount;
                bool touching = c.IsTouching;

                ref ContactEvalStamp stamp = ref CollectionsMarshal.GetValueRefOrAddDefault(stamps, c, out bool exists);
                if (exists &&
                    c.Enabled &&
                    ReferenceEquals(stamp.FixtureA, fixtureA) &&
                    ReferenceEquals(stamp.FixtureB, fixtureB) &&
                    stamp.ChildIndexA == childA &&
                    stamp.ChildIndexB == childB &&
                    stamp.IsSensor == sensor &&
                    stamp.WasTouching == touching &&
                    stamp.PointCount == ptCount &&
                    xfA.p.X == stamp.XfA.p.X && xfA.p.Y == stamp.XfA.p.Y &&
                    xfA.q.Real == stamp.XfA.q.Real && xfA.q.Imaginary == stamp.XfA.q.Imaginary &&
                    xfB.p.X == stamp.XfB.p.X && xfB.p.Y == stamp.XfB.p.Y &&
                    xfB.q.Real == stamp.XfB.q.Real && xfB.q.Imaginary == stamp.XfB.q.Imaginary &&
                    (ptCount <= 1 || c.Manifold.Points[0].Id.Key != c.Manifold.Points[1].Id.Key))
                {
                    FastCollideCacheHits++;
                    c = c.Next;
                    continue;
                }

                FastContactUpdate(c, cm);

                if (c.Enabled && ReferenceEquals(c.FixtureA, fixtureA) && ReferenceEquals(c.FixtureB, fixtureB))
                {
                    stamp.FixtureA = fixtureA;
                    stamp.FixtureB = fixtureB;
                    stamp.ChildIndexA = childA;
                    stamp.ChildIndexB = childB;
                    stamp.XfA = BodyXf(bodyA);
                    stamp.XfB = BodyXf(bodyB);
                    stamp.IsSensor = sensor;
                    stamp.WasTouching = c.IsTouching;
                    stamp.PointCount = c.Manifold.PointCount;
                }
                else
                {
                    stamp.FixtureA = null;
                }
            }
            else if (inlineUpdate)
            {
                FastContactUpdate(c, cm);
            }
            else
            {
                CallContactUpdate(c, cm);
            }

            c = c.Next;
        }
    }

    private static void FastSynchronizeFixtures(Body body, IBroadPhase broadPhase, DynamicTreeBroadPhase? dtbp, DynamicTree<FixtureProxy>? tree, FastContainsOrMoveDelegate? containsOrMove)
    {
        FastSyncFixtureBodies++;
        ref Sweep sw = ref BodySweep(body);
        if (sw.C0.X == sw.C.X && sw.C0.Y == sw.C.Y && sw.A0 == sw.A)
        {
            FastSyncSkippedUnmoved++;
            return;
        }

        ref Transform xf2 = ref BodyXf(body);

        Transform xf1;
        bool sameRot = sw.A0 == sw.A;
        if (sameRot)
        {
            xf1.q = xf2.q;
            xf1.p = default;
        }
        else
        {
            xf1 = new Transform(Vector2.Zero, sw.A0);
        }

        float lcX = sw.LocalCenter.X;
        float lcY = sw.LocalCenter.Y;
        xf1.p.X = sw.C0.X - (lcX * xf1.q.Real - lcY * xf1.q.Imaginary);
        xf1.p.Y = sw.C0.Y - (lcY * xf1.q.Real + lcX * xf1.q.Imaginary);

        Vector2 displacement;
        displacement.X = xf2.p.X - xf1.p.X;
        displacement.Y = xf2.p.Y - xf1.p.Y;

        List<Fixture> fixtures = body.FixtureList;
        int fixCount = fixtures.Count;

        if (sameRot)
        {
            float minPx = xf1.p.X <= xf2.p.X ? xf1.p.X : xf2.p.X;
            float maxPx = xf1.p.X >= xf2.p.X ? xf1.p.X : xf2.p.X;
            float minPy = xf1.p.Y <= xf2.p.Y ? xf1.p.Y : xf2.p.Y;
            float maxPy = xf1.p.Y >= xf2.p.Y ? xf1.p.Y : xf2.p.Y;
            float qR = xf2.q.Real;
            float qI = xf2.q.Imaginary;
            bool identityRot = qR == 1.0f && qI == 0.0f;

            for (int f = 0; f < fixCount; f++)
            {
                Fixture fix = fixtures[f];
                int proxyCount = fix.ProxyCount;
                if (proxyCount == 0) { continue; }
                FixtureProxy[] proxies = fix.Proxies;
                Shape shape = fix.Shape;
                ShapeType st = shape.ShapeType;

                if (st == ShapeType.Polygon && proxyCount == 1)
                {
                    var poly = (PolygonShape)shape;
                    ReadOnlySpan<Vector2> verts = CollectionsMarshal.AsSpan(PolygonShapeVertices(poly));
                    float minX, maxX, minY, maxY;
                    if (identityRot)
                    {
                        Vector2 v0 = verts[0];
                        minX = maxX = v0.X;
                        minY = maxY = v0.Y;
                        for (int vi = 1; vi < verts.Length; vi++)
                        {
                            Vector2 v = verts[vi];
                            if (v.X < minX) { minX = v.X; }
                            else if (v.X > maxX) { maxX = v.X; }
                            if (v.Y < minY) { minY = v.Y; }
                            else if (v.Y > maxY) { maxY = v.Y; }
                        }
                    }
                    else
                    {
                        Vector2 v0 = verts[0];
                        minX = maxX = v0.X * qR - v0.Y * qI;
                        minY = maxY = v0.Y * qR + v0.X * qI;
                        for (int vi = 1; vi < verts.Length; vi++)
                        {
                            Vector2 v = verts[vi];
                            float rx = v.X * qR - v.Y * qI;
                            float ry = v.Y * qR + v.X * qI;
                            if (rx < minX) { minX = rx; }
                            else if (rx > maxX) { maxX = rx; }
                            if (ry < minY) { minY = ry; }
                            else if (ry > maxY) { maxY = ry; }
                        }
                    }

                    float rad = poly.Radius;
                    AABB combined;
                    combined.LowerBound.X = (minX + minPx) - rad;
                    combined.LowerBound.Y = (minY + minPy) - rad;
                    combined.UpperBound.X = (maxX + maxPx) + rad;
                    combined.UpperBound.Y = (maxY + maxPy) + rad;

                    int proxyId = proxies[0].ProxyId;
                    if (containsOrMove != null)
                    {
                        containsOrMove(dtbp!, tree!, proxyId, ref combined, displacement);
                    }
                    else
                    {
                        broadPhase.MoveProxy(proxyId, ref combined, displacement);
                    }
                }
                else if (st == ShapeType.Circle && proxyCount == 1)
                {
                    var circle = (CircleShape)shape;
                    ref Vector2 cPos = ref CircleShapePosition(circle);
                    float rx = identityRot ? cPos.X : (cPos.X * qR - cPos.Y * qI);
                    float ry = identityRot ? cPos.Y : (cPos.Y * qR + cPos.X * qI);
                    float rad = circle.Radius;

                    AABB combined;
                    combined.LowerBound.X = (rx + minPx) - rad;
                    combined.LowerBound.Y = (ry + minPy) - rad;
                    combined.UpperBound.X = (rx + maxPx) + rad;
                    combined.UpperBound.Y = (ry + maxPy) + rad;

                    int proxyId = proxies[0].ProxyId;
                    if (containsOrMove != null)
                    {
                        containsOrMove(dtbp!, tree!, proxyId, ref combined, displacement);
                    }
                    else
                    {
                        broadPhase.MoveProxy(proxyId, ref combined, displacement);
                    }
                }
                else
                {
                    for (int pi = 0; pi < proxyCount; pi++)
                    {
                        int childIdx = proxies[pi].ChildIndex;
                        shape.ComputeAABB(out AABB aabb1, ref xf1, childIdx);
                        shape.ComputeAABB(out AABB aabb2, ref xf2, childIdx);
                        AABB combined;
                        Vector2.Min(ref aabb1.LowerBound, ref aabb2.LowerBound, out combined.LowerBound);
                        Vector2.Max(ref aabb1.UpperBound, ref aabb2.UpperBound, out combined.UpperBound);

                        int proxyId = proxies[pi].ProxyId;
                        if (containsOrMove != null)
                        {
                            containsOrMove(dtbp!, tree!, proxyId, ref combined, displacement);
                        }
                        else
                        {
                            broadPhase.MoveProxy(proxyId, ref combined, displacement);
                        }
                    }
                }
            }
            return;
        }

        float q1R = xf1.q.Real, q1I = xf1.q.Imaginary, p1X = xf1.p.X, p1Y = xf1.p.Y;
        float q2R = xf2.q.Real, q2I = xf2.q.Imaginary, p2X = xf2.p.X, p2Y = xf2.p.Y;

        for (int f = 0; f < fixCount; f++)
        {
            Fixture fix = fixtures[f];
            int proxyCount = fix.ProxyCount;
            if (proxyCount == 0) { continue; }
            FixtureProxy[] proxies = fix.Proxies;
            Shape shape = fix.Shape;
            ShapeType st = shape.ShapeType;

            if (st == ShapeType.Polygon && proxyCount == 1)
            {
                var poly = (PolygonShape)shape;
                ReadOnlySpan<Vector2> verts = CollectionsMarshal.AsSpan(PolygonShapeVertices(poly));
                Vector2 v0 = verts[0];
                float x1 = (v0.X * q1R - v0.Y * q1I) + p1X;
                float y1 = (v0.Y * q1R + v0.X * q1I) + p1Y;
                float x2 = (v0.X * q2R - v0.Y * q2I) + p2X;
                float y2 = (v0.Y * q2R + v0.X * q2I) + p2Y;
                float minX = x1 <= x2 ? x1 : x2;
                float maxX = x1 >= x2 ? x1 : x2;
                float minY = y1 <= y2 ? y1 : y2;
                float maxY = y1 >= y2 ? y1 : y2;

                for (int vi = 1; vi < verts.Length; vi++)
                {
                    Vector2 v = verts[vi];
                    x1 = (v.X * q1R - v.Y * q1I) + p1X;
                    y1 = (v.Y * q1R + v.X * q1I) + p1Y;
                    if (x1 < minX) { minX = x1; }
                    else if (x1 > maxX) { maxX = x1; }
                    if (y1 < minY) { minY = y1; }
                    else if (y1 > maxY) { maxY = y1; }

                    x2 = (v.X * q2R - v.Y * q2I) + p2X;
                    y2 = (v.Y * q2R + v.X * q2I) + p2Y;
                    if (x2 < minX) { minX = x2; }
                    else if (x2 > maxX) { maxX = x2; }
                    if (y2 < minY) { minY = y2; }
                    else if (y2 > maxY) { maxY = y2; }
                }

                float rad = poly.Radius;
                AABB combined;
                combined.LowerBound.X = minX - rad;
                combined.LowerBound.Y = minY - rad;
                combined.UpperBound.X = maxX + rad;
                combined.UpperBound.Y = maxY + rad;

                int proxyId = proxies[0].ProxyId;
                if (containsOrMove != null)
                {
                    containsOrMove(dtbp!, tree!, proxyId, ref combined, displacement);
                }
                else
                {
                    broadPhase.MoveProxy(proxyId, ref combined, displacement);
                }
            }
            else if (st == ShapeType.Circle && proxyCount == 1)
            {
                var circle = (CircleShape)shape;
                ref Vector2 cPos = ref CircleShapePosition(circle);
                float x1 = (cPos.X * q1R - cPos.Y * q1I) + p1X;
                float y1 = (cPos.Y * q1R + cPos.X * q1I) + p1Y;
                float x2 = (cPos.X * q2R - cPos.Y * q2I) + p2X;
                float y2 = (cPos.Y * q2R + cPos.X * q2I) + p2Y;
                float rad = circle.Radius;

                AABB combined;
                combined.LowerBound.X = (x1 <= x2 ? x1 : x2) - rad;
                combined.LowerBound.Y = (y1 <= y2 ? y1 : y2) - rad;
                combined.UpperBound.X = (x1 >= x2 ? x1 : x2) + rad;
                combined.UpperBound.Y = (y1 >= y2 ? y1 : y2) + rad;

                int proxyId = proxies[0].ProxyId;
                if (containsOrMove != null)
                {
                    containsOrMove(dtbp!, tree!, proxyId, ref combined, displacement);
                }
                else
                {
                    broadPhase.MoveProxy(proxyId, ref combined, displacement);
                }
            }
            else
            {
                for (int pi = 0; pi < proxyCount; pi++)
                {
                    int childIdx = proxies[pi].ChildIndex;
                    shape.ComputeAABB(out AABB aabb1, ref xf1, childIdx);
                    shape.ComputeAABB(out AABB aabb2, ref xf2, childIdx);
                    AABB combined;
                    Vector2.Min(ref aabb1.LowerBound, ref aabb2.LowerBound, out combined.LowerBound);
                    Vector2.Max(ref aabb1.UpperBound, ref aabb2.UpperBound, out combined.UpperBound);

                    int proxyId = proxies[pi].ProxyId;
                    if (containsOrMove != null)
                    {
                        containsOrMove(dtbp!, tree!, proxyId, ref combined, displacement);
                    }
                    else
                    {
                        broadPhase.MoveProxy(proxyId, ref combined, displacement);
                    }
                }
            }
        }
    }

    private static void FastIslandSolve(Island island, ref TimeStep step, ref Vector2 gravity)
    {
        float h = step.dt;
        int bodyCount = island.BodyCount;
        int contactCount = island.ContactCount;
        int jointCount = island.JointCount;

        Body[] bodies = island.Bodies;
        Position[] positions = island._positions;
        Velocity[] velocities = island._velocities;
        Contact[] contacts = IslandContacts(island);
        Joint[] joints = IslandJoints(island);
        ContactSolver contactSolver = IslandContactSolver(island);
        ContactManager contactManager = IslandContactManager(island);

        for (int i = 0; i < bodyCount; ++i)
        {
            Body b = bodies[i];
            ref Sweep sw = ref BodySweep(b);
            Vector2 c = sw.C;
            float a = sw.A;
            Vector2 v = BodyLinearVelocity(b);
            float w = BodyAngularVelocity(b);

            sw.C0 = c;
            sw.A0 = a;

            if (BodyTypeField(b) == BodyType.Dynamic)
            {
                if (b.IgnoreGravity)
                {
                    v += h * (BodyInvMass(b) * BodyForce(b));
                }
                else
                {
                    v += h * (gravity * b.GravityScale + BodyInvMass(b) * BodyForce(b));
                }

                w += h * BodyInvI(b) * BodyTorque(b);

                v *= FarseerPhysics.Common.MathUtils.Clamp(1.0f - h * b.LinearDamping, 0.0f, 1.0f);
                w *= FarseerPhysics.Common.MathUtils.Clamp(1.0f - h * b.AngularDamping, 0.0f, 1.0f);
            }

            positions[i].c = c;
            positions[i].a = a;
            velocities[i].v = v;
            velocities[i].w = w;
        }

        SolverData solverData;
        solverData.step = step;
        solverData.positions = positions;
        solverData.velocities = velocities;

        contactSolver.Reset(ref step, contactCount, contacts, positions, velocities,
            contactManager.VelocityConstraintsMultithreadThreshold,
            contactManager.PositionConstraintsMultithreadThreshold);
        contactSolver.InitializeVelocityConstraints();

        if (step.warmStarting)
        {
            contactSolver.WarmStart();
        }

        for (int i = 0; i < jointCount; ++i)
        {
            Joint j = joints[i];
            if (j.Enabled)
            {
                CallJointInitVelocityConstraints(j, ref solverData);
            }
        }

        // Solve velocity constraints (no per-joint Stopwatch QPC syscalls).
        int velIters = step.velocityIterations;
        for (int i = 0; i < velIters; ++i)
        {
            for (int j = 0; j < jointCount; ++j)
            {
                Joint joint = joints[j];
                if (!joint.Enabled) { continue; }
                CallJointSolveVelocityConstraints(joint, ref solverData);
                CallJointValidate(joint, step.inv_dt);
            }

            contactSolver.SolveVelocityConstraints();
        }

        contactSolver.StoreImpulses();

        for (int i = 0; i < bodyCount; ++i)
        {
            Vector2 c = positions[i].c;
            float a = positions[i].a;
            Vector2 v = velocities[i].v;
            float w = velocities[i].w;

            Vector2 translation = h * v;
            if (Vector2.Dot(translation, translation) > Settings.MaxTranslationSquared)
            {
                float ratio = Settings.MaxTranslation / translation.Length();
                v *= ratio;
            }

            float rotation = h * w;
            if (rotation * rotation > Settings.MaxRotationSquared)
            {
                float ratio = Settings.MaxRotation / Math.Abs(rotation);
                w *= ratio;
            }

            c += h * v;
            a += h * w;

            positions[i].c = c;
            positions[i].a = a;
            velocities[i].v = v;
            velocities[i].w = w;
        }

        // Solve position constraints (no per-joint Stopwatch QPC syscalls).
        bool positionSolved = false;
        int posIters = step.positionIterations;
        for (int i = 0; i < posIters; ++i)
        {
            bool contactsOkay = contactSolver.SolvePositionConstraints();

            bool jointsOkay = true;
            for (int j = 0; j < jointCount; ++j)
            {
                Joint joint = joints[j];
                if (!joint.Enabled) { continue; }
                bool jointOkay = CallJointSolvePositionConstraints(joint, ref solverData);
                jointsOkay = jointsOkay && jointOkay;
            }

            if (contactsOkay && jointsOkay)
            {
                positionSolved = true;
                break;
            }
        }

        for (int i = 0; i < bodyCount; ++i)
        {
            Body body = bodies[i];
            ref Sweep sw = ref BodySweep(body);
            sw.C = positions[i].c;
            sw.A = positions[i].a;
            BodyLinearVelocity(body) = velocities[i].v;
            BodyAngularVelocity(body) = velocities[i].w;
            CallBodySyncTransform(body);
        }

        CallIslandReport(island, contactSolver._velocityConstraints);

        if (Settings.AllowSleep)
        {
            float minSleepTime = Settings.MaxFloat;

            for (int i = 0; i < bodyCount; ++i)
            {
                Body b = bodies[i];
                if (BodyTypeField(b) == BodyType.Static) { continue; }

                float angV = BodyAngularVelocity(b);
                Vector2 linV = BodyLinearVelocity(b);
                if (!BodySleepingAllowedField(b) || angV * angV > AngTolSqr || Vector2.Dot(linV, linV) > LinTolSqr)
                {
                    BodySleepTime(b) = 0.0f;
                    minSleepTime = 0.0f;
                }
                else
                {
                    float st = BodySleepTime(b) + h;
                    BodySleepTime(b) = st;
                    if (st < minSleepTime) { minSleepTime = st; }
                }
            }

            if (minSleepTime >= Settings.TimeToSleep && positionSolved)
            {
                for (int i = 0; i < bodyCount; ++i)
                {
                    bodies[i].Awake = false;
                }
            }
        }
    }

    private static bool FastSolve(World world, WorldState state, ref TimeStep step)
    {
        FastSolveCalls++;
        Island island = world.Island;
        ContactManager cm = world.ContactManager;
        List<Body> allBodies = world.BodyList;

        island.Reset(allBodies.Count, cm.ContactCount, world.JointList.Count, cm);

        if (state.FlagsDirty)
        {
            int allCount = allBodies.Count;
            for (int i = 0; i < allCount; i++)
            {
                BodyIsland(allBodies[i]) = false;
            }
            for (Contact c = cm.ContactList.Next; c != cm.ContactList; c = c.Next)
            {
                ContactIslandFlag(c) = false;
            }
            List<Joint> allJoints = world.JointList;
            int jc = allJoints.Count;
            for (int i = 0; i < jc; i++)
            {
                JointIslandFlag(allJoints[i]) = false;
            }
        }

        state.FlagsDirty = true;

        ref Body[] stack = ref WorldStack(world);
        int stackSize = allBodies.Count;
        if (stackSize > stack.Length)
        {
            stack = new Body[Math.Max(stack.Length * 2, stackSize)];
        }

        List<Body> activeBodies = state.EnabledNonStaticBodies;
        int activeCount = activeBodies.Count;
        bool useFastIsland = canFastIslandSolve;
        bool anyAwake = false;

        for (int index = activeCount - 1; index >= 0; index--)
        {
            Body seed = activeBodies[index];
            if (BodyIsland(seed))
            {
                continue;
            }
            if (!BodyAwakeField(seed))
            {
                SleepingBodiesSkipped++;
                continue;
            }
            anyAwake = true;

            island.Clear();
            int stackCount = 0;
            stack[stackCount++] = seed;
            BodyIsland(seed) = true;

            while (stackCount > 0)
            {
                Body b = stack[--stackCount];
                island.Add(b);

                if (!BodyAwakeField(b))
                {
                    BodySleepTime(b) = 0.0f;
                    BodyAwakeField(b) = true;
                }

                if (BodyTypeField(b) == BodyType.Static)
                {
                    continue;
                }

                for (ContactEdge? ce = b.ContactList; ce != null; ce = ce.Next)
                {
                    Contact contact = ce.Contact;
                    if (ContactIslandFlag(contact)) { continue; }
                    if (!contact.Enabled || !contact.IsTouching) { continue; }
                    if (FixtureIsSensorField(contact.FixtureA) || FixtureIsSensorField(contact.FixtureB)) { continue; }

                    island.Add(contact);
                    ContactIslandFlag(contact) = true;

                    Body other = ce.Other;
                    if (BodyIsland(other)) { continue; }

                    stack[stackCount++] = other;
                    BodyIsland(other) = true;
                }

                for (JointEdge? je = b.JointList; je != null; je = je.Next)
                {
                    Joint joint = je.Joint;
                    if (JointIslandFlag(joint)) { continue; }

                    Body? other = je.Other;
                    if (other != null)
                    {
                        if (!BodyEnabledField(other)) { continue; }

                        island.Add(joint);
                        JointIslandFlag(joint) = true;

                        if (BodyIsland(other)) { continue; }

                        stack[stackCount++] = other;
                        BodyIsland(other) = true;
                    }
                    else
                    {
                        island.Add(joint);
                        JointIslandFlag(joint) = true;
                    }
                }
            }

            if (useFastIsland)
            {
                FastIslandSolve(island, ref step, ref world.Gravity);
            }
            else
            {
                island.Solve(ref step, ref world.Gravity);
            }

            int ibCount = island.BodyCount;
            Body[] iBodies = island.Bodies;
            for (int i = 0; i < ibCount; ++i)
            {
                Body b = iBodies[i];
                if (BodyTypeField(b) == BodyType.Static)
                {
                    BodyIsland(b) = false;
                }
            }

            int icCount = island.ContactCount;
            if (icCount > 0)
            {
                Contact[] iContacts = IslandContacts(island);
                for (int i = 0; i < icCount; ++i)
                {
                    ContactIslandFlag(iContacts[i]) = false;
                }
            }

            int ijCount = island.JointCount;
            if (ijCount > 0)
            {
                Joint[] iJoints = IslandJoints(island);
                for (int i = 0; i < ijCount; ++i)
                {
                    JointIslandFlag(iJoints[i]) = false;
                }
            }
        }

        IBroadPhase broadPhase = cm.BroadPhase;
        DynamicTreeBroadPhase? dtbp = broadPhase as DynamicTreeBroadPhase;
        if (anyAwake)
        {
            DynamicTree<FixtureProxy>? tree = dtbp != null ? BpTree(dtbp) : null;
            var containsOrMove = tree != null ? fastContainsOrMove : null;
            bool useFastSync = canFastSyncFixtures;

            for (int i = 0; i < activeCount; i++)
            {
                Body b = activeBodies[i];
                if (!BodyIsland(b)) { continue; }
                BodyIsland(b) = false;

                if (useFastSync)
                {
                    FastSynchronizeFixtures(b, broadPhase, dtbp, tree, containsOrMove);
                }
                else
                {
                    CallBodySyncFixtures(b);
                }
            }
        }

        state.FlagsDirty = false;

        if (canFastUpdatePairs && dtbp != null)
        {
            FastUpdatePairs(dtbp, cm.OnBroadphaseCollision);
        }
        else
        {
            CallContactManagerFindNewContacts(cm);
        }

        return anyAwake;
    }

    private static void FastSolveTOI(World world, WorldState state, ref TimeStep step, ref SolverIterations iterations)
    {
        FastToiCalls++;
        Island island = world.Island;
        ContactManager cm = world.ContactManager;
        island.Reset(2 * Settings.MaxTOIContacts, Settings.MaxTOIContacts, 0, cm);

        ref bool stepComplete = ref WorldStepComplete(world);
        List<Body> activeBodies = state.EnabledNonStaticBodies;
        List<Body> toiTouchedStatics = state.ToiTouchedStatics;

        if (stepComplete)
        {
            if (state.ToiFlagsDirty)
            {
                List<Body> allBodies = world.BodyList;
                for (int i = 0; i < allBodies.Count; i++)
                {
                    Body b = allBodies[i];
                    BodyIsland(b) = false;
                    BodySweep(b).Alpha0 = 0.0f;
                }
                toiTouchedStatics.Clear();
                state.ToiFlagsDirty = false;
            }
            else
            {
                for (int i = 0; i < activeBodies.Count; i++)
                {
                    Body b = activeBodies[i];
                    BodyIsland(b) = false;
                    BodySweep(b).Alpha0 = 0.0f;
                }
                for (int i = 0; i < toiTouchedStatics.Count; i++)
                {
                    Body s = toiTouchedStatics[i];
                    BodyIsland(s) = false;
                    BodySweep(s).Alpha0 = 0.0f;
                }
                toiTouchedStatics.Clear();
            }

            for (Contact c = cm.ContactList.Next; c != cm.ContactList; c = c.Next)
            {
                ContactIslandFlag(c) = false;
                ContactToiFlag(c) = false;
                ContactToiCount(c) = 0;
                ContactToi(c) = 1.0f;
            }
        }

        ref TOIInput toiInput = ref WorldToiInput(world);
        IBroadPhase broadPhase = cm.BroadPhase;
        DynamicTreeBroadPhase? dtbp = broadPhase as DynamicTreeBroadPhase;
        DynamicTree<FixtureProxy>? tree = dtbp != null ? BpTree(dtbp) : null;
        var containsOrMove = tree != null ? fastContainsOrMove : null;
        bool useFastSync = canFastSyncFixtures;
        bool inlineContactUpdate = canFastContactUpdate;

        for (; ; )
        {
            Contact? minContact = null;
            float minAlpha = 1.0f;

            for (Contact c = cm.ContactList.Next; c != cm.ContactList; c = c.Next)
            {
                if (!c.Enabled) { continue; }
                if (ContactToiCount(c) > Settings.MaxSubSteps) { continue; }

                float alpha;
                if (ContactToiFlag(c))
                {
                    alpha = ContactToi(c);
                }
                else
                {
                    Fixture fA = c.FixtureA;
                    Fixture fB = c.FixtureB;
                    if (FixtureIsSensorField(fA) || FixtureIsSensorField(fB)) { continue; }

                    Body bA = fA.Body;
                    Body bB = fB.Body;
                    BodyType typeA = BodyTypeField(bA);
                    BodyType typeB = BodyTypeField(bB);

                    bool activeA = BodyAwakeField(bA) && typeA != BodyType.Static;
                    bool activeB = BodyAwakeField(bB) && typeB != BodyType.Static;
                    if (!activeA && !activeB) { continue; }

                    bool collideA = (bA.IsBullet || typeA != BodyType.Dynamic) && !bA.IgnoreCCD;
                    bool collideB = (bB.IsBullet || typeB != BodyType.Dynamic) && !bB.IgnoreCCD;
                    if (!collideA && !collideB) { continue; }

                    ref Sweep swA = ref BodySweep(bA);
                    ref Sweep swB = ref BodySweep(bB);
                    float alpha0 = swA.Alpha0;

                    if (swA.Alpha0 < swB.Alpha0)
                    {
                        alpha0 = swB.Alpha0;
                        swA.Advance(alpha0);
                        if (typeA == BodyType.Static) { toiTouchedStatics.Add(bA); }
                    }
                    else if (swB.Alpha0 < swA.Alpha0)
                    {
                        alpha0 = swA.Alpha0;
                        swB.Advance(alpha0);
                        if (typeB == BodyType.Static) { toiTouchedStatics.Add(bB); }
                    }

                    FillDistanceProxy(ref toiInput.ProxyA, fA.Shape, c.ChildIndexA, ref scratchVertsA);
                    FillDistanceProxy(ref toiInput.ProxyB, fB.Shape, c.ChildIndexB, ref scratchVertsB);
                    toiInput.SweepA = swA;
                    toiInput.SweepB = swB;
                    toiInput.TMax = 1.0f;

                    TimeOfImpact.CalculateTimeOfImpact(out TOIOutput output, ref toiInput);

                    float beta = output.T;
                    alpha = output.State == TOIOutputState.Touching
                        ? Math.Min(alpha0 + (1.0f - alpha0) * beta, 1.0f)
                        : 1.0f;

                    ContactToi(c) = alpha;
                    ContactToiFlag(c) = true;
                }

                if (alpha < minAlpha)
                {
                    minContact = c;
                    minAlpha = alpha;
                }
            }

            if (minContact == null || 1.0f - 10.0f * Settings.Epsilon < minAlpha)
            {
                stepComplete = true;
                break;
            }

            Body bA0 = minContact.FixtureA.Body;
            Body bB0 = minContact.FixtureB.Body;

            Sweep backup1 = BodySweep(bA0);
            Sweep backup2 = BodySweep(bB0);

            CallBodyAdvance(bA0, minAlpha);
            CallBodyAdvance(bB0, minAlpha);

            if (inlineContactUpdate) { FastContactUpdate(minContact, cm); }
            else { CallContactUpdate(minContact, cm); }

            ContactToiFlag(minContact) = false;
            ++ContactToiCount(minContact);

            if (!minContact.Enabled || !minContact.IsTouching)
            {
                minContact.Enabled = false;
                BodySweep(bA0) = backup1;
                BodySweep(bB0) = backup2;
                CallBodySyncTransform(bA0);
                CallBodySyncTransform(bB0);
                continue;
            }

            if (BodyTypeField(bA0) == BodyType.Static) { toiTouchedStatics.Add(bA0); }
            if (BodyTypeField(bB0) == BodyType.Static) { toiTouchedStatics.Add(bB0); }

            bA0.Awake = true;
            bB0.Awake = true;

            island.Clear();
            island.Add(bA0);
            island.Add(bB0);
            island.Add(minContact);

            BodyIsland(bA0) = true;
            BodyIsland(bB0) = true;
            ContactIslandFlag(minContact) = true;

            for (int i = 0; i < 2; ++i)
            {
                Body body = i == 0 ? bA0 : bB0;
                if (BodyTypeField(body) == BodyType.Dynamic)
                {
                    for (ContactEdge? ce = body.ContactList; ce != null; ce = ce.Next)
                    {
                        Contact contact = ce.Contact;
                        if (island.BodyCount == island.BodyCapacity) { break; }
                        if (island.ContactCount == island.ContactCapacity) { break; }
                        if (ContactIslandFlag(contact)) { continue; }

                        Body other = ce.Other;
                        if (BodyTypeField(other) == BodyType.Dynamic && !body.IsBullet && !other.IsBullet)
                        {
                            continue;
                        }
                        if (FixtureIsSensorField(contact.FixtureA) || FixtureIsSensorField(contact.FixtureB))
                        {
                            continue;
                        }

                        Sweep backup = BodySweep(other);
                        if (!BodyIsland(other))
                        {
                            CallBodyAdvance(other, minAlpha);
                        }

                        if (inlineContactUpdate) { FastContactUpdate(contact, cm); }
                        else { CallContactUpdate(contact, cm); }

                        if (!contact.Enabled || !contact.IsTouching)
                        {
                            BodySweep(other) = backup;
                            CallBodySyncTransform(other);
                            continue;
                        }

                        ContactIslandFlag(contact) = true;
                        island.Add(contact);

                        if (BodyIsland(other)) { continue; }

                        BodyIsland(other) = true;
                        if (BodyTypeField(other) != BodyType.Static)
                        {
                            other.Awake = true;
                        }
                        else
                        {
                            toiTouchedStatics.Add(other);
                        }
                        island.Add(other);
                    }
                }
            }

            TimeStep subStep;
            subStep.positionIterations = iterations.TOIPositionIterations;
            subStep.velocityIterations = iterations.TOIVelocityIterations;
            subStep.dt = (1.0f - minAlpha) * step.dt;
            subStep.inv_dt = 1.0f / subStep.dt;
            subStep.dtRatio = 1.0f;
            subStep.warmStarting = false;
            CallIslandSolveTOI(island, ref subStep, bA0.IslandIndex, bB0.IslandIndex);

            int ibCount = island.BodyCount;
            Body[] iBodies = island.Bodies;
            for (int i = 0; i < ibCount; ++i)
            {
                Body body = iBodies[i];
                BodyIsland(body) = false;
                if (BodyTypeField(body) != BodyType.Dynamic) { continue; }

                if (useFastSync)
                {
                    FastSynchronizeFixtures(body, broadPhase, dtbp, tree, containsOrMove);
                }
                else
                {
                    CallBodySyncFixtures(body);
                }

                for (ContactEdge? ce = body.ContactList; ce != null; ce = ce.Next)
                {
                    ContactToiFlag(ce.Contact) = false;
                    ContactIslandFlag(ce.Contact) = false;
                }
            }

            if (canFastUpdatePairs && dtbp != null)
            {
                FastUpdatePairs(dtbp, cm.OnBroadphaseCollision);
            }
            else
            {
                CallContactManagerFindNewContacts(cm);
            }
        }

        state.FlagsDirty = true;
        if (state.ContactStamps.Count > 0) { state.ContactStamps.Clear(); }
    }

    private static void FastClearForces(World world, WorldState state)
    {
        FastClearForcesCalls++;
        if (!forceTrackingPatched)
        {
            List<Body> allBodies = world.BodyList;
            int total = allBodies.Count;
            for (int i = 0; i < total; i++)
            {
                Body b = allBodies[i];
                BodyForce(b) = Vector2.Zero;
                BodyTorque(b) = 0.0f;
            }
            return;
        }

        List<Body> active = state.EnabledNonStaticBodies;
        int count = active.Count;
        for (int i = 0; i < count; i++)
        {
            Body b = active[i];
            if (!BodyAwakeField(b)) { continue; }
            BodyForce(b) = Vector2.Zero;
            BodyTorque(b) = 0.0f;
        }

        List<Body> dirtyDisabled = state.DirtyDisabledForceBodies;
        int dCount = dirtyDisabled.Count;
        if (dCount > 0)
        {
            for (int i = 0; i < dCount; i++)
            {
                Body b = dirtyDisabled[i];
                BodyForce(b) = Vector2.Zero;
                BodyTorque(b) = 0.0f;
            }
            dirtyDisabled.Clear();
        }
    }

    private static bool Pre_World_ClearForces(World __instance)
    {
        if (!forceTrackingPatched) { return true; }
        WorldState state = EnsureSynced(__instance);
        FastClearForces(__instance, state);
        return false;
    }

    private static bool Pre_World_Step(World __instance, float dt, ref SolverIterations iterations)
    {
        if (!canFastWorldStep) { return true; }
        if (__instance.IsLocked)
        {
            throw new WorldLockedException("Cannot take a time step when the World is locked.");
        }
        if (!__instance.Enabled)
        {
            return false;
        }

        FastStepCalls++;

#if CLIENT
        bool diag = GameMain.ShowPerf;
        Stopwatch? watch = diag ? WorldWatch(__instance) : null;
        if (watch != null) { watch.Start(); }
#endif

        __instance.ProcessChanges();

#if CLIENT
        if (watch != null)
        {
            WorldAddRemoveTime(__instance) = TimeSpan.FromTicks(watch.Elapsed.Ticks);
        }
#endif

        WorldState state = EnsureSynced(__instance);

        ref bool hasNewFixture = ref WorldHasNewFixture(__instance);
        if (hasNewFixture)
        {
            if (canFastUpdatePairs && __instance.ContactManager.BroadPhase is DynamicTreeBroadPhase dtbp)
            {
                FastUpdatePairs(dtbp, __instance.ContactManager.OnBroadphaseCollision);
            }
            else
            {
                CallContactManagerFindNewContacts(__instance.ContactManager);
            }
            hasNewFixture = false;
        }

#if CLIENT
        if (watch != null)
        {
            WorldNewContactsTime(__instance) = TimeSpan.FromTicks(watch.Elapsed.Ticks) - WorldAddRemoveTime(__instance);
        }
#endif

        TimeStep step;
        step.positionIterations = iterations.PositionIterations;
        step.velocityIterations = iterations.VelocityIterations;
        step.dt = dt;
        step.inv_dt = (dt > 0.0f) ? (1.0f / dt) : 0.0f;
        step.dtRatio = WorldInvDt0(__instance) * dt;
        step.warmStarting = true;

        WorldIsLocked(__instance) = true;
        try
        {
            List<Controller> controllers = __instance.ControllerList;
            int ctrlCount = controllers.Count;
            if (ctrlCount > 0)
            {
                for (int i = 0; i < ctrlCount; i++)
                {
                    controllers[i].Update(dt);
                }
            }

#if CLIENT
            if (watch != null)
            {
                WorldControllersUpdateTime(__instance) = TimeSpan.FromTicks(watch.Elapsed.Ticks) - (WorldAddRemoveTime(__instance) + WorldNewContactsTime(__instance));
            }
#endif

            if (canFastCollide)
            {
                FastCollide(__instance.ContactManager, state);
            }
            else
            {
                CallContactManagerCollide(__instance.ContactManager);
            }

#if CLIENT
            if (watch != null)
            {
                WorldContactsUpdateTime(__instance) = TimeSpan.FromTicks(watch.Elapsed.Ticks) - (WorldAddRemoveTime(__instance) + WorldNewContactsTime(__instance) + WorldControllersUpdateTime(__instance));
            }
#endif

            bool anyAwake = true;
            if (WorldStepComplete(__instance) && step.dt > 0.0f)
            {
                anyAwake = FastSolve(__instance, state, ref step);
            }

#if CLIENT
            if (watch != null)
            {
                WorldSolveUpdateTime(__instance) = TimeSpan.FromTicks(watch.Elapsed.Ticks) - (WorldAddRemoveTime(__instance) + WorldNewContactsTime(__instance) + WorldControllersUpdateTime(__instance) + WorldContactsUpdateTime(__instance));
            }
#endif

            if (Settings.ContinuousPhysics && step.dt > 0.0f)
            {
                if (!anyAwake && WorldStepComplete(__instance))
                {
                    FastToiAsleepSkips++;
                }
                else
                {
                    FastSolveTOI(__instance, state, ref step, ref iterations);
                }
            }

#if CLIENT
            if (watch != null)
            {
                WorldContinuousPhysicsTime(__instance) = TimeSpan.FromTicks(watch.Elapsed.Ticks) - (WorldAddRemoveTime(__instance) + WorldNewContactsTime(__instance) + WorldControllersUpdateTime(__instance) + WorldContactsUpdateTime(__instance) + WorldSolveUpdateTime(__instance));
            }
#endif

            if (step.dt > 0.0f)
            {
                var fluid = __instance.Fluid;
                if (fluid.ParticlesCount > 0 || fluid.ElasticityEnabled || fluid.PlasticityEnabled)
                {
                    fluid.Update(dt);
                }
            }

            if (Settings.AutoClearForces)
            {
                if (canFastClearForces)
                {
                    FastClearForces(__instance, state);
                }
                else
                {
                    __instance.ClearForces();
                }
            }
        }
        finally
        {
            WorldIsLocked(__instance) = false;
        }

        if (step.dt > 0.0f)
        {
            WorldInvDt0(__instance) = step.inv_dt;
        }

#if CLIENT
        if (watch != null)
        {
            watch.Stop();
            WorldUpdateTime(__instance) = TimeSpan.FromTicks(watch.ElapsedTicks);
            watch.Reset();
        }
#endif

        return false;
    }
}
