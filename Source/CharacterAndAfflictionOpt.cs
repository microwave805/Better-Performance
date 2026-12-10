using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
#if CLIENT
using FarseerPhysics;
#endif
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class CharacterAndAfflictionOpt : ITurboModule
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "aiChatMessageQueue")]
    private static extern ref List<AIChatMessage>? CharAiChatMessageQueue(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevAiChatMessages")]
    private static extern ref Dictionary<Identifier, float>? CharPrevAiChatMessages(Character c);

    private static Func<AfflictionPrefab.Effect, int>? getResistanceForLen;
    private static Func<AfflictionPrefab.Effect, Identifier, Identifier, bool>? matchesResistanceFor;
    private static Func<AfflictionPrefab.Effect, LimbType, bool>? matchesResistanceLimb;

    private static AccessTools.FieldRef<Character, Dictionary<StatTypes, float>>? charStatValuesRef;
    private static AccessTools.FieldRef<Character, Dictionary<StatTypes, float>>? charWearableStatValuesRef;
    private static AccessTools.FieldRef<Character, List<Character.Attacker>>? charLastAttackersRef;
    private static AccessTools.FieldRef<CharacterInventory, Dictionary<InvSlotType, List<Inventory.ItemSlot>>>? charInvSlotsByTypeRef;
    private static AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]>? inventorySlotsRef;
    private static AccessTools.FieldRef<Inventory.ItemSlot, List<Item>>? itemSlotItemsRef;
    private static Func<Holdable, StatTypes, float>? getHoldableStatValue;
    private static Func<ItemComponent, RelatedItem, IdCard, bool>? itemCompCheckIdCardAccess;

    private static Func<CharacterHealth, ActionType, Func<Affliction, ActionType, bool>, bool>? anyAfflictionAction;
    private static Func<CharacterHealth, Identifier, Func<Affliction, Identifier, bool>, bool>? anyAfflictionIdentifier;
    private static Func<AfflictionPrefab.Effect, ActionType, bool>? effectHasStatusEffect;
    private static readonly Func<Affliction, ActionType, bool> afflictionHasStatusEffect = AfflictionHasStatusEffect;
    private static readonly Func<Affliction, Identifier, bool> afflictionMatchesType = static (aff, type) => aff.Prefab.AfflictionType == type;
    private static bool afflictionsAccessorsInitialized;

#if CLIENT
    private static Func<Controller, Character?, bool, bool>? controllerCanPutSelectedCharacterInside;

    private sealed class ControllerMsgCache
    {
        public byte Mode;
        public string? RawMsg;
        public LanguageIdentifier Language;
        public int LanguageVersion;
        public LocalizedString? DisplayMsg;
        public WeakReference<Character>? LastControlled;
    }

    private static ConditionalWeakTable<Controller, ControllerMsgCache>? controllerMsgCache;
    private static FieldInfo? hudBrokenItemsField;
    private static List<Item>? hudBrokenItemsList;
    private static AccessTools.FieldRef<CharacterHealth, Affliction>? charHealthPressureAfflictionRef;
    private static AccessTools.FieldRef<CharacterHealth, Affliction>? charHealthOxygenLowAfflictionRef;
    private static AccessTools.FieldRef<CharacterHealth, List<Affliction>>? charHealthStatusIconsRef;
    private static AccessTools.FieldRef<CharacterHealth, Dictionary<AfflictionPrefab, float>>? charHealthStatusIconVisibleTimeRef;
    private static Func<Barotrauma.Sounds.SoundManager, object?>? soundMgrCategoryModifiersGetter;
    private static Func<object, Identifier, float, int, bool>? soundMgrIsCategoryGainUnchanged;
    private static AccessTools.FieldRef<HashSet<Inventory.SlotReference>>? invHighlightedSubSlotsRef;
    private static AccessTools.FieldRef<List<Inventory.SlotReference>>? charInvHideSubInventoriesRef;
    private static AccessTools.FieldRef<Inventory.SlotReference?>? invSelectedSlotRef;
    private static AccessTools.FieldRef<CharacterInventory, Character>? charInvCharacterRef;
    private static AccessTools.FieldRef<Inventory, int>? invCapacityRef;
    private static AccessTools.FieldRef<Inventory, VisualSlot[]>? invVisualSlotsRef;
    private static AccessTools.FieldRef<Item, HashSet<InvSlotType>>? itemAllowedSlotsRef;
    private static Action<CharacterInventory, Inventory.SlotReference, float, Camera, List<Inventory.SlotReference>, bool>? charInvShowSubInventory;
    private static Func<Inventory, int, Inventory?>? invGetSubInventory;
    private static readonly List<Inventory.SlotReference> pruneSubSlotScratch = new(8);

    private sealed class StatusIconTooltipCacheEntry
    {
        public AfflictionPrefab? Prefab;
        public byte Kind;
        public uint ColorPacked;
        public int StrengthBucket;
        public LanguageIdentifier Language;
        public int LanguageVersion;
        public RichString? CachedToolTip;
    }

    private static readonly LocalizedString?[] cachedPlusCountTexts = new LocalizedString?[65];
    private static ConditionalWeakTable<GUIButton, StrongBox<int>>? hiddenCountCache;
    private static ConditionalWeakTable<GUIComponent, StatusIconTooltipCacheEntry>? statusIconTooltipCache;
#endif

    private static bool patched;
    private static int patchedCount;
    private static bool controlTranspilerApplied;
    private static bool updateTranspilerApplied;
    private static bool charHealthUpdateTranspilerApplied;
    private static bool charHealthReduceTranspilerApplied;
    private static MethodInfo? trackedUpdateAiChatMessages;
    private static bool canFastUpdateAiChatMessages;
#if CLIENT
    private static bool invUpdateSlotTranspilerApplied;
    private static bool equipButtonTranspilerApplied;
    private static bool hudBrokenItemsTranspilerApplied;
    private static bool statusHudTranspilerApplied;
    private static bool statusHudRemoveIconsReplaced;
    private static bool controlLocalTranspilerApplied;
    private static bool charInvUpdateTranspilerApplied;
    private static bool charInvSlotInputTranspilerApplied;
    private static bool gameScreenUpdateTranspilerApplied;
    private static bool soundCategoryGainPatched;
#endif

    internal static long ResistanceChecks;
    internal static long ResistanceEmptyFastExits;
    internal static long StatValueCalls;
    internal static long SavedStatValueCalls;
    internal static long AfflictionEffectsSkipped;
    internal static long ControlEquippedItemCalls;
    internal static long MovingInventoryTransformUpdates;
    internal static long UpdateAttackersCalls;
    internal static long UpdateAttackersEmptyFastExits;
    internal static long AiChatMessagesEmptyFastExits;
    internal static long CharacterHealthTargetLimbLookups;
    internal static long SkippedNullAttackerReduceAbility;
    internal static long SkippedRemoteSightRange;
    internal static long SkippedRemoteSoundRange;
    internal static long IsInteractableCalls;
    internal static long HasRequiredItemsCalls;
    internal static long HasAccessCalls;
#if CLIENT
    internal static long SkippedControllerUpdateMsg;
    internal static long SkippedInventoryDualHoldChecks;
    internal static long SkippedEquipButtonDualHoldChecks;
    internal static long BrokenItemScans;
    internal static long StatusHudTooltipCacheHits;
    internal static long StatusHudTooltipCacheMisses;
    internal static long StatusHudHiddenCountCacheHits;
    internal static long StatusHudRemoveIconsCalls;
    internal static long ControlLocalAimOffsetCalls;
    internal static long ControlLocalAimOffsetSkipped;
    internal static long CharInvPruneCalls;
    internal static long GameScreenEquippedHudCalls;
    internal static long SoundCategoryGainNoOpSkips;
#endif

    public string Name => "CharacterAndAfflictionOpt";
    public int PatchedCount => patchedCount;
    internal static bool ControlTranspilerApplied => controlTranspilerApplied;
    internal static bool UpdateTranspilerApplied => updateTranspilerApplied;
    internal static bool CharHealthUpdateTranspilerApplied => charHealthUpdateTranspilerApplied;
    internal static bool CharHealthReduceTranspilerApplied => charHealthReduceTranspilerApplied;
#if CLIENT
    internal static bool InvUpdateSlotTranspilerApplied => invUpdateSlotTranspilerApplied;
    internal static bool EquipButtonTranspilerApplied => equipButtonTranspilerApplied;
    internal static bool HudBrokenItemsTranspilerApplied => hudBrokenItemsTranspilerApplied;
    internal static bool StatusHudTranspilerApplied => statusHudTranspilerApplied;
    internal static bool StatusHudRemoveIconsReplaced => statusHudRemoveIconsReplaced;
    internal static bool ControlLocalTranspilerApplied => controlLocalTranspilerApplied;
    internal static bool CharInvUpdateTranspilerApplied => charInvUpdateTranspilerApplied;
    internal static bool CharInvSlotInputTranspilerApplied => charInvSlotInputTranspilerApplied;
    internal static bool GameScreenUpdateTranspilerApplied => gameScreenUpdateTranspilerApplied;
    internal static bool SoundCategoryGainPatched => soundCategoryGainPatched;
#endif

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;
        controlTranspilerApplied = false;
        updateTranspilerApplied = false;
        charHealthUpdateTranspilerApplied = false;
        charHealthReduceTranspilerApplied = false;
#if CLIENT
        invUpdateSlotTranspilerApplied = false;
        equipButtonTranspilerApplied = false;
        hudBrokenItemsTranspilerApplied = false;
        statusHudTranspilerApplied = false;
        statusHudRemoveIconsReplaced = false;
        controlLocalTranspilerApplied = false;
        charInvUpdateTranspilerApplied = false;
        charInvSlotInputTranspilerApplied = false;
        gameScreenUpdateTranspilerApplied = false;
        soundCategoryGainPatched = false;
#endif

        try
        {
            FieldInfo? resForField = AccessTools.Field(typeof(AfflictionPrefab.Effect), nameof(AfflictionPrefab.Effect.ResistanceFor));
            FieldInfo? resLimbsField = AccessTools.Field(typeof(AfflictionPrefab.Effect), nameof(AfflictionPrefab.Effect.ResistanceLimbs));
            if (resForField != null && resLimbsField != null)
            {
                getResistanceForLen = BuildGetResistanceForLength(resForField);
                matchesResistanceFor = BuildMatchesResistanceFor(resForField);
                matchesResistanceLimb = BuildMatchesResistanceLimb(resLimbsField);
            }

            MethodInfo? mGetRes = AccessTools.Method(
                typeof(Affliction),
                nameof(Affliction.GetResistance),
                new[] { typeof(Identifier), typeof(LimbType) });

            if (mGetRes != null && getResistanceForLen != null && matchesResistanceFor != null && matchesResistanceLimb != null)
            {
                harmony.Patch(
                    mGetRes,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_Affliction_GetResistance)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (Affliction.GetResistance) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mGetSavedStat = AccessTools.Method(
                typeof(CharacterInfo),
                nameof(CharacterInfo.GetSavedStatValue),
                new[] { typeof(StatTypes) });
            if (mGetSavedStat != null)
            {
                harmony.Patch(
                    mGetSavedStat,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_CharacterInfo_GetSavedStatValue)) { priority = Priority.Last });
                count++;
            }

            charStatValuesRef = AccessTools.FieldRefAccess<Character, Dictionary<StatTypes, float>>("statValues");
            charWearableStatValuesRef = AccessTools.FieldRefAccess<Character, Dictionary<StatTypes, float>>("wearableStatValues");
            charInvSlotsByTypeRef = AccessTools.FieldRefAccess<CharacterInventory, Dictionary<InvSlotType, List<Inventory.ItemSlot>>>("slotsByType");
            inventorySlotsRef = AccessTools.FieldRefAccess<Inventory, Inventory.ItemSlot[]>("slots");
            itemSlotItemsRef = AccessTools.FieldRefAccess<Inventory.ItemSlot, List<Item>>("items");

            FieldInfo? holdableStatsField = AccessTools.Field(typeof(Holdable), nameof(Holdable.HoldableStatValues));
            if (holdableStatsField != null)
            {
                getHoldableStatValue = BuildGetHoldableStatValue(holdableStatsField);
            }

            MethodInfo? mGetStat = AccessTools.Method(
                typeof(Character),
                nameof(Character.GetStatValue),
                new[] { typeof(StatTypes), typeof(bool) });

            if (mGetStat != null &&
                charStatValuesRef != null &&
                charWearableStatValuesRef != null &&
                charInvSlotsByTypeRef != null &&
                itemSlotItemsRef != null &&
                getHoldableStatValue != null)
            {
                harmony.Patch(
                    mGetStat,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_Character_GetStatValue)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (GetStatValue) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mIsInteractable = AccessTools.Method(
                typeof(Item),
                nameof(Item.IsInteractable),
                new[] { typeof(Character), typeof(bool) });
            if (mIsInteractable != null && charInvSlotsByTypeRef != null && itemSlotItemsRef != null)
            {
                harmony.Patch(
                    mIsInteractable,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_Item_IsInteractable)) { priority = Priority.Last });
                count++;
            }

            MethodInfo? mCheckIdCard = AccessTools.Method(
                typeof(ItemComponent),
                "CheckIdCardAccess",
                new[] { typeof(RelatedItem), typeof(IdCard) });
            if (mCheckIdCard != null)
            {
                itemCompCheckIdCardAccess = (Func<ItemComponent, RelatedItem, IdCard, bool>)
                    Delegate.CreateDelegate(typeof(Func<ItemComponent, RelatedItem, IdCard, bool>), mCheckIdCard);
            }

            if (itemCompCheckIdCardAccess != null &&
                charInvSlotsByTypeRef != null &&
                inventorySlotsRef != null &&
                itemSlotItemsRef != null)
            {
                MethodInfo? mHasReq = AccessTools.Method(
                    typeof(ItemComponent),
                    nameof(ItemComponent.HasRequiredItems),
                    new[] { typeof(Character), typeof(bool), typeof(LocalizedString) });
                if (mHasReq != null)
                {
                    harmony.Patch(
                        mHasReq,
                        prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_ItemComponent_HasRequiredItems)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mHasAccess = AccessTools.Method(
                    typeof(ItemComponent),
                    nameof(ItemComponent.HasAccess),
                    new[] { typeof(Character) });
                if (mHasAccess != null)
                {
                    harmony.Patch(
                        mHasAccess,
                        prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_ItemComponent_HasAccess)) { priority = Priority.Last });
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (IsInteractable/HasRequiredItems) bind failed: {ex.Message}");
        }

        try
        {
            FieldInfo? statusEffectsField = AccessTools.Field(typeof(AfflictionPrefab.Effect), nameof(AfflictionPrefab.Effect.StatusEffects));
            if (statusEffectsField != null)
            {
                effectHasStatusEffect = BuildEffectHasStatusEffect(statusEffectsField);
            }

            MethodInfo? mApplyAffEffects = AccessTools.Method(
                typeof(CharacterHealth),
                nameof(CharacterHealth.ApplyAfflictionStatusEffects),
                new[] { typeof(ActionType) });

            if (mApplyAffEffects != null && EnsureAfflictionsAccessors() && anyAfflictionAction != null && effectHasStatusEffect != null)
            {
                harmony.Patch(
                    mApplyAffEffects,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_CharacterHealth_ApplyAfflictionStatusEffects)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (ApplyAfflictionStatusEffects) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mControl = AccessTools.Method(
                typeof(Character),
                nameof(Character.Control),
                new[] { typeof(float), typeof(Camera) });
            if (mControl != null &&
                inventorySlotsRef != null &&
                itemSlotItemsRef != null &&
                charInvSlotsByTypeRef != null)
            {
                controlTranspilerApplied = false;
                harmony.Patch(
                    mControl,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_Character_Control)));
                if (controlTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mControl.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            controlTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (Character.Control transpiler) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mUpdate = AccessTools.Method(
                typeof(Character),
                nameof(Character.Update),
                new[] { typeof(float), typeof(Camera) });
            if (mUpdate != null && inventorySlotsRef != null && itemSlotItemsRef != null)
            {
                updateTranspilerApplied = false;
                harmony.Patch(
                    mUpdate,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_Character_Update)));
                if (updateTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mUpdate.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            updateTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (Character.Update transpiler) bind failed: {ex.Message}");
        }

        try
        {
            charLastAttackersRef = AccessTools.FieldRefAccess<Character, List<Character.Attacker>>("lastAttackers");
            MethodInfo? mUpdateAttackers = AccessTools.Method(typeof(Character), "UpdateAttackers", new[] { typeof(float) });
            if (mUpdateAttackers != null && charLastAttackersRef != null)
            {
                harmony.Patch(
                    mUpdateAttackers,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_Character_UpdateAttackers)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (Character.UpdateAttackers) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mUpdateAiChat = AccessTools.Method(typeof(Character), "UpdateAIChatMessages", new[] { typeof(float) });
            if (mUpdateAiChat != null)
            {
                trackedUpdateAiChatMessages = mUpdateAiChat;
                harmony.Patch(
                    mUpdateAiChat,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_Character_UpdateAIChatMessages)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (Character.UpdateAIChatMessages) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mCharHealthUpdate = AccessTools.Method(typeof(CharacterHealth), nameof(CharacterHealth.Update), new[] { typeof(float) });
            if (mCharHealthUpdate != null)
            {
                charHealthUpdateTranspilerApplied = false;
                harmony.Patch(
                    mCharHealthUpdate,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_CharacterHealth_Update)));
                if (charHealthUpdateTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mCharHealthUpdate.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            charHealthUpdateTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (CharacterHealth.Update transpiler) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mReduceMatching = AccessTools.Method(
                typeof(CharacterHealth),
                "ReduceMatchingAfflictions",
                new[] { typeof(float), typeof(ActionType?), typeof(Character) });
            if (mReduceMatching != null)
            {
                charHealthReduceTranspilerApplied = false;
                harmony.Patch(
                    mReduceMatching,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_CharacterHealth_ReduceMatchingAfflictions)));
                if (charHealthReduceTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mReduceMatching.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            charHealthReduceTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (CharacterHealth.ReduceMatchingAfflictions transpiler) bind failed: {ex.Message}");
        }

#if CLIENT
        try
        {
            MethodInfo? mUpdateSight = AccessTools.Method(typeof(Character), "UpdateSightRange", new[] { typeof(float) });
            if (mUpdateSight != null)
            {
                harmony.Patch(
                    mUpdateSight,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_Character_UpdateSightRange)) { priority = Priority.Last });
                count++;
            }

            MethodInfo? mUpdateSound = AccessTools.Method(typeof(Character), "UpdateSoundRange", new[] { typeof(float) });
            if (mUpdateSound != null)
            {
                harmony.Patch(
                    mUpdateSound,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_Character_UpdateSoundRange)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (Sight/SoundRange) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mUpdateSlot = AccessTools.Method(
                typeof(Inventory),
                "UpdateSlot",
                new[] { typeof(VisualSlot), typeof(int), typeof(Item), typeof(bool) });
            if (mUpdateSlot != null)
            {
                invUpdateSlotTranspilerApplied = false;
                harmony.Patch(
                    mUpdateSlot,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_Inventory_UpdateSlot)));
                if (invUpdateSlotTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mUpdateSlot.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            invUpdateSlotTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (Inventory.UpdateSlot transpiler) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mHandleEquip = AccessTools.Method(
                typeof(CharacterInventory),
                "HandleButtonEquipStates",
                new[] { typeof(Item), typeof(VisualSlot), typeof(float) });
            if (mHandleEquip != null)
            {
                equipButtonTranspilerApplied = false;
                harmony.Patch(
                    mHandleEquip,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_CharacterInventory_HandleButtonEquipStates)));
                if (equipButtonTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mHandleEquip.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            equipButtonTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (CharacterInventory.HandleButtonEquipStates transpiler) bind failed: {ex.Message}");
        }

        try
        {
            hudBrokenItemsField = AccessTools.Field(typeof(CharacterHUD), "brokenItems");
            hudBrokenItemsList = null;
            MethodInfo? mHudUpdate = AccessTools.Method(
                typeof(CharacterHUD),
                nameof(CharacterHUD.Update),
                new[] { typeof(float), typeof(Character), typeof(Camera) });
            if (mHudUpdate != null && hudBrokenItemsField != null)
            {
                hudBrokenItemsTranspilerApplied = false;
                harmony.Patch(
                    mHudUpdate,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_CharacterHUD_Update)));
                if (hudBrokenItemsTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mHudUpdate.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            hudBrokenItemsTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (CharacterHUD.Update transpiler) bind failed: {ex.Message}");
        }

        try
        {
            charHealthPressureAfflictionRef = AccessTools.FieldRefAccess<CharacterHealth, Affliction>("pressureAffliction");
            charHealthOxygenLowAfflictionRef = AccessTools.FieldRefAccess<CharacterHealth, Affliction>("oxygenLowAffliction");
            charHealthStatusIconsRef = AccessTools.FieldRefAccess<CharacterHealth, List<Affliction>>("statusIcons");
            charHealthStatusIconVisibleTimeRef = AccessTools.FieldRefAccess<CharacterHealth, Dictionary<AfflictionPrefab, float>>("statusIconVisibleTime");
            MethodInfo? mStatusHud = AccessTools.Method(
                typeof(CharacterHealth),
                nameof(CharacterHealth.UpdateStatusHUD),
                new[] { typeof(float) });
            if (mStatusHud != null && charHealthPressureAfflictionRef != null && charHealthOxygenLowAfflictionRef != null)
            {
                statusHudTranspilerApplied = false;
                statusHudRemoveIconsReplaced = false;
                harmony.Patch(
                    mStatusHud,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_CharacterHealth_UpdateStatusHUD)));
                if (statusHudTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mStatusHud.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            statusHudTranspilerApplied = false;
            statusHudRemoveIconsReplaced = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (CharacterHealth.UpdateStatusHUD transpiler) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mControlLocal = AccessTools.Method(
                typeof(Character),
                nameof(Character.ControlLocalPlayer),
                new[] { typeof(float), typeof(Camera), typeof(bool) });
            if (mControlLocal != null && charInvSlotsByTypeRef != null && itemSlotItemsRef != null)
            {
                controlLocalTranspilerApplied = false;
                harmony.Patch(
                    mControlLocal,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_Character_ControlLocalPlayer)));
                if (controlLocalTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mControlLocal.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            controlLocalTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (Character.ControlLocalPlayer transpiler) bind failed: {ex.Message}");
        }

        try
        {
            FieldInfo? fHighlighted = AccessTools.Field(typeof(Inventory), "highlightedSubInventorySlots");
            FieldInfo? fHideSub = AccessTools.Field(typeof(CharacterInventory), "hideSubInventories");
            FieldInfo? fSelectedSlot = AccessTools.Field(typeof(Inventory), "selectedSlot");
            invHighlightedSubSlotsRef = fHighlighted != null ? AccessTools.StaticFieldRefAccess<HashSet<Inventory.SlotReference>>(fHighlighted) : null;
            charInvHideSubInventoriesRef = fHideSub != null ? AccessTools.StaticFieldRefAccess<List<Inventory.SlotReference>>(fHideSub) : null;
            invSelectedSlotRef = fSelectedSlot != null ? AccessTools.StaticFieldRefAccess<Inventory.SlotReference?>(fSelectedSlot) : null;
            charInvCharacterRef = AccessTools.FieldRefAccess<CharacterInventory, Character>("character");
            invCapacityRef = AccessTools.FieldRefAccess<Inventory, int>("capacity");
            invVisualSlotsRef = AccessTools.FieldRefAccess<Inventory, VisualSlot[]>("visualSlots");
            itemAllowedSlotsRef = AccessTools.FieldRefAccess<Item, HashSet<InvSlotType>>("allowedSlots");

            MethodInfo? mShowSubInv = AccessTools.Method(
                typeof(CharacterInventory),
                "ShowSubInventory",
                new[] { typeof(Inventory.SlotReference), typeof(float), typeof(Camera), typeof(List<Inventory.SlotReference>), typeof(bool) });
            if (mShowSubInv != null)
            {
                charInvShowSubInventory = (Action<CharacterInventory, Inventory.SlotReference, float, Camera, List<Inventory.SlotReference>, bool>)
                    Delegate.CreateDelegate(
                        typeof(Action<CharacterInventory, Inventory.SlotReference, float, Camera, List<Inventory.SlotReference>, bool>),
                        mShowSubInv);
            }

            MethodInfo? mGetSubInv = AccessTools.Method(typeof(Inventory), "GetSubInventory", new[] { typeof(int) });
            if (mGetSubInv != null)
            {
                invGetSubInventory = (Func<Inventory, int, Inventory?>)
                    Delegate.CreateDelegate(typeof(Func<Inventory, int, Inventory?>), mGetSubInv);
            }

            MethodInfo? mCharInvUpdate = AccessTools.Method(
                typeof(CharacterInventory),
                nameof(CharacterInventory.Update),
                new[] { typeof(float), typeof(Camera), typeof(bool) });
            if (mCharInvUpdate != null &&
                invHighlightedSubSlotsRef != null &&
                charInvHideSubInventoriesRef != null &&
                invSelectedSlotRef != null &&
                charInvCharacterRef != null &&
                invCapacityRef != null &&
                invVisualSlotsRef != null &&
                inventorySlotsRef != null &&
                itemSlotItemsRef != null &&
                itemAllowedSlotsRef != null &&
                charInvShowSubInventory != null &&
                invGetSubInventory != null)
            {
                charInvUpdateTranspilerApplied = false;
                harmony.Patch(
                    mCharInvUpdate,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_CharacterInventory_Update)));
                if (charInvUpdateTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mCharInvUpdate.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            charInvUpdateTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (CharacterInventory.Update transpiler) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mUpdateSlotInput = AccessTools.Method(
                typeof(CharacterInventory),
                nameof(CharacterInventory.UpdateSlotInput),
                Type.EmptyTypes);
            if (mUpdateSlotInput != null && itemSlotItemsRef != null)
            {
                charInvSlotInputTranspilerApplied = false;
                harmony.Patch(
                    mUpdateSlotInput,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_CharacterInventory_UpdateSlotInput)));
                if (charInvSlotInputTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mUpdateSlotInput.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            charInvSlotInputTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (CharacterInventory.UpdateSlotInput transpiler) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mGameScreenUpdate = AccessTools.Method(
                typeof(GameScreen),
                nameof(GameScreen.Update),
                new[] { typeof(double) });
            if (mGameScreenUpdate != null && inventorySlotsRef != null && itemSlotItemsRef != null)
            {
                gameScreenUpdateTranspilerApplied = false;
                harmony.Patch(
                    mGameScreenUpdate,
                    transpiler: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Transpile_GameScreen_Update)));
                if (gameScreenUpdateTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mGameScreenUpdate.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            gameScreenUpdateTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (GameScreen.Update transpiler) bind failed: {ex.Message}");
        }

        try
        {
            FieldInfo? fCatMods = AccessTools.Field(typeof(Barotrauma.Sounds.SoundManager), "categoryModifiers");
            MethodInfo? mSetCatGain = AccessTools.Method(
                typeof(Barotrauma.Sounds.SoundManager),
                nameof(Barotrauma.Sounds.SoundManager.SetCategoryGainMultiplier),
                new[] { typeof(Identifier), typeof(float), typeof(int) });
            if (fCatMods != null && mSetCatGain != null)
            {
                soundMgrCategoryModifiersGetter = BuildSoundManagerCategoryModifiersGetter(fCatMods);
                soundMgrIsCategoryGainUnchanged = BuildIsCategoryGainUnchanged(fCatMods);
                if (soundMgrCategoryModifiersGetter != null && soundMgrIsCategoryGainUnchanged != null)
                {
                    harmony.Patch(
                        mSetCatGain,
                        prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_SoundManager_SetCategoryGainMultiplier)) { priority = Priority.Last });
                    soundCategoryGainPatched = true;
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            soundCategoryGainPatched = false;
            soundMgrCategoryModifiersGetter = null;
            soundMgrIsCategoryGainUnchanged = null;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (SoundManager.SetCategoryGainMultiplier) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mCanPut = AccessTools.Method(
                typeof(Controller),
                "CanPutSelectedCharacterInside",
                new[] { typeof(Character), typeof(bool) });
            if (mCanPut != null)
            {
                controllerCanPutSelectedCharacterInside = (Func<Controller, Character?, bool, bool>)
                    Delegate.CreateDelegate(typeof(Func<Controller, Character?, bool, bool>), mCanPut);
            }

            MethodInfo? mUpdateMsg = AccessTools.Method(
                typeof(Controller),
                nameof(Controller.UpdateMsg),
                Type.EmptyTypes);
            if (mUpdateMsg != null && controllerCanPutSelectedCharacterInside != null)
            {
                controllerMsgCache = new ConditionalWeakTable<Controller, ControllerMsgCache>();
                harmony.Patch(
                    mUpdateMsg,
                    prefix: new HarmonyMethod(typeof(CharacterAndAfflictionOpt), nameof(Pre_Controller_UpdateMsg)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            controllerCanPutSelectedCharacterInside = null;
            controllerMsgCache = null;
            BaroTurboPlugin.LogWarning($"CharacterAndAfflictionOpt (Controller.UpdateMsg) bind failed: {ex.Message}");
        }
#endif

        canFastUpdateAiChatMessages = PatchSafety.HasOnlyKnownPatches(trackedUpdateAiChatMessages, PatchAllow.LuaCs);
        patchedCount = count;
        patched = count > 0;
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        controlTranspilerApplied = false;
        updateTranspilerApplied = false;
        charHealthUpdateTranspilerApplied = false;
        charHealthReduceTranspilerApplied = false;
        trackedUpdateAiChatMessages = null;
        canFastUpdateAiChatMessages = false;

        getResistanceForLen = null;
        matchesResistanceFor = null;
        matchesResistanceLimb = null;

        charStatValuesRef = null;
        charWearableStatValuesRef = null;
        charLastAttackersRef = null;
        charInvSlotsByTypeRef = null;
        inventorySlotsRef = null;
        itemSlotItemsRef = null;
        getHoldableStatValue = null;
        itemCompCheckIdCardAccess = null;

        anyAfflictionAction = null;
        anyAfflictionIdentifier = null;
        effectHasStatusEffect = null;
        afflictionsAccessorsInitialized = false;

#if CLIENT
        controllerCanPutSelectedCharacterInside = null;
        controllerMsgCache = null;
        invUpdateSlotTranspilerApplied = false;
        equipButtonTranspilerApplied = false;
        hudBrokenItemsTranspilerApplied = false;
        statusHudTranspilerApplied = false;
        statusHudRemoveIconsReplaced = false;
        controlLocalTranspilerApplied = false;
        charInvUpdateTranspilerApplied = false;
        charInvSlotInputTranspilerApplied = false;
        gameScreenUpdateTranspilerApplied = false;
        soundCategoryGainPatched = false;

        hudBrokenItemsField = null;
        hudBrokenItemsList = null;
        charHealthPressureAfflictionRef = null;
        charHealthOxygenLowAfflictionRef = null;
        charHealthStatusIconsRef = null;
        charHealthStatusIconVisibleTimeRef = null;
        soundMgrCategoryModifiersGetter = null;
        soundMgrIsCategoryGainUnchanged = null;
        invHighlightedSubSlotsRef = null;
        charInvHideSubInventoriesRef = null;
        invSelectedSlotRef = null;
        charInvCharacterRef = null;
        invCapacityRef = null;
        invVisualSlotsRef = null;
        itemAllowedSlotsRef = null;
        charInvShowSubInventory = null;
        invGetSubInventory = null;
        pruneSubSlotScratch.Clear();
        Array.Clear(cachedPlusCountTexts, 0, cachedPlusCountTexts.Length);
        hiddenCountCache = null;
        statusIconTooltipCache = null;
#endif
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref ResistanceChecks, 0);
        Interlocked.Exchange(ref ResistanceEmptyFastExits, 0);
        Interlocked.Exchange(ref StatValueCalls, 0);
        Interlocked.Exchange(ref SavedStatValueCalls, 0);
        Interlocked.Exchange(ref AfflictionEffectsSkipped, 0);
        Interlocked.Exchange(ref ControlEquippedItemCalls, 0);
        Interlocked.Exchange(ref MovingInventoryTransformUpdates, 0);
        Interlocked.Exchange(ref UpdateAttackersCalls, 0);
        Interlocked.Exchange(ref UpdateAttackersEmptyFastExits, 0);
        Interlocked.Exchange(ref AiChatMessagesEmptyFastExits, 0);
        Interlocked.Exchange(ref CharacterHealthTargetLimbLookups, 0);
        Interlocked.Exchange(ref SkippedNullAttackerReduceAbility, 0);
        Interlocked.Exchange(ref SkippedRemoteSightRange, 0);
        Interlocked.Exchange(ref SkippedRemoteSoundRange, 0);
        Interlocked.Exchange(ref IsInteractableCalls, 0);
        Interlocked.Exchange(ref HasRequiredItemsCalls, 0);
        Interlocked.Exchange(ref HasAccessCalls, 0);
#if CLIENT
        Interlocked.Exchange(ref SkippedControllerUpdateMsg, 0);
        Interlocked.Exchange(ref SkippedInventoryDualHoldChecks, 0);
        Interlocked.Exchange(ref SkippedEquipButtonDualHoldChecks, 0);
        Interlocked.Exchange(ref BrokenItemScans, 0);
        Interlocked.Exchange(ref StatusHudTooltipCacheHits, 0);
        Interlocked.Exchange(ref StatusHudTooltipCacheMisses, 0);
        Interlocked.Exchange(ref StatusHudHiddenCountCacheHits, 0);
        Interlocked.Exchange(ref StatusHudRemoveIconsCalls, 0);
        Interlocked.Exchange(ref ControlLocalAimOffsetCalls, 0);
        Interlocked.Exchange(ref ControlLocalAimOffsetSkipped, 0);
        Interlocked.Exchange(ref CharInvPruneCalls, 0);
        Interlocked.Exchange(ref GameScreenEquippedHudCalls, 0);
        Interlocked.Exchange(ref SoundCategoryGainNoOpSkips, 0);
#endif
    }

    public void OnRoundBoundary()
    {
        if (patched)
        {
            canFastUpdateAiChatMessages = PatchSafety.HasOnlyKnownPatches(trackedUpdateAiChatMessages, PatchAllow.LuaCs);
        }
#if CLIENT
        hudBrokenItemsList = null;
        hiddenCountCache = null;
        statusIconTooltipCache = null;
        controllerMsgCache = patched && controllerCanPutSelectedCharacterInside != null
            ? new ConditionalWeakTable<Controller, ControllerMsgCache>()
            : null;
        pruneSubSlotScratch.Clear();
#endif
    }

    public string GetSummary() => GetSummaryStatic();

    internal static string GetSummaryStatic() =>
#if CLIENT
        $"res={ResistanceChecks:N0} (emptySkip={ResistanceEmptyFastExits:N0}), stat={StatValueCalls:N0}, savedStat={SavedStatValueCalls:N0}, skipAffSe={AfflictionEffectsSkipped:N0}, interact={IsInteractableCalls:N0}, reqItems={HasRequiredItemsCalls:N0}, access={HasAccessCalls:N0}, ctrlMsgSkip={SkippedControllerUpdateMsg:N0}, attackers={UpdateAttackersCalls:N0} (empty={UpdateAttackersEmptyFastExits:N0}), aiChatSkip={AiChatMessagesEmptyFastExits:N0}, chLimb={CharacterHealthTargetLimbLookups:N0} (chUpdT={charHealthUpdateTranspilerApplied}), redSkip={SkippedNullAttackerReduceAbility:N0} (chRedT={charHealthReduceTranspilerApplied}), ctrlEquip={ControlEquippedItemCalls:N0} (ctrlT={controlTranspilerApplied}), invMove={MovingInventoryTransformUpdates:N0} (updT={updateTranspilerApplied}), remoteSight={SkippedRemoteSightRange:N0}, remoteSound={SkippedRemoteSoundRange:N0}, invHoldSkip={SkippedInventoryDualHoldChecks:N0} (slotT={invUpdateSlotTranspilerApplied}), eqHoldSkip={SkippedEquipButtonDualHoldChecks:N0} (eqT={equipButtonTranspilerApplied}), brokenScans={BrokenItemScans:N0} (hudT={hudBrokenItemsTranspilerApplied}), statusTipHit={StatusHudTooltipCacheHits:N0}/{StatusHudTooltipCacheHits + StatusHudTooltipCacheMisses:N0}, hiddenCntHit={StatusHudHiddenCountCacheHits:N0}, rmIcons={StatusHudRemoveIconsCalls:N0} (stHudT={statusHudTranspilerApplied}, rmT={statusHudRemoveIconsReplaced}), aimOff={ControlLocalAimOffsetCalls:N0} (skip={ControlLocalAimOffsetSkipped:N0}, locT={controlLocalTranspilerApplied}), invPrune={CharInvPruneCalls:N0} (invT={charInvUpdateTranspilerApplied}, slotInT={charInvSlotInputTranspilerApplied}), gsHud={GameScreenEquippedHudCalls:N0} (gsT={gameScreenUpdateTranspilerApplied}), sndCatSkip={SoundCategoryGainNoOpSkips:N0} (sndCat={soundCategoryGainPatched})";
#else
        $"res={ResistanceChecks:N0} (emptySkip={ResistanceEmptyFastExits:N0}), stat={StatValueCalls:N0}, savedStat={SavedStatValueCalls:N0}, skipAffSe={AfflictionEffectsSkipped:N0}, interact={IsInteractableCalls:N0}, reqItems={HasRequiredItemsCalls:N0}, access={HasAccessCalls:N0}, attackers={UpdateAttackersCalls:N0} (empty={UpdateAttackersEmptyFastExits:N0}), aiChatSkip={AiChatMessagesEmptyFastExits:N0}, chLimb={CharacterHealthTargetLimbLookups:N0} (chUpdT={charHealthUpdateTranspilerApplied}), redSkip={SkippedNullAttackerReduceAbility:N0} (chRedT={charHealthReduceTranspilerApplied}), ctrlEquip={ControlEquippedItemCalls:N0} (ctrlT={controlTranspilerApplied}), invMove={MovingInventoryTransformUpdates:N0} (updT={updateTranspilerApplied}), remoteSight={SkippedRemoteSightRange:N0}, remoteSound={SkippedRemoteSoundRange:N0}";
#endif

    private static Func<AfflictionPrefab.Effect, int>? BuildGetResistanceForLength(FieldInfo resForField)
    {
        Type immArrType = resForField.FieldType;
        MethodInfo? immGetIsDefault = AccessTools.PropertyGetter(immArrType, "IsDefault");
        MethodInfo? immGetLength = AccessTools.PropertyGetter(immArrType, "Length");
        if (immGetIsDefault == null || immGetLength == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_GetResistanceForLength",
            typeof(int),
            new[] { typeof(AfflictionPrefab.Effect) },
            typeof(AfflictionPrefab.Effect),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locArr = il.DeclareLocal(immArrType);
        Label lblZero = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, resForField);
        il.Emit(OpCodes.Stloc, locArr);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetIsDefault);
        il.Emit(OpCodes.Brtrue, lblZero);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetLength);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblZero);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<AfflictionPrefab.Effect, int>)dm.CreateDelegate(typeof(Func<AfflictionPrefab.Effect, int>));
    }

    private static Func<AfflictionPrefab.Effect, Identifier, Identifier, bool>? BuildMatchesResistanceFor(FieldInfo resForField)
    {
        Type immArrType = resForField.FieldType;
        MethodInfo? immGetIsDefault = AccessTools.PropertyGetter(immArrType, "IsDefault");
        MethodInfo? immGetLength = AccessTools.PropertyGetter(immArrType, "Length");
        MethodInfo? immGetItem = AccessTools.Method(immArrType, "get_Item", new[] { typeof(int) });
        MethodInfo? idEquals = AccessTools.Method(typeof(Identifier), nameof(Identifier.Equals), new[] { typeof(Identifier) });

        if (immGetIsDefault == null || immGetLength == null || immGetItem == null || idEquals == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_MatchesResistanceFor",
            typeof(bool),
            new[] { typeof(AfflictionPrefab.Effect), typeof(Identifier), typeof(Identifier) },
            typeof(AfflictionPrefab.Effect),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locArr = il.DeclareLocal(immArrType);
        LocalBuilder locLen = il.DeclareLocal(typeof(int));
        LocalBuilder locIdx = il.DeclareLocal(typeof(int));
        LocalBuilder locCur = il.DeclareLocal(typeof(Identifier));

        Label lblLoopBody = il.DefineLabel();
        Label lblLoopCheck = il.DefineLabel();
        Label lblFalse = il.DefineLabel();
        Label lblTrue = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, resForField);
        il.Emit(OpCodes.Stloc, locArr);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetIsDefault);
        il.Emit(OpCodes.Brtrue, lblFalse);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetLength);
        il.Emit(OpCodes.Stloc, locLen);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Call, immGetItem);
        il.Emit(OpCodes.Stloc, locCur);

        il.Emit(OpCodes.Ldloca, locCur);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, idEquals);
        il.Emit(OpCodes.Brtrue, lblTrue);

        il.Emit(OpCodes.Ldloca, locCur);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Call, idEquals);
        il.Emit(OpCodes.Brtrue, lblTrue);

        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Blt, lblLoopBody);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblTrue);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        return (Func<AfflictionPrefab.Effect, Identifier, Identifier, bool>)dm.CreateDelegate(
            typeof(Func<AfflictionPrefab.Effect, Identifier, Identifier, bool>));
    }

    private static Func<AfflictionPrefab.Effect, LimbType, bool>? BuildMatchesResistanceLimb(FieldInfo resLimbsField)
    {
        Type immArrType = resLimbsField.FieldType;
        MethodInfo? immGetIsDefault = AccessTools.PropertyGetter(immArrType, "IsDefault");
        MethodInfo? immGetLength = AccessTools.PropertyGetter(immArrType, "Length");
        MethodInfo? immGetItem = AccessTools.Method(immArrType, "get_Item", new[] { typeof(int) });

        if (immGetIsDefault == null || immGetLength == null || immGetItem == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_MatchesResistanceLimb",
            typeof(bool),
            new[] { typeof(AfflictionPrefab.Effect), typeof(LimbType) },
            typeof(AfflictionPrefab.Effect),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locArr = il.DeclareLocal(immArrType);
        LocalBuilder locLen = il.DeclareLocal(typeof(int));
        LocalBuilder locIdx = il.DeclareLocal(typeof(int));

        Label lblLoopBody = il.DefineLabel();
        Label lblLoopCheck = il.DefineLabel();
        Label lblTrue = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, resLimbsField);
        il.Emit(OpCodes.Stloc, locArr);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetIsDefault);
        il.Emit(OpCodes.Brtrue, lblTrue);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetLength);
        il.Emit(OpCodes.Stloc, locLen);

        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble, lblTrue);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Call, immGetItem);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Beq, lblTrue);

        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Blt, lblLoopBody);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblTrue);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        return (Func<AfflictionPrefab.Effect, LimbType, bool>)dm.CreateDelegate(
            typeof(Func<AfflictionPrefab.Effect, LimbType, bool>));
    }

    private static Func<Holdable, StatTypes, float>? BuildGetHoldableStatValue(FieldInfo holdableStatsField)
    {
        Type dictType = holdableStatsField.FieldType;
        MethodInfo? dictGetCount = AccessTools.PropertyGetter(dictType, "Count");
        MethodInfo? dictTryGetValue = AccessTools.Method(dictType, "TryGetValue", new[] { typeof(StatTypes), typeof(float).MakeByRefType() });

        if (dictGetCount == null || dictTryGetValue == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_GetHoldableStatValue",
            typeof(float),
            new[] { typeof(Holdable), typeof(StatTypes) },
            typeof(Holdable),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locDict = il.DeclareLocal(dictType);
        LocalBuilder locVal = il.DeclareLocal(typeof(float));
        Label lblZero = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, holdableStatsField);
        il.Emit(OpCodes.Stloc, locDict);

        il.Emit(OpCodes.Ldloc, locDict);
        il.Emit(OpCodes.Brfalse, lblZero);

        il.Emit(OpCodes.Ldloc, locDict);
        il.Emit(OpCodes.Callvirt, dictGetCount);
        il.Emit(OpCodes.Brfalse, lblZero);

        il.Emit(OpCodes.Ldloc, locDict);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloca, locVal);
        il.Emit(OpCodes.Callvirt, dictTryGetValue);
        il.Emit(OpCodes.Brfalse, lblZero);

        il.Emit(OpCodes.Ldloc, locVal);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblZero);
        il.Emit(OpCodes.Ldc_R4, 0.0f);
        il.Emit(OpCodes.Ret);

        return (Func<Holdable, StatTypes, float>)dm.CreateDelegate(typeof(Func<Holdable, StatTypes, float>));
    }

    internal static bool CanUseFastAfflictionOfType => EnsureAfflictionsAccessors() && anyAfflictionIdentifier != null;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool HasAfflictionOfTypeFast(CharacterHealth ch, Identifier type)
    {
        var anyId = anyAfflictionIdentifier;
        if (anyId == null)
        {
            if (!EnsureAfflictionsAccessors() || (anyId = anyAfflictionIdentifier) == null)
            {
                return ch.GetAfflictionOfType(type) != null;
            }
        }
        return anyId(ch, type, afflictionMatchesType);
    }

    private static bool EnsureAfflictionsAccessors()
    {
        if (afflictionsAccessorsInitialized)
        {
            return anyAfflictionAction != null && anyAfflictionIdentifier != null;
        }

        FieldInfo? afflictionsField = AccessTools.Field(typeof(CharacterHealth), "afflictions");
        if (afflictionsField != null)
        {
            anyAfflictionAction = BuildAnyAfflictionInvoker<ActionType>(afflictionsField);
            anyAfflictionIdentifier = BuildAnyAfflictionInvoker<Identifier>(afflictionsField);
        }
        afflictionsAccessorsInitialized = true;
        return anyAfflictionAction != null && anyAfflictionIdentifier != null;
    }

    private static bool AfflictionHasStatusEffect(Affliction affliction, ActionType type)
    {
        AfflictionPrefab.Effect? effect = affliction.GetActiveEffect();
        return effect != null && effectHasStatusEffect!(effect, type);
    }

    private static Func<AfflictionPrefab.Effect, ActionType, bool>? BuildEffectHasStatusEffect(FieldInfo statusEffectsField)
    {
        Type immArrType = statusEffectsField.FieldType;
        MethodInfo? immGetIsDefault = AccessTools.PropertyGetter(immArrType, "IsDefault");
        MethodInfo? immGetLength = AccessTools.PropertyGetter(immArrType, "Length");
        MethodInfo? immGetItem = AccessTools.Method(immArrType, "get_Item", new[] { typeof(int) });
        MethodInfo? seGetType = AccessTools.PropertyGetter(typeof(StatusEffect), nameof(StatusEffect.Type));
        if (immGetIsDefault == null || immGetLength == null || immGetItem == null || seGetType == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_EffectHasStatusEffect",
            typeof(bool),
            new[] { typeof(AfflictionPrefab.Effect), typeof(ActionType) },
            typeof(AfflictionPrefab.Effect),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locArr = il.DeclareLocal(immArrType);
        LocalBuilder locLen = il.DeclareLocal(typeof(int));
        LocalBuilder locIdx = il.DeclareLocal(typeof(int));
        LocalBuilder locSe = il.DeclareLocal(typeof(StatusEffect));

        Label lblLoopBody = il.DefineLabel();
        Label lblLoopNext = il.DefineLabel();
        Label lblLoopCheck = il.DefineLabel();
        Label lblFalse = il.DefineLabel();
        Label lblTrue = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, statusEffectsField);
        il.Emit(OpCodes.Stloc, locArr);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetIsDefault);
        il.Emit(OpCodes.Brtrue, lblFalse);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetLength);
        il.Emit(OpCodes.Stloc, locLen);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Call, immGetItem);
        il.Emit(OpCodes.Stloc, locSe);

        il.Emit(OpCodes.Ldloc, locSe);
        il.Emit(OpCodes.Brfalse, lblLoopNext);

        il.Emit(OpCodes.Ldloc, locSe);
        il.Emit(OpCodes.Callvirt, seGetType);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Beq, lblTrue);

        il.MarkLabel(lblLoopNext);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldloc, locLen);
        il.Emit(OpCodes.Blt, lblLoopBody);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblTrue);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        return (Func<AfflictionPrefab.Effect, ActionType, bool>)dm.CreateDelegate(
            typeof(Func<AfflictionPrefab.Effect, ActionType, bool>));
    }

    private static Func<CharacterHealth, TArg, Func<Affliction, TArg, bool>, bool>? BuildAnyAfflictionInvoker<TArg>(
        FieldInfo afflictionsField)
    {
        Type dictType = afflictionsField.FieldType;
        MethodInfo? dictGetCount = AccessTools.PropertyGetter(dictType, "Count");
        MethodInfo? dictGetEnumerator = AccessTools.Method(dictType, "GetEnumerator", Type.EmptyTypes);
        if (dictGetCount == null || dictGetEnumerator == null) { return null; }

        Type enumType = dictGetEnumerator.ReturnType;
        MethodInfo? enumMoveNext = AccessTools.Method(enumType, "MoveNext", Type.EmptyTypes);
        MethodInfo? enumGetCurrent = AccessTools.PropertyGetter(enumType, "Current");
        if (!enumType.IsValueType || enumMoveNext == null || enumGetCurrent == null) { return null; }

        Type kvpType = enumGetCurrent.ReturnType;
        MethodInfo? kvpGetKey = AccessTools.PropertyGetter(kvpType, "Key");
        MethodInfo? predInvoke = typeof(Func<Affliction, TArg, bool>).GetMethod("Invoke");
        if (!kvpType.IsValueType || kvpGetKey == null || predInvoke == null) { return null; }

        var dm = new DynamicMethod(
            $"BaroTurbo_AnyAffliction_{typeof(TArg).Name}",
            typeof(bool),
            new[] { typeof(CharacterHealth), typeof(TArg), typeof(Func<Affliction, TArg, bool>) },
            typeof(CharacterHealth),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locDict = il.DeclareLocal(dictType);
        LocalBuilder locEnum = il.DeclareLocal(enumType);
        LocalBuilder locKvp = il.DeclareLocal(kvpType);

        Label lblLoopBody = il.DefineLabel();
        Label lblLoopCheck = il.DefineLabel();
        Label lblFalse = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, afflictionsField);
        il.Emit(OpCodes.Stloc, locDict);

        il.Emit(OpCodes.Ldloc, locDict);
        il.Emit(OpCodes.Brfalse, lblFalse);

        il.Emit(OpCodes.Ldloc, locDict);
        il.Emit(OpCodes.Callvirt, dictGetCount);
        il.Emit(OpCodes.Brfalse, lblFalse);

        il.Emit(OpCodes.Ldloc, locDict);
        il.Emit(OpCodes.Callvirt, dictGetEnumerator);
        il.Emit(OpCodes.Stloc, locEnum);
        il.Emit(OpCodes.Br, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloca, locEnum);
        il.Emit(OpCodes.Call, enumGetCurrent);
        il.Emit(OpCodes.Stloc, locKvp);

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloca, locKvp);
        il.Emit(OpCodes.Call, kvpGetKey);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, predInvoke);
        il.Emit(OpCodes.Brfalse, lblLoopCheck);

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloca, locEnum);
        il.Emit(OpCodes.Call, enumMoveNext);
        il.Emit(OpCodes.Brtrue, lblLoopBody);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<CharacterHealth, TArg, Func<Affliction, TArg, bool>, bool>)dm.CreateDelegate(
            typeof(Func<CharacterHealth, TArg, Func<Affliction, TArg, bool>, bool>));
    }

    private static bool Pre_Affliction_GetResistance(
        Affliction __instance,
        Identifier afflictionId,
        LimbType limbType,
        ref float __result)
    {
        var getLen = getResistanceForLen;
        var matchFor = matchesResistanceFor;
        var matchLimb = matchesResistanceLimb;
        if (getLen == null || matchFor == null || matchLimb == null) { return true; }

        ResistanceChecks++;
        if (__instance.Strength < __instance.Prefab.ActivationThreshold)
        {
            __result = 0.0f;
            return false;
        }

        AfflictionPrefab.Effect? currentEffect = __instance.GetActiveEffect();
        if (currentEffect == null)
        {
            __result = 0.0f;
            return false;
        }

        if (getLen(currentEffect) == 0)
        {
            ResistanceEmptyFastExits++;
            __result = 0.0f;
            return false;
        }

        AfflictionPrefab? affliction = AfflictionPrefab.Prefabs[afflictionId];
        if (affliction == null)
        {
            return true;
        }

        if (!matchFor(currentEffect, affliction.Identifier, affliction.AfflictionType))
        {
            __result = 0.0f;
            return false;
        }

        if (limbType != LimbType.None && !matchLimb(currentEffect, limbType))
        {
            __result = 0.0f;
            return false;
        }

        __result = MathHelper.Lerp(
            currentEffect.MinResistance,
            currentEffect.MaxResistance,
            currentEffect.GetStrengthFactor(__instance));
        return false;
    }

    private static bool Pre_CharacterInfo_GetSavedStatValue(
        CharacterInfo __instance,
        StatTypes statType,
        ref float __result)
    {
        SavedStatValueCalls++;
        if (__instance.SavedStatValues.TryGetValue(statType, out List<SavedStatValue>? statValues))
        {
            double sum = 0.0;
            int count = statValues.Count;
            for (int i = 0; i < count; i++)
            {
                sum += statValues[i].StatValue;
            }
            __result = (float)sum;
        }
        else
        {
            __result = 0.0f;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Item? GetFirstItemInLimbSlot(
        Dictionary<InvSlotType, List<Inventory.ItemSlot>> slotsByType,
        InvSlotType limbSlot,
        AccessTools.FieldRef<Inventory.ItemSlot, List<Item>> getSlotItems)
    {
        if (slotsByType.TryGetValue(limbSlot, out List<Inventory.ItemSlot>? slotList) && slotList.Count > 0)
        {
            List<Item> items = getSlotItems(slotList[0]);
            if (items.Count > 0) { return items[0]; }
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetHeldItemStatValue(
        Item heldItem,
        StatTypes statType,
        Func<Holdable, StatTypes, float> getHoldableStat)
    {
        List<ItemComponent> comps = heldItem.Components;
        int compCount = comps.Count;
        for (int i = 0; i < compCount; i++)
        {
            if (comps[i] is Holdable holdable)
            {
                return getHoldableStat(holdable, statType);
            }
        }
        return 0.0f;
    }

    private static bool Pre_Character_GetStatValue(
        Character __instance,
        StatTypes statType,
        bool includeSaved,
        ref float __result)
    {
        var getStatValues = charStatValuesRef;
        var getWearableStatValues = charWearableStatValuesRef;
        var getSlotsByType = charInvSlotsByTypeRef;
        var getSlotItems = itemSlotItemsRef;
        var getHoldableStat = getHoldableStatValue;
        if (getStatValues == null || getWearableStatValues == null ||
            getSlotsByType == null || getSlotItems == null || getHoldableStat == null)
        {
            return true;
        }

        StatValueCalls++;

        CharacterInfo? info = __instance.Info;
        if (info == null)
        {
            __result = 0.0f;
            return false;
        }

        float statValue = 0.0f;

        Dictionary<StatTypes, float> statValues = getStatValues(__instance);
        if (statValues.Count > 0 && statValues.TryGetValue(statType, out float value))
        {
            statValue += value;
        }

        CharacterHealth? health = __instance.CharacterHealth;
        if (health != null)
        {
            statValue += health.GetStatValue(statType);
        }

        if (includeSaved)
        {
            Dictionary<StatTypes, List<SavedStatValue>> savedDict = info.SavedStatValues;
            if (savedDict.Count > 0 && savedDict.TryGetValue(statType, out List<SavedStatValue>? savedList))
            {
                double savedSum = 0.0;
                int savedCount = savedList.Count;
                for (int i = 0; i < savedCount; i++)
                {
                    savedSum += savedList[i].StatValue;
                }
                statValue += (float)savedSum;
            }
        }

        Dictionary<StatTypes, float> wearableStats = getWearableStatValues(__instance);
        if (wearableStats.Count > 0 && wearableStats.TryGetValue(statType, out float wearableValue))
        {
            statValue += wearableValue;
        }

        CharacterInventory? inv = __instance.Inventory;
        if (inv != null)
        {
            Dictionary<InvSlotType, List<Inventory.ItemSlot>> slotsByType = getSlotsByType(inv);
            Item? rightItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.RightHand, getSlotItems);
            Item? leftItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.LeftHand, getSlotItems);
            if (rightItem != null)
            {
                statValue += GetHeldItemStatValue(rightItem, statType, getHoldableStat);
            }
            if (leftItem != null && !ReferenceEquals(leftItem, rightItem))
            {
                statValue += GetHeldItemStatValue(leftItem, statType, getHoldableStat);
            }
        }

        __result = statValue;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasBypassNonInteractable(Item heldItem, Character character, Item targetItem)
    {
        List<ItemComponent> comps = heldItem.Components;
        int count = comps.Count;
        for (int i = 0; i < count; i++)
        {
            if (comps[i].BypassNonInteractableItem(character, targetItem))
            {
                return true;
            }
        }
        return false;
    }

    private static bool Pre_Item_IsInteractable(
        Item __instance,
        Character? character,
        bool allowHiddenItems,
        ref bool __result)
    {
        var getSlotsByType = charInvSlotsByTypeRef;
        var getSlotItems = itemSlotItemsRef;
        if (getSlotsByType == null || getSlotItems == null) { return true; }

        IsInteractableCalls++;

#if CLIENT
        if (Screen.Selected is EditorScreen)
        {
            __result = true;
            return false;
        }
#endif
        if (!allowHiddenItems && __instance.IsHidden)
        {
            __result = false;
            return false;
        }

        if (character != null)
        {
            CharacterInventory? inv = character.Inventory;
            if (inv != null)
            {
                Dictionary<InvSlotType, List<Inventory.ItemSlot>> slotsByType = getSlotsByType(inv);
                Item? rightItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.RightHand, getSlotItems);
                if (rightItem != null && HasBypassNonInteractable(rightItem, character, __instance))
                {
                    __result = true;
                    return false;
                }
                Item? leftItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.LeftHand, getSlotItems);
                if (leftItem != null && !ReferenceEquals(leftItem, rightItem) && HasBypassNonInteractable(leftItem, character, __instance))
                {
                    __result = true;
                    return false;
                }
            }

            if (character.IsOnPlayerTeam)
            {
                __result = __instance.IsPlayerTeamInteractable;
                return false;
            }
        }

        __result = !__instance.NonInteractable;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static IdCard? FindIdCardComponent(Item item)
    {
        List<ItemComponent> comps = item.Components;
        int n = comps.Count;
        for (int i = 0; i < n; i++)
        {
            if (comps[i] is IdCard idCard) { return idCard; }
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MatchesRequiredItemPredicate(
        ItemComponent component,
        RelatedItem relatedItem,
        Item? it,
        Func<ItemComponent, RelatedItem, IdCard, bool> checkIdCardAccess)
    {
        if (it == null || it.Condition <= 0.0f || !relatedItem.MatchesItem(it)) { return false; }
        IdCard? idCard = FindIdCardComponent(it);
        if (idCard != null && !checkIdCardAccess(component, relatedItem, idCard))
        {
            return false;
        }
        return true;
    }

    private static bool AnyHeldItemMatchesRequired(
        ItemComponent component,
        RelatedItem relatedItem,
        CharacterInventory inv,
        AccessTools.FieldRef<CharacterInventory, Dictionary<InvSlotType, List<Inventory.ItemSlot>>> getSlotsByType,
        AccessTools.FieldRef<Inventory.ItemSlot, List<Item>> getSlotItems,
        Func<ItemComponent, RelatedItem, IdCard, bool> checkIdCardAccess)
    {
        Dictionary<InvSlotType, List<Inventory.ItemSlot>> slotsByType = getSlotsByType(inv);
        Item? rightItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.RightHand, getSlotItems);
        if (rightItem != null && MatchesRequiredItemPredicate(component, relatedItem, rightItem, checkIdCardAccess))
        {
            return true;
        }
        Item? leftItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.LeftHand, getSlotItems);
        if (leftItem != null && !ReferenceEquals(leftItem, rightItem) &&
            MatchesRequiredItemPredicate(component, relatedItem, leftItem, checkIdCardAccess))
        {
            return true;
        }
        return false;
    }

    private static bool AnyInventoryItemMatchesRequired(
        ItemComponent component,
        RelatedItem relatedItem,
        CharacterInventory inv,
        AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]> getSlots,
        AccessTools.FieldRef<Inventory.ItemSlot, List<Item>> getSlotItems,
        Func<ItemComponent, RelatedItem, IdCard, bool> checkIdCardAccess)
    {
        Inventory.ItemSlot[] slots = getSlots(inv);
        int slotCount = Math.Min(inv.Capacity, slots.Length);
        for (int i = 0; i < slotCount; i++)
        {
            List<Item> items = getSlotItems(slots[i]);
            int itemCount = items.Count;
            for (int j = 0; j < itemCount; j++)
            {
                if (MatchesRequiredItemPredicate(component, relatedItem, items[j], checkIdCardAccess))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool Pre_ItemComponent_HasRequiredItems(
        ItemComponent __instance,
        Character? character,
        bool addMessage,
        LocalizedString? msg,
        ref bool __result)
    {
        var getSlotsByType = charInvSlotsByTypeRef;
        var getSlots = inventorySlotsRef;
        var getSlotItems = itemSlotItemsRef;
        var checkIdCard = itemCompCheckIdCardAccess;
        if (getSlotsByType == null || getSlots == null || getSlotItems == null || checkIdCard == null)
        {
            return true;
        }

        HasRequiredItemsCalls++;

        Dictionary<RelatedItem.RelationType, List<RelatedItem>> requiredItems = __instance.RequiredItems;
        if (requiredItems.Count == 0)
        {
            __result = true;
            return false;
        }

        bool hasNonContained = false;
        foreach (KeyValuePair<RelatedItem.RelationType, List<RelatedItem>> kvp in requiredItems)
        {
            if (kvp.Key != RelatedItem.RelationType.Contained)
            {
                hasNonContained = true;
                break;
            }
        }
        if (!hasNonContained)
        {
            __result = true;
            return false;
        }

        CharacterInventory? inv = character?.Inventory;
        if (inv == null)
        {
            __result = false;
            return false;
        }

        bool inEditor = false;
#if CLIENT
        inEditor = Screen.Selected == GameMain.SubEditorScreen;
#endif
        bool hasRequiredItems = false;
        bool canContinue = true;

        if (requiredItems.TryGetValue(RelatedItem.RelationType.Equipped, out List<RelatedItem>? equippedList))
        {
            int count = equippedList.Count;
            for (int i = 0; i < count; i++)
            {
                RelatedItem ri = equippedList[i];
                bool shouldBreak = false;
                if (ri.IgnoreInEditor && inEditor)
                {
                    hasRequiredItems = true;
                }
                else if (ri.IsOptional)
                {
                    if (!hasRequiredItems)
                    {
                        hasRequiredItems = AnyHeldItemMatchesRequired(__instance, ri, inv, getSlotsByType, getSlotItems, checkIdCard);
                    }
                }
                else
                {
                    if (AnyHeldItemMatchesRequired(__instance, ri, inv, getSlotsByType, getSlotItems, checkIdCard))
                    {
                        hasRequiredItems = !ri.RequireEmpty;
                    }
                    else
                    {
                        hasRequiredItems = ri.MatchOnEmpty || ri.RequireEmpty;
                    }
                    if (!hasRequiredItems)
                    {
                        shouldBreak = true;
                    }
                }
                if (!hasRequiredItems && msg == null && ri.Msg != null && !string.IsNullOrEmpty(ri.Msg.Value))
                {
                    msg = ri.Msg;
                }
                if (shouldBreak)
                {
                    canContinue = false;
                    break;
                }
            }
        }

        if (canContinue && requiredItems.TryGetValue(RelatedItem.RelationType.Picked, out List<RelatedItem>? pickedList))
        {
            int count = pickedList.Count;
            for (int i = 0; i < count; i++)
            {
                RelatedItem ri = pickedList[i];
                bool shouldBreak = false;
                if (ri.IgnoreInEditor && inEditor)
                {
                    hasRequiredItems = true;
                }
                else if (ri.IsOptional)
                {
                    if (!hasRequiredItems)
                    {
                        hasRequiredItems = AnyInventoryItemMatchesRequired(__instance, ri, inv, getSlots, getSlotItems, checkIdCard);
                    }
                }
                else
                {
                    if (AnyInventoryItemMatchesRequired(__instance, ri, inv, getSlots, getSlotItems, checkIdCard))
                    {
                        hasRequiredItems = !ri.RequireEmpty;
                    }
                    else
                    {
                        hasRequiredItems = ri.MatchOnEmpty || ri.RequireEmpty;
                    }
                    if (!hasRequiredItems)
                    {
                        shouldBreak = true;
                    }
                }
                if (!hasRequiredItems && msg == null && ri.Msg != null && !string.IsNullOrEmpty(ri.Msg.Value))
                {
                    msg = ri.Msg;
                }
                if (shouldBreak)
                {
                    break;
                }
            }
        }

#if CLIENT
        if (!hasRequiredItems && addMessage && msg != null && !string.IsNullOrEmpty(msg.Value))
        {
            GUI.AddMessage(msg, Color.Red);
        }
#endif
        __result = hasRequiredItems;
        return false;
    }

    private static bool Pre_ItemComponent_HasAccess(
        ItemComponent __instance,
        Character? character,
        ref bool __result)
    {
        if (character == null) { return true; }
        var getSlots = inventorySlotsRef;
        var getSlotItems = itemSlotItemsRef;
        var checkIdCard = itemCompCheckIdCardAccess;
        if (getSlots == null || getSlotItems == null || checkIdCard == null)
        {
            return true;
        }

        HasAccessCalls++;

        Item item = __instance.Item;
        if (character.IsBot && item.IgnoreByAI(character))
        {
            __result = false;
            return false;
        }
        if (!item.IsInteractable(character))
        {
            __result = false;
            return false;
        }

        Dictionary<RelatedItem.RelationType, List<RelatedItem>> requiredItems = __instance.RequiredItems;
        if (requiredItems.Count == 0)
        {
            __result = true;
            return false;
        }

        bool hasNonContainerReq = false;
        foreach (KeyValuePair<RelatedItem.RelationType, List<RelatedItem>> kvp in requiredItems)
        {
            if (kvp.Key != RelatedItem.RelationType.Contained && kvp.Key != RelatedItem.RelationType.Container)
            {
                hasNonContainerReq = true;
                break;
            }
        }
        if (!hasNonContainerReq)
        {
            __result = true;
            return false;
        }

        CharacterInventory? inv = character.Inventory;
        if (inv != null && requiredItems.TryGetValue(RelatedItem.RelationType.Picked, out List<RelatedItem>? relatedItems))
        {
            Inventory.ItemSlot[] slots = getSlots(inv);
            int slotCount = Math.Min(inv.Capacity, slots.Length);
            int reqCount = relatedItems.Count;
            for (int r = 0; r < reqCount; r++)
            {
                RelatedItem relatedItem = relatedItems[r];
                for (int i = 0; i < slotCount; i++)
                {
                    List<Item> items = getSlotItems(slots[i]);
                    int itemCount = items.Count;
                    for (int j = 0; j < itemCount; j++)
                    {
                        Item otherItem = items[j];
                        if (otherItem != null && relatedItem.MatchesItem(otherItem))
                        {
                            IdCard? idCard = FindIdCardComponent(otherItem);
                            if (idCard != null && !checkIdCard(__instance, relatedItem, idCard))
                            {
                                continue;
                            }
                            __result = true;
                            return false;
                        }
                    }
                }
            }
        }

        __result = false;
        return false;
    }

#if CLIENT
    private static bool Pre_Controller_UpdateMsg(Controller __instance)
    {
        Character? controlled = Character.Controlled;
        if (controlled == null) { return false; }

        var canPut = controllerCanPutSelectedCharacterInside;
        var cacheTable = controllerMsgCache;
        if (canPut == null || cacheTable == null) { return true; }

        byte mode;
        string? rawMsg;
        if (!string.IsNullOrEmpty(__instance.KickOutCharacterMsg) &&
            __instance.SelectingKicksCharacterOut &&
            __instance.User != null && !__instance.User.Removed)
        {
            mode = 1;
            rawMsg = __instance.KickOutCharacterMsg;
        }
        else if (!string.IsNullOrEmpty(__instance.PutOtherCharacterMsg) &&
            __instance.AllowPuttingInOtherCharacters &&
            controlled.SelectedCharacter != null &&
            canPut(__instance, controlled.SelectedCharacter, false))
        {
            mode = 2;
            rawMsg = __instance.PutOtherCharacterMsg;
        }
        else
        {
            mode = 3;
            rawMsg = __instance.Msg;
        }

        LanguageIdentifier lang = GameSettings.CurrentConfig.Language;
        int langVer = TextManager.LanguageVersion;
        ControllerMsgCache entry = cacheTable.GetOrCreateValue(__instance);
        if (entry.Mode == mode &&
            entry.Language == lang &&
            entry.LanguageVersion == langVer &&
            string.Equals(entry.RawMsg, rawMsg, StringComparison.Ordinal) &&
            ReferenceEquals(__instance.DisplayMsg, entry.DisplayMsg) &&
            entry.LastControlled != null &&
            entry.LastControlled.TryGetTarget(out Character? prevControlled) &&
            ReferenceEquals(prevControlled, controlled))
        {
            SkippedControllerUpdateMsg++;
            return false;
        }

        LocalizedString displayMsg = mode switch
        {
            1 => TextManager.ParseInputTypes(TextManager.Get(rawMsg!)),
            2 => TextManager.ParseInputTypes(TextManager.Get(rawMsg!)),
            _ => TextManager.ParseInputTypes(TextManager.Get(rawMsg)).Fallback(rawMsg)
        };
        __instance.DisplayMsg = displayMsg;
        entry.Mode = mode;
        entry.RawMsg = rawMsg;
        entry.Language = lang;
        entry.LanguageVersion = langVer;
        entry.DisplayMsg = displayMsg;
        if (entry.LastControlled == null)
        {
            entry.LastControlled = new WeakReference<Character>(controlled);
        }
        else
        {
            entry.LastControlled.SetTarget(controlled);
        }

        CharacterHUD.RecreateHudTextsIfControlling(controlled);
        return false;
    }
#endif

    private static bool Pre_CharacterHealth_ApplyAfflictionStatusEffects(CharacterHealth __instance, ActionType type)
    {
        var anyAction = anyAfflictionAction;
        if (anyAction == null || effectHasStatusEffect == null) { return true; }

        if (!anyAction(__instance, type, afflictionHasStatusEffect))
        {
            AfflictionEffectsSkipped++;
            return false;
        }

        return true;
    }

    private static bool Pre_Character_UpdateAttackers(Character __instance, float deltaTime)
    {
        var getAttackers = charLastAttackersRef;
        if (getAttackers == null) { return true; }

        List<Character.Attacker>? attackers = getAttackers(__instance);
        if (attackers == null) { return true; }

        UpdateAttackersCalls++;
        int count = attackers.Count;
        if (count == 0)
        {
            UpdateAttackersEmptyFastExits++;
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            Character.Attacker enemy = attackers[i];
            float cumulativeDamage = enemy.Damage;
            if (cumulativeDamage > 0.0f)
            {
                float reduction = cumulativeDamage < 2.0f ? deltaTime * 0.5f : deltaTime;
                enemy.Damage = Math.Max(0.0f, cumulativeDamage - reduction);
            }
        }
        return false;
    }

    private static bool Pre_Character_UpdateAIChatMessages(Character __instance, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastUpdateAiChatMessages) { return true; }

        List<AIChatMessage>? queue = CharAiChatMessageQueue(__instance);
        Dictionary<Identifier, float>? prev = CharPrevAiChatMessages(__instance);
        if (queue != null && queue.Count == 0 && prev != null && prev.Count <= 100)
        {
            AiChatMessagesEmptyFastExits++;
            return false;
        }

        return true;
    }

#if CLIENT
    private static bool Pre_Character_UpdateSightRange(Character __instance)
    {
        if (GameMain.NetworkMember is { IsClient: true } && !ReferenceEquals(__instance, Character.Controlled))
        {
            SkippedRemoteSightRange++;
            return false;
        }
        return true;
    }

    private static bool Pre_Character_UpdateSoundRange(Character __instance)
    {
        if (GameMain.NetworkMember is { IsClient: true } && !ReferenceEquals(__instance, Character.Controlled))
        {
            SkippedRemoteSoundRange++;
            return false;
        }
        return true;
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TryUseItem(Character c, Item item, float deltaTime)
    {
        if (c.IsKeyDown(InputType.Aim) || !item.RequireAimToSecondaryUse)
        {
            item.SecondaryUse(deltaTime, c);
        }
        if (c.IsKeyDown(InputType.Use) && !item.IsShootable)
        {
            if (!item.RequireAimToUse || c.IsKeyDown(InputType.Aim))
            {
                item.Use(deltaTime, user: c);
            }
        }
        if (c.IsKeyDown(InputType.Shoot) && item.IsShootable)
        {
            if (!item.RequireAimToUse || c.IsKeyDown(InputType.Aim))
            {
                item.Use(deltaTime, user: c);
            }
#if CLIENT
            else if (item.RequireAimToUse && !c.IsKeyDown(InputType.Aim))
            {
                HintManager.OnShootWithoutAiming(c, item);
            }
#endif
        }
    }

    public static void ControlUseEquippedItems(Character c, float deltaTime)
    {
        CharacterInventory? inv = c.Inventory;
        var getSlots = inventorySlotsRef;
        var getSlotItems = itemSlotItemsRef;
        var getSlotsByType = charInvSlotsByTypeRef;
        if (inv == null || getSlots == null || getSlotItems == null || getSlotsByType == null) { return; }

        ControlEquippedItemCalls++;

        Dictionary<InvSlotType, List<Inventory.ItemSlot>> slotsByType = getSlotsByType(inv);
        Item? rightItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.RightHand, getSlotItems);
        Item? leftItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.LeftHand, getSlotItems);
        if (rightItem != null)
        {
            TryUseItem(c, rightItem, deltaTime);
        }
        if (leftItem != null && !ReferenceEquals(leftItem, rightItem))
        {
            TryUseItem(c, leftItem, deltaTime);
        }

        Inventory.ItemSlot[] slots = getSlots(inv);
        InvSlotType[] slotTypes = inv.SlotTypes;
        int slotCount = Math.Min(slots.Length, slotTypes.Length);
        for (int i = 0; i < slotCount; i++)
        {
            if (slotTypes[i] == InvSlotType.Any) { continue; }
            List<Item> slotItems = getSlotItems(slots[i]);
            if (slotItems.Count == 0) { continue; }
            Item item = slotItems[0];
            if (item == null) { continue; }

            Wearable? wearable = null;
            List<ItemComponent> comps = item.Components;
            int compCount = comps.Count;
            for (int k = 0; k < compCount; k++)
            {
                if (comps[k] is Wearable w)
                {
                    wearable = w;
                    break;
                }
            }
            if (wearable is not { AllowUseWhenWorn: true }) { continue; }

            bool duplicate = false;
            for (int s = 0; s < i; s++)
            {
                if (slotTypes[s] == InvSlotType.Any) { continue; }
                List<Item> prevItems = getSlotItems(slots[s]);
                if (prevItems.Count > 0 && ReferenceEquals(prevItems[0], item))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate)
            {
                TryUseItem(c, item, deltaTime);
            }
        }
    }

    public static void UpdateInventoryItemTransforms(Character c)
    {
        CharacterInventory? inv = c.Inventory;
        var getSlots = inventorySlotsRef;
        var getSlotItems = itemSlotItemsRef;
        if (inv == null || getSlots == null || getSlotItems == null) { return; }

        MovingInventoryTransformUpdates++;

        Inventory.ItemSlot[] slots = getSlots(inv);
        int slotCount = Math.Min(inv.Capacity, slots.Length);
        Vector2 simPos = c.SimPosition;
        Submarine? sub = c.Submarine;
        for (int i = 0; i < slotCount; i++)
        {
            List<Item> items = getSlotItems(slots[i]);
            int count = items.Count;
            for (int j = 0; j < count; j++)
            {
                Item item = items[j];
                if (item == null || item.body == null || item.body.Enabled) { continue; }
                item.SetTransform(simPos, 0.0f, forceSubmarine: sub);
            }
        }
    }

    private static void RemoveInternalOnlyLabels(List<CodeInstruction> list, int rangeStart, int rangeEnd, CodeInstruction target)
    {
        if (target.labels.Count == 0) { return; }

        var internalLabels = new HashSet<Label>();
        for (int i = rangeStart; i <= rangeEnd; i++)
        {
            if (list[i].operand is Label lbl)
            {
                internalLabels.Add(lbl);
            }
            else if (list[i].operand is Label[] lbls)
            {
                for (int k = 0; k < lbls.Length; k++) { internalLabels.Add(lbls[k]); }
            }
        }

        if (internalLabels.Count == 0) { return; }

        for (int i = 0; i < list.Count; i++)
        {
            if (i >= rangeStart && i <= rangeEnd) { continue; }
            if (list[i].operand is Label lbl)
            {
                internalLabels.Remove(lbl);
            }
            else if (list[i].operand is Label[] lbls)
            {
                for (int k = 0; k < lbls.Length; k++) { internalLabels.Remove(lbls[k]); }
            }
        }

        if (internalLabels.Count > 0)
        {
            target.labels.RemoveAll(l => internalLabels.Contains(l));
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_Character_Control(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mHeldItems = AccessTools.PropertyGetter(typeof(Character), nameof(Character.HeldItems));
        MethodInfo? mAllItems = AccessTools.PropertyGetter(typeof(Inventory), nameof(Inventory.AllItems));
        MethodInfo? mAllowUseWhenWorn = AccessTools.PropertyGetter(typeof(Wearable), nameof(Wearable.AllowUseWhenWorn));
        MethodInfo? mHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(ControlUseEquippedItems));

        if (mHeldItems == null || mAllItems == null || mAllowUseWhenWorn == null || mHelper == null)
        {
            return list;
        }

        // Anchor uniquely on Inventory::get_AllItems() inside the CanUseItemsWhenSelected block
        // (avoids matching the CLIENT-only DropItem HeldItems loop earlier in Character.Control).
        int allItemsIdx = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                ReferenceEquals(list[i].operand, mAllItems))
            {
                allItemsIdx = i;
                break;
            }
        }
        if (allItemsIdx < 10) { return list; }

        int heldItemsIdx = -1;
        for (int i = allItemsIdx - 1; i >= Math.Max(1, allItemsIdx - 35); i--)
        {
            if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) &&
                ReferenceEquals(list[i].operand, mHeldItems))
            {
                heldItemsIdx = i;
                break;
            }
        }
        if (heldItemsIdx < 1 || list[heldItemsIdx - 1].opcode != OpCodes.Ldarg_0) { return list; }

        int endFinallyIdx = -1;
        bool sawAllowUseWhenWorn = false;
        for (int i = allItemsIdx + 1; i < Math.Min(list.Count - 1, allItemsIdx + 55); i++)
        {
            if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                ReferenceEquals(list[i].operand, mAllowUseWhenWorn))
            {
                sawAllowUseWhenWorn = true;
            }
            if (list[i].opcode == OpCodes.Endfinally)
            {
                endFinallyIdx = i;
                break;
            }
        }
        if (!sawAllowUseWhenWorn || endFinallyIdx < 0 || endFinallyIdx + 1 >= list.Count) { return list; }

        int startIdx = heldItemsIdx - 1;
        int replaceCount = endFinallyIdx - startIdx + 1;

        var preservedLabels = new List<Label>(list[startIdx].labels);
        RemoveInternalOnlyLabels(list, startIdx, endFinallyIdx, list[endFinallyIdx + 1]);

        var replacement = new List<CodeInstruction>(3)
        {
            new CodeInstruction(OpCodes.Ldarg_0) { labels = preservedLabels },
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Call, mHelper)
        };

        list.RemoveRange(startIdx, replaceCount);
        list.InsertRange(startIdx, replacement);

        controlTranspilerApplied = true;
        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_Character_Update(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mGetInventory = AccessTools.PropertyGetter(typeof(Character), nameof(Character.Inventory));
        MethodInfo? mGetAllItems = AccessTools.Method(typeof(Inventory), nameof(Inventory.GetAllItems), new[] { typeof(bool) });
        FieldInfo? lastInvPosField = AccessTools.Field(typeof(Character), "lastInventoryItemSetTransformPosition");
        MethodInfo? mHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(UpdateInventoryItemTransforms));

        if (mGetInventory == null || mGetAllItems == null || lastInvPosField == null || mHelper == null)
        {
            return list;
        }

        int getAllIdx = -1;
        for (int i = 3; i < list.Count; i++)
        {
            if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                ReferenceEquals(list[i].operand, mGetAllItems) &&
                list[i - 1].opcode == OpCodes.Ldc_I4_0 &&
                (list[i - 2].opcode == OpCodes.Call || list[i - 2].opcode == OpCodes.Callvirt) &&
                ReferenceEquals(list[i - 2].operand, mGetInventory) &&
                list[i - 3].opcode == OpCodes.Ldarg_0)
            {
                getAllIdx = i;
                break;
            }
        }
        if (getAllIdx < 3) { return list; }

        int endFinallyIdx = -1;
        bool sawSetTransform = false;
        for (int i = getAllIdx + 1; i < Math.Min(list.Count - 4, getAllIdx + 50); i++)
        {
            if (list[i].operand is MethodInfo mi && mi.Name == nameof(Item.SetTransform))
            {
                sawSetTransform = true;
            }
            if (list[i].opcode == OpCodes.Endfinally)
            {
                endFinallyIdx = i;
                break;
            }
        }
        if (!sawSetTransform || endFinallyIdx < 0 || endFinallyIdx + 4 >= list.Count) { return list; }

        bool sawLastPosStore = false;
        for (int i = endFinallyIdx + 1; i <= Math.Min(list.Count - 1, endFinallyIdx + 6); i++)
        {
            if (list[i].opcode == OpCodes.Stfld && ReferenceEquals(list[i].operand, lastInvPosField))
            {
                sawLastPosStore = true;
                break;
            }
        }
        if (!sawLastPosStore) { return list; }

        int startIdx = getAllIdx - 3;
        int replaceCount = endFinallyIdx - startIdx + 1;

        var preservedLabels = new List<Label>(list[startIdx].labels);
        RemoveInternalOnlyLabels(list, startIdx, endFinallyIdx, list[endFinallyIdx + 1]);

        var replacement = new List<CodeInstruction>(2)
        {
            new CodeInstruction(OpCodes.Ldarg_0) { labels = preservedLabels },
            new CodeInstruction(OpCodes.Call, mHelper)
        };

        list.RemoveRange(startIdx, replaceCount);
        list.InsertRange(startIdx, replacement);

        updateTranspilerApplied = true;
        return list;
    }

    public static Limb? FindAfflictionTargetLimb(CharacterHealth health, int healthIndex)
    {
        CharacterHealthTargetLimbLookups++;
        AnimController anim = health.Character.AnimController;
        Limb[] limbs = anim.Limbs;

        Limb? severable = null;
        Limb? fallback = null;
        for (int i = limbs.Length - 1; i >= 0; i--)
        {
            Limb l = limbs[i];
            if (l.HealthIndex != healthIndex || l.IsSevered || l.Hidden) { continue; }
            if (l.IsAmputable) { return l; }
            if (severable == null && l.Params.CanBeSeveredAlive) { severable = l; }
            fallback ??= l;
        }

        return severable ?? fallback ?? anim.MainLimb;
    }

    private static IEnumerable<CodeInstruction> Transpile_CharacterHealth_Update(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        FieldInfo? fLimbHealths = AccessTools.Field(typeof(CharacterHealth), "limbHealths");
        MethodInfo? mGetMainLimb = AccessTools.PropertyGetter(typeof(Ragdoll), nameof(Ragdoll.MainLimb));
        MethodInfo? mHelper = AccessTools.Method(
            typeof(CharacterAndAfflictionOpt),
            nameof(FindAfflictionTargetLimb),
            new[] { typeof(CharacterHealth), typeof(int) });

        if (fLimbHealths == null || mGetMainLimb == null || mHelper == null)
        {
            return list;
        }

        int ldfldIdx = -1;
        for (int i = 4; i < list.Count - 10; i++)
        {
            if (list[i].opcode == OpCodes.Ldfld &&
                ReferenceEquals(list[i].operand, fLimbHealths) &&
                list[i - 1].opcode == OpCodes.Ldarg_0 &&
                list[i - 4].opcode == OpCodes.Newobj &&
                ((IlMatchHelpers.IsStloc(list[i - 3].opcode) && IlMatchHelpers.IsLdloc(list[i - 2].opcode)) ||
                 (list[i - 3].opcode == OpCodes.Dup && IlMatchHelpers.IsStloc(list[i - 2].opcode))))
            {
                ldfldIdx = i;
                break;
            }
        }
        if (ldfldIdx < 4) { return list; }

        int dcStart = ldfldIdx - 4;
        int ldarg0Idx = ldfldIdx - 1;
        int indexOfIdx = -1;
        for (int i = ldfldIdx + 1; i < Math.Min(list.Count - 2, ldfldIdx + 8); i++)
        {
            if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                list[i].operand is MethodInfo mi &&
                mi.Name == "IndexOf" &&
                list[i + 1].opcode == OpCodes.Stfld)
            {
                indexOfIdx = i;
                break;
            }
        }
        if (indexOfIdx < 0) { return list; }

        int lastOrDefaultCount = 0;
        int mainLimbIdx = -1;
        for (int i = indexOfIdx + 2; i < Math.Min(list.Count - 1, indexOfIdx + 90); i++)
        {
            if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) &&
                list[i].operand is MethodInfo mi)
            {
                if (mi.Name == "LastOrDefault")
                {
                    lastOrDefaultCount++;
                }
                else if (ReferenceEquals(mi, mGetMainLimb) && lastOrDefaultCount == 3)
                {
                    mainLimbIdx = i;
                    break;
                }
            }
        }
        if (mainLimbIdx < 0 || mainLimbIdx + 1 >= list.Count || !IlMatchHelpers.IsStloc(list[mainLimbIdx + 1].opcode))
        {
            return list;
        }

        var preservedLabels = new List<Label>(list[dcStart].labels);
        RemoveInternalOnlyLabels(list, dcStart, mainLimbIdx, list[mainLimbIdx + 1]);

        int indexExprLen = indexOfIdx - ldarg0Idx + 1;
        var replacement = new List<CodeInstruction>(indexExprLen + 2)
        {
            new CodeInstruction(OpCodes.Ldarg_0) { labels = preservedLabels }
        };
        for (int k = ldarg0Idx; k <= indexOfIdx; k++)
        {
            replacement.Add(new CodeInstruction(list[k].opcode, list[k].operand));
        }
        replacement.Add(new CodeInstruction(OpCodes.Call, mHelper));

        list.RemoveRange(dcStart, mainLimbIdx - dcStart + 1);
        list.InsertRange(dcStart, replacement);

        charHealthUpdateTranspilerApplied = true;
        return list;
    }

    public static bool HasReduceAfflictionAttacker(Character? attacker)
    {
        if (attacker == null)
        {
            SkippedNullAttackerReduceAbility++;
            return false;
        }
        return true;
    }

    private static IEnumerable<CodeInstruction> Transpile_CharacterHealth_ReduceMatchingAfflictions(
        IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mHelper = AccessTools.Method(
            typeof(CharacterAndAfflictionOpt),
            nameof(HasReduceAfflictionAttacker),
            new[] { typeof(Character) });
        if (mHelper == null) { return list; }

        int newObjIdx = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Newobj &&
                list[i].operand is ConstructorInfo ctor &&
                ctor.DeclaringType?.Name == "AbilityReduceAffliction")
            {
                if (newObjIdx >= 0) { return list; }
                newObjIdx = i;
            }
        }
        if (newObjIdx < 2) { return list; }

        int branchIdx = -1;
        Label afterIf = default;
        for (int i = newObjIdx - 1; i >= Math.Max(0, newObjIdx - 10); i--)
        {
            OpCode op = list[i].opcode;
            if ((op == OpCodes.Ble_Un || op == OpCodes.Ble_Un_S ||
                 op == OpCodes.Ble || op == OpCodes.Ble_S ||
                 IlMatchHelpers.IsBrfalse(op)) &&
                list[i].operand is Label lbl)
            {
                branchIdx = i;
                afterIf = lbl;
                break;
            }
        }
        if (branchIdx < 0) { return list; }

        bool sawCheckTalents = false;
        int afterIfIdx = -1;
        for (int i = newObjIdx + 1; i < Math.Min(list.Count, newObjIdx + 30); i++)
        {
            if (list[i].operand is MethodInfo mi && mi.Name == nameof(Character.CheckTalents))
            {
                sawCheckTalents = true;
            }
            if (list[i].labels.Contains(afterIf))
            {
                afterIfIdx = i;
                break;
            }
        }
        if (!sawCheckTalents || afterIfIdx < 0) { return list; }

        int insertIdx = branchIdx + 1;
        var preservedLabels = new List<Label>(list[insertIdx].labels);
        list[insertIdx].labels.Clear();

        var guard = new List<CodeInstruction>(3)
        {
            new CodeInstruction(OpCodes.Ldarg_3) { labels = preservedLabels },
            new CodeInstruction(OpCodes.Call, mHelper),
            new CodeInstruction(OpCodes.Brfalse, afterIf)
        };
        list.InsertRange(insertIdx, guard);

        charHealthReduceTranspilerApplied = true;
        return list;
    }

#if CLIENT
    public static bool ShouldClearSlotHoverOnDualHold(bool mouseOn)
    {
        if (!mouseOn)
        {
            SkippedInventoryDualHoldChecks++;
            return false;
        }
        return PlayerInput.PrimaryMouseButtonHeld() && PlayerInput.SecondaryMouseButtonHeld();
    }

    public static bool ShouldClearEquipButtonHoverOnDualHold(VisualSlot slot)
    {
        if (slot.EquipButtonState != GUIComponent.ComponentState.Hover)
        {
            SkippedEquipButtonDualHoldChecks++;
            return false;
        }
        return PlayerInput.PrimaryMouseButtonHeld() && PlayerInput.SecondaryMouseButtonHeld();
    }

    private static CodeInstruction CloneLoadLocal(CodeInstruction src) => new(src.opcode, src.operand);

    private static bool TryBuildMatchingLdloc(CodeInstruction stlocInstr, out CodeInstruction? ldlocInstr)
    {
        if (stlocInstr.opcode == OpCodes.Stloc_0) { ldlocInstr = new CodeInstruction(OpCodes.Ldloc_0); return true; }
        if (stlocInstr.opcode == OpCodes.Stloc_1) { ldlocInstr = new CodeInstruction(OpCodes.Ldloc_1); return true; }
        if (stlocInstr.opcode == OpCodes.Stloc_2) { ldlocInstr = new CodeInstruction(OpCodes.Ldloc_2); return true; }
        if (stlocInstr.opcode == OpCodes.Stloc_3) { ldlocInstr = new CodeInstruction(OpCodes.Ldloc_3); return true; }
        if (stlocInstr.opcode == OpCodes.Stloc_S) { ldlocInstr = new CodeInstruction(OpCodes.Ldloc_S, stlocInstr.operand); return true; }
        if (stlocInstr.opcode == OpCodes.Stloc) { ldlocInstr = new CodeInstruction(OpCodes.Ldloc, stlocInstr.operand); return true; }
        ldlocInstr = null;
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpile_Inventory_UpdateSlot(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mPrimaryHeld = AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.PrimaryMouseButtonHeld), Type.EmptyTypes);
        MethodInfo? mSecondaryHeld = AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.SecondaryMouseButtonHeld), Type.EmptyTypes);
        MethodInfo? mHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(ShouldClearSlotHoverOnDualHold), new[] { typeof(bool) });

        if (mPrimaryHeld == null || mSecondaryHeld == null || mHelper == null)
        {
            return list;
        }

        for (int i = 0; i <= list.Count - 7; i++)
        {
            if (list[i].opcode == OpCodes.Call &&
                ReferenceEquals(list[i].operand, mPrimaryHeld) &&
                IlMatchHelpers.IsBrfalse(list[i + 1].opcode) &&
                list[i + 1].operand is Label skipLabel &&
                list[i + 2].opcode == OpCodes.Call &&
                ReferenceEquals(list[i + 2].operand, mSecondaryHeld) &&
                IlMatchHelpers.IsBrfalse(list[i + 3].opcode) &&
                list[i + 4].opcode == OpCodes.Ldc_I4_0 &&
                TryBuildMatchingLdloc(list[i + 5], out CodeInstruction? ldlocMouseOn) &&
                ldlocMouseOn != null &&
                list[i + 6].labels.Contains(skipLabel))
            {
                ldlocMouseOn.labels.AddRange(list[i].labels);

                var replacement = new List<CodeInstruction>(3)
                {
                    ldlocMouseOn,
                    new CodeInstruction(OpCodes.Call, mHelper),
                    new CodeInstruction(OpCodes.Brfalse, skipLabel)
                };

                list.RemoveRange(i, 4);
                list.InsertRange(i, replacement);
                invUpdateSlotTranspilerApplied = true;
                return list;
            }
        }

        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_CharacterInventory_HandleButtonEquipStates(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mPrimaryHeld = AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.PrimaryMouseButtonHeld), Type.EmptyTypes);
        MethodInfo? mSecondaryHeld = AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.SecondaryMouseButtonHeld), Type.EmptyTypes);
        FieldInfo? fEquipState = AccessTools.Field(typeof(VisualSlot), nameof(VisualSlot.EquipButtonState));
        MethodInfo? mHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(ShouldClearEquipButtonHoverOnDualHold), new[] { typeof(VisualSlot) });

        if (mPrimaryHeld == null || mSecondaryHeld == null || fEquipState == null || mHelper == null)
        {
            return list;
        }

        for (int i = 0; i <= list.Count - 8; i++)
        {
            if (list[i].opcode == OpCodes.Call &&
                ReferenceEquals(list[i].operand, mPrimaryHeld) &&
                IlMatchHelpers.IsBrfalse(list[i + 1].opcode) &&
                list[i + 1].operand is Label skipLabel &&
                list[i + 2].opcode == OpCodes.Call &&
                ReferenceEquals(list[i + 2].operand, mSecondaryHeld) &&
                IlMatchHelpers.IsBrfalse(list[i + 3].opcode) &&
                list[i + 4].opcode == OpCodes.Ldarg_2 &&
                list[i + 5].opcode == OpCodes.Ldc_I4_0 &&
                list[i + 6].opcode == OpCodes.Stfld &&
                ReferenceEquals(list[i + 6].operand, fEquipState) &&
                list[i + 7].labels.Contains(skipLabel))
            {
                var loadSlot = new CodeInstruction(OpCodes.Ldarg_2);
                loadSlot.labels.AddRange(list[i].labels);

                var replacement = new List<CodeInstruction>(3)
                {
                    loadSlot,
                    new CodeInstruction(OpCodes.Call, mHelper),
                    new CodeInstruction(OpCodes.Brfalse, skipLabel)
                };

                list.RemoveRange(i, 4);
                list.InsertRange(i, replacement);
                equipButtonTranspilerApplied = true;
                return list;
            }
        }

        return list;
    }

    private static bool EnumerableContainsItem(IEnumerable<MapEntity> visible, Item item)
    {
        foreach (MapEntity entity in visible)
        {
            if (ReferenceEquals(entity, item)) { return true; }
        }
        return false;
    }

    public static void PopulateBrokenItems(Character character)
    {
        List<Item>? brokenItems = hudBrokenItemsList ??= hudBrokenItemsField?.GetValue(null) as List<Item>;
        if (brokenItems == null) { return; }

        BrokenItemScans++;

        // Item.RepairableItems returns Barotrauma's maintained List<Item> _repairableItems (only items with >= 1 Repairable).
        List<Item> source = Item.RepairableItems as List<Item> ?? Item.ItemList;
        int itemCount = source.Count;
        if (itemCount == 0) { return; }

        CharacterTeamType charTeam = character.TeamID;
        IEnumerable<MapEntity>? visibleRaw = Submarine.VisibleEntities;
        List<MapEntity>? visibleList = visibleRaw as List<MapEntity>;
        bool hasCharPos = false;
        Vector2 charWorldPos = default;
        Vector2 charSimPos = default;

        for (int i = 0; i < itemCount; i++)
        {
            Item item = source[i];
            Submarine? sub = item.Submarine;
            if (sub == null || sub.TeamID != charTeam || sub.Info.IsWreck) { continue; }

            List<Repairable> repairables = item.Repairables;
            int repCount = repairables.Count;
            bool belowThreshold = false;
            for (int r = 0; r < repCount; r++)
            {
                if (repairables[r].IsBelowRepairIconThreshold)
                {
                    belowThreshold = true;
                    break;
                }
            }
            if (!belowThreshold) { continue; }

            if (visibleList != null)
            {
                if (!visibleList.Contains(item)) { continue; }
            }
            else if (visibleRaw != null && !EnumerableContainsItem(visibleRaw, item))
            {
                continue;
            }

            if (!hasCharPos)
            {
                charWorldPos = character.WorldPosition;
                charSimPos = character.SimPosition;
                hasCharPos = true;
            }

            Vector2 diff = item.WorldPosition - charWorldPos;
            if (Submarine.CheckVisibility(charSimPos, charSimPos + ConvertUnits.ToSimUnits(diff)) == null)
            {
                brokenItems.Add(item);
            }
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_CharacterHUD_Update(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        FieldInfo? fItemList = AccessTools.Field(typeof(Item), nameof(Item.ItemList));
        FieldInfo? fBrokenTimer = AccessTools.Field(typeof(CharacterHUD), "brokenItemsCheckTimer");
        FieldInfo? fBrokenItems = AccessTools.Field(typeof(CharacterHUD), "brokenItems");
        MethodInfo? mGetRepairables = AccessTools.PropertyGetter(typeof(Item), nameof(Item.Repairables));
        MethodInfo? mHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(PopulateBrokenItems), new[] { typeof(Character) });

        if (fItemList == null || fBrokenTimer == null || fBrokenItems == null || mGetRepairables == null || mHelper == null)
        {
            return list;
        }

        int startIdx = -1;
        for (int i = 1; i < list.Count - 10; i++)
        {
            if (list[i].opcode == OpCodes.Ldsfld &&
                ReferenceEquals(list[i].operand, fItemList) &&
                list[i - 1].opcode == OpCodes.Stsfld &&
                ReferenceEquals(list[i - 1].operand, fBrokenTimer))
            {
                startIdx = i;
                break;
            }
        }
        if (startIdx < 1) { return list; }

        int endFinallyIdx = -1;
        bool sawRepairables = false;
        bool sawBrokenItemsAdd = false;
        for (int i = startIdx + 1; i < Math.Min(list.Count - 1, startIdx + 120); i++)
        {
            if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                ReferenceEquals(list[i].operand, mGetRepairables))
            {
                sawRepairables = true;
            }
            if (list[i].opcode == OpCodes.Ldsfld && ReferenceEquals(list[i].operand, fBrokenItems))
            {
                sawBrokenItemsAdd = true;
            }
            if (list[i].opcode == OpCodes.Endfinally)
            {
                endFinallyIdx = i;
                break;
            }
        }
        if (!sawRepairables || !sawBrokenItemsAdd || endFinallyIdx < 0 || endFinallyIdx + 1 >= list.Count)
        {
            return list;
        }

        int replaceCount = endFinallyIdx - startIdx + 1;
        var preservedLabels = new List<Label>(list[startIdx].labels);
        RemoveInternalOnlyLabels(list, startIdx, endFinallyIdx, list[endFinallyIdx + 1]);

        var replacement = new List<CodeInstruction>(2)
        {
            new CodeInstruction(OpCodes.Ldarg_1) { labels = preservedLabels },
            new CodeInstruction(OpCodes.Call, mHelper)
        };

        list.RemoveRange(startIdx, replaceCount);
        list.InsertRange(startIdx, replacement);

        hudBrokenItemsTranspilerApplied = true;
        return list;
    }

    public static void UpdateStatusIconToolTipCached(
        CharacterHealth health,
        GUIComponent matchingIcon,
        Affliction affliction,
        Color color)
    {
        var getPressure = charHealthPressureAfflictionRef;
        var getOxygenLow = charHealthOxygenLowAfflictionRef;

        byte kind;
        if (getPressure != null && ReferenceEquals(affliction, getPressure(health)))
        {
            kind = 1;
        }
        else if (getOxygenLow != null && ReferenceEquals(affliction, getOxygenLow(health)))
        {
            kind = 2;
        }
        else if (affliction.Prefab.ShowDescriptionInTooltip)
        {
            kind = 3;
        }
        else
        {
            kind = 4;
        }

        int strengthBucket = 0;
        uint colorPacked = 0u;
        if (kind == 3)
        {
            float s = affliction.Strength;
            if (s <= 0.0f) { strengthBucket = 0; }
            else if (s < 2.0f) { strengthBucket = 1 + (int)MathF.Floor(s * 10.0f); }
            else { strengthBucket = 21 + (int)MathF.Floor(s); }
            colorPacked = color.PackedValue;
        }

        LanguageIdentifier lang = GameSettings.CurrentConfig.Language;
        int langVer = TextManager.LanguageVersion;

        var table = statusIconTooltipCache ??= new ConditionalWeakTable<GUIComponent, StatusIconTooltipCacheEntry>();
        if (table.TryGetValue(matchingIcon, out StatusIconTooltipCacheEntry? entry) &&
            entry.Kind == kind &&
            ReferenceEquals(entry.Prefab, affliction.Prefab) &&
            entry.ColorPacked == colorPacked &&
            entry.StrengthBucket == strengthBucket &&
            entry.Language == lang &&
            entry.LanguageVersion == langVer &&
            entry.CachedToolTip != null &&
            ReferenceEquals(matchingIcon.ToolTip, entry.CachedToolTip))
        {
            StatusHudTooltipCacheHits++;
            return;
        }

        StatusHudTooltipCacheMisses++;

        LocalizedString rawTip;
        switch (kind)
        {
            case 1:
                rawTip = TextManager.Get("PressureHUDWarning");
                break;
            case 2:
                rawTip = TextManager.Get("OxygenHUDWarning");
                break;
            case 3:
                rawTip = (LocalizedString)($"‖color:{color.ToStringHex()}‖{affliction.Prefab.Name}‖color:end‖\n")
                    + affliction.Prefab.GetDescription(affliction.Strength, AfflictionPrefab.Description.TargetType.Self);
                break;
            default:
                rawTip = matchingIcon.ToolTip != null
                    ? (LocalizedString)matchingIcon.ToolTip
                    : (LocalizedString)string.Empty;
                break;
        }

        RichString richTip = RichString.Rich(rawTip);
        matchingIcon.ToolTip = richTip;

        if (entry == null)
        {
            entry = new StatusIconTooltipCacheEntry();
            table.AddOrUpdate(matchingIcon, entry);
        }
        entry.Prefab = affliction.Prefab;
        entry.Kind = kind;
        entry.ColorPacked = colorPacked;
        entry.StrengthBucket = strengthBucket;
        entry.Language = lang;
        entry.LanguageVersion = langVer;
        entry.CachedToolTip = richTip;
    }

    public static void UpdateHiddenAfflictionCountTextCached(GUIButton button, int count)
    {
        var table = hiddenCountCache ??= new ConditionalWeakTable<GUIButton, StrongBox<int>>();
        if (table.TryGetValue(button, out StrongBox<int>? prev) && prev.Value == count)
        {
            StatusHudHiddenCountCacheHits++;
            return;
        }

        LocalizedString text;
        if ((uint)count < (uint)cachedPlusCountTexts.Length)
        {
            text = cachedPlusCountTexts[count] ??= (LocalizedString)$"+{count}";
        }
        else
        {
            text = $"+{count}";
        }

        button.Text = text;
        if (prev != null)
        {
            prev.Value = count;
        }
        else
        {
            table.AddOrUpdate(button, new StrongBox<int>(count));
        }
    }

    public static void RemoveNonExistentIconsFast(CharacterHealth health, GUIComponent container)
    {
        var getStatusIcons = charHealthStatusIconsRef;
        var getVisibleTime = charHealthStatusIconVisibleTimeRef;
        if (getStatusIcons == null || getVisibleTime == null || container == null) { return; }

        StatusHudRemoveIconsCalls++;

        List<Affliction> icons = getStatusIcons(health);
        Dictionary<AfflictionPrefab, float> visibleTime = getVisibleTime(health);
        int iconCount = icons.Count;

        for (int i = container.CountChildren - 1; i >= 0; i--)
        {
            GUIComponent child = container.GetChild(i);
            if (child.UserData is not AfflictionPrefab afflictionPrefab) { continue; }

            bool exists = false;
            for (int j = 0; j < iconCount; j++)
            {
                if (icons[j].Prefab == afflictionPrefab)
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
            {
                container.RemoveChild(child);
                visibleTime.Remove(afflictionPrefab);
            }
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_CharacterHealth_UpdateStatusHUD(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);

        FieldInfo? fAffPrefab = AccessTools.Field(typeof(Affliction), nameof(Affliction.Prefab));
        FieldInfo? fShowDesc = AccessTools.Field(typeof(AfflictionPrefab), nameof(AfflictionPrefab.ShowDescriptionInTooltip));
        FieldInfo? fPressure = AccessTools.Field(typeof(CharacterHealth), "pressureAffliction");
        FieldInfo? fOxygenLow = AccessTools.Field(typeof(CharacterHealth), "oxygenLowAffliction");
        FieldInfo? fShowHiddenBtn = AccessTools.Field(typeof(CharacterHealth), "showHiddenAfflictionsButton");
        FieldInfo? fHiddenContainer = AccessTools.Field(typeof(CharacterHealth), "hiddenAfflictionIconContainer");
        MethodInfo? mGetToolTip = AccessTools.PropertyGetter(typeof(GUIComponent), nameof(GUIComponent.ToolTip));
        MethodInfo? mSetToolTip = AccessTools.PropertySetter(typeof(GUIComponent), nameof(GUIComponent.ToolTip));
        MethodInfo? mRich = AccessTools.Method(typeof(RichString), nameof(RichString.Rich), new[] { typeof(LocalizedString), typeof(Func<string, string>) });
        MethodInfo? mToStringHex = AccessTools.Method(typeof(XMLExtensions), nameof(XMLExtensions.ToStringHex), new[] { typeof(Color) });
        MethodInfo? mGetCountChildren = AccessTools.PropertyGetter(typeof(GUIComponent), nameof(GUIComponent.CountChildren));
        MethodInfo? mBtnSetText = AccessTools.PropertySetter(typeof(GUIButton), nameof(GUIButton.Text));
        MethodInfo? mTipHelper = AccessTools.Method(
            typeof(CharacterAndAfflictionOpt),
            nameof(UpdateStatusIconToolTipCached),
            new[] { typeof(CharacterHealth), typeof(GUIComponent), typeof(Affliction), typeof(Color) });
        MethodInfo? mCountHelper = AccessTools.Method(
            typeof(CharacterAndAfflictionOpt),
            nameof(UpdateHiddenAfflictionCountTextCached),
            new[] { typeof(GUIButton), typeof(int) });

        if (fAffPrefab == null || fShowDesc == null || fPressure == null || fOxygenLow == null ||
            fShowHiddenBtn == null || fHiddenContainer == null ||
            mGetToolTip == null || mSetToolTip == null || mRich == null || mToStringHex == null ||
            mGetCountChildren == null || mBtnSetText == null || mTipHelper == null || mCountHelper == null)
        {
            return list;
        }

        // Locate Spot 1: tooltip update block inside the statusIcons foreach loop
        int tipStartIdx = -1;
        int tipEndIdx = -1;
        CodeInstruction? ldlocAffliction = null;
        CodeInstruction? ldlocMatchingIcon = null;
        CodeInstruction? ldlocColor = null;

        for (int i = 10; i < list.Count - 1; i++)
        {
            if (list[i].opcode == OpCodes.Call &&
                ReferenceEquals(list[i].operand, mRich) &&
                list[i + 1].opcode == OpCodes.Callvirt &&
                ReferenceEquals(list[i + 1].operand, mSetToolTip))
            {
                int showDescIdx = -1;
                for (int j = i - 1; j >= Math.Max(2, i - 90); j--)
                {
                    if (list[j].opcode == OpCodes.Ldfld &&
                        ReferenceEquals(list[j].operand, fShowDesc) &&
                        list[j - 1].opcode == OpCodes.Ldfld &&
                        ReferenceEquals(list[j - 1].operand, fAffPrefab) &&
                        IlMatchHelpers.IsLdloc(list[j - 2].opcode))
                    {
                        showDescIdx = j;
                        break;
                    }
                }
                if (showDescIdx < 2) { continue; }

                bool sawPressure = false;
                bool sawOxygenLow = false;
                CodeInstruction? foundColor = null;
                CodeInstruction? foundIcon = null;

                for (int j = showDescIdx + 1; j < i; j++)
                {
                    if (list[j].opcode == OpCodes.Ldfld && ReferenceEquals(list[j].operand, fPressure))
                    {
                        sawPressure = true;
                    }
                    if (list[j].opcode == OpCodes.Ldfld && ReferenceEquals(list[j].operand, fOxygenLow))
                    {
                        sawOxygenLow = true;
                    }
                    if (foundColor == null &&
                        list[j].opcode == OpCodes.Call &&
                        ReferenceEquals(list[j].operand, mToStringHex) &&
                        j >= 1 && IlMatchHelpers.IsLdloc(list[j - 1].opcode))
                    {
                        foundColor = CloneLoadLocal(list[j - 1]);
                    }
                    if (list[j].opcode == OpCodes.Callvirt &&
                        ReferenceEquals(list[j].operand, mGetToolTip) &&
                        j >= 1 && IlMatchHelpers.IsLdloc(list[j - 1].opcode))
                    {
                        foundIcon = CloneLoadLocal(list[j - 1]);
                    }
                }

                if (sawPressure && sawOxygenLow && foundColor != null && foundIcon != null)
                {
                    tipStartIdx = showDescIdx - 2;
                    tipEndIdx = i + 1;
                    ldlocAffliction = CloneLoadLocal(list[tipStartIdx]);
                    ldlocMatchingIcon = foundIcon;
                    ldlocColor = foundColor;
                    break;
                }
            }
        }

        // Locate Spot 2: showHiddenAfflictionsButton.Text = $"+{hiddenAfflictionIconContainer.CountChildren}";
        int countStartIdx = -1;
        int countEndIdx = -1;
        for (int i = Math.Max(0, tipEndIdx + 1); i < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Callvirt && ReferenceEquals(list[i].operand, mBtnSetText))
            {
                bool sawPlus = false;
                bool sawCountChildren = false;
                int btnStart = -1;
                for (int j = i - 1; j >= Math.Max(1, i - 30); j--)
                {
                    if (list[j].opcode == OpCodes.Ldstr && Equals(list[j].operand, "+"))
                    {
                        sawPlus = true;
                    }
                    if (list[j].opcode == OpCodes.Callvirt &&
                        ReferenceEquals(list[j].operand, mGetCountChildren) &&
                        j >= 1 && list[j - 1].opcode == OpCodes.Ldfld &&
                        ReferenceEquals(list[j - 1].operand, fHiddenContainer))
                    {
                        sawCountChildren = true;
                    }
                    if (list[j].opcode == OpCodes.Ldfld &&
                        ReferenceEquals(list[j].operand, fShowHiddenBtn) &&
                        list[j - 1].opcode == OpCodes.Ldarg_0)
                    {
                        btnStart = j - 1;
                        break;
                    }
                }

                if (btnStart >= 0 && sawPlus && sawCountChildren)
                {
                    countStartIdx = btnStart;
                    countEndIdx = i;
                    break;
                }
            }
        }

        if (tipStartIdx < 0 || tipEndIdx + 1 >= list.Count ||
            ldlocAffliction == null || ldlocMatchingIcon == null || ldlocColor == null ||
            countStartIdx <= tipEndIdx || countEndIdx < 0)
        {
            return list;
        }

        // Apply higher-index edit (Spot 2) first so Spot 1 indices stay valid.
        var countLabels = new List<Label>(list[countStartIdx].labels);
        var countReplacement = new List<CodeInstruction>(6)
        {
            new CodeInstruction(OpCodes.Ldarg_0) { labels = countLabels },
            new CodeInstruction(OpCodes.Ldfld, fShowHiddenBtn),
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, fHiddenContainer),
            new CodeInstruction(OpCodes.Callvirt, mGetCountChildren),
            new CodeInstruction(OpCodes.Call, mCountHelper)
        };
        list.RemoveRange(countStartIdx, countEndIdx - countStartIdx + 1);
        list.InsertRange(countStartIdx, countReplacement);

        // Apply lower-index edit (Spot 1).
        var tipLabels = new List<Label>(list[tipStartIdx].labels);
        RemoveInternalOnlyLabels(list, tipStartIdx, tipEndIdx, list[tipEndIdx + 1]);
        var tipReplacement = new List<CodeInstruction>(5)
        {
            new CodeInstruction(OpCodes.Ldarg_0) { labels = tipLabels },
            ldlocMatchingIcon,
            ldlocAffliction,
            ldlocColor,
            new CodeInstruction(OpCodes.Call, mTipHelper)
        };
        list.RemoveRange(tipStartIdx, tipEndIdx - tipStartIdx + 1);
        list.InsertRange(tipStartIdx, tipReplacement);

        if (charHealthStatusIconsRef != null && charHealthStatusIconVisibleTimeRef != null)
        {
            MethodInfo? mRemoveHelper = AccessTools.Method(
                typeof(CharacterAndAfflictionOpt),
                nameof(RemoveNonExistentIconsFast),
                new[] { typeof(CharacterHealth), typeof(GUIComponent) });
            if (mRemoveHelper != null)
            {
                int replacedRemoveCalls = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) &&
                        list[i].operand is MethodInfo mi &&
                        mi.DeclaringType == typeof(CharacterHealth) &&
                        !mi.IsStatic &&
                        mi.Name.Contains("RemoveNonExistentIcons", StringComparison.Ordinal))
                    {
                        ParameterInfo[] ps = mi.GetParameters();
                        if (ps.Length == 1 && ps[0].ParameterType == typeof(GUIComponent))
                        {
                            list[i].opcode = OpCodes.Call;
                            list[i].operand = mRemoveHelper;
                            replacedRemoveCalls++;
                        }
                    }
                }
                statusHudRemoveIconsReplaced = replacedRemoveCalls > 0;
            }
        }

        statusHudTranspilerApplied = true;
        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AccumulateMaxAimOffset(Item item, ref bool hasValue, ref float maxOffset)
    {
        List<ItemComponent> comps = item.Components;
        int count = comps.Count;
        for (int i = 0; i < count; i++)
        {
            if (comps[i] is Holdable { Aimable: true } holdable)
            {
                float offset = holdable.CameraAimOffset;
                if (!hasValue || offset > maxOffset)
                {
                    maxOffset = offset;
                    hasValue = true;
                }
            }
        }
    }

    public static float? GetMaxHeldCameraAimOffset(Character c)
    {
        if (!c.IsKeyDown(InputType.Aim))
        {
            ControlLocalAimOffsetSkipped++;
            return null;
        }
        ControlLocalAimOffsetCalls++;
        CharacterInventory? inv = c.Inventory;
        var getSlotsByType = charInvSlotsByTypeRef;
        var getSlotItems = itemSlotItemsRef;
        if (inv == null || getSlotsByType == null || getSlotItems == null) { return null; }

        Dictionary<InvSlotType, List<Inventory.ItemSlot>> slotsByType = getSlotsByType(inv);
        Item? rightItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.RightHand, getSlotItems);
        Item? leftItem = GetFirstItemInLimbSlot(slotsByType, InvSlotType.LeftHand, getSlotItems);

        bool hasValue = false;
        float maxOffset = 0.0f;
        if (rightItem != null)
        {
            AccumulateMaxAimOffset(rightItem, ref hasValue, ref maxOffset);
        }
        if (leftItem != null && !ReferenceEquals(leftItem, rightItem))
        {
            AccumulateMaxAimOffset(leftItem, ref hasValue, ref maxOffset);
        }

        return hasValue ? maxOffset : null;
    }

    public static bool SelectedItemHasDrawableHud(Character c)
    {
        Item? selected = c.SelectedItem;
        if (selected == null) { return false; }

        List<ItemComponent> comps = selected.Components;
        int count = comps.Count;
        for (int i = 0; i < count; i++)
        {
            ItemComponent? ic = comps[i];
            if (ic?.GuiFrame != null && ic.ShouldDrawHUD(c))
            {
                return true;
            }
        }
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpile_Character_ControlLocalPlayer(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mHeldItems = AccessTools.PropertyGetter(typeof(Character), nameof(Character.HeldItems));
        MethodInfo? mSelectedItem = AccessTools.PropertyGetter(typeof(Character), nameof(Character.SelectedItem));
        MethodInfo? mItemComponents = AccessTools.PropertyGetter(typeof(Item), nameof(Item.Components));
        MethodInfo? mAimHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(GetMaxHeldCameraAimOffset), new[] { typeof(Character) });
        MethodInfo? mHudHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(SelectedItemHasDrawableHud), new[] { typeof(Character) });

        if (mHeldItems == null || mAimHelper == null) { return list; }

        int aimStart = -1;
        int aimEnd = -1;
        for (int i = 1; i < list.Count; i++)
        {
            if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) &&
                ReferenceEquals(list[i].operand, mHeldItems) &&
                list[i - 1].opcode == OpCodes.Ldarg_0)
            {
                bool sawSelectMany = false;
                bool sawWhere = false;
                for (int j = i + 1; j < Math.Min(list.Count, i + 45); j++)
                {
                    if (list[j].operand is MethodInfo mi)
                    {
                        if (mi.Name == "SelectMany") { sawSelectMany = true; }
                        else if (mi.Name == "Where") { sawWhere = true; }
                        else if (mi.Name == "MaxOrNull" && mi.ReturnType == typeof(float?) && sawSelectMany && sawWhere)
                        {
                            aimStart = i - 1;
                            aimEnd = j;
                            break;
                        }
                    }
                }
                if (aimStart >= 0) { break; }
            }
        }
        if (aimStart < 0 || aimEnd + 1 >= list.Count) { return list; }

        int hudStart = -1;
        int hudEnd = -1;
        if (mSelectedItem != null && mItemComponents != null && mHudHelper != null)
        {
            for (int i = aimEnd + 1; i <= list.Count - 7; i++)
            {
                if (list[i].opcode == OpCodes.Ldarg_0 &&
                    (list[i + 1].opcode == OpCodes.Call || list[i + 1].opcode == OpCodes.Callvirt) &&
                    ReferenceEquals(list[i + 1].operand, mSelectedItem) &&
                    (list[i + 2].opcode == OpCodes.Callvirt || list[i + 2].opcode == OpCodes.Call) &&
                    ReferenceEquals(list[i + 2].operand, mItemComponents) &&
                    list[i + 3].opcode == OpCodes.Ldarg_0 &&
                    list[i + 4].opcode == OpCodes.Ldftn &&
                    list[i + 5].opcode == OpCodes.Newobj &&
                    list[i + 6].opcode == OpCodes.Call &&
                    list[i + 6].operand is MethodInfo anyMi &&
                    anyMi.Name == "Any")
                {
                    hudStart = i;
                    hudEnd = i + 6;
                    break;
                }
            }
        }

        if (hudStart > aimEnd && hudEnd < list.Count)
        {
            var hudLabels = new List<Label>(list[hudStart].labels);
            var hudReplacement = new List<CodeInstruction>(2)
            {
                new CodeInstruction(OpCodes.Ldarg_0) { labels = hudLabels },
                new CodeInstruction(OpCodes.Call, mHudHelper)
            };
            list.RemoveRange(hudStart, hudEnd - hudStart + 1);
            list.InsertRange(hudStart, hudReplacement);
        }

        var aimLabels = new List<Label>(list[aimStart].labels);
        RemoveInternalOnlyLabels(list, aimStart, aimEnd, list[aimEnd + 1]);
        var aimReplacement = new List<CodeInstruction>(2)
        {
            new CodeInstruction(OpCodes.Ldarg_0) { labels = aimLabels },
            new CodeInstruction(OpCodes.Call, mAimHelper)
        };
        list.RemoveRange(aimStart, aimEnd - aimStart + 1);
        list.InsertRange(aimStart, aimReplacement);

        controlLocalTranspilerApplied = true;
        return list;
    }

    public static Item? GetFirstSlotItemFast(Inventory.ItemSlot slot)
    {
        var getSlotItems = itemSlotItemsRef;
        if (getSlotItems == null) { return slot.FirstOrDefault(); }
        List<Item> items = getSlotItems(slot);
        return items.Count > 0 ? items[0] : null;
    }

    public static bool GetShowEquipButtonFast(Inventory.ItemSlot slot)
    {
        var getSlotItems = itemSlotItemsRef;
        var getAllowed = itemAllowedSlotsRef;
        if (getSlotItems == null || getAllowed == null) { return slot.ShowEquipButton; }

        List<Item> items = getSlotItems(slot);
        if (items.Count == 0) { return false; }
        Item? item = items[0];
        if (item == null) { return false; }

        HashSet<InvSlotType> allowed = getAllowed(item);
        if (allowed.Count <= 1) { return false; }
        foreach (InvSlotType slotType in allowed)
        {
            if (slotType != InvSlotType.Any)
            {
                return true;
            }
        }
        return false;
    }

    public static void PruneOwnHighlightedSubInventorySlots(CharacterInventory inv)
    {
        CharInvPruneCalls++;
        var getHighlighted = invHighlightedSubSlotsRef;
        var getSlots = inventorySlotsRef;
        if (getHighlighted == null || getSlots == null) { return; }

        HashSet<Inventory.SlotReference>? highlighted = getHighlighted();
        if (highlighted == null || highlighted.Count == 0) { return; }

        Inventory.ItemSlot[] slots = getSlots(inv);
        Character? controlled = Character.Controlled;
        List<Item> dragging = Inventory.DraggingItems;
        bool hasDragging = dragging.Count > 0;

        pruneSubSlotScratch.Clear();
        foreach (Inventory.SlotReference s in highlighted)
        {
            if (!ReferenceEquals(s.ParentInventory, inv)) { continue; }

            bool remove =
                s.SlotIndex < 0 || s.SlotIndex >= slots.Length || slots[s.SlotIndex] == null ||
                (controlled != null && !controlled.CanAccessInventory(s.Inventory));

            if (!remove && s.Item != null)
            {
                if (!ReferenceEquals(s.Item.ParentInventory, inv) || (hasDragging && dragging.Contains(s.Item)))
                {
                    remove = true;
                }
            }

            if (remove)
            {
                pruneSubSlotScratch.Add(s);
            }
        }

        int removeCount = pruneSubSlotScratch.Count;
        if (removeCount > 0)
        {
            for (int i = 0; i < removeCount; i++)
            {
                highlighted.Remove(pruneSubSlotScratch[i]);
            }
            pruneSubSlotScratch.Clear();
        }
    }

    public static void ActivateSelectedSlotSubInventory(CharacterInventory inv, float deltaTime, Camera cam)
    {
        var getSelected = invSelectedSlotRef;
        var getHighlighted = invHighlightedSubSlotsRef;
        var getHideList = charInvHideSubInventoriesRef;
        var getChar = charInvCharacterRef;
        var getSubInv = invGetSubInventory;
        var showSubInv = charInvShowSubInventory;
        if (getSelected == null || getHighlighted == null || getHideList == null ||
            getChar == null || getSubInv == null || showSubInv == null)
        {
            return;
        }

        Inventory.SlotReference? selected = getSelected();
        if (selected == null) { return; }

        Inventory? subInventory = getSubInv(inv, selected.SlotIndex);
        if (subInventory != null && subInventory.IsInventoryHoverAvailable(getChar(inv), null))
        {
            selected.Inventory = subInventory;
            HashSet<Inventory.SlotReference> highlighted = getHighlighted();
            bool alreadyHighlighted = false;
            foreach (Inventory.SlotReference s in highlighted)
            {
                if (ReferenceEquals(s.Inventory, subInventory))
                {
                    alreadyHighlighted = true;
                    break;
                }
            }
            if (!alreadyHighlighted)
            {
                showSubInv(inv, selected, deltaTime, cam, getHideList(), false);
            }
        }
    }

    public static void UpdatePermanentEquippedSubInventories(CharacterInventory inv, float deltaTime, Camera cam)
    {
        var getHighlighted = invHighlightedSubSlotsRef;
        var getHideList = charInvHideSubInventoriesRef;
        var getChar = charInvCharacterRef;
        var getSlots = inventorySlotsRef;
        var getSlotItems = itemSlotItemsRef;
        var getCapacity = invCapacityRef;
        var getVisualSlots = invVisualSlotsRef;
        var showSubInv = charInvShowSubInventory;
        if (getHighlighted == null || getHideList == null || getChar == null ||
            getSlots == null || getSlotItems == null || getCapacity == null ||
            getVisualSlots == null || showSubInv == null)
        {
            return;
        }

        HashSet<Inventory.SlotReference> highlighted = getHighlighted();
        if (highlighted.Count > 0)
        {
            pruneSubSlotScratch.Clear();
            foreach (Inventory.SlotReference s in highlighted)
            {
                if (!ReferenceEquals(s.ParentInventory, inv) && s.ParentInventory?.Owner is Character)
                {
                    pruneSubSlotScratch.Add(s);
                }
            }
            int removeCount = pruneSubSlotScratch.Count;
            if (removeCount > 0)
            {
                for (int r = 0; r < removeCount; r++)
                {
                    highlighted.Remove(pruneSubSlotScratch[r]);
                }
                pruneSubSlotScratch.Clear();
            }
        }

        Character character = getChar(inv);
        Inventory.ItemSlot[] slots = getSlots(inv);
        VisualSlot[] visualSlots = getVisualSlots(inv);
        int capacity = Math.Min(getCapacity(inv), slots.Length);
        List<Item> dragging = Inventory.DraggingItems;
        bool hasDragging = dragging.Count > 0;

        for (int i = 0; i < capacity; i++)
        {
            List<Item> items = getSlotItems(slots[i]);
            if (items.Count == 0) { continue; }
            Item item = items[0];
            if (item == null || inv.HideSlot(i) || !character.HasEquippedItem(item)) { continue; }

            ItemContainer? itemContainer = null;
            List<ItemComponent> comps = item.Components;
            int compCount = comps.Count;
            for (int c = 0; c < compCount; c++)
            {
                if (comps[c] is ItemContainer ic)
                {
                    itemContainer = ic;
                    break;
                }
            }

            if (itemContainer == null ||
                !itemContainer.KeepOpenWhenEquippedBy(character) ||
                (hasDragging && dragging.Contains(item)) ||
                !character.CanAccessInventory(itemContainer.Inventory))
            {
                continue;
            }

            bool alreadyOpen = false;
            foreach (Inventory.SlotReference s in highlighted)
            {
                if (ReferenceEquals(s.Inventory, itemContainer.Inventory) && s.SlotIndex == i)
                {
                    alreadyOpen = true;
                    break;
                }
            }

            if (!alreadyOpen)
            {
                showSubInv(
                    inv,
                    new Inventory.SlotReference(inv, visualSlots[i], i, false, itemContainer.Inventory),
                    deltaTime,
                    cam,
                    getHideList(),
                    true);
            }
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_CharacterInventory_Update(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);

        FieldInfo? fHideSubInv = AccessTools.Field(typeof(CharacterInventory), "hideSubInventories");
        FieldInfo? fTempHighlighted = AccessTools.Field(typeof(CharacterInventory), "tempHighlightedSubInventorySlots");
        FieldInfo? fHighlighted = AccessTools.Field(typeof(Inventory), "highlightedSubInventorySlots");
        FieldInfo? fSelectedSlot = AccessTools.Field(typeof(Inventory), "selectedSlot");
        FieldInfo? fDoubleClicked = AccessTools.Field(typeof(Inventory), "doubleClickedItems");
        MethodInfo? mSlotFirstOrDefault = AccessTools.Method(typeof(Inventory.ItemSlot), nameof(Inventory.ItemSlot.FirstOrDefault), Type.EmptyTypes);
        MethodInfo? mShowEquipButton = AccessTools.PropertyGetter(typeof(Inventory.ItemSlot), nameof(Inventory.ItemSlot.ShowEquipButton));
        MethodInfo? mGetSelectedChar = AccessTools.PropertyGetter(typeof(Character), nameof(Character.SelectedCharacter));
        MethodInfo? mGetSubInv = AccessTools.Method(typeof(Inventory), "GetSubInventory", new[] { typeof(int) });
        MethodInfo? mShowSubInv = AccessTools.Method(
            typeof(CharacterInventory),
            "ShowSubInventory",
            new[] { typeof(Inventory.SlotReference), typeof(float), typeof(Camera), typeof(List<Inventory.SlotReference>), typeof(bool) });

        MethodInfo? mPruneHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(PruneOwnHighlightedSubInventorySlots), new[] { typeof(CharacterInventory) });
        MethodInfo? mActivateHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(ActivateSelectedSlotSubInventory), new[] { typeof(CharacterInventory), typeof(float), typeof(Camera) });
        MethodInfo? mPermEquipHelper = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(UpdatePermanentEquippedSubInventories), new[] { typeof(CharacterInventory), typeof(float), typeof(Camera) });
        MethodInfo? mFirstFast = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(GetFirstSlotItemFast), new[] { typeof(Inventory.ItemSlot) });
        MethodInfo? mEquipBtnFast = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(GetShowEquipButtonFast), new[] { typeof(Inventory.ItemSlot) });

        if (fHideSubInv == null || fTempHighlighted == null || fHighlighted == null ||
            fSelectedSlot == null || fDoubleClicked == null ||
            mSlotFirstOrDefault == null || mShowEquipButton == null ||
            mGetSelectedChar == null || mGetSubInv == null || mShowSubInv == null ||
            mPruneHelper == null || mActivateHelper == null || mPermEquipHelper == null ||
            mFirstFast == null || mEquipBtnFast == null)
        {
            return list;
        }

        int pruneStart = -1;
        int pruneEnd = -1;
        for (int i = 1; i < list.Count - 15; i++)
        {
            if (list[i - 1].opcode == OpCodes.Ldsfld && ReferenceEquals(list[i - 1].operand, fHideSubInv) &&
                list[i].operand is MethodInfo clearMi && clearMi.Name == "Clear")
            {
                int removeWhereCount = 0;
                for (int j = i + 1; j < Math.Min(list.Count - 1, i + 30); j++)
                {
                    if (list[j].operand is MethodInfo rwMi && rwMi.Name == "RemoveWhere")
                    {
                        removeWhereCount++;
                    }
                    if (list[j].opcode == OpCodes.Ldsfld && ReferenceEquals(list[j].operand, fTempHighlighted))
                    {
                        if (removeWhereCount == 3 && j > i + 1)
                        {
                            pruneStart = i + 1;
                            pruneEnd = j - 1;
                        }
                        break;
                    }
                }
                break;
            }
        }

        int selStart = -1;
        int selEnd = -1;
        for (int i = Math.Max(0, pruneEnd + 1); i < list.Count - 10; i++)
        {
            if ((list[i].opcode == OpCodes.Bne_Un || list[i].opcode == OpCodes.Bne_Un_S) &&
                list[i].operand is Label afterSelLabel &&
                i >= 2 && list[i - 1].opcode == OpCodes.Ldarg_0 &&
                list[i + 1].opcode == OpCodes.Newobj)
            {
                bool sawSelectedSlot = false;
                for (int b = i - 2; b >= Math.Max(0, i - 12); b--)
                {
                    if (list[b].opcode == OpCodes.Ldsfld && ReferenceEquals(list[b].operand, fSelectedSlot))
                    {
                        sawSelectedSlot = true;
                        break;
                    }
                }
                if (!sawSelectedSlot) { continue; }

                bool sawGetSub = false;
                bool sawShowSub = false;
                for (int j = i + 1; j < Math.Min(list.Count, i + 55); j++)
                {
                    if (list[j].labels.Contains(afterSelLabel))
                    {
                        if (sawGetSub && sawShowSub && j > i + 1)
                        {
                            selStart = i + 1;
                            selEnd = j - 1;
                        }
                        break;
                    }
                    if ((list[j].opcode == OpCodes.Call || list[j].opcode == OpCodes.Callvirt) && ReferenceEquals(list[j].operand, mGetSubInv))
                    {
                        sawGetSub = true;
                    }
                    if ((list[j].opcode == OpCodes.Call || list[j].opcode == OpCodes.Callvirt) && ReferenceEquals(list[j].operand, mShowSubInv))
                    {
                        sawShowSub = true;
                    }
                }
                if (selStart >= 0) { break; }
            }
        }

        int permStart = -1;
        int permEnd = -1;
        for (int i = Math.Max(0, selEnd + 1); i < list.Count - 20; i++)
        {
            if (IlMatchHelpers.IsBrtrue(list[i].opcode) &&
                list[i].operand is Label afterPermLabel &&
                i >= 1 &&
                IlMatchHelpers.IsCallTo(list[i - 1], mGetSelectedChar) &&
                list[i + 1].opcode == OpCodes.Ldsfld &&
                ReferenceEquals(list[i + 1].operand, fHighlighted))
            {
                bool sawRemoveWhere = false;
                bool sawShowSub = false;
                for (int j = i + 1; j < Math.Min(list.Count, i + 150); j++)
                {
                    if (list[j].labels.Contains(afterPermLabel) &&
                        list[j].opcode == OpCodes.Ldsfld &&
                        ReferenceEquals(list[j].operand, fDoubleClicked))
                    {
                        if (sawRemoveWhere && sawShowSub && j > i + 1)
                        {
                            permStart = i + 1;
                            permEnd = j - 1;
                        }
                        break;
                    }
                    if (list[j].operand is MethodInfo mi)
                    {
                        if (mi.Name == "RemoveWhere") { sawRemoveWhere = true; }
                        else if (ReferenceEquals(mi, mShowSubInv)) { sawShowSub = true; }
                    }
                }
                if (permStart >= 0) { break; }
            }
        }

        if (pruneStart < 0 || permStart < 0)
        {
            return list;
        }

        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call)
            {
                if (ReferenceEquals(list[i].operand, mSlotFirstOrDefault))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = mFirstFast;
                }
                else if (ReferenceEquals(list[i].operand, mShowEquipButton))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = mEquipBtnFast;
                }
            }
        }

        var permLabels = new List<Label>(list[permStart].labels);
        RemoveInternalOnlyLabels(list, permStart, permEnd, list[permEnd + 1]);
        list.RemoveRange(permStart, permEnd - permStart + 1);
        list.InsertRange(permStart, new List<CodeInstruction>(4)
        {
            new CodeInstruction(OpCodes.Ldarg_0) { labels = permLabels },
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Ldarg_2),
            new CodeInstruction(OpCodes.Call, mPermEquipHelper)
        });

        if (selStart > pruneEnd && selEnd < permStart)
        {
            var selLabels = new List<Label>(list[selStart].labels);
            RemoveInternalOnlyLabels(list, selStart, selEnd, list[selEnd + 1]);
            list.RemoveRange(selStart, selEnd - selStart + 1);
            list.InsertRange(selStart, new List<CodeInstruction>(4)
            {
                new CodeInstruction(OpCodes.Ldarg_0) { labels = selLabels },
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Ldarg_2),
                new CodeInstruction(OpCodes.Call, mActivateHelper)
            });
        }

        var pruneLabels = new List<Label>(list[pruneStart].labels);
        RemoveInternalOnlyLabels(list, pruneStart, pruneEnd, list[pruneEnd + 1]);
        list.RemoveRange(pruneStart, pruneEnd - pruneStart + 1);
        list.InsertRange(pruneStart, new List<CodeInstruction>(2)
        {
            new CodeInstruction(OpCodes.Ldarg_0) { labels = pruneLabels },
            new CodeInstruction(OpCodes.Call, mPruneHelper)
        });

        charInvUpdateTranspilerApplied = true;
        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_CharacterInventory_UpdateSlotInput(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mSlotFirstOrDefault = AccessTools.Method(typeof(Inventory.ItemSlot), nameof(Inventory.ItemSlot.FirstOrDefault), Type.EmptyTypes);
        MethodInfo? mFirstFast = AccessTools.Method(typeof(CharacterAndAfflictionOpt), nameof(GetFirstSlotItemFast), new[] { typeof(Inventory.ItemSlot) });

        if (mSlotFirstOrDefault == null || mFirstFast == null) { return list; }

        bool replacedAny = false;
        for (int i = 0; i < list.Count; i++)
        {
            if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                ReferenceEquals(list[i].operand, mSlotFirstOrDefault))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mFirstFast;
                replacedAny = true;
            }
        }

        if (replacedAny)
        {
            charInvSlotInputTranspilerApplied = true;
        }
        return list;
    }

    public static void UpdateEquippedItemsHUD(Character controlled, Camera cam, float deltaTime)
    {
        CharacterInventory? inv = controlled.Inventory;
        var getSlots = inventorySlotsRef;
        var getSlotItems = itemSlotItemsRef;
        if (inv == null || getSlots == null || getSlotItems == null) { return; }

        GameScreenEquippedHudCalls++;

        Inventory.ItemSlot[] slots = getSlots(inv);
        InvSlotType[] slotTypes = inv.SlotTypes;
        int slotCount = Math.Min(Math.Min(inv.Capacity, slots.Length), slotTypes.Length);
        for (int i = 0; i < slotCount; i++)
        {
            if (slotTypes[i] == InvSlotType.Any) { continue; }
            List<Item> items = getSlotItems(slots[i]);
            if (items.Count == 0) { continue; }
            Item? item = items[0];
            if (item == null) { continue; }

            bool duplicate = false;
            for (int s = 0; s < i; s++)
            {
                if (slotTypes[s] == InvSlotType.Any) { continue; }
                List<Item> prevItems = getSlotItems(slots[s]);
                if (prevItems.Count > 0 && ReferenceEquals(prevItems[0], item))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate)
            {
                item.UpdateHUD(cam, controlled, deltaTime);
            }
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_GameScreen_Update(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mGetInventory = AccessTools.PropertyGetter(typeof(Character), nameof(Character.Inventory));
        MethodInfo? mAllItems = AccessTools.PropertyGetter(typeof(Inventory), nameof(Inventory.AllItems));
        FieldInfo? fCam = AccessTools.Field(typeof(GameScreen), "cam");
        MethodInfo? mHelper = AccessTools.Method(
            typeof(CharacterAndAfflictionOpt),
            nameof(UpdateEquippedItemsHUD),
            new[] { typeof(Character), typeof(Camera), typeof(float) });

        if (mGetInventory == null || mAllItems == null || fCam == null || mHelper == null)
        {
            return list;
        }

        int allItemsIdx = -1;
        for (int i = 2; i < list.Count; i++)
        {
            if (IlMatchHelpers.IsCallTo(list[i], mAllItems) &&
                IlMatchHelpers.IsCallTo(list[i - 1], mGetInventory) &&
                IlMatchHelpers.IsLdloc(list[i - 2].opcode))
            {
                allItemsIdx = i;
                break;
            }
        }
        if (allItemsIdx < 2) { return list; }

        int endFinallyIdx = -1;
        bool sawHasEquipped = false;
        bool sawUpdateHud = false;
        for (int i = allItemsIdx + 1; i < Math.Min(list.Count - 1, allItemsIdx + 55); i++)
        {
            if (list[i].operand is MethodInfo mi)
            {
                if (mi.DeclaringType == typeof(Character) && mi.Name == nameof(Character.HasEquippedItem))
                {
                    sawHasEquipped = true;
                }
                else if (mi.DeclaringType == typeof(Item) && mi.Name == nameof(Item.UpdateHUD))
                {
                    sawUpdateHud = true;
                }
            }
            if (list[i].opcode == OpCodes.Endfinally)
            {
                endFinallyIdx = i;
                break;
            }
        }
        if (!sawHasEquipped || !sawUpdateHud || endFinallyIdx < 0 || endFinallyIdx + 1 >= list.Count)
        {
            return list;
        }

        int startIdx = allItemsIdx - 2;
        int replaceCount = endFinallyIdx - startIdx + 1;
        var preservedLabels = new List<Label>(list[startIdx].labels);
        CodeInstruction ldlocControlled = CloneLoadLocal(list[startIdx]);
        ldlocControlled.labels.AddRange(preservedLabels);

        RemoveInternalOnlyLabels(list, startIdx, endFinallyIdx, list[endFinallyIdx + 1]);

        var replacement = new List<CodeInstruction>(6)
        {
            ldlocControlled,
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, fCam),
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Conv_R4),
            new CodeInstruction(OpCodes.Call, mHelper)
        };

        list.RemoveRange(startIdx, replaceCount);
        list.InsertRange(startIdx, replacement);
        gameScreenUpdateTranspilerApplied = true;
        return list;
    }

    private static Func<Barotrauma.Sounds.SoundManager, object?>? BuildSoundManagerCategoryModifiersGetter(FieldInfo categoryModifiersField)
    {
        if (categoryModifiersField.FieldType.IsValueType) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_GetCategoryModifiers",
            typeof(object),
            new[] { typeof(Barotrauma.Sounds.SoundManager) },
            typeof(Barotrauma.Sounds.SoundManager),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, categoryModifiersField);
        il.Emit(OpCodes.Ret);
        return (Func<Barotrauma.Sounds.SoundManager, object?>)dm.CreateDelegate(
            typeof(Func<Barotrauma.Sounds.SoundManager, object?>));
    }

    private static Func<object, Identifier, float, int, bool>? BuildIsCategoryGainUnchanged(FieldInfo categoryModifiersField)
    {
        Type dictType = categoryModifiersField.FieldType;
        if (!dictType.IsGenericType || dictType.GetGenericTypeDefinition() != typeof(Dictionary<,>))
        {
            return null;
        }

        Type[] args = dictType.GetGenericArguments();
        if (args.Length != 2 || args[0] != typeof(Identifier) || args[1].IsValueType)
        {
            return null;
        }

        Type catModType = args[1];
        MethodInfo? mTryGetValue = dictType.GetMethod(
            "TryGetValue",
            BindingFlags.Instance | BindingFlags.Public,
            null,
            new[] { typeof(Identifier), catModType.MakeByRefType() },
            null);
        FieldInfo? fGainMults = catModType.GetField(
            "GainMultipliers",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (mTryGetValue == null || fGainMults == null || fGainMults.FieldType != typeof(float[]))
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_IsCategoryGainUnchanged",
            typeof(bool),
            new[] { typeof(object), typeof(Identifier), typeof(float), typeof(int) },
            typeof(Barotrauma.Sounds.SoundManager),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locMod = il.DeclareLocal(catModType);
        LocalBuilder locArr = il.DeclareLocal(typeof(float[]));
        Label lblFalse = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, dictType);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloca, locMod);
        il.Emit(OpCodes.Callvirt, mTryGetValue);
        il.Emit(OpCodes.Brfalse, lblFalse);

        il.Emit(OpCodes.Ldloc, locMod);
        il.Emit(OpCodes.Brfalse, lblFalse);

        il.Emit(OpCodes.Ldloc, locMod);
        il.Emit(OpCodes.Ldfld, fGainMults);
        il.Emit(OpCodes.Stloc, locArr);

        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Brfalse, lblFalse);

        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Bge_Un, lblFalse);

        il.Emit(OpCodes.Ldloc, locArr);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldelem_R4);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<object, Identifier, float, int, bool>)dm.CreateDelegate(
            typeof(Func<object, Identifier, float, int, bool>));
    }

    private static bool Pre_SoundManager_SetCategoryGainMultiplier(
        Barotrauma.Sounds.SoundManager __instance,
        Identifier category,
        float gain,
        int index)
    {
        if (__instance.Disabled) { return false; }
        if (index < 0) { return true; }

        var getDict = soundMgrCategoryModifiersGetter;
        var isUnchanged = soundMgrIsCategoryGainUnchanged;
        if (getDict == null || isUnchanged == null) { return true; }

        object? dictObj = getDict(__instance);
        if (dictObj == null) { return true; }

        bool unchanged;
        lock (dictObj)
        {
            unchanged = isUnchanged(dictObj, category, gain, index);
        }

        if (unchanged)
        {
            SoundCategoryGainNoOpSkips++;
            return false;
        }

        return true;
    }
#endif
}
