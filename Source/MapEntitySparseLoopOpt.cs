using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
#if SERVER
using Barotrauma.Networking;
#endif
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

internal sealed partial class MapEntitySparseLoopOpt : ITurboModule
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "aiTarget")]
    private static extern ref AITarget? EntityAiTarget(Entity entity);

    // List<T>._version (concrete closed types for .NET 8 UnsafeAccessor)
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int ItemListVersion(List<Item> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int PoweredListVersion(List<Powered> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int ConnListVersion(List<Connection> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int CompListVersion(List<ItemComponent> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int MapEntityListVersion(List<MapEntity> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int ItemPrefabSetVersion(HashSet<ItemPrefab> set);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int WireSetVersion(HashSet<Wire> set);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "visibleEntities")]
    private static extern ref List<MapEntity>? SubVisibleEntities(Submarine? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "prevCullTime")]
    private static extern ref double SubPrevCullTime(Submarine? _);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "loopingSoundChannel")]
    private static extern ref SoundChannel? IcLoopingSoundChannel(ItemComponent ic);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "playingOneshotSoundChannels")]
    private static extern ref List<SoundChannel> IcPlayingOneshots(ItemComponent ic);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "recipientsDirty")]
    private static extern ref bool ConnRecipientsDirty(Connection conn);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "recipients")]
    private static extern ref List<Connection> ConnRecipientsList(Connection conn);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "update")]
    private static extern ref bool HullUpdateFlag(Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lethalPressure")]
    private static extern ref float HullLethalPressure(Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "decals")]
    private static extern ref List<Decal> HullDecals(Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "oxygen")]
    private static extern ref float HullOxygen(Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "waterVolume")]
    private static extern ref float HullWaterVolume(Hull hull);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "drawSurface")]
    private static extern ref float HullDrawSurface(Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "serverUpdateDelay")]
    private static extern ref float HullServerUpdateDelay(Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "networkUpdatePending")]
    private static extern ref bool HullNetworkUpdatePending(Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "remoteFireSources")]
    private static extern ref Hull.NetworkFireSource[]? HullRemoteFireSources(Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "remoteBackgroundSections")]
    private static extern ref List<BackgroundSection> HullRemoteBackgroundSections(Hull hull);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastReceivedSignal")]
    private static extern ref Wire.VisualSignal WireLastReceivedSignal(Wire wire);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateProjSpecific")]
    private static extern void CallHullUpdateProjSpecific(Hull hull, float deltaTime, Camera cam);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "waterFlowThisFrame")]
    private static extern ref float GapWaterFlowThisFrame(Gap gap);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "updateCount")]
    private static extern ref int GapUpdateCount(Gap gap);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "flowForce")]
    private static extern ref Vector2 GapFlowForce(Gap gap);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lerpedFlowForce")]
    private static extern ref Vector2 GapLerpedFlowForce(Gap gap);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "overlappingGapsDirty")]
    private static extern ref bool GapOverlappingGapsDirty(Gap gap);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "wasRoomToRoom")]
    private static extern ref bool GapWasRoomToRoom(Gap gap);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "open")]
    private static extern ref float GapOpen(Gap gap);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "outsideColliderRaycastTimer")]
    private static extern ref float GapOutsideColliderRaycastTimer(Gap gap);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "powerIn")]
    private static extern ref Connection? PoweredPowerIn(Powered p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "powerOuts")]
    private static extern ref List<Connection> PoweredPowerOuts(Powered p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "voltage")]
    private static extern ref float PoweredVoltage(Powered p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "minVoltage")]
    private static extern ref float PoweredMinVoltage(Powered p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "powerConsumption")]
    private static extern ref float PoweredPowerConsumption(Powered p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currPowerConsumption")]
    private static extern ref float PoweredCurrPowerConsumption(Powered p);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "powerOnSound")]
    private static extern ref RoundSound? PoweredPowerOnSound(Powered p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "powerOnSoundPlayed")]
    private static extern ref bool PoweredPowerOnSoundPlayed(Powered p);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "connections")]
    private static extern ref Dictionary<string, Connection>? ItemConnections(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hasStatusEffectsOfType")]
    private static extern ref bool[] ItemHasStatusEffects(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "updateableComponents")]
    private static extern ref List<ItemComponent> ItemUpdateableComps(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "impactQueue")]
    private static extern ref ConcurrentQueue<float>? ItemImpactQueue(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isDroppedStackOwner")]
    private static extern ref bool ItemIsDroppedStackOwner(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "droppedStack")]
    private static extern ref List<Item>? ItemDroppedStack(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "parentInventory")]
    private static extern ref Inventory? ItemParentInventory(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hasInWaterStatusEffects")]
    private static extern ref bool ItemHasInWaterSE(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hasNotInWaterStatusEffects")]
    private static extern ref bool ItemHasNotInWaterSE(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "inWater")]
    private static extern ref bool ItemInWater(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "inWaterProofContainer")]
    private static extern ref bool ItemInWaterProofContainer(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "transformDirty")]
    private static extern ref bool ItemTransformDirty(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "condition")]
    private static extern ref float ItemCondition(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateNetPosition")]
    private static extern void CallItemUpdateNetPosition(Item item, float deltaTime);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyWaterForces")]
    private static extern void CallItemApplyWaterForces(Item item);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Splash")]
    private static extern void CallItemSplash(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "activeContainedSprite")]
    private static extern ref ContainedItemSprite? ItemActiveContainedSprite(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "activeSprite")]
    private static extern ref Sprite? ItemActiveSprite(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spriteAnimState")]
    private static extern ref Dictionary<DecorativeSprite, DecorativeSprite.State> ItemSpriteAnimState(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spriteAnimState")]
    private static extern ref Dictionary<DecorativeSprite, DecorativeSprite.State> StructureSpriteAnimState(Structure st);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "blinkTimer")]
    private static extern ref float DecorativeSpriteBlinkTimer(DecorativeSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Upgrades")]
    private static extern ref List<Upgrade> MapEntityUpgrades(MapEntity me);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<IsActiveConditionals>k__BackingField")]
    private static extern ref List<PropertyConditional> DecorativeSpriteIsActiveConds(DecorativeSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<AnimationConditionals>k__BackingField")]
    private static extern ref List<PropertyConditional> DecorativeSpriteAnimConds(DecorativeSprite ds);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isActive")]
    private static extern ref bool CompIsActiveField(ItemComponent ic);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "canBeSelected")]
    private static extern ref bool CompCanBeSelected(ItemComponent ic);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "canBePicked")]
    private static extern ref bool CompCanBePicked(ItemComponent ic);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "statusEffectLists")]
    private static extern ref Dictionary<ActionType, List<StatusEffect>>? CompStatusEffectLists(ItemComponent ic);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevColorSignal")]
    private static extern ref string? ItemLabelPrevColorSignal(ItemLabel l);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern Signal MakeSignal(string value, int stepsTaken, Character? sender, Item? source, float power, float strength);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "wires")]
    private static extern ref HashSet<Wire> ConnWires(Connection conn);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<LastSentSignal>k__BackingField")]
    private static extern ref Signal ConnLastSent(Connection conn);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<LastReceivedSignal>k__BackingField")]
    private static extern ref Signal ConnLastRecv(Connection conn);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "enumeratingWires")]
    private static extern ref bool ConnEnumeratingWires(Connection conn);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "removedWires")]
    private static extern ref HashSet<Wire> ConnRemovedWires(Connection conn);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "slots")]
    private static extern ref Inventory.ItemSlot[] InventorySlots(Inventory inv);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "items")]
    private static extern ref List<Item> ItemSlotItems(Inventory.ItemSlot slot);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isBroken")]
    private static extern ref bool DoorIsBroken(Door d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isOpen")]
    private static extern ref bool DoorIsOpen(Door d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "openState")]
    private static extern ref float DoorOpenState(Door d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastOpenState")]
    private static extern ref float DoorLastOpenState(Door d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "toggleCooldownTimer")]
    private static extern ref float DoorToggleCooldown(Door d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "damageSoundCooldown")]
    private static extern ref float DoorDamageSoundCooldown(Door d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "linkedGap")]
    private static extern ref Gap? DoorLinkedGap(Door d);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "shakeTimer")]
    private static extern ref float DoorShakeTimer(Door d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "shakePos")]
    private static extern ref Vector2 DoorShakePos(Door d);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastConvexHullState")]
    private static extern ref float DoorLastConvexHullState(Door d);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lightBrightness")]
    private static extern ref float LightBrightness(LightComponent lc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "turret")]
    private static extern ref Turret? LightTurret(LightComponent lc);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lightColorMultiplier")]
    private static extern ref float LightColorMultiplier(LightComponent lc);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetLightSourceTransformProjSpecific")]
    private static extern void CallLightSetTransform(LightComponent lc);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetLightSourceState")]
    private static extern void CallLightSetState(LightComponent lc, bool enabled, float brightness);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isTinkering")]
    private static extern ref bool RepairableIsTinkering(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevSentConditionValue")]
    private static extern ref int RepairablePrevSentCond(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "conditionSignal")]
    private static extern ref string? RepairableCondSignal(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "updateDeteriorationCounter")]
    private static extern ref int RepairableUpdateDetCounter(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<ForceDeteriorationTimer>k__BackingField")]
    private static extern ref float RepairableForceDetTimer(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<StressDeteriorationMultiplier>k__BackingField")]
    private static extern ref float RepairableStressMult(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateDeterioration")]
    private static extern void CallRepairableUpdateDeterioration(Repairable r, float deltaTime);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "deteriorationTimer")]
    private static extern ref float RepairableDetTimer(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "particleEmitters")]
    private static extern ref List<ParticleEmitter> RepairableEmitters(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "particleEmitterConditionRanges")]
    private static extern ref List<Vector2> RepairableEmitterRanges(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "repairSoundChannel")]
    private static extern ref SoundChannel? RepairableSoundChannel(Repairable r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "requestStartFixAction")]
    private static extern ref Repairable.FixActions RepairableReqAction(Repairable r);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "oxygenFlow")]
    private static extern ref float VentOxygenFlow(Vent v);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "oxygenFlowFromOtherVents")]
    private static extern ref float VentOxygenFlowFromOthers(Vent v);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hasAutomaticallyLinkedToVents")]
    private static extern ref bool VentHasAutoLinked(Vent v);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "LastOxygenFlowTime")]
    private static extern ref double VentLastOxygenFlowTime(Vent v);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<SmoothedTotalOxygenFlow>k__BackingField")]
    private static extern ref float VentSmoothedFlow(Vent v);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LinkToVents")]
    private static extern void CallVentLinkToVents(Vent v);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "connectionDirty")]
    private static extern ref Dictionary<Connection, bool> PtConnDirty(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isBroken")]
    private static extern ref bool PtIsBroken(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "powerLoad")]
    private static extern ref float PtPowerLoad(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "extraLoad")]
    private static extern ref float PtExtraLoad(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "extraLoadSetTime")]
    private static extern ref float PtExtraLoadSetTime(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevSentPowerValue")]
    private static extern ref int PtPrevSentPower(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "powerSignal")]
    private static extern ref string? PtPowerSignal(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevSentLoadValue")]
    private static extern ref int PtPrevSentLoad(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "loadSignal")]
    private static extern ref string? PtLoadSignal(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RefreshConnections")]
    private static extern void CallPtRefreshConnections(PowerTransfer pt);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateOvervoltage")]
    private static extern void CallPtUpdateOvervoltage(PowerTransfer pt, float deltaTime);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "adjustedCapacity")]
    private static extern ref float PcAdjustedCap(PowerContainer pc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "charge")]
    private static extern ref float PcCharge(PowerContainer pc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastSentCharge")]
    private static extern ref float PcLastSentCharge(PowerContainer pc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "rechargeSpeed")]
    private static extern ref float PcRechargeSpeed(PowerContainer pc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "maxRechargeSpeed")]
    private static extern ref float PcMaxRechargeSpeed(PowerContainer pc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isRunning")]
    private static extern ref bool PcIsRunning(PowerContainer pc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "pumpSpeedLockTimer")]
    private static extern ref float PumpSpeedLockTimer(Pump p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isActiveLockTimer")]
    private static extern ref float PumpIsActiveLockTimer(Pump p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currFlow")]
    private static extern ref float PumpCurrFlow(Pump p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "flowPercentage")]
    private static extern ref float PumpFlowPercentage(Pump p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "disabled")]
    private static extern ref bool PumpDisabled(Pump p);

#if SERVER
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "networkUpdateTimer")]
    private static extern ref float PumpNetworkUpdateTimer(Pump p);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "picker")]
    private static extern ref Character? PickablePicker(Pickable p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "handlePos")]
    private static extern ref Vector2[] HoldableHandlePos(Holdable h);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "holdPos")]
    private static extern ref Vector2 HoldableHoldPos(Holdable h);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "holdAngle")]
    private static extern ref float HoldableHoldAngle(Holdable h);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "equipRotationRad")]
    private static extern ref float HoldableEquipRotationRad(Holdable h);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "equipRotationTimer")]
    private static extern ref float HoldableEquipRotationTimer(Holdable h);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "cam")]
    private static extern ref Camera? TurretCam(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "reload")]
    private static extern ref float TurretReload(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevBaseRotation")]
    private static extern ref float TurretPrevBaseRot(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevScale")]
    private static extern ref float TurretPrevScale(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "resetUserTimer")]
    private static extern ref float TurretResetUserTimer(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "resetActiveUserTimer")]
    private static extern ref float TurretResetActiveUserTimer(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hasBeenActivelyUsed")]
    private static extern ref bool TurretHasBeenActivelyUsed(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "receivedPositionSignal")]
    private static extern ref bool TurretRecvPos(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "receivedPositionSignalPrevFrame")]
    private static extern ref bool TurretRecvPosPrev(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "activeProjectiles")]
    private static extern ref List<Projectile> TurretActiveProjectiles(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currentChargeTime")]
    private static extern ref float TurretCurrentChargeTime(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "tryingToCharge")]
    private static extern ref bool TurretTryingToCharge(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "minRotation")]
    private static extern ref float TurretMinRotation(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "maxRotation")]
    private static extern ref float TurretMaxRotation(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "targetRotation")]
    private static extern ref float TurretTargetRotation(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "angularVelocity")]
    private static extern ref float TurretAngularVelocity(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "aiFindTargetTimer")]
    private static extern ref float TurretAiFindTargetTimer(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lightComponents")]
    private static extern ref List<LightComponent>? TurretLightComponents(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateTransformedBarrelPos")]
    private static extern void CallTurretUpdateTransformedBarrelPos(Turret t);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "recoilTimer")]
    private static extern ref float TurretRecoilTimer(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "moveSoundChannel")]
    private static extern ref SoundChannel? TurretMoveSoundChannel(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "chargeSoundChannel")]
    private static extern ref SoundChannel? TurretChargeSoundChannel(Turret t);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "parseSpecialTextTagOnStart")]
    private static extern ref bool ItemLabelParseSpecial(ItemLabel l);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "scrollable")]
    private static extern ref bool ItemLabelScrollable(ItemLabel l);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "scrollingText")]
    private static extern ref string? ItemLabelScrollingText(ItemLabel l);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "needsScrolling")]
    private static extern ref bool ItemLabelNeedsScrolling(ItemLabel l);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "cam")]
    private static extern ref Camera? ControllerCam(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "output")]
    private static extern ref string ControllerOutput(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "falseOutput")]
    private static extern ref string ControllerFalseOutput(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "forceSelectNextFrame")]
    private static extern ref bool ControllerForceSelectNextFrame(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "userCanInteractCheckTimer")]
    private static extern ref float ControllerUserCanInteractCheckTimer(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<UserInCorrectPosition>k__BackingField")]
    private static extern ref bool ControllerUserInCorrectPos(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spawnItemOnSelectedPrefab")]
    private static extern ref ItemPrefab? ControllerSpawnItemPrefab(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "limbPositions")]
    private static extern ref List<LimbPos> ControllerLimbPositions(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "dir")]
    private static extern ref Direction ControllerDir(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "userPos")]
    private static extern ref Vector2 ControllerUserPos(Controller c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "plantLightRecalculationTimer")]
    private static extern ref float PlanterLightRecalcTimer(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "container")]
    private static extern ref ItemContainer? PlanterContainer(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "poweredComponent")]
    private static extern ref Powered? PlanterPowered(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hasConnectionPanel")]
    private static extern ref bool PlanterHasConnectionPanel(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevSentWaterPercent")]
    private static extern ref int PlanterPrevWater(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "waterPercentSignal")]
    private static extern ref string? PlanterWaterSig(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevSentFertilizerPercent")]
    private static extern ref int PlanterPrevFert(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "fertilizerPercentSignal")]
    private static extern ref string? PlanterFertSig(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevSentSalinityFixed")]
    private static extern ref int PlanterPrevSalinity(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "salinitySignal")]
    private static extern ref string? PlanterSalinitySig(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevSentLight")]
    private static extern ref int PlanterPrevLight(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lightSignal")]
    private static extern ref string? PlanterLightSig(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevSentHealthPercent")]
    private static extern ref int PlanterPrevHealth(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "healthPercentSignal")]
    private static extern ref string? PlanterHealthSig(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "growthTickTimer")]
    private static extern ref float PlanterGrowthTickTimer(Planter p);

#if SERVER
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "serverUpdateTimer")]
    private static extern ref float PlanterServerUpdateTimer(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastSentWater")]
    private static extern ref float PlanterLastSentWater(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastSentFertilizer")]
    private static extern ref float PlanterLastSentFert(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastSentSalinity")]
    private static extern ref float PlanterLastSentSalinity(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastSentTargetWaterLevel")]
    private static extern ref float PlanterLastSentTargetWater(Planter p);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ServerUpdateNow")]
    private static extern void CallPlanterServerUpdateNow(Planter p);
#endif

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "temperature")]
    private static extern ref float ReactorTemperature(Reactor r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "targetVelocity")]
    private static extern ref Vector2 SteeringTargetVelocity(Steering s);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "neutralBallastLevel")]
    private static extern ref float SteeringNeutralBallast(Steering s);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "controlledSub")]
    private static extern ref Submarine? SteeringControlledSub(Steering s);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "user")]
    private static extern ref Character? SteeringUser(Steering s);

    private enum PoweredKind : byte
    {
        Custom = 0,
        BaseSimple = 1,
        PowerTransferExact = 2
    }

    private struct PoweredDeviceEntry
    {
        public Powered Device;
        public PoweredKind Kind;
    }

    private struct ResolvedTarget
    {
        public Powered Device;
        public Connection Conn;
    }

    private sealed class CachedGridEntry
    {
        public GridInfo Grid = null!;
        public int ConnListVersion;
        public ResolvedTarget[] ResolvedTargets = Array.Empty<ResolvedTarget>();
        public Dictionary<Connection, Powered[]> SourceDevicesByConn = new();
    }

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
        ItemHasTag = 14,
        ContainedItemHasTag = 15,
        ContainerHasTag = 16,
        ContainerConditionPercentage = 17,
        ContainerCondition = 18,
        CompIsActive = 19,
        LightIsOn = 20,
        SingleTargetComp = 21,
        TargetCompMissing = 22,
    }

    private struct FastActiveCond
    {
        public FastCondKind Kind;
        public PropertyConditional Cond;
        public ItemComponent? TargetComp;
        public Identifier[]? Tags;
        public PropertyConditional.ComparisonOperatorType Op;
        public float FloatVal;
        public bool BoolVal;
        public bool IsNotEquals;
        public bool TargetGrandParent;
    }

    private enum CompKind : byte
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
        Pump = 12,
        Memory = 13,
        PoweredExact = 14,
        ItemContainer = 15,
        Wearable = 16,
        Equals = 17,
        Greater = 18,
        MeleeWeapon = 19,
        Turret = 20,
        Controller = 21,
        ItemLabel = 22,
        Planter = 23,
        ButtonTerminal = 24,
    }

    private static readonly string[] CompKindNames =
    {
        "Other",
        "LightComponent",
        "Repairable",
        "Door",
        "Vent",
        "PowerTransfer",
        "RelayComponent",
        "PowerContainer",
        "MotionSensor",
        "WaterDetector",
        "DelayComponent",
        "BoolOp",
        "Pump",
        "MemoryComponent",
        "Powered",
        "ItemContainer",
        "Wearable",
        "EqualsComponent",
        "GreaterComponent",
        "MeleeWeapon",
        "Turret",
        "Controller",
        "ItemLabel",
        "Planter",
        "ButtonTerminal",
    };

    private const byte ItemFlagHasAlwaysSE = 1 << 0;
    private const byte ItemFlagHasOnContainedSE = 1 << 1;
    private const byte ItemFlagHasOnNotContainedSE = 1 << 2;
    private const byte ItemFlagHasInWaterSE = 1 << 3;
    private const byte ItemFlagHasNotInWaterSE = 1 << 4;
    private const byte ItemFlagAnyAlwaysOrContained = ItemFlagHasAlwaysSE | ItemFlagHasOnContainedSE | ItemFlagHasOnNotContainedSE;
    private const byte ItemFlagAnyWaterSE = ItemFlagHasInWaterSE | ItemFlagHasNotInWaterSE;

    private const byte SlotFlagHasOnActiveSE = 1 << 0;
    private const byte SlotFlagHasOnUseSE = 1 << 1;
    private const byte SlotFlagActiveCondIsAnd = 1 << 2;
    private const byte SlotFlagHasActiveConds = 1 << 3;
#if CLIENT
    private const byte SlotFlagHasSounds = 1 << 4;
    private const byte SlotFlagHasAlwaysSound = 1 << 5;
    private const byte SlotFlagHasOnActiveSound = 1 << 6;
    private const byte SlotFlagHasOnUseOrSecSound = 1 << 7;
#endif

    private enum RecvKind : byte
    {
        Generic = 0,
        Door = 1,
        Light = 2,
        BoolOp = 3,
        Not = 4,
        Delay = 5,
        Pump = 6,
        PowerTransferExact = 7,
        SignalCheck = 8,
        Equals = 9,
        Greater = 10,
        ItemLabel = 11,
    }

    private struct UpdateSlot
    {
        public ItemComponent Comp;
        public CompKind Kind;
        public byte Flags;
        public FastActiveCond[]? ActiveConds;
#if CLIENT
        public ComponentSleepAndMotionSensorOpt.OnActiveSoundMeta? OnActiveSoundMeta;
#endif
    }

    private struct RecvSlot
    {
        public ItemComponent Comp;
        public RecvKind Kind;
    }

    private sealed class ReactorCache
    {
        public readonly Connection? TemperatureOutConn;
        public int PrevTempInt = int.MinValue;
        public string? PrevTempStr;

        public ReactorCache(Dictionary<string, Connection>? conns)
        {
            if (conns != null)
            {
                conns.TryGetValue("temperature_out", out TemperatureOutConn);
            }
        }
    }

    private sealed class SteeringCache
    {
        public readonly Connection? VelXOutConn;
        public readonly Connection? VelYOutConn;
        public readonly Connection? CurVelXConn;
        public readonly Connection? CurVelYConn;
        public readonly Connection? CurPosXConn;
        public readonly Connection? CurPosYConn;

        public int PrevVelXBits;
        public string? PrevVelXStr;
        public int PrevVelYBits;
        public string? PrevVelYStr;
        public int PrevCurVelXBits;
        public string? PrevCurVelXStr;
        public int PrevCurVelYBits;
        public string? PrevCurVelYStr;
        public int PrevCurPosXBits;
        public string? PrevCurPosXStr;
        public int PrevCurPosYBits;
        public string? PrevCurPosYStr;

        public SteeringCache(Dictionary<string, Connection>? conns)
        {
            if (conns != null)
            {
                conns.TryGetValue("velocity_x_out", out VelXOutConn);
                conns.TryGetValue("velocity_y_out", out VelYOutConn);
                conns.TryGetValue("current_velocity_x", out CurVelXConn);
                conns.TryGetValue("current_velocity_y", out CurVelYConn);
                conns.TryGetValue("current_position_x", out CurPosXConn);
                conns.TryGetValue("current_position_y", out CurPosYConn);
            }
        }
    }

    private sealed class PlanterCache
    {
        public Holdable? Holdable;
        public int HoldableCompVer = int.MinValue;
        public readonly Connection? WaterPctConn;
        public readonly Connection? FertilizerPctConn;
        public readonly Connection? SalinityConn;
        public readonly Connection? LightConn;
        public readonly Connection? HealthPctConn;
        public Item?[] LastSlotItems = Array.Empty<Item?>();
        public bool SlotsScannedOnce;

        public PlanterCache(Dictionary<string, Connection>? conns)
        {
            if (conns != null)
            {
                conns.TryGetValue("water_%", out WaterPctConn);
                conns.TryGetValue("fertilizer_%", out FertilizerPctConn);
                conns.TryGetValue("salinity", out SalinityConn);
                conns.TryGetValue("light", out LightConn);
                conns.TryGetValue("health_%", out HealthPctConn);
            }
        }
    }

    private sealed class ButtonTerminalCache
    {
        public ItemContainer? CachedContainer;
        public int ContainerVer = int.MinValue;
        public int SlotVer = int.MinValue;
        public int PrefabSetVer = int.MinValue;
        public bool CachedActivated;
    }

    private sealed class ItemUltraMeta : ItemOwned
    {
        public readonly byte ItemFlags;

        public readonly Connection? StateOutConn;
        public readonly Connection? ConditionOutConn;
        public readonly Connection? SignalOutConn;
        public readonly Connection? TriggerOutConn;
        public readonly Connection? PowerValOutConn;
        public readonly Connection? LoadValOutConn;
        public readonly Connection? WaterPctConn;
        public readonly Connection? HighPressureConn;
        public readonly Connection? ChargeConn;
        public readonly Connection? ChargePctConn;
        public readonly Connection? ChargeRateConn;
        public readonly Connection? ContainedCondConn;
        public readonly Connection? ContainedCondPctConn;
        public readonly Connection? ContainedItemsConn;
        public readonly Connection? PositionOutConn;

        public UpdateSlot[] UpdateSlots = Array.Empty<UpdateSlot>();
        public int UpdateCompListVersion = int.MinValue;

        public RecvSlot[] SignalReceivers = Array.Empty<RecvSlot>();
        public int AllCompListVersion = int.MinValue;

        public Powered? CachedControllerPowered;
        public int ControllerPoweredCompVer = int.MinValue;

        public int PtCleanEpoch = -1;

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
        public int PrevTurretDeg = int.MinValue;
        public string? PrevTurretDegStr;
        public ReactorCache? Reactor;
        public SteeringCache? Steering;
        public PlanterCache? Planter;

        public ItemComponent[] StressComponents = Array.Empty<ItemComponent>();
        public int StressCompCountSnapshot = -1;

        public Vent[] IntakeVents = Array.Empty<Vent>();
        public int LinkedListVersion = int.MinValue;

        public ButtonTerminalCache? BtCache;

#if CLIENT
        public Connection? FastWireConn0;
        public ClientWireCache? FastWireCache0;
        public List<ClientWireCache>? ExtraWireCaches;

        public OpenContainerSpriteCache? OpenContCache;
        public LightComponent? CachedLightOwner;
        public bool LightTransformInitialized;
        public PhysicsBody? LastLightParentBody;
        public float LastLightBodyDrawRot;
        public float LastLightBodyDir;
        public bool LastLightBodyEnabled;
        public Vector2 LastLightItemPos;
        public float LastLightItemRot;
        public float LastLightRot;
        public float LastLightScale;
        public SpriteEffects LastLightSpriteEffects;
        public Vector2 LastLightOffset;
        public Vector2 LastLightTurretBarrelPos;
        public bool LastLightFlippedX;
        public bool LastLightFlippedY;
        public Color LastAppliedLightColor;
        public float LastAppliedBrightness = -1f;
        public bool LastAppliedLightEnabled;

        public bool RepEmitterRangeComputed;
        public float RepMinEmitterCond;
        public float RepMaxEmitterCond;
        public int RepEmitterCountSnapshot = -1;
        public ItemPrefabSpriteMeta? CachedSpriteMeta;
        public FlatDecoSlot[]? FlatAllActiveDecoSlots;
        public FlatDecoSlot[]? FlatDynamicDecoSlots;
        public int FlatDecoCompVer = int.MinValue;
        public bool SpriteStatesInitialized;
        public bool SpritesCurrentlyHidden;
#endif

        public ItemUltraMeta(Item item, Dictionary<string, Connection>? conns) : base(item)
        {
            byte flags = 0;
            bool[] hasSE = ItemHasStatusEffects(item);
            if (hasSE[(int)ActionType.Always]) { flags |= ItemFlagHasAlwaysSE; }
            if (hasSE[(int)ActionType.OnContained]) { flags |= ItemFlagHasOnContainedSE; }
            if (hasSE[(int)ActionType.OnNotContained]) { flags |= ItemFlagHasOnNotContainedSE; }
            if (ItemHasInWaterSE(item)) { flags |= ItemFlagHasInWaterSE; }
            if (ItemHasNotInWaterSE(item)) { flags |= ItemFlagHasNotInWaterSE; }
            ItemFlags = flags;

            if (conns != null)
            {
                conns.TryGetValue("state_out", out StateOutConn);
                conns.TryGetValue("condition_out", out ConditionOutConn);
                conns.TryGetValue("signal_out", out SignalOutConn);
                conns.TryGetValue("trigger_out", out TriggerOutConn);
                conns.TryGetValue("power_value_out", out PowerValOutConn);
                conns.TryGetValue("load_value_out", out LoadValOutConn);
                conns.TryGetValue("water_%", out WaterPctConn);
                conns.TryGetValue("high_pressure", out HighPressureConn);
                conns.TryGetValue("charge", out ChargeConn);
                conns.TryGetValue("charge_%", out ChargePctConn);
                conns.TryGetValue("charge_rate", out ChargeRateConn);
                conns.TryGetValue("contained_conditions", out ContainedCondConn);
                conns.TryGetValue("contained_conditions_percentage", out ContainedCondPctConn);
                conns.TryGetValue("contained_items", out ContainedItemsConn);
                conns.TryGetValue("position_out", out PositionOutConn);
            }
        }
    }

#if CLIENT
    private struct ClientWireRecipient
    {
        public Connection Recipient;
        public Item TargetItem;
        public ItemUltraMeta TargetMeta;
        public Wire Wire;
        public sbyte Dir;
    }

    private sealed class ClientWireCache
    {
        public Connection Conn = null!;
        public int WiresVer = int.MinValue;
        public int WiresCount = -1;
        public int RecipsVer = int.MinValue;
        public ClientWireRecipient[] Entries = Array.Empty<ClientWireRecipient>();
    }
#endif

    private delegate void WdStepDelegate(ItemComponent wd, bool itemInWater, Hull? hull, int waterPct, float itemBottomY, float deltaTime, out string? signalOut, out string? pctSig, bool computePctSig);
    private delegate bool DelayRecvSteadyDelegate(ItemComponent delay, Signal signal, string connName);
    private delegate bool BoolOpUpdateDelegate(ItemComponent bo, float deltaTime, out string? signalOut, out Character? sender, out bool canSleep);
    private delegate bool BoolOpRecvDelegate(ItemComponent bo, Signal signal, string connName);
    private delegate void NotRecvDelegate(ItemComponent notComp, string? sigVal, out string invertedVal);
    private delegate bool SigCheckRecvDelegate(ItemComponent sc, string? sigVal, string connName, out string? signalOut);
    private delegate bool EqualsStepDelegate(ItemComponent comp, float deltaTime, out string? signalOut, out Character? sender, out bool canSleep);
    private delegate bool GreaterStepDelegate(ItemComponent comp, float deltaTime, out string? signalOut, out bool canSleep);
    internal enum RecvFastResult : byte
    {
        Fallback = 0,
        Handled = 1,
        HandledWake = 2,
    }

    private delegate RecvFastResult EqualsRecvDelegate(ItemComponent comp, Signal signal, string connName);
    private delegate RecvFastResult GreaterRecvDelegate(ItemComponent comp, string? sigVal, string connName);
    private delegate int MeleePreCheckDelegate(Holdable mw, float deltaTime, bool bodyEnabled, bool isHeld, bool isAimKeyDown);

    private static readonly Identifier IdOperatingTable = "operatingtable".ToIdentifier();
    private static readonly Func<Limb, bool> IsLowerBodyPredicate = static l => l.IsLowerBody;

    private static Func<Item, int>? getOwnInventoriesCount;
    private static Func<Item, int, ItemInventory>? getOwnInventoryAt;
    private static Func<PropertyConditional, Identifier[]>? extractCondTags;
    private static Type? deteriorateUnderStressType;
    private static Func<ItemComponent, float>? getStressCurrentStress;

    private static Type? relayType;
    private static Func<PowerTransfer, bool>? relayGetIsOn;
    private static Type? motionSensorType;
    private static Type? waterDetectorType;
    private static WdStepDelegate? wdStepFast;
    private static Type? delayType;
    private static Func<ItemComponent, int>? delayGetQueueCount;
    private static Action<ItemComponent, Connection>? delayStepAndSend;
    private static DelayRecvSteadyDelegate? delayRecvSteady;
    private static Type? boolOpType;
    private static BoolOpUpdateDelegate? boolOpUpdateFast;
    private static BoolOpRecvDelegate? boolOpRecvFast;
    private static Type? notCompType;
    private static NotRecvDelegate? notRecvFast;
    private static Type? memoryCompType;
    private static Func<ItemComponent, string?>? memoryGetValue;
    private static Type? sigCheckCompType;
    private static SigCheckRecvDelegate? sigCheckRecvFast;
    private static Type? equalsCompType;
    private static EqualsStepDelegate? equalsStepFast;
    private static EqualsRecvDelegate? equalsRecvFast;
    private static Type? greaterCompType;
    private static GreaterStepDelegate? greaterStepFast;
    private static GreaterRecvDelegate? greaterRecvFast;
    private static Action<ItemComponent>? greaterClearRecvCache;
    private static Type? buttonTerminalType;
    private static Func<ItemComponent, ItemContainer?>? btGetContainer;
    private static Func<ItemComponent, HashSet<ItemPrefab>?>? btGetActivatingPrefabs;
    private static Func<ItemContainer, int>? getContainerContainedVersion;
    private static Type? meleeWeaponType;
    private static MeleePreCheckDelegate? meleePreCheckFast;
    private static Func<Turret, int>? turretGetChargingState;
    private static Action<Turret, int>? turretSetChargingState;
    private static FieldInfo? steerSonarField;
    private static PropertyInfo? sonarUseTransducersProp;
    private static PropertyInfo? sonarCenterOnTransducersProp;
    private static FieldInfo? sonarConnectedTransducersField;
    private static FieldInfo? connectedTransducerField;
    private static bool steerTransducerAccessReady;

#if CLIENT
    private static Type? tutorialModeType;
    private static Action<Item>? callItemClearPositionBuffer;
#endif

    private static List<Gap>? mapGapUpdateList;
    private static List<Powered>? poweredDeviceList;
    private static List<Item>? pendingCondUpdateList;

    private static PoweredDeviceEntry[] cachedPoweredDevices = Array.Empty<PoweredDeviceEntry>();
    private static int cachedPoweredListVersion = int.MinValue;
    private static CachedGridEntry[] cachedGrids = Array.Empty<CachedGridEntry>();
    private static int cachedGridDictCount = -1;
    private static readonly Dictionary<Type, PoweredKind> poweredKindByType = new();
    private static readonly Dictionary<Type, bool> hasCustomGridResolvedByType = new();

    private static readonly ItemIdTable<ItemUltraMeta> itemMetaTable = new();

    private static MethodInfo? trackedMapUpdateAll;
    private static MethodInfo? trackedHullUpdate;
    private static MethodInfo? trackedHullUpdateProj;
    private static MethodInfo? trackedStructureUpdate;
    private static MethodInfo? trackedGapUpdate;
    private static MethodInfo? trackedPowerUpdate;
    private static MethodInfo? trackedPowerGridResolved;
    private static MethodInfo? trackedPendingCondUpdate;
    private static MethodInfo? trackedItemUpdate;
    private static MethodInfo? trackedItemSend;
    private static MethodInfo? trackedConnSend;
#if CLIENT
    private struct WireColorCacheSlot
    {
        public string? Str;
        public Color Color;
    }

    private static readonly Color[] WireDataSignalColors =
    {
        Color.White,
        Color.LightBlue,
        Color.CornflowerBlue,
        Color.Blue,
        Color.BlueViolet,
        Color.Violet
    };

    private static readonly Color[] SingleDigitWireColors = BuildSingleDigitWireColors();
    private static WireColorCacheSlot[]? wireColorCache;
    private static CultureInfo? cachedWireSignalCulture;
    private static Func<Hull, int>? getHullRemoteDecalsCount;
    private static Func<ItemComponent, int>? icGetLoopingSoundType;
    private static MethodInfo? trackedIcPlaySound;
    private static MethodInfo? trackedIcUpdateSounds;
    private static MethodInfo? trackedIcStopSounds;
    private static bool canGuardIcPlaySound;
    private static bool canGuardIcUpdateSounds;
    private static bool canGuardIcStopSounds;
    private static bool hasSpwOnIcUpdateSounds;
    private static bool hasSpwOnIcStopSounds;
    private static MethodInfo? trackedWireRegisterSignal;
    private static bool canFastWireRegister;
#else
    private static AccessTools.FieldRef<Hull, float>? hullLastSentVolumeRef;
    private static AccessTools.FieldRef<Hull, float>? hullLastSentOxygenRef;
    private static AccessTools.FieldRef<Hull, int>? hullLastSentFireCountRef;
    private static AccessTools.FieldRef<Hull, float>? hullStatusUpdateTimerRef;
    private static AccessTools.FieldRef<Hull, float>? hullDecalUpdateTimerRef;
    private static AccessTools.FieldRef<Hull, float>? hullBgSectionUpdateTimerRef;
    private static AccessTools.FieldRef<Hull, bool>? hullDecalUpdatePendingRef;
    private static AccessTools.FieldRef<Hull, HashSet<int>>? hullPendingSectorUpdatesRef;
    private static Action<NetworkMember, Hull>? callHullCreateStatusEvent;
    private static Action<NetworkMember, Hull>? callHullCreateDecalEvent;
    private static Action<NetworkMember, Hull, int>? callHullCreateBgSectionEvent;
    private static bool canInlineServerHullProj;
#endif
    private static readonly MethodInfo?[] trackedCompUpdateMethods = new MethodInfo?[25];
    private static readonly MethodInfo?[] trackedCompRecvMethods = new MethodInfo?[12];
#if CLIENT
    private static bool hasRadioSelfOnLight;
#endif
    private static bool hasNeurotraumaOnController;

    private static bool reactorUpdateTranspilerApplied;
    private static bool reactorBrokenTranspilerApplied;
    private static bool steeringTranspilerApplied;

    private static bool hasExternalMapTranspiler;
    private static bool canFastHull;
    private static bool canFastStructure;
    private static bool canFastGap;
    private static bool canFastPower;
    private static bool canSkipBaseGridResolved;
    private static bool canFastPendingCond;
    private static bool canDirectItemUpdate;
    private static bool noExternalSignalPatches;
    private static uint directUpdateMask;
    private static uint directRecvMask;

    private static bool patched;
    private static int patchedCount;

    internal static long SparseMapTicks;
    internal static long InactiveItemsSkipped;
    internal static long ActiveItemsDirect;
    internal static long FastHullSkips;
    internal static long FastWallSkips;
    internal static long FastGapSkips;
    internal static long FastPowerTicks;
    internal static long FastRecvSkips;

    public string Name => "MapEntitySparseLoopOpt";
    public int PatchedCount => patchedCount;

    private static bool HasExternalTranspilers(MethodBase? method)
    {
        if (method == null) { return true; }
        Patches? info = Harmony.GetPatchInfo(method);
        if (info == null) { return false; }
        for (int i = 0; i < info.Transpilers.Count; i++)
        {
            if (!info.Transpilers[i].owner.StartsWith("BaroTurbo.", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    internal static void RefreshExternalPatchMasks()
    {
        hasExternalMapTranspiler = HasExternalTranspilers(trackedMapUpdateAll);
        canFastHull = PatchSafety.HasOnlyKnownPatches(trackedHullUpdate, PatchAllow.LuaCs) &&
                      PatchSafety.HasOnlyKnownPatches(trackedHullUpdateProj, PatchAllow.LuaCs);
        canFastStructure = PatchSafety.HasOnlyKnownPatches(trackedStructureUpdate, PatchAllow.LuaCs);
        canFastGap = PatchSafety.HasOnlyKnownPatches(trackedGapUpdate, PatchAllow.LuaCs);
        canFastPower = PatchSafety.HasOnlyKnownPatches(trackedPowerUpdate, PatchAllow.LuaCs) && poweredDeviceList != null;
        canSkipBaseGridResolved = PatchSafety.HasOnlyKnownPatches(trackedPowerGridResolved, PatchAllow.LuaCs);
        canFastPendingCond = PatchSafety.HasOnlyKnownPatches(trackedPendingCondUpdate, PatchAllow.LuaCs) && pendingCondUpdateList != null;
        canDirectItemUpdate = PatchSafety.HasOnlyKnownPatches(trackedItemUpdate, PatchAllow.LuaCs);
        noExternalSignalPatches = PatchSafety.HasOnlyKnownPatches(trackedItemSend, PatchAllow.LuaCs) &&
                                  PatchSafety.HasOnlyKnownPatches(trackedConnSend, PatchAllow.LuaCs);
#if CLIENT
        RefreshSpriteStatesPatchMasks();
        canFastWireRegister = PatchSafety.HasOnlyKnownPatches(trackedWireRegisterSignal, PatchAllow.LuaCs);
        canGuardIcPlaySound = PatchSafety.HasOnlyKnownPatches(trackedIcPlaySound, PatchAllow.LuaCs | PatchAllow.SoundproofWalls);
        bool updSndOk = PatchSafety.HasOnlyKnownPatches(trackedIcUpdateSounds, PatchAllow.LuaCs | PatchAllow.SoundproofWalls, out bool spwUpdSnd, out _);
        hasSpwOnIcUpdateSounds = spwUpdSnd;
        canGuardIcUpdateSounds = updSndOk && (!spwUpdSnd || icGetLoopingSoundType != null);
        bool stopSndOk = PatchSafety.HasOnlyKnownPatches(trackedIcStopSounds, PatchAllow.LuaCs | PatchAllow.SoundproofWalls, out bool spwStopSnd, out _);
        hasSpwOnIcStopSounds = spwStopSnd;
        canGuardIcStopSounds = stopSndOk && icGetLoopingSoundType != null;
#else
        bool hullServerReady = hullLastSentVolumeRef != null &&
                               hullLastSentOxygenRef != null &&
                               hullLastSentFireCountRef != null &&
                               hullStatusUpdateTimerRef != null &&
                               hullDecalUpdateTimerRef != null &&
                               hullBgSectionUpdateTimerRef != null &&
                               hullDecalUpdatePendingRef != null &&
                               hullPendingSectorUpdatesRef != null &&
                               callHullCreateStatusEvent != null &&
                               callHullCreateDecalEvent != null &&
                               callHullCreateBgSectionEvent != null;
        canInlineServerHullProj = hullServerReady && PatchSafety.HasOnlyKnownPatches(trackedHullUpdateProj, PatchAllow.LuaCs);
#endif

#if CLIENT
        hasRadioSelfOnLight = PatchSafety.HasOwnerPatch(trackedCompUpdateMethods[(int)CompKind.Light], PatchSafety.RadioSelfOwner);
#endif
        hasNeurotraumaOnController = PatchSafety.HasOwnerPatch(trackedCompUpdateMethods[(int)CompKind.Controller], PatchSafety.NeurotraumaOwner);

        uint uMask = 0;
        for (int k = 1; k < trackedCompUpdateMethods.Length; k++)
        {
            MethodInfo? m = trackedCompUpdateMethods[k];
            PatchAllow allow = PatchAllow.LuaCs;
#if CLIENT
            if (k == (int)CompKind.Light) { allow |= PatchAllow.RadioSelfLight; }
#endif
            if (k == (int)CompKind.Controller) { allow |= PatchAllow.NeurotraumaController; }
            if (m != null && PatchSafety.HasOnlyKnownPatches(m, allow))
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
    }

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;

        itemMetaTable.Init();
        cachedPoweredDevices = Array.Empty<PoweredDeviceEntry>();
        cachedPoweredListVersion = int.MinValue;
        cachedGrids = Array.Empty<CachedGridEntry>();
        cachedGridDictCount = -1;
        poweredKindByType.Clear();
        hasCustomGridResolvedByType.Clear();
        ClearSleptSignalComponents();
#if CLIENT
        InitSpriteStatesCaches();
        wireColorCache = new WireColorCacheSlot[256];
        cachedWireSignalCulture = CultureInfo.CurrentCulture;
#endif

        try
        {
            mapGapUpdateList = AccessTools.Field(typeof(MapEntity), "gapUpdateList")?.GetValue(null) as List<Gap>;
            poweredDeviceList = AccessTools.Field(typeof(Powered), "poweredList")?.GetValue(null) as List<Powered>;
            pendingCondUpdateList = AccessTools.Field(typeof(Item), "itemsWithPendingConditionUpdates")?.GetValue(null) as List<Item>;

            FieldInfo? ownInvField = AccessTools.Field(typeof(Item), nameof(Item.OwnInventories));
            if (ownInvField != null)
            {
                getOwnInventoriesCount = BuildGetOwnInventoriesCount(ownInvField);
                getOwnInventoryAt = BuildGetOwnInventoryAt(ownInvField);
            }

            FieldInfo? condAttrTagsField = AccessTools.Field(typeof(PropertyConditional), nameof(PropertyConditional.AttributeValueAsTags));
            if (condAttrTagsField != null)
            {
                extractCondTags = BuildExtractCondTags(condAttrTagsField);
            }

            deteriorateUnderStressType = AccessTools.TypeByName("Barotrauma.Items.Components.IDeteriorateUnderStress");
            if (deteriorateUnderStressType != null)
            {
                getStressCurrentStress = BuildGetCurrentStress(deteriorateUnderStressType);
            }

            relayType = AccessTools.TypeByName("Barotrauma.Items.Components.RelayComponent");
            if (relayType != null)
            {
                relayGetIsOn = MakeFieldGetter<PowerTransfer, bool>(relayType, "isOn");
            }

            motionSensorType = AccessTools.TypeByName("Barotrauma.Items.Components.MotionSensor");

            waterDetectorType = AccessTools.TypeByName("Barotrauma.Items.Components.WaterDetector");
            if (waterDetectorType != null)
            {
                wdStepFast = BuildWdStepFast(waterDetectorType);
            }

            delayType = AccessTools.TypeByName("Barotrauma.Items.Components.DelayComponent");
            if (delayType != null)
            {
                FieldInfo? qField = AccessTools.Field(delayType, "signalQueue");
                if (qField != null)
                {
                    delayGetQueueCount = BuildDelayGetQueueCount(delayType, qField);
                    delayStepAndSend = BuildDelayStepAndSend(delayType, qField);
                    delayRecvSteady = BuildDelayRecvSteady(delayType, qField);
                }
            }

            boolOpType = AccessTools.TypeByName("Barotrauma.Items.Components.BooleanOperatorComponent");
            if (boolOpType != null)
            {
                boolOpUpdateFast = BuildBoolOpUpdateFast(boolOpType);
                boolOpRecvFast = BuildBoolOpRecvFast(boolOpType);
            }

            notCompType = AccessTools.TypeByName("Barotrauma.Items.Components.NotComponent");
            if (notCompType != null)
            {
                notRecvFast = BuildNotRecvFast(notCompType);
            }

            memoryCompType = AccessTools.TypeByName("Barotrauma.Items.Components.MemoryComponent");
            if (memoryCompType != null)
            {
                memoryGetValue = MakeFieldGetter<ItemComponent, string?>(memoryCompType, "value");
            }

            sigCheckCompType = AccessTools.TypeByName("Barotrauma.Items.Components.SignalCheckComponent");
            if (sigCheckCompType != null)
            {
                sigCheckRecvFast = BuildSigCheckRecvFast(sigCheckCompType);
            }

            equalsCompType = AccessTools.TypeByName("Barotrauma.Items.Components.EqualsComponent");
            if (equalsCompType != null)
            {
                equalsStepFast = BuildEqualsStepFast(equalsCompType);
                equalsRecvFast = BuildEqualsRecvFast(equalsCompType);
            }

            greaterCompType = AccessTools.TypeByName("Barotrauma.Items.Components.GreaterComponent");
            if (greaterCompType != null && equalsCompType != null)
            {
                greaterStepFast = BuildGreaterStepFast(greaterCompType, equalsCompType);
                greaterRecvFast = BuildGreaterRecvFast(greaterCompType, equalsCompType);
                greaterClearRecvCache = BuildGreaterClearRecvCache(equalsCompType);
            }

            meleeWeaponType = AccessTools.TypeByName("Barotrauma.Items.Components.MeleeWeapon");
            if (meleeWeaponType != null)
            {
                meleePreCheckFast = BuildMeleePreCheckFast(meleeWeaponType);
            }

            buttonTerminalType = AccessTools.TypeByName("Barotrauma.Items.Components.ButtonTerminal");
            if (buttonTerminalType != null)
            {
                btGetContainer = BuildCompFieldGetter<ItemContainer?>(buttonTerminalType, "<Container>k__BackingField");
                btGetActivatingPrefabs = BuildCompFieldGetter<HashSet<ItemPrefab>?>(buttonTerminalType, "<ActivatingItemPrefabs>k__BackingField");
            }

            FieldInfo? containedItemsField = AccessTools.Field(typeof(ItemContainer), "containedItems");
            if (containedItemsField != null)
            {
                getContainerContainedVersion = BuildGetContainerContainedVersion(containedItemsField);
            }

            BindTurretChargingStateAccessors();
            BindSteerTransducerAccessors();

#if CLIENT
            tutorialModeType = AccessTools.TypeByName("Barotrauma.TutorialMode");
            FieldInfo? posBufField = AccessTools.Field(typeof(Item), "positionBuffer");
            if (posBufField != null)
            {
                callItemClearPositionBuffer = BuildClearListField<Item>(posBufField, "BaroTurbo_Sparse_ClearItemPosBuf");
            }
            FieldInfo? remoteDecalsField = AccessTools.Field(typeof(Hull), "remoteDecals");
            if (remoteDecalsField != null)
            {
                getHullRemoteDecalsCount = BuildGetListCount<Hull>(remoteDecalsField, "BaroTurbo_Sparse_GetHullRemoteDecalsCount");
            }
            icGetLoopingSoundType = BuildGetLoopingSoundActionType();
            trackedIcPlaySound = AccessTools.Method(typeof(ItemComponent), nameof(ItemComponent.PlaySound), new[] { typeof(ActionType), typeof(Character) });
            trackedIcUpdateSounds = AccessTools.Method(typeof(ItemComponent), nameof(ItemComponent.UpdateSounds), Type.EmptyTypes);
            trackedIcStopSounds = AccessTools.Method(typeof(ItemComponent), nameof(ItemComponent.StopSounds), new[] { typeof(ActionType) });
            trackedWireRegisterSignal = AccessTools.Method(typeof(Wire), nameof(Wire.RegisterSignal), new[] { typeof(Signal), typeof(Connection) });
            BindSpriteStatesAccessors();
#else
            hullLastSentVolumeRef = MakeValidatedFieldRef<Hull, float>("lastSentVolume");
            hullLastSentOxygenRef = MakeValidatedFieldRef<Hull, float>("lastSentOxygen");
            hullLastSentFireCountRef = MakeValidatedFieldRef<Hull, int>("lastSentFireCount");
            hullStatusUpdateTimerRef = MakeValidatedFieldRef<Hull, float>("statusUpdateTimer");
            hullDecalUpdateTimerRef = MakeValidatedFieldRef<Hull, float>("decalUpdateTimer");
            hullBgSectionUpdateTimerRef = MakeValidatedFieldRef<Hull, float>("backgroundSectionUpdateTimer");
            hullDecalUpdatePendingRef = MakeValidatedFieldRef<Hull, bool>("decalUpdatePending");
            hullPendingSectorUpdatesRef = MakeValidatedFieldRef<Hull, HashSet<int>>("pendingSectorUpdates");
            BindServerHullEventSenders();
#endif
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"MapEntitySparseLoopOpt bind failed: {ex.Message}");
            OnUnpatched();
            return;
        }

        // 1. Patch MapEntity.UpdateAll at Priority.Last (runs AFTER LuaCs UpdatePriorityService!)
        try
        {
            var updSig = new[] { typeof(float), typeof(Camera) };
            trackedMapUpdateAll = AccessTools.Method(typeof(MapEntity), nameof(MapEntity.UpdateAll), updSig);
            trackedHullUpdate = AccessTools.Method(typeof(Hull), nameof(Hull.Update), updSig);
            trackedHullUpdateProj = AccessTools.Method(typeof(Hull), "UpdateProjSpecific", updSig);
            trackedStructureUpdate = AccessTools.Method(typeof(Structure), nameof(Structure.Update), updSig);
            trackedGapUpdate = AccessTools.Method(typeof(Gap), nameof(Gap.Update), updSig);
            trackedPowerUpdate = AccessTools.Method(typeof(Powered), nameof(Powered.UpdatePower), new[] { typeof(float) });
            trackedPowerGridResolved = AccessTools.Method(typeof(Powered), nameof(Powered.GridResolved), new[] { typeof(Connection) });
            trackedPendingCondUpdate = AccessTools.Method(typeof(Item), "UpdatePendingConditionUpdates", new[] { typeof(float) });
            trackedItemUpdate = AccessTools.Method(typeof(Item), nameof(Item.Update), updSig);
            trackedItemSend = AccessTools.Method(typeof(Item), nameof(Item.SendSignal), new[] { typeof(Signal), typeof(Connection) });
            trackedConnSend = AccessTools.Method(typeof(Connection), nameof(Connection.SendSignal), new[] { typeof(Signal) });

            var recvSig = new[] { typeof(Signal), typeof(Connection) };
            trackedCompUpdateMethods[(int)CompKind.Light] = AccessTools.Method(typeof(LightComponent), nameof(LightComponent.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.Repairable] = AccessTools.Method(typeof(Repairable), nameof(Repairable.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.Door] = AccessTools.Method(typeof(Door), nameof(Door.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.Vent] = AccessTools.Method(typeof(Vent), nameof(Vent.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.PowerTransfer] = AccessTools.Method(typeof(PowerTransfer), nameof(PowerTransfer.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.Relay] = relayType != null ? AccessTools.Method(relayType, nameof(ItemComponent.Update), updSig) : null;
            trackedCompUpdateMethods[(int)CompKind.PowerContainer] = AccessTools.Method(typeof(PowerContainer), nameof(PowerContainer.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.MotionSensor] = motionSensorType != null ? AccessTools.Method(motionSensorType, nameof(ItemComponent.Update), updSig) : null;
            trackedCompUpdateMethods[(int)CompKind.WaterDetector] = waterDetectorType != null ? AccessTools.Method(waterDetectorType, nameof(ItemComponent.Update), updSig) : null;
            trackedCompUpdateMethods[(int)CompKind.Delay] = delayType != null ? AccessTools.Method(delayType, nameof(ItemComponent.Update), updSig) : null;
            trackedCompUpdateMethods[(int)CompKind.BoolOp] = boolOpType != null ? AccessTools.Method(boolOpType, nameof(ItemComponent.Update), updSig) : null;
            trackedCompUpdateMethods[(int)CompKind.Pump] = AccessTools.Method(typeof(Pump), nameof(Pump.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.Memory] = memoryCompType != null ? AccessTools.Method(memoryCompType, nameof(ItemComponent.Update), updSig) : null;
            trackedCompUpdateMethods[(int)CompKind.PoweredExact] = AccessTools.Method(typeof(Powered), nameof(Powered.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.ItemContainer] = AccessTools.Method(typeof(ItemContainer), nameof(ItemContainer.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.Wearable] = AccessTools.Method(typeof(Wearable), nameof(Wearable.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.Equals] = equalsCompType != null ? AccessTools.Method(equalsCompType, nameof(ItemComponent.Update), updSig) : null;
            trackedCompUpdateMethods[(int)CompKind.Greater] = greaterCompType != null ? AccessTools.Method(greaterCompType, nameof(ItemComponent.Update), updSig) : null;
            trackedCompUpdateMethods[(int)CompKind.MeleeWeapon] = meleeWeaponType != null ? AccessTools.Method(meleeWeaponType, nameof(ItemComponent.Update), updSig) : null;
            trackedCompUpdateMethods[(int)CompKind.Turret] = AccessTools.Method(typeof(Turret), nameof(Turret.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.Controller] = AccessTools.Method(typeof(Controller), nameof(Controller.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.ItemLabel] = AccessTools.Method(typeof(ItemLabel), nameof(ItemLabel.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.Planter] = AccessTools.Method(typeof(Planter), nameof(Planter.Update), updSig);
            trackedCompUpdateMethods[(int)CompKind.ButtonTerminal] = buttonTerminalType != null ? AccessTools.Method(buttonTerminalType, nameof(ItemComponent.Update), updSig) : null;

            PatchSignalSleepHooks(harmony, recvSig, ref count);

            trackedCompRecvMethods[(int)RecvKind.Door] = AccessTools.Method(typeof(Door), nameof(Door.ReceiveSignal), recvSig);
            trackedCompRecvMethods[(int)RecvKind.Light] = AccessTools.Method(typeof(LightComponent), nameof(LightComponent.ReceiveSignal), recvSig);
            trackedCompRecvMethods[(int)RecvKind.BoolOp] = boolOpType != null ? AccessTools.Method(boolOpType, nameof(ItemComponent.ReceiveSignal), recvSig) : null;
            trackedCompRecvMethods[(int)RecvKind.Not] = notCompType != null ? AccessTools.Method(notCompType, nameof(ItemComponent.ReceiveSignal), recvSig) : null;
            trackedCompRecvMethods[(int)RecvKind.Delay] = delayType != null ? AccessTools.Method(delayType, nameof(ItemComponent.ReceiveSignal), recvSig) : null;
            trackedCompRecvMethods[(int)RecvKind.Pump] = AccessTools.Method(typeof(Pump), nameof(Pump.ReceiveSignal), recvSig);
            trackedCompRecvMethods[(int)RecvKind.PowerTransferExact] = AccessTools.Method(typeof(PowerTransfer), nameof(PowerTransfer.ReceiveSignal), recvSig);
            trackedCompRecvMethods[(int)RecvKind.SignalCheck] = sigCheckCompType != null ? AccessTools.Method(sigCheckCompType, nameof(ItemComponent.ReceiveSignal), recvSig) : null;
            trackedCompRecvMethods[(int)RecvKind.Equals] = equalsCompType != null ? AccessTools.Method(equalsCompType, nameof(ItemComponent.ReceiveSignal), recvSig) : null;
            trackedCompRecvMethods[(int)RecvKind.Greater] = greaterCompType != null ? AccessTools.Method(greaterCompType, nameof(ItemComponent.ReceiveSignal), recvSig) : null;
            trackedCompRecvMethods[(int)RecvKind.ItemLabel] = AccessTools.Method(typeof(ItemLabel), nameof(ItemLabel.ReceiveSignal), recvSig);

            if (trackedMapUpdateAll != null && mapGapUpdateList != null)
            {
                harmony.Patch(
                    trackedMapUpdateAll,
                    prefix: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Pre_MapEntity_UpdateAll)) { priority = Priority.Last });
                count++;
            }

            try
            {
                MethodInfo? mReactorUpd = AccessTools.Method(typeof(Reactor), nameof(Reactor.Update), updSig);
                if (mReactorUpd != null)
                {
                    reactorUpdateTranspilerApplied = false;
                    harmony.Patch(mReactorUpd, transpiler: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Transpile_Reactor_Update)));
                    if (reactorUpdateTranspilerApplied) { count++; }
                }
                MethodInfo? mReactorBroken = AccessTools.Method(typeof(Reactor), nameof(Reactor.UpdateBroken), updSig);
                if (mReactorBroken != null)
                {
                    reactorBrokenTranspilerApplied = false;
                    harmony.Patch(mReactorBroken, transpiler: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Transpile_Reactor_UpdateBroken)));
                    if (reactorBrokenTranspilerApplied) { count++; }
                }
            }
            catch (Exception ex)
            {
                BaroTurboPlugin.LogWarning($"MapEntitySparseLoopOpt (Reactor ToString transpiler) failed: {ex.Message}");
            }

            try
            {
                MethodInfo? mSteerUpd = AccessTools.Method(typeof(Steering), nameof(Steering.Update), updSig);
                if (mSteerUpd != null && steerTransducerAccessReady)
                {
                    steeringTranspilerApplied = false;
                    harmony.Patch(mSteerUpd, transpiler: new HarmonyMethod(typeof(MapEntitySparseLoopOpt), nameof(Transpile_Steering_Update)));
                    if (steeringTranspilerApplied) { count++; }
                }
            }
            catch (Exception ex)
            {
                BaroTurboPlugin.LogWarning($"MapEntitySparseLoopOpt (Steering ToString transpiler) failed: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"MapEntitySparseLoopOpt (MapEntity.UpdateAll) patch failed: {ex.Message}");
        }

#if CLIENT
        PatchSpriteStates(harmony, ref count);
#endif

        RefreshExternalPatchMasks();
        patchedCount = count;
        patched = count > 0;
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;

        hasExternalMapTranspiler = false;
        canFastHull = false;
        canFastStructure = false;
        canFastGap = false;
        canFastPower = false;
        canSkipBaseGridResolved = false;
        canFastPendingCond = false;
        canDirectItemUpdate = false;
        noExternalSignalPatches = false;
        directUpdateMask = 0;
        directRecvMask = 0;
        reactorUpdateTranspilerApplied = false;
        reactorBrokenTranspilerApplied = false;
        steeringTranspilerApplied = false;

        trackedMapUpdateAll = null;
        trackedHullUpdate = null;
        trackedHullUpdateProj = null;
        trackedStructureUpdate = null;
        trackedGapUpdate = null;
        trackedPowerUpdate = null;
        trackedPowerGridResolved = null;
        trackedPendingCondUpdate = null;
        trackedItemUpdate = null;
        trackedItemSend = null;
        trackedConnSend = null;
        Array.Clear(trackedCompUpdateMethods, 0, trackedCompUpdateMethods.Length);
        Array.Clear(trackedCompRecvMethods, 0, trackedCompRecvMethods.Length);

        mapGapUpdateList = null;
        poweredDeviceList = null;
        pendingCondUpdateList = null;

        if (cachedPoweredDevices.Length > 0) { Array.Clear(cachedPoweredDevices, 0, cachedPoweredDevices.Length); }
        cachedPoweredDevices = Array.Empty<PoweredDeviceEntry>();
        cachedPoweredListVersion = int.MinValue;
        if (cachedGrids.Length > 0) { Array.Clear(cachedGrids, 0, cachedGrids.Length); }
        cachedGrids = Array.Empty<CachedGridEntry>();
        cachedGridDictCount = -1;
        poweredKindByType.Clear();
        hasCustomGridResolvedByType.Clear();

        itemMetaTable.Reset();

        getOwnInventoriesCount = null;
        getOwnInventoryAt = null;
        extractCondTags = null;
        deteriorateUnderStressType = null;
        getStressCurrentStress = null;
        relayType = null;
        relayGetIsOn = null;
        motionSensorType = null;
        waterDetectorType = null;
        wdStepFast = null;
        delayType = null;
        delayGetQueueCount = null;
        delayStepAndSend = null;
        delayRecvSteady = null;
        boolOpType = null;
        boolOpUpdateFast = null;
        boolOpRecvFast = null;
        notCompType = null;
        notRecvFast = null;
        memoryCompType = null;
        memoryGetValue = null;
        sigCheckCompType = null;
        sigCheckRecvFast = null;
        RestoreAndClearSleptSignalComponents();
        equalsCompType = null;
        equalsStepFast = null;
        equalsRecvFast = null;
        greaterCompType = null;
        greaterStepFast = null;
        greaterRecvFast = null;
        greaterClearRecvCache = null;
        buttonTerminalType = null;
        btGetContainer = null;
        btGetActivatingPrefabs = null;
        getContainerContainedVersion = null;
        hasNeurotraumaOnController = false;
        meleeWeaponType = null;
        meleePreCheckFast = null;
        turretGetChargingState = null;
        turretSetChargingState = null;
        steerSonarField = null;
        sonarUseTransducersProp = null;
        sonarCenterOnTransducersProp = null;
        sonarConnectedTransducersField = null;
        connectedTransducerField = null;
        steerTransducerAccessReady = false;

#if CLIENT
        UnpatchSpriteStates();
        trackedWireRegisterSignal = null;
        trackedIcPlaySound = null;
        trackedIcUpdateSounds = null;
        trackedIcStopSounds = null;
        canFastWireRegister = false;
        canGuardIcPlaySound = false;
        canGuardIcUpdateSounds = false;
        canGuardIcStopSounds = false;
        hasSpwOnIcUpdateSounds = false;
        hasSpwOnIcStopSounds = false;
        icGetLoopingSoundType = null;
        getHullRemoteDecalsCount = null;
        if (wireColorCache != null) { Array.Clear(wireColorCache, 0, wireColorCache.Length); wireColorCache = null; }
        cachedWireSignalCulture = null;
        tutorialModeType = null;
        callItemClearPositionBuffer = null;
        hasRadioSelfOnLight = false;
#else
        hullLastSentVolumeRef = null;
        hullLastSentOxygenRef = null;
        hullLastSentFireCountRef = null;
        hullStatusUpdateTimerRef = null;
        hullDecalUpdateTimerRef = null;
        hullBgSectionUpdateTimerRef = null;
        hullDecalUpdatePendingRef = null;
        hullPendingSectorUpdatesRef = null;
        callHullCreateStatusEvent = null;
        callHullCreateDecalEvent = null;
        callHullCreateBgSectionEvent = null;
        canInlineServerHullProj = false;
#endif
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref SparseMapTicks, 0);
        Interlocked.Exchange(ref InactiveItemsSkipped, 0);
        Interlocked.Exchange(ref ActiveItemsDirect, 0);
        Interlocked.Exchange(ref FastHullSkips, 0);
        Interlocked.Exchange(ref FastWallSkips, 0);
        Interlocked.Exchange(ref FastGapSkips, 0);
        Interlocked.Exchange(ref FastPowerTicks, 0);
        Interlocked.Exchange(ref FastRecvSkips, 0);
#if CLIENT
        Interlocked.Exchange(ref ClientSpriteFastHits, 0);
        Interlocked.Exchange(ref ClientSpriteStaticSkips, 0);
#endif
    }

    public void OnRoundBoundary()
    {
        itemMetaTable.Clear();
        if (cachedPoweredDevices.Length > 0) { Array.Clear(cachedPoweredDevices, 0, cachedPoweredDevices.Length); }
        cachedPoweredDevices = Array.Empty<PoweredDeviceEntry>();
        cachedPoweredListVersion = int.MinValue;
        if (cachedGrids.Length > 0) { Array.Clear(cachedGrids, 0, cachedGrids.Length); }
        cachedGrids = Array.Empty<CachedGridEntry>();
        cachedGridDictCount = -1;
        poweredKindByType.Clear();
        hasCustomGridResolvedByType.Clear();
        ClearSleptSignalComponents();
#if CLIENT
        ResetSpriteStatesOnRoundBoundary();
        if (wireColorCache != null) { Array.Clear(wireColorCache, 0, wireColorCache.Length); }
#endif
        if (patched) { RefreshExternalPatchMasks(); }
    }

    public string GetSummary() =>
        $"ticks={SparseMapTicks:N0}, inactSkip={InactiveItemsSkipped:N0}, actDirect={ActiveItemsDirect:N0}, hullFast={FastHullSkips:N0}, wallFast={FastWallSkips:N0}, gapFast={FastGapSkips:N0}, pwrFast={FastPowerTicks:N0}, recvFast={FastRecvSkips:N0}";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ItemUltraMeta GetItemMeta(Item item) =>
        itemMetaTable.TryGet(item, out ItemUltraMeta? m) ? m : CreateAndStoreItemMeta(item);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ItemUltraMeta CreateAndStoreItemMeta(Item item) =>
        itemMetaTable.Set(item, new ItemUltraMeta(item, ItemConnections(item)));

    private static bool Pre_MapEntity_UpdateAll(float deltaTime, Camera cam, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (hasExternalMapTranspiler || mapGapUpdateList == null)
        {
            return true;
        }

        SparseMapTicks++;

        bool prof = PerfProfiler.IsCapturing;
        long pT0 = 0;
        long pA0 = 0;
        if (prof)
        {
            pT0 = Stopwatch.GetTimestamp();
            long mapStart = PerfProfiler.GetMapEntityStartTimestamp();
            if (mapStart != 0 && pT0 >= mapStart)
            {
                PerfProfiler.RecordSparsePhase(PerfProfiler.SparsePhase.ExternalPre, pT0 - mapStart, 0);
            }
            pA0 = GC.GetAllocatedBytesForCurrentThread();
        }

#if CLIENT
        long tStart = prof ? pT0 : Stopwatch.GetTimestamp();
#endif

        if (canFastHull)
        {
            UpdateHullsFast(deltaTime, cam);
        }
        else
        {
            List<Hull> hulls = Hull.HullList;
            for (int i = 0; i < hulls.Count; i++) { hulls[i].Update(deltaTime, cam); }
        }

#if CLIENT
        Hull.UpdateCheats(deltaTime, cam);
#endif

        if (prof) { PerfProfiler.AdvanceSparsePhase(PerfProfiler.SparsePhase.Hulls, ref pT0, ref pA0); }

        if (canFastStructure)
        {
            UpdateStructuresFast();
        }
        else
        {
            List<Structure> walls = Structure.WallList;
            for (int i = 0; i < walls.Count; i++) { walls[i].Update(deltaTime, cam); }
        }

        if (prof) { PerfProfiler.AdvanceSparsePhase(PerfProfiler.SparsePhase.Structures, ref pT0, ref pA0); }

        if (canFastGap)
        {
            UpdateGapsFast(deltaTime, cam);
        }
        else
        {
            UpdateGapsVanilla(deltaTime, cam);
        }

        if (prof) { PerfProfiler.AdvanceSparsePhase(PerfProfiler.SparsePhase.Gaps, ref pT0, ref pA0); }

#if CLIENT
        long tAfterMisc = prof ? pT0 : Stopwatch.GetTimestamp();
        GameMain.PerformanceCounter?.AddElapsedTicks("Update:MapEntity:Misc", tAfterMisc - tStart);
#endif

        if (canFastPower)
        {
            UpdatePowerUltraFast(deltaTime);
        }
        else
        {
            Powered.UpdatePower(deltaTime);
        }

        if (prof) { PerfProfiler.AdvanceSparsePhase(PerfProfiler.SparsePhase.Power, ref pT0, ref pA0); }

        if (!canFastPendingCond || pendingCondUpdateList!.Count > 0)
        {
            Item.UpdatePendingConditionUpdates(deltaTime);
        }

        if (prof) { PerfProfiler.AdvanceSparsePhase(PerfProfiler.SparsePhase.PendingCond, ref pT0, ref pA0); }

#if CLIENT
        WakeSelectedSleptBoolOps();
#endif

        Item? lastUpdatedItem = null;
        try
        {
            List<Item> items = Item.ItemList;
            int count = items.Count;
            if (canDirectItemUpdate)
            {
                int listVer = ItemListVersion(items);
                long inactSkipped = 0;
                long actDirect = 0;
                for (int i = 0; i < count; i++)
                {
                    if (ItemListVersion(items) != listVer)
                    {
                        throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
                    }
                    Item item = items[i];
                    if (!item.IsActive || item.IsDisabled || item.IsInRemoveQueue)
                    {
                        inactSkipped++;
                        continue;
                    }
                    lastUpdatedItem = item;
                    if (!prof)
                    {
                        UpdateActiveItemUltraFast(item, deltaTime, cam);
                    }
                    else
                    {
                        long tItem = Stopwatch.GetTimestamp();
                        long aItem = GC.GetAllocatedBytesForCurrentThread();
                        UpdateActiveItemUltraFast(item, deltaTime, cam);
                        PerfProfiler.RecordDirectItem(item, Stopwatch.GetTimestamp() - tItem, GC.GetAllocatedBytesForCurrentThread() - aItem);
                    }
                    actDirect++;
                }
                InactiveItemsSkipped += inactSkipped;
                ActiveItemsDirect += actDirect;
            }
            else
            {
                foreach (Item item in items)
                {
                    lastUpdatedItem = item;
                    item.Update(deltaTime, cam);
                }
            }
        }
        catch (InvalidOperationException e)
        {
            TryLogAnalyticsErrorOnce(
                "MapEntity.UpdateAll:ItemUpdateInvalidOperation",
                $"Error while updating item {lastUpdatedItem?.Name ?? "null"}: {e.Message}");
            throw new InvalidOperationException($"Error while updating item {lastUpdatedItem?.Name ?? "null"}", innerException: e);
        }

        if (prof) { PerfProfiler.AdvanceSparsePhase(PerfProfiler.SparsePhase.ActiveItems, ref pT0, ref pA0); }

#if CLIENT
        UpdateAllProjSpecificFast(deltaTime);
        if (prof) { PerfProfiler.AdvanceSparsePhase(PerfProfiler.SparsePhase.SpriteStates, ref pT0, ref pA0); }
        GameMain.PerformanceCounter?.AddElapsedTicks("Update:MapEntity:Items", (prof ? pT0 : Stopwatch.GetTimestamp()) - tAfterMisc);
#endif

        Entity.Spawner?.Update();
        if (prof)
        {
            PerfProfiler.AdvanceSparsePhase(PerfProfiler.SparsePhase.Spawner, ref pT0, ref pA0);
            PerfProfiler.SetMapEntityExitTimestamp(pT0);
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TryLogAnalyticsErrorOnce(string identifier, string message)
    {
        try
        {
            Type? gamType = typeof(Item).Assembly.GetType("Barotrauma.GameAnalyticsManager");
            Type? sevType = gamType?.GetNestedType("ErrorSeverity", BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo? addErr = gamType != null && sevType != null
                ? AccessTools.Method(gamType, "AddErrorEventOnce", new[] { typeof(string), sevType, typeof(string) })
                : null;
            if (addErr != null && sevType != null)
            {
                object crit = Enum.Parse(sevType, "Critical");
                addErr.Invoke(null, new object[] { identifier, crit, message });
            }
        }
        catch { }
    }

    private static void UpdateHullsFast(float deltaTime, Camera cam)
    {
        List<Hull> hullList = Hull.HullList;
        int count = hullList.Count;
        if (count == 0) { return; }

#if SERVER
        var server = GameMain.Server;
        var clients = server?.ConnectedClients;
        int clientCount = clients?.Count ?? 0;
        float hullDistSq = NetConfig.HullUpdateDistance * NetConfig.HullUpdateDistance;
        NetworkMember? netMember = GameMain.NetworkMember;
        bool inlineServerHull = canInlineServerHullProj && netMember != null;
#else
        bool isClientNet = GameMain.Client != null;
#endif

        Submarine? lastSub = null;
        float lastVelFactor = 0.0f;
        float o2Decay = Hull.OxygenDeteriorationSpeed * deltaTime;
        float soundDecay = deltaTime * 1000.0f;
        long fastHits = 0;

        for (int i = 0; i < count; i++)
        {
            Hull hull = hullList[i];
            if (HullUpdateFlag(hull) ||
                hull.BallastFlora != null ||
                hull.FireSources.Count > 0 ||
                hull.FakeFireSources.Count > 0 ||
                HullDecals(hull).Count > 0)
            {
                hull.Update(deltaTime, cam);
                continue;
            }

            hull.TemporaryAvoidStayingTime -= deltaTime;

#if SERVER
            if (clientCount > 0 && !hull.IdFreed && clients != null)
            {
                Vector2 wp = hull.WorldPosition;
                for (int c = 0; c < clientCount; c++)
                {
                    var cli = clients[c];
                    if ((cli.Character != null && Vector2.DistanceSquared(cli.Character.WorldPosition, wp) < hullDistSq) ||
                        (cli.SpectatePos != null && Vector2.DistanceSquared(cli.SpectatePos.Value, wp) < hullDistSq))
                    {
                        if (inlineServerHull)
                        {
                            InlineServerHullUpdateProjSpecific(hull, deltaTime, netMember!);
                        }
                        else
                        {
                            CallHullUpdateProjSpecific(hull, deltaTime, cam);
                        }
                        break;
                    }
                }
            }
#else
            if (NeedsClientHullProjUpdate(hull, isClientNet))
            {
                CallHullUpdateProjSpecific(hull, deltaTime, cam);
            }
#endif

            ref float ox = ref HullOxygen(hull);
            float newOx = ox - o2Decay;
            float vol = hull.Volume;
            if (newOx < 0.0f) { newOx = 0.0f; }
            else if (newOx > vol) { newOx = vol; }
            ox = newOx;

            AITarget? ai = EntityAiTarget(hull);
            if (ai != null)
            {
                Submarine? sub = hull.Submarine;
                float targetSight;
                if (sub == null)
                {
                    targetSight = ai.MinSightRange;
                }
                else
                {
                    if (!ReferenceEquals(sub, lastSub))
                    {
                        lastSub = sub;
                        Vector2 v = sub.Velocity;
                        lastVelFactor = (v.X == 0.0f && v.Y == 0.0f) ? 0.0f : v.Length() * 0.1f;
                    }
                    targetSight = lastVelFactor == 0.0f
                        ? ai.MinSightRange
                        : MathHelper.Lerp(ai.MinSightRange, ai.MaxSightRange, lastVelFactor);
                }

                float clampedSight = MathHelper.Clamp(targetSight, ai.MinSightRange, ai.MaxSightRange);
                if (ai.SightRange != clampedSight || (clampedSight > 0.0f && !ai.NeedsUpdate && !ai.Static && ai.FadeOutTime > 0.0f))
                {
                    ai.SightRange = targetSight;
                }

                float curSound = ai.SoundRange;
                float targetSound = curSound - soundDecay;
                float clampedSound = MathHelper.Clamp(targetSound, ai.MinSoundRange, ai.MaxSoundRange);
                if (curSound != clampedSound || (clampedSound > 0.0f && !ai.NeedsUpdate && !ai.Static && ai.FadeOutTime > 0.0f))
                {
                    ai.SoundRange = targetSound;
                }
            }

            HullLethalPressure(hull) = 0.0f;
            fastHits++;
        }

        FastHullSkips += fastHits;
    }

#if SERVER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryInlineServerHullUpdateProjSpecific(Hull hull, float deltaTime)
    {
        NetworkMember? netMember = GameMain.NetworkMember;
        if (!canInlineServerHullProj || netMember == null) { return false; }
        InlineServerHullUpdateProjSpecific(hull, deltaTime, netMember);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InlineServerHullUpdateProjSpecific(Hull hull, float deltaTime, NetworkMember netMember)
    {
        float hullUpdateInterval = NetConfig.HullUpdateInterval;
        float sparseInterval = NetConfig.SparseHullUpdateInterval;

        ref float statusTimer = ref hullStatusUpdateTimerRef!(hull);
        ref float decalTimer = ref hullDecalUpdateTimerRef!(hull);
        ref float bgTimer = ref hullBgSectionUpdateTimerRef!(hull);
        statusTimer += deltaTime;
        decalTimer += deltaTime;
        bgTimer += deltaTime;

        float waterVol = HullWaterVolume(hull);
        float oxyPct = hull.OxygenPercentage;
        int fireCount = hull.FireSources.Count;
        ref float lastVol = ref hullLastSentVolumeRef!(hull);
        ref float lastOxy = ref hullLastSentOxygenRef!(hull);
        ref int lastFire = ref hullLastSentFireCountRef!(hull);

        bool shouldSendStatusUpdate =
            (Math.Abs(lastVol - waterVol) > hull.Volume * 0.1f ||
             Math.Abs(lastOxy - oxyPct) > 5f ||
             lastFire != fireCount) &&
            statusTimer > hullUpdateInterval;

        if (shouldSendStatusUpdate || statusTimer > sparseInterval)
        {
            callHullCreateStatusEvent!(netMember, hull);
            lastVol = waterVol;
            lastOxy = oxyPct;
            lastFire = fireCount;
            statusTimer = 0f;
        }

        ref bool decalPending = ref hullDecalUpdatePendingRef!(hull);
        if (decalPending && decalTimer > hullUpdateInterval)
        {
            callHullCreateDecalEvent!(netMember, hull);
            decalTimer = 0f;
            decalPending = false;
        }

        HashSet<int> pendingSectors = hullPendingSectorUpdatesRef!(hull);
        if (pendingSectors.Count > 0 && bgTimer > hullUpdateInterval)
        {
            foreach (int pendingSectorUpdate in pendingSectors)
            {
                callHullCreateBgSectionEvent!(netMember, hull, pendingSectorUpdate);
            }
            bgTimer = 0f;
            pendingSectors.Clear();
        }
    }
#endif

    private static void UpdateStructuresFast()
    {
        Span<Structure> walls = CollectionsMarshal.AsSpan(Structure.WallList);
        int count = walls.Length;
        Submarine? lastSub = null;
        float lastVelFactor = 0.0f;
        long skips = 0;

        for (int i = 0; i < count; i++)
        {
            Structure st = walls[i];
            AITarget? ai = EntityAiTarget(st);
            if (ai == null)
            {
                skips++;
                continue;
            }

            Submarine? sub = st.Submarine;
            float targetSight;
            if (sub == null)
            {
                targetSight = ai.MinSightRange;
            }
            else
            {
                if (!ReferenceEquals(sub, lastSub))
                {
                    lastSub = sub;
                    Vector2 v = sub.Velocity;
                    lastVelFactor = (v.X == 0.0f && v.Y == 0.0f) ? 0.0f : v.Length() * 0.1f;
                }
                targetSight = lastVelFactor == 0.0f
                    ? ai.MinSightRange
                    : MathHelper.Lerp(ai.MinSightRange, ai.MaxSightRange, lastVelFactor);
            }

            float clampedSight = MathHelper.Clamp(targetSight, ai.MinSightRange, ai.MaxSightRange);
            if (ai.SightRange == clampedSight && (clampedSight <= 0.0f || ai.NeedsUpdate || ai.Static || ai.FadeOutTime <= 0.0f))
            {
                skips++;
                continue;
            }
            ai.SightRange = targetSight;
        }

        FastWallSkips += skips;
    }

    private static void UpdateGapsVanilla(float deltaTime, Camera cam)
    {
        List<Gap> src = Gap.GapList;
        for (int i = 0; i < src.Count; i++) { src[i].ResetWaterFlowThisFrame(); }
        List<Gap> upd = mapGapUpdateList!;
        upd.Clear();
        upd.AddRange(src);
        for (int i = upd.Count - 1; i > 0; i--)
        {
            int j = Rand.Int(i + 1);
            (upd[i], upd[j]) = (upd[j], upd[i]);
        }
        for (int i = 0; i < upd.Count; i++) { upd[i].Update(deltaTime, cam); }
    }

    private static void UpdateGapsFast(float deltaTime, Camera cam)
    {
        List<Gap> src = Gap.GapList;
        int count = src.Count;
        if (count == 0) { return; }

        Span<Gap> srcSpan = CollectionsMarshal.AsSpan(src);
        for (int i = 0; i < count; i++)
        {
            GapWaterFlowThisFrame(srcSpan[i]) = 0.0f;
        }

        List<Gap> upd = mapGapUpdateList!;
        upd.Clear();
        upd.AddRange(src);
        Span<Gap> updSpan = CollectionsMarshal.AsSpan(upd);

        for (int i = count - 1; i > 0; i--)
        {
            int j = Rand.Int(i + 1);
            Gap tmp = updSpan[i];
            updSpan[i] = updSpan[j];
            updSpan[j] = tmp;
        }

        long skips = 0;
        for (int i = 0; i < count; i++)
        {
            Gap g = updSpan[i];
            if (g.IsDisabled)
            {
                skips++;
                continue;
            }

            List<MapEntity> linked = g.linkedTo;
            int linkedCount = linked.Count;
            Hull? hull1 = linkedCount >= 1 ? linked[0] as Hull : null;
            Hull? hull2 = linkedCount >= 2 ? (Hull)linked[1] : null;

            int updateInterval = 4;
            if (hull1 != null && hull2 != null && (hull1.LethalPressure > 0.0f) != (hull2.LethalPressure > 0.0f))
            {
                updateInterval = 1;
            }
            else
            {
                float flowMagSq = GapFlowForce(g).LengthSquared();
                if (flowMagSq < 1.0f)
                {
                    updateInterval = 8;
                }
                else if (linkedCount == 2 && flowMagSq > 10.0f)
                {
                    updateInterval = 1;
                }
            }

            ref int uc = ref GapUpdateCount(g);
            int nextUc = uc + 1;
            if (nextUc < updateInterval)
            {
                uc = nextUc;
                skips++;
                continue;
            }

            if (!GapOverlappingGapsDirty(g) &&
                g.IsRoomToRoom == GapWasRoomToRoom(g) &&
                (GapOpen(g) == 0.0f || linkedCount == 0))
            {
                float stepDt = deltaTime * nextUc;
                uc = 0;
                GapFlowForce(g) = Vector2.Zero;
                GapOutsideColliderRaycastTimer(g) -= stepDt;
                GapLerpedFlowForce(g) = Vector2.Zero;
                skips++;
                continue;
            }

            g.Update(deltaTime, cam);
        }

        FastGapSkips += skips;
    }

    private static PoweredKind ClassifyPoweredType(Type t)
    {
        if (poweredKindByType.TryGetValue(t, out PoweredKind cached))
        {
            return cached;
        }

        PoweredKind kind = PoweredKind.Custom;
        if (t == typeof(PowerTransfer))
        {
            kind = PoweredKind.PowerTransferExact;
        }
        else
        {
            MethodInfo? mCons = t.GetMethod(nameof(Powered.GetCurrentPowerConsumption), BindingFlags.Instance | BindingFlags.Public);
            MethodInfo? mIsAct = t.GetProperty(nameof(ItemComponent.IsActive), BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod();
            if (mCons != null && mCons.DeclaringType == typeof(Powered) &&
                mIsAct != null && (mIsAct.DeclaringType == typeof(ItemComponent) ||
                                   mIsAct.DeclaringType == typeof(Powered) ||
                                   mIsAct.DeclaringType == typeof(LightComponent) ||
                                   mIsAct.DeclaringType == typeof(PowerTransfer)))
            {
                kind = PoweredKind.BaseSimple;
            }
        }

        poweredKindByType[t] = kind;
        return kind;
    }

    private static bool TypeHasCustomGridResolved(Type t)
    {
        if (hasCustomGridResolvedByType.TryGetValue(t, out bool cached))
        {
            return cached;
        }
        MethodInfo? m = t.GetMethod(nameof(Powered.GridResolved), BindingFlags.Instance | BindingFlags.Public);
        bool custom = m != null && m.DeclaringType != typeof(Powered);
        hasCustomGridResolvedByType[t] = custom;
        return custom;
    }

    private static void RebuildPoweredDeviceCache(List<Powered> devices)
    {
        int n = devices.Count;
        if (cachedPoweredDevices.Length != n)
        {
            cachedPoweredDevices = n == 0 ? Array.Empty<PoweredDeviceEntry>() : new PoweredDeviceEntry[n];
        }
        Span<Powered> src = CollectionsMarshal.AsSpan(devices);
        for (int i = 0; i < n; i++)
        {
            Powered p = src[i];
            cachedPoweredDevices[i] = new PoweredDeviceEntry
            {
                Device = p,
                Kind = ClassifyPoweredType(p.GetType())
            };
        }
        cachedPoweredListVersion = PoweredListVersion(devices);
    }

    private static void RebuildGridCache(Dictionary<int, GridInfo> grids)
    {
        int gCount = grids.Count;
        if (gCount == 0)
        {
            cachedGrids = Array.Empty<CachedGridEntry>();
            cachedGridDictCount = 0;
            return;
        }

        var arr = new CachedGridEntry[gCount];
        var tempTargets = new List<ResolvedTarget>(16);
        var tempPowered = new List<Powered>(4);
        int idx = 0;

        foreach (GridInfo grid in grids.Values)
        {
            tempTargets.Clear();
            var srcMap = new Dictionary<Connection, Powered[]>();
            List<Connection> conns = grid.Connections;
            int cCount = conns.Count;

            for (int cIdx = 0; cIdx < cCount; cIdx++)
            {
                Connection c = conns[cIdx];
                Item? item = c.Item;
                if (item == null) { continue; }
                List<ItemComponent> comps = item.Components;
                int compCount = comps.Count;
                tempPowered.Clear();
                for (int d = 0; d < compCount; d++)
                {
                    if (comps[d] is Powered dev)
                    {
                        tempPowered.Add(dev);
                        if (!canSkipBaseGridResolved || TypeHasCustomGridResolved(dev.GetType()))
                        {
                            tempTargets.Add(new ResolvedTarget { Device = dev, Conn = c });
                        }
                    }
                }
                if (tempPowered.Count > 0)
                {
                    srcMap[c] = tempPowered.ToArray();
                }
            }

            arr[idx++] = new CachedGridEntry
            {
                Grid = grid,
                ConnListVersion = ConnListVersion(conns),
                ResolvedTargets = tempTargets.Count == 0 ? Array.Empty<ResolvedTarget>() : tempTargets.ToArray(),
                SourceDevicesByConn = srcMap
            };
        }

        cachedGrids = arr;
        cachedGridDictCount = gCount;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddSrcReuse(GridInfo grid, Connection conn)
    {
        SortedList<PowerPriority, PowerSourceGroup> groups = grid.PowerSourceGroups;
        PowerPriority priority = conn.Priority;
        if (groups.TryGetValue(priority, out PowerSourceGroup? group))
        {
            group.Connections.Add(conn);
        }
        else
        {
            group = new PowerSourceGroup();
            group.Connections.Add(conn);
            groups[priority] = group;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float FastGetVoltageInline(Powered powered)
    {
        if (powered.PoweredByTinkering) { return 1.0f; }

        Connection? pIn = PoweredPowerIn(powered);
        if (pIn != null)
        {
            GridInfo? g = pIn.Grid;
            if (g != null) { return g.Voltage; }
        }
        else
        {
            List<Connection> pOuts = PoweredPowerOuts(powered);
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

        if (powered is PowerTransfer && ItemCondition(powered.Item) <= 0.0f)
        {
            return 0.0f;
        }
        return PoweredPowerConsumption(powered) <= 0.0f ? 1.0f : PoweredVoltage(powered);
    }

    private static void UpdatePowerUltraFast(float deltaTime)
    {
        if (GameMain.GameSession is { RoundEnding: true })
        {
            return;
        }

        FastPowerTicks++;

#if CLIENT
        long startTs = Stopwatch.GetTimestamp();
#endif
        Dictionary<int, GridInfo> grids = Powered.Grids;
        bool gridsDirty = Powered.ChangedConnections.Count > 0 || grids.Count == 0;
        if (gridsDirty)
        {
            Powered.UpdateGrids();
        }
#if CLIENT
        long midTs = Stopwatch.GetTimestamp();
        GameMain.PerformanceCounter?.AddElapsedTicks("Update:Power", midTs - startTs);
#endif

        List<Powered> devices = poweredDeviceList!;
        bool devListChanged = PoweredListVersion(devices) != cachedPoweredListVersion;
        if (devListChanged)
        {
            RebuildPoweredDeviceCache(devices);
        }

        bool needGridRebuild = gridsDirty || devListChanged || grids.Count != cachedGridDictCount;
        if (!needGridRebuild)
        {
            CachedGridEntry[] cg = cachedGrids;
            for (int i = 0; i < cg.Length; i++)
            {
                GridInfo cachedGrid = cg[i].Grid;
                if (!grids.TryGetValue(cachedGrid.ID, out GridInfo? liveGrid) ||
                    !ReferenceEquals(liveGrid, cachedGrid) ||
                    ConnListVersion(cachedGrid.Connections) != cg[i].ConnListVersion)
                {
                    needGridRebuild = true;
                    break;
                }
            }
        }
        if (needGridRebuild)
        {
            RebuildGridCache(grids);
        }

        CachedGridEntry[] gridEntries = cachedGrids;
        for (int i = 0; i < gridEntries.Length; i++)
        {
            GridInfo grid = gridEntries[i].Grid;
            SortedList<PowerPriority, PowerSourceGroup> groups = grid.PowerSourceGroups;
            int groupCount = groups.Count;
            for (int g = 0; g < groupCount; g++)
            {
                PowerSourceGroup srcGroup = groups.GetValueAtIndex(g);
                srcGroup.Connections.Clear();
                srcGroup.MinMaxPower = PowerRange.Zero;
            }
            grid.Power = 0.0f;
            grid.Load = 0.0f;
        }

        PoweredDeviceEntry[] entries = cachedPoweredDevices;
        int devCount = entries.Length;
        for (int i = 0; i < devCount; i++)
        {
            Powered powered = entries[i].Device;
            PoweredKind kind = entries[i].Kind;
            Connection? powerIn = PoweredPowerIn(powered);
            List<Connection> powerOuts = PoweredPowerOuts(powered);
            int outCount = powerOuts.Count;

            if (powerIn == null && outCount == 0)
            {
                float pCons = PoweredPowerConsumption(powered);
                ref float vRef = ref PoweredVoltage(powered);
                if (pCons > 0.0f && !powered.PoweredByTinkering)
                {
                    if (vRef > 0.0f)
                    {
                        vRef = vRef > deltaTime ? vRef - deltaTime : 0.0f;
                    }
                }
                else
                {
                    float curV = (kind == PoweredKind.PowerTransferExact && ItemCondition(powered.Item) <= 0.0f && !powered.PoweredByTinkering)
                        ? 0.0f
                        : 1.0f;
                    vRef = curV > deltaTime ? curV - deltaTime : 0.0f;
                }
                continue;
            }

            if (kind == PoweredKind.BaseSimple && powerIn != null && outCount == 0)
            {
                GridInfo? inGrid = powerIn.Grid;
                float pCons = PoweredPowerConsumption(powered);
                bool tinkered = powered.PoweredByTinkering;
                ref float vRef = ref PoweredVoltage(powered);
                float curV = tinkered ? 1.0f : (inGrid != null ? inGrid.Voltage : (pCons <= 0.0f ? 1.0f : vRef));
                vRef = curV > deltaTime ? curV - deltaTime : 0.0f;

                float currLoad = CompIsActiveField(powered) ? pCons : 0.0f;
                if (currLoad >= 0.0f)
                {
                    if (tinkered) { currLoad = 0.0f; }
                    PoweredCurrPowerConsumption(powered) = currLoad;
                    if (inGrid != null)
                    {
                        inGrid.Load += currLoad;
                    }
                }
                else if (inGrid != null)
                {
                    AddSrcReuse(inGrid, powerIn);
                }
                else
                {
                    PoweredCurrPowerConsumption(powered) = -powered.GetConnectionPowerOut(powerIn, 0.0f, powered.MinMaxPowerOut(powerIn, 0.0f), 0.0f);
                    powered.GridResolved(powerIn);
                }
                continue;
            }

            if (kind == PoweredKind.PowerTransferExact)
            {
                PowerTransfer pt = (PowerTransfer)powered;
                bool tinkered = pt.PoweredByTinkering;
                ref float vRef = ref PoweredVoltage(pt);
                float curV;
                if (tinkered) { curV = 1.0f; }
                else if (powerIn?.Grid != null) { curV = powerIn.Grid.Voltage; }
                else if (outCount > 0 && powerOuts[0].Grid != null)
                {
                    if (outCount == 1) { curV = powerOuts[0].Grid.Voltage; }
                    else { curV = FastGetVoltageInline(pt); }
                }
                else if (ItemCondition(pt.Item) <= 0.0f) { curV = 0.0f; }
                else { curV = PoweredPowerConsumption(pt) <= 0.0f ? 1.0f : vRef; }
                vRef = curV > deltaTime ? curV - deltaTime : 0.0f;

                float ptLoad = PoweredPowerConsumption(pt) + PtExtraLoad(pt);

                if (powerIn != null)
                {
                    bool same = false;
                    for (int o = 0; o < outCount; o++)
                    {
                        if (ReferenceEquals(powerOuts[o], powerIn)) { same = true; break; }
                    }
                    if (!same)
                    {
                        if (ptLoad >= 0.0f)
                        {
                            float cLoad = tinkered ? 0.0f : ptLoad;
                            PoweredCurrPowerConsumption(pt) = cLoad;
                            GridInfo? ig = powerIn.Grid;
                            if (ig != null) { ig.Load += cLoad; }
                        }
                        else if (powerIn.Grid != null)
                        {
                            AddSrcReuse(powerIn.Grid, powerIn);
                        }
                        else
                        {
                            PoweredCurrPowerConsumption(pt) = -pt.GetConnectionPowerOut(powerIn, 0.0f, pt.MinMaxPowerOut(powerIn, 0.0f), 0.0f);
                        }
                    }
                }

                for (int o = 0; o < outCount; o++)
                {
                    Connection po = powerOuts[o];
                    PtPowerLoad(pt) = ptLoad;
                    if (ptLoad >= 0.0f)
                    {
                        GridInfo? og = po.Grid;
                        if (og != null) { og.Load += ptLoad; }
                    }
                    else if (po.Grid != null)
                    {
                        AddSrcReuse(po.Grid, po);
                    }
                    else
                    {
                        PtPowerLoad(pt) = -pt.GetConnectionPowerOut(po, 0.0f, pt.MinMaxPowerOut(po, 0.0f), 0.0f);
                    }
                }
                continue;
            }

            {
                float curV = FastGetVoltageInline(powered);
                PoweredVoltage(powered) = curV > deltaTime ? curV - deltaTime : 0.0f;

                if (powerIn != null)
                {
                    bool powerInIsPowerOut = false;
                    for (int o = 0; o < outCount; o++)
                    {
                        if (ReferenceEquals(powerOuts[o], powerIn))
                        {
                            powerInIsPowerOut = true;
                            break;
                        }
                    }

                    if (!powerInIsPowerOut)
                    {
                        float currLoad = powered.GetCurrentPowerConsumption(powerIn);
                        if (currLoad >= 0.0f)
                        {
                            if (powered.PoweredByTinkering) { currLoad = 0.0f; }
                            PoweredCurrPowerConsumption(powered) = currLoad;
                            GridInfo? inGrid = powerIn.Grid;
                            if (inGrid != null) { inGrid.Load += currLoad; }
                        }
                        else if (powerIn.Grid != null)
                        {
                            AddSrcReuse(powerIn.Grid, powerIn);
                        }
                        else
                        {
                            PoweredCurrPowerConsumption(powered) = -powered.GetConnectionPowerOut(powerIn, 0.0f, powered.MinMaxPowerOut(powerIn, 0.0f), 0.0f);
                            powered.GridResolved(powerIn);
                        }
                    }
                }

                for (int o = 0; o < outCount; o++)
                {
                    Connection powerOut = powerOuts[o];
                    float currLoad = powered.GetCurrentPowerConsumption(powerOut);

                    if (powered is PowerTransfer pt2)
                    {
                        PtPowerLoad(pt2) = currLoad;
                    }
                    else if (powered is not PowerContainer)
                    {
                        PoweredCurrPowerConsumption(powered) = currLoad;
                    }

                    if (currLoad >= 0.0f)
                    {
                        GridInfo? outGrid = powerOut.Grid;
                        if (outGrid != null) { outGrid.Load += currLoad; }
                    }
                    else if (powerOut.Grid != null)
                    {
                        AddSrcReuse(powerOut.Grid, powerOut);
                    }
                    else
                    {
                        float loadOut = -powered.GetConnectionPowerOut(powerOut, 0.0f, powered.MinMaxPowerOut(powerOut, 0.0f), 0.0f);
                        if (powered is PowerTransfer pt3)
                        {
                            PtPowerLoad(pt3) = loadOut;
                        }
                        else if (powered is not PowerContainer)
                        {
                            PoweredCurrPowerConsumption(powered) = loadOut;
                        }
                        powered.GridResolved(powerOut);
                    }
                }
            }
        }

        for (int i = 0; i < gridEntries.Length; i++)
        {
            CachedGridEntry entry = gridEntries[i];
            GridInfo grid = entry.Grid;
            SortedList<PowerPriority, PowerSourceGroup> groups = grid.PowerSourceGroups;
            int groupCount = groups.Count;
            var srcMap = entry.SourceDevicesByConn;

            for (int g = 0; g < groupCount; g++)
            {
                PowerSourceGroup scrGroup = groups.GetValueAtIndex(g);
                List<Connection> srcConns = scrGroup.Connections;
                int srcConnCount = srcConns.Count;
                if (srcConnCount == 0) { continue; }

                PowerRange minMax = PowerRange.Zero;
                for (int cIdx = 0; cIdx < srcConnCount; cIdx++)
                {
                    Connection c = srcConns[cIdx];
                    if (srcMap.TryGetValue(c, out Powered[]? devs))
                    {
                        for (int d = 0; d < devs.Length; d++)
                        {
                            minMax += devs[d].MinMaxPowerOut(c, grid.Load);
                        }
                    }
                    else if (c.Item != null)
                    {
                        List<ItemComponent> comps = c.Item.Components;
                        for (int d = 0; d < comps.Count; d++)
                        {
                            if (comps[d] is Powered dev) { minMax += dev.MinMaxPowerOut(c, grid.Load); }
                        }
                    }
                }
                scrGroup.MinMaxPower = minMax;

                float addedPower = 0.0f;
                for (int cIdx = 0; cIdx < srcConnCount; cIdx++)
                {
                    Connection c = srcConns[cIdx];
                    if (srcMap.TryGetValue(c, out Powered[]? devs))
                    {
                        for (int d = 0; d < devs.Length; d++)
                        {
                            addedPower += devs[d].GetConnectionPowerOut(c, grid.Power, minMax, grid.Load);
                        }
                    }
                    else if (c.Item != null)
                    {
                        List<ItemComponent> comps = c.Item.Components;
                        for (int d = 0; d < comps.Count; d++)
                        {
                            if (comps[d] is Powered dev) { addedPower += dev.GetConnectionPowerOut(c, grid.Power, minMax, grid.Load); }
                        }
                    }
                }

                grid.Power += addedPower;
            }

            float newVoltage = MathHelper.Min(grid.Power / MathHelper.Max(grid.Load, 1E-10f), 1000.0f);
            if (float.IsNegative(newVoltage)) { newVoltage = 0.0f; }
            grid.Voltage = newVoltage;

            ResolvedTarget[] targets = entry.ResolvedTargets;
            for (int t = 0; t < targets.Length; t++)
            {
                targets[t].Device.GridResolved(targets[t].Conn);
            }
        }

#if CLIENT
        GameMain.PerformanceCounter?.AddElapsedTicks("Update:Power", Stopwatch.GetTimestamp() - midTs);
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsConnectionWired(Connection conn)
    {
        return ConnWires(conn).Count > 0 ||
               conn.CircuitBoxConnections.Count > 0 ||
               conn.Effects != null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ShouldUpdateUnwiredSignal(Item item)
    {
#if CLIENT
        Character? controlled = Character.Controlled;
        return controlled != null &&
               (ReferenceEquals(item, controlled.SelectedItem) || ReferenceEquals(item, controlled.SelectedSecondaryItem));
#else
        return false;
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool NeedsSignalOutput(Item item, Connection? conn) =>
        NeedsSignalOutput(item, conn, out _);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool NeedsSignalOutput(Item item, Connection? conn, out bool isWired)
    {
        if (conn != null)
        {
            bool wired = IsConnectionWired(conn);
            if (wired || ShouldUpdateUnwiredSignal(item))
            {
                isWired = wired;
                return true;
            }
        }
        if (item.LastSentSignalRecipients.Count > 0)
        {
            item.LastSentSignalRecipients.Clear();
        }
        isWired = false;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool NeedsAnySignalOutput(Item item, Connection? c0, Connection? c1, Connection? c2)
    {
        if ((c0 != null && IsConnectionWired(c0)) ||
            (c1 != null && IsConnectionWired(c1)) ||
            (c2 != null && IsConnectionWired(c2)) ||
            ShouldUpdateUnwiredSignal(item))
        {
            return true;
        }
        if (item.LastSentSignalRecipients.Count > 0)
        {
            item.LastSentSignalRecipients.Clear();
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SendSignalDirectFast(Item item, Signal signal, Connection conn)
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
            bool dispatchedLuaPrefabHook = SendConnectionSignalBodyUltraFast(conn, signal, luaSigIds);
            ComponentSleepAndMotionSensorOpt.DirectSignalBypasses++;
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
    internal static void SendSignalCached(Item item, Connection? conn, string value, int stepsTaken = 0, Character? sender = null)
    {
        if (conn == null) { return; }
        if (IsConnectionWired(conn))
        {
            SendSignalDirectFast(item, MakeSignal(value, stepsTaken, sender, item, 0.0f, 1.0f), conn);
            return;
        }

        if (item.LastSentSignalRecipients.Count > 0)
        {
            item.LastSentSignalRecipients.Clear();
        }
        ref Signal lastSent = ref ConnLastSent(conn);
        if (ShouldUpdateUnwiredSignal(item) || !string.Equals(lastSent.value, value, StringComparison.Ordinal))
        {
            lastSent = MakeSignal(value, stepsTaken, sender, item, 0.0f, 1.0f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SendIntSignalCached(Item item, Connection? conn, int roundedValue, ref int prevInt, ref string? prevStr)
    {
        if (conn == null || !NeedsSignalOutput(item, conn, out bool wired)) { return; }

        if (prevInt != roundedValue || prevStr == null)
        {
            prevInt = roundedValue;
            prevStr = roundedValue.ToString();
        }

        if (wired)
        {
            SendSignalDirectFast(item, MakeSignal(prevStr, 0, null, item, 0.0f, 1.0f), conn);
        }
        else
        {
            if (item.LastSentSignalRecipients.Count > 0)
            {
                item.LastSentSignalRecipients.Clear();
            }
            ConnLastSent(conn) = MakeSignal(prevStr, 0, null, item, 0.0f, 1.0f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SendFloatSignalCached(
        Item item,
        Connection conn,
        float value,
        string? format,
        Character? sender,
        ref int prevBits,
        ref string? prevStr)
    {
        if (!NeedsSignalOutput(item, conn, out bool wired)) { return; }

        int bits = BitConverter.SingleToInt32Bits(value);
        if (prevStr == null || prevBits != bits)
        {
            prevBits = bits;
            prevStr = format == null
                ? value.ToString(CultureInfo.InvariantCulture)
                : value.ToString(format, CultureInfo.InvariantCulture);
        }

        if (wired)
        {
            SendSignalDirectFast(item, MakeSignal(prevStr, 0, sender, item, 0.0f, 1.0f), conn);
        }
        else
        {
            if (item.LastSentSignalRecipients.Count > 0)
            {
                item.LastSentSignalRecipients.Clear();
            }
            ConnLastSent(conn) = MakeSignal(prevStr, 0, sender, item, 0.0f, 1.0f);
        }
    }

    private static void SendReactorTemperatureOut(Reactor reactor)
    {
        Item item = reactor.Item;
        ItemUltraMeta meta = GetItemMeta(item);
        ReactorCache rc = meta.Reactor ??= new ReactorCache(ItemConnections(item));
        Connection? conn = rc.TemperatureOutConn;
        if (conn == null) { return; }
        int tempInt = (int)(ReactorTemperature(reactor) * 100.0f);
        SendIntSignalCached(item, conn, tempInt, ref rc.PrevTempInt, ref rc.PrevTempStr);
    }

    private static void SendSteeringSignalsCached(Steering steering)
    {
        Item item = steering.Item;
        ItemUltraMeta meta = GetItemMeta(item);
        SteeringCache sc = meta.Steering ??= new SteeringCache(ItemConnections(item));
        Vector2 targetVel = SteeringTargetVelocity(steering);
        Submarine? sub = SteeringControlledSub(steering);
        Character? user = SteeringUser(steering);
        bool uiSelected = ShouldUpdateUnwiredSignal(item);
        bool lastSentWired = false;

        Connection? velXConn = sc.VelXOutConn;
        if (velXConn != null)
        {
            bool wired = IsConnectionWired(velXConn);
            if (wired || uiSelected)
            {
                float velX = targetVel.X;
                if (sub != null && sub.FlippedX) { velX *= -1.0f; }
                SendFloatSignalCached(item, velXConn, velX, null, user, ref sc.PrevVelXBits, ref sc.PrevVelXStr);
                lastSentWired = wired;
            }
        }

        Connection? velYConn = sc.VelYOutConn;
        if (velYConn != null)
        {
            bool wired = IsConnectionWired(velYConn);
            if (wired || uiSelected)
            {
                float velY = MathHelper.Lerp(
                    (SteeringNeutralBallast(steering) * 100.0f - 50.0f) * 2.0f,
                    -100 * Math.Sign(targetVel.Y),
                    Math.Abs(targetVel.Y) / 100.0f);
                SendFloatSignalCached(item, velYConn, velY, null, user, ref sc.PrevVelYBits, ref sc.PrevVelYStr);
                lastSentWired = wired;
            }
            else
            {
                lastSentWired = false;
            }
        }
        else
        {
            lastSentWired = false;
        }

        if (sub != null)
        {
            Connection? curVelXConn = sc.CurVelXConn;
            Connection? curVelYConn = sc.CurVelYConn;
            bool needCurVelX = curVelXConn != null && (IsConnectionWired(curVelXConn) || uiSelected);
            bool needCurVelY = curVelYConn != null && (IsConnectionWired(curVelYConn) || uiSelected);
            if (needCurVelX || needCurVelY)
            {
                Vector2 subVel = sub.Velocity;
                if (needCurVelX)
                {
                    float vx = ConvertUnits.ToDisplayUnits(subVel.X * Physics.DisplayToRealWorldRatio) * 3.6f;
                    SendFloatSignalCached(item, curVelXConn!, vx, "0.0000", user, ref sc.PrevCurVelXBits, ref sc.PrevCurVelXStr);
                }
                if (needCurVelY)
                {
                    float vy = ConvertUnits.ToDisplayUnits(subVel.Y * Physics.DisplayToRealWorldRatio) * -3.6f;
                    SendFloatSignalCached(item, curVelYConn!, vy, "0.0000", user, ref sc.PrevCurVelYBits, ref sc.PrevCurVelYStr);
                }
            }

            Connection? curPosXConn = sc.CurPosXConn;
            Connection? curPosYConn = sc.CurPosYConn;
            bool wiredCurPosX = curPosXConn != null && IsConnectionWired(curPosXConn);
            bool wiredCurPosY = curPosYConn != null && IsConnectionWired(curPosYConn);
            bool needCurPosX = curPosXConn != null && (wiredCurPosX || uiSelected);
            bool needCurPosY = curPosYConn != null && (wiredCurPosY || uiSelected);
            if (needCurPosX || needCurPosY)
            {
                Vector2 pos;
                if (TryGetSteerTransducerCenter(steering, out Vector2 avgPos))
                {
                    pos = new Vector2(
                        avgPos.X * Physics.DisplayToRealWorldRatio,
                        Level.Loaded?.GetRealWorldDepth(avgPos.Y) ?? (-avgPos.Y * Physics.DisplayToRealWorldRatio));
                }
                else
                {
                    pos = new Vector2(sub.WorldPosition.X * Physics.DisplayToRealWorldRatio, sub.RealWorldDepth);
                }

                if (needCurPosX)
                {
                    SendFloatSignalCached(item, curPosXConn!, pos.X, "0.0000", user, ref sc.PrevCurPosXBits, ref sc.PrevCurPosXStr);
                }
                if (needCurPosY)
                {
                    SendFloatSignalCached(item, curPosYConn!, pos.Y, "0.0000", user, ref sc.PrevCurPosYBits, ref sc.PrevCurPosYStr);
                }
            }
            lastSentWired = wiredCurPosY;
        }

        if (!lastSentWired && item.LastSentSignalRecipients.Count > 0)
        {
            item.LastSentSignalRecipients.Clear();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static RecvSlot[] BuildRecvSlots(List<ItemComponent> comps)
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
        if (kept == 0) { return Array.Empty<RecvSlot>(); }

        var slots = new RecvSlot[kept];
        int idx = 0;
        for (int i = 0; i < count; i++)
        {
            ItemComponent ic = comps[i];
            Type t = ic.GetType();
            if (t == typeof(ConnectionPanel) || t == typeof(Repairable) || t == typeof(Holdable))
            {
                continue;
            }
            RecvKind kind = RecvKind.Generic;
            if (t == typeof(Door)) { kind = RecvKind.Door; }
            else if (t == typeof(LightComponent)) { kind = RecvKind.Light; }
            else if (t == typeof(Pump)) { kind = RecvKind.Pump; }
            else if (t == typeof(PowerTransfer)) { kind = RecvKind.PowerTransferExact; }
            else if (ReferenceEquals(t, delayType) && delayRecvSteady != null) { kind = RecvKind.Delay; }
            else if (ReferenceEquals(t, notCompType) && notRecvFast != null) { kind = RecvKind.Not; }
            else if (ReferenceEquals(t, sigCheckCompType) && sigCheckRecvFast != null) { kind = RecvKind.SignalCheck; }
            else if (ReferenceEquals(t, equalsCompType) && equalsRecvFast != null) { kind = RecvKind.Equals; }
            else if (ReferenceEquals(t, greaterCompType) && greaterRecvFast != null) { kind = RecvKind.Greater; }
            else if (t == typeof(ItemLabel)) { kind = RecvKind.ItemLabel; }
            else if (boolOpType != null && boolOpType.IsAssignableFrom(t) &&
                     boolOpRecvFast != null &&
                     t.GetMethod(nameof(ItemComponent.ReceiveSignal), BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly) == null)
            {
                kind = RecvKind.BoolOp;
            }
            slots[idx++] = new RecvSlot { Comp = ic, Kind = kind };
        }
        return slots;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SendSignalIntoConnectionUltraFast(Signal signal, Connection conn) =>
        SendSignalIntoConnectionUltraFast(signal, conn, GetItemMeta(conn.Item));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SendSignalIntoConnectionUltraFast(Signal signal, Connection conn, ItemUltraMeta targetMeta)
    {
        ConnLastRecv(conn) = signal;
        Item targetItem = conn.Item;
        string connName = conn.Name;
        string sigVal = signal.value;

        List<ItemComponent> comps = targetItem.Components;
        int ver = CompListVersion(comps);
        if (targetMeta.AllCompListVersion != ver)
        {
            targetMeta.SignalReceivers = BuildRecvSlots(comps);
            targetMeta.AllCompListVersion = ver;
        }

        RecvSlot[] slots = targetMeta.SignalReceivers;
        uint rMask = directRecvMask;
        for (int i = 0; i < slots.Length; i++)
        {
            ItemComponent ic = slots[i].Comp;
            if (ic.IgnoreSignals) { continue; }

            RecvKind kind = slots[i].Kind;
            if (kind == RecvKind.Generic || (rMask & (1u << (int)kind)) == 0)
            {
                ic.ReceiveSignal(signal, conn);
                continue;
            }

            switch (kind)
            {
                case RecvKind.Door:
                {
                    Door door = (Door)ic;
                    if (door.IsStuck || door.IsJammed) { FastRecvSkips++; continue; }
                    if (connName == "set_state" && door.PredictedState == null && DoorIsOpen(door) == (sigVal != "0"))
                    {
                        FastRecvSkips++;
                        continue;
                    }
                    if (connName == "toggle" && sigVal == "0")
                    {
                        FastRecvSkips++;
                        continue;
                    }
                    door.ReceiveSignal(signal, conn);
                    break;
                }
                case RecvKind.Light:
                {
                    LightComponent lc = (LightComponent)ic;
                    if (connName == "set_state")
                    {
                        bool want = sigVal != "0";
                        if (lc.IsOn == want && CompIsActiveField(lc) == want)
                        {
                            FastRecvSkips++;
                            continue;
                        }
                    }
                    else if (connName == "toggle" && sigVal == "0")
                    {
                        FastRecvSkips++;
                        continue;
                    }
                    else if (connName != "set_state" && connName != "toggle" && connName != "set_color")
                    {
                        FastRecvSkips++;
                        continue;
                    }
                    lc.ReceiveSignal(signal, conn);
                    break;
                }
                case RecvKind.BoolOp:
                {
                    if (!boolOpRecvFast!(ic, signal, connName))
                    {
                        ic.ReceiveSignal(signal, conn);
                    }
                    else
                    {
                        if (CompIsActiveField(ic))
                        {
                            NotifyBoolOpWoke(targetItem, ic);
                        }
                        FastRecvSkips++;
                    }
                    break;
                }
                case RecvKind.Not:
                {
                    if (connName != "signal_in") { FastRecvSkips++; continue; }
                    notRecvFast!(ic, sigVal, out string invVal);
                    Signal outSig = signal;
                    outSig.value = invVal;
                    outSig.power = 0.0f;
                    Connection? notOut = targetMeta.SignalOutConn;
                    if (notOut != null)
                    {
                        if (outSig.stepsTaken < 5)
                        {
                            if (IsConnectionWired(notOut))
                            {
                                SendSignalDirectFast(targetItem, outSig, notOut);
                            }
                            else
                            {
                                if (targetItem.LastSentSignalRecipients.Count > 0)
                                {
                                    targetItem.LastSentSignalRecipients.Clear();
                                }
                                ref Signal lastSent = ref ConnLastSent(notOut);
                                if (ShouldUpdateUnwiredSignal(targetItem) || !string.Equals(lastSent.value, outSig.value, StringComparison.Ordinal))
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
                    FastRecvSkips++;
                    continue;
                }
                case RecvKind.Delay:
                {
                    if (!delayRecvSteady!(ic, signal, connName))
                    {
                        ic.ReceiveSignal(signal, conn);
                    }
                    else
                    {
                        FastRecvSkips++;
                    }
                    break;
                }
                case RecvKind.Pump:
                {
                    Pump pump = (Pump)ic;
                    if (pump.Hijacked) { FastRecvSkips++; continue; }
                    if (connName == "set_active")
                    {
                        bool want = sigVal != "0";
                        if (CompIsActiveField(pump) != want)
                        {
                            pump.IsActive = want;
                        }
                        else if (!want && PoweredCurrPowerConsumption(pump) != 0.0f)
                        {
                            PoweredCurrPowerConsumption(pump) = 0.0f;
                        }
                        PumpIsActiveLockTimer(pump) = 0.1f;
                        FastRecvSkips++;
                        continue;
                    }
                    pump.ReceiveSignal(signal, conn);
                    break;
                }
                case RecvKind.PowerTransferExact:
                {
                    // PowerTransfer.ReceiveSignal only forwards connections starting with "signal" (signal_0..3)
                    if (conn.IsPower || ItemCondition(targetItem) <= 0.0f ||
                        connName.Length <= 5 || !connName.StartsWith("signal", StringComparison.Ordinal))
                    {
                        FastRecvSkips++;
                        continue;
                    }
                    ic.ReceiveSignal(signal, conn);
                    break;
                }
                case RecvKind.SignalCheck:
                {
                    if (sigCheckRecvFast!(ic, sigVal, connName, out string? scOut))
                    {
                        if (!string.IsNullOrEmpty(scOut))
                        {
                            Connection? scConn = targetMeta.SignalOutConn;
                            if (scConn != null)
                            {
                                Signal outSig = signal;
                                outSig.value = scOut;
                                if (IsConnectionWired(scConn))
                                {
                                    SendSignalDirectFast(targetItem, outSig, scConn);
                                }
                                else
                                {
                                    if (targetItem.LastSentSignalRecipients.Count > 0) { targetItem.LastSentSignalRecipients.Clear(); }
                                    outSig.source ??= targetItem;
                                    ConnLastSent(scConn) = outSig;
                                }
                            }
                        }
                        FastRecvSkips++;
                        continue;
                    }
                    ic.ReceiveSignal(signal, conn);
                    break;
                }
                case RecvKind.Equals:
                case RecvKind.Greater:
                {
                    RecvFastResult res = kind == RecvKind.Equals
                        ? equalsRecvFast!(ic, signal, connName)
                        : greaterRecvFast!(ic, sigVal, connName);
                    if (res != RecvFastResult.Fallback)
                    {
                        if (res == RecvFastResult.HandledWake && !CompIsActiveField(ic))
                        {
                            ic.IsActive = true;
                            NotifyEqualsWoke(ic);
                        }
                        FastRecvSkips++;
                        continue;
                    }
                    ic.ReceiveSignal(signal, conn);
                    break;
                }
                case RecvKind.ItemLabel:
                {
                    ItemLabel label = (ItemLabel)ic;
                    if (connName == "set_text")
                    {
                        if (string.Equals(sigVal, label.Text, StringComparison.Ordinal))
                        {
                            FastRecvSkips++;
                            continue;
                        }
                        label.ReceiveSignal(signal, conn);
                    }
                    else if (connName == "set_text_color")
                    {
                        if (string.Equals(sigVal, ItemLabelPrevColorSignal(label), StringComparison.Ordinal))
                        {
                            FastRecvSkips++;
                            continue;
                        }
                        label.ReceiveSignal(signal, conn);
                    }
                    else
                    {
                        FastRecvSkips++;
                        continue;
                    }
                    break;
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
            ComponentSleepAndMotionSensorOpt.ApplyItemStatusEffectDirect(targetItem, effects[i], ActionType.OnUse, step);
        }
    }

#if CLIENT
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ClientWireCache GetOrCreateClientWireCache(Item thisItem, Connection conn)
    {
        ItemUltraMeta srcMeta = GetItemMeta(thisItem);
        if (ReferenceEquals(srcMeta.FastWireConn0, conn))
        {
            return srcMeta.FastWireCache0!;
        }
        if (srcMeta.FastWireConn0 == null)
        {
            var c0 = new ClientWireCache { Conn = conn };
            srcMeta.FastWireConn0 = conn;
            srcMeta.FastWireCache0 = c0;
            return c0;
        }
        return GetOrCreateExtraClientWireCache(srcMeta, conn);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ClientWireCache GetOrCreateExtraClientWireCache(ItemUltraMeta srcMeta, Connection conn)
    {
        List<ClientWireCache>? extra = srcMeta.ExtraWireCaches;
        if (extra != null)
        {
            int count = extra.Count;
            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(extra[i].Conn, conn))
                {
                    return extra[i];
                }
            }
            var added = new ClientWireCache { Conn = conn };
            extra.Add(added);
            return added;
        }
        var firstExtra = new ClientWireCache { Conn = conn };
        srcMeta.ExtraWireCaches = new List<ClientWireCache>(4) { firstExtra };
        return firstExtra;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool DispatchClientWireEntries(
        Connection conn,
        Item thisItem,
        Signal signal,
        List<Connection>? srcRecips,
        HashSet<Identifier>? luaSigIds,
        ClientWireRecipient[] entries,
        bool fastWireReg)
    {
        bool checkPrefabSig = luaSigIds != null;
        bool anyPrefabSigMatch = false;
        bool writeWireVisual = fastWireReg && ConnectionPanel.ShouldDebugDrawWiring;
        bool colorComputed = false;
        Color signalColor = default;
        float nowUnpaused = writeWireVisual ? (float)Timing.TotalTimeUnpaused : 0.0f;

        for (int i = 0; i < entries.Length; i++)
        {
            ref ClientWireRecipient entry = ref entries[i];
            if (i > 0 && !ReferenceEquals(entry.Wire.OtherConnection(conn), entry.Recipient))
            {
                continue;
            }
            if (checkPrefabSig && entry.TargetItem.Prefab is { } rPrefab && luaSigIds!.Contains(rPrefab.Identifier))
            {
                anyPrefabSigMatch = true;
            }
            if (ReferenceEquals(entry.TargetItem, thisItem)) { continue; }
            if (srcRecips != null)
            {
                int srCount = srcRecips.Count;
                if (srCount > 0 && ReferenceEquals(srcRecips[srCount - 1], entry.Recipient)) { continue; }
                srcRecips.Add(entry.Recipient);
            }
            if (fastWireReg)
            {
                if (writeWireVisual)
                {
                    if (!colorComputed)
                    {
                        signalColor = GetWireSignalColorFast(signal.value);
                        colorComputed = true;
                    }
                    WireLastReceivedSignal(entry.Wire) = new Wire.VisualSignal(nowUnpaused, signalColor, entry.Dir);
                }
            }
            else
            {
                entry.Wire.RegisterSignal(signal, source: conn);
            }
            SendSignalIntoConnectionUltraFast(signal, entry.Recipient, entry.TargetMeta);
        }
        return anyPrefabSigMatch;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RebuildClientWireCache(
        Connection conn,
        HashSet<Wire> wires,
        int wVer,
        int wCount,
        List<Connection> recipsList,
        ClientWireCache cache)
    {
        if (ConnRecipientsDirty(conn))
        {
            _ = conn.Recipients;
        }
        int recipsVer = ConnListVersion(recipsList);
        List<ClientWireRecipient>? list = null;
        foreach (Wire wire in wires)
        {
            Connection[] wConns = wire.Connections;
            bool fromFirst = ReferenceEquals(conn, wConns[0]);
            Connection? recipient = fromFirst
                ? wConns[1]
                : (ReferenceEquals(conn, wConns[1]) ? wConns[0] : null);
            if (recipient == null) { continue; }
            Item targetItem = recipient.Item;
            if (targetItem == null) { continue; }
            (list ??= new List<ClientWireRecipient>(wCount)).Add(new ClientWireRecipient
            {
                Recipient = recipient,
                TargetItem = targetItem,
                TargetMeta = GetItemMeta(targetItem),
                Wire = wire,
                Dir = (sbyte)(fromFirst ? 1 : -1)
            });
        }
        cache.Entries = list is { Count: > 0 } ? list.ToArray() : Array.Empty<ClientWireRecipient>();
        cache.WiresVer = wVer;
        cache.WiresCount = wCount;
        cache.RecipsVer = recipsVer;
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool SendConnectionSignalBodyUltraFast(Connection conn, Signal signal, HashSet<Identifier>? luaSigIds)
    {
        ConnLastSent(conn) = signal;
        ref bool enumWires = ref ConnEnumeratingWires(conn);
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
            SendSignalIntoConnectionUltraFast(signal, recipient);
        }
#else
        HashSet<Wire> wires = ConnWires(conn);
        int wCount = wires.Count;
        if (wCount > 0)
        {
            ClientWireCache cache = GetOrCreateClientWireCache(thisItem, conn);
            int wVer = WireSetVersion(wires);
            List<Connection> recipsList = ConnRecipientsList(conn);
            if (ConnRecipientsDirty(conn) ||
                cache.WiresVer != wVer ||
                cache.WiresCount != wCount ||
                cache.RecipsVer != ConnListVersion(recipsList))
            {
                RebuildClientWireCache(conn, wires, wVer, wCount, recipsList, cache);
            }

            ClientWireRecipient[] entries = cache.Entries;
            if (entries.Length > 0)
            {
                anyPrefabSigMatch = DispatchClientWireEntries(conn, thisItem, signal, srcRecips, luaSigIds, entries, canFastWireRegister);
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

        HashSet<Wire> removedWires = ConnRemovedWires(conn);
        if (removedWires.Count > 0)
        {
            HashSet<Wire> w = ConnWires(conn);
            foreach (Wire rw in removedWires)
            {
                w.Remove(rw);
            }
            removedWires.Clear();
        }

        if (anyPrefabSigMatch)
        {
            LuaCsFastPath.DispatchPrefabSignalHooks(conn, signal, luaSigIds!);
            return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountNonBrokenItemsFast(ItemContainer container)
    {
        Inventory? inv = container.Inventory;
        if (inv == null) { return 0; }
        Inventory.ItemSlot[] slots = InventorySlots(inv);
        int total = 0;
        for (int s = 0; s < slots.Length; s++)
        {
            List<Item> items = ItemSlotItems(slots[s]);
            int c = items.Count;
            for (int k = 0; k < c; k++)
            {
                if (ItemCondition(items[k]) > 0.0f) { total++; }
            }
        }
        return total;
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
                IsNotEquals = cond.ComparisonOperator == PropertyConditional.ComparisonOperatorType.NotEquals,
                TargetGrandParent = cond.TargetGrandParent
            };

            string? targetCompName = cond.TargetItemComponent;

            if (cond.Type == PropertyConditional.ConditionType.HasTag &&
                string.IsNullOrEmpty(targetCompName) &&
                extractCondTags != null)
            {
                Identifier[] tags = extractCondTags(cond);
                if (cond.TargetContainer)
                {
                    if (!cond.TargetContainedItem)
                    {
                        entry.Tags = tags;
                        entry.Kind = FastCondKind.ContainerHasTag;
                    }
                }
                else if (cond.TargetContainedItem)
                {
                    if (getOwnInventoriesCount != null && getOwnInventoryAt != null)
                    {
                        entry.Tags = tags;
                        entry.Kind = FastCondKind.ContainedItemHasTag;
                    }
                }
                else
                {
                    entry.Tags = tags;
                    entry.Kind = FastCondKind.ItemHasTag;
                }
            }
            else if (cond.TargetContainer &&
                     !cond.TargetContainedItem &&
                     string.IsNullOrEmpty(targetCompName) &&
                     cond.Type == PropertyConditional.ConditionType.PropertyValueOrAffliction &&
                     cond.FloatValue.HasValue)
            {
                Identifier attr = cond.AttributeName;
                if (attr == "conditionpercentage") { entry.Kind = FastCondKind.ContainerConditionPercentage; }
                else if (attr == "condition") { entry.Kind = FastCondKind.ContainerCondition; }
            }
            else if (!cond.TargetContainer &&
                cond.Type == PropertyConditional.ConditionType.PropertyValueOrAffliction)
            {
                Identifier attr = cond.AttributeName;

                if (cond.TargetContainedItem)
                {
                    if (string.IsNullOrEmpty(targetCompName) && cond.FloatValue.HasValue &&
                        getOwnInventoriesCount != null && getOwnInventoryAt != null)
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

                    if (matchCount == 0)
                    {
                        entry.Kind = FastCondKind.TargetCompMissing;
                    }
                    else if (matchCount == 1 && matched != null)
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
                            else { entry.Kind = FastCondKind.SingleTargetComp; }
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
                        else if (isEqOrNeq && attr == "isactive")
                        {
                            entry.Kind = FastCondKind.CompIsActive;
                        }
                        else if (matched is LightComponent && isEqOrNeq && attr == "ison")
                        {
                            entry.Kind = FastCondKind.LightIsOn;
                        }
                        else
                        {
                            entry.Kind = FastCondKind.SingleTargetComp;
                        }
                    }
                }
            }

            entries[i] = entry;
        }

        return entries;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ItemHasTagsFast(Item item, Identifier[] tags, bool isNotEquals)
    {
        if (isNotEquals)
        {
            for (int i = 0; i < tags.Length; i++)
            {
                if (item.HasTag(tags[i])) { return false; }
            }
            return true;
        }
        for (int i = 0; i < tags.Length; i++)
        {
            if (!item.HasTag(tags[i])) { return false; }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EvalFastActiveCond(Item item, ref FastActiveCond e)
    {
        switch (e.Kind)
        {
            case FastCondKind.PowerTransferOverload:
                return (((PowerTransfer)e.TargetComp!).Overload == e.BoolVal) != e.IsNotEquals;
            case FastCondKind.ItemConditionPercentage:
                return PropertyConditional.CompareFloat(item.ConditionPercentage, e.FloatVal, e.Op);
            case FastCondKind.PoweredVoltage:
                return PropertyConditional.CompareFloat(FastGetVoltageInline((Powered)e.TargetComp!), e.FloatVal, e.Op);
            case FastCondKind.DockingPortDocked:
                return (((DockingPort)e.TargetComp!).Docked == e.BoolVal) != e.IsNotEquals;
            case FastCondKind.PowerContainerRechargeRatio:
                return PropertyConditional.CompareFloat(((PowerContainer)e.TargetComp!).RechargeRatio, e.FloatVal, e.Op);
            case FastCondKind.PowerContainerCurrPower:
                return PropertyConditional.CompareFloat(PoweredCurrPowerConsumption((PowerContainer)e.TargetComp!), e.FloatVal, e.Op);
            case FastCondKind.ItemContainerNonBrokenCount:
                return PropertyConditional.CompareFloat(CountNonBrokenItemsFast((ItemContainer)e.TargetComp!), e.FloatVal, e.Op);
            case FastCondKind.ItemCondition:
                return PropertyConditional.CompareFloat(ItemCondition(item), e.FloatVal, e.Op);
            case FastCondKind.ContainedItemConditionPercentage:
            case FastCondKind.ContainedItemCondition:
            {
                bool pct = e.Kind == FastCondKind.ContainedItemConditionPercentage;
                int invCount = getOwnInventoriesCount!(item);
                for (int iv = 0; iv < invCount; iv++)
                {
                    ItemInventory inv = getOwnInventoryAt!(item, iv);
                    Inventory.ItemSlot[] slots = InventorySlots(inv);
                    for (int s = 0; s < slots.Length; s++)
                    {
                        List<Item> slotItems = ItemSlotItems(slots[s]);
                        int sc = slotItems.Count;
                        for (int k = 0; k < sc; k++)
                        {
                            Item ci = slotItems[k];
                            float val = pct ? ci.ConditionPercentage : ItemCondition(ci);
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
                return (((Controller)e.TargetComp!).State == e.BoolVal) != e.IsNotEquals;
            case FastCondKind.EngineCurrentVolume:
                return PropertyConditional.CompareFloat(((Engine)e.TargetComp!).CurrentVolume, e.FloatVal, e.Op);
            case FastCondKind.RepairableStressMult:
                return PropertyConditional.CompareFloat(RepairableStressMult((Repairable)e.TargetComp!), e.FloatVal, e.Op);
            case FastCondKind.ItemHasTag:
                return ItemHasTagsFast(item, e.Tags!, e.IsNotEquals);
            case FastCondKind.ContainedItemHasTag:
            {
                Identifier[] tags = e.Tags!;
                bool isNeq = e.IsNotEquals;
                int invCount = getOwnInventoriesCount!(item);
                for (int iv = 0; iv < invCount; iv++)
                {
                    ItemInventory inv = getOwnInventoryAt!(item, iv);
                    Inventory.ItemSlot[] slots = InventorySlots(inv);
                    for (int s = 0; s < slots.Length; s++)
                    {
                        List<Item> slotItems = ItemSlotItems(slots[s]);
                        int sc = slotItems.Count;
                        for (int k = 0; k < sc; k++)
                        {
                            Item ci = slotItems[k];
                            if (ci != null && ItemHasTagsFast(ci, tags, isNeq))
                            {
                                return true;
                            }
                        }
                    }
                }
                return false;
            }
            case FastCondKind.ContainerHasTag:
            {
                Item? cont = e.TargetGrandParent ? item.Container?.Container : item.Container;
                return cont != null && ItemHasTagsFast(cont, e.Tags!, e.IsNotEquals);
            }
            case FastCondKind.ContainerConditionPercentage:
            {
                Item? cont = e.TargetGrandParent ? item.Container?.Container : item.Container;
                return cont != null && PropertyConditional.CompareFloat(cont.ConditionPercentage, e.FloatVal, e.Op);
            }
            case FastCondKind.ContainerCondition:
            {
                Item? cont = e.TargetGrandParent ? item.Container?.Container : item.Container;
                return cont != null && PropertyConditional.CompareFloat(ItemCondition(cont), e.FloatVal, e.Op);
            }
            case FastCondKind.CompIsActive:
                return (CompIsActiveField(e.TargetComp!) == e.BoolVal) != e.IsNotEquals;
            case FastCondKind.LightIsOn:
                return (((LightComponent)e.TargetComp!).IsOn == e.BoolVal) != e.IsNotEquals;
            case FastCondKind.SingleTargetComp:
                return e.Cond.Matches(e.TargetComp!);
            case FastCondKind.TargetCompMissing:
                return false;
            default:
                return item.ConditionalMatches(e.Cond);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static UpdateSlot[] BuildUpdateSlots(Item item, List<ItemComponent> uComps)
    {
        int n = uComps.Count;
        var slots = new UpdateSlot[n];
        for (int i = 0; i < n; i++)
        {
            ItemComponent ic = uComps[i];
            CompKind k = CompKind.Other;
            Type icT = ic.GetType();
            if (icT == typeof(LightComponent)) { k = CompKind.Light; }
            else if (icT == typeof(Repairable)) { k = CompKind.Repairable; }
            else if (icT == typeof(Door)) { k = CompKind.Door; }
            else if (icT == typeof(Vent)) { k = CompKind.Vent; }
            else if (icT == typeof(PowerTransfer)) { k = CompKind.PowerTransfer; }
            else if (ReferenceEquals(icT, relayType)) { k = CompKind.Relay; }
            else if (icT == typeof(PowerContainer)) { k = CompKind.PowerContainer; }
            else if (ReferenceEquals(icT, motionSensorType)) { k = CompKind.MotionSensor; }
            else if (ReferenceEquals(icT, waterDetectorType)) { k = CompKind.WaterDetector; }
            else if (ReferenceEquals(icT, delayType)) { k = CompKind.Delay; }
            else if (boolOpType != null && boolOpType.IsAssignableFrom(icT)) { k = CompKind.BoolOp; }
            else if (icT == typeof(Pump)) { k = CompKind.Pump; }
            else if (ReferenceEquals(icT, memoryCompType)) { k = CompKind.Memory; }
            else if (icT == typeof(Powered)) { k = CompKind.PoweredExact; }
            else if (icT == typeof(ItemContainer)) { k = CompKind.ItemContainer; }
            else if (icT == typeof(Wearable)) { k = CompKind.Wearable; }
            else if (ReferenceEquals(icT, equalsCompType)) { k = CompKind.Equals; }
            else if (ReferenceEquals(icT, greaterCompType)) { k = CompKind.Greater; }
            else if (ReferenceEquals(icT, meleeWeaponType)) { k = CompKind.MeleeWeapon; }
            else if (icT == typeof(Turret)) { k = CompKind.Turret; }
            else if (icT == typeof(Controller)) { k = CompKind.Controller; }
            else if (icT == typeof(ItemLabel)) { k = CompKind.ItemLabel; }
            else if (icT == typeof(Planter)) { k = CompKind.Planter; }
            else if (ReferenceEquals(icT, buttonTerminalType)) { k = CompKind.ButtonTerminal; }

            var seDict = CompStatusEffectLists(ic);
            byte sFlags = 0;
            if (seDict != null)
            {
                if (seDict.ContainsKey(ActionType.OnActive)) { sFlags |= SlotFlagHasOnActiveSE; }
                if (seDict.ContainsKey(ActionType.OnUse)) { sFlags |= SlotFlagHasOnUseSE; }
            }

            List<PropertyConditional>? actConds = ic.IsActiveConditionals;
            FastActiveCond[]? fastConds = null;
            if (actConds != null)
            {
                fastConds = BuildActiveCondEntries(item, actConds);
                sFlags |= SlotFlagHasActiveConds;
                if (ic.IsActiveConditionalComparison == PropertyConditional.LogicalOperatorType.And)
                {
                    sFlags |= SlotFlagActiveCondIsAnd;
                }
            }

#if CLIENT
            ComponentSleepAndMotionSensorOpt.OnActiveSoundMeta? onActiveSoundMeta = null;
            if (ic.HasSounds)
            {
                sFlags |= SlotFlagHasSounds;
                bool[]? hasSndArr = ic.HasSoundsOfType;
                if (hasSndArr != null)
                {
                    if ((uint)(int)ActionType.Always < (uint)hasSndArr.Length && hasSndArr[(int)ActionType.Always])
                    {
                        sFlags |= SlotFlagHasAlwaysSound;
                    }
                    if ((uint)(int)ActionType.OnActive < (uint)hasSndArr.Length && hasSndArr[(int)ActionType.OnActive])
                    {
                        sFlags |= SlotFlagHasOnActiveSound;
                        onActiveSoundMeta = ComponentSleepAndMotionSensorOpt.GetOrCreateOnActiveSoundMeta(ic);
                    }
                    if (((uint)(int)ActionType.OnUse < (uint)hasSndArr.Length && hasSndArr[(int)ActionType.OnUse]) ||
                        ((uint)(int)ActionType.OnSecondaryUse < (uint)hasSndArr.Length && hasSndArr[(int)ActionType.OnSecondaryUse]))
                    {
                        sFlags |= SlotFlagHasOnUseOrSecSound;
                    }
                }
            }
#endif

            slots[i] = new UpdateSlot
            {
                Comp = ic,
                Kind = k,
                Flags = sFlags,
                ActiveConds = fastConds,
#if CLIENT
                OnActiveSoundMeta = onActiveSoundMeta,
#endif
            };
        }
        return slots;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateDoorUltraFast(Door door, Item item, ItemUltraMeta meta, float deltaTime)
    {
        if (DoorIsBroken(door) || door.PredictedState != null) { return false; }

        Gap? gap = DoorLinkedGap(door);
        PhysicsBody? body = door.Body;
        if (gap == null || body == null) { return false; }

        bool isOpen = DoorIsOpen(door);
        if ((door.IsStuck || door.IsJammed) && isOpen) { return false; }

        float openState = DoorOpenState(door);
        float lastOpenState = DoorLastOpenState(door);
        bool steadyOpen = isOpen && openState >= 1.0f && lastOpenState >= 1.0f && door.OpeningSpeed >= 0.0f;
        bool steadyClosed = !isOpen && openState <= 0.0f && lastOpenState <= 0.0f && door.ClosingSpeed >= 0.0f;
        if (!steadyOpen && !steadyClosed) { return false; }

        float targetOpen = steadyOpen ? 1.0f : 0.0f;
        if (gap.Open != targetOpen) { return false; }

        bool targetBodyEnabled = door.Impassable || openState < 1.0f;
        if (body.Enabled != targetBodyEnabled) { return false; }

        Fixture? outsideFixture = door.OutsideSubmarineFixture;
        if (outsideFixture != null)
        {
            Category expectedCat = targetBodyEnabled ? SubmarineBody.CollidesWith : Category.None;
            if (outsideFixture.CollidesWith != expectedCat) { return false; }
        }

#if CLIENT
        if (DoorShakeTimer(door) > 0.0f || DoorShakePos(door) != Vector2.Zero) { return false; }
        float lastCh = DoorLastConvexHullState(door);
        if (steadyOpen ? lastCh < 1.0f : lastCh > 0.0f) { return false; }
#endif

        ref float toggleCd = ref DoorToggleCooldown(door);
        if (toggleCd > 0.0f) { toggleCd -= deltaTime; }
        ref float dmgSndCd = ref DoorDamageSoundCooldown(door);
        if (dmgSndCd > 0.0f) { dmgSndCd -= deltaTime; }

        SendSignalCached(item, meta.StateOutConn, isOpen ? "1" : "0");
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeLightInventoryVisibility(Item item, out Character? ownerChar, out bool isVisibleInInventory)
    {
        Inventory? parentInv = ItemParentInventory(item);
        if (parentInv == null)
        {
            ownerChar = null;
            isVisibleInInventory = true;
            return;
        }
        if (parentInv.Owner is Character directOwner)
        {
            ownerChar = directOwner;
            isVisibleInInventory = false;
            return;
        }
        Item? rootCont = item.RootContainer;
        ownerChar = rootCont?.ParentInventory?.Owner as Character;
        if (ownerChar != null)
        {
            Holdable? rootHold = rootCont!.GetComponent<Holdable>();
            if (rootHold == null || !rootHold.IsActive)
            {
                isVisibleInInventory = false;
                return;
            }
        }
        Inventory? curInv = parentInv;
        while (curInv != null)
        {
            if (curInv is ItemInventory itemInv && itemInv.Container.HideItems)
            {
                isVisibleInInventory = false;
                return;
            }
            curInv = curInv.Owner is Item ownerItem ? ItemParentInventory(ownerItem) : null;
        }
        isVisibleInInventory = true;
    }

#if CLIENT
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetLightOffCached(LightComponent lc, LightSource? light, ItemUltraMeta meta)
    {
        if (light == null) { return; }
        if (light.Enabled) { light.Enabled = false; }
        ref float lcm = ref LightColorMultiplier(lc);
        if (lcm != 0.0f) { lcm = 0.0f; }
        if (ReferenceEquals(meta.CachedLightOwner, lc))
        {
            meta.LastAppliedLightEnabled = false;
            meta.LastAppliedBrightness = 0.0f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateLightTransformCached(LightComponent lc, LightSource light, Turret? turret, Item item, ItemUltraMeta meta)
    {
        if (meta.CachedLightOwner == null) { meta.CachedLightOwner = lc; }
        if (!ReferenceEquals(meta.CachedLightOwner, lc))
        {
            CallLightSetTransform(lc);
            return;
        }

        PhysicsBody? effectiveBody = lc.ParentBody ?? (turret == null ? item.body : null);
        if (effectiveBody != null)
        {
            float bDrawRot = effectiveBody.DrawRotation;
            float bDir = effectiveBody.Dir;
            bool bEnabled = effectiveBody.Enabled;
            Vector2 lOffset = lc.LightOffset;
            float scale = item.Scale;

            bool unchanged = meta.LightTransformInitialized &&
                ReferenceEquals(meta.LastLightParentBody, effectiveBody) &&
                ReferenceEquals(light.ParentBody, effectiveBody) &&
                meta.LastLightBodyDrawRot == bDrawRot &&
                meta.LastLightBodyDir == bDir &&
                meta.LastLightBodyEnabled == bEnabled &&
                meta.LastLightOffset == lOffset &&
                meta.LastLightScale == scale &&
                (lOffset == Vector2.Zero || (meta.LastLightItemRot == item.RotationRad && meta.LastLightFlippedX == item.FlippedX && meta.LastLightFlippedY == item.FlippedY)) &&
                (bEnabled || meta.LastLightSpriteEffects == item.SpriteEffects);

            if (!unchanged)
            {
                CallLightSetTransform(lc);
                meta.LightTransformInitialized = true;
                meta.LastLightParentBody = effectiveBody;
                meta.LastLightBodyDrawRot = bDrawRot;
                meta.LastLightBodyDir = bDir;
                meta.LastLightBodyEnabled = bEnabled;
                meta.LastLightOffset = lOffset;
                meta.LastLightScale = scale;
                meta.LastLightItemRot = item.RotationRad;
                meta.LastLightFlippedX = item.FlippedX;
                meta.LastLightFlippedY = item.FlippedY;
                meta.LastLightSpriteEffects = item.SpriteEffects;
            }
            return;
        }

        Vector2 barrelPos = turret != null ? turret.TransformedBarrelPos : Vector2.Zero;
        if (!meta.LightTransformInitialized ||
            meta.LastLightParentBody != null ||
            light.ParentBody != null ||
            meta.LastLightItemPos != item.Position ||
            meta.LastLightItemRot != item.RotationRad ||
            meta.LastLightRot != lc.Rotation ||
            meta.LastLightScale != item.Scale ||
            meta.LastLightSpriteEffects != item.SpriteEffects ||
            meta.LastLightOffset != lc.LightOffset ||
            meta.LastLightFlippedX != item.FlippedX ||
            meta.LastLightFlippedY != item.FlippedY ||
            (turret != null && meta.LastLightTurretBarrelPos != barrelPos))
        {
            CallLightSetTransform(lc);
            meta.LightTransformInitialized = true;
            meta.LastLightParentBody = null;
            meta.LastLightItemPos = item.Position;
            meta.LastLightItemRot = item.RotationRad;
            meta.LastLightRot = lc.Rotation;
            meta.LastLightScale = item.Scale;
            meta.LastLightSpriteEffects = item.SpriteEffects;
            meta.LastLightOffset = lc.LightOffset;
            meta.LastLightFlippedX = item.FlippedX;
            meta.LastLightFlippedY = item.FlippedY;
            meta.LastLightTurretBarrelPos = barrelPos;
        }
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateLightAiTarget(LightComponent lc, Item item, float brightness)
    {
        AITarget? aiTarget = EntityAiTarget(item);
        if (aiTarget == null) { return; }
        if (aiTarget.MaxSightRange <= 0.0f) { aiTarget.MaxSightRange = lc.Range * 5.0f; }
        float desiredSight = aiTarget.MaxSightRange * brightness;
        if (desiredSight > aiTarget.SightRange)
        {
            aiTarget.SightRange = desiredSight;
        }
        else if (aiTarget.SightRange > 0.0f && !aiTarget.NeedsUpdate && !aiTarget.Static && aiTarget.FadeOutTime > 0.0f)
        {
            aiTarget.SightRange = aiTarget.SightRange;
        }
    }

#if CLIENT
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyLightOnStateCached(LightComponent lc, LightSource light, Item item, ItemUltraMeta meta, float brightness)
    {
        if (ReferenceEquals(meta.CachedLightOwner, lc))
        {
            bool targetEnabled = !item.IsHidden;
            Color lcol = lc.LightColor;
            if (meta.LastAppliedLightEnabled != targetEnabled ||
                light.Enabled != targetEnabled ||
                meta.LastAppliedBrightness != brightness ||
                LightColorMultiplier(lc) != brightness ||
                meta.LastAppliedLightColor != lcol)
            {
                CallLightSetState(lc, true, brightness);
                meta.LastAppliedLightEnabled = targetEnabled;
                meta.LastAppliedBrightness = brightness;
                meta.LastAppliedLightColor = lcol;
            }
        }
        else
        {
            CallLightSetState(lc, true, brightness);
        }
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateLightUltraFast(LightComponent lc, bool hasOnActiveSE, Item item, ItemUltraMeta meta, float deltaTime)
    {
        if (lc.TemporaryFlickerTimer > 0.0f) { return false; }

        Turret? turret = LightTurret(lc);
#if CLIENT
        if (turret != null && !lc.Identifier.IsEmpty)
        {
            return false;
        }
#endif

        float powerCons = PoweredPowerConsumption(lc);
        float minVoltage = PoweredMinVoltage(lc);
        float voltage = FastGetVoltageInline(lc);

#if CLIENT
        RoundSound? powerOnSnd = PoweredPowerOnSound(lc);
        if (powerOnSnd != null && (PoweredCurrPowerConsumption(lc) > 0.0f || powerCons > 0.0f))
        {
            bool played = PoweredPowerOnSoundPlayed(lc);
            if ((voltage > minVoltage && !played) || (voltage < 0.1f && played))
            {
                return false;
            }
        }
#endif

        ref float brightness = ref LightBrightness(lc);
        bool steadyPowered = powerCons <= 0.0f || (voltage >= minVoltage && voltage >= 0.0f);

#if CLIENT
        if (hasRadioSelfOnLight && !steadyPowered && voltage > 0.1f)
        {
            return false;
        }
#endif

        if (!hasOnActiveSE && steadyPowered && brightness == 1.0f &&
            (powerCons <= 0.0f || voltage >= 1.0f) &&
            ItemParentInventory(item) == null && lc.ParentBody == null && item.body == null)
        {
            UpdateLightAiTarget(lc, item, 1.0f);
#if CLIENT
            LightSource? steadyLight = lc.Light;
            if (steadyLight != null)
            {
                if (!ReferenceEquals(steadyLight.ParentSub, item.Submarine))
                {
                    steadyLight.ParentSub = item.Submarine;
                }
                UpdateLightTransformCached(lc, steadyLight, turret, item, meta);
                ApplyLightOnStateCached(lc, steadyLight, item, meta, 1.0f);
            }
#endif
            return true;
        }

        UpdateLightAiTarget(lc, item, brightness);

        if (hasOnActiveSE)
        {
            if ((PoweredCurrPowerConsumption(lc) <= 0.0f && powerCons <= 0.0f) || voltage > minVoltage)
            {
                ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(lc, ActionType.OnActive, deltaTime);
            }
            if (!CompIsActiveField(lc)) { return true; }
            powerCons = PoweredPowerConsumption(lc);
            minVoltage = PoweredMinVoltage(lc);
            voltage = FastGetVoltageInline(lc);
            steadyPowered = powerCons <= 0.0f || (voltage >= minVoltage && voltage >= 0.0f);
        }

#if CLIENT
        LightSource? light = lc.Light;
        if (light != null && !ReferenceEquals(light.ParentSub, item.Submarine))
        {
            light.ParentSub = item.Submarine;
        }
#endif

        ComputeLightInventoryVisibility(item, out Character? ownerChar, out bool isVisibleInInventory);
        if ((item.Container != null && !isVisibleInInventory && ownerChar == null) ||
            (ownerChar != null && ownerChar.InvisibleTimer > 0.0f))
        {
            brightness = 0.0f;
#if CLIENT
            SetLightOffCached(lc, light, meta);
#endif
            return true;
        }

#if CLIENT
        if (light != null)
        {
            UpdateLightTransformCached(lc, light, turret, item, meta);
        }
#endif

        PhysicsBody? body = lc.ParentBody ?? item.body;
        if ((body == null || !body.Enabled) && !isVisibleInInventory)
        {
            brightness = 0.0f;
#if CLIENT
            SetLightOffCached(lc, light, meta);
#endif
            return true;
        }

        bool steadyDark = !steadyPowered && voltage <= 0.0f && brightness == 0.0f;
        if (steadyPowered)
        {
            float target = powerCons <= 0.0f ? 1.0f : (voltage > 1.0f ? 1.0f : voltage);
            if (brightness != target)
            {
                brightness = MathHelper.Lerp(brightness, target, 0.1f);
            }
        }
        else if (!steadyDark)
        {
            if (Rand.Range(0.0f, 1.0f) < 0.05f && voltage < Rand.Range(0.0f, minVoltage))
            {
#if CLIENT
                if (voltage > 0.1f)
                {
                    SoundPlayer.PlaySound(lc.ZapSoundTag, item.WorldPosition, hullGuess: item.CurrentHull);
                }
#endif
                brightness = 0.0f;
            }
            else
            {
                float target = voltage > 1.0f ? 1.0f : voltage;
                brightness = MathHelper.Lerp(brightness, target, 0.1f);
            }
        }

#if CLIENT
        if (light != null)
        {
            ApplyLightOnStateCached(lc, light, item, meta, brightness);
        }
#endif

        return true;
    }

    private static bool TryUpdateRepairableUltraFast(Repairable rep, Item item, ItemUltraMeta meta, float deltaTime)
    {
        if (rep.CurrentFixer != null || RepairableIsTinkering(rep)) { return false; }

#if CLIENT
        if (!item.IsHidden)
        {
            if (rep.FakeBrokenTimer > 0.0f) { return false; }
            if (item.FakeBroken) { item.FakeBroken = false; }
            if (!GameMain.IsMultiplayer && RepairableReqAction(rep) != Repairable.FixActions.None) { return false; }

            List<ParticleEmitter> emitters = RepairableEmitters(rep);
            int emitterCount = emitters.Count;
            if (emitterCount > 0)
            {
                List<Vector2> ranges = RepairableEmitterRanges(rep);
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

            ref SoundChannel? repSnd = ref RepairableSoundChannel(rep);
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
            bool wired = IsConnectionWired(condConn);
            if (wired || ShouldUpdateUnwiredSignal(item))
            {
                int cond = (int)(ItemCondition(item) / (item.MaxCondition / item.MaxRepairConditionMultiplier) * 100f);
                ref int prevSent = ref RepairablePrevSentCond(rep);
                ref string? condSig = ref RepairableCondSignal(rep);
                if (prevSent != cond || condSig == null)
                {
                    prevSent = cond;
                    condSig = cond.ToString();
                }
                if (wired)
                {
                    SendSignalDirectFast(item, MakeSignal(condSig, 0, null, item, 0.0f, 1.0f), condConn);
                }
                else
                {
                    if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
                    ConnLastSent(condConn) = MakeSignal(condSig, 0, null, item, 0.0f, 1.0f);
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
            ref float mult = ref RepairableStressMult(rep);
            for (int i = 0; i < stressComps.Length; i++)
            {
                if (getStress(stressComps[i]) >= threshold) { mult = Math.Min(mult + inc, maxMult); }
                else { mult = Math.Max(mult - dec, 1.0f); }
            }
        }

        ref float forceTimer = ref RepairableForceDetTimer(rep);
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
        else if (Level.IsLoadedFriendlyOutpost)
        {
            return true;
        }

        ref int detCounter = ref RepairableUpdateDetCounter(rep);
        detCounter++;
        if (detCounter >= 10)
        {
            detCounter = 0;
            if (ItemCondition(item) > 0.0f)
            {
#if CLIENT
                if (forceTimer <= 0.0f &&
                    GameMain.NetworkMember is { IsClient: true } &&
                    RepairableDetTimer(rep) > 0.0f)
                {
                    return true;
                }
#endif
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
                    CallRepairableUpdateDeterioration(rep, deltaTime * 10.0f);
                }
            }
        }

        return true;
    }

    private static void UpdateVentUltraFast(Vent vent, bool hasOnActiveSE, Item item, ItemUltraMeta meta, float deltaTime)
    {
        vent.OxygenFlowBlockedTime -= deltaTime;

        Hull? hull = item.CurrentHull;
        if (hull == null || ItemInWater(item)) { return; }

        if (!VentHasAutoLinked(vent) && !string.IsNullOrEmpty(vent.LinkWithOtherVentsIdOrTag))
        {
            CallVentLinkToVents(vent);
        }

        ref float oxygenFlow = ref VentOxygenFlow(vent);
        ref float oxygenFlowFromOthers = ref VentOxygenFlowFromOthers(vent);

        float totalFlowBefore = vent.OxygenFlowBlockedTime > 0f ? 0f : oxygenFlow + oxygenFlowFromOthers;
        if (totalFlowBefore > 0.0f && hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(vent, ActionType.OnActive, deltaTime);
        }

        oxygenFlowFromOthers = 0.0f;

        List<MapEntity> linked = item.linkedTo;
        if (linked.Count > 0)
        {
            int ver = MapEntityListVersion(linked);
            if (meta.LinkedListVersion != ver)
            {
                int vCount = 0;
                int lCount = linked.Count;
                for (int i = 0; i < lCount; i++)
                {
                    if (linked[i] is Item li && li.GetComponent<Vent>() != null) { vCount++; }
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
                        if (linked[i] is Item li && li.GetComponent<Vent>() is Vent lv) { arr[idx++] = lv; }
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
                    if (linkedHull.Oxygen > fixedCons * deltaTime) { oxygenDelta = fixedCons; }
                }
                else if (shouldFlowToHull)
                {
                    if (linkedHull.OxygenPercentage > hull.OxygenPercentage) { oxygenDelta = linkedHull.Oxygen; }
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
        ref float smoothed = ref VentSmoothedFlow(vent);
        ref double lastTime = ref VentLastOxygenFlowTime(vent);

        if (totalFlow > 0.0f)
        {
            smoothed = totalFlow;
            lastTime = Timing.TotalTime;
        }
        else if (Timing.TotalTime > lastTime + 1.0)
        {
            if (smoothed > 1.0f) { smoothed = MathHelper.Lerp(smoothed, 0.0f, deltaTime * 10.0f); }
            else { smoothed = Math.Max(smoothed - deltaTime, 0.0f); }
        }

        if (vent.ShouldOxygenFlowToHull && totalFlow != 0.0f)
        {
            hull.Oxygen += totalFlow * deltaTime;
        }

        if (oxygenFlow > 0.0f)
        {
            oxygenFlow = Math.Max(oxygenFlow - deltaTime * 1000.0f, 0.0f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RefreshPtConnectionsIfDirty(PowerTransfer pt, Item item, ItemUltraMeta meta)
    {
        int curEpoch = ComponentSleepAndMotionSensorOpt.PtDirtyEpoch;
        if (meta.PtCleanEpoch == curEpoch) { return; }

        List<Connection>? conns = item.Connections;
        if (conns == null) { meta.PtCleanEpoch = curEpoch; return; }

        Dictionary<Connection, bool> dirtyDict = PtConnDirty(pt);
        bool needsRefresh = dirtyDict.Count != conns.Count;
        if (!needsRefresh)
        {
            foreach (bool isDirty in dirtyDict.Values)
            {
                if (isDirty) { needsRefresh = true; break; }
            }
        }
        if (needsRefresh)
        {
            CallPtRefreshConnections(pt);
        }
        meta.PtCleanEpoch = curEpoch;
    }

    private static void UpdatePowerTransferUltraFast(PowerTransfer pt, bool hasOnActiveSE, Item item, ItemUltraMeta meta, float deltaTime)
    {
        RefreshPtConnectionsIfDirty(pt, item, meta);

        ref float extraLoad = ref PtExtraLoad(pt);
        if (extraLoad != 0.0f && Timing.TotalTime > PtExtraLoadSetTime(pt) + 1.0)
        {
            if (extraLoad > 0.0f) { extraLoad = Math.Max(extraLoad - 1000.0f * deltaTime, 0.0f); }
            else { extraLoad = Math.Min(extraLoad + 1000.0f * deltaTime, 0.0f); }
        }

        if (!pt.CanTransfer) { return; }

        ref bool isBroken = ref PtIsBroken(pt);
        if (isBroken)
        {
            pt.SetAllConnectionsDirty();
            isBroken = false;
        }

        if (hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(pt, ActionType.OnActive, deltaTime);
        }

        Connection? pwrConn = meta.PowerValOutConn;
        Connection? loadConn = meta.LoadValOutConn;
        bool pwrWired = pwrConn != null && IsConnectionWired(pwrConn);
        bool loadWired = loadConn != null && IsConnectionWired(loadConn);
        bool uiSelected = ShouldUpdateUnwiredSignal(item);

        if (pwrWired || loadWired || uiSelected)
        {
            float powerReadingOut = 0.0f;
            float loadReadingOut = extraLoad;
            float pLoad = PtPowerLoad(pt);
            if (pLoad < 0.0f)
            {
                powerReadingOut = -pLoad;
                loadReadingOut = 0.0f;
            }
            List<Connection> pOuts = PoweredPowerOuts(pt);
            Connection? pOut = pOuts.Count > 0 ? pOuts[0] : null;
            if (pOut != null && pOut.Grid != null)
            {
                powerReadingOut = pOut.Grid.Power;
                loadReadingOut = pOut.Grid.Load;
            }

            if (pwrConn != null && (pwrWired || uiSelected))
            {
                int roundedPwr = (int)Math.Round(powerReadingOut);
                ref int prevPwr = ref PtPrevSentPower(pt);
                ref string? pwrSig = ref PtPowerSignal(pt);
                if (prevPwr != roundedPwr || pwrSig == null)
                {
                    prevPwr = roundedPwr;
                    pwrSig = roundedPwr.ToString();
                }
                if (pwrWired) { SendSignalDirectFast(item, MakeSignal(pwrSig, 0, null, item, 0.0f, 1.0f), pwrConn); }
                else
                {
                    if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
                    ConnLastSent(pwrConn) = MakeSignal(pwrSig, 0, null, item, 0.0f, 1.0f);
                }
            }

            if (loadConn != null && (loadWired || uiSelected))
            {
                int roundedLoad = (int)Math.Round(loadReadingOut);
                ref int prevLoad = ref PtPrevSentLoad(pt);
                ref string? loadSig = ref PtLoadSignal(pt);
                if (prevLoad != roundedLoad || loadSig == null)
                {
                    prevLoad = roundedLoad;
                    loadSig = roundedLoad.ToString();
                }
                if (loadWired) { SendSignalDirectFast(item, MakeSignal(loadSig, 0, null, item, 0.0f, 1.0f), loadConn); }
                else
                {
                    if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
                    ConnLastSent(loadConn) = MakeSignal(loadSig, 0, null, item, 0.0f, 1.0f);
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
            bool overload = FastGetVoltageInline(pt) > maxOverVoltage && GameMain.GameSession is not { RoundDuration: < 5 };
            pt.Overload = overload;
            if (overload && GameMain.NetworkMember is not { IsClient: true })
            {
                CallPtUpdateOvervoltage(pt, deltaTime);
            }
        }
    }

    private static void UpdateRelayUltraFast(PowerTransfer relay, bool hasOnActiveSE, Item item, ItemUltraMeta meta, float deltaTime)
    {
        RefreshPtConnectionsIfDirty(relay, item, meta);

        bool isOn = relayGetIsOn!(relay);
        SendSignalCached(item, meta.StateOutConn, isOn ? "1" : "0");

        Connection? pwrConn = meta.PowerValOutConn;
        if (pwrConn != null)
        {
            if (IsConnectionWired(pwrConn) || ShouldUpdateUnwiredSignal(item))
            {
                int roundedPwr = (int)Math.Round(-PtPowerLoad(relay));
                SendIntSignalCached(item, pwrConn, roundedPwr, ref meta.PrevRelayPowerInt, ref meta.PrevRelayPowerStr);
            }
            else if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
        }

        Connection? loadConn = meta.LoadValOutConn;
        if (loadConn != null)
        {
            if (IsConnectionWired(loadConn) || ShouldUpdateUnwiredSignal(item))
            {
                List<Connection> pOuts = PoweredPowerOuts(relay);
                Connection? pOut = pOuts.Count > 0 ? pOuts[0] : null;
                float dispLoad = (pOut != null && pOut.Grid != null) ? pOut.Grid.Load : 0.0f;
                int roundedLoad = (int)Math.Round(dispLoad);
                SendIntSignalCached(item, loadConn, roundedLoad, ref meta.PrevRelayLoadInt, ref meta.PrevRelayLoadStr);
            }
            else if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
        }

        ref bool isBroken = ref PtIsBroken(relay);
        if (isBroken)
        {
            relay.SetAllConnectionsDirty();
            isBroken = false;
        }

        if (hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(relay, ActionType.OnActive, deltaTime);
        }

        if (relay.CanBeOverloaded && item.Repairables.Count > 0 && FastGetVoltageInline(relay) > relay.OverloadVoltage)
        {
            item.Condition = 0.0f;
        }
    }

    private static void UpdatePowerContainerUltraFast(PowerContainer pc, bool hasOnActiveSE, Item item, ItemUltraMeta meta, float deltaTime)
    {
        float charge = PcCharge(pc);
        ref float adjustedCap = ref PcAdjustedCap(pc);
        ref float lastSentCharge = ref PcLastSentCharge(pc);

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

        if (item.Connections == null) { return; }

        adjustedCap = pc.GetCapacity();
        PcIsRunning(pc) = true;

        if (charge > 0.0f && hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(pc, ActionType.OnActive, deltaTime);
        }

        if (meta.PowerValOutConn != null)
        {
            if (IsConnectionWired(meta.PowerValOutConn) || ShouldUpdateUnwiredSignal(item))
            {
                SendIntSignalCached(item, meta.PowerValOutConn, (int)Math.Round(pc.CurrPowerOutput), ref meta.PrevPcPower, ref meta.PrevPcPowerStr);
            }
            else if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
        }

        if (meta.LoadValOutConn != null)
        {
            if (IsConnectionWired(meta.LoadValOutConn) || ShouldUpdateUnwiredSignal(item))
            {
                List<Connection> pOuts = PoweredPowerOuts(pc);
                Connection? pOut = pOuts.Count > 0 ? pOuts[0] : null;
                float loadReading = (pOut != null && pOut.Grid != null) ? pOut.Grid.Load : 0.0f;
                SendIntSignalCached(item, meta.LoadValOutConn, (int)Math.Round(loadReading), ref meta.PrevPcLoad, ref meta.PrevPcLoadStr);
            }
            else if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
        }

        if (meta.ChargeConn != null)
        {
            if (IsConnectionWired(meta.ChargeConn) || ShouldUpdateUnwiredSignal(item))
            {
                SendIntSignalCached(item, meta.ChargeConn, (int)Math.Round(charge), ref meta.PrevPcCharge, ref meta.PrevPcChargeStr);
            }
            else if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
        }

        if (meta.ChargePctConn != null)
        {
            if (IsConnectionWired(meta.ChargePctConn) || ShouldUpdateUnwiredSignal(item))
            {
                SendIntSignalCached(item, meta.ChargePctConn, (int)Math.Round(charge / adjustedCap * 100.0f), ref meta.PrevPcChargePct, ref meta.PrevPcChargePctStr);
            }
            else if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
        }

        if (meta.ChargeRateConn != null)
        {
            if (IsConnectionWired(meta.ChargeRateConn) || ShouldUpdateUnwiredSignal(item))
            {
                SendIntSignalCached(item, meta.ChargeRateConn, (int)Math.Round(PcRechargeSpeed(pc) / PcMaxRechargeSpeed(pc) * 100.0f), ref meta.PrevPcChargeRate, ref meta.PrevPcChargeRateStr);
            }
            else if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdatePumpUltraFast(Pump pump, Item item, float deltaTime)
    {
        Hull? hull = item.CurrentHull;
        float? targetLevel = pump.TargetLevel;
        if (hull == null)
        {
            PumpSpeedLockTimer(pump) -= deltaTime;
            PumpIsActiveLockTimer(pump) -= deltaTime;
            PumpCurrFlow(pump) = 0.0f;
            if (targetLevel.HasValue)
            {
                PumpFlowPercentage(pump) = 0.0f;
            }
            return true;
        }

        float nextFlow = PumpFlowPercentage(pump);
        if (targetLevel.HasValue)
        {
            if (hull.linkedTo.Count > 0) { return false; }
            float rawFlow = (targetLevel.Value - HullWaterVolume(hull) / hull.Volume * 100.0f) * 10.0f;
            if (MathUtils.IsValid(rawFlow))
            {
                nextFlow = MathF.Round(MathHelper.Clamp(rawFlow, -100.0f, 100.0f));
            }
        }

        if (CompIsActiveField(pump) && !PumpDisabled(pump) &&
            (nextFlow > 0.0f || (nextFlow < 0.0f && HullWaterVolume(hull) > 0.0f)))
        {
            return false;
        }

        PumpSpeedLockTimer(pump) -= deltaTime;
        PumpIsActiveLockTimer(pump) -= deltaTime;
        PumpCurrFlow(pump) = 0.0f;
        if (targetLevel.HasValue)
        {
            PumpFlowPercentage(pump) = nextFlow;
        }

#if SERVER
        ref float netTimer = ref PumpNetworkUpdateTimer(pump);
        netTimer -= deltaTime;
        if (netTimer <= 0.0f)
        {
            item.CreateServerEvent(pump);
            netTimer = 5.0f;
        }
#endif
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateMeleeWeaponUltraFast(Holdable mw, bool hasOnActiveSE, Item item, float deltaTime)
    {
        if (meleePreCheckFast == null) { return false; }
        PhysicsBody? body = item.body;
        if (body == null) { return false; }

        bool bodyEnabled = body.Enabled;
        Character? picker = bodyEnabled ? PickablePicker(mw) : null;
        bool isHeld = false;
        if (picker != null)
        {
            CharacterInventory? inv = picker.Inventory;
            if (inv != null)
            {
                isHeld = ReferenceEquals(inv.GetItemInLimbSlot(InvSlotType.RightHand), item) ||
                         ReferenceEquals(inv.GetItemInLimbSlot(InvSlotType.LeftHand), item);
            }
        }
        bool isAimKey = picker != null && isHeld && picker.IsKeyDown(InputType.Aim);

        int status = meleePreCheckFast(mw, deltaTime, bodyEnabled, isHeld, isAimKey);
        if (status == 0) { return false; }
        if (status == 1)
        {
            if (bodyEnabled && !isHeld)
            {
                mw.IsActive = false;
            }
            return true;
        }

        if (hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(mw, ActionType.OnActive, deltaTime, picker);
        }

        if (body.Dir != picker!.AnimController.Dir)
        {
            item.FlipX(relativeToSub: false);
        }

        ref float equipRotTimer = ref HoldableEquipRotationTimer(mw);
        equipRotTimer += deltaTime;
        float equipRotRad = HoldableEquipRotationRad(mw);
        float rotationOffset = MathUtils.NearlyEqual(equipRotRad, 0.0f)
            ? 0.0f
            : MathHelper.Lerp(equipRotRad, 0.0f, MathHelper.Clamp(equipRotTimer / mw.EquipRotationDuration, 0.0f, 1.0f));

        picker.AnimController.HoldItem(
            deltaTime,
            item,
            HoldableHandlePos(mw),
            itemPos: HoldableHoldPos(mw),
            aim: false,
            HoldableHoldAngle(mw),
            rotationOffset);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateTurretUltraFast(Turret turret, bool hasOnActiveSE, Item item, ItemUltraMeta meta, float deltaTime, Camera cam)
    {
        if (turretGetChargingState == null || turretSetChargingState == null) { return false; }
        if (turret.User != null || turret.AutoOperate) { return false; }
        if (TurretTryingToCharge(turret) || TurretCurrentChargeTime(turret) > 0.0f) { return false; }
        if (turret.SingleChargedShot && TurretReload(turret) > 0.0f) { return false; }
        if (TurretRecvPosPrev(turret) || TurretRecvPos(turret)) { return false; }
        if (TurretActiveProjectiles(turret).Count > 0) { return false; }
        if (TurretAngularVelocity(turret) != 0.0f) { return false; }

        float minRot = TurretMinRotation(turret);
        float maxRot = TurretMaxRotation(turret);
        float barrelRot = turret.BarrelRotation;
        bool fixedRot = MathUtils.NearlyEqual(minRot, maxRot);
        if (!fixedRot)
        {
            float mid = (minRot + maxRot) * 0.5f;
            float maxDist = (maxRot - minRot) * 0.5f;
            float targetRot = TurretTargetRotation(turret);
            if (Math.Abs(MathHelper.WrapAngle(targetRot - mid)) > maxDist) { return false; }
            if (MathHelper.WrapAngle(targetRot - barrelRot) != 0.0f) { return false; }
            if (Math.Abs(MathHelper.WrapAngle(barrelRot - mid)) > maxDist) { return false; }
        }

#if CLIENT
        if (TurretMoveSoundChannel(turret) != null || TurretChargeSoundChannel(turret) != null) { return false; }
        if (turretGetChargingState(turret) != 0) { return false; }
        if (ReferenceEquals(Character.Controlled?.SelectedItem, item)) { return false; }
#endif

        TurretCam(turret) = cam;

        ref float reload = ref TurretReload(turret);
        if (reload > 0.0f) { reload -= deltaTime; }

        if (!MathUtils.NearlyEqual(item.Rotation, TurretPrevBaseRot(turret)) ||
            !MathUtils.NearlyEqual(item.Scale, TurretPrevScale(turret)))
        {
            CallTurretUpdateTransformedBarrelPos(turret);
        }

        ref float resetUser = ref TurretResetUserTimer(turret);
        resetUser -= deltaTime;
        ref float resetActive = ref TurretResetActiveUserTimer(turret);
        resetActive -= deltaTime;
        if (resetActive <= 0.0f)
        {
            TurretHasBeenActivelyUsed(turret) = false;
        }

        if (hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(turret, ActionType.OnActive, deltaTime);
        }

        int deg = (int)MathHelper.ToDegrees(turret.BarrelRotation);
        if (meta.PrevTurretDeg != deg)
        {
            meta.PrevTurretDeg = deg;
            meta.PrevTurretDegStr = deg.ToString(CultureInfo.InvariantCulture);
        }
        SendSignalCached(item, meta.PositionOutConn, meta.PrevTurretDegStr!);

        turretSetChargingState(turret, 0);

#if CLIENT
        TurretRecoilTimer(turret) -= deltaTime;
#endif

        if (!fixedRot)
        {
            ref float aiFind = ref TurretAiFindTargetTimer(turret);
            if (aiFind > 0.0f) { aiFind -= deltaTime; }
        }

        List<LightComponent>? lights = TurretLightComponents(turret);
        if (lights != null)
        {
            float lRot = turret.BarrelRotation - item.RotationRad;
            int lCount = lights.Count;
            for (int i = 0; i < lCount; i++)
            {
                if (lights[i].Rotation != lRot)
                {
                    lights[i].Rotation = lRot;
                }
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateControllerUltraFast(Controller ctrl, bool hasOnActiveSE, Item item, ItemUltraMeta meta, float deltaTime, Camera cam)
    {
        if (hasNeurotraumaOnController && item.Prefab.Identifier == IdOperatingTable) { return false; }

        Character? user = ctrl.User;
        bool needInteractCheck = false;
        float nextInteractTimer = 0.0f;
        if (user != null)
        {
            if (ctrl.ForceUserToStayAttached || ControllerSpawnItemPrefab(ctrl) != null || ControllerForceSelectNextFrame(ctrl))
            {
                return false;
            }
            if (user.Removed || !user.IsAnySelectedItem(item) || ItemParentInventory(item) != null)
            {
                return false;
            }
            bool inWater = user.AnimController.InWater;
            if ((ctrl.UsableIn == Controller.UseEnvironment.Water && !inWater) ||
                (ctrl.UsableIn == Controller.UseEnvironment.Air && inWater))
            {
                return false;
            }
            nextInteractTimer = ControllerUserCanInteractCheckTimer(ctrl) - deltaTime;
            needInteractCheck = nextInteractTimer <= 0.0f;
            if (needInteractCheck && !user.CanInteractWith(item))
            {
                return false;
            }
        }

        ControllerCam(ctrl) = cam;
        if (!ctrl.ForceUserToStayAttached)
        {
            ControllerUserInCorrectPos(ctrl) = false;
        }

        bool isToggle = ctrl.IsToggle;
        string signal = isToggle && ctrl.State ? ControllerOutput(ctrl) : ControllerFalseOutput(ctrl);
        bool hasSignal = !string.IsNullOrEmpty(signal);

        if (item.Connections != null && isToggle && hasSignal)
        {
            bool outOfPower = false;
            if (ctrl.RequirePower)
            {
                List<ItemComponent> comps = item.Components;
                int cVer = CompListVersion(comps);
                if (meta.ControllerPoweredCompVer != cVer)
                {
                    Powered? foundPw = null;
                    for (int i = 0; i < comps.Count; i++)
                    {
                        if (comps[i] is Powered p) { foundPw = p; break; }
                    }
                    meta.CachedControllerPowered = foundPw;
                    meta.ControllerPoweredCompVer = cVer;
                }
                Powered? pw = meta.CachedControllerPowered;
                outOfPower = pw == null || FastGetVoltageInline(pw) < PoweredMinVoltage(pw);
            }
            if (!outOfPower)
            {
                SendSignalCached(item, meta.SignalOutConn, signal);
                SendSignalCached(item, meta.TriggerOutConn, signal);
            }
        }

        ControllerForceSelectNextFrame(ctrl) = false;

        if (user == null)
        {
            ControllerUserCanInteractCheckTimer(ctrl) -= deltaTime;
            if (item.Connections == null || !isToggle || !hasSignal)
            {
                ctrl.IsActive = false;
            }
            return true;
        }

        ControllerUserCanInteractCheckTimer(ctrl) = needInteractCheck ? 1.0f : nextInteractTimer;

        AnimController anim = user.AnimController;
        anim.StartUsingItem();

        Vector2 userPos = ControllerUserPos(ctrl);
        bool hasOtherSec = user.HasSelectedAnotherSecondaryItem(item);
        if (userPos != Vector2.Zero)
        {
            Vector2 diff = (item.WorldPosition + userPos) - user.WorldPosition;
            if (anim.InWater)
            {
                if (diff.LengthSquared() > 900.0f)
                {
                    anim.TargetMovement = Vector2.Clamp(diff * 0.01f, -Vector2.One, Vector2.One);
                    anim.TargetDir = diff.X > 0.0f ? Direction.Right : Direction.Left;
                }
                else
                {
                    anim.TargetMovement = Vector2.Zero;
                    ControllerUserInCorrectPos(ctrl) = true;
                }
            }
            else
            {
                if (!hasOtherSec)
                {
                    diff.Y = 0.0f;
                    if (GameMain.NetworkMember is { IsClient: true } && !ReferenceEquals(user, Character.Controlled))
                    {
                        if (Math.Abs(diff.X) > 20.0f)
                        {
                            return true;
                        }
                        if (Math.Abs(diff.X) > 0.1f)
                        {
                            anim.Collider.LinearVelocity = new Vector2(diff.X * 0.1f, anim.Collider.LinearVelocity.Y);
                        }
                    }
                    else if (Math.Abs(diff.X) > 10.0f)
                    {
                        anim.TargetMovement = Vector2.Normalize(diff);
                        anim.TargetDir = diff.X > 0.0f ? Direction.Right : Direction.Left;
                        return true;
                    }
                    anim.TargetMovement = Vector2.Zero;
                }
                ControllerUserInCorrectPos(ctrl) = true;
            }
        }

        if (hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(ctrl, ActionType.OnActive, deltaTime, user);
        }

        List<LimbPos> lps = ControllerLimbPositions(ctrl);
        int lpCount = lps.Count;
        if (lpCount == 0) { return true; }

        anim.StartUsingItem();
        if (user.SelectedItem != null)
        {
            anim.ResetPullJoints(IsLowerBodyPredicate);
        }
        else
        {
            anim.ResetPullJoints();
        }

        Direction d = ControllerDir(ctrl);
        if (d != 0) { anim.TargetDir = d; }

        bool isSecWithPrimary = ReferenceEquals(item, user.SelectedSecondaryItem) && user.SelectedItem != null;
        Rectangle wr = item.WorldRect;
        Vector2 rectOrigin = new Vector2(wr.X, wr.Y);
        float scale = item.Scale;
        CharacterInventory? inv = user.Inventory;

        for (int i = 0; i < lpCount; i++)
        {
            LimbPos lb = lps[i];
            Limb? limb = anim.GetLimb(lb.LimbType);
            if (limb == null || !limb.body.Enabled) { continue; }
            if (limb.IsLowerBody && hasOtherSec) { continue; }
            if (limb.IsArm && isSecWithPrimary) { continue; }
            if (lb.AllowUsingLimb && inv != null)
            {
                switch (lb.LimbType)
                {
                    case LimbType.RightHand:
                    case LimbType.RightForearm:
                    case LimbType.RightArm:
                        if (inv.GetItemInLimbSlot(InvSlotType.RightHand) != null) { continue; }
                        break;
                    case LimbType.LeftHand:
                    case LimbType.LeftForearm:
                    case LimbType.LeftArm:
                        if (inv.GetItemInLimbSlot(InvSlotType.LeftHand) != null) { continue; }
                        break;
                }
            }
            limb.Disabled = true;
            Vector2 worldPos = rectOrigin + lb.Position * scale;
            Vector2 diff = worldPos - limb.WorldPosition;
            limb.PullJointEnabled = true;
            limb.PullJointWorldAnchorB = limb.SimPosition + ConvertUnits.ToSimUnits(diff);
        }

        return true;
    }

    private static bool TryUpdatePlanterUltraFast(Planter planter, bool hasOnActiveSE, Item item, ItemUltraMeta meta, float deltaTime)
    {
        if (hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(planter, ActionType.OnActive, deltaTime);
        }

        ref float lightTimer = ref PlanterLightRecalcTimer(planter);
        if (lightTimer > 0.0f) { lightTimer -= deltaTime; }

        PlanterCache pc = meta.Planter ??= new PlanterCache(ItemConnections(item));
        List<ItemComponent> comps = item.Components;
        int cVer = CompListVersion(comps);
        if (pc.HoldableCompVer != cVer)
        {
            Holdable? foundHold = null;
            for (int i = 0; i < comps.Count; i++)
            {
                if (comps[i] is Holdable h) { foundHold = h; break; }
            }
            pc.Holdable = foundHold;
            pc.HoldableCompVer = cVer;
        }
        bool hasBeenPlaced = pc.Holdable is { Attachable: true, Attached: true };
        CompCanBeSelected(planter) = hasBeenPlaced;
        CompCanBePicked(planter) = !hasBeenPlaced;

#if SERVER
        PlanterServerUpdateTimer(planter) += deltaTime;
#endif

        Growable?[] seeds = planter.GrowableSeeds;
        ItemContainer? container = PlanterContainer(planter);
        if (container?.Inventory is { } inv)
        {
            int cap = Math.Min(inv.Capacity, seeds.Length);
            if (pc.LastSlotItems.Length != cap)
            {
                pc.LastSlotItems = cap == 0 ? Array.Empty<Item?>() : new Item?[cap];
                pc.SlotsScannedOnce = false;
            }
            Inventory.ItemSlot[] invSlots = InventorySlots(inv);
            bool recreateHudTexts = false;
            for (int i = 0; i < cap; i++)
            {
                List<Item> slotItems = ItemSlotItems(invSlots[i]);
                Item? contained = slotItems.Count > 0 ? slotItems[0] : null;
                if (!pc.SlotsScannedOnce || !ReferenceEquals(contained, pc.LastSlotItems[i]))
                {
                    pc.LastSlotItems[i] = contained;
                    Growable? growable = contained?.GetComponent<Growable>();
                    if (growable != null)
                    {
                        recreateHudTexts |= !ReferenceEquals(seeds[i], growable);
                        seeds[i] = growable;
                        growable.IsActive = true;
                    }
                    else
                    {
                        if (seeds[i] is { } oldGrowable)
                        {
                            oldGrowable.Decayed = true;
                            oldGrowable.IsActive = false;
                            recreateHudTexts = true;
                        }
                        seeds[i] = null;
                    }
                }
                else if (seeds[i] is { } existing && !CompIsActiveField(existing))
                {
                    existing.IsActive = true;
                }
            }
            pc.SlotsScannedOnce = true;
#if CLIENT
            if (recreateHudTexts) { CharacterHUD.RecreateHudTexts = true; }
#endif
        }

        if (PlanterHasConnectionPanel(planter) && (PlanterPowered(planter)?.HasPower ?? true))
        {
            bool uiSelected = ShouldUpdateUnwiredSignal(item);

            Connection? wConn = pc.WaterPctConn;
            if (wConn != null && (IsConnectionWired(wConn) || uiSelected))
            {
                int wp = (int)Math.Round(planter.NormalizedWaterLevel * 100.0f);
                SendIntSignalCached(item, wConn, wp, ref PlanterPrevWater(planter), ref PlanterWaterSig(planter));
            }

            Connection? fConn = pc.FertilizerPctConn;
            if (fConn != null && (IsConnectionWired(fConn) || uiSelected))
            {
                int fp = (int)Math.Round(planter.NormalizedFertilizerLevel * 100.0f);
                SendIntSignalCached(item, fConn, fp, ref PlanterPrevFert(planter), ref PlanterFertSig(planter));
            }

            Connection? sConn = pc.SalinityConn;
            if (sConn != null && (IsConnectionWired(sConn) || uiSelected))
            {
                int salFixed = (int)Math.Round(planter.Salinity * 100.0f);
                ref int prevSal = ref PlanterPrevSalinity(planter);
                ref string? salSig = ref PlanterSalinitySig(planter);
                if (salFixed != prevSal || salSig == null)
                {
                    prevSal = salFixed;
                    salSig = (salFixed / 100.0f).ToString("0.00", CultureInfo.InvariantCulture);
                }
                SendSignalCached(item, sConn, salSig);
            }

            Connection? lConn = pc.LightConn;
            if (lConn != null && (IsConnectionWired(lConn) || uiSelected))
            {
                int light = (int)Math.Round(planter.PlantLightAmount);
                SendIntSignalCached(item, lConn, light, ref PlanterPrevLight(planter), ref PlanterLightSig(planter));
            }

            Connection? hConn = pc.HealthPctConn;
            if (hConn != null && (IsConnectionWired(hConn) || uiSelected))
            {
                float minRatio = 1.0f;
                bool hasPlants = false;
                for (int i = 0; i < seeds.Length; i++)
                {
                    Growable? g = seeds[i];
                    if (g == null || g.MaxHealth <= 0.0f) { continue; }
                    hasPlants = true;
                    float r = g.Health / g.MaxHealth;
                    if (r < minRatio) { minRatio = r; }
                }
                int hp = hasPlants ? (int)Math.Round(minRatio * 100.0f) : 100;
                SendIntSignalCached(item, hConn, hp, ref PlanterPrevHealth(planter), ref PlanterHealthSig(planter));
            }
            else if (item.LastSentSignalRecipients.Count > 0)
            {
                item.LastSentSignalRecipients.Clear();
            }
        }

        if (GameMain.NetworkMember is { IsClient: true }) { return true; }

        ref float growthTimer = ref PlanterGrowthTickTimer(planter);
        if (hasBeenPlaced && ItemParentInventory(item) == null)
        {
            growthTimer += deltaTime;
        }

        float growthTickDelay = Planter.DebugGrowthMultiplier is float dm ? Planter.GrowthTickDelay / dm : Planter.GrowthTickDelay;
        growthTimer = Math.Min(growthTimer, growthTickDelay * 50.0f);
        while (growthTimer > growthTickDelay)
        {
            for (int i = 0; i < seeds.Length; i++)
            {
                if (seeds[i] is { } seed)
                {
                    PlantSlot slot = planter.PlantSlots.TryGetValue(i, out PlantSlot ps) ? ps : Planter.NullSlot;
                    seed.OnGrowthTick(planter, slot, growthTickDelay);
                }
            }
            growthTimer -= growthTickDelay;
        }

        if (ItemInWater(item) && hasBeenPlaced)
        {
            planter.CurrentWater += planter.WateringWhenFlooded * deltaTime;
            planter.Salinity += planter.SaltAbsorptionRate * deltaTime;
        }

#if SERVER
        if (PlanterServerUpdateTimer(planter) > 1.0f &&
            (!MathUtils.NearlyEqual(PlanterLastSentWater(planter), planter.CurrentWater) ||
             !MathUtils.NearlyEqual(PlanterLastSentFert(planter), planter.Fertilizer) ||
             !MathUtils.NearlyEqual(PlanterLastSentSalinity(planter), planter.Salinity) ||
             !MathUtils.NearlyEqual(PlanterLastSentTargetWater(planter), planter.TargetWaterLevel)))
        {
            CallPlanterServerUpdateNow(planter);
        }
#endif
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateItemLabelUltraFast(ItemLabel label, bool hasOnActiveSE, float deltaTime)
    {
#if SERVER
        if (hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(label, ActionType.OnActive, deltaTime);
        }
        return true;
#else
        if (ItemLabelParseSpecial(label)) { return false; }
        if (!ItemLabelScrollable(label))
        {
            label.IsActive = false;
            return true;
        }
        if (ItemLabelScrollingText(label) == null) { return false; }
        if (!ItemLabelNeedsScrolling(label)) { return true; }
        return ComponentSleepAndMotionSensorOpt.TryUpdateItemLabelScrollDirect(label, deltaTime);
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUpdateButtonTerminalUltraFast(ItemComponent ic, bool hasOnActiveSE, Item item, ItemUltraMeta meta, float deltaTime)
    {
        if (btGetContainer == null || btGetActivatingPrefabs == null) { return false; }
        if (hasOnActiveSE)
        {
            ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(ic, ActionType.OnActive, deltaTime);
        }

        Connection? stateConn = meta.StateOutConn;
        if (stateConn == null) { return true; }
        if (!NeedsSignalOutput(item, stateConn, out bool wired)) { return true; }

        HashSet<ItemPrefab>? prefabs = btGetActivatingPrefabs(ic);
        bool isActivated;
        if (prefabs == null || prefabs.Count == 0)
        {
            isActivated = true;
        }
        else
        {
            ItemContainer? container = btGetContainer(ic);
            if (container == null || container.Inventory == null)
            {
                isActivated = false;
            }
            else
            {
                Inventory.ItemSlot[] slots = InventorySlots(container.Inventory);
                int cVer = getContainerContainedVersion != null ? getContainerContainedVersion(container) : 0;
                int sVer = 0;
                if (slots.Length == 1)
                {
                    sVer = ItemListVersion(ItemSlotItems(slots[0]));
                }
                else
                {
                    for (int s = 0; s < slots.Length; s++)
                    {
                        sVer = unchecked(sVer * 31 + ItemListVersion(ItemSlotItems(slots[s])));
                    }
                }
                int pVer = ItemPrefabSetVersion(prefabs);
                ButtonTerminalCache bt = meta.BtCache ??= new ButtonTerminalCache();
                if (!ReferenceEquals(bt.CachedContainer, container) ||
                    bt.ContainerVer != cVer ||
                    bt.SlotVer != sVer ||
                    bt.PrefabSetVer != pVer)
                {
                    bool found = false;
                    for (int s = 0; s < slots.Length && !found; s++)
                    {
                        List<Item> slotItems = ItemSlotItems(slots[s]);
                        int sc = slotItems.Count;
                        for (int k = 0; k < sc; k++)
                        {
                            Item contained = slotItems[k];
                            if (contained != null && prefabs.Contains(contained.Prefab))
                            {
                                found = true;
                                break;
                            }
                        }
                    }
                    bt.CachedContainer = container;
                    bt.ContainerVer = cVer;
                    bt.SlotVer = sVer;
                    bt.PrefabSetVer = pVer;
                    bt.CachedActivated = found;
                }
                isActivated = bt.CachedActivated;
            }
        }

        string sig = isActivated ? "1" : "0";
        if (wired)
        {
            SendSignalDirectFast(item, MakeSignal(sig, 0, null, item, 0.0f, 1.0f), stateConn);
        }
        else
        {
            if (item.LastSentSignalRecipients.Count > 0)
            {
                item.LastSentSignalRecipients.Clear();
            }
            ConnLastSent(stateConn) = MakeSignal(sig, 0, null, item, 0.0f, 1.0f);
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryDispatchComponentUltraFast(ref UpdateSlot slot, Item item, ItemUltraMeta meta, float deltaTime, Camera cam)
    {
        CompKind kind = slot.Kind;
        if (kind == CompKind.Other || (directUpdateMask & (1u << (int)kind)) == 0)
        {
            return false;
        }

        ItemComponent ic = slot.Comp;
        byte sFlags = slot.Flags;
        switch (kind)
        {
            case CompKind.Light:
                return TryUpdateLightUltraFast((LightComponent)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, meta, deltaTime);

            case CompKind.Repairable:
                return deteriorateUnderStressType != null && getStressCurrentStress != null &&
                       TryUpdateRepairableUltraFast((Repairable)ic, item, meta, deltaTime);

            case CompKind.Door:
                return TryUpdateDoorUltraFast((Door)ic, item, meta, deltaTime);

            case CompKind.Vent:
                UpdateVentUltraFast((Vent)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, meta, deltaTime);
                return true;

            case CompKind.PowerTransfer:
                UpdatePowerTransferUltraFast((PowerTransfer)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, meta, deltaTime);
                return true;

            case CompKind.Relay:
                if (relayGetIsOn == null) { return false; }
                UpdateRelayUltraFast((PowerTransfer)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, meta, deltaTime);
                return true;

            case CompKind.PowerContainer:
                UpdatePowerContainerUltraFast((PowerContainer)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, meta, deltaTime);
                return true;

            case CompKind.MotionSensor:
                ComponentSleepAndMotionSensorOpt.UpdateMotionSensorFromUltraFast(
                    ic, item, meta.StateOutConn, (sFlags & SlotFlagHasOnUseSE) != 0, deltaTime, cam);
                return true;

            case CompKind.WaterDetector:
            {
                if (wdStepFast == null) { return false; }
                Hull? hull = item.CurrentHull;
                int waterPct = 0;
                if (hull != null)
                {
                    float wv = HullWaterVolume(hull);
                    if (wv > 0.0f && wv / hull.Rect.Width > 1.0f)
                    {
                        waterPct = MathHelper.Clamp((int)Math.Ceiling(hull.WaterPercentage), 0, 100);
                    }
                }
                Connection? pctConn = meta.WaterPctConn;
                bool pctWired = hull != null && pctConn != null && IsConnectionWired(pctConn);
                bool pctNeedSig = hull != null && pctConn != null && (pctWired || ShouldUpdateUnwiredSignal(item));

                wdStepFast(ic, ItemInWater(item), hull, waterPct, item.Rect.Y - item.Rect.Height, deltaTime,
                    out string? wdSig, out string? pctSig, pctNeedSig);

                if (!string.IsNullOrEmpty(wdSig))
                {
                    SendSignalCached(item, meta.SignalOutConn, wdSig);
                }

                if (hull != null && pctConn != null)
                {
                    if (pctNeedSig && pctSig != null)
                    {
                        if (pctWired)
                        {
                            SendSignalDirectFast(item, MakeSignal(pctSig, 0, null, item, 0.0f, 1.0f), pctConn);
                        }
                        else
                        {
                            if (item.LastSentSignalRecipients.Count > 0) { item.LastSentSignalRecipients.Clear(); }
                            ConnLastSent(pctConn) = MakeSignal(pctSig, 0, null, item, 0.0f, 1.0f);
                        }
                    }
                    else if (item.LastSentSignalRecipients.Count > 0)
                    {
                        item.LastSentSignalRecipients.Clear();
                    }
                }

                Connection? hpConn = meta.HighPressureConn;
                if (hpConn != null)
                {
                    SendSignalCached(item, hpConn, (hull == null || hull.LethalPressure > 5.0f) ? "1" : "0");
                }
                return true;
            }

            case CompKind.Delay:
            {
                if (delayGetQueueCount == null || delayStepAndSend == null) { return false; }
                if (delayGetQueueCount(ic) == 0)
                {
                    ic.IsActive = false;
                    return true;
                }
                Connection? outConn = meta.SignalOutConn;
                if (outConn == null) { return false; }
                delayStepAndSend(ic, outConn);
                return true;
            }

            case CompKind.BoolOp:
            {
                if (boolOpUpdateFast == null) { return false; }
                if (boolOpUpdateFast(ic, deltaTime, out string? boSig, out Character? sender, out bool canSleep) && !string.IsNullOrEmpty(boSig))
                {
                    Connection? outConn = meta.SignalOutConn;
                    SendSignalCached(item, outConn, boSig, stepsTaken: 0, sender: sender);
                    if (canSleep)
                    {
                        TrySleepUnwiredBoolOp(ic, item, outConn, sFlags);
                    }
                }
                return true;
            }

            case CompKind.Pump:
                return TryUpdatePumpUltraFast((Pump)ic, item, deltaTime);

            case CompKind.Memory:
                if (memoryGetValue == null) { return false; }
                SendSignalCached(item, meta.SignalOutConn, memoryGetValue(ic) ?? "");
                return true;

            case CompKind.PoweredExact:
            {
                Powered p = (Powered)ic;
#if CLIENT
                if (PoweredPowerOnSound(p) != null) { return false; }
#endif
                if ((sFlags & SlotFlagHasOnActiveSE) == 0) { return true; }
                if ((PoweredCurrPowerConsumption(p) <= 0.0f && PoweredPowerConsumption(p) <= 0.0f) ||
                    FastGetVoltageInline(p) > PoweredMinVoltage(p))
                {
                    ComponentSleepAndMotionSensorOpt.ApplyItemComponentStatusEffectsDirect(p, ActionType.OnActive, deltaTime);
                }
                return true;
            }

            case CompKind.ItemContainer:
                return WearableAndContainerOpt.UpdateItemContainerDirect(
                    (ItemContainer)ic,
                    item,
                    deltaTime,
                    meta.ContainedCondConn,
                    meta.ContainedCondPctConn,
                    meta.ContainedItemsConn);

            case CompKind.Wearable:
                return WearableAndContainerOpt.UpdateWearableDirect((Wearable)ic, item, deltaTime);

            case CompKind.Equals:
            {
                if (equalsStepFast == null) { return false; }
                if (equalsStepFast(ic, deltaTime, out string? eqSig, out Character? eqSender, out bool canSleep) && !string.IsNullOrEmpty(eqSig))
                {
                    SendSignalCached(item, meta.SignalOutConn, eqSig, stepsTaken: 0, sender: eqSender);
                }
                else if (canSleep)
                {
                    TrySleepEqualsOrGreater(ic, sFlags);
                }
                return true;
            }

            case CompKind.Greater:
            {
                if (greaterStepFast == null) { return false; }
                if (greaterStepFast(ic, deltaTime, out string? grSig, out bool canSleep) && !string.IsNullOrEmpty(grSig))
                {
                    SendSignalCached(item, meta.SignalOutConn, grSig);
                }
                else if (canSleep)
                {
                    TrySleepEqualsOrGreater(ic, sFlags);
                }
                return true;
            }

            case CompKind.MeleeWeapon:
                return TryUpdateMeleeWeaponUltraFast((Holdable)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, deltaTime);

            case CompKind.Turret:
                return TryUpdateTurretUltraFast((Turret)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, meta, deltaTime, cam);

            case CompKind.Controller:
                return TryUpdateControllerUltraFast((Controller)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, meta, deltaTime, cam);

            case CompKind.ItemLabel:
                return TryUpdateItemLabelUltraFast((ItemLabel)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, deltaTime);

            case CompKind.Planter:
                return TryUpdatePlanterUltraFast((Planter)ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, meta, deltaTime);

            case CompKind.ButtonTerminal:
                return TryUpdateButtonTerminalUltraFast(ic, (sFlags & SlotFlagHasOnActiveSE) != 0, item, meta, deltaTime);

            default:
                return false;
        }
    }

    private static void UpdateActiveItemUltraFast(Item item, float deltaTime, Camera cam)
    {
        bool prof = PerfProfiler.IsCapturing;
        ConcurrentQueue<float>? iq = ItemImpactQueue(item);
        if (iq != null)
        {
            while (iq.TryDequeue(out float impact))
            {
                item.ReceiveImpact(impact);
            }
        }

        if (ItemIsDroppedStackOwner(item) && item.body != null)
        {
            List<Item>? ds = ItemDroppedStack(item);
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

        AITarget? aiTgt = EntityAiTarget(item);
        if (aiTgt != null && aiTgt.NeedsUpdate)
        {
            aiTgt.Update(deltaTime);
        }

        ItemUltraMeta meta = GetItemMeta(item);
        byte itemFlags = meta.ItemFlags;
        if ((itemFlags & ItemFlagAnyAlwaysOrContained) != 0)
        {
            Inventory? parentInv = ItemParentInventory(item);
            bool hasAlways = (itemFlags & ItemFlagHasAlwaysSE) != 0;
            bool hasContained = parentInv == null
                ? (itemFlags & ItemFlagHasOnNotContainedSE) != 0
                : (itemFlags & ItemFlagHasOnContainedSE) != 0;
            if (hasAlways || hasContained)
            {
                Character? ownerChar = (parentInv as CharacterInventory)?.Owner as Character;
                if (hasAlways)
                {
                    ComponentSleepAndMotionSensorOpt.ApplyItemStatusEffectsDirect(item, ActionType.Always, deltaTime, character: ownerChar);
                }
                if (hasContained)
                {
                    ComponentSleepAndMotionSensorOpt.ApplyItemStatusEffectsDirect(
                        item,
                        parentInv == null ? ActionType.OnNotContained : ActionType.OnContained,
                        deltaTime,
                        character: ownerChar);
                }
            }
        }

        List<ItemComponent> uComps = ItemUpdateableComps(item);
        int uCount = uComps.Count;
        if (uCount > 0)
        {
            float condVal = ItemCondition(item);
            int uVer = CompListVersion(uComps);
            if (meta.UpdateCompListVersion != uVer)
            {
                meta.UpdateSlots = BuildUpdateSlots(item, uComps);
                meta.UpdateCompListVersion = uVer;
            }
            UpdateSlot[] slots = meta.UpdateSlots;
            int maxSteps = Math.Max(item.Components.Count, uCount);

            for (int i = 0, steps = 0; i < uCount && steps < maxSteps; i++, steps++)
            {
                ref UpdateSlot slot = ref slots[i];
                ItemComponent ic = slot.Comp;
                byte sFlags = slot.Flags;

                if ((sFlags & SlotFlagHasActiveConds) != 0)
                {
                    bool isParentInactive = ic.InheritParentIsActive && ic.Parent is { IsActive: false };
                    if (!isParentInactive)
                    {
                        FastActiveCond[] conds = slot.ActiveConds!;
                        long tCond = prof ? Stopwatch.GetTimestamp() : 0;
                        bool shouldBeActive;
                        if ((sFlags & SlotFlagActiveCondIsAnd) != 0)
                        {
                            shouldBeActive = true;
                            for (int c = 0; c < conds.Length; c++)
                            {
                                if (!EvalFastActiveCond(item, ref conds[c]))
                                {
                                    shouldBeActive = false;
                                    break;
                                }
                            }
                        }
                        else
                        {
                            shouldBeActive = false;
                            for (int c = 0; c < conds.Length; c++)
                            {
                                if (EvalFastActiveCond(item, ref conds[c]))
                                {
                                    shouldBeActive = true;
                                    break;
                                }
                            }
                        }

                        if (CompIsActiveField(ic) != shouldBeActive)
                        {
                            ic.IsActive = shouldBeActive;
                        }
                        else if (!shouldBeActive && ic is Powered pw && PoweredCurrPowerConsumption(pw) != 0.0f)
                        {
                            PoweredCurrPowerConsumption(pw) = 0.0f;
                        }
                        if (prof) { PerfProfiler.RecordActiveCond(Stopwatch.GetTimestamp() - tCond); }
                    }
                }

#if CLIENT
                if ((sFlags & SlotFlagHasSounds) != 0)
                {
                    long tSnd = prof ? Stopwatch.GetTimestamp() : 0;
                    long aSnd = prof ? GC.GetAllocatedBytesForCurrentThread() : 0;
                    if (!canGuardIcPlaySound || (sFlags & SlotFlagHasAlwaysSound) != 0)
                    {
                        ic.PlaySound(ActionType.Always);
                    }

                    SoundChannel? loopCh = IcLoopingSoundChannel(ic);
                    int loopType = int.MinValue;

                    if (canGuardIcUpdateSounds)
                    {
                        List<SoundChannel>? oneshots = IcPlayingOneshots(ic);
                        bool needUpdSnd = (oneshots != null && oneshots.Count > 0) ||
                                          (loopCh != null && (hasSpwOnIcUpdateSounds || loopCh.IsPlaying));
                        if (!needUpdSnd && hasSpwOnIcUpdateSounds)
                        {
                            loopType = icGetLoopingSoundType!(ic);
                            needUpdSnd = loopType >= 0;
                        }
                        if (needUpdSnd)
                        {
                            ic.UpdateSounds();
                        }
                    }
                    else
                    {
                        ic.UpdateSounds();
                    }

                    if (!canGuardIcStopSounds)
                    {
                        if (!ic.WasUsed) { ic.StopSounds(ActionType.OnUse); }
                        if (!ic.WasSecondaryUsed) { ic.StopSounds(ActionType.OnSecondaryUse); }
                    }
                    else if ((sFlags & SlotFlagHasOnUseOrSecSound) != 0 &&
                             (!ic.WasUsed || !ic.WasSecondaryUsed) &&
                             (loopCh != null || hasSpwOnIcStopSounds))
                    {
                        if (loopType == int.MinValue) { loopType = icGetLoopingSoundType!(ic); }
                        if (!ic.WasUsed && loopType == (int)ActionType.OnUse)
                        {
                            ic.StopSounds(ActionType.OnUse);
                        }
                        if (!ic.WasSecondaryUsed && loopType == (int)ActionType.OnSecondaryUse)
                        {
                            ic.StopSounds(ActionType.OnSecondaryUse);
                        }
                    }
                    if (prof)
                    {
                        PerfProfiler.RecordClientSoundBlock(Stopwatch.GetTimestamp() - tSnd, GC.GetAllocatedBytesForCurrentThread() - aSnd);
                    }
                }
#endif
                ic.WasUsed = false;
                ic.WasSecondaryUsed = false;

                bool compActive = slot.Kind != CompKind.Other ? CompIsActiveField(ic) : ic.IsActive;
                if (compActive || ic.UpdateWhenInactive)
                {
                    if (!ic.UpdateWhenBroken && condVal <= 0.0f)
                    {
                        ic.UpdateBroken(deltaTime, cam);
                    }
                    else
                    {
                        if (!prof)
                        {
                            if (!TryDispatchComponentUltraFast(ref slot, item, meta, deltaTime, cam))
                            {
                                ic.Update(deltaTime, cam);
                            }
                        }
                        else
                        {
                            long tComp = Stopwatch.GetTimestamp();
                            long aComp = GC.GetAllocatedBytesForCurrentThread();
                            if (TryDispatchComponentUltraFast(ref slot, item, meta, deltaTime, cam))
                            {
                                int k = (int)slot.Kind;
                                PerfProfiler.RecordDirectComp(k, CompKindNames[k], Stopwatch.GetTimestamp() - tComp, GC.GetAllocatedBytesForCurrentThread() - aComp);
                            }
                            else
                            {
                                ic.Update(deltaTime, cam);
                                PerfProfiler.RecordFallbackComp(ic, Stopwatch.GetTimestamp() - tComp, GC.GetAllocatedBytesForCurrentThread() - aComp);
                            }
                        }
#if CLIENT
                        bool activeAfter = slot.Kind != CompKind.Other ? CompIsActiveField(ic) : ic.IsActive;
                        if (activeAfter)
                        {
                            bool shouldPlayActive = !canGuardIcPlaySound || (sFlags & SlotFlagHasOnActiveSound) != 0;
                            if (shouldPlayActive)
                            {
                                if (ic.IsActiveTimer > 0.02f)
                                {
                                    if (!canGuardIcPlaySound ||
                                        !ComponentSleepAndMotionSensorOpt.ShouldCullOutOfRangeOnActiveSound(ic, item, slot.OnActiveSoundMeta))
                                    {
                                        long tSndAct = prof ? Stopwatch.GetTimestamp() : 0;
                                        long aSndAct = prof ? GC.GetAllocatedBytesForCurrentThread() : 0;
                                        ic.PlaySound(ActionType.OnActive);
                                        if (prof)
                                        {
                                            PerfProfiler.RecordClientSoundBlock(Stopwatch.GetTimestamp() - tSndAct, GC.GetAllocatedBytesForCurrentThread() - aSndAct);
                                        }
                                    }
                                }
                                else
                                {
                                    ic.IsActiveTimer += deltaTime;
                                }
                            }
                        }
#endif
                    }

                    condVal = ItemCondition(item);
                }

                int newUVer = CompListVersion(uComps);
                if (newUVer != uVer)
                {
                    uVer = newUVer;
                    uCount = uComps.Count;
                    meta.UpdateSlots = BuildUpdateSlots(item, uComps);
                    meta.UpdateCompListVersion = uVer;
                    slots = meta.UpdateSlots;
                    if (!((uint)i < (uint)uCount && ReferenceEquals(uComps[i], ic)))
                    {
                        int newIdx = uComps.IndexOf(ic);
                        i = newIdx >= 0 ? newIdx : i - 1;
                    }
                }
            }
        }

        if (item.Removed) { return; }

        bool needsWaterCheck = (itemFlags & ItemFlagAnyWaterSE) != 0;

        PhysicsBody? body = item.body;
        bool bodyEnabled = body != null && body.Enabled;
        bool profBody = prof && (needsWaterCheck || bodyEnabled);
        long tBody = profBody ? Stopwatch.GetTimestamp() : 0;
        long aBody = profBody ? GC.GetAllocatedBytesForCurrentThread() : 0;
        if (bodyEnabled && body != null)
        {
            Vector2 lv = body.LinearVelocity;
            if (Math.Abs(lv.X) > 0.01f || Math.Abs(lv.Y) > 0.01f || ItemTransformDirty(item))
            {
                if (body.CollisionCategories != Category.None)
                {
                    item.UpdateTransform();
                }
                if (item.CurrentHull == null && Level.Loaded != null && body.SimPosition.Y < ConvertUnits.ToSimUnits(Level.MaxEntityDepth))
                {
                    Entity.Spawner?.AddItemToRemoveQueue(item);
                    return;
                }
            }
            needsWaterCheck = true;
            CallItemUpdateNetPosition(item, deltaTime);
            if (ItemInWater(item))
            {
                CallItemApplyWaterForces(item);
                item.CurrentHull?.ApplyFlowForces(deltaTime, item);
            }
        }

        if (needsWaterCheck)
        {
            ref bool inWater = ref ItemInWater(item);
            bool wasInWater = inWater;
            bool inWaterProof = ItemInWaterProofContainer(item);
            if (inWaterProof)
            {
                inWater = false;
            }
            else
            {
                Hull? ch = item.CurrentHull;
                inWater = ch == null || (HullWaterVolume(ch) > 0.0f && item.Position.Y < ch.Surface);
            }

            if (inWater && !wasInWater && item.CurrentHull != null && body != null && body.LinearVelocity.Y < -1.0f)
            {
#if CLIENT
                CallItemSplash(item);
#endif
                if (item.GetComponent<Projectile>() is not { IsActive: true })
                {
                    body.LinearVelocity *= 0.2f;
                }
            }

            if (ItemCondition(item) > 0.0f)
            {
                if (inWater)
                {
                    if ((itemFlags & ItemFlagHasInWaterSE) != 0)
                    {
                        ComponentSleepAndMotionSensorOpt.ApplyItemStatusEffectsDirect(item, ActionType.InWater, deltaTime, character: item.GetRootInventoryOwner() as Character);
                    }
                }
                else if ((itemFlags & ItemFlagHasNotInWaterSE) != 0)
                {
                    ComponentSleepAndMotionSensorOpt.ApplyItemStatusEffectsDirect(item, ActionType.NotInWater, deltaTime, character: item.GetRootInventoryOwner() as Character);
                }
            }

            if (inWaterProof && (itemFlags & ItemFlagHasNotInWaterSE) == 0)
            {
                needsWaterCheck = false;
            }
        }

        if (profBody)
        {
            PerfProfiler.RecordLooseBodyWater(Stopwatch.GetTimestamp() - tBody, GC.GetAllocatedBytesForCurrentThread() - aBody);
        }

        if (uComps.Count == 0 &&
            !needsWaterCheck &&
            (aiTgt == null || !aiTgt.NeedsUpdate) &&
            (itemFlags & ItemFlagHasAlwaysSE) == 0 &&
            (ItemParentInventory(item) == null
                ? (itemFlags & ItemFlagHasOnNotContainedSE) == 0
                : (itemFlags & ItemFlagHasOnContainedSE) == 0) &&
            (body == null || !body.Enabled))
        {
#if CLIENT
            callItemClearPositionBuffer?.Invoke(item);
#endif
            item.IsActive = false;
        }
    }

#if CLIENT
    private static Func<ItemComponent, int>? BuildGetLoopingSoundActionType()
    {
        FieldInfo? fLoopSound = AccessTools.Field(typeof(ItemComponent), "loopingSound");
        if (fLoopSound == null || fLoopSound.IsStatic || fLoopSound.FieldType.IsValueType)
        {
            return null;
        }
        FieldInfo? fType = AccessTools.Field(fLoopSound.FieldType, "Type");
        if (fType == null || fType.IsStatic || fType.FieldType != typeof(ActionType))
        {
            BaroTurboPlugin.LogWarning($"Field type mismatch for {fLoopSound.FieldType.Name}.Type: actual {fType?.FieldType.FullName ?? "null"}, expected ActionType.");
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_GetIcLoopSoundType",
            typeof(int),
            new[] { typeof(ItemComponent) },
            typeof(ItemComponent),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblNull = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fLoopSound);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblNull);
        il.Emit(OpCodes.Ldfld, fType);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNull);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldc_I4_M1);
        il.Emit(OpCodes.Ret);
        return (Func<ItemComponent, int>)dm.CreateDelegate(typeof(Func<ItemComponent, int>));
    }
#else
    private static AccessTools.FieldRef<TTarget, TField>? MakeValidatedFieldRef<TTarget, TField>(string fieldName)
        where TTarget : class
    {
        FieldInfo? f = AccessTools.Field(typeof(TTarget), fieldName);
        if (f == null || f.IsStatic) { return null; }
        if (f.FieldType != typeof(TField))
        {
            BaroTurboPlugin.LogWarning($"FieldRef type mismatch for {typeof(TTarget).Name}.{fieldName}: actual {f.FieldType.FullName}, expected {typeof(TField).FullName}.");
            return null;
        }
        return AccessTools.FieldRefAccess<TTarget, TField>(f);
    }

    private static void BindServerHullEventSenders()
    {
        MethodInfo? mCreateEvent = null;
        foreach (MethodInfo m in typeof(NetworkMember).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (m.Name != "CreateEntityEvent" || m.ReturnType != typeof(void)) { continue; }
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length == 3 &&
                ps[0].ParameterType == typeof(INetSerializable) &&
                ps[1].ParameterType == typeof(NetEntityEvent.IData) &&
                ps[2].ParameterType == typeof(Option<uint>))
            {
                mCreateEvent = m;
                break;
            }
        }
        if (mCreateEvent == null) { return; }

        Type? statusDataT = typeof(Hull).GetNestedType("StatusEventData", BindingFlags.NonPublic | BindingFlags.Public);
        Type? decalDataT = typeof(Hull).GetNestedType("DecalEventData", BindingFlags.NonPublic | BindingFlags.Public);
        Type? bgDataT = typeof(Hull).GetNestedType("BackgroundSectionsEventData", BindingFlags.NonPublic | BindingFlags.Public);
        ConstructorInfo? bgCtor = bgDataT?.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(int) }, null);

        if (statusDataT == null || !statusDataT.IsValueType || !typeof(NetEntityEvent.IData).IsAssignableFrom(statusDataT) ||
            decalDataT == null || !decalDataT.IsValueType || !typeof(NetEntityEvent.IData).IsAssignableFrom(decalDataT) ||
            bgDataT == null || !bgDataT.IsValueType || bgCtor == null || !typeof(NetEntityEvent.IData).IsAssignableFrom(bgDataT))
        {
            return;
        }

        callHullCreateStatusEvent = BuildZeroArgHullEventSender(mCreateEvent, statusDataT, "BaroTurbo_HullCreateStatusEvent");
        callHullCreateDecalEvent = BuildZeroArgHullEventSender(mCreateEvent, decalDataT, "BaroTurbo_HullCreateDecalEvent");
        callHullCreateBgSectionEvent = BuildIntArgHullEventSender(mCreateEvent, bgDataT, bgCtor, "BaroTurbo_HullCreateBgSectionEvent");
    }

    private static Action<NetworkMember, Hull> BuildZeroArgHullEventSender(MethodInfo mCreateEvent, Type eventDataType, string name)
    {
        var dm = new DynamicMethod(
            name,
            typeof(void),
            new[] { typeof(NetworkMember), typeof(Hull) },
            typeof(Hull),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locData = il.DeclareLocal(eventDataType);
        LocalBuilder locOpt = il.DeclareLocal(typeof(Option<uint>));

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloca_S, locData);
        il.Emit(OpCodes.Initobj, eventDataType);
        il.Emit(OpCodes.Ldloc, locData);
        il.Emit(OpCodes.Box, eventDataType);
        il.Emit(OpCodes.Ldloca_S, locOpt);
        il.Emit(OpCodes.Initobj, typeof(Option<uint>));
        il.Emit(OpCodes.Ldloc, locOpt);
        il.Emit(OpCodes.Callvirt, mCreateEvent);
        il.Emit(OpCodes.Ret);
        return (Action<NetworkMember, Hull>)dm.CreateDelegate(typeof(Action<NetworkMember, Hull>));
    }

    private static Action<NetworkMember, Hull, int> BuildIntArgHullEventSender(
        MethodInfo mCreateEvent,
        Type eventDataType,
        ConstructorInfo ctor,
        string name)
    {
        var dm = new DynamicMethod(
            name,
            typeof(void),
            new[] { typeof(NetworkMember), typeof(Hull), typeof(int) },
            typeof(Hull),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locOpt = il.DeclareLocal(typeof(Option<uint>));

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Newobj, ctor);
        il.Emit(OpCodes.Box, eventDataType);
        il.Emit(OpCodes.Ldloca_S, locOpt);
        il.Emit(OpCodes.Initobj, typeof(Option<uint>));
        il.Emit(OpCodes.Ldloc, locOpt);
        il.Emit(OpCodes.Callvirt, mCreateEvent);
        il.Emit(OpCodes.Ret);
        return (Action<NetworkMember, Hull, int>)dm.CreateDelegate(typeof(Action<NetworkMember, Hull, int>));
    }
#endif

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
            $"BaroTurbo_Sparse_Get_{declaringType.Name}_{fieldName}",
            typeof(TField),
            new[] { typeof(TTarget) },
            declaringType,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        if (typeof(TTarget) != declaringType) { il.Emit(OpCodes.Castclass, declaringType); }
        il.Emit(OpCodes.Ldfld, f);
        il.Emit(OpCodes.Ret);
        return (Func<TTarget, TField>)dm.CreateDelegate(typeof(Func<TTarget, TField>));
    }

    private static Func<ItemComponent, float>? BuildGetCurrentStress(Type ifaceType)
    {
        MethodInfo? getter = AccessTools.PropertyGetter(ifaceType, "CurrentStress");
        if (getter == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_GetCurrentStress",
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
            "BaroTurbo_Sparse_GetOwnInvCount",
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
        il.Emit(OpCodes.Brtrue_S, lblZero);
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
            "BaroTurbo_Sparse_GetOwnInvAt",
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

    private static IEnumerable<CodeInstruction> Transpile_Reactor_Update(IEnumerable<CodeInstruction> instructions)
    {
        return TranspileReactorTempOut(instructions, out reactorUpdateTranspilerApplied);
    }

    private static IEnumerable<CodeInstruction> Transpile_Reactor_UpdateBroken(IEnumerable<CodeInstruction> instructions)
    {
        return TranspileReactorTempOut(instructions, out reactorBrokenTranspilerApplied);
    }

    private static List<CodeInstruction> TranspileReactorTempOut(IEnumerable<CodeInstruction> instructions, out bool applied)
    {
        applied = false;
        var codes = new List<CodeInstruction>(instructions);
        FieldInfo? fItem = AccessTools.Field(typeof(ItemComponent), "item");
        FieldInfo? fTemp = AccessTools.Field(typeof(Reactor), "temperature");
        MethodInfo? mIntToStr = AccessTools.Method(typeof(int), nameof(int.ToString), Type.EmptyTypes);
        MethodInfo? mSendSig = AccessTools.Method(typeof(Item), nameof(Item.SendSignal), new[] { typeof(string), typeof(string) });
        MethodInfo? mHelper = AccessTools.Method(typeof(MapEntitySparseLoopOpt), nameof(SendReactorTemperatureOut), new[] { typeof(Reactor) });
        if (fItem == null || fTemp == null || mIntToStr == null || mSendSig == null || mHelper == null)
        {
            return codes;
        }

        for (int i = 0; i <= codes.Count - 12; i++)
        {
            if (codes[i].opcode == OpCodes.Ldarg_0 &&
                codes[i + 1].opcode == OpCodes.Ldfld && ReferenceEquals(codes[i + 1].operand, fItem) &&
                codes[i + 2].opcode == OpCodes.Ldarg_0 &&
                codes[i + 3].opcode == OpCodes.Ldfld && ReferenceEquals(codes[i + 3].operand, fTemp) &&
                codes[i + 4].opcode == OpCodes.Ldc_R4 && codes[i + 4].operand is float fVal && fVal == 100.0f &&
                codes[i + 5].opcode == OpCodes.Mul &&
                codes[i + 6].opcode == OpCodes.Conv_I4 &&
                codes[i + 7].IsStloc() &&
                (codes[i + 8].opcode == OpCodes.Ldloca_S || codes[i + 8].opcode == OpCodes.Ldloca) &&
                codes[i + 9].opcode == OpCodes.Call && ReferenceEquals(codes[i + 9].operand, mIntToStr) &&
                codes[i + 10].opcode == OpCodes.Ldstr && codes[i + 10].operand is string s && s == "temperature_out" &&
                codes[i + 11].opcode == OpCodes.Callvirt && ReferenceEquals(codes[i + 11].operand, mSendSig))
            {
                bool innerClean = true;
                for (int k = i + 1; k <= i + 11; k++)
                {
                    if (codes[k].labels.Count > 0 || codes[k].blocks.Count > 0)
                    {
                        innerClean = false;
                        break;
                    }
                }
                if (!innerClean) { continue; }

                var ldSelf = new CodeInstruction(OpCodes.Ldarg_0);
                ldSelf.labels.AddRange(codes[i].labels);
                ldSelf.blocks.AddRange(codes[i].blocks);
                codes.RemoveRange(i, 12);
                codes.Insert(i, ldSelf);
                codes.Insert(i + 1, new CodeInstruction(OpCodes.Call, mHelper));
                applied = true;
                break;
            }
        }
        return codes;
    }

    private static IEnumerable<CodeInstruction> Transpile_Steering_Update(IEnumerable<CodeInstruction> instructions)
    {
        steeringTranspilerApplied = false;
        var codes = new List<CodeInstruction>(instructions);
        FieldInfo? fTargetVel = AccessTools.Field(typeof(Steering), "targetVelocity");
        FieldInfo? fVecX = AccessTools.Field(typeof(Vector2), nameof(Vector2.X));
        MethodInfo? mSendSig = AccessTools.Method(typeof(Item), nameof(Item.SendSignal), new[] { typeof(Signal), typeof(string) });
        MethodInfo? mHelper = AccessTools.Method(typeof(MapEntitySparseLoopOpt), nameof(SendSteeringSignalsCached), new[] { typeof(Steering) });
        if (fTargetVel == null || fVecX == null || mSendSig == null || mHelper == null)
        {
            return codes;
        }

        int startIdx = -1;
        for (int i = 0; i <= codes.Count - 4; i++)
        {
            if (codes[i].opcode == OpCodes.Ldarg_0 &&
                codes[i + 1].opcode == OpCodes.Ldflda && ReferenceEquals(codes[i + 1].operand, fTargetVel) &&
                codes[i + 2].opcode == OpCodes.Ldfld && ReferenceEquals(codes[i + 2].operand, fVecX) &&
                codes[i + 3].IsStloc())
            {
                int searchEnd = Math.Min(codes.Count, i + 40);
                for (int j = i + 4; j < searchEnd; j++)
                {
                    if (codes[j].opcode == OpCodes.Ldstr && codes[j].operand is string s && s == "velocity_x_out")
                    {
                        startIdx = i;
                        break;
                    }
                }
                if (startIdx >= 0) { break; }
            }
        }
        if (startIdx < 0 || codes[startIdx].blocks.Count > 0)
        {
            return codes;
        }

        int endIdx = -1;
        for (int i = startIdx + 20; i <= codes.Count - 2; i++)
        {
            if (codes[i].opcode == OpCodes.Ldstr && codes[i].operand is string s && s == "current_position_y" &&
                codes[i + 1].opcode == OpCodes.Callvirt && ReferenceEquals(codes[i + 1].operand, mSendSig))
            {
                endIdx = i + 1;
                break;
            }
        }
        if (endIdx < 0)
        {
            return codes;
        }

        int blockDepth = 0;
        var innerLabels = new HashSet<Label>();
        for (int k = startIdx + 1; k <= endIdx; k++)
        {
            var blks = codes[k].blocks;
            for (int b = 0; b < blks.Count; b++)
            {
                if (blks[b].blockType == ExceptionBlockType.BeginExceptionBlock) { blockDepth++; }
                else if (blks[b].blockType == ExceptionBlockType.EndExceptionBlock)
                {
                    blockDepth--;
                    if (blockDepth < 0) { return codes; }
                }
            }
            var lbls = codes[k].labels;
            for (int l = 0; l < lbls.Count; l++) { innerLabels.Add(lbls[l]); }
        }
        if (blockDepth != 0)
        {
            return codes;
        }

        for (int j = 0; j < codes.Count; j++)
        {
            if (j >= startIdx && j <= endIdx) { continue; }
            object? op = codes[j].operand;
            if (op is Label targetLbl && innerLabels.Contains(targetLbl))
            {
                return codes;
            }
            if (op is Label[] switchLbls)
            {
                for (int s = 0; s < switchLbls.Length; s++)
                {
                    if (innerLabels.Contains(switchLbls[s])) { return codes; }
                }
            }
        }

        var replSelf = new CodeInstruction(OpCodes.Ldarg_0);
        replSelf.labels.AddRange(codes[startIdx].labels);
        codes.RemoveRange(startIdx, endIdx - startIdx + 1);
        codes.Insert(startIdx, replSelf);
        codes.Insert(startIdx + 1, new CodeInstruction(OpCodes.Call, mHelper));
        steeringTranspilerApplied = true;
        return codes;
    }

    private static WdStepDelegate? BuildWdStepFast(Type wdT)
    {
        FieldInfo? fDelay = AccessTools.Field(wdT, "stateSwitchDelay");
        FieldInfo? fInWater = AccessTools.Field(wdT, "isInWater");
        FieldInfo? fOut = AccessTools.Field(wdT, "output");
        FieldInfo? fFalseOut = AccessTools.Field(wdT, "falseOutput");
        FieldInfo? fPrevPct = AccessTools.Field(wdT, "prevSentWaterPercentageValue");
        FieldInfo? fPctSig = AccessTools.Field(wdT, "waterPercentageSignal");
        MethodInfo? mHullSurface = AccessTools.PropertyGetter(typeof(Hull), nameof(Hull.Surface));
        MethodInfo? mIntToString = AccessTools.Method(typeof(int), nameof(int.ToString), Type.EmptyTypes);
        if (fDelay == null || fInWater == null || fOut == null || fFalseOut == null ||
            fPrevPct == null || fPctSig == null || mHullSurface == null || mIntToString == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_WdStepFast",
            typeof(void),
            new[]
            {
                typeof(ItemComponent), typeof(bool), typeof(Hull), typeof(int), typeof(float), typeof(float),
                typeof(string).MakeByRefType(), typeof(string).MakeByRefType(), typeof(bool)
            },
            wdT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locWd = il.DeclareLocal(wdT);
        LocalBuilder locDelay = il.DeclareLocal(typeof(float));
        LocalBuilder locIsInW = il.DeclareLocal(typeof(bool));
        LocalBuilder locPrevState = il.DeclareLocal(typeof(bool));

        Label lblCheckWater = il.DefineLabel();
        Label lblCheckHullSurf = il.DefineLabel();
        Label lblComparePrev = il.DefineLabel();
        Label lblAfterDelay = il.DefineLabel();
        Label lblUseFalseOut = il.DefineLabel();
        Label lblStoreSigOut = il.DefineLabel();
        Label lblSkipPct = il.DefineLabel();
        Label lblStorePct = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, wdT);
        il.Emit(OpCodes.Stloc, locWd);

        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldfld, fDelay);
        il.Emit(OpCodes.Stloc, locDelay);

        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldfld, fInWater);
        il.Emit(OpCodes.Stloc, locIsInW);

        il.Emit(OpCodes.Ldloc, locDelay);
        il.Emit(OpCodes.Ldc_R4, 0.0f);
        il.Emit(OpCodes.Ble_Un_S, lblCheckWater);

        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldloc, locDelay);
        il.Emit(OpCodes.Ldarg_S, (byte)5);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stfld, fDelay);
        il.Emit(OpCodes.Br_S, lblAfterDelay);

        il.MarkLabel(lblCheckWater);
        il.Emit(OpCodes.Ldloc, locIsInW);
        il.Emit(OpCodes.Stloc, locPrevState);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIsInW);

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brfalse_S, lblCheckHullSurf);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locIsInW);
        il.Emit(OpCodes.Br_S, lblComparePrev);

        il.MarkLabel(lblCheckHullSurf);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Brfalse_S, lblComparePrev);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble_S, lblComparePrev);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Callvirt, mHullSurface);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Ble_Un_S, lblComparePrev);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locIsInW);

        il.MarkLabel(lblComparePrev);
        il.Emit(OpCodes.Ldloc, locPrevState);
        il.Emit(OpCodes.Ldloc, locIsInW);
        il.Emit(OpCodes.Beq_S, lblAfterDelay);
        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldloc, locIsInW);
        il.Emit(OpCodes.Stfld, fInWater);
        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldc_R4, 1.0f);
        il.Emit(OpCodes.Stfld, fDelay);

        il.MarkLabel(lblAfterDelay);
        il.Emit(OpCodes.Ldarg_S, (byte)6);
        il.Emit(OpCodes.Ldloc, locIsInW);
        il.Emit(OpCodes.Brfalse_S, lblUseFalseOut);
        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldfld, fOut);
        il.Emit(OpCodes.Br_S, lblStoreSigOut);

        il.MarkLabel(lblUseFalseOut);
        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldfld, fFalseOut);

        il.MarkLabel(lblStoreSigOut);
        il.Emit(OpCodes.Stind_Ref);

        il.Emit(OpCodes.Ldarg_S, (byte)8);
        il.Emit(OpCodes.Brfalse_S, lblSkipPct);

        Label lblRecomputePct = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldfld, fPrevPct);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Bne_Un_S, lblRecomputePct);
        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldfld, fPctSig);
        il.Emit(OpCodes.Brtrue_S, lblStorePct);

        il.MarkLabel(lblRecomputePct);
        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Stfld, fPrevPct);
        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldarga_S, (byte)3);
        il.Emit(OpCodes.Call, mIntToString);
        il.Emit(OpCodes.Stfld, fPctSig);

        il.MarkLabel(lblStorePct);
        il.Emit(OpCodes.Ldarg_S, (byte)7);
        il.Emit(OpCodes.Ldloc, locWd);
        il.Emit(OpCodes.Ldfld, fPctSig);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblSkipPct);
        il.Emit(OpCodes.Ldarg_S, (byte)7);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ret);

        return (WdStepDelegate)dm.CreateDelegate(typeof(WdStepDelegate));
    }

    private static Func<ItemComponent, int>? BuildDelayGetQueueCount(Type delayT, FieldInfo qField)
    {
        MethodInfo? getCount = AccessTools.PropertyGetter(qField.FieldType, "Count");
        if (getCount == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_DelayGetQueueCount",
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
        MethodInfo? sendDirectM = AccessTools.Method(typeof(MapEntitySparseLoopOpt), nameof(SendSignalDirectFast), new[] { typeof(Item), typeof(Signal), typeof(Connection) });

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
            "BaroTurbo_Sparse_DelayStepAndSend",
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

        Label lblMulti = il.DefineLabel();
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
        il.Emit(OpCodes.Bne_Un_S, lblMulti);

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
        il.Emit(OpCodes.Ble_S, lblWhileBody);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblMulti);
        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qGetEnum);
        il.Emit(OpCodes.Stloc, locEnum);
        il.Emit(OpCodes.Br_S, lblDecCheck);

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
        il.Emit(OpCodes.Brtrue_S, lblDecBody);

        il.Emit(OpCodes.Ldloca, locEnum);
        il.Emit(OpCodes.Call, enumDispose);

        il.Emit(OpCodes.Br_S, lblWhileCheck);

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
        il.Emit(OpCodes.Bgt_S, lblExit);

        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Ldloca, locDummy);
        il.Emit(OpCodes.Callvirt, qTryDequeue);
        il.Emit(OpCodes.Pop);

        il.MarkLabel(lblWhileCheck);
        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qGetCount);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble_S, lblExit);

        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qPeek);
        il.Emit(OpCodes.Stloc, locElem);
        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Ldfld, fTimer);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble_S, lblWhileBody);

        il.MarkLabel(lblExit);
        il.Emit(OpCodes.Ret);
        return (Action<ItemComponent, Connection>)dm.CreateDelegate(typeof(Action<ItemComponent, Connection>));
    }

    private static DelayRecvSteadyDelegate? BuildDelayRecvSteady(Type delayT, FieldInfo qField)
    {
        Type qType = qField.FieldType;
        Type elemType = qType.GetGenericArguments()[0];
        FieldInfo? fQSize = AccessTools.Field(delayT, "signalQueueSize");
        FieldInfo? fDelayTicks = AccessTools.Field(delayT, "delayTicks");
        FieldInfo? fPrev = AccessTools.Field(delayT, "prevQueuedSignal");
        MethodInfo? mResetSig = AccessTools.PropertyGetter(delayT, "ResetWhenSignalReceived");
        MethodInfo? mResetDiff = AccessTools.PropertyGetter(delayT, "ResetWhenDifferentSignalReceived");
        MethodInfo? qCount = AccessTools.PropertyGetter(qType, "Count");
        MethodInfo? qPeek = AccessTools.Method(qType, "Peek", Type.EmptyTypes);
        FieldInfo? fSignal = AccessTools.Field(elemType, "Signal");
        FieldInfo? fTimer = AccessTools.Field(elemType, "SendTimer");
        FieldInfo? fDur = AccessTools.Field(elemType, "SendDuration");
        FieldInfo? fSigVal = AccessTools.Field(typeof(Signal), nameof(Signal.value));
        FieldInfo? fSigStr = AccessTools.Field(typeof(Signal), nameof(Signal.strength));
        MethodInfo? mStrEq = AccessTools.Method(typeof(string), "op_Equality", new[] { typeof(string), typeof(string) });
        MethodInfo? mNearlyEq = AccessTools.Method(typeof(MathUtils), nameof(MathUtils.NearlyEqual), new[] { typeof(float), typeof(float), typeof(float) });

        if (fQSize == null || fDelayTicks == null || fPrev == null || mResetSig == null || mResetDiff == null ||
            qCount == null || qPeek == null || fSignal == null || fTimer == null || fDur == null ||
            fSigVal == null || fSigStr == null || mStrEq == null || mNearlyEq == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_DelayRecvSteady",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(Signal), typeof(string) },
            delayT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locD = il.DeclareLocal(delayT);
        LocalBuilder locQ = il.DeclareLocal(qType);
        LocalBuilder locPrev = il.DeclareLocal(elemType);

        Label lblNotSignalIn = il.DefineLabel();
        Label lblCheckPrev = il.DefineLabel();
        Label lblIncDur = il.DefineLabel();
        Label lblReturnTrue = il.DefineLabel();
        Label lblReturnFalse = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldstr, "signal_in");
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brfalse, lblNotSignalIn);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, delayT);
        il.Emit(OpCodes.Stloc, locD);

        il.Emit(OpCodes.Ldloc, locD);
        il.Emit(OpCodes.Ldfld, qField);
        il.Emit(OpCodes.Stloc, locQ);

        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qCount);
        il.Emit(OpCodes.Ldloc, locD);
        il.Emit(OpCodes.Ldfld, fQSize);
        il.Emit(OpCodes.Bge, lblReturnTrue);

        il.Emit(OpCodes.Ldloc, locD);
        il.Emit(OpCodes.Callvirt, mResetSig);
        il.Emit(OpCodes.Brtrue, lblReturnFalse);

        il.Emit(OpCodes.Ldloc, locD);
        il.Emit(OpCodes.Callvirt, mResetDiff);
        il.Emit(OpCodes.Brfalse_S, lblCheckPrev);
        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qCount);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble_S, lblCheckPrev);
        il.Emit(OpCodes.Ldloc, locQ);
        il.Emit(OpCodes.Callvirt, qPeek);
        il.Emit(OpCodes.Ldflda, fSignal);
        il.Emit(OpCodes.Ldfld, fSigVal);
        il.Emit(OpCodes.Ldarga_S, (byte)1);
        il.Emit(OpCodes.Ldfld, fSigVal);
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brfalse, lblReturnFalse);

        il.MarkLabel(lblCheckPrev);
        il.Emit(OpCodes.Ldloc, locD);
        il.Emit(OpCodes.Ldfld, fPrev);
        il.Emit(OpCodes.Stloc, locPrev);
        il.Emit(OpCodes.Ldloc, locPrev);
        il.Emit(OpCodes.Brfalse, lblReturnFalse);

        il.Emit(OpCodes.Ldloc, locPrev);
        il.Emit(OpCodes.Ldflda, fSignal);
        il.Emit(OpCodes.Ldfld, fSigVal);
        il.Emit(OpCodes.Ldarga_S, (byte)1);
        il.Emit(OpCodes.Ldfld, fSigVal);
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brfalse, lblReturnFalse);

        il.Emit(OpCodes.Ldloc, locPrev);
        il.Emit(OpCodes.Ldflda, fSignal);
        il.Emit(OpCodes.Ldfld, fSigStr);
        il.Emit(OpCodes.Ldarga_S, (byte)1);
        il.Emit(OpCodes.Ldfld, fSigStr);
        il.Emit(OpCodes.Ldc_R4, 0.0001f);
        il.Emit(OpCodes.Call, mNearlyEq);
        il.Emit(OpCodes.Brfalse, lblReturnFalse);

        il.Emit(OpCodes.Ldloc, locPrev);
        il.Emit(OpCodes.Ldfld, fTimer);
        il.Emit(OpCodes.Ldloc, locPrev);
        il.Emit(OpCodes.Ldfld, fDur);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldloc, locD);
        il.Emit(OpCodes.Ldfld, fDelayTicks);
        il.Emit(OpCodes.Beq_S, lblIncDur);

        il.Emit(OpCodes.Ldloc, locPrev);
        il.Emit(OpCodes.Ldfld, fTimer);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Bgt, lblReturnFalse);
        il.Emit(OpCodes.Ldloc, locPrev);
        il.Emit(OpCodes.Ldfld, fDur);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble, lblReturnFalse);

        il.MarkLabel(lblIncDur);
        il.Emit(OpCodes.Ldloc, locPrev);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, fDur);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stfld, fDur);

        il.MarkLabel(lblReturnTrue);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNotSignalIn);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldstr, "set_delay");
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblReturnFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (DelayRecvSteadyDelegate)dm.CreateDelegate(typeof(DelayRecvSteadyDelegate));
    }

    private static BoolOpUpdateDelegate? BuildBoolOpUpdateFast(Type boolOpT)
    {
        FieldInfo? fTimeSince = AccessTools.Field(boolOpT, "timeSinceReceived");
        FieldInfo? fTimeFrame = AccessTools.Field(boolOpT, "timeFrame");
        FieldInfo? fSenders = AccessTools.Field(boolOpT, "signalSender");
        FieldInfo? fOut = AccessTools.Field(boolOpT, "output");
        FieldInfo? fFalseOut = AccessTools.Field(boolOpT, "falseOutput");
        MethodInfo? mGetOut = AccessTools.Method(boolOpT, "GetOutput", new[] { typeof(int) });
        MethodInfo? mSetIsActive = AccessTools.PropertySetter(typeof(ItemComponent), nameof(ItemComponent.IsActive));
        MethodInfo? mIsNullOrEmpty = AccessTools.Method(typeof(string), nameof(string.IsNullOrEmpty), new[] { typeof(string) });
        if (fTimeSince == null || fTimeFrame == null || fSenders == null || fOut == null ||
            fFalseOut == null || mGetOut == null || mSetIsActive == null || mIsNullOrEmpty == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_BoolOpUpdate",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(float), typeof(string).MakeByRefType(), typeof(Character).MakeByRefType(), typeof(bool).MakeByRefType() },
            boolOpT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locBo = il.DeclareLocal(boolOpT);
        LocalBuilder locArr = il.DeclareLocal(typeof(float[]));
        LocalBuilder locTf = il.DeclareLocal(typeof(float));
        LocalBuilder locRecv = il.DeclareLocal(typeof(int));
        LocalBuilder locAllOut = il.DeclareLocal(typeof(bool));
        LocalBuilder locI = il.DeclareLocal(typeof(int));
        LocalBuilder locState = il.DeclareLocal(typeof(bool));
        LocalBuilder locSig = il.DeclareLocal(typeof(string));
        LocalBuilder locSenders = il.DeclareLocal(typeof(Character[]));

        Label lblLoopCheck = il.DefineLabel();
        Label lblLoopBody = il.DefineLabel();
        Label lblTimedOut = il.DefineLabel();
        Label lblFalseOut = il.DefineLabel();
        Label lblAfterSig = il.DefineLabel();
        Label lblHasSig = il.DefineLabel();
        Label lblRetNoSig = il.DefineLabel();
        Label lblSenderDone = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, boolOpT);
        il.Emit(OpCodes.Stloc, locBo);

        il.Emit(OpCodes.Ldloc, locBo);
        il.Emit(OpCodes.Ldfld, fTimeSince);
        il.Emit(OpCodes.Stloc, locArr);

        il.Emit(OpCodes.Ldloc, locBo);
        il.Emit(OpCodes.Ldfld, fTimeFrame);
        il.Emit(OpCodes.Stloc, locTf);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locRecv);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locAllOut);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locI);
        il.Emit(OpCodes.Br_S, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldelem_R4);
        il.Emit(OpCodes.Ldloc, locTf);
        il.Emit(OpCodes.Bgt_Un_S, lblTimedOut);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locAllOut);
        il.Emit(OpCodes.Ldloc, locRecv);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locRecv);

        il.MarkLabel(lblTimedOut);
        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldelem_R4);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stelem_R4);

        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Blt_S, lblLoopBody);

        il.Emit(OpCodes.Ldloc, locBo);
        il.Emit(OpCodes.Ldloc, locRecv);
        il.Emit(OpCodes.Callvirt, mGetOut);
        il.Emit(OpCodes.Stloc, locState);

        il.Emit(OpCodes.Ldloc, locState);
        il.Emit(OpCodes.Brfalse_S, lblFalseOut);
        il.Emit(OpCodes.Ldloc, locBo);
        il.Emit(OpCodes.Ldfld, fOut);
        il.Emit(OpCodes.Br_S, lblAfterSig);

        il.MarkLabel(lblFalseOut);
        il.Emit(OpCodes.Ldloc, locBo);
        il.Emit(OpCodes.Ldfld, fFalseOut);

        il.MarkLabel(lblAfterSig);
        il.Emit(OpCodes.Stloc, locSig);

        il.Emit(OpCodes.Ldloc, locSig);
        il.Emit(OpCodes.Call, mIsNullOrEmpty);
        il.Emit(OpCodes.Brfalse_S, lblHasSig);

        il.Emit(OpCodes.Ldloc, locState);
        il.Emit(OpCodes.Brtrue_S, lblRetNoSig);
        il.Emit(OpCodes.Ldloc, locAllOut);
        il.Emit(OpCodes.Brfalse_S, lblRetNoSig);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Callvirt, mSetIsActive);

        il.MarkLabel(lblRetNoSig);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stind_I1);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblHasSig);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, locSig);
        il.Emit(OpCodes.Stind_Ref);

        il.Emit(OpCodes.Ldloc, locBo);
        il.Emit(OpCodes.Ldfld, fSenders);
        il.Emit(OpCodes.Stloc, locSenders);

        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldloc, locSenders);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brtrue_S, lblSenderDone);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldloc, locSenders);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldelem_Ref);

        il.MarkLabel(lblSenderDone);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Ldloc, locState);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ldloc, locAllOut);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Stind_I1);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        return (BoolOpUpdateDelegate)dm.CreateDelegate(typeof(BoolOpUpdateDelegate));
    }

    private static BoolOpRecvDelegate? BuildBoolOpRecvFast(Type boolOpT)
    {
        FieldInfo? fTimeSince = AccessTools.Field(boolOpT, "timeSinceReceived");
        FieldInfo? fSenders = AccessTools.Field(boolOpT, "signalSender");
        FieldInfo? fSigVal = AccessTools.Field(typeof(Signal), nameof(Signal.value));
        FieldInfo? fSigSender = AccessTools.Field(typeof(Signal), nameof(Signal.sender));
        MethodInfo? mStrEq = AccessTools.Method(typeof(string), "op_Equality", new[] { typeof(string), typeof(string) });
        MethodInfo? mSetIsActive = AccessTools.PropertySetter(typeof(ItemComponent), nameof(ItemComponent.IsActive));
        if (fTimeSince == null || fSenders == null || fSigVal == null || fSigSender == null || mStrEq == null || mSetIsActive == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_BoolOpRecv",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(Signal), typeof(string) },
            boolOpT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locBo = il.DeclareLocal(boolOpT);
        LocalBuilder locIdx = il.DeclareLocal(typeof(int));
        Label lblCheckIn2 = il.DefineLabel();
        Label lblDoIdx = il.DefineLabel();
        Label lblRetTrue = il.DefineLabel();
        Label lblRetFalse = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldstr, "signal_in1");
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brfalse_S, lblCheckIn2);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br_S, lblDoIdx);

        il.MarkLabel(lblCheckIn2);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldstr, "signal_in2");
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brfalse_S, lblRetFalse);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblDoIdx);
        il.Emit(OpCodes.Ldarga_S, (byte)1);
        il.Emit(OpCodes.Ldfld, fSigVal);
        il.Emit(OpCodes.Ldstr, "0");
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brtrue_S, lblRetTrue);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, boolOpT);
        il.Emit(OpCodes.Stloc, locBo);

        il.Emit(OpCodes.Ldloc, locBo);
        il.Emit(OpCodes.Ldfld, fTimeSince);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldc_R4, 0.0f);
        il.Emit(OpCodes.Stelem_R4);

        il.Emit(OpCodes.Ldloc, locBo);
        il.Emit(OpCodes.Ldfld, fSenders);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldarga_S, (byte)1);
        il.Emit(OpCodes.Ldfld, fSigSender);
        il.Emit(OpCodes.Stelem_Ref);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Callvirt, mSetIsActive);

        il.MarkLabel(lblRetTrue);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblRetFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (BoolOpRecvDelegate)dm.CreateDelegate(typeof(BoolOpRecvDelegate));
    }

    private static NotRecvDelegate? BuildNotRecvFast(Type notT)
    {
        FieldInfo? fRecv = AccessTools.Field(notT, "signalReceived");
        MethodInfo? mStrEq = AccessTools.Method(typeof(string), "op_Equality", new[] { typeof(string), typeof(string) });
        MethodInfo? mIsNullOrEmpty = AccessTools.Method(typeof(string), nameof(string.IsNullOrEmpty), new[] { typeof(string) });
        if (fRecv == null || mStrEq == null || mIsNullOrEmpty == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_NotRecv",
            typeof(void),
            new[] { typeof(ItemComponent), typeof(string), typeof(string).MakeByRefType() },
            notT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblOne = il.DefineLabel();
        Label lblStore = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, notT);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stfld, fRecv);

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, mIsNullOrEmpty);
        il.Emit(OpCodes.Brtrue_S, lblOne);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldstr, "0");
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brtrue_S, lblOne);

        il.Emit(OpCodes.Ldstr, "0");
        il.Emit(OpCodes.Br_S, lblStore);

        il.MarkLabel(lblOne);
        il.Emit(OpCodes.Ldstr, "1");

        il.MarkLabel(lblStore);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ret);
        return (NotRecvDelegate)dm.CreateDelegate(typeof(NotRecvDelegate));
    }

    private static SigCheckRecvDelegate? BuildSigCheckRecvFast(Type scT)
    {
        MethodInfo? mGetTarget = AccessTools.PropertyGetter(scT, "TargetSignal");
        FieldInfo? fOut = AccessTools.Field(scT, "output");
        FieldInfo? fFalseOut = AccessTools.Field(scT, "falseOutput");
        MethodInfo? mStrEq = AccessTools.Method(typeof(string), "op_Equality", new[] { typeof(string), typeof(string) });
        if (mGetTarget == null || fOut == null || fFalseOut == null || mStrEq == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_SigCheckRecv",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(string), typeof(string), typeof(string).MakeByRefType() },
            scT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locSc = il.DeclareLocal(scT);
        Label lblNotIn = il.DefineLabel();
        Label lblFalse = il.DefineLabel();
        Label lblStore = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldstr, "signal_in");
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brfalse_S, lblNotIn);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, scT);
        il.Emit(OpCodes.Stloc, locSc);

        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloc, locSc);
        il.Emit(OpCodes.Callvirt, mGetTarget);
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brfalse_S, lblFalse);

        il.Emit(OpCodes.Ldloc, locSc);
        il.Emit(OpCodes.Ldfld, fOut);
        il.Emit(OpCodes.Br_S, lblStore);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldloc, locSc);
        il.Emit(OpCodes.Ldfld, fFalseOut);

        il.MarkLabel(lblStore);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNotIn);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (SigCheckRecvDelegate)dm.CreateDelegate(typeof(SigCheckRecvDelegate));
    }

#if CLIENT
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool NeedsClientHullProjUpdate(Hull hull, bool isClientNet)
    {
        float wv = HullWaterVolume(hull);
        float bottom = hull.Rect.Y - hull.Rect.Height;
        if (wv > 0.0f || HullDrawSurface(hull) != bottom)
        {
            return true;
        }
        if (!isClientNet)
        {
            return false;
        }
        var getDecalCount = getHullRemoteDecalsCount;
        return getDecalCount == null ||
               HullServerUpdateDelay(hull) > 0.0f ||
               HullNetworkUpdatePending(hull) ||
               HullRemoteFireSources(hull) != null ||
               HullRemoteBackgroundSections(hull).Count > 0 ||
               getDecalCount(hull) > 0;
    }

    internal static bool CanFastWireRegister => canFastWireRegister;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void RegisterWireSignalFast(Wire wire, Connection source, Color color, float nowUnpaused)
    {
        WireLastReceivedSignal(wire) = new Wire.VisualSignal(
            nowUnpaused,
            color,
            ReferenceEquals(source, wire.Connections[0]) ? 1 : -1);
    }

    private static Color[] BuildSingleDigitWireColors()
    {
        var arr = new Color[8];
        for (int d = 2; d <= 9; d++)
        {
            arr[d - 2] = EvalWireGradient(d);
        }
        return arr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Color EvalWireGradient(float floatValue)
    {
        float t = Math.Abs(floatValue / 200.0f);
        if (!float.IsFinite(t)) { return Color.Purple; }
        if (t <= 0.0f) { return WireDataSignalColors[0]; }
        if (t >= 1.0f) { return WireDataSignalColors[5]; }
        float scaledT = t * 5.0f;
        int idx = (int)scaledT;
        int nextIdx = idx + 1;
        if (nextIdx > 5) { nextIdx = 5; }
        return Color.Lerp(WireDataSignalColors[idx], WireDataSignalColors[nextIdx], scaledT - idx);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Color GetWireSignalColorFast(string? val)
    {
        if (string.IsNullOrEmpty(val)) { return Color.LightBlue; }
        if (val.Length == 1)
        {
            char c = val[0];
            if (c == '0') { return Color.Red; }
            if (c == '1') { return Color.LightGreen; }
            if ((uint)(c - '2') <= ('9' - '2')) { return SingleDigitWireColors[c - '2']; }
            if (c < 128) { return Color.LightBlue; }
        }
        return GetWireSignalColorCachedOrParse(val);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Color GetWireSignalColorCachedOrParse(string val)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        WireColorCacheSlot[]? cache = wireColorCache;
        if (cache != null)
        {
            if (!ReferenceEquals(cachedWireSignalCulture, culture))
            {
                Array.Clear(cache, 0, cache.Length);
                cachedWireSignalCulture = culture;
            }
            int slot = val.GetHashCode() & 255;
            ref WireColorCacheSlot entry = ref cache[slot];
            string? cachedStr = entry.Str;
            if (cachedStr != null && (ReferenceEquals(cachedStr, val) || string.Equals(cachedStr, val, StringComparison.Ordinal)))
            {
                return entry.Color;
            }
            Color computed = ComputeWireSignalColor(val, culture);
            entry.Str = val;
            entry.Color = computed;
            return computed;
        }
        return ComputeWireSignalColor(val, culture);
    }

    private static Color ComputeWireSignalColor(string val, CultureInfo culture)
    {
        int start = 0;
        int len = val.Length;
        bool neg = false;
        if (val[0] == '-')
        {
            if (culture.NumberFormat.NegativeSign == "-" && len >= 2 && len <= 8)
            {
                neg = true;
                start = 1;
            }
            else
            {
                goto SlowParse;
            }
        }
        else if (len > 7)
        {
            goto SlowParse;
        }

        int acc = 0;
        for (int i = start; i < len; i++)
        {
            uint d = (uint)(val[i] - '0');
            if (d > 9u) { goto SlowParse; }
            acc = acc * 10 + (int)d;
        }
        return EvalWireGradient(neg ? -acc : acc);

    SlowParse:
        if (float.TryParse(val, out float floatValue))
        {
            return EvalWireGradient(floatValue);
        }
        return Color.LightBlue;
    }

    private static Func<T, int>? BuildGetListCount<T>(FieldInfo listField, string name)
    {
        if (listField.IsStatic ||
            !listField.FieldType.IsGenericType ||
            listField.FieldType.GetGenericTypeDefinition() != typeof(List<>))
        {
            BaroTurboPlugin.LogWarning($"Field type mismatch for {typeof(T).Name}.{listField.Name}: actual {listField.FieldType.FullName}, expected List<>.");
            return null;
        }
        MethodInfo? countGet = AccessTools.PropertyGetter(listField.FieldType, "Count");
        if (countGet == null || countGet.ReturnType != typeof(int)) { return null; }

        var dm = new DynamicMethod(name, typeof(int), new[] { typeof(T) }, typeof(T), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblNull = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, listField);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblNull);
        il.Emit(OpCodes.Callvirt, countGet);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNull);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        return (Func<T, int>)dm.CreateDelegate(typeof(Func<T, int>));
    }

    private static Action<T>? BuildClearListField<T>(FieldInfo listField, string name)
    {
        MethodInfo? clearM = AccessTools.Method(listField.FieldType, "Clear", Type.EmptyTypes);
        if (clearM == null) { return null; }

        var dm = new DynamicMethod(name, typeof(void), new[] { typeof(T) }, typeof(T), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, listField);
        il.Emit(OpCodes.Callvirt, clearM);
        il.Emit(OpCodes.Ret);
        return (Action<T>)dm.CreateDelegate(typeof(Action<T>));
    }
#endif

    private static Func<ItemContainer, int>? BuildGetContainerContainedVersion(FieldInfo containedItemsField)
    {
        Type listType = containedItemsField.FieldType;
        FieldInfo? verField = AccessTools.Field(listType, "_version");
        if (verField == null || verField.FieldType != typeof(int))
        {
            return null;
        }
        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_GetContainerContainedVersion",
            typeof(int),
            new[] { typeof(ItemContainer) },
            typeof(ItemContainer),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, containedItemsField);
        il.Emit(OpCodes.Ldfld, verField);
        il.Emit(OpCodes.Ret);
        return (Func<ItemContainer, int>)dm.CreateDelegate(typeof(Func<ItemContainer, int>));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int TryParseSignalSlot(string connName) =>
        connName == "signal_in1" ? 0 : connName == "signal_in2" ? 1 : -1;

    private static bool TryParseGreaterFloat(string? s, out float value) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static Func<ItemComponent, TField>? BuildCompFieldGetter<TField>(Type compType, string fieldName)
    {
        FieldInfo? field = AccessTools.Field(compType, fieldName);
        if (field == null || field.FieldType != typeof(TField)) { return null; }
        ParameterExpression pComp = Expression.Parameter(typeof(ItemComponent), "c");
        return Expression.Lambda<Func<ItemComponent, TField>>(
            Expression.Field(Expression.Convert(pComp, compType), field), pComp).Compile();
    }

    private static Action<ItemComponent, TField>? BuildCompFieldSetter<TField>(Type compType, string fieldName)
    {
        FieldInfo? field = AccessTools.Field(compType, fieldName);
        if (field == null || field.FieldType != typeof(TField)) { return null; }
        ParameterExpression pComp = Expression.Parameter(typeof(ItemComponent), "c");
        ParameterExpression pVal = Expression.Parameter(typeof(TField), "v");
        return Expression.Lambda<Action<ItemComponent, TField>>(
            Expression.Assign(Expression.Field(Expression.Convert(pComp, compType), field), pVal), pComp, pVal).Compile();
    }

    private static EqualsRecvDelegate? BuildEqualsRecvFast(Type eqT)
    {
        var getRecvSig = BuildCompFieldGetter<string[]>(eqT, "receivedSignal");
        var getTimeSince = BuildCompFieldGetter<float[]>(eqT, "timeSinceReceived");
        var getSenders = BuildCompFieldGetter<Character[]>(eqT, "signalSender");
        if (getRecvSig == null || getTimeSince == null || getSenders == null) { return null; }

        return (comp, signal, connName) =>
        {
            int slot = TryParseSignalSlot(connName);
            if (slot >= 0)
            {
                getRecvSig(comp)[slot] = signal.value;
                getTimeSince(comp)[slot] = 0.0f;
                getSenders(comp)[slot] = signal.sender;
                return RecvFastResult.HandledWake;
            }
            return connName == "set_output" || connName == "set_falseoutput"
                ? RecvFastResult.Fallback
                : RecvFastResult.Handled;
        };
    }

    private static GreaterRecvDelegate? BuildGreaterRecvFast(Type grT, Type eqT)
    {
        var getRecvSig = BuildCompFieldGetter<string[]>(eqT, "receivedSignal");
        var getTimeSince = BuildCompFieldGetter<float[]>(eqT, "timeSinceReceived");
        var setRecv1 = BuildCompFieldSetter<float>(grT, "receivedValue1");
        var setRecv2 = BuildCompFieldSetter<float>(grT, "receivedValue2");
        if (getRecvSig == null || getTimeSince == null || setRecv1 == null || setRecv2 == null) { return null; }

        return (comp, sigVal, connName) =>
        {
            int slot = TryParseSignalSlot(connName);
            if (slot >= 0)
            {
                string[] recvSig = getRecvSig(comp);
                string? prev = recvSig[slot];
                if (prev == null || prev != sigVal)
                {
                    TryParseGreaterFloat(sigVal, out float parsed);
                    if (slot == 0) { setRecv1(comp, parsed); }
                    else { setRecv2(comp, parsed); }
                    recvSig[slot] = sigVal!;
                }
                getTimeSince(comp)[slot] = 0.0f;
                return RecvFastResult.HandledWake;
            }
            return connName == "set_output" || connName == "set_falseoutput"
                ? RecvFastResult.Fallback
                : RecvFastResult.Handled;
        };
    }

    private static Action<ItemComponent>? BuildGreaterClearRecvCache(Type eqT)
    {
        var getRecvSig = BuildCompFieldGetter<string[]>(eqT, "receivedSignal");
        if (getRecvSig == null) { return null; }
        return comp =>
        {
            string[] arr = getRecvSig(comp);
            arr[0] = null!;
            arr[1] = null!;
        };
    }

    private static Func<PropertyConditional, Identifier[]>? BuildExtractCondTags(FieldInfo attrTagsField)
    {
        Type immArrType = attrTagsField.FieldType;
        if (!immArrType.IsValueType) { return null; }
        MethodInfo? immGetIsDefault = AccessTools.PropertyGetter(immArrType, "IsDefault");
        MethodInfo? immGetLength = AccessTools.PropertyGetter(immArrType, "Length");
        MethodInfo? immGetItem = AccessTools.Method(immArrType, "get_Item", new[] { typeof(int) });
        MethodInfo? arrayEmpty = typeof(Array).GetMethod(nameof(Array.Empty), BindingFlags.Public | BindingFlags.Static)
            ?.MakeGenericMethod(typeof(Identifier));
        if (immGetIsDefault == null || immGetLength == null || immGetItem == null || arrayEmpty == null ||
            immGetIsDefault.ReturnType != typeof(bool) || immGetLength.ReturnType != typeof(int) ||
            immGetItem.ReturnType != typeof(Identifier))
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_ExtractCondTags",
            typeof(Identifier[]),
            new[] { typeof(PropertyConditional) },
            typeof(PropertyConditional),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locArr = il.DeclareLocal(immArrType);
        LocalBuilder locLen = il.DeclareLocal(typeof(int));
        LocalBuilder locResult = il.DeclareLocal(typeof(Identifier[]));
        LocalBuilder locIdx = il.DeclareLocal(typeof(int));
        Label lblEmpty = il.DefineLabel();
        Label lblLoopBody = il.DefineLabel();
        Label lblLoopCheck = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, attrTagsField);
        il.Emit(OpCodes.Stloc, locArr);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetIsDefault);
        il.Emit(OpCodes.Brtrue_S, lblEmpty);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetLength);
        il.Emit(OpCodes.Stloc, locLen);

        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble_S, lblEmpty);

        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Newarr, typeof(Identifier));
        il.Emit(OpCodes.Stloc, locResult);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br_S, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloc, locResult);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Call, immGetItem);
        il.Emit(OpCodes.Stelem, typeof(Identifier));

        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Blt_S, lblLoopBody);

        il.Emit(OpCodes.Ldloc, locResult);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblEmpty);
        il.Emit(OpCodes.Call, arrayEmpty);
        il.Emit(OpCodes.Ret);

        return (Func<PropertyConditional, Identifier[]>)dm.CreateDelegate(typeof(Func<PropertyConditional, Identifier[]>));
    }

    private static EqualsStepDelegate? BuildEqualsStepFast(Type eqT)
    {
        FieldInfo? fTimeSince = AccessTools.Field(eqT, "timeSinceReceived");
        FieldInfo? fTimeFrame = AccessTools.Field(eqT, "timeFrame");
        FieldInfo? fRecvSig = AccessTools.Field(eqT, "receivedSignal");
        FieldInfo? fVal1 = AccessTools.Field(eqT, "value1");
        FieldInfo? fVal2 = AccessTools.Field(eqT, "value2");
        FieldInfo? fOut = AccessTools.Field(eqT, "output");
        FieldInfo? fFalseOut = AccessTools.Field(eqT, "falseOutput");
        FieldInfo? fSenders = AccessTools.Field(eqT, "signalSender");
        MethodInfo? mStrIsNullOrEmpty = AccessTools.Method(typeof(string), nameof(string.IsNullOrEmpty), new[] { typeof(string) });
        MethodInfo? mStrEq = AccessTools.Method(typeof(string), "op_Equality", new[] { typeof(string), typeof(string) });

        if (fTimeSince == null || fTimeSince.FieldType != typeof(float[]) ||
            fTimeFrame == null || fTimeFrame.FieldType != typeof(float) ||
            fRecvSig == null || fRecvSig.FieldType != typeof(string[]) ||
            fVal1 == null || fVal1.FieldType != typeof(string) ||
            fVal2 == null || fVal2.FieldType != typeof(string) ||
            fOut == null || fOut.FieldType != typeof(string) ||
            fFalseOut == null || fFalseOut.FieldType != typeof(string) ||
            fSenders == null || fSenders.FieldType != typeof(Character[]) ||
            mStrIsNullOrEmpty == null || mStrEq == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_EqualsStepFast",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(float), typeof(string).MakeByRefType(), typeof(Character).MakeByRefType(), typeof(bool).MakeByRefType() },
            eqT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locEq = il.DeclareLocal(eqT);
        LocalBuilder locTs = il.DeclareLocal(typeof(float[]));
        LocalBuilder locTf = il.DeclareLocal(typeof(float));
        LocalBuilder locRs = il.DeclareLocal(typeof(string[]));
        LocalBuilder locSend = il.DeclareLocal(typeof(bool));
        LocalBuilder locI = il.DeclareLocal(typeof(int));
        LocalBuilder locVal = il.DeclareLocal(typeof(string));
        LocalBuilder locOut = il.DeclareLocal(typeof(string));
        LocalBuilder locSnd = il.DeclareLocal(typeof(Character));

        Label lblLoopCheck = il.DefineLabel();
        Label lblLoopBody = il.DefineLabel();
        Label lblElse = il.DefineLabel();
        Label lblCheckI1 = il.DefineLabel();
        Label lblInc = il.DefineLabel();
        Label lblAfterLoop = il.DefineLabel();
        Label lblFalseOut = il.DefineLabel();
        Label lblHaveOut = il.DefineLabel();
        Label lblHaveSender = il.DefineLabel();
        Label lblNoSend = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, eqT);
        il.Emit(OpCodes.Stloc, locEq);

        il.Emit(OpCodes.Ldloc, locEq);
        il.Emit(OpCodes.Ldfld, fTimeSince);
        il.Emit(OpCodes.Stloc, locTs);

        il.Emit(OpCodes.Ldloc, locEq);
        il.Emit(OpCodes.Ldfld, fTimeFrame);
        il.Emit(OpCodes.Stloc, locTf);

        il.Emit(OpCodes.Ldloc, locEq);
        il.Emit(OpCodes.Ldfld, fRecvSig);
        il.Emit(OpCodes.Stloc, locRs);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locSend);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locI);
        il.Emit(OpCodes.Br, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloc, locTs);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldelem_R4);
        il.Emit(OpCodes.Ldloc, locTf);
        il.Emit(OpCodes.Bgt_S, lblElse);

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locSend);
        il.Emit(OpCodes.Br_S, lblInc);

        il.MarkLabel(lblElse);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Brtrue_S, lblCheckI1);

        il.Emit(OpCodes.Ldloc, locEq);
        il.Emit(OpCodes.Ldfld, fVal1);
        il.Emit(OpCodes.Stloc, locVal);
        il.Emit(OpCodes.Ldloc, locVal);
        il.Emit(OpCodes.Call, mStrIsNullOrEmpty);
        il.Emit(OpCodes.Brtrue_S, lblInc);
        il.Emit(OpCodes.Ldloc, locRs);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, locVal);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locSend);
        il.Emit(OpCodes.Br_S, lblInc);

        il.MarkLabel(lblCheckI1);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Bne_Un_S, lblInc);
        il.Emit(OpCodes.Ldloc, locEq);
        il.Emit(OpCodes.Ldfld, fVal2);
        il.Emit(OpCodes.Stloc, locVal);
        il.Emit(OpCodes.Ldloc, locVal);
        il.Emit(OpCodes.Call, mStrIsNullOrEmpty);
        il.Emit(OpCodes.Brtrue_S, lblInc);
        il.Emit(OpCodes.Ldloc, locRs);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldloc, locVal);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locSend);

        il.MarkLabel(lblInc);
        il.Emit(OpCodes.Ldloc, locTs);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locTs);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldelem_R4);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stelem_R4);

        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locTs);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Blt, lblLoopBody);

        il.MarkLabel(lblAfterLoop);
        il.Emit(OpCodes.Ldloc, locSend);
        il.Emit(OpCodes.Brfalse_S, lblNoSend);

        il.Emit(OpCodes.Ldloc, locRs);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Ldloc, locRs);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Call, mStrEq);
        il.Emit(OpCodes.Brfalse_S, lblFalseOut);

        il.Emit(OpCodes.Ldloc, locEq);
        il.Emit(OpCodes.Ldfld, fOut);
        il.Emit(OpCodes.Stloc, locOut);
        il.Emit(OpCodes.Br_S, lblHaveOut);

        il.MarkLabel(lblFalseOut);
        il.Emit(OpCodes.Ldloc, locEq);
        il.Emit(OpCodes.Ldfld, fFalseOut);
        il.Emit(OpCodes.Stloc, locOut);

        il.MarkLabel(lblHaveOut);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, locOut);
        il.Emit(OpCodes.Stind_Ref);

        il.Emit(OpCodes.Ldloc, locEq);
        il.Emit(OpCodes.Ldfld, fSenders);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stloc, locSnd);
        il.Emit(OpCodes.Ldloc, locSnd);
        il.Emit(OpCodes.Brtrue_S, lblHaveSender);
        il.Emit(OpCodes.Ldloc, locEq);
        il.Emit(OpCodes.Ldfld, fSenders);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stloc, locSnd);

        il.MarkLabel(lblHaveSender);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldloc, locSnd);
        il.Emit(OpCodes.Stind_Ref);

        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stind_I1);

        il.Emit(OpCodes.Ldloc, locOut);
        il.Emit(OpCodes.Call, mStrIsNullOrEmpty);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNoSend);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stind_I1);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (EqualsStepDelegate)dm.CreateDelegate(typeof(EqualsStepDelegate));
    }

    private static GreaterStepDelegate? BuildGreaterStepFast(Type grT, Type eqT)
    {
        FieldInfo? fTimeSince = AccessTools.Field(eqT, "timeSinceReceived");
        FieldInfo? fTimeFrame = AccessTools.Field(eqT, "timeFrame");
        FieldInfo? fVal1 = AccessTools.Field(eqT, "value1");
        FieldInfo? fVal2 = AccessTools.Field(eqT, "value2");
        FieldInfo? fOut = AccessTools.Field(eqT, "output");
        FieldInfo? fFalseOut = AccessTools.Field(eqT, "falseOutput");
        FieldInfo? fRecv1 = AccessTools.Field(grT, "receivedValue1");
        FieldInfo? fRecv2 = AccessTools.Field(grT, "receivedValue2");
        FieldInfo? fFixed1 = AccessTools.Field(grT, "fixedValue1");
        FieldInfo? fFixed2 = AccessTools.Field(grT, "fixedValue2");
        MethodInfo? mStrIsNullOrEmpty = AccessTools.Method(typeof(string), nameof(string.IsNullOrEmpty), new[] { typeof(string) });

        if (fTimeSince == null || fTimeSince.FieldType != typeof(float[]) ||
            fTimeFrame == null || fTimeFrame.FieldType != typeof(float) ||
            fVal1 == null || fVal1.FieldType != typeof(string) ||
            fVal2 == null || fVal2.FieldType != typeof(string) ||
            fOut == null || fOut.FieldType != typeof(string) ||
            fFalseOut == null || fFalseOut.FieldType != typeof(string) ||
            fRecv1 == null || fRecv1.FieldType != typeof(float) ||
            fRecv2 == null || fRecv2.FieldType != typeof(float) ||
            fFixed1 == null || fFixed1.FieldType != typeof(float) ||
            fFixed2 == null || fFixed2.FieldType != typeof(float) ||
            mStrIsNullOrEmpty == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_GreaterStepFast",
            typeof(bool),
            new[] { typeof(ItemComponent), typeof(float), typeof(string).MakeByRefType(), typeof(bool).MakeByRefType() },
            grT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locGr = il.DeclareLocal(grT);
        LocalBuilder locTs = il.DeclareLocal(typeof(float[]));
        LocalBuilder locTf = il.DeclareLocal(typeof(float));
        LocalBuilder locV1 = il.DeclareLocal(typeof(float));
        LocalBuilder locV2 = il.DeclareLocal(typeof(float));
        LocalBuilder locSend = il.DeclareLocal(typeof(bool));
        LocalBuilder locI = il.DeclareLocal(typeof(int));
        LocalBuilder locOut = il.DeclareLocal(typeof(string));

        Label lblLoopCheck = il.DefineLabel();
        Label lblLoopBody = il.DefineLabel();
        Label lblElse = il.DefineLabel();
        Label lblCheckI1 = il.DefineLabel();
        Label lblInc = il.DefineLabel();
        Label lblFalseOut = il.DefineLabel();
        Label lblHaveOut = il.DefineLabel();
        Label lblNoSend = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, grT);
        il.Emit(OpCodes.Stloc, locGr);

        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fTimeSince);
        il.Emit(OpCodes.Stloc, locTs);

        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fTimeFrame);
        il.Emit(OpCodes.Stloc, locTf);

        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fRecv1);
        il.Emit(OpCodes.Stloc, locV1);

        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fRecv2);
        il.Emit(OpCodes.Stloc, locV2);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locSend);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locI);
        il.Emit(OpCodes.Br, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloc, locTs);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldelem_R4);
        il.Emit(OpCodes.Ldloc, locTf);
        il.Emit(OpCodes.Bgt_S, lblElse);

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locSend);
        il.Emit(OpCodes.Br_S, lblInc);

        il.MarkLabel(lblElse);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Brtrue_S, lblCheckI1);

        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fVal1);
        il.Emit(OpCodes.Call, mStrIsNullOrEmpty);
        il.Emit(OpCodes.Brtrue_S, lblInc);
        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fFixed1);
        il.Emit(OpCodes.Stloc, locV1);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locSend);
        il.Emit(OpCodes.Br_S, lblInc);

        il.MarkLabel(lblCheckI1);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Bne_Un_S, lblInc);
        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fVal2);
        il.Emit(OpCodes.Call, mStrIsNullOrEmpty);
        il.Emit(OpCodes.Brtrue_S, lblInc);
        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fFixed2);
        il.Emit(OpCodes.Stloc, locV2);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, locSend);

        il.MarkLabel(lblInc);
        il.Emit(OpCodes.Ldloc, locTs);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locTs);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldelem_R4);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stelem_R4);

        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locI);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locI);
        il.Emit(OpCodes.Ldloc, locTs);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Blt, lblLoopBody);

        il.Emit(OpCodes.Ldloc, locSend);
        il.Emit(OpCodes.Brfalse_S, lblNoSend);

        il.Emit(OpCodes.Ldloc, locV1);
        il.Emit(OpCodes.Ldloc, locV2);
        il.Emit(OpCodes.Ble_Un_S, lblFalseOut);

        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fOut);
        il.Emit(OpCodes.Stloc, locOut);
        il.Emit(OpCodes.Br_S, lblHaveOut);

        il.MarkLabel(lblFalseOut);
        il.Emit(OpCodes.Ldloc, locGr);
        il.Emit(OpCodes.Ldfld, fFalseOut);
        il.Emit(OpCodes.Stloc, locOut);

        il.MarkLabel(lblHaveOut);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, locOut);
        il.Emit(OpCodes.Stind_Ref);

        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stind_I1);

        il.Emit(OpCodes.Ldloc, locOut);
        il.Emit(OpCodes.Call, mStrIsNullOrEmpty);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNoSend);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stind_I1);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (GreaterStepDelegate)dm.CreateDelegate(typeof(GreaterStepDelegate));
    }

    private static MeleePreCheckDelegate? BuildMeleePreCheckFast(Type meleeT)
    {
        FieldInfo? fImpactQ = AccessTools.Field(meleeT, "impactQueue");
        FieldInfo? fHitting = AccessTools.Field(meleeT, "hitting");
        FieldInfo? fReloadTimer = AccessTools.Field(meleeT, "reloadTimer");
        FieldInfo? fHitPos = AccessTools.Field(meleeT, "hitPos");
        if (fImpactQ == null || fImpactQ.FieldType.IsValueType ||
            fHitting == null || fHitting.FieldType != typeof(bool) ||
            fReloadTimer == null || fReloadTimer.FieldType != typeof(float) ||
            fHitPos == null || fHitPos.FieldType != typeof(float))
        {
            return null;
        }
        MethodInfo? qCount = AccessTools.PropertyGetter(fImpactQ.FieldType, "Count");
        MethodInfo? qClear = AccessTools.Method(fImpactQ.FieldType, "Clear", Type.EmptyTypes);
        if (qCount == null || qCount.ReturnType != typeof(int) || qClear == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_Sparse_MeleePreCheckFast",
            typeof(int),
            new[] { typeof(Holdable), typeof(float), typeof(bool), typeof(bool), typeof(bool) },
            meleeT,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locMw = il.DeclareLocal(meleeT);
        LocalBuilder locRel = il.DeclareLocal(typeof(float));
        Label lblBodyEnabled = il.DefineLabel();
        Label lblIsHeld = il.DefineLabel();
        Label lblFallback = il.DefineLabel();
        Label lblRelOk = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, meleeT);
        il.Emit(OpCodes.Stloc, locMw);

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Brtrue_S, lblBodyEnabled);
        il.Emit(OpCodes.Ldloc, locMw);
        il.Emit(OpCodes.Ldfld, fImpactQ);
        il.Emit(OpCodes.Callvirt, qClear);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblBodyEnabled);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Brtrue_S, lblIsHeld);
        il.Emit(OpCodes.Br_S, lblFallback);

        il.MarkLabel(lblIsHeld);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Brtrue_S, lblFallback);

        il.Emit(OpCodes.Ldloc, locMw);
        il.Emit(OpCodes.Ldfld, fHitting);
        il.Emit(OpCodes.Brtrue_S, lblFallback);

        il.Emit(OpCodes.Ldloc, locMw);
        il.Emit(OpCodes.Ldfld, fImpactQ);
        il.Emit(OpCodes.Callvirt, qCount);
        il.Emit(OpCodes.Brtrue_S, lblFallback);

        il.Emit(OpCodes.Ldloc, locMw);
        il.Emit(OpCodes.Ldfld, fReloadTimer);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stloc, locRel);
        il.Emit(OpCodes.Ldloc, locRel);
        il.Emit(OpCodes.Ldc_R4, 0.0f);
        il.Emit(OpCodes.Bge_Un_S, lblRelOk);
        il.Emit(OpCodes.Ldc_R4, 0.0f);
        il.Emit(OpCodes.Stloc, locRel);
        il.MarkLabel(lblRelOk);

        il.Emit(OpCodes.Ldloc, locMw);
        il.Emit(OpCodes.Ldloc, locRel);
        il.Emit(OpCodes.Stfld, fReloadTimer);

        il.Emit(OpCodes.Ldloc, locMw);
        il.Emit(OpCodes.Ldc_R4, 0.0f);
        il.Emit(OpCodes.Stfld, fHitPos);

        il.Emit(OpCodes.Ldc_I4_2);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblFallback);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (MeleePreCheckDelegate)dm.CreateDelegate(typeof(MeleePreCheckDelegate));
    }

    private static void BindTurretChargingStateAccessors()
    {
        FieldInfo? fState = AccessTools.Field(typeof(Turret), "currentChargingState");
        if (fState == null || !fState.FieldType.IsEnum || Enum.GetUnderlyingType(fState.FieldType) != typeof(int))
        {
            return;
        }

        var dmGet = new DynamicMethod(
            "BaroTurbo_Sparse_TurretGetChargingState",
            typeof(int),
            new[] { typeof(Turret) },
            typeof(Turret),
            skipVisibility: true);
        ILGenerator ilGet = dmGet.GetILGenerator();
        ilGet.Emit(OpCodes.Ldarg_0);
        ilGet.Emit(OpCodes.Ldfld, fState);
        ilGet.Emit(OpCodes.Ret);
        turretGetChargingState = (Func<Turret, int>)dmGet.CreateDelegate(typeof(Func<Turret, int>));

        var dmSet = new DynamicMethod(
            "BaroTurbo_Sparse_TurretSetChargingState",
            typeof(void),
            new[] { typeof(Turret), typeof(int) },
            typeof(Turret),
            skipVisibility: true);
        ILGenerator ilSet = dmSet.GetILGenerator();
        ilSet.Emit(OpCodes.Ldarg_0);
        ilSet.Emit(OpCodes.Ldarg_1);
        ilSet.Emit(OpCodes.Stfld, fState);
        ilSet.Emit(OpCodes.Ret);
        turretSetChargingState = (Action<Turret, int>)dmSet.CreateDelegate(typeof(Action<Turret, int>));
    }

    private static void BindSteerTransducerAccessors()
    {
        steerSonarField = AccessTools.Field(typeof(Steering), "sonar");
        Type? sonarT = steerSonarField is { IsStatic: false } ? steerSonarField.FieldType : null;
        sonarUseTransducersProp = sonarT != null ? AccessTools.Property(sonarT, "UseTransducers") : null;
        sonarCenterOnTransducersProp = sonarT != null ? AccessTools.Property(sonarT, "CenterOnTransducers") : null;
        sonarConnectedTransducersField = sonarT != null ? AccessTools.Field(sonarT, "connectedTransducers") : null;
        Type? elemT = sonarConnectedTransducersField?.FieldType is { IsGenericType: true } lt &&
                      lt.GetGenericTypeDefinition() == typeof(List<>)
            ? lt.GetGenericArguments()[0]
            : null;
        connectedTransducerField = elemT != null ? AccessTools.Field(elemT, "Transducer") : null;
        steerTransducerAccessReady =
            steerSonarField != null &&
            sonarUseTransducersProp != null &&
            sonarCenterOnTransducersProp != null &&
            sonarConnectedTransducersField != null &&
            connectedTransducerField != null;
    }

    private static bool TryGetSteerTransducerCenter(Steering steering, out Vector2 avgWorldPos)
    {
        avgWorldPos = default;
        object? sonar = steerSonarField?.GetValue(steering);
        if (sonar == null ||
            sonarUseTransducersProp?.GetValue(sonar) is not true ||
            sonarCenterOnTransducersProp?.GetValue(sonar) is not true ||
            sonarConnectedTransducersField?.GetValue(sonar) is not System.Collections.IList list)
        {
            return false;
        }
        int count = list.Count;
        if (count <= 0) { return false; }
        Vector2 sum = Vector2.Zero;
        for (int i = 0; i < count; i++)
        {
            if (connectedTransducerField?.GetValue(list[i]) is ItemComponent transducer)
            {
                sum += transducer.Item.WorldPosition;
            }
        }
        avgWorldPos = sum / count;
        return true;
    }
}
