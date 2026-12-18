using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
#if CLIENT
using Barotrauma.SpriteDeformations;
#endif
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class RagdollAndSimplePhysicsOpt : ITurboModule
{
    private static AccessTools.FieldRef<Ragdoll, Hull?>? ragdollCurrentHullRef;
    private static AccessTools.FieldRef<Ragdoll, Character>? ragdollCharacterRef;
    private static AccessTools.FieldRef<Ragdoll, Limb[]?>? ragdollLimbsRef;
    private static AccessTools.FieldRef<Ragdoll, float>? ragdollFlowStunToleranceRef;
    private static AccessTools.FieldRef<Ragdoll, float>? ragdollFlowForceToleranceRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollInWaterRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollHeadInWaterRef;
    private static AccessTools.FieldRef<Ragdoll, float>? ragdollSurfaceYRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollCollisionsDisabledRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollLevitatingColliderRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollOnGroundRef;
    private static AccessTools.FieldRef<Ragdoll, Direction>? ragdollDirRef;
    private static AccessTools.FieldRef<Ragdoll, float>? ragdollStrongestImpactRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollShouldHangWithRopeRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollIsHangingWithRopeRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollShouldHoldToRopeRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollIsHoldingToRopeRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollShouldBeDraggedWithRopeRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollIsDraggedWithRopeRef;
    private static AccessTools.FieldRef<Ragdoll, Fixture?>? ragdollFloorFixtureRef;
    private static AccessTools.FieldRef<Ragdoll, Vector2>? ragdollFloorNormalRef;
    private static AccessTools.FieldRef<Ragdoll, float>? ragdollStandOnFloorYRef;
    private static AccessTools.FieldRef<Ragdoll, Vector2>? ragdollTargetMovementRef;
    private static AccessTools.FieldRef<Ragdoll, Vector2>? ragdollLastFloorCheckPosRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollLastFloorCheckIgnoreStairsRef;
    private static AccessTools.FieldRef<Ragdoll, bool>? ragdollLastFloorCheckIgnorePlatformsRef;
    private static AccessTools.FieldRef<Ragdoll, float>? ragdollFloorYCheckTimerRef;
    private static Func<Ragdoll, int>? ragdollGetImpactQueueCount;

    private static Func<AnimController, int>? animGetTempAnimCount;
    private static Action<AnimController>? animUpdateTempAnims;
    private static Action<AnimController, float>? animUpdateAnimVirtual;
    private static Action<AnimController>? animCheckRopeState;

    private sealed class SimpleRagdollState
    {
        public bool LimbsGluedValid;
        public Vector2 LastGluedColliderPos;
        public Submarine? LastGluedColliderSub;
        public Limb[]? LastGluedLimbs;

        public bool LastHullValid;
        public Vector2 LastHullSimPos;
        public Vector2 LastHullSubPos;
        public Hull? LastHull;
        public Submarine? LastHullCharSub;

        public Hull? LastFloorHull;
        public Fixture? LastFloorFixture;

        public bool SleptByOpt;
        public int SettledTicks;
        public Vector2 LastSettledSimPos;
        public float LastSettledTargetY;
        public float LastSimPosY = float.NaN;
        public Hull? SleepHull;
        public PhysicsBody? SleepCollider;

        public void WakeCollider(Ragdoll? ragdoll = null)
        {
            bool wasSlept = SleptByOpt;
            SleptByOpt = false;
            SettledTicks = 0;
            LastSimPosY = float.NaN;

            Body? prevBody = SleepCollider?.FarseerBody;
            if (prevBody != null)
            {
                FarseerPhysicsOpt.WakeBodyIfAsleep(prevBody);
            }
            Body? curBody = ragdoll?.Collider?.FarseerBody;
            if (curBody != null && !ReferenceEquals(curBody, prevBody))
            {
                FarseerPhysicsOpt.WakeBodyIfAsleep(curBody);
            }
            SleepCollider = null;
            SleepHull = null;
            if (wasSlept)
            {
                SimpleColliderWakes++;
            }
        }

        public void Invalidate(bool wakeCollider, Ragdoll? ragdoll = null)
        {
            LimbsGluedValid = false;
            LastHullValid = false;
            LastFloorHull = null;
            LastFloorFixture = null;
            SettledTicks = 0;
            LastSimPosY = float.NaN;
            if (wakeCollider && SleptByOpt)
            {
                WakeCollider(ragdoll);
            }
        }
    }

    private static readonly ConditionalWeakTable<Ragdoll, SimpleRagdollState> simpleStates = new();

    private struct FloorRayState
    {
        public Ragdoll? Instance;
        public Character? Character;
        public Vector2 ColliderBottomDisplay;
        public Fixture? StandOnFloorFixture;
        public float StandOnFloorFraction;
        public float ClosestFraction;
        public bool InWater;
        public bool IgnoreStairs;
    }

    [ThreadStatic]
    private static FloorRayState floorRayState;

    private static readonly Func<Fixture, Vector2, Vector2, float, float> floorRayCallback = FloorRayCastCallback;

    private static AccessTools.FieldRef<AnimController, float>? animDeathAnimTimerRef;
    private static AccessTools.FieldRef<HumanoidAnimController, bool>? humSwimmingRef;
    private static AccessTools.FieldRef<HumanoidAnimController, float>? humMovementLerpRef;
    private static AccessTools.FieldRef<HumanoidAnimController, float>? humFallingProneAnimTimerRef;
    private static AccessTools.FieldRef<Limb, float>? limbReEnableTimerRef;

#if CLIENT
    private static Action<Ragdoll, float, float>? updateNetPlayerPosProjSpecific;
    private static Action<Ragdoll, Limb, Hull>? ragdollSplashDelegate;
    private static bool netPlayerPosTranspilerApplied;
#endif

#if SERVER
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<Position>k__BackingField")]
    private static extern ref Vector2 PosInfoPosition(PosInfo info);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<Rotation>k__BackingField")]
    private static extern ref float? PosInfoRotation(PosInfo info);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<LinearVelocity>k__BackingField")]
    private static extern ref Vector2 PosInfoLinearVelocity(PosInfo info);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<AngularVelocity>k__BackingField")]
    private static extern ref float? PosInfoAngularVelocity(PosInfo info);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Timestamp")]
    private static extern ref float PosInfoTimestamp(PosInfo info);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "ID")]
    private static extern ref ushort PosInfoId(PosInfo info);

    private static MethodInfo? trackedLimbUpdateProjSpecific;
    private static bool canFastLimbUpdateProjSpecific;
    private const int PosInfoPoolMax = 256;
    private static PosInfo?[]? posInfoPool;
    private static int posInfoPoolCount;
#endif

    private static bool patched;
    private static int patchedCount;
    private static bool updateRagdollTranspilerApplied;
    private static bool findHullGuardApplied;
    private static bool clampVelGuardApplied;
    private static bool sleepGuardApplied;
    private static MethodInfo? trackedGetFloorY;
    private static MethodInfo? trackedRefreshFloorY;
    private static MethodInfo? trackedUpdateTempAnims;
    private static MethodInfo? trackedCheckRopeState;
    private static MethodInfo? trackedGetJointBetweenLimbs;
    private static MethodInfo? trackedGetJoint;
    private static bool canFastGetFloorY;
    private static bool canFastRefreshFloorY;
    private static bool canFastUpdateAnimations;
    private static bool canFastGetJointBetweenLimbs;
    private static bool canFastGetJoint;

    internal static long HullFlowCalls;
    internal static long HullFlowZeroFastExits;
    internal static long PreventOutsideCalls;
    internal static long NetPlayerPosCalls;
    internal static long NetPlayerPosEmptyFastExits;
    internal static long SimpleAnimFastPaths;
    internal static long SkippedGluedLimbTransforms;
    internal static long SkippedGluedLimbLoops;
    internal static long SkippedRedundantVelWrites;
    internal static long SkippedRedundantClampWrites;
    internal static long SkippedEmptyTempAnims;
    internal static long SkippedIdleRopeChecks;
    internal static long SkippedSimpleCheckDist;
    internal static long SkippedSimpleFindHull;
    internal static long SkippedStationaryFloorRays;
    internal static long SimpleColliderSleeps;
    internal static long SimpleColliderSleepTicks;
    internal static long SimpleColliderWakes;
    internal static long SimpleRagdollLimbLoops;
    internal static long SkippedSimpleLimbFindHulls;
    internal static long SkippedSimpleLimbUpdates;
    internal static long ProjSpecificFastCalls;
    internal static long GetFloorYCalls;
    internal static long GetJointBetweenLimbsCalls;
    internal static long GetJointCalls;
#if SERVER
    internal static long LimbPosInfoRecycled;
#endif

    public string Name => "RagdollAndSimplePhysicsOpt";
    public int PatchedCount => patchedCount;
    internal static bool UpdateRagdollTranspilerApplied => updateRagdollTranspilerApplied;
    internal static bool FindHullGuardApplied => findHullGuardApplied;
    internal static bool ClampVelGuardApplied => clampVelGuardApplied;
    internal static bool SleepGuardApplied => sleepGuardApplied;
#if CLIENT
    internal static bool NetPlayerPosTranspilerApplied => netPlayerPosTranspilerApplied;
#endif

    private static void RefreshExternalPatchSafety()
    {
        canFastGetFloorY = PatchSafety.HasOnlyKnownPatches(trackedGetFloorY, PatchAllow.LuaCs);
        canFastRefreshFloorY = PatchSafety.HasOnlyKnownPatches(trackedRefreshFloorY, PatchAllow.LuaCs);
        canFastUpdateAnimations =
            animGetTempAnimCount != null &&
            animUpdateTempAnims != null &&
            animUpdateAnimVirtual != null &&
            animCheckRopeState != null &&
            PatchSafety.HasOnlyKnownPatches(trackedUpdateTempAnims, PatchAllow.LuaCs) &&
            PatchSafety.HasOnlyKnownPatches(trackedCheckRopeState, PatchAllow.LuaCs);
        canFastGetJointBetweenLimbs = PatchSafety.HasOnlyKnownPatches(trackedGetJointBetweenLimbs, PatchAllow.LuaCs);
        canFastGetJoint = PatchSafety.HasOnlyKnownPatches(trackedGetJoint, PatchAllow.LuaCs);
#if SERVER
        canFastLimbUpdateProjSpecific = PatchSafety.HasOnlyKnownPatches(trackedLimbUpdateProjSpecific, PatchAllow.LuaCs);
#endif
    }

    private static Func<TOwner, int>? BuildCollectionCountGetter<TOwner>(FieldInfo collectionField, string methodName)
    {
        MethodInfo? getCount = AccessTools.PropertyGetter(collectionField.FieldType, "Count");
        if (getCount == null || getCount.ReturnType != typeof(int)) { return null; }

        var dm = new DynamicMethod(
            methodName,
            typeof(int),
            new[] { typeof(TOwner) },
            typeof(TOwner),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locCol = il.DeclareLocal(collectionField.FieldType);
        Label lblZero = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, collectionField);
        il.Emit(OpCodes.Stloc, locCol);

        il.Emit(OpCodes.Ldloc, locCol);
        il.Emit(OpCodes.Brfalse_S, lblZero);

        il.Emit(OpCodes.Ldloc, locCol);
        il.Emit(OpCodes.Callvirt, getCount);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblZero);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<TOwner, int>)dm.CreateDelegate(typeof(Func<TOwner, int>));
    }

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;
        updateRagdollTranspilerApplied = false;
        findHullGuardApplied = false;
        clampVelGuardApplied = false;
        sleepGuardApplied = false;
#if CLIENT
        netPlayerPosTranspilerApplied = false;
#endif

        try
        {
            ragdollCurrentHullRef = AccessTools.FieldRefAccess<Ragdoll, Hull?>("currentHull");
            ragdollCharacterRef = AccessTools.FieldRefAccess<Ragdoll, Character>("character");
            ragdollLimbsRef = AccessTools.FieldRefAccess<Ragdoll, Limb[]?>("limbs");
            ragdollFlowStunToleranceRef = AccessTools.FieldRefAccess<Ragdoll, float>("flowStunTolerance");
            ragdollFlowForceToleranceRef = AccessTools.FieldRefAccess<Ragdoll, float>("flowForceTolerance");
            ragdollInWaterRef = AccessTools.FieldRefAccess<Ragdoll, bool>("inWater");
            ragdollHeadInWaterRef = AccessTools.FieldRefAccess<Ragdoll, bool>("headInWater");
            ragdollSurfaceYRef = AccessTools.FieldRefAccess<Ragdoll, float>("surfaceY");
            ragdollCollisionsDisabledRef = AccessTools.FieldRefAccess<Ragdoll, bool>("collisionsDisabled");
            ragdollLevitatingColliderRef = AccessTools.FieldRefAccess<Ragdoll, bool>("levitatingCollider");
            ragdollOnGroundRef = AccessTools.FieldRefAccess<Ragdoll, bool>("onGround");
            ragdollDirRef = AccessTools.FieldRefAccess<Ragdoll, Direction>("dir");
            ragdollStrongestImpactRef = AccessTools.FieldRefAccess<Ragdoll, float>("strongestImpact");
            ragdollShouldHangWithRopeRef = AccessTools.FieldRefAccess<Ragdoll, bool>("shouldHangWithRope");
            ragdollIsHangingWithRopeRef = AccessTools.FieldRefAccess<Ragdoll, bool>("<IsHangingWithRope>k__BackingField");
            ragdollShouldHoldToRopeRef = AccessTools.FieldRefAccess<Ragdoll, bool>("shouldHoldToRope");
            ragdollIsHoldingToRopeRef = AccessTools.FieldRefAccess<Ragdoll, bool>("<IsHoldingToRope>k__BackingField");
            ragdollShouldBeDraggedWithRopeRef = AccessTools.FieldRefAccess<Ragdoll, bool>("shouldBeDraggedWithRope");
            ragdollIsDraggedWithRopeRef = AccessTools.FieldRefAccess<Ragdoll, bool>("<IsDraggedWithRope>k__BackingField");
            ragdollFloorFixtureRef = AccessTools.FieldRefAccess<Ragdoll, Fixture?>("floorFixture");
            ragdollFloorNormalRef = AccessTools.FieldRefAccess<Ragdoll, Vector2>("floorNormal");
            ragdollStandOnFloorYRef = AccessTools.FieldRefAccess<Ragdoll, float>("standOnFloorY");
            ragdollTargetMovementRef = AccessTools.FieldRefAccess<Ragdoll, Vector2>("targetMovement");
            ragdollLastFloorCheckPosRef = AccessTools.FieldRefAccess<Ragdoll, Vector2>("lastFloorCheckPos");
            ragdollLastFloorCheckIgnoreStairsRef = AccessTools.FieldRefAccess<Ragdoll, bool>("lastFloorCheckIgnoreStairs");
            ragdollLastFloorCheckIgnorePlatformsRef = AccessTools.FieldRefAccess<Ragdoll, bool>("lastFloorCheckIgnorePlatforms");
            ragdollFloorYCheckTimerRef = AccessTools.FieldRefAccess<Ragdoll, float>("floorYCheckTimer");

            FieldInfo? impactQueueField = AccessTools.Field(typeof(Ragdoll), "impactQueue");
            if (impactQueueField != null)
            {
                ragdollGetImpactQueueCount = BuildCollectionCountGetter<Ragdoll>(impactQueueField, "BaroTurbo_GetImpactQueueCount");
            }

            animDeathAnimTimerRef = AccessTools.FieldRefAccess<AnimController, float>("deathAnimTimer");
            humSwimmingRef = AccessTools.FieldRefAccess<HumanoidAnimController, bool>("swimming");
            humMovementLerpRef = AccessTools.FieldRefAccess<HumanoidAnimController, float>("movementLerp");
            humFallingProneAnimTimerRef = AccessTools.FieldRefAccess<HumanoidAnimController, float>("fallingProneAnimTimer");
            limbReEnableTimerRef = AccessTools.FieldRefAccess<Limb, float>("reEnableTimer");
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt field bind failed: {ex.Message}");
            OnUnpatched();
            return;
        }

        try
        {
            MethodInfo? mFlow = AccessTools.Method(typeof(Ragdoll), "UpdateHullFlowForces", new[] { typeof(float) });
            if (mFlow != null)
            {
                harmony.Patch(
                    mFlow,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_Ragdoll_UpdateHullFlowForces)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (UpdateHullFlowForces) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mPrevent = AccessTools.Method(typeof(Ragdoll), "PreventOutsideCollision", Type.EmptyTypes);
            if (mPrevent != null)
            {
                harmony.Patch(
                    mPrevent,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_Ragdoll_PreventOutsideCollision)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (PreventOutsideCollision) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mGetFloorY = AccessTools.Method(typeof(Ragdoll), "GetFloorY", new[] { typeof(Vector2), typeof(bool) });
            if (mGetFloorY != null &&
                ragdollFloorFixtureRef != null &&
                ragdollFloorNormalRef != null &&
                ragdollStandOnFloorYRef != null &&
                ragdollTargetMovementRef != null)
            {
                trackedGetFloorY = mGetFloorY;
                harmony.Patch(
                    mGetFloorY,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_Ragdoll_GetFloorY)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (GetFloorY) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mRefreshFloorY = AccessTools.Method(typeof(Ragdoll), "RefreshFloorY", new[] { typeof(float), typeof(bool) });
            MethodInfo? mForceRefreshFloorY = AccessTools.Method(typeof(Ragdoll), nameof(Ragdoll.ForceRefreshFloorY), Type.EmptyTypes);
            MethodInfo? mSetSimplePhys = AccessTools.PropertySetter(typeof(Ragdoll), nameof(Ragdoll.SimplePhysicsEnabled));
            if (mRefreshFloorY != null &&
                ragdollLastFloorCheckPosRef != null &&
                ragdollLastFloorCheckIgnoreStairsRef != null &&
                ragdollLastFloorCheckIgnorePlatformsRef != null &&
                ragdollFloorYCheckTimerRef != null)
            {
                trackedRefreshFloorY = mRefreshFloorY;
                harmony.Patch(
                    mRefreshFloorY,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_Ragdoll_RefreshFloorY)) { priority = Priority.Last });
                count++;
            }
            if (mForceRefreshFloorY != null)
            {
                harmony.Patch(
                    mForceRefreshFloorY,
                    postfix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Post_Ragdoll_ForceRefreshFloorY)));
                count++;
            }
            if (mSetSimplePhys != null)
            {
                harmony.Patch(
                    mSetSimplePhys,
                    postfix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Post_Ragdoll_SetSimplePhysicsEnabled)));
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (RefreshFloorY/SimplePhys) bind failed: {ex.Message}");
        }

        try
        {
            FieldInfo? tempAnimsField = AccessTools.Field(typeof(AnimController), "tempAnimations");
            MethodInfo? mUpdateAnims = AccessTools.Method(typeof(AnimController), nameof(AnimController.UpdateAnimations), new[] { typeof(float) });
            MethodInfo? mUpdateTemp = AccessTools.Method(typeof(AnimController), "UpdateTemporaryAnimations", Type.EmptyTypes);
            MethodInfo? mUpdateAnimBase = AccessTools.Method(typeof(AnimController), "UpdateAnim", new[] { typeof(float) });
            MethodInfo? mCheckRope = AccessTools.Method(typeof(AnimController), "CheckRopeState", Type.EmptyTypes);
            if (tempAnimsField != null && mUpdateAnims != null && mUpdateTemp != null && mUpdateAnimBase != null && mCheckRope != null)
            {
                animGetTempAnimCount = BuildCollectionCountGetter<AnimController>(tempAnimsField, "BaroTurbo_GetTempAnimCount");
                animUpdateTempAnims = AccessTools.MethodDelegate<Action<AnimController>>(mUpdateTemp);
                animUpdateAnimVirtual = AccessTools.MethodDelegate<Action<AnimController, float>>(mUpdateAnimBase);
                animCheckRopeState = AccessTools.MethodDelegate<Action<AnimController>>(mCheckRope);
                trackedUpdateTempAnims = mUpdateTemp;
                trackedCheckRopeState = mCheckRope;
                if (animGetTempAnimCount != null && animUpdateTempAnims != null && animUpdateAnimVirtual != null && animCheckRopeState != null)
                {
                    harmony.Patch(
                        mUpdateAnims,
                        prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_AnimController_UpdateAnimations)) { priority = Priority.Last });
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            animGetTempAnimCount = null;
            animUpdateTempAnims = null;
            animUpdateAnimVirtual = null;
            animCheckRopeState = null;
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (AnimController.UpdateAnimations) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mGetJointBetween = AccessTools.Method(typeof(AnimController), "GetJointBetweenLimbs", new[] { typeof(LimbType), typeof(LimbType) });
            if (mGetJointBetween != null)
            {
                trackedGetJointBetweenLimbs = mGetJointBetween;
                harmony.Patch(
                    mGetJointBetween,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_AnimController_GetJointBetweenLimbs)) { priority = Priority.Last });
                count++;
            }

            MethodInfo? mGetJoint = AccessTools.Method(typeof(AnimController), "GetJoint", new[] { typeof(LimbType), typeof(IEnumerable<LimbType>) });
            if (mGetJoint != null)
            {
                trackedGetJoint = mGetJoint;
                harmony.Patch(
                    mGetJoint,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_AnimController_GetJoint)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (GetJointBetweenLimbs/GetJoint) bind failed: {ex.Message}");
        }

#if SERVER
        try
        {
            MethodInfo? mLimbUpdateProj = AccessTools.Method(typeof(Limb), "UpdateProjSpecific", new[] { typeof(float) });
            if (mLimbUpdateProj != null)
            {
                trackedLimbUpdateProjSpecific = mLimbUpdateProj;
                harmony.Patch(
                    mLimbUpdateProj,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_Limb_UpdateProjSpecific)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (Limb.UpdateProjSpecific) bind failed: {ex.Message}");
        }
#endif

#if CLIENT
        try
        {
            MethodInfo? mNetPosProjTranspile = AccessTools.Method(typeof(Ragdoll), "UpdateNetPlayerPositionProjSpecific", new[] { typeof(float), typeof(float) });
            if (mNetPosProjTranspile != null)
            {
                netPlayerPosTranspilerApplied = false;
                harmony.Patch(
                    mNetPosProjTranspile,
                    transpiler: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Transpile_Ragdoll_UpdateNetPlayerPositionProjSpecific)));
                if (netPlayerPosTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mNetPosProjTranspile.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            netPlayerPosTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (UpdateNetPlayerPositionProjSpecific transpiler) bind failed: {ex.Message}");
        }
#endif

        try
        {
            MethodInfo? mNetPos = AccessTools.Method(typeof(Ragdoll), "UpdateNetPlayerPosition", new[] { typeof(float) });
#if CLIENT
            MethodInfo? mNetPosProj = AccessTools.Method(typeof(Ragdoll), "UpdateNetPlayerPositionProjSpecific", new[] { typeof(float), typeof(float) });
            if (mNetPosProj != null)
            {
                updateNetPlayerPosProjSpecific = AccessTools.MethodDelegate<Action<Ragdoll, float, float>>(mNetPosProj);
            }
            if (mNetPos != null && updateNetPlayerPosProjSpecific != null)
#else
            if (mNetPos != null)
#endif
            {
                harmony.Patch(
                    mNetPos,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_Ragdoll_UpdateNetPlayerPosition)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (UpdateNetPlayerPosition) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mUpdateAnim = AccessTools.Method(typeof(HumanoidAnimController), "UpdateAnim", new[] { typeof(float) });
            if (mUpdateAnim != null)
            {
                harmony.Patch(
                    mUpdateAnim,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_HumanoidAnimController_UpdateAnim)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (HumanoidAnimController.UpdateAnim) bind failed: {ex.Message}");
        }

        try
        {
#if CLIENT
            MethodInfo? mSplash = AccessTools.Method(typeof(Ragdoll), "Splash", new[] { typeof(Limb), typeof(Hull) });
            if (mSplash != null)
            {
                ragdollSplashDelegate = AccessTools.MethodDelegate<Action<Ragdoll, Limb, Hull>>(mSplash);
            }
#endif
            MethodInfo? mUpdateRagdoll = AccessTools.Method(typeof(Ragdoll), nameof(Ragdoll.UpdateRagdoll), new[] { typeof(float), typeof(Camera) });
            if (mUpdateRagdoll != null)
            {
                updateRagdollTranspilerApplied = false;
                harmony.Patch(
                    mUpdateRagdoll,
                    transpiler: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Transpile_Ragdoll_UpdateRagdoll)));
                if (updateRagdollTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mUpdateRagdoll.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            updateRagdollTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (Ragdoll.UpdateRagdoll transpiler) bind failed: {ex.Message}");
        }

#if CLIENT
        try
        {
            MethodInfo? mProjSpec = AccessTools.Method(typeof(Ragdoll), "UpdateProjSpecific", new[] { typeof(float), typeof(Camera) });
            if (mProjSpec != null)
            {
                harmony.Patch(
                    mProjSpec,
                    prefix: new HarmonyMethod(typeof(RagdollAndSimplePhysicsOpt), nameof(Pre_Ragdoll_UpdateProjSpecific)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt (UpdateProjSpecific) bind failed: {ex.Message}");
        }
#endif

        RefreshExternalPatchSafety();
        patchedCount = count;
        patched = count > 0;
    }

    public void OnUnpatched()
    {
        WakeAllSleptColliders();
        simpleStates.Clear();

        patched = false;
        patchedCount = 0;
        updateRagdollTranspilerApplied = false;
        findHullGuardApplied = false;
        clampVelGuardApplied = false;
        sleepGuardApplied = false;
        trackedGetFloorY = null;
        trackedRefreshFloorY = null;
        trackedUpdateTempAnims = null;
        trackedCheckRopeState = null;
        trackedGetJointBetweenLimbs = null;
        trackedGetJoint = null;
        canFastGetFloorY = false;
        canFastRefreshFloorY = false;
        canFastUpdateAnimations = false;
        canFastGetJointBetweenLimbs = false;
        canFastGetJoint = false;
#if SERVER
        trackedLimbUpdateProjSpecific = null;
        canFastLimbUpdateProjSpecific = false;
        ClearPosInfoPool();
#endif

        ragdollCurrentHullRef = null;
        ragdollCharacterRef = null;
        ragdollLimbsRef = null;
        ragdollFlowStunToleranceRef = null;
        ragdollFlowForceToleranceRef = null;
        ragdollInWaterRef = null;
        ragdollHeadInWaterRef = null;
        ragdollSurfaceYRef = null;
        ragdollCollisionsDisabledRef = null;
        ragdollLevitatingColliderRef = null;
        ragdollOnGroundRef = null;
        ragdollDirRef = null;
        ragdollStrongestImpactRef = null;
        ragdollShouldHangWithRopeRef = null;
        ragdollIsHangingWithRopeRef = null;
        ragdollShouldHoldToRopeRef = null;
        ragdollIsHoldingToRopeRef = null;
        ragdollShouldBeDraggedWithRopeRef = null;
        ragdollIsDraggedWithRopeRef = null;
        ragdollFloorFixtureRef = null;
        ragdollFloorNormalRef = null;
        ragdollStandOnFloorYRef = null;
        ragdollTargetMovementRef = null;
        ragdollLastFloorCheckPosRef = null;
        ragdollLastFloorCheckIgnoreStairsRef = null;
        ragdollLastFloorCheckIgnorePlatformsRef = null;
        ragdollFloorYCheckTimerRef = null;
        ragdollGetImpactQueueCount = null;
        animGetTempAnimCount = null;
        animUpdateTempAnims = null;
        animUpdateAnimVirtual = null;
        animCheckRopeState = null;
        floorRayState = default;

        animDeathAnimTimerRef = null;
        humSwimmingRef = null;
        humMovementLerpRef = null;
        humFallingProneAnimTimerRef = null;
        limbReEnableTimerRef = null;

#if CLIENT
        updateNetPlayerPosProjSpecific = null;
        ragdollSplashDelegate = null;
        netPlayerPosTranspilerApplied = false;
#endif
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref HullFlowCalls, 0);
        Interlocked.Exchange(ref HullFlowZeroFastExits, 0);
        Interlocked.Exchange(ref PreventOutsideCalls, 0);
        Interlocked.Exchange(ref NetPlayerPosCalls, 0);
        Interlocked.Exchange(ref NetPlayerPosEmptyFastExits, 0);
        Interlocked.Exchange(ref SimpleAnimFastPaths, 0);
        Interlocked.Exchange(ref SkippedGluedLimbTransforms, 0);
        Interlocked.Exchange(ref SkippedGluedLimbLoops, 0);
        Interlocked.Exchange(ref SkippedRedundantVelWrites, 0);
        Interlocked.Exchange(ref SkippedRedundantClampWrites, 0);
        Interlocked.Exchange(ref SkippedEmptyTempAnims, 0);
        Interlocked.Exchange(ref SkippedIdleRopeChecks, 0);
        Interlocked.Exchange(ref SkippedSimpleCheckDist, 0);
        Interlocked.Exchange(ref SkippedSimpleFindHull, 0);
        Interlocked.Exchange(ref SkippedStationaryFloorRays, 0);
        Interlocked.Exchange(ref SimpleColliderSleeps, 0);
        Interlocked.Exchange(ref SimpleColliderSleepTicks, 0);
        Interlocked.Exchange(ref SimpleColliderWakes, 0);
        Interlocked.Exchange(ref SimpleRagdollLimbLoops, 0);
        Interlocked.Exchange(ref SkippedSimpleLimbFindHulls, 0);
        Interlocked.Exchange(ref SkippedSimpleLimbUpdates, 0);
        Interlocked.Exchange(ref ProjSpecificFastCalls, 0);
        Interlocked.Exchange(ref GetFloorYCalls, 0);
        Interlocked.Exchange(ref GetJointBetweenLimbsCalls, 0);
        Interlocked.Exchange(ref GetJointCalls, 0);
#if SERVER
        Interlocked.Exchange(ref LimbPosInfoRecycled, 0);
#endif
    }

    public void OnRoundBoundary()
    {
        simpleStates.Clear();
#if SERVER
        ClearPosInfoPool();
#endif
        if (patched) { RefreshExternalPatchSafety(); }
    }

    public string GetSummary() =>
#if SERVER
        $"flow={HullFlowCalls:N0} (zeroSkip={HullFlowZeroFastExits:N0}), prevOut={PreventOutsideCalls:N0}, floorY={GetFloorYCalls:N0} (raySkip={SkippedStationaryFloorRays:N0}), netPos={NetPlayerPosCalls:N0} (empty={NetPlayerPosEmptyFastExits:N0}), simpleAnim={SimpleAnimFastPaths:N0} (skipGlue={SkippedGluedLimbTransforms:N0}, glueLoopSkip={SkippedGluedLimbLoops:N0}, velSkip={SkippedRedundantVelWrites:N0}), tempAnimSkip={SkippedEmptyTempAnims:N0}, ropeSkip={SkippedIdleRopeChecks:N0}, joints={GetJointBetweenLimbsCalls:N0}/{GetJointCalls:N0}, posRecycle={LimbPosInfoRecycled:N0}, skipCheckDist={SkippedSimpleCheckDist:N0}, skipFindHull={SkippedSimpleFindHull:N0}, clampSkip={SkippedRedundantClampWrites:N0}, sleep={SimpleColliderSleeps:N0} (ticks={SimpleColliderSleepTicks:N0}, wakes={SimpleColliderWakes:N0}), simpleLimbs={SimpleRagdollLimbLoops:N0} (skipHull={SkippedSimpleLimbFindHulls:N0}, skipUpd={SkippedSimpleLimbUpdates:N0}), ragT={updateRagdollTranspilerApplied} (fh={findHullGuardApplied}, cl={clampVelGuardApplied}, sl={sleepGuardApplied})";
#else
        $"flow={HullFlowCalls:N0} (zeroSkip={HullFlowZeroFastExits:N0}), prevOut={PreventOutsideCalls:N0}, floorY={GetFloorYCalls:N0} (raySkip={SkippedStationaryFloorRays:N0}), netPos={NetPlayerPosCalls:N0} (empty={NetPlayerPosEmptyFastExits:N0}, netVelT={netPlayerPosTranspilerApplied}), simpleAnim={SimpleAnimFastPaths:N0} (skipGlue={SkippedGluedLimbTransforms:N0}, glueLoopSkip={SkippedGluedLimbLoops:N0}, velSkip={SkippedRedundantVelWrites:N0}), tempAnimSkip={SkippedEmptyTempAnims:N0}, ropeSkip={SkippedIdleRopeChecks:N0}, joints={GetJointBetweenLimbsCalls:N0}/{GetJointCalls:N0}, skipCheckDist={SkippedSimpleCheckDist:N0}, skipFindHull={SkippedSimpleFindHull:N0}, clampSkip={SkippedRedundantClampWrites:N0}, sleep={SimpleColliderSleeps:N0} (ticks={SimpleColliderSleepTicks:N0}, wakes={SimpleColliderWakes:N0}), simpleLimbs={SimpleRagdollLimbLoops:N0} (skipHull={SkippedSimpleLimbFindHulls:N0}, skipUpd={SkippedSimpleLimbUpdates:N0}), ragT={updateRagdollTranspilerApplied} (fh={findHullGuardApplied}, cl={clampVelGuardApplied}, sl={sleepGuardApplied}), projSpec={ProjSpecificFastCalls:N0}";
#endif

    private static void WakeAllSleptColliders()
    {
        try
        {
            List<Character>? chars = Character.CharacterList;
            if (chars == null) { return; }
            for (int i = 0; i < chars.Count; i++)
            {
                try
                {
                    AnimController? anim = chars[i]?.AnimController;
                    if (anim != null && simpleStates.TryGetValue(anim, out SimpleRagdollState? st) && st.SleptByOpt)
                    {
                        st.WakeCollider(anim);
                    }
                }
                catch (Exception ex)
                {
                    BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt wake failed during unload: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RagdollAndSimplePhysicsOpt wake failed during unload: {ex.Message}");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasHullFlow(Hull hull)
    {
        List<Gap> gaps = hull.ConnectedGaps;
        int count = gaps.Count;
        for (int i = 0; i < count; i++)
        {
            Gap g = gaps[i];
            if (g.Open <= 0.0f) { continue; }
            Vector2 f = g.LerpedFlowForce;
            if (f.X * f.X + f.Y * f.Y >= 0.01f) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasOpenFloorGapUnder(Hull hull, Vector2 worldPos)
    {
        List<Gap> gaps = hull.ConnectedGaps;
        int count = gaps.Count;
        for (int i = 0; i < count; i++)
        {
            Gap g = gaps[i];
            if (g.IsHorizontal || g.Open <= 0.0f) { continue; }
            Rectangle r = g.WorldRect;
            if (worldPos.X >= r.X - 32 && worldPos.X <= r.Right + 32 && g.WorldPosition.Y <= worldPos.Y)
            {
                return true;
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Controller? FindControllerComponent(Item item)
    {
        List<ItemComponent> comps = item.Components;
        int n = comps.Count;
        for (int i = 0; i < n; i++)
        {
            if (comps[i] is Controller c) { return c; }
        }
        return null;
    }

    private static void Post_Ragdoll_ForceRefreshFloorY(Ragdoll __instance)
    {
        if (simpleStates.TryGetValue(__instance, out SimpleRagdollState? st))
        {
            st.Invalidate(wakeCollider: true, __instance);
        }
    }

    private static void Post_Ragdoll_SetSimplePhysicsEnabled(Ragdoll __instance, bool value)
    {
        if (simpleStates.TryGetValue(__instance, out SimpleRagdollState? st))
        {
            st.Invalidate(wakeCollider: !value, __instance);
        }
    }

    private static bool Pre_Ragdoll_RefreshFloorY(Ragdoll __instance, float deltaTime, bool ignoreStairs)
    {
        if (!canFastRefreshFloorY || !__instance.SimplePhysicsEnabled) { return true; }
        var getTimer = ragdollFloorYCheckTimerRef;
        var getLastPos = ragdollLastFloorCheckPosRef;
        var getLastStairs = ragdollLastFloorCheckIgnoreStairsRef;
        var getLastPlat = ragdollLastFloorCheckIgnorePlatformsRef;
        var getHull = ragdollCurrentHullRef;
        var getFloorFix = ragdollFloorFixtureRef;
        var getOnGround = ragdollOnGroundRef;
        var getInWater = ragdollInWaterRef;
        if (getTimer == null || getLastPos == null || getLastStairs == null || getLastPlat == null ||
            getHull == null || getFloorFix == null || getOnGround == null || getInWater == null)
        {
            return true;
        }

        PhysicsBody? refBody = __instance.Collider;
        if (refBody == null) { return true; }

        Vector2 simPos = refBody.SimPosition;
        Vector2 lastPos = getLastPos(__instance);
        bool mustRay =
            lastPos == Vector2.Zero ||
            getLastStairs(__instance) != ignoreStairs ||
            getLastPlat(__instance) != __instance.IgnorePlatforms ||
            Vector2.DistanceSquared(lastPos, simPos) > 0.01f;

        if (mustRay)
        {
            if (simpleStates.TryGetValue(__instance, out SimpleRagdollState? dirty))
            {
                dirty.LastFloorHull = null;
                dirty.LastFloorFixture = null;
            }
            return true;
        }

        ref float timer = ref getTimer(__instance);
        float nextTimer = timer - deltaTime;
        if (nextTimer >= 0.0f)
        {
            timer = nextTimer;
            return false;
        }

        if (simpleStates.TryGetValue(__instance, out SimpleRagdollState? st) &&
            getOnGround(__instance) &&
            !getInWater(__instance) &&
            __instance.Stairs == null)
        {
            Hull? hull = getHull(__instance);
            Fixture? ff = getFloorFix(__instance);
            if (hull != null && !hull.Removed && hull.WaterVolume <= 0.0f && hull.Submarine != null &&
                ReferenceEquals(st.LastFloorHull, hull) &&
                ff != null && ReferenceEquals(st.LastFloorFixture, ff) &&
                ff.Body != null && ff.Body.Enabled && !ff.IsSensor &&
                (ff.CollidesWith & Physics.CollisionCharacter) != 0 &&
                ff.Body.UserData is Structure structure && !structure.Removed && !structure.HasDamage &&
                !HasOpenFloorGapUnder(hull, __instance.WorldPosition))
            {
                timer = 1.0f;
                SkippedStationaryFloorRays++;
                return false;
            }
        }

        return true;
    }

    private static bool Pre_AnimController_UpdateAnimations(AnimController __instance, float deltaTime)
    {
        if (!canFastUpdateAnimations) { return true; }
        var getTempCount = animGetTempAnimCount;
        var updateTemp = animUpdateTempAnims;
        var updateAnim = animUpdateAnimVirtual;
        var checkRope = animCheckRopeState;
        if (getTempCount == null || updateTemp == null || updateAnim == null || checkRope == null)
        {
            return true;
        }

        if (getTempCount(__instance) > 0)
        {
            updateTemp(__instance);
        }
        else
        {
            SkippedEmptyTempAnims++;
        }

        updateAnim(__instance, deltaTime);

        if (ragdollShouldHangWithRopeRef!(__instance) ||
            ragdollIsHangingWithRopeRef!(__instance) ||
            ragdollShouldHoldToRopeRef!(__instance) ||
            ragdollIsHoldingToRopeRef!(__instance) ||
            ragdollShouldBeDraggedWithRopeRef!(__instance) ||
            ragdollIsDraggedWithRopeRef!(__instance))
        {
            checkRope(__instance);
        }
        else
        {
            SkippedIdleRopeChecks++;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ContainsLimbType(IEnumerable<LimbType> ignoredTypes, LimbType target)
    {
        if (ignoredTypes is LimbType[] arr)
        {
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] == target) { return true; }
            }
            return false;
        }
        if (ignoredTypes is List<LimbType> list)
        {
            int count = list.Count;
            for (int i = 0; i < count; i++)
            {
                if (list[i] == target) { return true; }
            }
            return false;
        }
        foreach (LimbType t in ignoredTypes)
        {
            if (t == target) { return true; }
        }
        return false;
    }

    private static bool Pre_AnimController_GetJointBetweenLimbs(
        AnimController __instance,
        LimbType limbTypeA,
        LimbType limbTypeB,
        ref LimbJoint? __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastGetJointBetweenLimbs) { return true; }

        LimbJoint[]? joints = __instance.LimbJoints;
        if (joints == null) { return true; }

        GetJointBetweenLimbsCalls++;
        for (int i = 0; i < joints.Length; i++)
        {
            LimbJoint? lj = joints[i];
            if (lj == null) { return true; }
            LimbType typeA = lj.LimbA.type;
            LimbType typeB = lj.LimbB.type;
            if ((typeA == limbTypeA && typeB == limbTypeB) ||
                (typeB == limbTypeA && typeA == limbTypeB))
            {
                __result = lj;
                return false;
            }
        }

        __result = null;
        return false;
    }

    private static bool Pre_AnimController_GetJoint(
        AnimController __instance,
        LimbType matchingType,
        IEnumerable<LimbType>? ignoredTypes,
        ref LimbJoint? __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastGetJoint) { return true; }

        LimbJoint[]? joints = __instance.LimbJoints;
        if (joints == null || ignoredTypes == null) { return true; }

        GetJointCalls++;
        for (int i = 0; i < joints.Length; i++)
        {
            LimbJoint? lj = joints[i];
            if (lj == null) { return true; }
            if ((lj.LimbA.type == matchingType || lj.LimbB.type == matchingType) &&
                !ContainsLimbType(ignoredTypes, lj.LimbB.type))
            {
                __result = lj;
                return false;
            }
        }

        __result = null;
        return false;
    }

#if SERVER
    private static void ClearPosInfoPool()
    {
        PosInfo?[]? pool = posInfoPool;
        if (pool != null && posInfoPoolCount > 0)
        {
            Array.Clear(pool, 0, posInfoPoolCount);
        }
        posInfoPoolCount = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReturnPosInfoToPool(PosInfo info)
    {
        PosInfo?[] pool = posInfoPool ??= new PosInfo?[PosInfoPoolMax];
        int n = posInfoPoolCount;
        if (n < PosInfoPoolMax)
        {
            pool[n] = info;
            posInfoPoolCount = n + 1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static PosInfo? TakePosInfoFromPool()
    {
        int n = posInfoPoolCount;
        if (n <= 0 || posInfoPool == null) { return null; }
        n--;
        PosInfo? info = posInfoPool[n];
        posInfoPool[n] = null;
        posInfoPoolCount = n;
        return info;
    }

    internal static void RecycleOrEnqueuePosInfo(
        Queue<PosInfo> memState,
        Vector2 simPos,
        float rotation,
        Vector2 linearVel,
        float angularVel,
        double totalTime,
        float maxLagCompensationSeconds)
    {
        double cutoff = totalTime - maxLagCompensationSeconds;
        PosInfo? recycled = null;
        while (memState.Count > 0 && memState.Peek().Timestamp < cutoff)
        {
            PosInfo expired = memState.Dequeue();
            if (recycled != null)
            {
                ReturnPosInfoToPool(recycled);
            }
            recycled = expired;
        }

        float now = (float)totalTime;
        if (now < cutoff)
        {
            if (recycled != null)
            {
                ReturnPosInfoToPool(recycled);
            }
            return;
        }

        recycled ??= TakePosInfoFromPool();
        if (recycled != null)
        {
            PosInfoPosition(recycled) = simPos;
            PosInfoRotation(recycled) = rotation;
            PosInfoLinearVelocity(recycled) = linearVel;
            PosInfoAngularVelocity(recycled) = angularVel;
            PosInfoTimestamp(recycled) = now;
            PosInfoId(recycled) = 0;
            memState.Enqueue(recycled);
            LimbPosInfoRecycled++;
        }
        else
        {
            memState.Enqueue(new PosInfo(simPos, rotation, linearVel, angularVel, now));
        }
    }

    private static bool Pre_Limb_UpdateProjSpecific(Limb __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastLimbUpdateProjSpecific) { return true; }
        if (GameMain.Server == null) { return false; }

        PhysicsBody body = __instance.body;
        RecycleOrEnqueuePosInfo(
            __instance.MemState,
            body.SimPosition,
            body.Rotation,
            body.LinearVelocity,
            body.AngularVelocity,
            Timing.TotalTime,
            GameMain.Server.ServerSettings.MaxLagCompensationSeconds);
        return false;
    }
#endif

    private static bool Pre_Ragdoll_UpdateHullFlowForces(Ragdoll __instance, float deltaTime)
    {
        var getHull = ragdollCurrentHullRef;
        var getChar = ragdollCharacterRef;
        var getLimbs = ragdollLimbsRef;
        var getFlowStunTol = ragdollFlowStunToleranceRef;
        var getFlowForceTol = ragdollFlowForceToleranceRef;
        var getInWater = ragdollInWaterRef;
        if (getHull == null || getChar == null || getLimbs == null ||
            getFlowStunTol == null || getFlowForceTol == null || getInWater == null)
        {
            return true;
        }

        Hull? currentHull = getHull(__instance);
        if (currentHull == null) { return false; }

        HullFlowCalls++;

        const float StunForceThreshold = 5.0f;
        const float StunDuration = 0.5f;
        const float ToleranceIncreaseSpeed = 5.0f;
        const float ToleranceDecreaseSpeed = 1.0f;
        const float DistanceFactor = 0.5f;
        const float ForceMultiplier = 0.035f;

        Vector2 flowForce = Vector2.Zero;
        List<Gap> connectedGaps = currentHull.ConnectedGaps;
        int gapCount = connectedGaps.Count;
        bool hasMainLimbPos = false;
        Vector2 mainLimbWorldPos = default;

        for (int i = 0; i < gapCount; i++)
        {
            Gap gap = connectedGaps[i];
            if (gap.Open <= 0.0f) { continue; }
            Vector2 gapFlow = gap.LerpedFlowForce;
            float flowSq = gapFlow.X * gapFlow.X + gapFlow.Y * gapFlow.Y;
            if (flowSq < 0.01f) { continue; }

            if (!hasMainLimbPos)
            {
                mainLimbWorldPos = __instance.MainLimb.WorldPosition;
                hasMainLimbPos = true;
            }

            float dist = Vector2.Distance(mainLimbWorldPos, gap.WorldPosition) * DistanceFactor;
            float flowLen = MathF.Sqrt(flowSq);
            float mag = flowLen - dist;
            if (mag > 0.0f)
            {
                flowForce += Vector2.Normalize(gapFlow) * (mag * ForceMultiplier);
            }
        }

        bool inWater = getInWater(__instance);
        ref float flowForceTolerance = ref getFlowForceTol(__instance);
        ref float flowStunTolerance = ref getFlowStunTol(__instance);

        if (flowForce == Vector2.Zero)
        {
            HullFlowZeroFastExits++;
            if (flowForceTolerance <= 0.0f && inWater)
            {
                flowForceTolerance += deltaTime * ToleranceIncreaseSpeed;
                if (flowForceTolerance > flowStunTolerance)
                {
                    flowStunTolerance = flowForceTolerance;
                }
            }
            else
            {
                if (flowForceTolerance > 0.0f)
                {
                    flowForceTolerance = Math.Max(flowForceTolerance - deltaTime * ToleranceDecreaseSpeed, 0.0f);
                }
                if (flowStunTolerance > 0.0f)
                {
                    flowStunTolerance = Math.Max(flowStunTolerance - deltaTime * ToleranceDecreaseSpeed, 0.0f);
                }
            }
            return false;
        }

        Character character = getChar(__instance);
        if (character.CanMove) { flowForce *= 2.0f; }
        flowForce *= 1.0f - Math.Clamp(character.GetStatValue(StatTypes.FlowResistance), 0.0f, 1.0f);

        float flowForceMagnitude = flowForce.Length();
        Limb[]? limbs = getLimbs(__instance);
        int limbCount = limbs?.Length ?? 0;
        int limbsInWater = 0;
        if (limbs != null)
        {
            for (int i = 0; i < limbCount; i++)
            {
                if (limbs[i].InWater) { limbsInWater++; }
            }
        }
        float limbMultiplier = limbsInWater / (float)limbCount;

        if ((flowForceMagnitude * limbMultiplier) - flowStunTolerance > StunForceThreshold)
        {
            character.Stun = Math.Max(character.Stun, StunDuration);
            flowStunTolerance = Math.Max(flowStunTolerance, flowForceMagnitude);
        }

        if (ReferenceEquals(character, Character.Controlled) && inWater && Screen.Selected?.Cam != null)
        {
            float shakeStrength = Math.Min(flowForceMagnitude / 10.0f, 5.0f) * limbMultiplier;
            Screen.Selected.Cam.Shake = Math.Max(Screen.Selected.Cam.Shake, shakeStrength);
        }

        if (flowForceMagnitude > 0.0001f)
        {
            flowForce = Vector2.Normalize(flowForce) * Math.Max(flowForceMagnitude - flowForceTolerance, 0.0f);
        }

        if (flowForceTolerance <= flowForceMagnitude * 1.5f && inWater)
        {
            flowForceTolerance += deltaTime * ToleranceIncreaseSpeed;
            flowStunTolerance = Math.Max(flowStunTolerance, flowForceTolerance);
        }
        else
        {
            flowForceTolerance = Math.Max(flowForceTolerance - deltaTime * ToleranceDecreaseSpeed, 0.0f);
            flowStunTolerance = Math.Max(flowStunTolerance - deltaTime * ToleranceDecreaseSpeed, 0.0f);
        }

        if (flowForce.LengthSquared() > 0.001f)
        {
            PhysicsBody collider = __instance.Collider;
            float invMass = 1.0f / __instance.Mass;
            collider.ApplyForce(flowForce * (collider.Mass * invMass));
            if (limbs != null)
            {
                for (int i = 0; i < limbCount; i++)
                {
                    Limb limb = limbs[i];
                    if (!limb.InWater) { continue; }
                    limb.body.ApplyForce(flowForce * (limb.Mass * invMass * limbCount));
                }
            }
        }

        return false;
    }

    private static bool Pre_Ragdoll_PreventOutsideCollision(Ragdoll __instance)
    {
        var getHull = ragdollCurrentHullRef;
        var getChar = ragdollCharacterRef;
        if (getHull == null || getChar == null) { return true; }

        Hull? currentHull = getHull(__instance);
        if (currentHull?.Submarine == null) { return false; }

        PreventOutsideCalls++;

        List<Gap> connectedGaps = currentHull.ConnectedGaps;
        int count = connectedGaps.Count;
        if (count == 0) { return false; }

        bool hasPos = false;
        Vector2 charPos = default;
        int hullCenterX = 0;
        int hullCenterY = 0;

        for (int i = 0; i < count; i++)
        {
            Gap gap = connectedGaps[i];
            if (gap.IsRoomToRoom) { continue; }

            if (!hasPos)
            {
                charPos = getChar(__instance).Position;
                Rectangle hullRect = currentHull.Rect;
                hullCenterX = hullRect.Center.X;
                hullCenterY = hullRect.Y - hullRect.Height / 2;
                hasPos = true;
            }

            Rectangle gapRect = gap.Rect;
            if (gap.IsHorizontal)
            {
                if (charPos.Y > gapRect.Y || charPos.Y < gapRect.Y - gapRect.Height) { continue; }
                if (Math.Sign(gapRect.Center.X - hullCenterX) != Math.Sign(charPos.X - hullCenterX)) { continue; }
            }
            else
            {
                if (charPos.X < gapRect.X || charPos.X > gapRect.Right) { continue; }
                if (Math.Sign((gapRect.Y - gapRect.Height / 2) - hullCenterY) != Math.Sign(charPos.Y - hullCenterY)) { continue; }
            }

            gap.RefreshOutsideCollider();
        }

        return false;
    }

    private static float FloorRayCastCallback(Fixture fixture, Vector2 point, Vector2 normal, float fraction)
    {
        ref FloorRayState state = ref floorRayState;
        Ragdoll inst = state.Instance!;
        Character character = state.Character!;

        switch (fixture.CollisionCategories)
        {
            case Physics.CollisionStairs:
                if (state.InWater && inst.TargetMovement.Y < 0.5f) { return -1.0f; }

                if (character.SelectedBy == null && fraction < state.StandOnFloorFraction)
                {
                    Structure? structure = fixture.Body.UserData as Structure;
                    if (structure != null &&
                        (state.ColliderBottomDisplay.Y >= structure.Rect.Y - structure.Rect.Height + 30 ||
                         inst.TargetMovement.Y > 0.5f ||
                         inst.Stairs != null))
                    {
                        state.StandOnFloorFraction = fraction;
                        state.StandOnFloorFixture = fixture;
                    }
                }

                if (state.IgnoreStairs) { return -1.0f; }
                break;

            case Physics.CollisionPlatform:
                Structure? platform = fixture.Body.UserData as Structure;
                if (platform == null) { return -1.0f; }
                Vector2 targetMove = ragdollTargetMovementRef!(inst);

                if (!inst.IgnorePlatforms && fraction < state.StandOnFloorFraction)
                {
                    if (state.ColliderBottomDisplay.Y >= platform.Rect.Y - 16 ||
                        (targetMove.Y > 0.0f && inst.Stairs == null))
                    {
                        state.StandOnFloorFraction = fraction;
                        state.StandOnFloorFixture = fixture;
                    }
                }

                if (state.ColliderBottomDisplay.Y < platform.Rect.Y - 16 &&
                    (targetMove.Y <= 0.0f || inst.Stairs != null))
                {
                    return -1.0f;
                }
                if ((inst.IgnorePlatforms && inst.TargetMovement.Y < -0.5f) ||
                    inst.Collider.Position.Y < platform.Rect.Y)
                {
                    return -1.0f;
                }
                break;

            case Physics.CollisionWall:
            case Physics.CollisionLevel:
                if ((fixture.CollidesWith & Physics.CollisionCharacter) == 0) { return -1.0f; }
                if (fixture.Body.UserData is Submarine && character.Submarine != null) { return -1.0f; }
                if (fixture.IsSensor) { return -1.0f; }
                if (fraction < state.StandOnFloorFraction)
                {
                    state.StandOnFloorFraction = fraction;
                    state.StandOnFloorFixture = fixture;
                }
                break;

            default:
                return -1.0f;
        }

        if (fraction < state.ClosestFraction)
        {
            ragdollFloorNormalRef!(inst) = normal;
            state.ClosestFraction = fraction;
        }

        return state.ClosestFraction;
    }

    private static bool Pre_Ragdoll_GetFloorY(
        Ragdoll __instance,
        Vector2 simPosition,
        bool ignoreStairs,
        ref float __result,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastGetFloorY) { return true; }
        var getOnGround = ragdollOnGroundRef;
        var getFloorFixture = ragdollFloorFixtureRef;
        var getFloorNormal = ragdollFloorNormalRef;
        var getStandOnFloorY = ragdollStandOnFloorYRef;
        var getTargetMovement = ragdollTargetMovementRef;
        var getInWater = ragdollInWaterRef;
        var getChar = ragdollCharacterRef;
        var getHull = ragdollCurrentHullRef;
        if (getOnGround == null || getFloorFixture == null || getFloorNormal == null ||
            getStandOnFloorY == null || getTargetMovement == null || getInWater == null ||
            getChar == null || getHull == null)
        {
            return true;
        }

        GetFloorYCalls++;

        getOnGround(__instance) = false;
        __instance.Stairs = null;
        getFloorFixture(__instance) = null;

        Vector2 rayStart = simPosition;
        float colliderHeightFromFloor = __instance.ColliderHeightFromFloor;
        float height = colliderHeightFromFloor;
        float? headPos = __instance.HeadPosition;
        if (headPos.HasValue && MathUtils.IsValid(headPos.Value)) { height = Math.Max(height, headPos.Value); }
        float? torsoPos = __instance.TorsoPosition;
        if (torsoPos.HasValue && MathUtils.IsValid(torsoPos.Value)) { height = Math.Max(height, torsoPos.Value); }

        Vector2 rayEnd = new Vector2(rayStart.X, rayStart.Y - height * 2.0f);
        Vector2 colliderBottomDisplay = ConvertUnits.ToDisplayUnits(__instance.GetColliderBottom());

        FloorRayState saved = floorRayState;
        floorRayState = new FloorRayState
        {
            Instance = __instance,
            Character = getChar(__instance),
            ColliderBottomDisplay = colliderBottomDisplay,
            StandOnFloorFixture = null,
            StandOnFloorFraction = 1.0f,
            ClosestFraction = 1.0f,
            InWater = getInWater(__instance),
            IgnoreStairs = ignoreStairs
        };

        Fixture? standOnFloorFixture;
        float standOnFloorFraction;
        float closestFraction;
        try
        {
            GameMain.World.RayCast(
                floorRayCallback,
                rayStart,
                rayEnd,
                Physics.CollisionStairs | Physics.CollisionPlatform | Physics.CollisionWall | Physics.CollisionLevel);
            standOnFloorFixture = floorRayState.StandOnFloorFixture;
            standOnFloorFraction = floorRayState.StandOnFloorFraction;
            closestFraction = floorRayState.ClosestFraction;
        }
        finally
        {
            floorRayState = saved;
        }

        if (standOnFloorFixture != null && !__instance.IsHangingWithRope && !__instance.IsFlyingWithItem)
        {
            getFloorFixture(__instance) = standOnFloorFixture;
            float standY = rayStart.Y + (rayEnd.Y - rayStart.Y) * standOnFloorFraction;
            getStandOnFloorY(__instance) = standY;

            const float Tolerance = 0.1f;
            PhysicsBody collider = __instance.Collider;
            float standHeight = collider.Height * 0.5f + collider.Radius + colliderHeightFromFloor;

            if (rayStart.Y - standY <= standHeight + Tolerance)
            {
                getOnGround(__instance) = true;
                if (standOnFloorFixture.CollisionCategories == Physics.CollisionStairs)
                {
                    __instance.Stairs = standOnFloorFixture.Body.UserData as Structure;
                }
            }
        }

        if (closestFraction >= 1.0f)
        {
            getFloorNormal(__instance) = Vector2.UnitY;
            Hull? currentHull = getHull(__instance);
            if (currentHull == null)
            {
                __result = -1000.0f;
            }
            else
            {
                float hullBottom = currentHull.Rect.Y - currentHull.Rect.Height;
                List<Gap> connectedGaps = currentHull.ConnectedGaps;
                int gapCount = connectedGaps.Count;
                if (gapCount > 0)
                {
                    Vector2 worldPos = __instance.WorldPosition;
                    for (int i = 0; i < gapCount; i++)
                    {
                        Gap gap = connectedGaps[i];
                        if (!gap.IsRoomToRoom || gap.Open < 1.0f || gap.ConnectedDoor != null || gap.IsHorizontal) { continue; }
                        Rectangle gapWorldRect = gap.WorldRect;
                        if (worldPos.X > gapWorldRect.X && worldPos.X < gapWorldRect.Right && gap.WorldPosition.Y < worldPos.Y)
                        {
                            MapEntity lowerHull = ReferenceEquals(gap.linkedTo[0], currentHull) ? gap.linkedTo[1] : gap.linkedTo[0];
                            hullBottom = Math.Min(hullBottom, lowerHull.Rect.Y - lowerHull.Rect.Height);
                        }
                    }
                }
                __result = ConvertUnits.ToSimUnits(hullBottom);
            }
        }
        else
        {
            __result = rayStart.Y + (rayEnd.Y - rayStart.Y) * closestFraction;
        }

        if (__instance.SimplePhysicsEnabled)
        {
            SimpleRagdollState st = simpleStates.GetOrCreateValue(__instance);
            st.LastFloorHull = getHull(__instance);
            st.LastFloorFixture = getFloorFixture(__instance);
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetMinLoadedSubBottomY(List<Submarine> loaded)
    {
        Submarine first = loaded[0];
        float minVal = first.HiddenSubPosition.Y - first.Borders.Height - 128.0f;
        int count = loaded.Count;
        for (int i = 1; i < count; i++)
        {
            Submarine sub = loaded[i];
            float v = sub.HiddenSubPosition.Y - sub.Borders.Height - 128.0f;
            if (v < minVal) { minVal = v; }
        }
        return minVal;
    }

    private static bool Pre_Ragdoll_UpdateNetPlayerPosition(Ragdoll __instance, float deltaTime)
    {
        if (GameMain.NetworkMember == null) { return false; }

        var getChar = ragdollCharacterRef;
        var getHull = ragdollCurrentHullRef;
        if (getChar == null || getHull == null) { return true; }
#if CLIENT
        var projSpec = updateNetPlayerPosProjSpecific;
        if (projSpec == null) { return true; }
#endif

        NetPlayerPosCalls++;

        Character character = getChar(__instance);
        List<CharacterStateInfo> memState = character.MemState;
        int memCount = memState.Count;

#if !CLIENT
        if (memCount == 0)
        {
            NetPlayerPosEmptyFastExits++;
            return false;
        }
#else
        if (memCount == 0 &&
            GameMain.Client != null &&
            !ReferenceEquals(character, Character.Controlled) &&
            !ReferenceEquals(character, GameMain.Client.Character) &&
            character.MemLocalState is { Count: 0 })
        {
            NetPlayerPosEmptyFastExits++;
            return false;
        }
#endif

        float lowestSubPos = float.MaxValue;
        List<Submarine> loaded = Submarine.Loaded;
        if (loaded.Count > 0)
        {
            lowestSubPos = ConvertUnits.ToSimUnits(GetMinLoadedSubBottomY(loaded));
            if (memCount > 0)
            {
                if (character.Submarine == null)
                {
                    for (int i = 0; i < memCount; i++)
                    {
                        CharacterStateInfo state = memState[i];
                        if (state.Position.Y > lowestSubPos)
                        {
                            state.TransformInToOutside();
                        }
                    }
                }
                else
                {
                    Submarine? hullSub = getHull(__instance)?.Submarine;
                    if (hullSub != null)
                    {
                        for (int i = 0; i < memCount; i++)
                        {
                            CharacterStateInfo state = memState[i];
                            if (state.Position.Y < lowestSubPos)
                            {
                                state.TransformOutToInside(hullSub);
                            }
                        }
                    }
                }
            }
        }

#if CLIENT
        projSpec(__instance, deltaTime, lowestSubPos);
#endif
        return false;
    }

    private static void InvalidateSimpleStateOnVanillaAnim(Ragdoll ragdoll)
    {
        if (simpleStates.TryGetValue(ragdoll, out SimpleRagdollState? st))
        {
            st.Invalidate(wakeCollider: true, ragdoll);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetColliderVelocityIfChanged(
        Ragdoll ragdoll,
        SimpleRagdollState state,
        PhysicsBody collider,
        Vector2 desiredVel,
        Vector2 curVel,
        bool bodyAwake)
    {
        if (!bodyAwake)
        {
            if (MathF.Abs(desiredVel.X) > 1e-6f || MathF.Abs(desiredVel.Y) > 1e-6f)
            {
                state.WakeCollider(ragdoll);
                collider.LinearVelocity = desiredVel;
            }
            else
            {
                SkippedRedundantVelWrites++;
            }
            return;
        }

        if (MathF.Abs(desiredVel.X - curVel.X) > 1e-6f || MathF.Abs(desiredVel.Y - curVel.Y) > 1e-6f)
        {
            collider.LinearVelocity = desiredVel;
        }
        else
        {
            SkippedRedundantVelWrites++;
        }
    }

    private static bool Pre_HumanoidAnimController_UpdateAnim(HumanoidAnimController __instance)
    {
        if (!__instance.SimplePhysicsEnabled)
        {
            InvalidateSimpleStateOnVanillaAnim(__instance);
            return true;
        }

        var getChar = ragdollCharacterRef;
        var getLimbs = ragdollLimbsRef;
        var getStrongestImpact = ragdollStrongestImpactRef;
        var getOnGround = ragdollOnGroundRef;
        var getLevitating = ragdollLevitatingColliderRef;
        var getDir = ragdollDirRef;
        var getSwimming = humSwimmingRef;
        var getMoveLerp = humMovementLerpRef;
        var getDeathTimer = animDeathAnimTimerRef;
        var getFallingTimer = humFallingProneAnimTimerRef;
        if (getChar == null || getLimbs == null || getStrongestImpact == null ||
            getOnGround == null || getLevitating == null || getDir == null ||
            getSwimming == null || getMoveLerp == null || getDeathTimer == null || getFallingTimer == null)
        {
            InvalidateSimpleStateOnVanillaAnim(__instance);
            return true;
        }

        if (__instance.Frozen) { return false; }

        Character character = getChar(__instance);
        if (getStrongestImpact(__instance) > 0.0f || character.IsDead || !character.CanMove)
        {
            InvalidateSimpleStateOnVanillaAnim(__instance);
            return true;
        }

        PhysicsBody? collider = __instance.Collider;
        if (collider == null || !collider.Enabled)
        {
            InvalidateSimpleStateOnVanillaAnim(__instance);
            return true;
        }

        if (__instance.AnimationTestPose ||
            character.SelectedBy != null ||
            character.LockHands ||
            __instance.Anim == AnimController.Animation.Climbing)
        {
            InvalidateSimpleStateOnVanillaAnim(__instance);
            return true;
        }

        bool onGround = getOnGround(__instance);
        bool swimming = getSwimming(__instance);
        bool clearCrouching = false;

        if (onGround)
        {
            if ((character.SelectedItem?.GetComponent<Controller>()?.ControlCharacterPose ?? false) ||
                (character.SelectedSecondaryItem?.GetComponent<Controller>()?.ControlCharacterPose ?? false) ||
                character.SelectedSecondaryItem?.GetComponent<Ladder>() != null ||
                (__instance.ForceSelectAnimationType != AnimationType.Crouch &&
                 __instance.ForceSelectAnimationType != AnimationType.NotDefined))
            {
                clearCrouching = true;
            }

            bool effectiveCrouch = !clearCrouching && __instance.Crouching;
            int desiredColliderIndex = (effectiveCrouch && !swimming) ? 1 : 0;
            if (desiredColliderIndex != __instance.ColliderIndex)
            {
                InvalidateSimpleStateOnVanillaAnim(__instance);
                return true;
            }
        }

        if (__instance.MainLimb == null) { return false; }

        SimpleAnimFastPaths++;
        SimpleRagdollState state = simpleStates.GetOrCreateValue(__instance);
        Body farseerBody = collider.FarseerBody;
        bool bodyAwake = FarseerPhysicsOpt.IsBodyAwake(farseerBody);
        if (state.SleptByOpt && bodyAwake)
        {
            state.WakeCollider(__instance);
        }

        getLevitating(__instance) = !__instance.IsHangingWithRope;
        if (clearCrouching)
        {
            __instance.Crouching = false;
        }
        getDeathTimer(__instance) = 0.0f;
        getFallingTimer(__instance) = 0.0f;

        if (swimming)
        {
            farseerBody.FixedRotation = false;
        }
        else if (!farseerBody.FixedRotation)
        {
            float angle = MathUtils.GetShortestAngle(collider.Rotation, 0.0f);
            if (Math.Abs(angle) > 0.001f)
            {
                collider.AngularVelocity = angle * 10.0f;
                farseerBody.FixedRotation = false;
            }
            else
            {
                farseerBody.FixedRotation = true;
            }
        }
        else
        {
            float angleDiff = MathUtils.GetShortestAngle(collider.Rotation, 0.0f);
            if (Math.Abs(angleDiff) > 0.001f)
            {
                collider.SetTransformIgnoreContacts(collider.SimPosition, collider.Rotation + angleDiff);
            }
        }

        if (Math.Abs(__instance.movement.X) < 0.005f)
        {
            __instance.movement.X = 0.0f;
        }
        Vector2 targetMove = __instance.TargetMovement;
        __instance.movement = MathUtils.SmoothStep(__instance.movement, targetMove, getMoveLerp(__instance));

        if (!bodyAwake && (targetMove.X != 0.0f || targetMove.Y != 0.0f))
        {
            state.WakeCollider(__instance);
            bodyAwake = true;
        }

        if (__instance.InWater)
        {
            SetColliderVelocityIfChanged(__instance, state, collider, __instance.movement, collider.LinearVelocity, bodyAwake);
        }
        else if (onGround && (!character.IsRemotelyControlled || (GameMain.NetworkMember != null && GameMain.NetworkMember.IsServer)))
        {
            Vector2 curVel = collider.LinearVelocity;
            Vector2 desiredVel = new Vector2(__instance.movement.X, curVel.Y > 0.0f ? curVel.Y * 0.5f : curVel.Y);
            SetColliderVelocityIfChanged(__instance, state, collider, desiredVel, curVel, bodyAwake);
        }

        ragdollShouldHangWithRopeRef!(__instance) = false;
        ragdollIsHangingWithRopeRef!(__instance) = false;
        ragdollShouldHoldToRopeRef!(__instance) = false;
        ragdollIsHoldingToRopeRef!(__instance) = false;
        ragdollShouldBeDraggedWithRopeRef!(__instance) = false;
        ragdollIsDraggedWithRopeRef!(__instance) = false;

        Limb[]? limbs = getLimbs(__instance);
        if (Timing.TotalTime > __instance.FlipLockTime && __instance.TargetDir != getDir(__instance))
        {
            bool isStuck = false;
            if (limbs != null)
            {
                for (int i = 0; i < limbs.Length; i++)
                {
                    if (limbs[i].IsStuck) { isStuck = true; break; }
                }
            }
            if (!isStuck)
            {
                __instance.Flip();
                limbs = getLimbs(__instance);
                state.LimbsGluedValid = false;
            }
        }

        if (limbs != null)
        {
            Vector2 colliderSimPos = collider.SimPosition;
            Submarine? colliderSub = collider.Submarine;
            Limb mainLimb = __instance.MainLimb;
            if (state.LimbsGluedValid &&
                ReferenceEquals(state.LastGluedLimbs, limbs) &&
                state.LastGluedColliderPos == colliderSimPos &&
                ReferenceEquals(state.LastGluedColliderSub, colliderSub) &&
                mainLimb != null && !mainLimb.Removed && !mainLimb.IsSevered &&
                mainLimb.body.SimPosition == colliderSimPos &&
                ReferenceEquals(mainLimb.body.Submarine, colliderSub))
            {
                SkippedGluedLimbLoops++;
                SkippedGluedLimbTransforms += limbs.Length;
            }
            else
            {
                bool allGlued = true;
                for (int i = 0; i < limbs.Length; i++)
                {
                    Limb limb = limbs[i];
                    if (limb.Removed || limb.IsSevered) { continue; }
                    PhysicsBody body = limb.body;
                    Vector2 diff = body.SimPosition - colliderSimPos;
                    if (diff.X * diff.X + diff.Y * diff.Y > 1e-6f || !ReferenceEquals(body.Submarine, colliderSub))
                    {
                        body.SetTransformIgnoreContacts(colliderSimPos, body.Rotation);
                        if (body.SimPosition != colliderSimPos || !ReferenceEquals(body.Submarine, colliderSub))
                        {
                            allGlued = false;
                        }
                    }
                    else
                    {
                        SkippedGluedLimbTransforms++;
                    }
                }
                state.LimbsGluedValid = allGlued;
                state.LastGluedColliderPos = colliderSimPos;
                state.LastGluedColliderSub = colliderSub;
                state.LastGluedLimbs = limbs;
            }
        }

        return false;
    }

    public static bool ShouldSkipSimpleFindHull(Ragdoll ragdoll)
    {
        if (!ragdoll.SimplePhysicsEnabled || Hull.EntityGrids == null) { return false; }
        var getHull = ragdollCurrentHullRef;
        var getChar = ragdollCharacterRef;
        if (getHull == null || getChar == null) { return false; }

        Hull? currentHull = getHull(ragdoll);
        if (currentHull == null || currentHull.Removed) { return false; }

        Character character = getChar(ragdoll);
        if (!ReferenceEquals(character.CurrentHull, currentHull)) { return false; }

        Submarine? charSub = character.Submarine;
        if (!ReferenceEquals(currentHull.Submarine, charSub)) { return false; }

        PhysicsBody? collider = ragdoll.Collider;
        if (collider == null) { return false; }

        Vector2 simPos = collider.SimPosition;
        if (!MathUtils.IsValid(simPos)) { return false; }

        Vector2 subPos = charSub == null ? Vector2.Zero : charSub.Position;
        SimpleRagdollState state = simpleStates.GetOrCreateValue(ragdoll);
        if (state.LastHullValid &&
            ReferenceEquals(state.LastHull, currentHull) &&
            ReferenceEquals(state.LastHullCharSub, charSub) &&
            state.LastHullSimPos == simPos &&
            state.LastHullSubPos == subPos)
        {
            SkippedSimpleFindHull++;
            return true;
        }

        Vector2 worldPos = charSub == null
            ? ConvertUnits.ToDisplayUnits(simPos)
            : ConvertUnits.ToDisplayUnits(simPos) + subPos;
        if (!MathUtils.IsValid(worldPos) || !Submarine.RectContains(currentHull.WorldRect, worldPos, inclusive: true))
        {
            state.LastHullValid = false;
            return false;
        }

        state.LastHullValid = true;
        state.LastHull = currentHull;
        state.LastHullCharSub = charSub;
        state.LastHullSimPos = simPos;
        state.LastHullSubPos = subPos;
        SkippedSimpleFindHull++;
        return true;
    }

    public static void ClampColliderVelocityIfNeeded(Ragdoll ragdoll)
    {
        PhysicsBody? collider = ragdoll.Collider;
        if (collider == null) { return; }
        float maxVel = Barotrauma.Networking.NetConfig.MaxPhysicsBodyVelocity;
        Vector2 v = collider.LinearVelocity;
        if (v.X >= -maxVel && v.X <= maxVel && v.Y >= -maxVel && v.Y <= maxVel)
        {
            SkippedRedundantClampWrites++;
            return;
        }
        collider.LinearVelocity = new Vector2(
            MathHelper.Clamp(v.X, -maxVel, maxVel),
            MathHelper.Clamp(v.Y, -maxVel, maxVel));
    }

    private static bool IsCharacterSleepEligible(Character character)
    {
        if (!character.Enabled ||
            character.Removed ||
            character.IsDead ||
            !character.CanMove ||
            !character.AllowInput ||
            character.IsRagdolled ||
            character.IsIncapacitated ||
            !(character.Stun <= 0.0f) ||
            character.SelectedBy != null ||
            character.MemState.Count != 0)
        {
            return false;
        }

        Item? selectedItem = character.SelectedItem;
        if (selectedItem != null)
        {
            Controller? ctrl = FindControllerComponent(selectedItem);
            if (ctrl != null && ReferenceEquals(ctrl.User, character) && ctrl.IsAttachedUser(character))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsAtHoverEquilibrium(
        float simPosY,
        float prevSimPosY,
        float targetY,
        Vector2 vel,
        float gravityY,
        float deltaTime)
    {
        float eqY = targetY - MathF.Abs(gravityY) * deltaTime / 5.0f;
        return MathF.Abs(simPosY - eqY) <= 0.015f &&
               MathF.Abs(vel.X) <= 0.01f &&
               MathF.Abs(vel.Y) <= 0.05f &&
               MathF.Abs(simPosY - prevSimPosY) <= 0.002f;
    }

    private static bool IsRagdollPhysicsSettled(
        Ragdoll ragdoll,
        SimpleRagdollState state,
        PhysicsBody collider,
        Body fb,
        Hull? currentHull,
        Vector2 simPos,
        float targetY,
        float deltaTime)
    {
        if (deltaTime <= 0.0f ||
            ragdoll.Frozen ||
            ragdoll.Invalid ||
            !ragdollOnGroundRef!(ragdoll) ||
            ragdollInWaterRef!(ragdoll) ||
            !ragdollLevitatingColliderRef!(ragdoll) ||
            ragdoll.Stairs != null ||
            ragdoll.IsHangingWithRope ||
            ragdoll.IsHoldingToRope ||
            ragdoll.IsDraggedWithRope ||
            ragdoll.IsFlyingWithItem ||
            (ragdoll is AnimController anim && anim.Anim == AnimController.Animation.Climbing) ||
            ragdoll.TargetMovement != Vector2.Zero ||
            ragdoll.movement != Vector2.Zero)
        {
            return false;
        }

        if (currentHull == null ||
            currentHull.Removed ||
            currentHull.Submarine == null ||
            !(currentHull.WaterVolume <= 0.0f) ||
            !(ragdollFlowForceToleranceRef!(ragdoll) <= 0.0f) ||
            !(ragdollStrongestImpactRef!(ragdoll) <= 0.0f) ||
            ragdollGetImpactQueueCount!(ragdoll) != 0 ||
            !fb.FixedRotation ||
            !(MathF.Abs(collider.Rotation) <= 0.001f) ||
            !FarseerPhysicsOpt.HasZeroForceAndTorque(fb) ||
            HasHullFlow(currentHull))
        {
            return false;
        }

        Vector2 fn = ragdollFloorNormalRef!(ragdoll);
        if (!(MathF.Abs(fn.X) < 0.01f && fn.Y > 0.99f))
        {
            return false;
        }

        float gravityY = GameMain.World?.Gravity.Y ?? -9.82f;
        return IsAtHoverEquilibrium(simPos.Y, state.LastSimPosY, targetY, collider.LinearVelocity, gravityY, deltaTime);
    }

    public static bool TryHandleSimpleColliderSleep(Ragdoll ragdoll, float deltaTime)
    {
        if (ragdollCharacterRef == null || ragdollCurrentHullRef == null || ragdollOnGroundRef == null ||
            ragdollInWaterRef == null || ragdollLevitatingColliderRef == null || ragdollFlowForceToleranceRef == null ||
            ragdollStrongestImpactRef == null || ragdollFloorNormalRef == null || ragdollStandOnFloorYRef == null ||
            ragdollGetImpactQueueCount == null)
        {
            return false;
        }

        PhysicsBody? collider = ragdoll.Collider;
        Body? fb = collider?.FarseerBody;
        if (!ragdoll.SimplePhysicsEnabled || collider == null || fb == null || !collider.Enabled)
        {
            if (simpleStates.TryGetValue(ragdoll, out SimpleRagdollState? st) && st.SleptByOpt)
            {
                st.WakeCollider(ragdoll);
            }
            return false;
        }

        SimpleRagdollState state = simpleStates.GetOrCreateValue(ragdoll);
        bool isAwake = FarseerPhysicsOpt.IsBodyAwake(fb);
        if (state.SleptByOpt && (isAwake || !ReferenceEquals(collider, state.SleepCollider)))
        {
            state.WakeCollider(ragdoll);
            return false;
        }

        Character character = ragdollCharacterRef(ragdoll);
        if (!IsCharacterSleepEligible(character))
        {
            state.SettledTicks = 0;
            state.LastSimPosY = float.NaN;
            if (state.SleptByOpt)
            {
                state.WakeCollider(ragdoll);
            }
            return false;
        }

        Hull? currentHull = ragdollCurrentHullRef(ragdoll);
        Vector2 simPos = collider.SimPosition;
        float targetY = ragdollStandOnFloorYRef(ragdoll) +
            (MathF.Abs(MathF.Cos(collider.Rotation)) * collider.Height * 0.5f) +
            collider.Radius +
            ragdoll.ColliderHeightFromFloor;

        bool settled = IsRagdollPhysicsSettled(ragdoll, state, collider, fb, currentHull, simPos, targetY, deltaTime);
        state.LastSimPosY = simPos.Y;

        if (!settled)
        {
            state.SettledTicks = 0;
            if (state.SleptByOpt)
            {
                state.WakeCollider(ragdoll);
            }
            return false;
        }

        if (state.SleptByOpt)
        {
            if (ReferenceEquals(currentHull, state.SleepHull) &&
                simPos == state.LastSettledSimPos &&
                MathF.Abs(targetY - state.LastSettledTargetY) <= 0.005f)
            {
                SimpleColliderSleepTicks++;
                return true;
            }

            state.WakeCollider(ragdoll);
            return false;
        }

        if (state.SettledTicks == 0 ||
            MathF.Abs(simPos.X - state.LastSettledSimPos.X) > 0.005f ||
            MathF.Abs(targetY - state.LastSettledTargetY) > 0.005f ||
            !ReferenceEquals(currentHull, state.SleepHull))
        {
            state.SettledTicks = 1;
            state.LastSettledSimPos = simPos;
            state.LastSettledTargetY = targetY;
            state.SleepHull = currentHull;
        }
        else if (++state.SettledTicks >= 30)
        {
            FarseerPhysicsOpt.SetBodyAsleepSilent(fb);
            state.SleptByOpt = true;
            state.SleepHull = currentHull;
            state.SleepCollider = collider;
            state.LastSettledSimPos = simPos;
            state.LastSettledTargetY = targetY;
            SimpleColliderSleeps++;
            SimpleColliderSleepTicks++;
            return true;
        }

        return false;
    }

    public static bool ShouldSkipCheckDistFromCollider(Ragdoll ragdoll)
    {
        if (!ragdoll.SimplePhysicsEnabled) { return false; }
        var getCollDisabled = ragdollCollisionsDisabledRef;
        if (getCollDisabled == null || getCollDisabled(ragdoll)) { return false; }

        SkippedSimpleCheckDist++;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanSkipSimpleLimbUpdate(
        Limb limb,
        AccessTools.FieldRef<Limb, float> getReEnableTimer)
    {
        Dictionary<ActionType, List<StatusEffect>> effects = limb.StatusEffects;
        if (effects.Count != 0 &&
            (effects.ContainsKey(ActionType.Always) || effects.ContainsKey(ActionType.OnActive)))
        {
            return false;
        }
        return limb.Params.BlinkFrequency <= 0.0f &&
               getReEnableTimer(limb) <= -1.0f &&
               limb.attack == null;
    }

    public static bool TryUpdateSimplePhysicsLimbs(Ragdoll ragdoll, float deltaTime)
    {
        if (!ragdoll.SimplePhysicsEnabled) { return false; }

        var getHull = ragdollCurrentHullRef;
        var getChar = ragdollCharacterRef;
        var getLimbs = ragdollLimbsRef;
        var getHeadInWater = ragdollHeadInWaterRef;
        var getSurfaceY = ragdollSurfaceYRef;
        var getReEnableTimer = limbReEnableTimerRef;
        if (getHull == null || getChar == null || getLimbs == null ||
            getHeadInWater == null || getSurfaceY == null || getReEnableTimer == null)
        {
            return false;
        }

        Hull? currentHull = getHull(ragdoll);
        if (currentHull == null || Hull.EntityGrids == null) { return false; }

        PhysicsBody? collider = ragdoll.Collider;
        if (collider == null) { return false; }

        Limb[]? limbs = getLimbs(ragdoll);
        if (limbs == null) { return false; }

        Vector2 colliderSimPos = collider.SimPosition;
        Vector2 colliderDisplayPos = ConvertUnits.ToDisplayUnits(colliderSimPos);
        Submarine? charSub = getChar(ragdoll).Submarine;
        Vector2 colliderWorldPos = charSub == null ? colliderDisplayPos : colliderDisplayPos + charSub.Position;
        Rectangle hullWorldRect = currentHull.WorldRect;

        if (!Submarine.RectContains(hullWorldRect, colliderWorldPos, inclusive: true))
        {
            return false;
        }

        SimpleRagdollLimbLoops++;

        bool hullDry = currentHull.WaterVolume <= 0.0f;
        bool forceStanding = ragdoll.forceStanding;

        for (int i = 0; i < limbs.Length; i++)
        {
            Limb limb = limbs[i];
            PhysicsBody? body = limb.body;
            bool glued = !limb.IsSevered && body != null && !body.Enabled;
            bool exactPos = false;

            if (glued)
            {
                Vector2 diff = body!.SimPosition - colliderSimPos;
                if (diff.X == 0.0f && diff.Y == 0.0f)
                {
                    exactPos = true;
                }
                else if (diff.X * diff.X + diff.Y * diff.Y > 1e-6f ||
                         !Submarine.RectContains(hullWorldRect, limb.WorldPosition, inclusive: true))
                {
                    glued = false;
                }
            }

            if (glued && hullDry)
            {
                SkippedSimpleLimbFindHulls++;
                limb.InWater = false;
                limb.Hull = currentHull;

                if (CanSkipSimpleLimbUpdate(limb, getReEnableTimer))
                {
                    SkippedSimpleLimbUpdates++;
                }
                else
                {
                    limb.Update(deltaTime);
                }
                continue;
            }

            Hull? newHull;
            Vector2 limbPos;
            if (glued)
            {
                SkippedSimpleLimbFindHulls++;
                newHull = currentHull;
                limbPos = exactPos ? colliderDisplayPos : limb.Position;
            }
            else
            {
                newHull = Hull.FindHull(limb.WorldPosition, currentHull);
                limbPos = limb.Position;
            }

            bool prevInWater = limb.InWater;
            bool limbInWater = false;

            if (forceStanding)
            {
                limbInWater = false;
            }
            else if (newHull == null)
            {
                limbInWater = true;
                if (limb.type == LimbType.Head) { getHeadInWater(ragdoll) = true; }
            }
            else if (newHull.WaterVolume > 0.0f && Submarine.RectContains(newHull.Rect, limbPos))
            {
                if (limbPos.Y < newHull.Surface)
                {
                    limbInWater = true;
                    getSurfaceY(ragdoll) = newHull.Surface;
                    if (limb.type == LimbType.Head) { getHeadInWater(ragdoll) = true; }
                }

                limb.InWater = limbInWater;
                if (Math.Abs(limb.LinearVelocity.Y) > 5.0f && limbInWater != prevInWater && newHull == limb.Hull)
                {
#if CLIENT
                    ragdollSplashDelegate?.Invoke(ragdoll, limb, newHull);
#endif
                    if (limb.LinearVelocity.Y < 0.0f)
                    {
                        Vector2 impulse = limb.LinearVelocity * limb.Mass;
                        int n = (int)((limbPos.X - newHull.Rect.X) / Hull.WaveWidth);
                        newHull.WaveVel[n] += MathHelper.Clamp(impulse.Y, -5.0f, 5.0f);
                    }
                }
                limb.Hull = newHull;
                if (glued && !limbInWater && CanSkipSimpleLimbUpdate(limb, getReEnableTimer))
                {
                    SkippedSimpleLimbUpdates++;
                }
                else
                {
                    limb.Update(deltaTime);
                }
                continue;
            }

            limb.InWater = limbInWater;
            limb.Hull = newHull;
            if (glued && !limbInWater && CanSkipSimpleLimbUpdate(limb, getReEnableTimer))
            {
                SkippedSimpleLimbUpdates++;
            }
            else
            {
                limb.Update(deltaTime);
            }
        }

        return true;
    }

    private static int FindCheckDistCallIndex(List<CodeInstruction> list, MethodInfo mCheckDist)
    {
        for (int i = 1; i < list.Count - 1; i++)
        {
            if (IlMatchHelpers.IsCallTo(list[i], mCheckDist) && list[i - 1].opcode == OpCodes.Ldarg_0)
            {
                return i;
            }
        }
        return -1;
    }

    private static bool TryFindLimbLoopBounds(
        List<CodeInstruction> list,
        int checkDistCallIdx,
        MethodInfo mGetLimbs,
        MethodInfo mLimbUpdate,
        out int loopStartIdx,
        out int loopEndIdx)
    {
        loopStartIdx = -1;
        loopEndIdx = -1;

        int limbUpdateIdx = -1;
        for (int i = checkDistCallIdx + 1; i < list.Count; i++)
        {
            if (IlMatchHelpers.IsCallTo(list[i], mLimbUpdate))
            {
                limbUpdateIdx = i;
                break;
            }
        }
        if (limbUpdateIdx < 10) { return false; }

        bool sawLdlen = false;
        for (int i = limbUpdateIdx + 1; i < Math.Min(list.Count - 1, limbUpdateIdx + 15); i++)
        {
            if (list[i].opcode == OpCodes.Ldlen) { sawLdlen = true; }
            if (sawLdlen && (list[i].opcode == OpCodes.Blt || list[i].opcode == OpCodes.Blt_S))
            {
                loopEndIdx = i;
                break;
            }
        }
        if (loopEndIdx < 0 || loopEndIdx + 1 >= list.Count) { return false; }

        for (int i = limbUpdateIdx - 1; i >= Math.Max(1, limbUpdateIdx - 170); i--)
        {
            if (IlMatchHelpers.IsCallTo(list[i], mGetLimbs) &&
                list[i - 1].opcode == OpCodes.Ldarg_0 &&
                i + 2 < limbUpdateIdx &&
                list[i + 2].opcode == OpCodes.Ldc_I4_0)
            {
                loopStartIdx = i - 1;
                break;
            }
        }
        return loopStartIdx > checkDistCallIdx;
    }

    private static bool TryFindHullAnchor(
        List<CodeInstruction> list,
        int checkDistCallIdx,
        int loopStartIdx,
        MethodInfo? mUpdateCollCat,
        MethodInfo? mFindHull,
        MethodInfo? mPreventOut,
        out int findHullStartIdx,
        out int findHullCallIdx)
    {
        findHullStartIdx = -1;
        findHullCallIdx = -1;
        if (mUpdateCollCat == null || mFindHull == null || mPreventOut == null) { return false; }

        for (int i = checkDistCallIdx + 1; i < Math.Min(loopStartIdx, checkDistCallIdx + 20); i++)
        {
            if (!IlMatchHelpers.IsCallTo(list[i], mUpdateCollCat)) { continue; }
            for (int j = i + 2; j < Math.Min(loopStartIdx, i + 16); j++)
            {
                if (IlMatchHelpers.IsCallTo(list[j], mFindHull) &&
                    list[i + 1].opcode == OpCodes.Ldarg_0 &&
                    j + 2 < loopStartIdx &&
                    list[j + 1].opcode == OpCodes.Ldarg_0 &&
                    IlMatchHelpers.IsCallTo(list[j + 2], mPreventOut))
                {
                    findHullStartIdx = i + 1;
                    findHullCallIdx = j;
                    return true;
                }
            }
            break;
        }
        return false;
    }

    private static bool TryFindClampVelocityAnchor(
        List<CodeInstruction> list,
        int searchStart,
        int loopStartIdx,
        MethodInfo? mGetCollider,
        MethodInfo? mSetLinVel,
        MethodInfo? mClampFloat,
        ConstructorInfo? ctorVec2,
        out int clampStartIdx,
        out int clampEndIdx)
    {
        clampStartIdx = -1;
        clampEndIdx = -1;
        if (mGetCollider == null || mSetLinVel == null || mClampFloat == null || ctorVec2 == null) { return false; }

        for (int i = searchStart; i < loopStartIdx; i++)
        {
            if (!IlMatchHelpers.IsCallTo(list[i], mSetLinVel) ||
                i < 15 ||
                list[i - 1].opcode != OpCodes.Newobj ||
                !ReferenceEquals(list[i - 1].operand, ctorVec2))
            {
                continue;
            }

            int clampCount = 0;
            int getColliderCount = 0;
            int receiverStart = -1;
            for (int j = i - 2; j >= Math.Max(searchStart, i - 35); j--)
            {
                if (IlMatchHelpers.IsCallTo(list[j], mClampFloat))
                {
                    clampCount++;
                }
                else if (IlMatchHelpers.IsCallTo(list[j], mGetCollider))
                {
                    getColliderCount++;
                    if (getColliderCount == 3 && j > searchStart && list[j - 1].opcode == OpCodes.Ldarg_0)
                    {
                        receiverStart = j - 1;
                        break;
                    }
                }
            }

            if (clampCount != 2 || receiverStart < searchStart) { continue; }

            bool hasInteriorLabel = false;
            for (int k = receiverStart + 1; k <= i; k++)
            {
                if (list[k].labels.Count > 0)
                {
                    hasInteriorLabel = true;
                    break;
                }
            }
            if (!hasInteriorLabel)
            {
                clampStartIdx = receiverStart;
                clampEndIdx = i;
                return true;
            }
        }
        return false;
    }

    private static int FindAfterLevitationIndex(
        List<CodeInstruction> list,
        int loopEndIdx,
#if CLIENT
        MethodInfo? mUpdateProjSpec
#else
        FieldInfo? fForceNotStanding
#endif
    )
    {
#if CLIENT
        if (mUpdateProjSpec == null) { return -1; }
        for (int i = loopEndIdx + 4; i < list.Count; i++)
        {
            if (IlMatchHelpers.IsCallTo(list[i], mUpdateProjSpec) &&
                list[i - 3].opcode == OpCodes.Ldarg_0 &&
                list[i - 2].opcode == OpCodes.Ldarg_1 &&
                list[i - 1].opcode == OpCodes.Ldarg_2)
            {
                return i - 3;
            }
        }
#else
        if (fForceNotStanding == null) { return -1; }
        for (int i = loopEndIdx + 3; i < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Stfld &&
                ReferenceEquals(list[i].operand, fForceNotStanding) &&
                list[i - 2].opcode == OpCodes.Ldarg_0 &&
                list[i - 1].opcode == OpCodes.Ldc_I4_0)
            {
                return i - 2;
            }
        }
#endif
        return -1;
    }

    private static IEnumerable<CodeInstruction> Transpile_Ragdoll_UpdateRagdoll(
        IEnumerable<CodeInstruction> instructions,
        ILGenerator il)
    {
        var list = new List<CodeInstruction>(instructions);

        MethodInfo? mCheckDist = AccessTools.Method(typeof(Ragdoll), "CheckDistFromCollider", Type.EmptyTypes);
        MethodInfo? mUpdateCollCat = AccessTools.Method(typeof(Ragdoll), "UpdateCollisionCategories", Type.EmptyTypes);
        MethodInfo? mFindHull = AccessTools.Method(typeof(Ragdoll), nameof(Ragdoll.FindHull), new[] { typeof(Vector2?), typeof(bool), typeof(bool) });
        MethodInfo? mPreventOut = AccessTools.Method(typeof(Ragdoll), "PreventOutsideCollision", Type.EmptyTypes);
        MethodInfo? mGetCollider = AccessTools.PropertyGetter(typeof(Ragdoll), nameof(Ragdoll.Collider));
        MethodInfo? mSetLinVel = AccessTools.PropertySetter(typeof(PhysicsBody), nameof(PhysicsBody.LinearVelocity));
        MethodInfo? mClampFloat = AccessTools.Method(typeof(MathHelper), nameof(MathHelper.Clamp), new[] { typeof(float), typeof(float), typeof(float) });
        ConstructorInfo? ctorVec2 = AccessTools.Constructor(typeof(Vector2), new[] { typeof(float), typeof(float) });
        MethodInfo? mGetLimbs = AccessTools.PropertyGetter(typeof(Ragdoll), nameof(Ragdoll.Limbs));
        MethodInfo? mLimbUpdate = AccessTools.Method(typeof(Limb), nameof(Limb.Update), new[] { typeof(float) });
#if CLIENT
        MethodInfo? mUpdateProjSpec = AccessTools.Method(typeof(Ragdoll), "UpdateProjSpecific", new[] { typeof(float), typeof(Camera) });
#else
        FieldInfo? fForceNotStanding = AccessTools.Field(typeof(Ragdoll), nameof(Ragdoll.forceNotStanding));
#endif
        MethodInfo? mShouldSkipCheckDist = AccessTools.Method(typeof(RagdollAndSimplePhysicsOpt), nameof(ShouldSkipCheckDistFromCollider));
        MethodInfo? mShouldSkipFindHull = AccessTools.Method(typeof(RagdollAndSimplePhysicsOpt), nameof(ShouldSkipSimpleFindHull));
        MethodInfo? mClampVelIfNeeded = AccessTools.Method(typeof(RagdollAndSimplePhysicsOpt), nameof(ClampColliderVelocityIfNeeded));
        MethodInfo? mTryUpdateSimpleLimbs = AccessTools.Method(typeof(RagdollAndSimplePhysicsOpt), nameof(TryUpdateSimplePhysicsLimbs));
        MethodInfo? mTryHandleSleep = AccessTools.Method(typeof(RagdollAndSimplePhysicsOpt), nameof(TryHandleSimpleColliderSleep), new[] { typeof(Ragdoll), typeof(float) });

        if (mCheckDist == null || mGetLimbs == null || mLimbUpdate == null ||
            mShouldSkipCheckDist == null || mTryUpdateSimpleLimbs == null)
        {
            return list;
        }

        int checkDistCallIdx = FindCheckDistCallIndex(list, mCheckDist);
        if (checkDistCallIdx < 1) { return list; }

        if (!TryFindLimbLoopBounds(list, checkDistCallIdx, mGetLimbs, mLimbUpdate, out int loopStartIdx, out int loopEndIdx))
        {
            return list;
        }

        int findHullStartIdx = -1;
        int findHullCallIdx = -1;
        if (mShouldSkipFindHull != null)
        {
            TryFindHullAnchor(list, checkDistCallIdx, loopStartIdx, mUpdateCollCat, mFindHull, mPreventOut, out findHullStartIdx, out findHullCallIdx);
        }

        int clampStartIdx = -1;
        int clampEndIdx = -1;
        if (mClampVelIfNeeded != null)
        {
            int searchStart = findHullCallIdx > 0 ? findHullCallIdx + 1 : checkDistCallIdx + 1;
            TryFindClampVelocityAnchor(list, searchStart, loopStartIdx, mGetCollider, mSetLinVel, mClampFloat, ctorVec2, out clampStartIdx, out clampEndIdx);
        }

        int afterLevitationIdx = mTryHandleSleep != null
#if CLIENT
            ? FindAfterLevitationIndex(list, loopEndIdx, mUpdateProjSpec)
#else
            ? FindAfterLevitationIndex(list, loopEndIdx, fForceNotStanding)
#endif
            : -1;

        var splices = new List<(int Index, int RemoveCount, CodeInstruction[] Insert)>(5);

        Label afterCheckDist = il.DefineLabel();
        list[checkDistCallIdx + 1].labels.Add(afterCheckDist);
        splices.Add((
            checkDistCallIdx - 1,
            0,
            new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, mShouldSkipCheckDist),
                new CodeInstruction(OpCodes.Brtrue, afterCheckDist)
            }));

        if (findHullStartIdx > checkDistCallIdx && findHullCallIdx > findHullStartIdx &&
            (clampStartIdx < 0 || findHullCallIdx < clampStartIdx))
        {
            Label afterFindHull = il.DefineLabel();
            list[findHullCallIdx + 1].labels.Add(afterFindHull);
            splices.Add((
                findHullStartIdx,
                0,
                new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, mShouldSkipFindHull!),
                    new CodeInstruction(OpCodes.Brtrue, afterFindHull)
                }));
            findHullGuardApplied = true;
        }

        if (clampStartIdx > 0 && clampEndIdx > clampStartIdx && clampEndIdx < loopStartIdx)
        {
            splices.Add((
                clampStartIdx,
                clampEndIdx - clampStartIdx + 1,
                new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, mClampVelIfNeeded!)
                }));
            clampVelGuardApplied = true;
        }

        Label afterLimbLoop = il.DefineLabel();
        list[loopEndIdx + 1].labels.Add(afterLimbLoop);
        splices.Add((
            loopStartIdx,
            0,
            new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, mTryUpdateSimpleLimbs),
                new CodeInstruction(OpCodes.Brtrue, afterLimbLoop)
            }));

        if (afterLevitationIdx > loopEndIdx + 1)
        {
            Label afterLevitation = il.DefineLabel();
            list[afterLevitationIdx].labels.Add(afterLevitation);
            splices.Add((
                loopEndIdx + 1,
                0,
                new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Call, mTryHandleSleep!),
                    new CodeInstruction(OpCodes.Brtrue, afterLevitation)
                }));
            sleepGuardApplied = true;
        }

        splices.Sort(static (a, b) => b.Index.CompareTo(a.Index));
        for (int i = 0; i < splices.Count; i++)
        {
            (int index, int removeCount, CodeInstruction[] insert) = splices[i];
            if (list[index].labels.Count > 0)
            {
                insert[0].labels.AddRange(list[index].labels);
                list[index].labels.Clear();
            }
            if (removeCount > 0)
            {
                list.RemoveRange(index, removeCount);
            }
            list.InsertRange(index, insert);
        }

        updateRagdollTranspilerApplied = true;
        return list;
    }

#if CLIENT
    public static void ApplyNetPlayerColliderVelocity(
        Ragdoll ragdoll,
        Vector2 newPosition,
        Vector2 newVelocity,
        float newAngularVelocity)
    {
        PhysicsBody? collider = ragdoll.Collider;
        if (collider == null) { return; }

        Body? fb = collider.FarseerBody;
        if (fb != null && !FarseerPhysicsOpt.IsBodyAwake(fb))
        {
            if (simpleStates.TryGetValue(ragdoll, out SimpleRagdollState? state) && state.SleptByOpt)
            {
                Character? character = ragdollCharacterRef?.Invoke(ragdoll);
                float errorTolerance = character != null &&
                    ragdoll.ColliderControlsMovement &&
                    (!character.IsRagdolled || ragdoll.IsHangingWithRope)
                    ? 0.01f
                    : 0.2f;
                float distSqrd = Vector2.DistanceSquared(newPosition, collider.SimPosition);
                if (distSqrd <= errorTolerance &&
                    ragdoll.TargetMovement == Vector2.Zero &&
                    MathF.Abs(newVelocity.X) <= 0.01f &&
                    MathF.Abs(newVelocity.Y) <= 0.05f &&
                    MathF.Abs(newAngularVelocity) <= 0.001f)
                {
                    SkippedRedundantVelWrites++;
                    return;
                }

                state.WakeCollider(ragdoll);
            }
            else if (MathF.Abs(newVelocity.X) <= 1e-6f &&
                     MathF.Abs(newVelocity.Y) <= 1e-6f &&
                     MathF.Abs(newAngularVelocity) <= 1e-6f)
            {
                SkippedRedundantVelWrites++;
                return;
            }
        }

        Vector2 curVel = collider.LinearVelocity;
        if (!(MathF.Abs(newVelocity.X - curVel.X) <= 1e-6f && MathF.Abs(newVelocity.Y - curVel.Y) <= 1e-6f))
        {
            collider.LinearVelocity = newVelocity;
        }
        else
        {
            SkippedRedundantVelWrites++;
        }

        float curAngVel = collider.AngularVelocity;
        if (!(MathF.Abs(newAngularVelocity - curAngVel) <= 1e-6f))
        {
            collider.AngularVelocity = newAngularVelocity;
        }
        else
        {
            SkippedRedundantVelWrites++;
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_Ragdoll_UpdateNetPlayerPositionProjSpecific(
        IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mGetCollider = AccessTools.PropertyGetter(typeof(Ragdoll), nameof(Ragdoll.Collider));
        MethodInfo? mSetLinVel = AccessTools.PropertySetter(typeof(PhysicsBody), nameof(PhysicsBody.LinearVelocity));
        MethodInfo? mSetAngVel = AccessTools.PropertySetter(typeof(PhysicsBody), nameof(PhysicsBody.AngularVelocity));
        MethodInfo? mDistSq = AccessTools.Method(typeof(Vector2), nameof(Vector2.DistanceSquared), new[] { typeof(Vector2), typeof(Vector2) });
        MethodInfo? mHelper = AccessTools.Method(
            typeof(RagdollAndSimplePhysicsOpt),
            nameof(ApplyNetPlayerColliderVelocity),
            new[] { typeof(Ragdoll), typeof(Vector2), typeof(Vector2), typeof(float) });

        if (mGetCollider == null || mSetLinVel == null || mSetAngVel == null || mDistSq == null || mHelper == null)
        {
            return list;
        }

        int corrIdx = -1;
        for (int i = 4; i < list.Count; i++)
        {
            if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                list[i].operand is MethodInfo mi &&
                mi.DeclaringType == typeof(PhysicsBody) &&
                mi.Name == nameof(PhysicsBody.CorrectPosition) &&
                IlMatchHelpers.IsLdloca(list[i - 4].opcode) &&
                IlMatchHelpers.IsLdloca(list[i - 3].opcode) &&
                IlMatchHelpers.IsLdloca(list[i - 2].opcode) &&
                IlMatchHelpers.IsLdloca(list[i - 1].opcode))
            {
                corrIdx = i;
                break;
            }
        }
        if (corrIdx < 4) { return list; }

        object? newPosLocal = list[corrIdx - 4].operand;
        if (newPosLocal == null) { return list; }

        int startIdx = -1;
        for (int i = corrIdx + 1; i <= Math.Min(list.Count - 9, corrIdx + 45); i++)
        {
            if (list[i].opcode == OpCodes.Ldarg_0 &&
                IlMatchHelpers.IsCallTo(list[i + 1], mGetCollider) &&
                IlMatchHelpers.IsLdloc(list[i + 2].opcode) &&
                IlMatchHelpers.IsCallTo(list[i + 3], mSetLinVel) &&
                list[i + 4].opcode == OpCodes.Ldarg_0 &&
                IlMatchHelpers.IsCallTo(list[i + 5], mGetCollider) &&
                IlMatchHelpers.IsLdloc(list[i + 6].opcode) &&
                IlMatchHelpers.IsCallTo(list[i + 7], mSetAngVel))
            {
                bool hasInteriorLabel = false;
                for (int k = i + 1; k <= i + 7; k++)
                {
                    if (list[k].labels.Count > 0)
                    {
                        hasInteriorLabel = true;
                        break;
                    }
                }
                if (hasInteriorLabel) { continue; }

                bool sawDistSq = false;
                for (int j = i + 8; j < Math.Min(list.Count, i + 20); j++)
                {
                    if (IlMatchHelpers.IsCallTo(list[j], mDistSq))
                    {
                        sawDistSq = true;
                        break;
                    }
                }
                if (!sawDistSq) { continue; }

                startIdx = i;
                break;
            }
        }

        if (startIdx < 0) { return list; }

        var preservedLabels = new List<Label>(list[startIdx].labels);
        var ldVel = new CodeInstruction(list[startIdx + 2].opcode, list[startIdx + 2].operand);
        var ldAngVel = new CodeInstruction(list[startIdx + 6].opcode, list[startIdx + 6].operand);

        var replacement = new List<CodeInstruction>(5)
        {
            new CodeInstruction(OpCodes.Ldarg_0) { labels = preservedLabels },
            new CodeInstruction(OpCodes.Ldloc, newPosLocal),
            ldVel,
            ldAngVel,
            new CodeInstruction(OpCodes.Call, mHelper)
        };

        list.RemoveRange(startIdx, 8);
        list.InsertRange(startIdx, replacement);
        netPlayerPosTranspilerApplied = true;
        return list;
    }

    private static bool Pre_Ragdoll_UpdateProjSpecific(Ragdoll __instance, float deltaTime)
    {
        var getChar = ragdollCharacterRef;
        if (getChar == null) { return true; }

        Character character = getChar(__instance);
        if (!character.IsVisible) { return false; }

        ProjSpecificFastCalls++;

        LimbJoint[]? joints = __instance.LimbJoints;
        if (joints != null)
        {
            for (int i = 0; i < joints.Length; i++)
            {
                LimbJoint joint = joints[i];
                if (joint != null &&
                    joint.LimbA.ActiveDeformations.Count > 0 &&
                    joint.LimbB.ActiveDeformations.Count > 0)
                {
                    joint.UpdateDeformations(deltaTime);
                }
            }
        }

        HashSet<SpriteDeformation> deformations = __instance.SpriteDeformations;
        if (deformations.Count > 0)
        {
            bool isDead = character.IsDead;
            bool inWater = character.AnimController.InWater;
            AnimController? animator = __instance as AnimController;
            foreach (SpriteDeformation deformation in deformations)
            {
                if (isDead && deformation.Params.StopWhenHostIsDead) { continue; }
                if (!inWater && deformation.Params.OnlyInWater) { continue; }
                if (deformation.Params.UseMovementSine)
                {
                    if (animator != null)
                    {
                        deformation.Phase = MathUtils.WrapAngleTwoPi(
                            animator.WalkPos * deformation.Params.Frequency + MathHelper.Pi * deformation.Params.SineOffset);
                    }
                }
                else
                {
                    deformation.Update(deltaTime);
                }
            }
        }

        return false;
    }
#endif
}
