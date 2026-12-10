using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Extensions;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
#if CLIENT
using Barotrauma.Particles;
using Barotrauma.Sounds;
#endif
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class StatusEffectAndConditionalOpt : ITurboModule
{
    private static readonly Identifier IdItem = new Identifier("item");
    private static readonly Identifier IdItemComponent = new Identifier("itemcomponent");
    private static readonly Identifier IdCharacter = new Identifier("character");
    private static readonly Identifier IdMonster = new Identifier("monster");
    private static readonly Identifier IdStructure = new Identifier("structure");
    private static readonly Identifier IdPowered = new Identifier("powered");
    private static readonly Identifier IdJunctionBox = new Identifier("junctionbox");
    private static readonly Identifier IdRelayComponent = new Identifier("relaycomponent");
    private static readonly Identifier IdCondition = new Identifier("condition");
    private static readonly Identifier IdConditionPercentage = new Identifier("conditionpercentage");

    private static readonly HashSet<Identifier> KnownNonPropertyEffectKeywords = new()
    {
        new Identifier("setvalue"),
        new Identifier("disabledeltatime"),
        new Identifier("spawnitemrandomly"),
        new Identifier("spawncharacterrandomly"),
        new Identifier("multiplyafflictionsbymaxvitality"),
        new Identifier("playsoundonrequireditemfailure"),
        new Identifier("forceplaysounds"),
        new Identifier("checkconditionalalways"),
        new Identifier("statuseffecttags"),
        new Identifier("onlysharedhull"),
        new Identifier("onlyplayertriggered"),
        new Identifier("onlywhendamagedbyplayer"),
        new Identifier("allowwhenbroken"),
        new Identifier("randomizeinitialinterval"),
        new Identifier("targetcontainedrecursively"),
        new Identifier("resetdurationwhenreapplied"),
        new Identifier("targetslot"),
        new Identifier("targetitemcomponent"),
        new Identifier("targetparticleemitter"),
        new Identifier("offsetcopiesentitytransform"),
        new Identifier("targetlimbs"),
        new Identifier("cangivemedicalskill"),
        new Identifier("randomcondition"),
        new Identifier("eventtargettag"),
        new Identifier("evententitytag"),
        new Identifier("eventusertag"),
        new Identifier("unlockrecipes"),
        new Identifier("unlockrecipe"),
        new Identifier("delaytype"),
        new Identifier("lifetime"),
        new Identifier("stackable"),
        new Identifier("onlyinside"),
        new Identifier("onlyoutside"),
    };

    private enum PropValKind : byte
    {
        Other = 0,
        Float = 1,
        Bool = 2,
    }

    private enum PropSetterKind : byte
    {
        Fallback = 0,
        Float = 1,
        Int = 2,
        Bool = 3,
        StackSpeedMultiplier = 4,
        StackHealthMultiplier = 5,
        LightIsOn = 6,
        ItemCompIsActive = 7,
    }

    private sealed class CompiledPropSetter
    {
        public readonly PropSetterKind Kind;
        public readonly Action<object, float>? FloatSetter;
        public readonly Action<object, int>? IntSetter;
        public readonly Action<object, bool>? BoolSetter;
        public readonly Func<object, float>? FloatGetter;
        public readonly Func<object, bool>? BoolGetter;
        public readonly bool CanSkipUnchangedSet;
        public readonly float ClampMin;
        public readonly float ClampMax;

        public CompiledPropSetter(
            PropSetterKind kind,
            Action<object, float>? floatSetter,
            Action<object, int>? intSetter,
            Action<object, bool>? boolSetter,
            Func<object, float>? floatGetter,
            Func<object, bool>? boolGetter,
            bool canSkipUnchangedSet,
            float clampMin = float.NegativeInfinity,
            float clampMax = float.PositiveInfinity)
        {
            Kind = kind;
            FloatSetter = floatSetter;
            IntSetter = intSetter;
            BoolSetter = boolSetter;
            FloatGetter = floatGetter;
            BoolGetter = boolGetter;
            CanSkipUnchangedSet = canSkipUnchangedSet;
            ClampMin = clampMin;
            ClampMax = clampMax;
        }
    }

    private abstract class PropCacheEntry
    {
        public readonly Dictionary<Identifier, SerializableProperty> Props;

        protected PropCacheEntry(Dictionary<Identifier, SerializableProperty> props)
        {
            Props = props;
        }
    }

    private sealed class PropSetHitCache : PropCacheEntry
    {
        public readonly SerializableProperty Property;
        public readonly CompiledPropSetter Setter;

        public PropSetHitCache(
            Dictionary<Identifier, SerializableProperty> props,
            SerializableProperty property,
            CompiledPropSetter setter) : base(props)
        {
            Property = property;
            Setter = setter;
        }
    }

    private const int HitCacheRingSize = 7;

    private struct PropHitRing<T> where T : PropCacheEntry
    {
        private T? hit0;
        private T?[]? hitRing;
        private int hitCount;
        private int hitCursor;
        private Dictionary<Identifier, SerializableProperty>?[]? missPropsRing;
        private int missPropsCount;
        private int missPropsCursor;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetHit(Dictionary<Identifier, SerializableProperty> targetProps, [NotNullWhen(true)] out T? hit)
        {
            T? h0 = hit0;
            if (h0 != null && ReferenceEquals(targetProps, h0.Props))
            {
                hit = h0;
                return true;
            }
            T?[]? ring = hitRing;
            if (ring != null)
            {
                int count = hitCount;
                for (int i = 0; i < count; i++)
                {
                    T? cand = ring[i];
                    if (cand != null && ReferenceEquals(targetProps, cand.Props))
                    {
                        hit = cand;
                        return true;
                    }
                }
            }
            hit = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsKnownMiss(Dictionary<Identifier, SerializableProperty> targetProps)
        {
            Dictionary<Identifier, SerializableProperty>?[]? ring = missPropsRing;
            if (ring != null)
            {
                int count = missPropsCount;
                for (int i = 0; i < count; i++)
                {
                    if (ReferenceEquals(targetProps, ring[i]))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RecordHit(T hit)
        {
            if (hit0 == null)
            {
                hit0 = hit;
                return;
            }
            T?[]? ring = hitRing;
            if (ring == null)
            {
                ring = new T?[HitCacheRingSize];
                hitRing = ring;
            }
            int slot = hitCursor;
            ring[slot] = hit;
            int nextCursor = slot + 1;
            hitCursor = nextCursor >= HitCacheRingSize ? 0 : nextCursor;
            if (hitCount < HitCacheRingSize) { hitCount++; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RecordMiss(Dictionary<Identifier, SerializableProperty> targetProps)
        {
            Dictionary<Identifier, SerializableProperty>?[]? ring = missPropsRing;
            if (ring == null)
            {
                ring = new Dictionary<Identifier, SerializableProperty>?[8];
                missPropsRing = ring;
            }
            int slot = missPropsCursor;
            ring[slot] = targetProps;
            missPropsCursor = (slot + 1) & 7;
            if (missPropsCount < 8) { missPropsCount++; }
        }
    }

    private struct FilteredPropEntry
    {
        public Identifier PropertyName;
        public object RawValue;
        public PropValKind ValKind;
        public float FloatVal;
        public bool BoolVal;
        public PropHitRing<PropSetHitCache> Cache;
    }

    private sealed class FilteredPropEffects
    {
        public static readonly FilteredPropEffects Empty = new(Array.Empty<FilteredPropEntry>());
        public readonly FilteredPropEntry[] Entries;

        public FilteredPropEffects(FilteredPropEntry[] entries)
        {
            Entries = entries;
        }
    }

    private readonly struct DelayKey : IEquatable<DelayKey>
    {
        public readonly StatusEffect Parent;
        public readonly ISerializableEntity? FirstTarget;

        public DelayKey(StatusEffect parent, ISerializableEntity? firstTarget)
        {
            Parent = parent;
            FirstTarget = firstTarget;
        }

        public bool Equals(DelayKey other) =>
            ReferenceEquals(Parent, other.Parent) &&
            EqualityComparer<ISerializableEntity?>.Default.Equals(FirstTarget, other.FirstTarget);

        public override bool Equals(object? obj) => obj is DelayKey other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(
                RuntimeHelpers.GetHashCode(Parent),
                FirstTarget != null ? EqualityComparer<ISerializableEntity>.Default.GetHashCode(FirstTarget) : 0);
    }

    private struct DelayBucket
    {
        public List<ISerializableEntity> First;
        public List<List<ISerializableEntity>>? Overflow;
    }

    private delegate void GetDelayElemDelegate(int index, out StatusEffect parent, out List<ISerializableEntity> targets);
    private delegate List<ISerializableEntity> AddDelayedTimerSingleDelegate(StatusEffect se, Entity entity, List<ISerializableEntity> targets, Vector2? worldPosition);
    private delegate List<ISerializableEntity> AddDelayedTimerListDelegate(StatusEffect se, Entity entity, List<ISerializableEntity> targets, Vector2? worldPosition);

    private enum EntityTypeTarget : byte
    {
        Invalid = 0,
        Character = 1,
        Limb = 2,
        Item = 3,
        Structure = 4,
        Null = 5
    }

    private sealed class TargetIdCache
    {
        public readonly object RawSet;
        public readonly Identifier[] Identifiers;
        public readonly bool HasItem;
        public readonly bool HasItemComponent;
        public readonly bool HasCharacter;
        public readonly bool HasMonster;
        public readonly bool HasStructure;
        public readonly bool IsSinglePoweredTarget;

        public TargetIdCache(
            object rawSet,
            Identifier[] identifiers,
            bool hasItem,
            bool hasItemComponent,
            bool hasCharacter,
            bool hasMonster,
            bool hasStructure,
            bool isSinglePoweredTarget)
        {
            RawSet = rawSet;
            Identifiers = identifiers;
            HasItem = hasItem;
            HasItemComponent = hasItemComponent;
            HasCharacter = hasCharacter;
            HasMonster = hasMonster;
            HasStructure = hasStructure;
            IsSinglePoweredTarget = isSinglePoweredTarget;
        }
    }

    private struct MultiIdBucket
    {
        public Identifier[] Ids;
        public Item[] Matches;
    }

    private struct SeCondEntry
    {
        public PropertyConditional Cond;
        public CondMeta Meta;
        public string? TargetItemComponent;
        public bool TargetContainer;
        public bool TargetGrandParent;
        public bool TargetContainedItem;
        public bool IsHasTag;
        public bool IsHasStatusTag;
    }

    private sealed class SeCondCache
    {
        public readonly int CondListVersion;
        public readonly bool IsOrOperator;
        public readonly bool AllRequiredItemsMatchOnEmpty;
        public readonly SeCondEntry[] Entries;

        public SeCondCache(
            int condListVersion,
            bool isOrOperator,
            bool allRequiredItemsMatchOnEmpty,
            SeCondEntry[] entries)
        {
            CondListVersion = condListVersion;
            IsOrOperator = isOrOperator;
            AllRequiredItemsMatchOnEmpty = allRequiredItemsMatchOnEmpty;
            Entries = entries;
        }
    }

    private sealed class PropHitCache : PropCacheEntry
    {
        public readonly SerializableProperty Property;
        public readonly Func<object, float>? FloatGetter;
        public readonly Func<object, bool>? BoolGetter;

        public PropHitCache(
            Dictionary<Identifier, SerializableProperty> props,
            SerializableProperty property,
            Func<object, float>? floatGetter,
            Func<object, bool>? boolGetter) : base(props)
        {
            Property = property;
            FloatGetter = floatGetter;
            BoolGetter = boolGetter;
        }
    }

    private sealed class CondMeta
    {
        public readonly bool IsNotEquals;
        public readonly bool IsEqualsOrNotEquals;
        public readonly bool HasFloatValue;
        public readonly float FloatValue;
        public readonly bool IsAffliction;
        public readonly bool BoolValue;
        public readonly Identifier AttributeValueId;
        public readonly Identifier[] Tags;
        public readonly EntityTypeTarget EntityTypeTarget;
        public readonly bool HasLimbType;
        public readonly LimbType LimbTypeTarget;
        public readonly WorldHostilityOption HostilityValue;

        public PropHitRing<PropHitCache> Cache;

        public CondMeta(
            bool isNotEquals,
            bool isEqualsOrNotEquals,
            bool hasFloatValue,
            float floatValue,
            bool isAffliction,
            bool boolValue,
            Identifier attributeValueId,
            Identifier[] tags,
            EntityTypeTarget entityTypeTarget,
            bool hasLimbType,
            LimbType limbTypeTarget,
            WorldHostilityOption hostilityValue)
        {
            IsNotEquals = isNotEquals;
            IsEqualsOrNotEquals = isEqualsOrNotEquals;
            HasFloatValue = hasFloatValue;
            FloatValue = floatValue;
            IsAffliction = isAffliction;
            BoolValue = boolValue;
            AttributeValueId = attributeValueId;
            Tags = tags;
            EntityTypeTarget = entityTypeTarget;
            HasLimbType = hasLimbType;
            LimbTypeTarget = limbTypeTarget;
            HostilityValue = hostilityValue;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int ItemListVersion(List<Item> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int PropCondListVersion(List<PropertyConditional> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int PropObjListVersion(List<ISerializableEntity> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int CompListVersion(List<ItemComponent> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int SeListVersion(List<StatusEffect> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int DurationListVersion(List<DurationListElement> list);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "statusEffectTags")]
    private static extern ref HashSet<Identifier> SeStatusEffectTags(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "IsValidTargetLimb")]
    private static extern bool CallSeIsValidTargetLimb(StatusEffect se, Limb limb, bool allowSevered);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "rect")]
    private static extern ref Rectangle MapEntityRect(MapEntity entity);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "condition")]
    private static extern ref float ItemConditionField(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "allPropertyObjects")]
    private static extern ref List<ISerializableEntity> ItemAllPropertyObjects(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "isActive")]
    private static extern ref bool CompIsActiveField(ItemComponent ic);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currPowerConsumption")]
    private static extern ref float PoweredCurrPowerConsumption(Powered p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "setValue")]
    private static extern ref bool SeSetValue(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "disableDeltaTime")]
    private static extern ref bool SeDisableDeltaTime(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<Disabled>k__BackingField")]
    private static extern ref bool SeDisabledField(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lifeTime")]
    private static extern ref float SeLifeTime(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "oneShot")]
    private static extern ref bool SeOneShot(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "useItemCount")]
    private static extern ref int SeUseItemCount(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "dropItem")]
    private static extern ref bool SeDropItem(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "dropContainedItems")]
    private static extern ref bool SeDropContainedItems(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "removeItem")]
    private static extern ref bool SeRemoveItem(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "removeCharacter")]
    private static extern ref bool SeRemoveCharacter(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "containerForItemsOnCharacterRemoval")]
    private static extern ref Identifier SeContainerForItemsOnCharRemoval(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "severLimb")]
    private static extern ref bool SeSeverLimb(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hideLimb")]
    private static extern ref bool SeHideLimb(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "randomCondition")]
    private static extern ref Vector2 SeRandomCondition(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "explosions")]
    private static extern ref List<Explosion>? SeExplosions(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "aiTriggers")]
    private static extern ref List<StatusEffect.AITrigger>? SeAiTriggers(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "talentTriggers")]
    private static extern ref List<Identifier>? SeTalentTriggers(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "animationsToTrigger")]
    private static extern ref List<StatusEffect.AnimLoadInfo>? SeAnimationsToTrigger(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "addTags")]
    private static extern ref List<Identifier> SeAddTags(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "removeTags")]
    private static extern ref List<Identifier> SeRemoveTags(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "forceSayIdentifier")]
    private static extern ref Identifier SeForceSayIdentifier(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "statusEffectActions")]
    private static extern ref List<IStatusEffectAction> SeStatusEffectActions(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "giveExperiences")]
    private static extern ref List<int>? SeGiveExperiences(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "giveSkills")]
    private static extern ref List<StatusEffect.GiveSkill>? SeGiveSkills(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "eventTargetTags")]
    private static extern ref List<(Identifier, Identifier)>? SeEventTargetTags(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "triggeredEvents")]
    private static extern ref List<EventPrefab>? SeTriggeredEvents(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spawnCharacters")]
    private static extern ref List<StatusEffect.CharacterSpawnInfo>? SeSpawnCharacters(StatusEffect se);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "playSoundOnRequiredItemFailure")]
    private static extern ref bool SePlaySoundOnReqFailure(StatusEffect se);
#endif

    private enum CompiledCondKind : byte
    {
        FullFallback = 0,
        AlwaysTrue = 1,
        AlwaysFalse = 2,
        ItemCondition = 3,
        ItemConditionPct = 4,
        DirectFloat = 5,
        DirectBool = 6,
        DirectFallback = 7,
        MultiTargetFallback = 8,
        TargetContainer = 9,
        TargetContained = 10,
        ItemHasTag = 11,
    }

    private struct CompiledCond
    {
        public CompiledCondKind Kind;
        public PropertyConditional.ComparisonOperatorType Op;
        public bool BoolVal;
        public bool IsNotEquals;
        public bool TargetGrandParent;
        public bool IsHasTag;
        public bool IsHasStatusTag;
        public float FloatVal;
        public ISerializableEntity? TargetObj;
        public ISerializableEntity[]? MultiTargets;
        public Func<object, float>? FloatGetter;
        public Func<object, bool>? BoolGetter;
        public PropertyConditional Cond;
        public CondMeta Meta;
        public string? TargetItemComponent;
    }

    private struct CompiledPropWrite
    {
        public ISerializableEntity Target;
        public SerializableProperty Property;
        public CompiledPropSetter Setter;
        public PropValKind ValKind;
        public float FloatVal;
        public bool BoolVal;
        public object RawValue;
    }

    private enum CompiledSeMode : byte
    {
        Fallback = 0,
        PreFailThenFallback = 1,
        ThisCompiledFull = 2,
        ThisCompiledPureProp = 3,
    }

    private struct CompiledSeEntry
    {
        public StatusEffect Effect;
        public CompiledSeMode Mode;
        public bool MayHaveOverride;
        public bool IsOneShot;
        public bool AllowWhenBroken;
        public bool HasInterval;
        public bool OnlyInside;
        public bool OnlyOutside;
        public bool HasRequiredItems;
        public bool IsOrCond;
        public bool AllReqMatchOnEmpty;
        public bool IsPureProperty;
        public bool PreFailBeforeInterval;
        public int CondListVersion;
        public List<PropertyConditional>? PropConds;
        public CompiledCond[]? Conds;
        public ISerializableEntity[]? ResolvedTargets;
        public CompiledPropWrite[]? PropWrites;
    }

    private sealed class CompiledSeList
    {
        public readonly List<StatusEffect> SourceList;
        public readonly int SourceListVersion;
        public readonly int AllPropsVersion;
        public readonly CompiledSeEntry[] Entries;

        public CompiledSeList(
            List<StatusEffect> sourceList,
            int sourceListVersion,
            int allPropsVersion,
            CompiledSeEntry[] entries)
        {
            SourceList = sourceList;
            SourceListVersion = sourceListVersion;
            AllPropsVersion = allPropsVersion;
            Entries = entries;
        }
    }

    private struct CompSeSlot
    {
        public ItemComponent Comp;
        public CompiledSeList? OnActive;
        public CompiledSeList? OnWearing;
        public CompiledSeList? OnUse;
    }

    private sealed class ItemSePlan : ItemOwned
    {
        public CompiledSeList? Always;
        public CompiledSeList? OnContained;
        public CompiledSeList? OnNotContained;
        public CompiledSeList? InWater;
        public CompiledSeList? NotInWater;
        public CompSeSlot[]? CompSlots;
        public int CompSlotCount;

        public ItemSePlan(Item ownerItem) : base(ownerItem)
        {
        }
    }

    private static readonly StrongBox<bool> BoxTrue = new(true);
    private static readonly StrongBox<bool> BoxFalse = new(false);

    private sealed class SingleAfflictionScratch : IReadOnlyList<Affliction>, IEnumerator<Affliction>
    {
        public Affliction Value = null!;
        private int state = -2;

        public bool IsInUse => state != -2;
        public int Count => 1;
        public Affliction this[int index] => index == 0 ? Value : throw new ArgumentOutOfRangeException(nameof(index));
        public Affliction Current => Value;
        object System.Collections.IEnumerator.Current => Value;

        public IEnumerator<Affliction> GetEnumerator()
        {
            if (state == -2)
            {
                state = -1;
                return this;
            }
            return EnumerateFallback(Value);
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private static IEnumerator<Affliction> EnumerateFallback(Affliction value)
        {
            yield return value;
        }

        public bool MoveNext()
        {
            if (state == -1) { state = 0; return true; }
            state = 1;
            return false;
        }

        public void Reset() => state = -1;
        public void Dispose() => state = -2;
    }

    private static readonly SingleAfflictionScratch[] afflictionScratchRing = BuildAfflictionScratchRing();
    private static int afflictionScratchCursor;

    private static SingleAfflictionScratch[] BuildAfflictionScratchRing()
    {
        var arr = new SingleAfflictionScratch[8];
        for (int i = 0; i < arr.Length; i++) { arr[i] = new SingleAfflictionScratch(); }
        return arr;
    }

    private static void ClearAfflictionScratchRing()
    {
        for (int i = 0; i < afflictionScratchRing.Length; i++)
        {
            afflictionScratchRing[i].Value = null!;
            afflictionScratchRing[i].Dispose();
        }
        afflictionScratchCursor = 0;
    }

    public static IEnumerable<Affliction> WrapSingleAffliction(Affliction affliction)
    {
        int start = afflictionScratchCursor++;
        for (int i = 0; i < afflictionScratchRing.Length; i++)
        {
            SingleAfflictionScratch slot = afflictionScratchRing[(start + i) & 7];
            if (!slot.IsInUse)
            {
                slot.Value = affliction;
                return slot;
            }
        }
        return new Affliction[] { affliction };
    }

    public static int CountValidTargetLimbs(Limb[] limbs, StatusEffect se)
    {
        int count = 0;
        for (int i = 0; i < limbs.Length; i++)
        {
            if (CallSeIsValidTargetLimb(se, limbs[i], false)) { count++; }
        }
        return count;
    }

    private static Type? delayedEffectType;
    private static Func<StatusEffect, bool>? seHasSpawnItems;
    private static Func<StatusEffect, bool>? seHasUnlockRecipes;
    private static Type? electricalDischargerType;
#if CLIENT
    private static Type? statusHudType;
#endif
    private static ConditionalWeakTable<StatusEffect, StrongBox<bool>>? purePropertySeCache;
    private static ConditionalWeakTable<StatusEffect, StrongBox<bool>>? charLimbAfflictionOnlyCache;
    private static readonly HashSet<Identifier> activeStatusTags = new();
    private static int cachedActiveTagsDurVer = int.MinValue;
    private static int cachedActiveTagsDelayVer = int.MinValue;
    private static double cachedActiveTagsTime = double.NaN;
    private static readonly ItemIdTable<ItemSePlan> itemSePlanTable = new();
    private static bool canDirectApplyPureProperty;
    private static bool canUseCompiledSe;
    private static bool nonItemHasConditionPropChecked;
    private static bool nonItemHasConditionProp;
    private static bool nonItemHasConditionPctProp;

    private static Func<StatusEffect, object?>? getTargetIdentifiers;
    private static Func<object, Identifier, bool>? targetIdSetContains;
    private static FieldInfo? sePropertyEffectsField;
    private static PropertyInfo? sePropertyEffectsIsDefaultProp;
    private static AccessTools.FieldRef<StatusEffect, Dictionary<Entity, float>?>? intervalTimersRef;
    private static AccessTools.FieldRef<StatusEffect, List<ISerializableEntity>>? currentTargetsRef;
    private static AccessTools.FieldRef<StatusEffect, List<PropertyConditional>?>? propertyConditionalsRef;
    private static AccessTools.FieldRef<StatusEffect, PropertyConditional.LogicalOperatorType>? condLogicalOpRef;
    private static AccessTools.FieldRef<StatusEffect, List<RelatedItem>?>? requiredItemsRef;
    private static AccessTools.FieldRef<StatusEffect, Character?>? userRef;
    private static Action<StatusEffect, float, Entity, IReadOnlyList<ISerializableEntity>, Vector2?>? callApplyProtected;
    private static Action<StatusEffect, ISerializableEntity, SerializableProperty, object, float>? callApplyToProperty;
    private static Func<StatusEffect, Entity, IReadOnlyList<ISerializableEntity>, Vector2?, Vector2>? callGetPosition;
    private static Func<int>? getDelayListVersion;
    private static Func<int>? getDelayListCount;
    private static GetDelayElemDelegate? getDelayElemAt;
    private static Func<StatusEffect, int>? getDelayedEffectDelayType;
    private static AddDelayedTimerSingleDelegate? addDelayedTimerSingle;
    private static AddDelayedTimerListDelegate? addDelayedTimerList;
    private static List<Powered>? poweredDeviceList;
    private static MethodInfo? trackedShouldWaitMethod;
    private static MethodInfo? trackedApplyTargetsMethod;
    private static MethodInfo? trackedApplyProtectedMethod;
    private static MethodInfo? trackedApplyToPropertyMethod;
    private static MethodInfo? trackedHasRequiredItemsMethod;
    private static MethodInfo? trackedHasRequiredCondsMethod;
    private static MethodInfo? trackedCondMatchesMethod;
    private static MethodInfo? trackedAddNearbyTargetsMethod;
    private static MethodInfo? trackedIsValidTargetItemMethod;
    private static MethodInfo? trackedIsValidTargetCharMethod;
    private static MethodInfo? trackedDelayApplySingleMethod;
    private static MethodInfo? trackedDelayApplyListMethod;
    private static bool applyTargetsReady;
    private static bool hasRequiredCondsReady;
    private static bool hasRequiredItemsReady;
    private static bool delayIndexReady;
    private static bool canDirectShouldWait;
    private static bool canDirectApplyTargets;
    private static bool canDirectApplyToProperty;
    private static bool canInlineApplyToProperty;
    private static bool canDirectHasRequiredItems;
    private static bool canInlineHasRequiredItems;
    private static bool canDirectHasRequiredConds;
    private static bool canDirectCondMatches;
    private static bool canFastDelayedApply;
    private static bool canFastAddNearbyTargets;
    private static bool canDirectAddNearbyTargets;
    private static bool itemTagEpochTracked;
    private static int itemTagEpoch;
#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "sounds")]
    private static extern ref List<RoundSound> SeSounds(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "particleEmitters")]
    private static extern ref List<ParticleEmitter>? SeParticleEmitters(StatusEffect se);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "steamTimeLineEventToTrigger")]
    private static extern ref StatusEffect.SteamTimeLineEvent SeSteamTimeLineEvent(StatusEffect se);

    private static AccessTools.FieldRef<StatusEffect, bool>? playSoundOnReqFailureRef;
    private static Func<StatusEffect, Entity, Hull?>? callGetHull;
    private static Action<StatusEffect, Entity, Hull?, Vector2>? callPlaySound;
    private static ConditionalWeakTable<StatusEffect, StrongBox<bool>>? serverOnlyClientCache;
    private static bool canSkipServerOnlyOnClient;
#endif

    private static AccessTools.FieldRef<PropertyConditional, WorldHostilityOption>? cachedHostilityValueRef;
    private static FieldInfo? pcAttrTagsField;
    private static PropertyInfo? pcAttrTagsIsDefaultProp;
    private static AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]>? inventorySlotsRef;
    private static AccessTools.FieldRef<Inventory.ItemSlot, List<Item>>? itemSlotItemsRef;
    private static Func<Item, int>? getOwnInventoriesCount;
    private static Func<Item, int, ItemInventory>? getOwnInventoryAt;
    private static Func<CharacterInfo.HeadPreset, Identifier, bool>? headPresetTagSetContains;
    private static Func<ISerializableEntity, Identifier, bool>? delayListHasStatusTag;

    private static ConditionalWeakTable<object, TargetIdCache>? targetIdCache;
    private static ConditionalWeakTable<PropertyConditional, CondMeta>? condMetaCache;
    private static ConditionalWeakTable<StatusEffect, SeCondCache>? seCondCache;
    private static ConditionalWeakTable<StatusEffect, FilteredPropEffects>? filteredPropEffectsCache;
    private static readonly ConcurrentDictionary<PropertyInfo, Func<object, float>?> floatGetterCache = new();
    private static readonly ConcurrentDictionary<PropertyInfo, Func<object, bool>?> boolGetterCache = new();
    private static readonly ConcurrentDictionary<PropertyInfo, CompiledPropSetter> propSetterCache = new();
    private static readonly Dictionary<DelayKey, DelayBucket> delayIndex = new();
    private static int indexedDelayListVersion = int.MinValue;
    private static readonly List<Entity> intervalPruneScratch = new();
    private static readonly Dictionary<Identifier, Item[]> nearbyItemsById = new();
    private static readonly List<MultiIdBucket> nearbyItemsMultiBuckets = new();
    private static readonly List<Item> nearbyItemsScratch = new();
    private static int nearbyItemsIndexListVer = int.MinValue;
    private static int nearbyItemsIndexTagEpoch = int.MinValue;
    private static int intervalPruneCounter;

    private static bool patched;
    private static int patchedCount;
    private static bool addTagsTranspilerApplied;
    private static bool propEffectsTranspilerApplied;
    private static bool applyAfflictionWrapTranspilerApplied;
    private static bool updateAllAfflictionWrapTranspilerApplied;
    private static bool getMultipliedLimbCountTranspilerApplied;

    internal static long ValidTargetChecks;
    internal static long IntervalChecks;
    internal static long ApplyFastCalls;
    internal static long SkippedEmptyTagForEach;
    internal static long CondMatches;
    internal static long CompiledFloatGets;
    internal static long CompiledPropSets;
    internal static long PropSetNoOpSkips;
    internal static long RequiredItemsFastChecks;
    internal static long DelayedIndexSkips;
    internal static long PurePropDirectApplies;
    internal static long CompiledSeCondSkips;
    internal static long CompiledSeOneShotDrops;
#if CLIENT
    internal static long ServerOnlyClientSkips;
#endif

    public string Name => "StatusEffectAndConditionalOpt";
    public int PatchedCount => patchedCount;
    internal static bool AddTagsTranspilerApplied => addTagsTranspilerApplied;
    internal static bool PropEffectsTranspilerApplied => propEffectsTranspilerApplied;
    internal static bool ApplyAfflictionWrapTranspilerApplied => applyAfflictionWrapTranspilerApplied;
    internal static bool UpdateAllAfflictionWrapTranspilerApplied => updateAllAfflictionWrapTranspilerApplied;
    internal static bool GetMultipliedLimbCountTranspilerApplied => getMultipliedLimbCountTranspilerApplied;

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;
        addTagsTranspilerApplied = false;
        propEffectsTranspilerApplied = false;
        applyAfflictionWrapTranspilerApplied = false;
        updateAllAfflictionWrapTranspilerApplied = false;
        getMultipliedLimbCountTranspilerApplied = false;
        ClearAfflictionScratchRing();
        activeStatusTags.Clear();
        cachedActiveTagsDurVer = int.MinValue;
        cachedActiveTagsDelayVer = int.MinValue;
        cachedActiveTagsTime = double.NaN;
        targetIdCache = new ConditionalWeakTable<object, TargetIdCache>();
        condMetaCache = new ConditionalWeakTable<PropertyConditional, CondMeta>();
        seCondCache = new ConditionalWeakTable<StatusEffect, SeCondCache>();
        filteredPropEffectsCache = new ConditionalWeakTable<StatusEffect, FilteredPropEffects>();
        purePropertySeCache = new ConditionalWeakTable<StatusEffect, StrongBox<bool>>();
        charLimbAfflictionOnlyCache = new ConditionalWeakTable<StatusEffect, StrongBox<bool>>();
        delayedEffectType = AccessTools.TypeByName("Barotrauma.DelayedEffect");
        itemSePlanTable.Init();
        sePropertyEffectsField = AccessTools.Field(typeof(StatusEffect), "PropertyEffects");
        sePropertyEffectsIsDefaultProp = sePropertyEffectsField != null
            ? AccessTools.Property(sePropertyEffectsField.FieldType, "IsDefault")
            : null;
        seHasSpawnItems = BuildSeHasSpawnItems();
        seHasUnlockRecipes = BuildSeHasUnlockRecipes();
        electricalDischargerType = AccessTools.TypeByName("Barotrauma.Items.Components.ElectricalDischarger");
#if CLIENT
        statusHudType = AccessTools.TypeByName("Barotrauma.Items.Components.StatusHUD");
#endif
        canDirectApplyPureProperty = false;
        canUseCompiledSe = false;
        nonItemHasConditionPropChecked = false;
        nonItemHasConditionProp = false;
        nonItemHasConditionPctProp = false;
        poweredDeviceList = AccessTools.Field(typeof(Powered), "poweredList")?.GetValue(null) as List<Powered>;
        nearbyItemsById.Clear();
        nearbyItemsMultiBuckets.Clear();
        nearbyItemsScratch.Clear();
        nearbyItemsIndexListVer = int.MinValue;
        nearbyItemsIndexTagEpoch = int.MinValue;
        delayIndex.Clear();
        indexedDelayListVersion = int.MinValue;
        itemTagEpoch = 0;
        itemTagEpochTracked = false;
        applyTargetsReady = false;
        hasRequiredCondsReady = false;
        hasRequiredItemsReady = false;
        delayIndexReady = false;
        canDirectShouldWait = false;
        canDirectApplyTargets = false;
        canDirectApplyToProperty = false;
        canInlineApplyToProperty = false;
        canDirectHasRequiredItems = false;
        canInlineHasRequiredItems = false;
        canDirectHasRequiredConds = false;
        canDirectCondMatches = false;
        canFastDelayedApply = false;
        canFastAddNearbyTargets = false;
        canDirectAddNearbyTargets = false;
        trackedShouldWaitMethod = null;
        trackedApplyTargetsMethod = null;
        trackedApplyProtectedMethod = null;
        trackedApplyToPropertyMethod = null;
        trackedHasRequiredItemsMethod = null;
        trackedHasRequiredCondsMethod = null;
        trackedCondMatchesMethod = null;
        trackedAddNearbyTargetsMethod = null;
        trackedIsValidTargetItemMethod = null;
        trackedIsValidTargetCharMethod = null;
        trackedDelayApplySingleMethod = null;
        trackedDelayApplyListMethod = null;
        intervalPruneCounter = 0;
#if CLIENT
        serverOnlyClientCache = new ConditionalWeakTable<StatusEffect, StrongBox<bool>>();
        canSkipServerOnlyOnClient = false;
#endif

        try
        {
            PropertyInfo? targetIdsProp = AccessTools.Property(typeof(StatusEffect), nameof(StatusEffect.TargetIdentifiers));
            MethodInfo? targetIdsGetter = targetIdsProp?.GetGetMethod(nonPublic: true);
            if (targetIdsProp != null && targetIdsGetter != null)
            {
                getTargetIdentifiers = BuildGetTargetIdentifiers(targetIdsGetter);
                targetIdSetContains = BuildImmutableHashSetContains(targetIdsProp.PropertyType, typeof(StatusEffect), "BaroTurbo_TargetIdsContains");
            }

            if (getTargetIdentifiers != null && targetIdSetContains != null)
            {
                MethodInfo? mValidEntity = AccessTools.Method(typeof(StatusEffect), "IsValidTarget", new[] { typeof(ISerializableEntity) });
                if (mValidEntity != null)
                {
                    harmony.Patch(
                        mValidEntity,
                        prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_IsValidTarget_Entity)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mValidItem = AccessTools.Method(typeof(StatusEffect), "IsValidTarget", new[] { typeof(Item) });
                trackedIsValidTargetItemMethod = mValidItem;
                if (mValidItem != null)
                {
                    harmony.Patch(
                        mValidItem,
                        prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_IsValidTarget_Item)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mValidComp = AccessTools.Method(typeof(StatusEffect), "IsValidTarget", new[] { typeof(ItemComponent) });
                if (mValidComp != null)
                {
                    harmony.Patch(
                        mValidComp,
                        prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_IsValidTarget_ItemComponent)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mValidChar = AccessTools.Method(typeof(StatusEffect), "IsValidTarget", new[] { typeof(Character) });
                trackedIsValidTargetCharMethod = mValidChar;
                if (mValidChar != null)
                {
                    harmony.Patch(
                        mValidChar,
                        prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_IsValidTarget_Character)) { priority = Priority.Last });
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"StatusEffectAndConditionalOpt (IsValidTarget) bind failed: {ex.Message}");
        }

        try
        {
            intervalTimersRef = MakeValidatedFieldRef<StatusEffect, Dictionary<Entity, float>?>("intervalTimers");
            MethodInfo? mShouldWait = AccessTools.Method(
                typeof(StatusEffect),
                nameof(StatusEffect.ShouldWaitForInterval),
                new[] { typeof(Entity), typeof(float) });
            trackedShouldWaitMethod = mShouldWait;

            if (mShouldWait != null && intervalTimersRef != null)
            {
                harmony.Patch(
                    mShouldWait,
                    prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_ShouldWaitForInterval)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"StatusEffectAndConditionalOpt (ShouldWaitForInterval) bind failed: {ex.Message}");
        }

        try
        {
            currentTargetsRef = MakeValidatedFieldRef<StatusEffect, List<ISerializableEntity>>("currentTargets");
            propertyConditionalsRef = MakeValidatedFieldRef<StatusEffect, List<PropertyConditional>?>("propertyConditionals");
            condLogicalOpRef = MakeValidatedFieldRef<StatusEffect, PropertyConditional.LogicalOperatorType>("conditionalLogicalOperator");
            requiredItemsRef = MakeValidatedFieldRef<StatusEffect, List<RelatedItem>?>("requiredItems");
            userRef = MakeValidatedFieldRef<StatusEffect, Character?>("user");

            MethodInfo? mApplyProtected = AccessTools.Method(
                typeof(StatusEffect),
                nameof(StatusEffect.Apply),
                new[] { typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) });
            trackedApplyProtectedMethod = mApplyProtected;
            if (mApplyProtected != null)
            {
                callApplyProtected = BuildCallApplyProtected(mApplyProtected);
            }

            MethodInfo? mGetPosition = AccessTools.Method(
                typeof(StatusEffect),
                "GetPosition",
                new[] { typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) });
            if (mGetPosition != null)
            {
                callGetPosition = (Func<StatusEffect, Entity, IReadOnlyList<ISerializableEntity>, Vector2?, Vector2>)Delegate.CreateDelegate(
                    typeof(Func<StatusEffect, Entity, IReadOnlyList<ISerializableEntity>, Vector2?, Vector2>),
                    mGetPosition);
            }

            MethodInfo? mApplyToProp = AccessTools.Method(
                typeof(StatusEffect),
                "ApplyToProperty",
                new[] { typeof(ISerializableEntity), typeof(SerializableProperty), typeof(object), typeof(float) });
            trackedApplyToPropertyMethod = mApplyToProp;
            if (mApplyToProp != null)
            {
                callApplyToProperty = (Action<StatusEffect, ISerializableEntity, SerializableProperty, object, float>)Delegate.CreateDelegate(
                    typeof(Action<StatusEffect, ISerializableEntity, SerializableProperty, object, float>),
                    mApplyToProp);
                harmony.Patch(
                    mApplyToProp,
                    prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_StatusEffect_ApplyToProperty)) { priority = Priority.Last });
                count++;
            }

            bool clientDelegatesReady = true;
#if CLIENT
            playSoundOnReqFailureRef = AccessTools.FieldRefAccess<StatusEffect, bool>("playSoundOnRequiredItemFailure");
            MethodInfo? mGetHull = AccessTools.Method(typeof(StatusEffect), "GetHull", new[] { typeof(Entity) });
            MethodInfo? mPlaySound = AccessTools.Method(
                typeof(StatusEffect),
                "PlaySound",
                new[] { typeof(Entity), typeof(Hull), typeof(Vector2) });

            if (mGetHull != null)
            {
                callGetHull = (Func<StatusEffect, Entity, Hull?>)Delegate.CreateDelegate(typeof(Func<StatusEffect, Entity, Hull?>), mGetHull);
            }
            if (mPlaySound != null)
            {
                callPlaySound = (Action<StatusEffect, Entity, Hull?, Vector2>)Delegate.CreateDelegate(
                    typeof(Action<StatusEffect, Entity, Hull?, Vector2>),
                    mPlaySound);
            }
            clientDelegatesReady = playSoundOnReqFailureRef != null && callGetHull != null && callGetPosition != null && callPlaySound != null;
#endif

            MethodInfo? mApplyTargets = AccessTools.Method(
                typeof(StatusEffect),
                nameof(StatusEffect.Apply),
                new[] { typeof(ActionType), typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) });
            trackedApplyTargetsMethod = mApplyTargets;

            if (mApplyTargets != null &&
                getTargetIdentifiers != null &&
                targetIdSetContains != null &&
                intervalTimersRef != null &&
                currentTargetsRef != null &&
                propertyConditionalsRef != null &&
                userRef != null &&
                callApplyProtected != null &&
                clientDelegatesReady)
            {
                applyTargetsReady = true;
                harmony.Patch(
                    mApplyTargets,
                    prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_StatusEffect_Apply_Targets)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"StatusEffectAndConditionalOpt (Apply) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mApplyProtected = AccessTools.Method(
                typeof(StatusEffect),
                nameof(StatusEffect.Apply),
                new[] { typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) });
            if (mApplyProtected != null)
            {
                addTagsTranspilerApplied = false;
                propEffectsTranspilerApplied = false;
                applyAfflictionWrapTranspilerApplied = false;
                harmony.Patch(
                    mApplyProtected,
                    transpiler: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Transpile_StatusEffect_Apply_Protected)));
                if (addTagsTranspilerApplied || propEffectsTranspilerApplied || applyAfflictionWrapTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mApplyProtected.MethodHandle);
                    count++;
                }
            }

            MethodInfo? mUpdateAll = AccessTools.Method(typeof(StatusEffect), nameof(StatusEffect.UpdateAll), new[] { typeof(float) });
            if (mUpdateAll != null)
            {
                updateAllAfflictionWrapTranspilerApplied = false;
                harmony.Patch(
                    mUpdateAll,
                    transpiler: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Transpile_StatusEffect_UpdateAll)));
                if (updateAllAfflictionWrapTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mUpdateAll.MethodHandle);
                    count++;
                }
            }

            MethodInfo? mGetMultAff = AccessTools.Method(
                typeof(StatusEffect),
                "GetMultipliedAffliction",
                new[] { typeof(Affliction), typeof(Entity), typeof(Character), typeof(float), typeof(bool) });
            if (mGetMultAff != null)
            {
                getMultipliedLimbCountTranspilerApplied = false;
                harmony.Patch(
                    mGetMultAff,
                    transpiler: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Transpile_StatusEffect_GetMultipliedAffliction)));
                if (getMultipliedLimbCountTranspilerApplied)
                {
                    RuntimeHelpers.PrepareMethod(mGetMultAff.MethodHandle);
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            addTagsTranspilerApplied = false;
            propEffectsTranspilerApplied = false;
            applyAfflictionWrapTranspilerApplied = false;
            updateAllAfflictionWrapTranspilerApplied = false;
            getMultipliedLimbCountTranspilerApplied = false;
            BaroTurboPlugin.LogWarning($"StatusEffectAndConditionalOpt (Apply transpiler) bind failed: {ex.Message}");
        }

        try
        {
            cachedHostilityValueRef = AccessTools.FieldRefAccess<PropertyConditional, WorldHostilityOption>("cachedHostilityValue");
            pcAttrTagsField = AccessTools.Field(typeof(PropertyConditional), nameof(PropertyConditional.AttributeValueAsTags));
            pcAttrTagsIsDefaultProp = pcAttrTagsField != null
                ? AccessTools.Property(pcAttrTagsField.FieldType, "IsDefault")
                : null;

            inventorySlotsRef = AccessTools.FieldRefAccess<Inventory, Inventory.ItemSlot[]>("slots");
            itemSlotItemsRef = AccessTools.FieldRefAccess<Inventory.ItemSlot, List<Item>>("items");

            FieldInfo? ownInvField = AccessTools.Field(typeof(Item), nameof(Item.OwnInventories));
            if (ownInvField != null)
            {
                getOwnInventoriesCount = BuildGetOwnInventoriesCount(ownInvField);
                getOwnInventoryAt = BuildGetOwnInventoryAt(ownInvField);
            }

            headPresetTagSetContains = BuildHeadPresetTagSetContains();
            delayListHasStatusTag = BuildDelayListHasStatusTag();

            MethodInfo? mCondMatches = AccessTools.Method(
                typeof(PropertyConditional),
                nameof(PropertyConditional.Matches),
                new[] { typeof(ISerializableEntity) });
            trackedCondMatchesMethod = mCondMatches;

            if (mCondMatches != null &&
                cachedHostilityValueRef != null &&
                pcAttrTagsField != null &&
                pcAttrTagsIsDefaultProp != null &&
                inventorySlotsRef != null &&
                itemSlotItemsRef != null &&
                getOwnInventoriesCount != null &&
                getOwnInventoryAt != null &&
                headPresetTagSetContains != null &&
                delayListHasStatusTag != null)
            {
                harmony.Patch(
                    mCondMatches,
                    prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_PropertyConditional_Matches)) { priority = Priority.Last });
                count++;
            }

            MethodInfo? mHasReqConds = AccessTools.Method(
                typeof(StatusEffect),
                nameof(StatusEffect.HasRequiredConditions),
                new[] { typeof(IReadOnlyList<ISerializableEntity>) });
            trackedHasRequiredCondsMethod = mHasReqConds;

            if (mHasReqConds != null &&
                propertyConditionalsRef != null &&
                condLogicalOpRef != null &&
                requiredItemsRef != null &&
                cachedHostilityValueRef != null &&
                pcAttrTagsField != null &&
                pcAttrTagsIsDefaultProp != null &&
                condMetaCache != null &&
                seCondCache != null)
            {
                hasRequiredCondsReady = true;
                harmony.Patch(
                    mHasReqConds,
                    prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_StatusEffect_HasRequiredConditions)) { priority = Priority.Last });
                count++;
            }

            MethodInfo? mHasReqItems = AccessTools.Method(
                typeof(StatusEffect),
                nameof(StatusEffect.HasRequiredItems),
                new[] { typeof(Entity) });
            trackedHasRequiredItemsMethod = mHasReqItems;

            if (mHasReqItems != null &&
                requiredItemsRef != null &&
                inventorySlotsRef != null &&
                itemSlotItemsRef != null)
            {
                hasRequiredItemsReady = true;
                harmony.Patch(
                    mHasReqItems,
                    prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_StatusEffect_HasRequiredItems)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"StatusEffectAndConditionalOpt (PropertyConditional) bind failed: {ex.Message}");
        }

        try
        {
            if (BindDelayedEffectDelegates() &&
                getTargetIdentifiers != null &&
                targetIdSetContains != null &&
                currentTargetsRef != null &&
                intervalTimersRef != null &&
                propertyConditionalsRef != null &&
                requiredItemsRef != null)
            {
                Type? delayedEffectType = AccessTools.TypeByName("Barotrauma.DelayedEffect");
                MethodInfo? mDelayApplySingle = delayedEffectType != null
                    ? AccessTools.Method(delayedEffectType, nameof(StatusEffect.Apply),
                        new[] { typeof(ActionType), typeof(float), typeof(Entity), typeof(ISerializableEntity), typeof(Vector2?) })
                    : null;
                MethodInfo? mDelayApplyList = delayedEffectType != null
                    ? AccessTools.Method(delayedEffectType, nameof(StatusEffect.Apply),
                        new[] { typeof(ActionType), typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) })
                    : null;

                if (mDelayApplySingle != null && mDelayApplyList != null)
                {
                    trackedDelayApplySingleMethod = mDelayApplySingle;
                    trackedDelayApplyListMethod = mDelayApplyList;
                    delayIndexReady = true;
                    harmony.Patch(
                        mDelayApplySingle,
                        prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_DelayedEffect_Apply_Single)) { priority = Priority.Last });
                    harmony.Patch(
                        mDelayApplyList,
                        prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_DelayedEffect_Apply_List)) { priority = Priority.Last });
                    count += 2;
                }
            }
        }
        catch (Exception ex)
        {
            delayIndexReady = false;
            BaroTurboPlugin.LogWarning($"StatusEffectAndConditionalOpt (DelayedEffect) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mGetFloat = AccessTools.Method(
                typeof(SerializableProperty),
                nameof(SerializableProperty.GetFloatValue),
                new[] { typeof(object) });
            if (mGetFloat != null)
            {
                harmony.Patch(
                    mGetFloat,
                    prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_SerializableProperty_GetFloatValue)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"StatusEffectAndConditionalOpt (SerializableProperty.GetFloatValue) bind failed: {ex.Message}");
        }

        try
        {
            MethodInfo? mAddTag = AccessTools.Method(typeof(Item), nameof(Item.AddTag), new[] { typeof(Identifier) });
            MethodInfo? mRemoveTag = AccessTools.Method(typeof(Item), nameof(Item.RemoveTag), new[] { typeof(Identifier) });
            MethodInfo? mReplaceTag = AccessTools.Method(typeof(Item), nameof(Item.ReplaceTag), new[] { typeof(Identifier), typeof(Identifier) });
            MethodInfo? mSetTags = AccessTools.PropertySetter(typeof(Item), nameof(Item.Tags));
            if (mAddTag != null && mRemoveTag != null && mReplaceTag != null && mSetTags != null)
            {
                var tagMutPost = new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Post_Item_TagsMutated));
                harmony.Patch(mAddTag, postfix: tagMutPost);
                harmony.Patch(mRemoveTag, postfix: tagMutPost);
                harmony.Patch(mReplaceTag, postfix: tagMutPost);
                harmony.Patch(mSetTags, postfix: tagMutPost);
                itemTagEpochTracked = true;
                count += 4;
            }

            MethodInfo? mAddNearby = AccessTools.Method(
                typeof(StatusEffect),
                nameof(StatusEffect.AddNearbyTargets),
                new[] { typeof(Vector2), typeof(List<ISerializableEntity>) });
            trackedAddNearbyTargetsMethod = mAddNearby;
            if (mAddNearby != null && getTargetIdentifiers != null && targetIdSetContains != null)
            {
                harmony.Patch(
                    mAddNearby,
                    prefix: new HarmonyMethod(typeof(StatusEffectAndConditionalOpt), nameof(Pre_StatusEffect_AddNearbyTargets)) { priority = Priority.Last });
                count++;
            }
        }
        catch (Exception ex)
        {
            itemTagEpochTracked = false;
            BaroTurboPlugin.LogWarning($"StatusEffectAndConditionalOpt (AddNearbyTargets) bind failed: {ex.Message}");
        }

        patchedCount = count;
        patched = count > 0;
        RefreshExternalPatchGates();
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        addTagsTranspilerApplied = false;
        propEffectsTranspilerApplied = false;
        applyAfflictionWrapTranspilerApplied = false;
        updateAllAfflictionWrapTranspilerApplied = false;
        getMultipliedLimbCountTranspilerApplied = false;
        ClearAfflictionScratchRing();
        activeStatusTags.Clear();
        cachedActiveTagsDurVer = int.MinValue;
        cachedActiveTagsDelayVer = int.MinValue;
        cachedActiveTagsTime = double.NaN;
        delayedEffectType = null;
        applyTargetsReady = false;
        hasRequiredCondsReady = false;
        hasRequiredItemsReady = false;
        delayIndexReady = false;
        canDirectShouldWait = false;
        canDirectApplyTargets = false;
        canDirectApplyToProperty = false;
        canInlineApplyToProperty = false;
        canDirectHasRequiredItems = false;
        canInlineHasRequiredItems = false;
        canDirectHasRequiredConds = false;
        canDirectCondMatches = false;
        canFastDelayedApply = false;
        canFastAddNearbyTargets = false;
        canDirectAddNearbyTargets = false;
        canDirectApplyPureProperty = false;
        canUseCompiledSe = false;
        nonItemHasConditionPropChecked = false;
        nonItemHasConditionProp = false;
        nonItemHasConditionPctProp = false;
        itemTagEpochTracked = false;
        itemTagEpoch = 0;

        getTargetIdentifiers = null;
        targetIdSetContains = null;
        sePropertyEffectsField = null;
        sePropertyEffectsIsDefaultProp = null;
        seHasSpawnItems = null;
        seHasUnlockRecipes = null;
        electricalDischargerType = null;
#if CLIENT
        statusHudType = null;
#endif
        intervalTimersRef = null;
        currentTargetsRef = null;
        propertyConditionalsRef = null;
        condLogicalOpRef = null;
        requiredItemsRef = null;
        userRef = null;
        callApplyProtected = null;
        callApplyToProperty = null;
        callGetPosition = null;
        getDelayListVersion = null;
        getDelayListCount = null;
        getDelayElemAt = null;
        getDelayedEffectDelayType = null;
        addDelayedTimerSingle = null;
        addDelayedTimerList = null;
        poweredDeviceList = null;
        trackedShouldWaitMethod = null;
        trackedApplyTargetsMethod = null;
        trackedApplyProtectedMethod = null;
        trackedApplyToPropertyMethod = null;
        trackedHasRequiredItemsMethod = null;
        trackedHasRequiredCondsMethod = null;
        trackedCondMatchesMethod = null;
        trackedAddNearbyTargetsMethod = null;
        trackedIsValidTargetItemMethod = null;
        trackedIsValidTargetCharMethod = null;
        trackedDelayApplySingleMethod = null;
        trackedDelayApplyListMethod = null;
#if CLIENT
        playSoundOnReqFailureRef = null;
        callGetHull = null;
        callPlaySound = null;
        serverOnlyClientCache?.Clear();
        serverOnlyClientCache = null;
        canSkipServerOnlyOnClient = false;
#endif

        cachedHostilityValueRef = null;
        pcAttrTagsField = null;
        pcAttrTagsIsDefaultProp = null;
        inventorySlotsRef = null;
        itemSlotItemsRef = null;
        getOwnInventoriesCount = null;
        getOwnInventoryAt = null;
        headPresetTagSetContains = null;
        delayListHasStatusTag = null;

        targetIdCache?.Clear();
        targetIdCache = null;
        condMetaCache?.Clear();
        condMetaCache = null;
        seCondCache?.Clear();
        seCondCache = null;
        filteredPropEffectsCache?.Clear();
        filteredPropEffectsCache = null;
        purePropertySeCache?.Clear();
        purePropertySeCache = null;
        charLimbAfflictionOnlyCache?.Clear();
        charLimbAfflictionOnlyCache = null;
        itemSePlanTable.Reset();
        floatGetterCache.Clear();
        boolGetterCache.Clear();
        propSetterCache.Clear();
        delayIndex.Clear();
        indexedDelayListVersion = int.MinValue;
        intervalPruneScratch.Clear();
        nearbyItemsById.Clear();
        nearbyItemsMultiBuckets.Clear();
        nearbyItemsScratch.Clear();
        nearbyItemsIndexListVer = int.MinValue;
        nearbyItemsIndexTagEpoch = int.MinValue;
        intervalPruneCounter = 0;
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref ValidTargetChecks, 0);
        Interlocked.Exchange(ref IntervalChecks, 0);
        Interlocked.Exchange(ref ApplyFastCalls, 0);
        Interlocked.Exchange(ref SkippedEmptyTagForEach, 0);
        Interlocked.Exchange(ref CondMatches, 0);
        Interlocked.Exchange(ref CompiledFloatGets, 0);
        Interlocked.Exchange(ref CompiledPropSets, 0);
        Interlocked.Exchange(ref PropSetNoOpSkips, 0);
        Interlocked.Exchange(ref RequiredItemsFastChecks, 0);
        Interlocked.Exchange(ref DelayedIndexSkips, 0);
        Interlocked.Exchange(ref PurePropDirectApplies, 0);
        Interlocked.Exchange(ref CompiledSeCondSkips, 0);
        Interlocked.Exchange(ref CompiledSeOneShotDrops, 0);
#if CLIENT
        Interlocked.Exchange(ref ServerOnlyClientSkips, 0);
#endif
    }

    public void OnRoundBoundary()
    {
        targetIdCache?.Clear();
        condMetaCache?.Clear();
        seCondCache?.Clear();
        filteredPropEffectsCache?.Clear();
        purePropertySeCache?.Clear();
        charLimbAfflictionOnlyCache?.Clear();
        ClearAfflictionScratchRing();
        activeStatusTags.Clear();
        cachedActiveTagsDurVer = int.MinValue;
        cachedActiveTagsDelayVer = int.MinValue;
        cachedActiveTagsTime = double.NaN;
        itemSePlanTable.Clear();
        delayIndex.Clear();
        indexedDelayListVersion = int.MinValue;
        intervalPruneScratch.Clear();
        nearbyItemsById.Clear();
        nearbyItemsMultiBuckets.Clear();
        nearbyItemsScratch.Clear();
        nearbyItemsIndexListVer = int.MinValue;
        nearbyItemsIndexTagEpoch = int.MinValue;
        intervalPruneCounter = 0;
#if CLIENT
        serverOnlyClientCache?.Clear();
#endif
        if (patched) { RefreshExternalPatchGates(); }
    }

    public string GetSummary() =>
#if CLIENT
        $"validTgt={ValidTargetChecks:N0}, interval={IntervalChecks:N0}, apply={ApplyFastCalls:N0}, pureProp={PurePropDirectApplies:N0}, compSeSkip={CompiledSeCondSkips:N0}, oneShotDrop={CompiledSeOneShotDrops:N0}, srvOnlySkip={ServerOnlyClientSkips:N0}, reqItem={RequiredItemsFastChecks:N0}, delayO1={DelayedIndexSkips:N0}, propSet={CompiledPropSets:N0} (noop={PropSetNoOpSkips:N0}, propTx={propEffectsTranspilerApplied}), skipTagForEach={SkippedEmptyTagForEach:N0} (tagTranspiler={addTagsTranspilerApplied}), cond={CondMatches:N0}, floatGet={CompiledFloatGets:N0}";
#else
        $"validTgt={ValidTargetChecks:N0}, interval={IntervalChecks:N0}, apply={ApplyFastCalls:N0}, pureProp={PurePropDirectApplies:N0}, compSeSkip={CompiledSeCondSkips:N0}, oneShotDrop={CompiledSeOneShotDrops:N0}, reqItem={RequiredItemsFastChecks:N0}, delayO1={DelayedIndexSkips:N0}, propSet={CompiledPropSets:N0} (noop={PropSetNoOpSkips:N0}, propTx={propEffectsTranspilerApplied}), skipTagForEach={SkippedEmptyTagForEach:N0} (tagTranspiler={addTagsTranspilerApplied}), cond={CondMatches:N0}, floatGet={CompiledFloatGets:N0}";
#endif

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

    private static void RefreshExternalPatchGates()
    {
        canDirectShouldWait =
            patched &&
            intervalTimersRef != null &&
            PatchSafety.HasOnlyKnownPatches(trackedShouldWaitMethod, PatchAllow.LuaCs);

        canDirectCondMatches =
            patched &&
            condMetaCache != null &&
            cachedHostilityValueRef != null &&
            pcAttrTagsField != null &&
            pcAttrTagsIsDefaultProp != null &&
            inventorySlotsRef != null &&
            itemSlotItemsRef != null &&
            getOwnInventoriesCount != null &&
            getOwnInventoryAt != null &&
            headPresetTagSetContains != null &&
            delayListHasStatusTag != null &&
            PatchSafety.HasOnlyKnownPatches(trackedCondMatchesMethod, PatchAllow.LuaCs);

        canDirectHasRequiredConds =
            patched &&
            seCondCache != null &&
            condMetaCache != null &&
            propertyConditionalsRef != null &&
            condLogicalOpRef != null &&
            requiredItemsRef != null &&
            cachedHostilityValueRef != null &&
            pcAttrTagsField != null &&
            pcAttrTagsIsDefaultProp != null &&
            PatchSafety.HasOnlyKnownPatches(trackedHasRequiredCondsMethod, PatchAllow.LuaCs);

        canDirectApplyTargets =
            patched &&
            applyTargetsReady &&
            PatchSafety.HasOnlyKnownPatches(trackedApplyTargetsMethod, PatchAllow.LuaCs);

        canDirectApplyToProperty =
            patched &&
            PatchSafety.HasOnlyKnownPatches(trackedApplyToPropertyMethod, PatchAllow.LuaCs);

        canInlineApplyToProperty =
            patched &&
            PatchSafety.HasOnlyKnownPatches(trackedApplyToPropertyMethod, PatchAllow.None);

        canDirectHasRequiredItems =
            patched &&
            hasRequiredItemsReady &&
            PatchSafety.HasOnlyKnownPatches(trackedHasRequiredItemsMethod, PatchAllow.LuaCs);

        canInlineHasRequiredItems =
            patched &&
            hasRequiredItemsReady &&
            PatchSafety.HasOnlyKnownPatches(trackedHasRequiredItemsMethod, PatchAllow.None);

        canFastDelayedApply =
            patched &&
            delayIndexReady &&
            PatchSafety.HasOnlyKnownPatches(trackedDelayApplySingleMethod, PatchAllow.LuaCs) &&
            PatchSafety.HasOnlyKnownPatches(trackedDelayApplyListMethod, PatchAllow.LuaCs);

        canFastAddNearbyTargets =
            patched &&
            getTargetIdentifiers != null &&
            targetIdSetContains != null &&
            targetIdCache != null &&
            PatchSafety.HasOnlyKnownPatches(trackedIsValidTargetItemMethod, PatchAllow.LuaCs) &&
            PatchSafety.HasOnlyKnownPatches(trackedIsValidTargetCharMethod, PatchAllow.LuaCs);

        canDirectAddNearbyTargets =
            canFastAddNearbyTargets &&
            PatchSafety.HasOnlyKnownPatches(trackedAddNearbyTargetsMethod, PatchAllow.LuaCs);

        canDirectApplyPureProperty =
            patched &&
            sePropertyEffectsField != null &&
            sePropertyEffectsIsDefaultProp != null &&
            filteredPropEffectsCache != null &&
            purePropertySeCache != null &&
            seHasSpawnItems != null &&
            seHasUnlockRecipes != null &&
            intervalTimersRef != null &&
            PatchSafety.HasOnlyKnownPatches(trackedApplyProtectedMethod, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers);

        canUseCompiledSe =
            patched &&
            canDirectApplyTargets &&
            canDirectHasRequiredConds &&
            canDirectCondMatches &&
            canDirectShouldWait &&
            propertyConditionalsRef != null &&
            condLogicalOpRef != null &&
            requiredItemsRef != null &&
            getTargetIdentifiers != null &&
            targetIdSetContains != null &&
            targetIdCache != null &&
            itemSePlanTable.IsInitialized;

#if CLIENT
        canSkipServerOnlyOnClient =
            sePropertyEffectsField != null &&
            sePropertyEffectsIsDefaultProp != null &&
            filteredPropEffectsCache != null &&
            serverOnlyClientCache != null &&
            PatchSafety.HasOnlyKnownPatches(trackedApplyTargetsMethod, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers) &&
            PatchSafety.HasOnlyKnownPatches(trackedApplyProtectedMethod, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers);
#endif
    }

    private static T[] ReadImmutableArray<T>(FieldInfo? field, PropertyInfo? isDefaultProp, object instance)
    {
        if (field == null || isDefaultProp == null) { return Array.Empty<T>(); }
        object? boxed = field.GetValue(instance);
        if (boxed == null || isDefaultProp.GetValue(boxed) is not false)
        {
            return Array.Empty<T>();
        }
        if (boxed is IReadOnlyList<T> list)
        {
            int len = list.Count;
            if (len <= 0) { return Array.Empty<T>(); }
            var result = new T[len];
            for (int i = 0; i < len; i++) { result[i] = list[i]; }
            return result;
        }
        return Array.Empty<T>();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static FilteredPropEffects GetFilteredPropertyEffects(StatusEffect se)
    {
        var table = filteredPropEffectsCache;
        if (table == null) { return FilteredPropEffects.Empty; }
        if (table.TryGetValue(se, out FilteredPropEffects? cached))
        {
            return cached;
        }
        return BuildAndStoreFilteredPropEffects(table, se);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static FilteredPropEffects BuildAndStoreFilteredPropEffects(ConditionalWeakTable<StatusEffect, FilteredPropEffects> table, StatusEffect se)
    {
        (Identifier propertyName, object value)[] raw =
            ReadImmutableArray<(Identifier, object)>(sePropertyEffectsField, sePropertyEffectsIsDefaultProp, se);
        if (raw.Length == 0)
        {
            table.AddOrUpdate(se, FilteredPropEffects.Empty);
            return FilteredPropEffects.Empty;
        }

        int realCount = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            if (!KnownNonPropertyEffectKeywords.Contains(raw[i].propertyName))
            {
                realCount++;
            }
        }

        FilteredPropEffects built;
        if (realCount == 0)
        {
            built = FilteredPropEffects.Empty;
        }
        else
        {
            var entries = new FilteredPropEntry[realCount];
            int dst = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                Identifier name = raw[i].propertyName;
                if (KnownNonPropertyEffectKeywords.Contains(name)) { continue; }
                object val = raw[i].value;
                PropValKind vk = PropValKind.Other;
                float fv = 0.0f;
                bool bv = false;
                if (val is float f)
                {
                    vk = PropValKind.Float;
                    fv = f;
                }
                else if (val is int iv)
                {
                    vk = PropValKind.Float;
                    fv = iv;
                }
                else if (val is bool b)
                {
                    vk = PropValKind.Bool;
                    bv = b;
                }
                entries[dst++] = new FilteredPropEntry
                {
                    PropertyName = name,
                    RawValue = val,
                    ValKind = vk,
                    FloatVal = fv,
                    BoolVal = bv
                };
            }
            built = new FilteredPropEffects(entries);
        }

        table.AddOrUpdate(se, built);
        return built;
    }

    private static Func<StatusEffect, bool>? BuildListOrSetHasItems(string fieldName, string dmName)
    {
        FieldInfo? f = AccessTools.Field(typeof(StatusEffect), fieldName);
        if (f == null || f.FieldType.IsValueType) { return null; }
        MethodInfo? mCount = AccessTools.PropertyGetter(f.FieldType, "Count");
        if (mCount == null || mCount.ReturnType != typeof(int)) { return null; }

        var dm = new DynamicMethod(
            dmName,
            typeof(bool),
            new[] { typeof(StatusEffect) },
            typeof(StatusEffect),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblFalse = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, f);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblFalse);
        il.Emit(OpCodes.Callvirt, mCount);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Cgt);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<StatusEffect, bool>)dm.CreateDelegate(typeof(Func<StatusEffect, bool>));
    }

    private static Func<StatusEffect, bool>? BuildSeHasSpawnItems() =>
        BuildListOrSetHasItems("spawnItems", "BaroTurbo_SE_HasSpawnItems");

    private static Func<StatusEffect, bool>? BuildSeHasUnlockRecipes() =>
        BuildListOrSetHasItems("UnlockRecipes", "BaroTurbo_SE_HasUnlockRecipes");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsLuaStatusEffectApplyIdleForEntity(Entity? entity) =>
        LuaCsFastPath.IsStatusEffectApplyIdleFor(entity);

    private static bool HasNoCommonSideEffects(StatusEffect se, bool allowTimerDelayedEffect = false, bool allowAfflictionsOnly = false)
    {
        Type seType = se.GetType();
        if (seType != typeof(StatusEffect))
        {
            if (!allowTimerDelayedEffect ||
                delayedEffectType == null ||
                seType != delayedEffectType ||
                getDelayedEffectDelayType == null ||
                getDelayedEffectDelayType(se) != 0 ||
                SeStatusEffectTags(se).Count > 0)
            {
                return false;
            }
        }
        if (se.IsOverride) { return false; }
        if (se.Duration > 0.0f) { return false; }
        if (!se.TargetParticleEmitter.IsEmpty) { return false; }
        if (se.FireSize > 0.0f) { return false; }
        if (!allowAfflictionsOnly)
        {
            if (se.Afflictions is { Count: > 0 }) { return false; }
            if (se.ReduceAffliction is { Count: > 0 }) { return false; }
        }

        if (SeLifeTime(se) > 0.0f) { return false; }
        if (SeUseItemCount(se) > 0) { return false; }
        if (SeDropItem(se) || SeDropContainedItems(se)) { return false; }
        if (SeSeverLimb(se) || SeHideLimb(se)) { return false; }
        if (SeRandomCondition(se) != Vector2.Zero) { return false; }
        if (SeExplosions(se) is { Count: > 0 }) { return false; }
        if (SeAiTriggers(se) is { Count: > 0 }) { return false; }
        if (SeTalentTriggers(se) is { Count: > 0 }) { return false; }
        if (SeAnimationsToTrigger(se) is { Count: > 0 }) { return false; }
        if (SeAddTags(se) is { Count: > 0 }) { return false; }
        if (SeRemoveTags(se) is { Count: > 0 }) { return false; }
        if (!SeForceSayIdentifier(se).IsEmpty) { return false; }
        if (SeStatusEffectActions(se) is { Count: > 0 }) { return false; }

#if CLIENT
        if (SeSounds(se) is { Count: > 0 }) { return false; }
        if (SeParticleEmitters(se) is { Count: > 0 }) { return false; }
        if (SeSteamTimeLineEvent(se) != default) { return false; }
#endif

        return true;
    }

    private const StatusEffect.TargetType SafeEmptyCharLimbBailoutTargets =
        StatusEffect.TargetType.This |
        StatusEffect.TargetType.NearbyCharacters |
        StatusEffect.TargetType.Character |
        StatusEffect.TargetType.Limb |
        StatusEffect.TargetType.AllLimbs |
        StatusEffect.TargetType.Hull |
        StatusEffect.TargetType.Parent;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool CanBailEmptyCharLimbTarget(StatusEffect se, Entity? entity)
    {
        if ((se.TargetTypes & ~SafeEmptyCharLimbBailoutTargets) != 0) { return false; }
        if (!IsLuaStatusEffectApplyIdleForEntity(entity)) { return false; }
        return IsCharLimbAfflictionOnlySE(se);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsCharLimbAfflictionOnlySE(StatusEffect se)
    {
        var cache = charLimbAfflictionOnlyCache;
        if (cache == null) { return false; }
        if (cache.TryGetValue(se, out StrongBox<bool>? cached)) { return cached.Value; }
        bool res = ComputeIsCharLimbAfflictionOnlySE(se);
        cache.AddOrUpdate(se, res ? BoxTrue : BoxFalse);
        return res;
    }

    private static bool HasNoWorldSideEffects(StatusEffect se)
    {
        if (SeRemoveItem(se) || SeRemoveCharacter(se)) { return false; }
        if (SeGiveExperiences(se) is { Count: > 0 }) { return false; }
        if (SeGiveSkills(se) is { Count: > 0 }) { return false; }
        if (se.refundTalents) { return false; }
        if (se.giveTalentInfos is { Count: > 0 }) { return false; }
        if (SeEventTargetTags(se) is { Count: > 0 }) { return false; }
        if (SeTriggeredEvents(se) is { Count: > 0 }) { return false; }
        if (SeSpawnCharacters(se) is { Count: > 0 }) { return false; }
        if (seHasSpawnItems == null || seHasSpawnItems(se)) { return false; }
        if (seHasUnlockRecipes == null || seHasUnlockRecipes(se)) { return false; }
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ComputeIsCharLimbAfflictionOnlySE(StatusEffect se)
    {
        if (!HasNoCommonSideEffects(se, allowTimerDelayedEffect: true, allowAfflictionsOnly: true)) { return false; }
        if (!HasNoWorldSideEffects(se)) { return false; }
        if (GetFilteredPropertyEffects(se).Entries.Length > 0) { return false; }
        if (SeOneShot(se)) { return false; }
        if (se.Interval > 0.0f)
        {
            if (se.GetType() != typeof(StatusEffect)) { return false; }
            bool hasNonCharTarget = (se.TargetTypes & (StatusEffect.TargetType.This | StatusEffect.TargetType.Hull | StatusEffect.TargetType.Parent)) != 0;
            if (hasNonCharTarget || (!se.OnlyInside && !se.OnlyOutside && (getTargetIdentifiers == null || getTargetIdentifiers(se) == null)))
            {
                return false;
            }
        }
#if CLIENT
        if (SePlaySoundOnReqFailure(se)) { return false; }
#endif
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsPurePropertySE(StatusEffect se)
    {
        var cache = purePropertySeCache;
        if (cache == null) { return false; }
        if (cache.TryGetValue(se, out StrongBox<bool>? cached))
        {
            return cached.Value;
        }
        bool res = ComputeIsPurePropertySE(se);
        cache.AddOrUpdate(se, res ? BoxTrue : BoxFalse);
        return res;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ComputeIsPurePropertySE(StatusEffect se)
    {
        if (!HasNoCommonSideEffects(se)) { return false; }
        return HasNoWorldSideEffects(se);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FinishPurePropertyApply(StatusEffect se, Entity? entity)
    {
        if (SeOneShot(se))
        {
            SeDisabledField(se) = true;
        }
        if (se.Interval > 0.0f && entity != null)
        {
            ref Dictionary<Entity, float>? timers = ref intervalTimersRef!(se);
            timers ??= new Dictionary<Entity, float>();
            timers[entity] = se.Interval;
        }
        PurePropDirectApplies++;
    }

    private static void ApplyPurePropertyDirect(StatusEffect se, float deltaTime, Entity? entity, List<ISerializableEntity> curTargets)
    {
        FilteredPropEffects filtered = GetFilteredPropertyEffects(se);
        FilteredPropEntry[] entries = filtered.Entries;
        if (entries.Length > 0)
        {
            int tCount = curTargets.Count;
            for (int i = 0; i < tCount; i++)
            {
                ISerializableEntity target = curTargets[i];
                if (target?.SerializableProperties == null) { continue; }
                Item? targetItem = target as Item;
                if (target is Entity targetEntity)
                {
                    if (targetEntity.Removed) { continue; }
                }
                else if (target is Limb limb && limb.Removed)
                {
                    continue;
                }
                ApplyPropertyEffectsWithEntries(se, target, targetItem, curTargets, deltaTime, entries);
            }
        }
        FinishPurePropertyApply(se, entity);
    }

    private static void EnsureNonItemConditionPropChecked()
    {
        if (nonItemHasConditionPropChecked) { return; }
        bool hasCond = false;
        bool hasCondPct = false;
        CheckType(typeof(Character), ref hasCond, ref hasCondPct);
        CheckType(typeof(Hull), ref hasCond, ref hasCondPct);
        CheckType(typeof(AnimController), ref hasCond, ref hasCondPct);
        CheckType(typeof(HumanoidAnimController), ref hasCond, ref hasCondPct);
        CheckType(typeof(Limb), ref hasCond, ref hasCondPct);
        nonItemHasConditionProp = hasCond;
        nonItemHasConditionPctProp = hasCondPct;
        nonItemHasConditionPropChecked = true;

        static void CheckType(Type t, ref bool c, ref bool cp)
        {
            PropertyInfo? p1 = t.GetProperty("Condition", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p1 != null) { c = true; }
            PropertyInfo? p2 = t.GetProperty("ConditionPercentage", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p2 != null) { cp = true; }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ItemSePlan GetOrCreateItemSePlan(Item item) =>
        itemSePlanTable.TryGet(item, out ItemSePlan? p) ? p : CreateAndStoreItemSePlan(item);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ItemSePlan CreateAndStoreItemSePlan(Item item) =>
        itemSePlanTable.Set(item, new ItemSePlan(item));

    private static bool IsCompiledSeListValid(CompiledSeList? list, List<StatusEffect> source, int allPropsVer)
    {
        if (list == null) { return false; }
        if (!ReferenceEquals(list.SourceList, source)) { return false; }
        if (list.SourceListVersion != SeListVersion(source)) { return false; }
        if (list.AllPropsVersion != allPropsVer) { return false; }
        CompiledSeEntry[] entries = list.Entries;
        for (int i = 0; i < entries.Length; i++)
        {
            List<PropertyConditional>? pc = entries[i].PropConds;
            if (pc != null && PropCondListVersion(pc) != entries[i].CondListVersion)
            {
                return false;
            }
        }
        return true;
    }

    private static CompiledCond CompileCondAgainstTargets(PropertyConditional pc, Item item, ISerializableEntity[] resolvedTargets)
    {
        CondMeta meta = GetOrCreateCondMeta(pc);
        string? compName = string.IsNullOrEmpty(pc.TargetItemComponent) ? null : pc.TargetItemComponent;
        var cc = new CompiledCond
        {
            Kind = CompiledCondKind.FullFallback,
            Op = pc.ComparisonOperator,
            BoolVal = meta.BoolValue,
            IsNotEquals = meta.IsNotEquals,
            TargetGrandParent = pc.TargetGrandParent,
            IsHasTag = pc.Type == PropertyConditional.ConditionType.HasTag,
            IsHasStatusTag = pc.Type == PropertyConditional.ConditionType.HasStatusTag,
            FloatVal = meta.FloatValue,
            Cond = pc,
            Meta = meta,
            TargetItemComponent = compName,
        };

        if (pc.TargetContainer)
        {
            cc.Kind = CompiledCondKind.TargetContainer;
            return cc;
        }

        if (pc.TargetContainedItem)
        {
            bool anyEligible = false;
            for (int i = 0; i < resolvedTargets.Length; i++)
            {
                ISerializableEntity t = resolvedTargets[i];
                if (compName != null && (t is not ItemComponent ic0 || ic0.Name != compName)) { continue; }
                anyEligible = true;
                break;
            }
            cc.Kind = anyEligible ? CompiledCondKind.TargetContained : CompiledCondKind.AlwaysFalse;
            return cc;
        }

        if (pc.Type == PropertyConditional.ConditionType.PropertyValueOrAffliction && !meta.IsAffliction)
        {
            int eligibleCount = 0;
            int matchCount = 0;
            bool anyLackedProp = false;
            ISerializableEntity? singleTarget = null;
            SerializableProperty? singleProp = null;

            for (int i = 0; i < resolvedTargets.Length; i++)
            {
                ISerializableEntity t = resolvedTargets[i];
                if (compName != null && (t is not ItemComponent ic0 || ic0.Name != compName)) { continue; }
                eligibleCount++;
                Dictionary<Identifier, SerializableProperty>? props = t.SerializableProperties;
                if (props != null && props.TryGetValue(pc.AttributeName, out SerializableProperty? prop))
                {
                    matchCount++;
                    if (matchCount == 1)
                    {
                        singleTarget = t;
                        singleProp = prop;
                    }
                }
                else
                {
                    anyLackedProp = true;
                }
            }

            if (eligibleCount == 0)
            {
                cc.Kind = CompiledCondKind.AlwaysFalse;
                return cc;
            }
            if (meta.IsNotEquals && anyLackedProp)
            {
                cc.Kind = CompiledCondKind.AlwaysTrue;
                return cc;
            }
            if (matchCount == 0)
            {
                cc.Kind = CompiledCondKind.AlwaysFalse;
                return cc;
            }
            if (matchCount == 1 && singleTarget != null && singleProp != null)
            {
                cc.TargetObj = singleTarget;
                Type pType = singleProp.PropertyType;
                if (ReferenceEquals(singleTarget, item) && meta.HasFloatValue)
                {
                    if (pc.AttributeName == IdCondition)
                    {
                        cc.Kind = CompiledCondKind.ItemCondition;
                        return cc;
                    }
                    if (pc.AttributeName == IdConditionPercentage)
                    {
                        cc.Kind = CompiledCondKind.ItemConditionPct;
                        return cc;
                    }
                }
                PropertyInfo? propInfo = singleProp.PropertyInfo;
                if (propInfo != null)
                {
                    if ((pType == typeof(float) || pType == typeof(int)) && meta.HasFloatValue)
                    {
                        if (!floatGetterCache.TryGetValue(propInfo, out Func<object, float>? fg))
                        {
                            fg = BuildFloatGetter(propInfo);
                            floatGetterCache.TryAdd(propInfo, fg);
                        }
                        if (fg != null)
                        {
                            cc.FloatGetter = fg;
                            cc.Kind = CompiledCondKind.DirectFloat;
                            return cc;
                        }
                    }
                    else if (pType == typeof(bool) && meta.IsEqualsOrNotEquals)
                    {
                        if (!boolGetterCache.TryGetValue(propInfo, out Func<object, bool>? bg))
                        {
                            bg = BuildBoolGetter(propInfo);
                            boolGetterCache.TryAdd(propInfo, bg);
                        }
                        if (bg != null)
                        {
                            cc.BoolGetter = bg;
                            cc.Kind = CompiledCondKind.DirectBool;
                            return cc;
                        }
                    }
                }
                cc.Kind = CompiledCondKind.DirectFallback;
                return cc;
            }

            var multi = new ISerializableEntity[matchCount];
            int idx = 0;
            for (int i = 0; i < resolvedTargets.Length; i++)
            {
                ISerializableEntity t = resolvedTargets[i];
                if (compName != null && (t is not ItemComponent ic0 || ic0.Name != compName)) { continue; }
                if (t.SerializableProperties != null && t.SerializableProperties.ContainsKey(pc.AttributeName))
                {
                    multi[idx++] = t;
                }
            }
            cc.MultiTargets = multi;
            cc.Kind = CompiledCondKind.MultiTargetFallback;
            return cc;
        }

        if (pc.Type == PropertyConditional.ConditionType.HasTag)
        {
            if (compName != null)
            {
                bool anyComp = false;
                for (int i = 0; i < resolvedTargets.Length; i++)
                {
                    if (resolvedTargets[i] is ItemComponent ic0 && ic0.Name == compName) { anyComp = true; break; }
                }
                cc.Kind = (anyComp && meta.IsNotEquals) ? CompiledCondKind.AlwaysTrue : CompiledCondKind.AlwaysFalse;
                return cc;
            }
            bool hasItem = false;
            bool hasNonItem = false;
            for (int i = 0; i < resolvedTargets.Length; i++)
            {
                if (ReferenceEquals(resolvedTargets[i], item)) { hasItem = true; }
                else { hasNonItem = true; }
            }
            if (hasNonItem && meta.IsNotEquals)
            {
                cc.Kind = CompiledCondKind.AlwaysTrue;
                return cc;
            }
            if (hasItem)
            {
                cc.Kind = CompiledCondKind.ItemHasTag;
                return cc;
            }
            cc.Kind = CompiledCondKind.AlwaysFalse;
            return cc;
        }

        return cc;
    }

    private static CompiledPropWrite[] BuildCompiledPropWrites(StatusEffect se, ISerializableEntity[] resolvedTargets)
    {
        FilteredPropEffects filtered = GetFilteredPropertyEffects(se);
        FilteredPropEntry[] entries = filtered.Entries;
        if (entries.Length == 0 || resolvedTargets.Length == 0)
        {
            return Array.Empty<CompiledPropWrite>();
        }

        bool checkTargetComp = !se.TargetItemComponent.IsEmpty;
        var writes = new List<CompiledPropWrite>(entries.Length);

        for (int tIdx = 0; tIdx < resolvedTargets.Length; tIdx++)
        {
            ISerializableEntity target = resolvedTargets[tIdx];
            Dictionary<Identifier, SerializableProperty>? targetProps = target.SerializableProperties;
            if (targetProps == null) { continue; }
            Item? targetItem = target as Item;

            for (int eIdx = 0; eIdx < entries.Length; eIdx++)
            {
                ref FilteredPropEntry entry = ref entries[eIdx];
                if (!targetProps.TryGetValue(entry.PropertyName, out SerializableProperty? prop)) { continue; }

                if (checkTargetComp && targetItem != null)
                {
                    bool shadowedByComp = false;
                    for (int j = 0; j < resolvedTargets.Length; j++)
                    {
                        if (resolvedTargets[j] is ItemComponent ic &&
                            ReferenceEquals(ic.Item, targetItem) &&
                            ic.SerializableProperties != null &&
                            ic.SerializableProperties.ContainsKey(entry.PropertyName))
                        {
                            shadowedByComp = true;
                            break;
                        }
                    }
                    if (shadowedByComp) { continue; }
                }

                CompiledPropSetter setter = GetOrCreateCompiledPropSetter(prop);
                writes.Add(new CompiledPropWrite
                {
                    Target = target,
                    Property = prop,
                    Setter = setter,
                    ValKind = entry.ValKind,
                    FloatVal = entry.FloatVal,
                    BoolVal = entry.BoolVal,
                    RawValue = entry.RawValue,
                });
            }
        }

        return writes.Count == 0 ? Array.Empty<CompiledPropWrite>() : writes.ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static CompiledSeList BuildCompiledSeList(Item item, ActionType actionType, List<StatusEffect> statusEffects)
    {
        List<ISerializableEntity> allProps = ItemAllPropertyObjects(item);
        int allPropsVer = PropObjListVersion(allProps);
        int listVer = SeListVersion(statusEffects);
        int count = statusEffects.Count;
        var built = new List<CompiledSeEntry>(count);

        for (int i = 0; i < count; i++)
        {
            StatusEffect se = statusEffects[i];
            if (se == null) { continue; }

            bool mayHaveOverride = !se.Identifier.IsEmpty && !se.IsOverride;
            bool isOneShot = SeOneShot(se);

            if (!mayHaveOverride && !se.IsOverride)
            {
                if (isOneShot && se.Disabled)
                {
                    CompiledSeOneShotDrops++;
                    continue;
                }
                if (se.Type != actionType)
                {
                    continue;
                }
            }

            List<PropertyConditional>? propConds = propertyConditionalsRef!(se);
            bool hasConds = propConds != null && propConds.Count > 0;
            bool isOr = condLogicalOpRef!(se) == PropertyConditional.LogicalOperatorType.Or;
            List<RelatedItem>? reqItems = requiredItemsRef!(se);
            bool hasReqItems = reqItems != null && reqItems.Count > 0;
            bool allReqMatchOnEmpty = false;
            if (reqItems != null)
            {
                allReqMatchOnEmpty = true;
                for (int r = 0; r < reqItems.Count; r++)
                {
                    if (!reqItems[r].MatchOnEmpty) { allReqMatchOnEmpty = false; break; }
                }
            }

            var entry = new CompiledSeEntry
            {
                Effect = se,
                Mode = CompiledSeMode.Fallback,
                MayHaveOverride = mayHaveOverride,
                IsOneShot = isOneShot,
                AllowWhenBroken = se.AllowWhenBroken,
                HasInterval = se.Interval > 0.0f,
                OnlyInside = se.OnlyInside,
                OnlyOutside = se.OnlyOutside,
                HasRequiredItems = hasReqItems,
                IsOrCond = isOr,
                AllReqMatchOnEmpty = allReqMatchOnEmpty,
                IsPureProperty = false,
                CondListVersion = hasConds ? PropCondListVersion(propConds!) : 0,
                PropConds = hasConds ? propConds : null,
            };

            object? rawIds = getTargetIdentifiers!(se);
            bool hasReqFailSound = false;
#if CLIENT
            hasReqFailSound = hasReqItems && SePlaySoundOnReqFailure(se);
#endif

            if (!mayHaveOverride &&
                se.GetType() == typeof(StatusEffect) &&
                se.Type == actionType &&
                rawIds == null &&
                se.TargetParticleEmitter.IsEmpty &&
                !hasReqFailSound)
            {
                StatusEffect.TargetType tt = se.TargetTypes;
                if (tt == StatusEffect.TargetType.This)
                {
                    Identifier targetComp = se.TargetItemComponent;
                    int pCount = allProps.Count;
                    ISerializableEntity[] resolved;
                    if (targetComp.IsEmpty)
                    {
                        resolved = pCount == 0 ? Array.Empty<ISerializableEntity>() : allProps.ToArray();
                    }
                    else
                    {
                        var tmp = new List<ISerializableEntity>(pCount);
                        for (int p = 0; p < pCount; p++)
                        {
                            ISerializableEntity e = allProps[p];
                            if (e is Item)
                            {
                                tmp.Add(e);
                            }
                            else if (e is ItemComponent ic)
                            {
                                bool match = !ic.Identifier.IsEmpty ? targetComp == ic.Identifier : targetComp == ic.Name;
                                if (match) { tmp.Add(e); }
                            }
                        }
                        resolved = tmp.Count == 0 ? Array.Empty<ISerializableEntity>() : tmp.ToArray();
                    }

                    entry.ResolvedTargets = resolved;
                    if (hasConds)
                    {
                        var conds = new CompiledCond[propConds!.Count];
                        for (int c = 0; c < conds.Length; c++)
                        {
                            conds[c] = CompileCondAgainstTargets(propConds[c], item, resolved);
                        }
                        entry.Conds = conds;
                    }

                    bool isPure = canDirectApplyPureProperty && IsPurePropertySE(se);
                    entry.IsPureProperty = isPure;
                    if (isPure && canInlineApplyToProperty)
                    {
                        entry.PropWrites = BuildCompiledPropWrites(se, resolved);
                        entry.Mode = CompiledSeMode.ThisCompiledPureProp;
                    }
                    else
                    {
                        entry.Mode = CompiledSeMode.ThisCompiledFull;
                    }
                }
                else if (hasConds && !isOr && !allReqMatchOnEmpty &&
                         !se.OnlyInside && !se.OnlyOutside &&
                         (tt & StatusEffect.TargetType.This) != 0 &&
                         se.TargetItemComponent.IsEmpty)
                {
                    const StatusEffect.TargetType PreThisItemTargets =
                        StatusEffect.TargetType.Contained |
                        StatusEffect.TargetType.NearbyItems |
                        StatusEffect.TargetType.UseTarget |
                        StatusEffect.TargetType.LinkedEntities |
                        StatusEffect.TargetType.LinkedItemComponent |
                        StatusEffect.TargetType.ParentLinkedItemComponent;
                    bool noPreThisItems = (tt & PreThisItemTargets) == 0;
                    bool noOtherItemComps = noPreThisItems && (tt & StatusEffect.TargetType.Parent) == 0;
                    const StatusEffect.TargetType SafeCharHullOnlyTargets =
                        StatusEffect.TargetType.This |
                        StatusEffect.TargetType.Hull |
                        StatusEffect.TargetType.Character |
                        StatusEffect.TargetType.NearbyCharacters |
                        StatusEffect.TargetType.Limb |
                        StatusEffect.TargetType.AllLimbs;
                    bool onlyThisCharHull = (tt & ~SafeCharHullOnlyTargets) == 0;

                    List<CompiledCond>? preFails = null;
                    ISerializableEntity[]? allPropsArr = null;
                    int cCount = propConds!.Count;
                    for (int c = 0; c < cCount; c++)
                    {
                        PropertyConditional pc = propConds[c];
                        bool canPreFail = false;
                        if (pc.TargetContainer && noPreThisItems)
                        {
                            canPreFail = true;
                        }
                        else if (!pc.TargetContainer && !pc.TargetContainedItem &&
                                 !string.IsNullOrEmpty(pc.TargetItemComponent) && noOtherItemComps)
                        {
                            canPreFail = true;
                        }
                        else if (!pc.TargetContainer && !pc.TargetContainedItem &&
                                 string.IsNullOrEmpty(pc.TargetItemComponent) &&
                                 onlyThisCharHull &&
                                 pc.Type == PropertyConditional.ConditionType.PropertyValueOrAffliction &&
                                 pc.ComparisonOperator != PropertyConditional.ComparisonOperatorType.NotEquals &&
                                 (pc.AttributeName == IdCondition || pc.AttributeName == IdConditionPercentage))
                        {
                            EnsureNonItemConditionPropChecked();
                            if ((pc.AttributeName == IdCondition && !nonItemHasConditionProp) ||
                                (pc.AttributeName == IdConditionPercentage && !nonItemHasConditionPctProp))
                            {
                                canPreFail = true;
                            }
                        }

                        if (canPreFail)
                        {
                            allPropsArr ??= allProps.Count == 0 ? Array.Empty<ISerializableEntity>() : allProps.ToArray();
                            preFails ??= new List<CompiledCond>(2);
                            preFails.Add(CompileCondAgainstTargets(pc, item, allPropsArr));
                        }
                    }

                    if (preFails != null && preFails.Count > 0)
                    {
                        entry.ResolvedTargets = allPropsArr;
                        CompiledCond[] preArr = preFails.ToArray();
                        entry.Conds = preArr;
                        bool hasContainerTagPreFail = false;
                        for (int c = 0; c < preArr.Length; c++)
                        {
                            if (preArr[c].Kind == CompiledCondKind.TargetContainer && preArr[c].IsHasTag)
                            {
                                hasContainerTagPreFail = true;
                                break;
                            }
                        }
                        entry.PreFailBeforeInterval = hasContainerTagPreFail && !se.RandomizeInitialInterval;
                        entry.Mode = CompiledSeMode.PreFailThenFallback;
                    }
                }
            }

            built.Add(entry);
        }

        CompiledSeEntry[] arr = built.Count == 0 ? Array.Empty<CompiledSeEntry>() : built.ToArray();
        return new CompiledSeList(statusEffects, listVer, allPropsVer, arr);
    }

    private static CompiledSeList CompactDisabledOneShots(CompiledSeList oldList)
    {
        CompiledSeEntry[] oldEntries = oldList.Entries;
        int keep = 0;
        for (int i = 0; i < oldEntries.Length; i++)
        {
            ref CompiledSeEntry e = ref oldEntries[i];
            if (!e.MayHaveOverride && e.IsOneShot && !e.Effect.IsOverride && e.Effect.Disabled)
            {
                CompiledSeOneShotDrops++;
                continue;
            }
            keep++;
        }
        if (keep == oldEntries.Length) { return oldList; }
        CompiledSeEntry[] next = keep == 0 ? Array.Empty<CompiledSeEntry>() : new CompiledSeEntry[keep];
        int dst = 0;
        for (int i = 0; i < oldEntries.Length; i++)
        {
            ref CompiledSeEntry e = ref oldEntries[i];
            if (!e.MayHaveOverride && e.IsOneShot && !e.Effect.IsOverride && e.Effect.Disabled) { continue; }
            next[dst++] = e;
        }
        return new CompiledSeList(
            oldList.SourceList,
            oldList.SourceListVersion,
            oldList.AllPropsVersion,
            next);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EvalCompiledCond(Item item, ref CompiledCond cc, ISerializableEntity[]? resolvedTargets, bool isOr)
    {
        switch (cc.Kind)
        {
            case CompiledCondKind.AlwaysTrue:
                return true;
            case CompiledCondKind.AlwaysFalse:
                return false;
            case CompiledCondKind.ItemCondition:
                CondMatches++;
                return PropertyConditional.CompareFloat(ItemConditionField(item), cc.FloatVal, cc.Op);
            case CompiledCondKind.ItemConditionPct:
                CondMatches++;
                return PropertyConditional.CompareFloat(item.ConditionPercentage, cc.FloatVal, cc.Op);
            case CompiledCondKind.DirectFloat:
            {
                CondMatches++;
                float val;
                try
                {
                    CompiledFloatGets++;
                    val = cc.FloatGetter!(cc.TargetObj!);
                }
                catch (Exception e)
                {
                    BaroTurboPlugin.LogWarning("Error in SerializableProperty.GetValue: " + e.Message);
                    val = 0.0f;
                }
                return PropertyConditional.CompareFloat(val, cc.FloatVal, cc.Op);
            }
            case CompiledCondKind.DirectBool:
            {
                CondMatches++;
                bool bVal;
                try
                {
                    bVal = cc.BoolGetter!(cc.TargetObj!);
                }
                catch (Exception e)
                {
                    BaroTurboPlugin.LogWarning("Error in SerializableProperty.GetValue: " + e.Message);
                    bVal = false;
                }
                bool eq = bVal == cc.BoolVal;
                return cc.IsNotEquals ? !eq : eq;
            }
            case CompiledCondKind.ItemHasTag:
            {
                CondMatches++;
                Identifier[] tags = cc.Meta.Tags;
                if (cc.IsNotEquals)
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
            case CompiledCondKind.TargetContainer:
            {
                Inventory? parentInv = item.ParentInventory;
                if (parentInv == null) { return cc.IsNotEquals; }
                Entity? owner = parentInv.Owner;
                if (cc.TargetGrandParent && owner is Item ownerItem)
                {
                    owner = ownerItem.ParentInventory?.Owner;
                }
                if (owner is Item container)
                {
                    if (cc.IsHasTag)
                    {
                        CondMatches++;
                        return MatchesDirectFast(cc.Cond, cc.Meta, container);
                    }
                    string? cName = cc.TargetItemComponent;
                    if (cc.IsHasStatusTag && AnyStatusTagMissingGlobally(cc.Meta.Tags))
                    {
                        return EvalMissingContainerStatusTag(container, cc.IsNotEquals, cName);
                    }
                    List<ISerializableEntity> cProps = ItemAllPropertyObjects(container);
                    int pCount = cProps.Count;
                    for (int i = 0; i < pCount; i++)
                    {
                        ISerializableEntity t = cProps[i];
                        if (cName != null && (t is not ItemComponent ic || ic.Name != cName)) { continue; }
                        CondMatches++;
                        if (MatchesDirectFast(cc.Cond, cc.Meta, t)) { return true; }
                    }
                    return false;
                }
                if (owner is Character character)
                {
                    CondMatches++;
                    return MatchesDirectFast(cc.Cond, cc.Meta, character);
                }
                return !isOr;
            }
            case CompiledCondKind.TargetContained:
                CondMatches++;
                return MatchesContainedFast(cc.Cond, cc.Meta, item);
            case CompiledCondKind.DirectFallback:
                CondMatches++;
                return MatchesDirectFast(cc.Cond, cc.Meta, cc.TargetObj);
            case CompiledCondKind.MultiTargetFallback:
            {
                ISerializableEntity[] targets = cc.MultiTargets!;
                for (int i = 0; i < targets.Length; i++)
                {
                    CondMatches++;
                    if (MatchesDirectFast(cc.Cond, cc.Meta, targets[i])) { return true; }
                }
                return false;
            }
            default:
            {
                if (resolvedTargets == null) { return false; }
                string? cName = cc.TargetItemComponent;
                for (int i = 0; i < resolvedTargets.Length; i++)
                {
                    ISerializableEntity t = resolvedTargets[i];
                    if (cName != null && (t is not ItemComponent ic || ic.Name != cName)) { continue; }
                    CondMatches++;
                    if (MatchesDirectFast(cc.Cond, cc.Meta, t)) { return true; }
                }
                return false;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EvalMissingContainerStatusTag(Item container, bool isNotEquals, string? targetCompName)
    {
        CondMatches++;
        if (!isNotEquals) { return false; }
        List<ISerializableEntity> cProps = ItemAllPropertyObjects(container);
        if (targetCompName == null) { return cProps.Count > 0; }
        for (int i = 0; i < cProps.Count; i++)
        {
            if (cProps[i] is ItemComponent ic && ic.Name == targetCompName) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AnyCompiledCondFailed(Item item, CompiledCond[] conds, ISerializableEntity[]? resolvedTargets)
    {
        for (int c = 0; c < conds.Length; c++)
        {
            if (!EvalCompiledCond(item, ref conds[c], resolvedTargets, isOr: false))
            {
                return true;
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TickDownActiveIntervalTimer(
        StatusEffect se,
        Entity entity,
        float deltaTime,
        AccessTools.FieldRef<StatusEffect, Dictionary<Entity, float>?> getTimers)
    {
        Dictionary<Entity, float>? timers = getTimers(se);
        if (timers == null || timers.Count == 0) { return; }
        ref float timer = ref CollectionsMarshal.GetValueRefOrNullRef(timers, entity);
        if (Unsafe.IsNullRef(ref timer)) { return; }
        if (timer > 0.0f)
        {
            timer -= deltaTime;
            if (timer <= 0.0f)
            {
                timers.Remove(entity);
            }
        }
        else
        {
            timers.Remove(entity);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EvalCompiledConds(Item item, ref CompiledSeEntry entry)
    {
        CompiledCond[]? conds = entry.Conds;
        if (conds == null || conds.Length == 0) { return true; }
        ISerializableEntity[]? resolved = entry.ResolvedTargets;
        if ((resolved == null || resolved.Length == 0) && entry.AllReqMatchOnEmpty) { return true; }

        bool isOr = entry.IsOrCond;
        for (int i = 0; i < conds.Length; i++)
        {
            bool matched = EvalCompiledCond(item, ref conds[i], resolved, isOr);
            if (isOr ? matched : !matched) { return matched; }
        }
        return !isOr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryResetNonStackableDuration(StatusEffect se, List<ISerializableEntity> curTargets)
    {
        if (se.Duration <= 0.0f || se.Stackable) { return false; }
        List<DurationListElement> durationList = StatusEffect.DurationList;
        int durCount = durationList.Count;
        int curCount = curTargets.Count;
        for (int i = 0; i < durCount; i++)
        {
            DurationListElement d = durationList[i];
            if (!ReferenceEquals(d.Parent, se)) { continue; }
            List<ISerializableEntity> dTargets = d.Targets;
            if (dTargets.Count != curCount) { continue; }
            bool equal = true;
            for (int j = 0; j < curCount; j++)
            {
                if (!Equals(dTargets[j], curTargets[j]))
                {
                    equal = false;
                    break;
                }
            }
            if (equal)
            {
                d.Reset(Math.Max(d.Timer, se.Duration), userRef!(se));
                return true;
            }
        }
        return false;
    }

    private static void ExecuteCompiledSeList(
        Item item,
        ActionType type,
        ref CompiledSeList list,
        bool checkBroken,
        float deltaTime,
        Character? character,
        Limb? limb,
        Entity? useTarget,
        bool isNetworkEvent,
        Vector2? worldPosition)
    {
        CompiledSeEntry[] entries = list.Entries;
        int len = entries.Length;
        if (len == 0) { return; }

        bool broken = checkBroken && ItemConditionField(item) <= 0.0f;
        bool needsCompact = false;
        var timersRef = intervalTimersRef!;

        for (int i = 0; i < len; i++)
        {
            ref CompiledSeEntry entry = ref entries[i];
            StatusEffect se = entry.Effect;

            if (broken && !entry.AllowWhenBroken && type != ActionType.OnBroken)
            {
                continue;
            }

            if (entry.Mode == CompiledSeMode.ThisCompiledPureProp || entry.Mode == CompiledSeMode.ThisCompiledFull)
            {
                if (se.Disabled)
                {
                    if (entry.IsOneShot) { needsCompact = true; }
                    continue;
                }
#if CLIENT
                if (ShouldSkipServerOnlyOnClient(se, item))
                {
                    ServerOnlyClientSkips++;
                    continue;
                }
#endif
                if (entry.HasInterval && ShouldWaitForIntervalFast(se, item, deltaTime, timersRef))
                {
                    continue;
                }
                if (entry.OnlyInside && item.CurrentHull == null) { continue; }
                if (entry.OnlyOutside && item.CurrentHull != null) { continue; }

                if (entry.HasRequiredItems && !HasRequiredItemsDirect(se, item))
                {
                    continue;
                }

                if (entry.Conds != null && !EvalCompiledConds(item, ref entry))
                {
                    CompiledSeCondSkips++;
                    continue;
                }

                if (entry.Mode == CompiledSeMode.ThisCompiledPureProp && IsLuaStatusEffectApplyIdleForEntity(item))
                {
                    CompiledPropWrite[]? writes = entry.PropWrites;
                    if (writes != null)
                    {
                        for (int w = 0; w < writes.Length; w++)
                        {
                            ref CompiledPropWrite pw = ref writes[w];
                            if (pw.Target is Entity targetEntity && targetEntity.Removed) { continue; }
                            ApplyCompiledPropSetter(se, pw.Target, pw.Property, pw.Setter, pw.ValKind, pw.FloatVal, pw.BoolVal, pw.RawValue, deltaTime);
                        }
                    }
                    FinishPurePropertyApply(se, item);
                    if (entry.IsOneShot) { needsCompact = true; }
                    continue;
                }

                ISerializableEntity[] resolved = entry.ResolvedTargets!;
                List<ISerializableEntity> curTargets = currentTargetsRef!(se);
                curTargets.Clear();
                for (int t = 0; t < resolved.Length; t++)
                {
                    curTargets.Add(resolved[t]);
                }

                if (TryResetNonStackableDuration(se, curTargets)) { continue; }

                if (canDirectApplyPureProperty && entry.IsPureProperty && IsLuaStatusEffectApplyIdleForEntity(item))
                {
                    ApplyPurePropertyDirect(se, deltaTime, item, curTargets);
                    if (entry.IsOneShot) { needsCompact = true; }
                    continue;
                }

                callApplyProtected!(se, deltaTime, item, curTargets, worldPosition);
                if (entry.IsOneShot && se.Disabled) { needsCompact = true; }
                continue;
            }

            if (entry.Mode == CompiledSeMode.PreFailThenFallback)
            {
                if (se.Disabled)
                {
                    if (entry.IsOneShot) { needsCompact = true; }
                    continue;
                }
#if CLIENT
                if (ShouldSkipServerOnlyOnClient(se, item))
                {
                    ServerOnlyClientSkips++;
                    continue;
                }
#endif
                CompiledCond[] preConds = entry.Conds!;
                if (entry.PreFailBeforeInterval && AnyCompiledCondFailed(item, preConds, entry.ResolvedTargets))
                {
                    if (entry.HasInterval)
                    {
                        TickDownActiveIntervalTimer(se, item, deltaTime, timersRef);
                    }
                    CompiledSeCondSkips++;
                    continue;
                }

                if (entry.HasInterval && ShouldWaitForIntervalFast(se, item, deltaTime, timersRef))
                {
                    continue;
                }

                if (!entry.PreFailBeforeInterval && AnyCompiledCondFailed(item, preConds, entry.ResolvedTargets))
                {
                    CompiledSeCondSkips++;
                    continue;
                }

                ComponentSleepAndMotionSensorOpt.ApplyItemStatusEffectResolvedFast(
                    item, se, se, type, deltaTime, character, limb, useTarget, isNetworkEvent, checkCondition: false, worldPosition, intervalAlreadyChecked: true);
                if (entry.IsOneShot && se.Disabled) { needsCompact = true; }
                continue;
            }

            StatusEffect activeEffect = entry.MayHaveOverride
                ? ComponentSleepAndMotionSensorOpt.GetActiveStatusEffectFast(item, se)
                : se;
            if (checkBroken && broken && !activeEffect.AllowWhenBroken && activeEffect.Type != ActionType.OnBroken)
            {
                continue;
            }
            ComponentSleepAndMotionSensorOpt.ApplyItemStatusEffectResolvedFast(
                item, se, activeEffect, type, deltaTime, character, limb, useTarget, isNetworkEvent, checkCondition: false, worldPosition, intervalAlreadyChecked: false);
            if (entry.IsOneShot && !entry.MayHaveOverride && se.Disabled) { needsCompact = true; }
        }

        if (needsCompact)
        {
            list = CompactDisabledOneShots(list);
        }
    }

    internal static bool TryApplyItemStatusEffectsCompiled(
        Item item,
        ActionType type,
        List<StatusEffect> statusEffects,
        float deltaTime,
        Character? character,
        Limb? limb,
        Entity? useTarget,
        bool isNetworkEvent,
        Vector2? worldPosition)
    {
        if (!canUseCompiledSe) { return false; }
        if (type is not (ActionType.Always or ActionType.OnContained or ActionType.OnNotContained or ActionType.InWater or ActionType.NotInWater))
        {
            return false;
        }

        ItemSePlan plan = GetOrCreateItemSePlan(item);
        int allPropsVer = PropObjListVersion(ItemAllPropertyObjects(item));

        ref CompiledSeList? slot = ref GetItemSeSlotRef(plan, type);

        if (!IsCompiledSeListValid(slot, statusEffects, allPropsVer))
        {
            slot = BuildCompiledSeList(item, type, statusEffects);
        }

        CompiledSeList compiled = slot!;
        ExecuteCompiledSeList(item, type, ref compiled, checkBroken: false, deltaTime, character, limb, useTarget, isNetworkEvent, worldPosition);
        if (!ReferenceEquals(compiled, slot))
        {
            slot = compiled;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref CompiledSeList? GetItemSeSlotRef(ItemSePlan plan, ActionType type)
    {
        switch (type)
        {
            case ActionType.Always: return ref plan.Always;
            case ActionType.OnContained: return ref plan.OnContained;
            case ActionType.OnNotContained: return ref plan.OnNotContained;
            case ActionType.InWater: return ref plan.InWater;
            default: return ref plan.NotInWater;
        }
    }

    internal static bool TryApplyCompStatusEffectsCompiled(
        ItemComponent comp,
        Item item,
        ActionType type,
        List<StatusEffect> statusEffects,
        float deltaTime,
        Character? character,
        Limb? targetLimb,
        Entity? useTarget,
        Vector2? worldPosition)
    {
        if (!canUseCompiledSe) { return false; }
        if (type != ActionType.OnActive && type != ActionType.OnWearing && type != ActionType.OnUse)
        {
            return false;
        }

        ItemSePlan plan = GetOrCreateItemSePlan(item);
        CompSeSlot[]? slots = plan.CompSlots;
        int slotIdx = -1;
        if (slots != null)
        {
            int sc = plan.CompSlotCount;
            for (int i = 0; i < sc; i++)
            {
                if (ReferenceEquals(slots[i].Comp, comp))
                {
                    slotIdx = i;
                    break;
                }
            }
        }
        if (slotIdx < 0)
        {
            int sc = plan.CompSlotCount;
            if (slots == null)
            {
                slots = new CompSeSlot[2];
                plan.CompSlots = slots;
            }
            else if (sc >= slots.Length)
            {
                Array.Resize(ref slots, slots.Length * 2);
                plan.CompSlots = slots;
            }
            slots[sc] = new CompSeSlot { Comp = comp };
            slotIdx = sc;
            plan.CompSlotCount = sc + 1;
        }

        ref CompSeSlot compSlot = ref slots![slotIdx];
        ref CompiledSeList? listSlot = ref compSlot.OnActive;
        if (type == ActionType.OnWearing)
        {
            listSlot = ref compSlot.OnWearing;
        }
        else if (type != ActionType.OnActive)
        {
            listSlot = ref compSlot.OnUse;
        }

        int allPropsVer = PropObjListVersion(ItemAllPropertyObjects(item));
        if (!IsCompiledSeListValid(listSlot, statusEffects, allPropsVer))
        {
            listSlot = BuildCompiledSeList(item, type, statusEffects);
        }

        CompiledSeList compiled = listSlot!;
        ExecuteCompiledSeList(item, type, ref compiled, checkBroken: true, deltaTime, character, targetLimb, useTarget, isNetworkEvent: false, worldPosition);
        if (!ReferenceEquals(compiled, listSlot))
        {
            listSlot = compiled;
        }
        return true;
    }

#if CLIENT
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ShouldSkipServerOnlyOnClient(StatusEffect se, Entity? entity = null)
    {
        if (GameMain.NetworkMember is not { IsClient: true }) { return false; }
        if (!canSkipServerOnlyOnClient) { return false; }
        if (!IsLuaStatusEffectApplyIdleForEntity(entity)) { return false; }
        return IsServerOnlyOnClient(se);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsServerOnlyOnClient(StatusEffect se)
    {
        var cache = serverOnlyClientCache;
        if (cache == null) { return false; }
        if (cache.TryGetValue(se, out StrongBox<bool>? cached))
        {
            return cached.Value;
        }
        bool res = ComputeIsServerOnlyOnClient(se);
        cache.AddOrUpdate(se, res ? BoxTrue : BoxFalse);
        return res;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ComputeIsServerOnlyOnClient(StatusEffect se)
    {
        if (!HasNoCommonSideEffects(se, allowTimerDelayedEffect: true)) { return false; }
        if (GetFilteredPropertyEffects(se).Entries.Length > 0) { return false; }
        if (SeOneShot(se)) { return false; }
        if (SeRemoveCharacter(se) && !SeContainerForItemsOnCharRemoval(se).IsEmpty) { return false; }
        if (SePlaySoundOnReqFailure(se)) { return false; }
        return true;
    }
#endif

    private static Func<StatusEffect, object?> BuildGetTargetIdentifiers(MethodInfo targetIdsGetter)
    {
        var dm = new DynamicMethod(
            "BaroTurbo_GetTargetIdentifiers",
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

    private static Action<StatusEffect, float, Entity, IReadOnlyList<ISerializableEntity>, Vector2?> BuildCallApplyProtected(MethodInfo mApplyProtected)
    {
        var dm = new DynamicMethod(
            "BaroTurbo_CallStatusEffectApplyProtected",
            typeof(void),
            new[] { typeof(StatusEffect), typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) },
            typeof(StatusEffect),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Call, mApplyProtected);
        il.Emit(OpCodes.Ret);
        return (Action<StatusEffect, float, Entity, IReadOnlyList<ISerializableEntity>, Vector2?>)dm.CreateDelegate(
            typeof(Action<StatusEffect, float, Entity, IReadOnlyList<ISerializableEntity>, Vector2?>));
    }

    private static Func<Item, int>? BuildGetOwnInventoriesCount(FieldInfo ownInvField)
    {
        Type immArrType = ownInvField.FieldType;
        MethodInfo? immGetIsDefault = AccessTools.PropertyGetter(immArrType, "IsDefault");
        MethodInfo? immGetLength = AccessTools.PropertyGetter(immArrType, "Length");
        if (immGetIsDefault == null || immGetLength == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_GetOwnInventoriesCount",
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
        il.Emit(OpCodes.Call, immGetIsDefault);
        il.Emit(OpCodes.Brtrue, lblZero);

        il.Emit(OpCodes.Ldloca, locArr);
        il.Emit(OpCodes.Call, immGetLength);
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
            "BaroTurbo_GetOwnInventoryAt",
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

    private static Func<CharacterInfo.HeadPreset, Identifier, bool>? BuildHeadPresetTagSetContains()
    {
        PropertyInfo? tagSetProp = AccessTools.Property(typeof(CharacterInfo.HeadPreset), nameof(CharacterInfo.HeadPreset.TagSet));
        MethodInfo? tagSetGetter = tagSetProp?.GetGetMethod(nonPublic: true);
        if (tagSetProp == null || tagSetGetter == null) { return null; }

        MethodInfo? containsMethod = AccessTools.Method(tagSetProp.PropertyType, "Contains", new[] { typeof(Identifier) });
        if (containsMethod == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_HeadPresetTagSetContains",
            typeof(bool),
            new[] { typeof(CharacterInfo.HeadPreset), typeof(Identifier) },
            typeof(CharacterInfo.HeadPreset),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        Label lblFalse = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, tagSetGetter);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse, lblFalse);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, containsMethod);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<CharacterInfo.HeadPreset, Identifier, bool>)dm.CreateDelegate(typeof(Func<CharacterInfo.HeadPreset, Identifier, bool>));
    }

    private static Func<ISerializableEntity, Identifier, bool>? BuildDelayListHasStatusTag()
    {
        Type? delayedEffectType = AccessTools.TypeByName("Barotrauma.DelayedEffect");
        if (delayedEffectType == null) { return null; }

        FieldInfo? delayListField = AccessTools.Field(delayedEffectType, "DelayList");
        if (delayListField == null) { return null; }

        Type listType = delayListField.FieldType;
        Type elemType = listType.GetGenericArguments()[0];
        FieldInfo? targetsField = AccessTools.Field(elemType, "Targets");
        FieldInfo? parentField = AccessTools.Field(elemType, "Parent");
        MethodInfo? listGetCount = AccessTools.PropertyGetter(listType, "Count");
        MethodInfo? listGetItem = AccessTools.Method(listType, "get_Item", new[] { typeof(int) });
        MethodInfo? targetsContains = AccessTools.Method(typeof(List<ISerializableEntity>), nameof(List<ISerializableEntity>.Contains), new[] { typeof(ISerializableEntity) });
        MethodInfo? seHasTag = AccessTools.Method(typeof(StatusEffect), nameof(StatusEffect.HasTag), new[] { typeof(Identifier) });

        if (targetsField == null || parentField == null || listGetCount == null ||
            listGetItem == null || targetsContains == null || seHasTag == null)
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_DelayListHasStatusTag",
            typeof(bool),
            new[] { typeof(ISerializableEntity), typeof(Identifier) },
            delayedEffectType,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        LocalBuilder locList = il.DeclareLocal(listType);
        LocalBuilder locCount = il.DeclareLocal(typeof(int));
        LocalBuilder locIdx = il.DeclareLocal(typeof(int));
        LocalBuilder locElem = il.DeclareLocal(elemType);

        Label lblLoopBody = il.DefineLabel();
        Label lblLoopCheck = il.DefineLabel();
        Label lblNext = il.DefineLabel();

        il.Emit(OpCodes.Ldsfld, delayListField);
        il.Emit(OpCodes.Stloc, locList);

        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Callvirt, listGetCount);
        il.Emit(OpCodes.Stloc, locCount);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, locIdx);
        il.Emit(OpCodes.Br, lblLoopCheck);

        il.MarkLabel(lblLoopBody);
        il.Emit(OpCodes.Ldloc, locList);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Callvirt, listGetItem);
        il.Emit(OpCodes.Stloc, locElem);

        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Ldfld, parentField);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, seHasTag);
        il.Emit(OpCodes.Brfalse, lblNext);

        il.Emit(OpCodes.Ldloc, locElem);
        il.Emit(OpCodes.Ldfld, targetsField);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, targetsContains);
        il.Emit(OpCodes.Brfalse, lblNext);

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNext);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locIdx);

        il.MarkLabel(lblLoopCheck);
        il.Emit(OpCodes.Ldloc, locIdx);
        il.Emit(OpCodes.Ldloc, locCount);
        il.Emit(OpCodes.Blt, lblLoopBody);

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<ISerializableEntity, Identifier, bool>)dm.CreateDelegate(typeof(Func<ISerializableEntity, Identifier, bool>));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TargetIdCache GetOrCreateTargetIdCache(object rawIds)
    {
        var table = targetIdCache!;
        if (table.TryGetValue(rawIds, out TargetIdCache? cache))
        {
            return cache;
        }
        return CreateAndStoreTargetIdCache(table, rawIds);
    }

    private static TargetIdCache CreateAndStoreTargetIdCache(ConditionalWeakTable<object, TargetIdCache> table, object rawIds)
    {
        var col = (IReadOnlyCollection<Identifier>)rawIds;
        int count = col.Count;
        Identifier[] arr = count == 0 ? Array.Empty<Identifier>() : new Identifier[count];
        int idx = 0;
        foreach (Identifier id in col)
        {
            if (idx < arr.Length)
            {
                arr[idx++] = id;
            }
        }
        var contains = targetIdSetContains!;
        bool isSinglePowered = arr.Length == 1 && (arr[0] == IdPowered || arr[0] == IdJunctionBox || arr[0] == IdRelayComponent);
        var created = new TargetIdCache(
            rawIds,
            arr,
            hasItem: contains(rawIds, IdItem),
            hasItemComponent: contains(rawIds, IdItemComponent),
            hasCharacter: contains(rawIds, IdCharacter),
            hasMonster: contains(rawIds, IdMonster),
            hasStructure: contains(rawIds, IdStructure),
            isSinglePoweredTarget: isSinglePowered);
        table.AddOrUpdate(rawIds, created);
        return created;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ContainsIdentifier(TargetIdCache cache, Identifier id)
    {
        Identifier[] ids = cache.Identifiers;
        if (ids.Length <= 8)
        {
            for (int i = 0; i < ids.Length; i++)
            {
                if (ids[i] == id) { return true; }
            }
            return false;
        }
        return targetIdSetContains!(cache.RawSet, id);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ContainsString(TargetIdCache cache, string? str)
    {
        Identifier[] ids = cache.Identifiers;
        for (int i = 0; i < ids.Length; i++)
        {
            if (ids[i] == str) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ItemMatchesTargetIds(Item item, TargetIdCache cache)
    {
        Identifier prefabId = item.Prefab.Identifier;
        Identifier[] ids = cache.Identifiers;
        if (ids.Length <= 8)
        {
            for (int i = 0; i < ids.Length; i++)
            {
                Identifier id = ids[i];
                if (id == prefabId || item.HasTag(id)) { return true; }
            }
            return false;
        }

        if (targetIdSetContains!(cache.RawSet, prefabId)) { return true; }
        for (int i = 0; i < ids.Length; i++)
        {
            if (item.HasTag(ids[i])) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidTargetItemFast(StatusEffect se, Item item, TargetIdCache? cache)
    {
        if (se.OnlyInside && item.CurrentHull == null) { return false; }
        if (se.OnlyOutside && item.CurrentHull != null) { return false; }
        if (cache == null) { return true; }
        if (cache.HasItem) { return true; }
        return ItemMatchesTargetIds(item, cache);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidTargetItemComponentFast(StatusEffect se, ItemComponent itemComponent, TargetIdCache? cache)
    {
        Item item = itemComponent.Item;
        if (se.OnlyInside && item.CurrentHull == null) { return false; }
        if (se.OnlyOutside && item.CurrentHull != null) { return false; }
        Identifier targetComp = se.TargetItemComponent;
        if (!targetComp.IsEmpty)
        {
            bool isMatchingComponent = !itemComponent.Identifier.IsEmpty
                ? targetComp == itemComponent.Identifier
                : targetComp == itemComponent.Name;
            if (!isMatchingComponent) { return false; }
        }
        if (cache == null) { return true; }
        if (cache.HasItemComponent) { return true; }
        return ItemMatchesTargetIds(item, cache);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidTargetCharacterFast(StatusEffect se, Character character, TargetIdCache? cache)
    {
        if (se.OnlyInside && character.CurrentHull == null) { return false; }
        if (se.OnlyOutside && character.CurrentHull != null) { return false; }
        if (cache == null) { return true; }
        if (cache.HasCharacter) { return true; }
        if (cache.HasMonster)
        {
            return !character.IsHuman && character.Group != CharacterPrefab.HumanSpeciesName;
        }
        return ContainsIdentifier(cache, character.SpeciesName);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidTargetEntityFast(StatusEffect se, ISerializableEntity entity, TargetIdCache? cache)
    {
        if (entity is Item item)
        {
            return IsValidTargetItemFast(se, item, cache);
        }
        if (entity is ItemComponent itemComponent)
        {
            return IsValidTargetItemComponentFast(se, itemComponent, cache);
        }
        if (entity is Structure structure)
        {
            if (cache == null) { return true; }
            if (cache.HasStructure) { return true; }
            if (ContainsIdentifier(cache, structure.Prefab.Identifier)) { return true; }
            return ContainsString(cache, entity.Name);
        }
        if (entity is Character character)
        {
            return IsValidTargetCharacterFast(se, character, cache);
        }
        if (cache == null) { return true; }
        return ContainsString(cache, entity.Name);
    }

    private static bool Pre_IsValidTarget_Entity(StatusEffect __instance, ISerializableEntity entity, ref bool __result)
    {
        var getRawIds = getTargetIdentifiers;
        if (getRawIds == null || targetIdCache == null) { return true; }

        ValidTargetChecks++;
        object? rawIds = getRawIds(__instance);
        TargetIdCache? cache = rawIds != null ? GetOrCreateTargetIdCache(rawIds) : null;
        __result = IsValidTargetEntityFast(__instance, entity, cache);
        return false;
    }

    private static bool Pre_IsValidTarget_Item(StatusEffect __instance, Item item, ref bool __result)
    {
        var getRawIds = getTargetIdentifiers;
        if (getRawIds == null || targetIdCache == null) { return true; }

        ValidTargetChecks++;
        object? rawIds = getRawIds(__instance);
        TargetIdCache? cache = rawIds != null ? GetOrCreateTargetIdCache(rawIds) : null;
        __result = IsValidTargetItemFast(__instance, item, cache);
        return false;
    }

    private static bool Pre_IsValidTarget_ItemComponent(StatusEffect __instance, ItemComponent itemComponent, ref bool __result)
    {
        var getRawIds = getTargetIdentifiers;
        if (getRawIds == null || targetIdCache == null) { return true; }

        ValidTargetChecks++;
        object? rawIds = getRawIds(__instance);
        TargetIdCache? cache = rawIds != null ? GetOrCreateTargetIdCache(rawIds) : null;
        __result = IsValidTargetItemComponentFast(__instance, itemComponent, cache);
        return false;
    }

    private static bool Pre_IsValidTarget_Character(StatusEffect __instance, Character character, ref bool __result)
    {
        var getRawIds = getTargetIdentifiers;
        if (getRawIds == null || targetIdCache == null) { return true; }

        ValidTargetChecks++;
        object? rawIds = getRawIds(__instance);
        TargetIdCache? cache = rawIds != null ? GetOrCreateTargetIdCache(rawIds) : null;
        __result = IsValidTargetCharacterFast(__instance, character, cache);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ShouldWaitForIntervalFast(
        StatusEffect se,
        Entity? entity,
        float deltaTime,
        AccessTools.FieldRef<StatusEffect, Dictionary<Entity, float>?> getTimers)
    {
        if (entity == null || se.Interval <= 0.0f) { return false; }

        IntervalChecks++;
        ref Dictionary<Entity, float>? timers = ref getTimers(se);
        if (timers != null)
        {
            ref float timer = ref CollectionsMarshal.GetValueRefOrNullRef(timers, entity);
            if (!Unsafe.IsNullRef(ref timer))
            {
                timer -= deltaTime;
                if (timer > 0.0f) { return true; }
                if (timers.Count == 1 && !entity.Removed) { return false; }
            }

            if (timers.Count > 0 && (++intervalPruneCounter & 63) == 0)
            {
                PruneRemovedIntervalTimers(timers);
            }
            return false;
        }
        else if (se.RandomizeInitialInterval)
        {
            timers = new Dictionary<Entity, float>();
            MTRandom rand = new MTRandom(entity.ID);
            timers[entity] = (float)(rand.NextDouble() * se.Interval);
            return true;
        }
        return false;
    }

    private static void PruneRemovedIntervalTimers(Dictionary<Entity, float> timers)
    {
        intervalPruneScratch.Clear();
        foreach (Entity e in timers.Keys)
        {
            if (e.Removed)
            {
                intervalPruneScratch.Add(e);
            }
        }
        int count = intervalPruneScratch.Count;
        if (count > 0)
        {
            for (int i = 0; i < count; i++)
            {
                timers.Remove(intervalPruneScratch[i]);
            }
            intervalPruneScratch.Clear();
        }
    }

    private static bool Pre_ShouldWaitForInterval(StatusEffect __instance, Entity entity, float deltaTime, ref bool __result)
    {
        var getTimers = intervalTimersRef;
        if (getTimers == null) { return true; }

        __result = ShouldWaitForIntervalFast(__instance, entity, deltaTime, getTimers);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ShouldWaitForIntervalDirect(StatusEffect se, Entity? entity, float deltaTime)
    {
        if (canDirectShouldWait)
        {
            return ShouldWaitForIntervalFast(se, entity, deltaTime, intervalTimersRef!);
        }
        return se.ShouldWaitForInterval(entity, deltaTime);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TrySkipWaitingInterval(StatusEffect se, Entity entity, float deltaTime)
    {
        if (!canDirectApplyTargets || !canDirectShouldWait || se.Interval <= 0.0f || se.GetType() != typeof(StatusEffect))
        {
            return false;
        }
        Dictionary<Entity, float>? timers = intervalTimersRef!(se);
        if (timers != null)
        {
            ref float timer = ref CollectionsMarshal.GetValueRefOrNullRef(timers, entity);
            if (!Unsafe.IsNullRef(ref timer) && timer > deltaTime)
            {
                timer -= deltaTime;
                IntervalChecks++;
                return true;
            }
        }
        return false;
    }

    private static void Post_Item_TagsMutated()
    {
        itemTagEpoch++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector2 GetItemWorldPositionFast(Item item)
    {
        PhysicsBody? body = item.body;
        Vector2 pos;
        if (body != null)
        {
            pos = body.Position;
        }
        else
        {
            Rectangle r = MapEntityRect(item);
            pos = new Vector2(r.X + r.Width * 0.5f, r.Y - r.Height * 0.5f);
        }
        Submarine? sub = item.Submarine;
        if (sub != null)
        {
            Vector2 subPos = sub.Position;
            pos.X += subPos.X;
            pos.Y += subPos.Y;
        }
        return pos;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendAllPropertyObjects(List<ISerializableEntity> targets, Item item)
    {
        List<ISerializableEntity> props = ItemAllPropertyObjects(item);
        int pCount = props.Count;
        for (int p = 0; p < pCount; p++)
        {
            targets.Add(props[p]);
        }
    }

    private static Item[] GetMatchingNearbyItems(TargetIdCache cache)
    {
        List<Item> itemList = Item.ItemList;
        int curListVer = ItemListVersion(itemList);
        int curTagEpoch = itemTagEpoch;
        if (nearbyItemsIndexListVer != curListVer || nearbyItemsIndexTagEpoch != curTagEpoch)
        {
            nearbyItemsById.Clear();
            nearbyItemsMultiBuckets.Clear();
            nearbyItemsIndexListVer = curListVer;
            nearbyItemsIndexTagEpoch = curTagEpoch;
        }

        Identifier[] ids = cache.Identifiers;
        if (ids.Length == 0) { return Array.Empty<Item>(); }

        if (ids.Length == 1)
        {
            Identifier id = ids[0];
            if (nearbyItemsById.TryGetValue(id, out Item[]? cached))
            {
                return cached;
            }
            nearbyItemsScratch.Clear();
            ReadOnlySpan<Item> span = CollectionsMarshal.AsSpan(itemList);
            for (int i = 0; i < span.Length; i++)
            {
                Item item = span[i];
                if (item.Prefab.Identifier == id || item.HasTag(id))
                {
                    nearbyItemsScratch.Add(item);
                }
            }
            Item[] built = nearbyItemsScratch.Count == 0 ? Array.Empty<Item>() : nearbyItemsScratch.ToArray();
            nearbyItemsScratch.Clear();
            nearbyItemsById[id] = built;
            return built;
        }

        int bucketCount = nearbyItemsMultiBuckets.Count;
        for (int b = 0; b < bucketCount; b++)
        {
            Identifier[] bIds = nearbyItemsMultiBuckets[b].Ids;
            if (bIds.Length != ids.Length) { continue; }
            bool eq = true;
            for (int k = 0; k < ids.Length; k++)
            {
                if (bIds[k] != ids[k]) { eq = false; break; }
            }
            if (eq)
            {
                return nearbyItemsMultiBuckets[b].Matches;
            }
        }

        nearbyItemsScratch.Clear();
        ReadOnlySpan<Item> allSpan = CollectionsMarshal.AsSpan(itemList);
        for (int i = 0; i < allSpan.Length; i++)
        {
            Item item = allSpan[i];
            if (ItemMatchesTargetIds(item, cache))
            {
                nearbyItemsScratch.Add(item);
            }
        }
        Item[] multiBuilt = nearbyItemsScratch.Count == 0 ? Array.Empty<Item>() : nearbyItemsScratch.ToArray();
        nearbyItemsScratch.Clear();
        nearbyItemsMultiBuckets.Add(new MultiIdBucket { Ids = ids, Matches = multiBuilt });
        return multiBuilt;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void AddNearbyTargetsDirect(StatusEffect se, Vector2 worldPosition, List<ISerializableEntity> targets)
    {
        if (canDirectAddNearbyTargets)
        {
            AddNearbyTargetsFast(se, worldPosition, targets);
            return;
        }
        se.AddNearbyTargets(worldPosition, targets);
    }

    private static bool Pre_StatusEffect_AddNearbyTargets(StatusEffect __instance, Vector2 worldPosition, List<ISerializableEntity> targets)
    {
        if (!canFastAddNearbyTargets) { return true; }
        AddNearbyTargetsFast(__instance, worldPosition, targets);
        return false;
    }

    private static void AddNearbyTargetsFast(StatusEffect se, Vector2 worldPosition, List<ISerializableEntity> targets)
    {
        float range = se.Range;
        if (range <= 0.0f) { return; }
        float rangeSq = range * range;

        bool onlySameHull = se.OnlySameHull;
        Hull? thisHull = onlySameHull ? Hull.FindHull(worldPosition) : null;
        bool onlyInside = se.OnlyInside;
        bool onlyOutside = se.OnlyOutside;

        object? rawIds = getTargetIdentifiers!(se);
        TargetIdCache? cache = rawIds != null ? GetOrCreateTargetIdCache(rawIds) : null;

        if (se.HasTargetType(StatusEffect.TargetType.NearbyCharacters))
        {
            ReadOnlySpan<Character> chars = CollectionsMarshal.AsSpan(Character.CharacterList);
            for (int i = 0; i < chars.Length; i++)
            {
                Character c = chars[i];
                if (!c.Enabled || c.Removed) { continue; }
                if (onlySameHull && !ReferenceEquals(c.CurrentHull, thisHull)) { continue; }
                if (!IsValidTargetCharacterFast(se, c, cache)) { continue; }
                Vector2 cPos = c.WorldPosition;
                float xDiff = Math.Abs(cPos.X - worldPosition.X);
                if (xDiff > range) { continue; }
                float yDiff = Math.Abs(cPos.Y - worldPosition.Y);
                if (yDiff > range) { continue; }
                if (xDiff * xDiff + yDiff * yDiff < rangeSq)
                {
                    targets.Add(c);
                }
            }
        }

        if (!se.HasTargetType(StatusEffect.TargetType.NearbyItems)) { return; }

        if (cache != null && cache.IsSinglePoweredTarget && poweredDeviceList != null)
        {
            ReadOnlySpan<Powered> poweredSpan = CollectionsMarshal.AsSpan(poweredDeviceList);
            for (int i = 0; i < poweredSpan.Length; i++)
            {
                Powered powered = poweredSpan[i];
                Item item = powered.Item;
                if (item.Removed) { continue; }
                Hull? itemHull = item.CurrentHull;
                if (onlySameHull && !ReferenceEquals(itemHull, thisHull)) { continue; }
                if (onlyInside && itemHull == null) { continue; }
                if (onlyOutside && itemHull != null) { continue; }
                Vector2 pos = GetItemWorldPositionFast(item);
                float xDiff = Math.Abs(pos.X - worldPosition.X);
                if (xDiff > range) { continue; }
                float yDiff = Math.Abs(pos.Y - worldPosition.Y);
                if (yDiff > range) { continue; }
                if (xDiff * xDiff + yDiff * yDiff >= rangeSq) { continue; }
                if (!ItemMatchesTargetIds(item, cache)) { continue; }
                if (targets.Contains(powered)) { continue; }
                AppendAllPropertyObjects(targets, item);
            }
            return;
        }

        if (cache != null && !cache.HasItem && itemTagEpochTracked)
        {
            Item[] candidates = GetMatchingNearbyItems(cache);
            for (int i = 0; i < candidates.Length; i++)
            {
                Item item = candidates[i];
                if (item.Removed) { continue; }
                Hull? itemHull = item.CurrentHull;
                if (onlySameHull && !ReferenceEquals(itemHull, thisHull)) { continue; }
                if (onlyInside && itemHull == null) { continue; }
                if (onlyOutside && itemHull != null) { continue; }
                Vector2 pos = GetItemWorldPositionFast(item);
                float xDiff = Math.Abs(pos.X - worldPosition.X);
                if (xDiff > range) { continue; }
                float yDiff = Math.Abs(pos.Y - worldPosition.Y);
                if (yDiff > range) { continue; }
                if (xDiff * xDiff + yDiff * yDiff < rangeSq)
                {
                    AppendAllPropertyObjects(targets, item);
                }
            }
            return;
        }

        ReadOnlySpan<Item> items = CollectionsMarshal.AsSpan(Item.ItemList);
        bool filterByIds = cache != null && !cache.HasItem;
        for (int i = 0; i < items.Length; i++)
        {
            Item item = items[i];
            if (item.Removed) { continue; }
            Hull? itemHull = item.CurrentHull;
            if (onlySameHull && !ReferenceEquals(itemHull, thisHull)) { continue; }
            if (onlyInside && itemHull == null) { continue; }
            if (onlyOutside && itemHull != null) { continue; }
            Vector2 pos = GetItemWorldPositionFast(item);
            float xDiff = Math.Abs(pos.X - worldPosition.X);
            if (xDiff > range) { continue; }
            float yDiff = Math.Abs(pos.Y - worldPosition.Y);
            if (yDiff > range) { continue; }
            if (xDiff * xDiff + yDiff * yDiff >= rangeSq) { continue; }
            if (filterByIds && !ItemMatchesTargetIds(item, cache!)) { continue; }
            AppendAllPropertyObjects(targets, item);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ApplyTargetsDirect(
        StatusEffect se,
        ActionType type,
        float deltaTime,
        Entity entity,
        IReadOnlyList<ISerializableEntity> targets,
        Vector2? worldPosition,
        bool intervalAlreadyChecked = false,
        bool serverOnlyChecked = false)
    {
        if (!canDirectApplyTargets || se.GetType() != typeof(StatusEffect))
        {
            se.Apply(type, deltaTime, entity, targets, worldPosition);
            return;
        }
        ApplyTargetsCore(se, type, deltaTime, entity, targets, worldPosition, intervalAlreadyChecked, serverOnlyChecked);
    }

    private static bool Pre_StatusEffect_Apply_Targets(
        StatusEffect __instance,
        ActionType type,
        float deltaTime,
        Entity entity,
        IReadOnlyList<ISerializableEntity> targets,
        Vector2? worldPosition)
    {
        if (!applyTargetsReady || targetIdCache == null)
        {
            return true;
        }
        ApplyTargetsCore(__instance, type, deltaTime, entity, targets, worldPosition, intervalAlreadyChecked: false, serverOnlyChecked: false);
        return false;
    }

    private static void ApplyTargetsCore(
        StatusEffect se,
        ActionType type,
        float deltaTime,
        Entity entity,
        IReadOnlyList<ISerializableEntity> targets,
        Vector2? worldPosition,
        bool intervalAlreadyChecked,
        bool serverOnlyChecked)
    {
        ApplyFastCalls++;

        if (se.Disabled) { return; }
        if (se.Type != type) { return; }
#if CLIENT
        if (!serverOnlyChecked && ShouldSkipServerOnlyOnClient(se, entity))
        {
            ServerOnlyClientSkips++;
            return;
        }
#endif
        if (!intervalAlreadyChecked && ShouldWaitForIntervalFast(se, entity, deltaTime, intervalTimersRef!)) { return; }

        List<ISerializableEntity> curTargets = currentTargetsRef!(se);
        curTargets.Clear();

        object? rawIds = getTargetIdentifiers!(se);
        bool unrestricted = rawIds == null && !se.OnlyInside && !se.OnlyOutside && se.TargetItemComponent.IsEmpty;

        if (unrestricted)
        {
            if (targets is List<ISerializableEntity> targetList)
            {
                if (targetList.Count > 0)
                {
                    curTargets.AddRange(targetList);
                }
            }
            else
            {
                int targetCount = targets.Count;
                for (int i = 0; i < targetCount; i++)
                {
                    curTargets.Add(targets[i]);
                }
            }
        }
        else
        {
            TargetIdCache? cache = rawIds != null ? GetOrCreateTargetIdCache(rawIds) : null;
            if (targets is List<ISerializableEntity> targetList)
            {
                int targetCount = targetList.Count;
                for (int i = 0; i < targetCount; i++)
                {
                    ISerializableEntity target = targetList[i];
                    if (IsValidTargetEntityFast(se, target, cache))
                    {
                        curTargets.Add(target);
                    }
                }
            }
            else
            {
                int targetCount = targets.Count;
                for (int i = 0; i < targetCount; i++)
                {
                    ISerializableEntity target = targets[i];
                    if (IsValidTargetEntityFast(se, target, cache))
                    {
                        curTargets.Add(target);
                    }
                }
            }
        }

        if (curTargets.Count == 0)
        {
            if (rawIds != null) { return; }
            if (se.OnlyInside || se.OnlyOutside) { return; }
        }

        bool hasRequiredItems = HasRequiredItemsDirect(se, entity);
        if (!hasRequiredItems)
        {
#if CLIENT
            if (playSoundOnReqFailureRef != null && playSoundOnReqFailureRef(se) &&
                callGetHull != null && callGetPosition != null && callPlaySound != null)
            {
                callPlaySound(se, entity, callGetHull(se, entity), callGetPosition(se, entity, targets, worldPosition));
            }
#endif
            return;
        }

        List<PropertyConditional>? propConds = propertyConditionalsRef!(se);
        if (propConds != null && propConds.Count > 0)
        {
            bool condOk = canDirectHasRequiredConds
                ? HasRequiredConditionsFast(se, curTargets, propConds)
                : se.HasRequiredConditions(curTargets);
            if (!condOk)
            {
                return;
            }
        }

        if (TryResetNonStackableDuration(se, curTargets)) { return; }

        if (canDirectApplyPureProperty && IsPurePropertySE(se) && IsLuaStatusEffectApplyIdleForEntity(entity))
        {
            ApplyPurePropertyDirect(se, deltaTime, entity, curTargets);
            return;
        }

        callApplyProtected!(se, deltaTime, entity, curTargets, worldPosition);
    }

    public static void ApplyAddTags(List<Identifier> tags, Item targetItem)
    {
        int count = tags.Count;
        if (count == 0)
        {
            SkippedEmptyTagForEach++;
            return;
        }
        for (int i = 0; i < count; i++)
        {
            targetItem.AddTag(tags[i]);
        }
    }

    public static void ApplyRemoveTags(List<Identifier> tags, Item targetItem)
    {
        int count = tags.Count;
        if (count == 0)
        {
            SkippedEmptyTagForEach++;
            return;
        }
        for (int i = 0; i < count; i++)
        {
            targetItem.RemoveTag(tags[i]);
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_StatusEffect_Apply_Protected(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? addTagMethod = AccessTools.Method(typeof(Item), nameof(Item.AddTag), new[] { typeof(Identifier) });
        MethodInfo? removeTagMethod = AccessTools.Method(typeof(Item), nameof(Item.RemoveTag), new[] { typeof(Identifier) });
        MethodInfo? listForEachMethod = AccessTools.Method(typeof(List<Identifier>), nameof(List<Identifier>.ForEach), new[] { typeof(Action<Identifier>) });
        MethodInfo? applyAddHelper = AccessTools.Method(typeof(StatusEffectAndConditionalOpt), nameof(ApplyAddTags), new[] { typeof(List<Identifier>), typeof(Item) });
        MethodInfo? applyRemoveHelper = AccessTools.Method(typeof(StatusEffectAndConditionalOpt), nameof(ApplyRemoveTags), new[] { typeof(List<Identifier>), typeof(Item) });

        if (addTagMethod == null || removeTagMethod == null || listForEachMethod == null ||
            applyAddHelper == null || applyRemoveHelper == null)
        {
            return list;
        }

        int replaced = 0;
        for (int i = 0; i <= list.Count - 3; i++)
        {
            if (list[i].opcode != OpCodes.Ldftn) { continue; }

            MethodInfo? helper = null;
            if (ReferenceEquals(list[i].operand, addTagMethod))
            {
                helper = applyAddHelper;
            }
            else if (ReferenceEquals(list[i].operand, removeTagMethod))
            {
                helper = applyRemoveHelper;
            }
            if (helper == null) { continue; }

            if (list[i + 1].opcode != OpCodes.Newobj) { continue; }
            if ((list[i + 2].opcode != OpCodes.Callvirt && list[i + 2].opcode != OpCodes.Call) ||
                !ReferenceEquals(list[i + 2].operand, listForEachMethod))
            {
                continue;
            }
            if (list[i + 1].labels.Count != 0 || list[i + 2].labels.Count != 0) { continue; }

            var callInst = new CodeInstruction(OpCodes.Call, helper);
            if (list[i].labels.Count > 0)
            {
                callInst.labels.AddRange(list[i].labels);
            }
            if (list[i].blocks.Count > 0)
            {
                callInst.blocks.AddRange(list[i].blocks);
            }

            list[i] = callInst;
            list.RemoveRange(i + 1, 2);
            replaced++;
        }

        addTagsTranspilerApplied = replaced == 2;

        MethodInfo? applyToPropMethod = AccessTools.Method(
            typeof(StatusEffect),
            "ApplyToProperty",
            new[] { typeof(ISerializableEntity), typeof(SerializableProperty), typeof(object), typeof(float) });
        FieldInfo? propEffectsField = AccessTools.Field(typeof(StatusEffect), "PropertyEffects");
        MethodInfo? applyPropEffectsHelper = AccessTools.Method(
            typeof(StatusEffectAndConditionalOpt),
            nameof(ApplyPropertyEffectsFast),
            new[] { typeof(StatusEffect), typeof(ISerializableEntity), typeof(Item), typeof(IReadOnlyList<ISerializableEntity>), typeof(float) });
        MethodInfo? targetsCountGetter = AccessTools.PropertyGetter(typeof(IReadOnlyCollection<ISerializableEntity>), "Count");

        if (sePropertyEffectsField != null &&
            sePropertyEffectsIsDefaultProp != null &&
            applyToPropMethod != null &&
            propEffectsField != null &&
            applyPropEffectsHelper != null &&
            targetsCountGetter != null)
        {
            for (int i = 0; i < list.Count - 10; i++)
            {
                if (list[i].opcode != OpCodes.Ldarg_0 ||
                    list[i + 1].opcode != OpCodes.Ldflda ||
                    !ReferenceEquals(list[i + 1].operand, propEffectsField))
                {
                    continue;
                }

                int applyCallIdx = -1;
                for (int j = i + 2; j < list.Count - 3 && j < i + 120; j++)
                {
                    if ((list[j].opcode == OpCodes.Call || list[j].opcode == OpCodes.Callvirt) &&
                        ReferenceEquals(list[j].operand, applyToPropMethod))
                    {
                        applyCallIdx = j;
                        break;
                    }
                }
                if (applyCallIdx < 0) { break; }

                int moveNextIdx = applyCallIdx + 2;
                int brTrueIdx = applyCallIdx + 3;
                if (brTrueIdx >= list.Count ||
                    (list[moveNextIdx].opcode != OpCodes.Call && list[moveNextIdx].opcode != OpCodes.Callvirt) ||
                    list[moveNextIdx].operand is not MethodInfo mnMethod ||
                    mnMethod.Name != "MoveNext" ||
                    (list[brTrueIdx].opcode != OpCodes.Brtrue && list[brTrueIdx].opcode != OpCodes.Brtrue_S))
                {
                    break;
                }

                CodeInstruction? loadTarget = null;
                CodeInstruction? loadTargetItem = null;
                CodeInstruction? loadTargetsA = null;
                CodeInstruction? loadTargetsB = null;
                CodeInstruction? loadDeltaTime = null;

                if (applyCallIdx >= 5 && list[applyCallIdx - 5].opcode == OpCodes.Ldarg_0)
                {
                    loadTarget = CloneLoadInstruction(list[applyCallIdx - 4]);
                    loadDeltaTime = CloneLoadInstruction(list[applyCallIdx - 1]);
                }

                for (int j = i + 2; j < applyCallIdx; j++)
                {
                    if ((list[j].opcode == OpCodes.Call || list[j].opcode == OpCodes.Callvirt) &&
                        list[j].operand is MethodInfo mi &&
                        mi.Name == "get_IsEmpty" &&
                        mi.DeclaringType == typeof(Identifier) &&
                        j + 3 < applyCallIdx &&
                        (list[j + 1].opcode == OpCodes.Brtrue || list[j + 1].opcode == OpCodes.Brtrue_S) &&
                        (list[j + 3].opcode == OpCodes.Brfalse || list[j + 3].opcode == OpCodes.Brfalse_S))
                    {
                        loadTargetItem = CloneLoadInstruction(list[j + 2]);
                    }
                    else if ((list[j].opcode == OpCodes.Callvirt || list[j].opcode == OpCodes.Call) &&
                             ReferenceEquals(list[j].operand, targetsCountGetter) &&
                             j >= i + 4)
                    {
                        if (list[j - 1].opcode == OpCodes.Ldfld &&
                            list[j - 1].operand is FieldInfo tf &&
                            tf.FieldType == typeof(IReadOnlyList<ISerializableEntity>))
                        {
                            loadTargetsA = CloneLoadInstruction(list[j - 2]);
                            loadTargetsB = new CodeInstruction(OpCodes.Ldfld, tf);
                        }
                        else if (list[j - 1].opcode == OpCodes.Ldarg_3 ||
                                 list[j - 1].opcode == OpCodes.Ldarg_S ||
                                 list[j - 1].opcode == OpCodes.Ldarg)
                        {
                            loadTargetsA = CloneLoadInstruction(list[j - 1]);
                            loadTargetsB = null;
                        }
                    }
                }

                if (loadTarget == null || loadTargetItem == null || loadTargetsA == null || loadDeltaTime == null)
                {
                    break;
                }

                var innerLabels = new HashSet<Label>();
                for (int j = i + 1; j <= brTrueIdx; j++)
                {
                    for (int l = 0; l < list[j].labels.Count; l++)
                    {
                        innerLabels.Add(list[j].labels[l]);
                    }
                }
                bool externalJumpIntoBody = false;
                for (int j = 0; j < list.Count; j++)
                {
                    if (j >= i && j <= brTrueIdx) { continue; }
                    if (list[j].operand is Label lbl && innerLabels.Contains(lbl))
                    {
                        externalJumpIntoBody = true;
                        break;
                    }
                    if (list[j].operand is Label[] lbls)
                    {
                        for (int k = 0; k < lbls.Length; k++)
                        {
                            if (innerLabels.Contains(lbls[k]))
                            {
                                externalJumpIntoBody = true;
                                break;
                            }
                        }
                        if (externalJumpIntoBody) { break; }
                    }
                }
                if (externalJumpIntoBody) { break; }

                var replacement = new List<CodeInstruction>(7);
                var entryLdarg0 = new CodeInstruction(OpCodes.Ldarg_0);
                if (list[i].labels.Count > 0) { entryLdarg0.labels.AddRange(list[i].labels); }
                if (list[i].blocks.Count > 0) { entryLdarg0.blocks.AddRange(list[i].blocks); }
                replacement.Add(entryLdarg0);
                replacement.Add(loadTarget);
                replacement.Add(loadTargetItem);
                replacement.Add(loadTargetsA);
                if (loadTargetsB != null) { replacement.Add(loadTargetsB); }
                replacement.Add(loadDeltaTime);
                replacement.Add(new CodeInstruction(OpCodes.Call, applyPropEffectsHelper));

                list.RemoveRange(i, brTrueIdx - i + 1);
                list.InsertRange(i, replacement);
                propEffectsTranspilerApplied = true;
                break;
            }
        }

        applyAfflictionWrapTranspilerApplied = ReplaceAfflictionToEnumerableCalls(list) == 2;
        return list;
    }

    private static int ReplaceAfflictionToEnumerableCalls(List<CodeInstruction> list)
    {
        MethodInfo? mWrap = AccessTools.Method(typeof(StatusEffectAndConditionalOpt), nameof(WrapSingleAffliction), new[] { typeof(Affliction) });
        if (mWrap == null) { return 0; }
        int replaced = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) &&
                list[i].operand is MethodInfo mi &&
                mi.IsGenericMethod &&
                mi.Name == nameof(IEnumerableExtensions.ToEnumerable) &&
                mi.DeclaringType == typeof(IEnumerableExtensions) &&
                mi.GetGenericArguments() is { Length: 1 } ga &&
                ga[0] == typeof(Affliction))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mWrap;
                replaced++;
            }
        }
        return replaced;
    }

    private static IEnumerable<CodeInstruction> Transpile_StatusEffect_UpdateAll(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        updateAllAfflictionWrapTranspilerApplied = ReplaceAfflictionToEnumerableCalls(list) == 2;
        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_StatusEffect_GetMultipliedAffliction(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mCountHelper = AccessTools.Method(typeof(StatusEffectAndConditionalOpt), nameof(CountValidTargetLimbs), new[] { typeof(Limb[]), typeof(StatusEffect) });
        if (mCountHelper == null) { return list; }

        int replaced = 0;
        for (int i = 1; i <= list.Count - 3; i++)
        {
            if (list[i - 1].opcode != OpCodes.Ldarg_0) { continue; }
            if (list[i].opcode != OpCodes.Ldftn || list[i].operand is not MethodInfo targetMi) { continue; }
            if (targetMi.DeclaringType != typeof(StatusEffect) || targetMi.ReturnType != typeof(bool)) { continue; }
            ParameterInfo[] ps = targetMi.GetParameters();
            if (ps.Length != 1 || ps[0].ParameterType != typeof(Limb)) { continue; }
            if (list[i + 1].opcode != OpCodes.Newobj || list[i + 1].operand is not ConstructorInfo ctor || ctor.DeclaringType != typeof(Func<Limb, bool>)) { continue; }
            if (list[i + 2].opcode != OpCodes.Call || list[i + 2].operand is not MethodInfo countMi || !countMi.IsGenericMethod || countMi.Name != nameof(System.Linq.Enumerable.Count) || countMi.DeclaringType != typeof(System.Linq.Enumerable)) { continue; }
            if (list[i + 1].labels.Count != 0 || list[i + 2].labels.Count != 0) { continue; }

            var callInst = new CodeInstruction(OpCodes.Call, mCountHelper);
            if (list[i].labels.Count > 0) { callInst.labels.AddRange(list[i].labels); }
            if (list[i].blocks.Count > 0) { callInst.blocks.AddRange(list[i].blocks); }
            list[i] = callInst;
            list.RemoveRange(i + 1, 2);
            replaced++;
            break;
        }
        getMultipliedLimbCountTranspilerApplied = replaced == 1;
        return list;
    }

    private static CodeInstruction? CloneLoadInstruction(CodeInstruction src)
    {
        OpCode op = src.opcode;
        if (op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3 ||
            op == OpCodes.Ldarg_0 || op == OpCodes.Ldarg_1 || op == OpCodes.Ldarg_2 || op == OpCodes.Ldarg_3)
        {
            return new CodeInstruction(op);
        }
        if (op == OpCodes.Ldloc_S || op == OpCodes.Ldloc || op == OpCodes.Ldarg_S || op == OpCodes.Ldarg)
        {
            return new CodeInstruction(op, src.operand);
        }
        return null;
    }

    public static void ApplyPropertyEffectsFast(
        StatusEffect se,
        ISerializableEntity target,
        Item? targetItem,
        IReadOnlyList<ISerializableEntity> targets,
        float deltaTime)
    {
        FilteredPropEffects filtered = GetFilteredPropertyEffects(se);
        FilteredPropEntry[] entries = filtered.Entries;
        if (entries.Length == 0) { return; }
        ApplyPropertyEffectsWithEntries(se, target, targetItem, targets, deltaTime, entries);
    }

    private static void ApplyPropertyEffectsWithEntries(
        StatusEffect se,
        ISerializableEntity target,
        Item? targetItem,
        IReadOnlyList<ISerializableEntity> targets,
        float deltaTime,
        FilteredPropEntry[] entries)
    {
        int len = entries.Length;
        Dictionary<Identifier, SerializableProperty>? targetProps = target.SerializableProperties;
        if (targetProps == null) { return; }

        bool checkTargetComp = !se.TargetItemComponent.IsEmpty && targetItem != null;
        bool directSet = canInlineApplyToProperty;

        for (int i = 0; i < len; i++)
        {
            ref FilteredPropEntry entry = ref entries[i];
            if (!entry.Cache.TryGetHit(targetProps, out PropSetHitCache? hit))
            {
                if (entry.Cache.IsKnownMiss(targetProps)) { continue; }
                if (!targetProps.TryGetValue(entry.PropertyName, out SerializableProperty? prop))
                {
                    entry.Cache.RecordMiss(targetProps);
                    continue;
                }
                CompiledPropSetter compiled = GetOrCreateCompiledPropSetter(prop);
                hit = new PropSetHitCache(targetProps, prop, compiled);
                entry.Cache.RecordHit(hit);
            }

            if (checkTargetComp)
            {
                bool foundOnTargetedComp = false;
                int tCount = targets.Count;
                for (int j = 0; j < tCount; j++)
                {
                    if (targets[j] is ItemComponent ic &&
                        ReferenceEquals(ic.Item, targetItem) &&
                        ic.SerializableProperties != null &&
                        ic.SerializableProperties.ContainsKey(entry.PropertyName))
                    {
                        foundOnTargetedComp = true;
                        break;
                    }
                }
                if (foundOnTargetedComp) { continue; }
            }

            if (directSet)
            {
                ApplyCompiledPropSetter(se, target, hit.Property, hit.Setter, entry.ValKind, entry.FloatVal, entry.BoolVal, entry.RawValue, deltaTime);
            }
            else if (callApplyToProperty != null)
            {
                callApplyToProperty(se, target, hit.Property, entry.RawValue, deltaTime);
            }
        }
    }

    private static bool Pre_StatusEffect_ApplyToProperty(
        StatusEffect __instance,
        ISerializableEntity target,
        SerializableProperty property,
        object value,
        float deltaTime,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canDirectApplyToProperty) { return true; }
        if (target == null || property == null) { return false; }
        CompiledPropSetter setter = GetOrCreateCompiledPropSetter(property);
        PropValKind vk = PropValKind.Other;
        float fv = 0.0f;
        bool bv = false;
        if (value is float f)
        {
            vk = PropValKind.Float;
            fv = f;
        }
        else if (value is int iv)
        {
            vk = PropValKind.Float;
            fv = iv;
        }
        else if (value is bool b)
        {
            vk = PropValKind.Bool;
            bv = b;
        }

        ApplyCompiledPropSetter(__instance, target, property, setter, vk, fv, bv, value, deltaTime);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyCompiledPropSetter(
        StatusEffect se,
        ISerializableEntity target,
        SerializableProperty property,
        CompiledPropSetter setter,
        PropValKind valKind,
        float floatVal,
        bool boolVal,
        object rawValue,
        float deltaTime)
    {
        if (valKind == PropValKind.Float)
        {
            bool isSet = SeSetValue(se);
            bool noDt = SeDisableDeltaTime(se);
            float newVal;
            switch (setter.Kind)
            {
                case PropSetterKind.Float:
                {
                    if (isSet)
                    {
                        newVal = floatVal;
                        if (setter.CanSkipUnchangedSet &&
                            setter.FloatGetter != null &&
                            newVal >= setter.ClampMin &&
                            newVal <= setter.ClampMax &&
                            setter.FloatGetter(target) == newVal)
                        {
                            PropSetNoOpSkips++;
                            return;
                        }
                    }
                    else
                    {
                        float curr = setter.FloatGetter != null ? setter.FloatGetter(target) : property.GetFloatValue(target);
                        newVal = curr + floatVal * (noDt ? 1.0f : deltaTime);
                    }
                    try
                    {
                        CompiledPropSets++;
                        setter.FloatSetter!(target, newVal);
                    }
                    catch (Exception e)
                    {
                        BaroTurboPlugin.LogWarning($"Error in SerializableProperty.TrySetValue (Property: {property.Name}): {e.Message}");
                    }
                    return;
                }
                case PropSetterKind.Int:
                {
                    if (isSet)
                    {
                        newVal = floatVal;
                    }
                    else
                    {
                        float curr = setter.FloatGetter != null ? setter.FloatGetter(target) : property.GetFloatValue(target);
                        newVal = curr + floatVal * (noDt ? 1.0f : deltaTime);
                    }
                    int intVal = (int)newVal;
                    if (isSet && setter.CanSkipUnchangedSet && setter.FloatGetter != null && (int)setter.FloatGetter(target) == intVal)
                    {
                        PropSetNoOpSkips++;
                        return;
                    }
                    try
                    {
                        CompiledPropSets++;
                        setter.IntSetter!(target, intVal);
                    }
                    catch (Exception e)
                    {
                        BaroTurboPlugin.LogWarning($"Error in SerializableProperty.TrySetValue (Property: {property.Name}): {e.Message}");
                    }
                    return;
                }
                case PropSetterKind.StackSpeedMultiplier:
                {
                    if (target is Character ch)
                    {
                        newVal = isSet ? floatVal : (ch.SpeedMultiplier + floatVal * (noDt ? 1.0f : deltaTime));
                        CompiledPropSets++;
                        ch.StackSpeedMultiplier(newVal);
                        return;
                    }
                    break;
                }
                case PropSetterKind.StackHealthMultiplier:
                {
                    if (target is Character ch)
                    {
                        newVal = isSet ? floatVal : (ch.HealthMultiplier + floatVal * (noDt ? 1.0f : deltaTime));
                        CompiledPropSets++;
                        ch.StackHealthMultiplier(newVal);
                        return;
                    }
                    break;
                }
            }

            float fallbackVal = isSet
                ? floatVal
                : (property.GetFloatValue(target) + floatVal * (noDt ? 1.0f : deltaTime));
            if (property.PropertyType == typeof(float))
            {
                property.TrySetValue(target, fallbackVal);
                return;
            }
            if (property.PropertyType == typeof(int))
            {
                property.TrySetValue(target, (int)fallbackVal);
                return;
            }
            property.TrySetValue(target, rawValue);
            return;
        }

        if (valKind == PropValKind.Bool)
        {
            if (setter.Kind == PropSetterKind.Bool)
            {
                if (setter.CanSkipUnchangedSet && setter.BoolGetter != null && setter.BoolGetter(target) == boolVal)
                {
                    PropSetNoOpSkips++;
                    return;
                }
                try
                {
                    CompiledPropSets++;
                    setter.BoolSetter!(target, boolVal);
                }
                catch (Exception e)
                {
                    BaroTurboPlugin.LogWarning($"Error in SerializableProperty.TrySetValue (Property: {property.Name}): {e.Message}");
                }
                return;
            }
            if (setter.Kind == PropSetterKind.LightIsOn)
            {
                if (target is LightComponent lc && lc.IsOn == boolVal && CompIsActiveField(lc) == boolVal)
                {
                    PropSetNoOpSkips++;
                    return;
                }
                try
                {
                    CompiledPropSets++;
                    setter.BoolSetter!(target, boolVal);
                }
                catch (Exception e)
                {
                    BaroTurboPlugin.LogWarning($"Error in SerializableProperty.TrySetValue (Property: {property.Name}): {e.Message}");
                }
                return;
            }
            if (setter.Kind == PropSetterKind.ItemCompIsActive)
            {
                if (target is ItemComponent ic && ic.IsActive == boolVal)
                {
                    if (boolVal)
                    {
                        PropSetNoOpSkips++;
                        return;
                    }
                    if (ic is not TriggerComponent &&
                        electricalDischargerType != null && !electricalDischargerType.IsInstanceOfType(ic) &&
                        (ic is not Powered pw || PoweredCurrPowerConsumption(pw) == 0.0f))
                    {
#if CLIENT
                        ic.IsActiveTimer = 0.0f;
#endif
                        PropSetNoOpSkips++;
                        return;
                    }
                }
                try
                {
                    CompiledPropSets++;
                    setter.BoolSetter!(target, boolVal);
                }
                catch (Exception e)
                {
                    BaroTurboPlugin.LogWarning($"Error in SerializableProperty.TrySetValue (Property: {property.Name}): {e.Message}");
                }
                return;
            }
            property.TrySetValue(target, boolVal);
            return;
        }

        property.TrySetValue(target, rawValue);
    }

    private static CompiledPropSetter GetOrCreateCompiledPropSetter(SerializableProperty prop)
    {
        PropertyInfo? propInfo = prop.PropertyInfo;
        if (propInfo == null)
        {
            return FallbackPropSetter;
        }
        if (propSetterCache.TryGetValue(propInfo, out CompiledPropSetter? cached))
        {
            return cached;
        }
        CompiledPropSetter built = BuildCompiledPropSetter(propInfo);
        propSetterCache.TryAdd(propInfo, built);
        return built;
    }

    private static readonly CompiledPropSetter FallbackPropSetter = new(PropSetterKind.Fallback, null, null, null, null, null, false);

    private static CompiledPropSetter BuildCompiledPropSetter(PropertyInfo propInfo)
    {
        Type? declaringType = propInfo.DeclaringType;
        if (declaringType == null || declaringType.IsValueType)
        {
            return FallbackPropSetter;
        }

        if (declaringType == typeof(Character))
        {
            if (propInfo.Name == nameof(Character.SpeedMultiplier))
            {
                return new CompiledPropSetter(PropSetterKind.StackSpeedMultiplier, null, null, null, null, null, false);
            }
            if (propInfo.Name == nameof(Character.HealthMultiplier))
            {
                return new CompiledPropSetter(PropSetterKind.StackHealthMultiplier, null, null, null, null, null, false);
            }
        }

        MethodInfo? setMethod = propInfo.GetSetMethod(nonPublic: true);
        if (setMethod == null || setMethod.IsStatic)
        {
            return FallbackPropSetter;
        }
        ParameterInfo[] setParams = setMethod.GetParameters();
        if (setParams.Length != 1)
        {
            return FallbackPropSetter;
        }

        bool isAutoProp = !setMethod.IsVirtual && setMethod.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);
        Type propType = propInfo.PropertyType;

        if (propType == typeof(float))
        {
            Action<object, float>? floatSetter = BuildTypedSetter<float>(propInfo, declaringType, setMethod);
            if (floatSetter == null) { return FallbackPropSetter; }
            if (!floatGetterCache.TryGetValue(propInfo, out Func<object, float>? floatGetter))
            {
                floatGetter = BuildFloatGetter(propInfo);
                floatGetterCache.TryAdd(propInfo, floatGetter);
            }
            bool canSkip = isAutoProp;
            float clampMin = float.NegativeInfinity;
            float clampMax = float.PositiveInfinity;
            if (!canSkip && declaringType == typeof(Character))
            {
                if (propInfo.Name == nameof(Character.LowPassMultiplier) || propInfo.Name == nameof(Character.ObstructVisionAmount))
                {
                    canSkip = true;
                    clampMin = 0.0f;
                    clampMax = 1.0f;
                }
                else if (propInfo.Name == nameof(Character.OxygenAvailable))
                {
                    canSkip = true;
                    clampMin = 0.0f;
                    clampMax = 100.0f;
                }
            }
            else if (!canSkip && declaringType == typeof(Powered) && propInfo.Name == nameof(Powered.PowerConsumption))
            {
                canSkip = true;
            }
            return new CompiledPropSetter(PropSetterKind.Float, floatSetter, null, null, floatGetter, null, canSkip, clampMin, clampMax);
        }

        if (propType == typeof(int))
        {
            Action<object, int>? intSetter = BuildTypedSetter<int>(propInfo, declaringType, setMethod);
            if (intSetter == null) { return FallbackPropSetter; }
            if (!floatGetterCache.TryGetValue(propInfo, out Func<object, float>? floatGetter))
            {
                floatGetter = BuildFloatGetter(propInfo);
                floatGetterCache.TryAdd(propInfo, floatGetter);
            }
            return new CompiledPropSetter(PropSetterKind.Int, null, intSetter, null, floatGetter, null, isAutoProp);
        }

        if (propType == typeof(bool))
        {
            Action<object, bool>? boolSetter = BuildTypedSetter<bool>(propInfo, declaringType, setMethod);
            if (boolSetter == null) { return FallbackPropSetter; }
            if (!boolGetterCache.TryGetValue(propInfo, out Func<object, bool>? boolGetter))
            {
                boolGetter = BuildBoolGetter(propInfo);
                boolGetterCache.TryAdd(propInfo, boolGetter);
            }
            if (declaringType == typeof(LightComponent) && propInfo.Name == nameof(LightComponent.IsOn))
            {
                return new CompiledPropSetter(PropSetterKind.LightIsOn, null, null, boolSetter, null, boolGetter, true);
            }
            if (propInfo.Name == nameof(ItemComponent.IsActive) &&
                (declaringType == typeof(ItemComponent) ||
                 declaringType == typeof(Powered) ||
                 declaringType == typeof(PowerTransfer) ||
                 declaringType == typeof(LightComponent) ||
                 declaringType == typeof(ConnectionPanel)))
            {
                return new CompiledPropSetter(PropSetterKind.ItemCompIsActive, null, null, boolSetter, null, boolGetter, true);
            }
            bool canSkipBool = isAutoProp ||
                (declaringType == typeof(ItemComponent) && propInfo.Name == nameof(ItemComponent.DrawHudWhenEquipped))
#if CLIENT
                || (statusHudType != null && declaringType == statusHudType && propInfo.Name == "ShowTexts")
#endif
                ;
            return new CompiledPropSetter(PropSetterKind.Bool, null, null, boolSetter, null, boolGetter, canSkipBool);
        }

        return FallbackPropSetter;
    }

    private static Action<object, T>? BuildTypedSetter<T>(PropertyInfo propInfo, Type declaringType, MethodInfo setMethod)
    {
        try
        {
            var dm = new DynamicMethod(
                "BaroTurbo_Set_" + propInfo.Name,
                typeof(void),
                new[] { typeof(object), typeof(T) },
                declaringType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, declaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(setMethod.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, setMethod);
            il.Emit(OpCodes.Ret);
            return (Action<object, T>)dm.CreateDelegate(typeof(Action<object, T>));
        }
        catch
        {
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool HasRequiredItemsDirect(StatusEffect se, Entity? entity)
    {
        if (canInlineHasRequiredItems)
        {
            return HasRequiredItemsFast(se, entity);
        }
        return se.HasRequiredItems(entity);
    }

    private static bool Pre_StatusEffect_HasRequiredItems(StatusEffect __instance, Entity? entity, ref bool __result, bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canDirectHasRequiredItems) { return true; }
        __result = HasRequiredItemsFast(__instance, entity);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasRequiredItemsFast(StatusEffect se, Entity? entity)
    {
        if (entity == null) { return true; }
        List<RelatedItem>? reqs = requiredItemsRef!(se);
        if (reqs == null) { return true; }
        int count = reqs.Count;
        if (count == 0) { return true; }

        RequiredItemsFastChecks++;
        if (entity is Item item)
        {
            for (int i = 0; i < count; i++)
            {
                if (!CheckRelatedItemZeroAlloc(reqs[i], null, item)) { return false; }
            }
            return true;
        }
        if (entity is Character character)
        {
            for (int i = 0; i < count; i++)
            {
                if (!CheckRelatedItemZeroAlloc(reqs[i], character, null)) { return false; }
            }
            return true;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsInventoryEmptyZeroAlloc(Inventory inv)
    {
        Inventory.ItemSlot[] slots = inventorySlotsRef!(inv);
        var getSlotItems = itemSlotItemsRef!;
        for (int s = 0; s < slots.Length; s++)
        {
            if (getSlotItems(slots[s]).Count > 0) { return false; }
        }
        return true;
    }

    private static bool CheckContainedZeroAlloc(RelatedItem ri, Item parentItem)
    {
        ItemInventory? ownInv = parentItem.OwnInventory;
        if (ownInv == null) { return false; }

        int targetSlot = ri.TargetSlot;
        bool requireOrMatchOnEmpty = ri.MatchOnEmpty || ri.RequireEmpty;

        if (targetSlot == -1 && requireOrMatchOnEmpty)
        {
            bool isEmpty = IsInventoryEmptyZeroAlloc(ownInv);
            if (ri.RequireEmpty) { return isEmpty; }
            if (ri.MatchOnEmpty && isEmpty) { return true; }
        }

        var getSlots = inventorySlotsRef!;
        var getSlotItems = itemSlotItemsRef!;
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
                        if (CheckContainedZeroAlloc(ri, contained)) { return true; }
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
                    if (CheckContainedZeroAlloc(ri, contained)) { return true; }
                }
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CheckRelatedItemMatch(Item i, RelatedItem ri) =>
        (!ri.ExcludeBroken || ri.RequireEmpty || i.Condition > 0.0f) &&
        (!ri.ExcludeFullCondition || !i.IsFullCondition) &&
        ri.MatchesItem(i);

    private static bool CheckRelatedItemZeroAlloc(RelatedItem ri, Character? character, Item? parentItem)
    {
        switch (ri.Type)
        {
            case RelatedItem.RelationType.Contained:
                if (parentItem == null) { return false; }
                return CheckContainedZeroAlloc(ri, parentItem);

            case RelatedItem.RelationType.Container:
                if (parentItem == null || parentItem.Container == null)
                {
                    return ri.MatchOnEmpty || ri.RequireEmpty;
                }
                return CheckRelatedItemMatch(parentItem.Container, ri);

            case RelatedItem.RelationType.Equipped:
            {
                if (character == null) { return false; }
                CharacterInventory? cInv = character.Inventory;
                if (cInv != null)
                {
                    Inventory.ItemSlot[] slots = inventorySlotsRef!(cInv);
                    var getSlotItems = itemSlotItemsRef!;
                    for (int s = 0; s < slots.Length; s++)
                    {
                        List<Item> slotItems = getSlotItems(slots[s]);
                        int itemCount = slotItems.Count;
                        for (int k = 0; k < itemCount; k++)
                        {
                            Item it = slotItems[k];
                            if (it != null && character.HasEquippedItem(it) && CheckRelatedItemMatch(it, ri))
                            {
                                if (ri.RequireEmpty && it.Condition > 0.0f) { return false; }
                                return true;
                            }
                        }
                    }
                }
                return ri.MatchOnEmpty || ri.RequireEmpty;
            }

            case RelatedItem.RelationType.Picked:
            {
                if (character == null) { return false; }
                CharacterInventory? cInv = character.Inventory;
                if (cInv == null) { return ri.MatchOnEmpty || ri.RequireEmpty; }

                Inventory.ItemSlot[] slots = inventorySlotsRef!(cInv);
                var getSlotItems = itemSlotItemsRef!;
                int targetSlot = ri.TargetSlot;
                bool requireOrMatchOnEmpty = ri.MatchOnEmpty || ri.RequireEmpty;

                if (targetSlot == -1)
                {
                    bool anyItem = false;
                    for (int s = 0; s < slots.Length; s++)
                    {
                        List<Item> slotItems = getSlotItems(slots[s]);
                        int itemCount = slotItems.Count;
                        for (int k = 0; k < itemCount; k++)
                        {
                            anyItem = true;
                            Item picked = slotItems[k];
                            if (picked == null) { continue; }
                            if (CheckRelatedItemMatch(picked, ri))
                            {
                                if (ri.RequireEmpty && picked.Condition > 0.0f) { return false; }
                                return true;
                            }
                        }
                    }
                    return requireOrMatchOnEmpty && !anyItem;
                }

                if ((uint)targetSlot >= (uint)slots.Length)
                {
                    return requireOrMatchOnEmpty;
                }

                List<Item> targetItems = getSlotItems(slots[targetSlot]);
                int tCount = targetItems.Count;
                if (tCount == 0) { return requireOrMatchOnEmpty; }
                for (int k = 0; k < tCount; k++)
                {
                    Item picked = targetItems[k];
                    if (picked == null) { continue; }
                    if (CheckRelatedItemMatch(picked, ri))
                    {
                        if (ri.RequireEmpty && picked.Condition > 0.0f) { return false; }
                        return true;
                    }
                }
                return false;
            }

            default:
                return true;
        }
    }

    private static bool BindDelayedEffectDelegates()
    {
        Type? delayedEffectType = AccessTools.TypeByName("Barotrauma.DelayedEffect");
        if (delayedEffectType == null) { return false; }

        FieldInfo? delayListField = AccessTools.Field(delayedEffectType, "DelayList");
        FieldInfo? delayTypeField = AccessTools.Field(delayedEffectType, "delayType");
        FieldInfo? delayField = AccessTools.Field(delayedEffectType, "delay");
        if (delayListField == null || !delayListField.IsStatic || delayTypeField == null || delayField == null ||
            delayField.FieldType != typeof(float) || !delayTypeField.FieldType.IsEnum)
        {
            return false;
        }

        Type listType = delayListField.FieldType;
        if (!listType.IsGenericType || listType.GetGenericTypeDefinition() != typeof(List<>))
        {
            return false;
        }

        Type elemType = listType.GetGenericArguments()[0];
        FieldInfo? listVersionField = AccessTools.Field(listType, "_version");
        MethodInfo? listGetCount = AccessTools.PropertyGetter(listType, "Count");
        MethodInfo? listGetItem = AccessTools.Method(listType, "get_Item", new[] { typeof(int) });
        MethodInfo? listAdd = AccessTools.Method(listType, "Add", new[] { elemType });
        FieldInfo? elemParentField = AccessTools.Field(elemType, "Parent");
        FieldInfo? elemTargetsField = AccessTools.Field(elemType, "Targets");
        FieldInfo? elemGetPosField = AccessTools.Field(elemType, "GetPositionBasedOnTargets");
        ConstructorInfo? elemCtor = AccessTools.Constructor(
            elemType,
            new[] { delayedEffectType, typeof(Entity), typeof(IEnumerable<ISerializableEntity>), typeof(float), typeof(Vector2?), typeof(Vector2?) });

        if (listVersionField == null || listVersionField.FieldType != typeof(int) ||
            listGetCount == null || listGetItem == null || listAdd == null ||
            elemParentField == null || !typeof(StatusEffect).IsAssignableFrom(elemParentField.FieldType) ||
            elemTargetsField == null || elemTargetsField.FieldType != typeof(List<ISerializableEntity>) ||
            elemGetPosField == null || elemGetPosField.FieldType != typeof(bool) ||
            elemCtor == null)
        {
            return false;
        }

        {
            var dm = new DynamicMethod("BaroTurbo_GetDelayListVersion", typeof(int), Type.EmptyTypes, delayedEffectType, skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldsfld, delayListField);
            il.Emit(OpCodes.Ldfld, listVersionField);
            il.Emit(OpCodes.Ret);
            getDelayListVersion = (Func<int>)dm.CreateDelegate(typeof(Func<int>));
        }

        {
            var dm = new DynamicMethod("BaroTurbo_GetDelayListCount", typeof(int), Type.EmptyTypes, delayedEffectType, skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldsfld, delayListField);
            il.Emit(OpCodes.Callvirt, listGetCount);
            il.Emit(OpCodes.Ret);
            getDelayListCount = (Func<int>)dm.CreateDelegate(typeof(Func<int>));
        }

        {
            var dm = new DynamicMethod(
                "BaroTurbo_GetDelayElemAt",
                typeof(void),
                new[] { typeof(int), typeof(StatusEffect).MakeByRefType(), typeof(List<ISerializableEntity>).MakeByRefType() },
                delayedEffectType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            LocalBuilder locElem = il.DeclareLocal(elemType);
            il.Emit(OpCodes.Ldsfld, delayListField);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, listGetItem);
            il.Emit(OpCodes.Stloc, locElem);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, locElem);
            il.Emit(OpCodes.Ldfld, elemParentField);
            il.Emit(OpCodes.Stind_Ref);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldloc, locElem);
            il.Emit(OpCodes.Ldfld, elemTargetsField);
            il.Emit(OpCodes.Stind_Ref);
            il.Emit(OpCodes.Ret);
            getDelayElemAt = (GetDelayElemDelegate)dm.CreateDelegate(typeof(GetDelayElemDelegate));
        }

        {
            var dm = new DynamicMethod("BaroTurbo_GetDelayedEffectDelayType", typeof(int), new[] { typeof(StatusEffect) }, delayedEffectType, skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, delayedEffectType);
            il.Emit(OpCodes.Ldfld, delayTypeField);
            il.Emit(OpCodes.Ret);
            getDelayedEffectDelayType = (Func<StatusEffect, int>)dm.CreateDelegate(typeof(Func<StatusEffect, int>));
        }

        MethodInfo? mGetPos = AccessTools.Method(
            typeof(StatusEffect),
            "GetPosition",
            new[] { typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) });
        MethodInfo? nullableHasValue = AccessTools.PropertyGetter(typeof(Vector2?), nameof(Nullable<Vector2>.HasValue));
        ConstructorInfo? nullableCtor = AccessTools.Constructor(typeof(Vector2?), new[] { typeof(Vector2) });
        if (mGetPos == null || nullableHasValue == null || nullableCtor == null)
        {
            return false;
        }

        {
            var dm = new DynamicMethod(
                "BaroTurbo_AddDelayedTimerSingle",
                typeof(List<ISerializableEntity>),
                new[] { typeof(StatusEffect), typeof(Entity), typeof(List<ISerializableEntity>), typeof(Vector2?) },
                delayedEffectType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            LocalBuilder locPos = il.DeclareLocal(typeof(Vector2?));
            LocalBuilder locNullStart = il.DeclareLocal(typeof(Vector2?));
            LocalBuilder locElem = il.DeclareLocal(elemType);
            Label lblHavePos = il.DefineLabel();

            il.Emit(OpCodes.Ldloca, locNullStart);
            il.Emit(OpCodes.Initobj, typeof(Vector2?));

            il.Emit(OpCodes.Ldarga_S, (byte)3);
            il.Emit(OpCodes.Call, nullableHasValue);
            il.Emit(OpCodes.Brtrue_S, lblHavePos);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Call, mGetPos);
            il.Emit(OpCodes.Newobj, nullableCtor);
            il.Emit(OpCodes.Stloc, locPos);
            Label lblCtor = il.DefineLabel();
            il.Emit(OpCodes.Br_S, lblCtor);

            il.MarkLabel(lblHavePos);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Stloc, locPos);

            il.MarkLabel(lblCtor);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, delayedEffectType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, delayedEffectType);
            il.Emit(OpCodes.Ldfld, delayField);
            il.Emit(OpCodes.Ldloc, locPos);
            il.Emit(OpCodes.Ldloc, locNullStart);
            il.Emit(OpCodes.Newobj, elemCtor);
            il.Emit(OpCodes.Stloc, locElem);

            il.Emit(OpCodes.Ldloc, locElem);
            il.Emit(OpCodes.Ldarga_S, (byte)3);
            il.Emit(OpCodes.Call, nullableHasValue);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ceq);
            il.Emit(OpCodes.Stfld, elemGetPosField);

            il.Emit(OpCodes.Ldsfld, delayListField);
            il.Emit(OpCodes.Ldloc, locElem);
            il.Emit(OpCodes.Callvirt, listAdd);

            il.Emit(OpCodes.Ldloc, locElem);
            il.Emit(OpCodes.Ldfld, elemTargetsField);
            il.Emit(OpCodes.Ret);
            addDelayedTimerSingle = (AddDelayedTimerSingleDelegate)dm.CreateDelegate(typeof(AddDelayedTimerSingleDelegate));
        }

        {
            var dm = new DynamicMethod(
                "BaroTurbo_AddDelayedTimerList",
                typeof(List<ISerializableEntity>),
                new[] { typeof(StatusEffect), typeof(Entity), typeof(List<ISerializableEntity>), typeof(Vector2?) },
                delayedEffectType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            LocalBuilder locNullStart = il.DeclareLocal(typeof(Vector2?));
            LocalBuilder locElem = il.DeclareLocal(elemType);

            il.Emit(OpCodes.Ldloca, locNullStart);
            il.Emit(OpCodes.Initobj, typeof(Vector2?));

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, delayedEffectType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, delayedEffectType);
            il.Emit(OpCodes.Ldfld, delayField);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldloc, locNullStart);
            il.Emit(OpCodes.Newobj, elemCtor);
            il.Emit(OpCodes.Stloc, locElem);

            il.Emit(OpCodes.Ldsfld, delayListField);
            il.Emit(OpCodes.Ldloc, locElem);
            il.Emit(OpCodes.Callvirt, listAdd);

            il.Emit(OpCodes.Ldloc, locElem);
            il.Emit(OpCodes.Ldfld, elemTargetsField);
            il.Emit(OpCodes.Ret);
            addDelayedTimerList = (AddDelayedTimerListDelegate)dm.CreateDelegate(typeof(AddDelayedTimerListDelegate));
        }

        return true;
    }

    private static void InsertIntoDelayIndex(StatusEffect parent, List<ISerializableEntity> targets)
    {
        ISerializableEntity? first = targets.Count > 0 ? targets[0] : null;
        var key = new DelayKey(parent, first);
        ref DelayBucket bucket = ref CollectionsMarshal.GetValueRefOrAddDefault(delayIndex, key, out bool exists);
        if (!exists)
        {
            bucket.First = targets;
            bucket.Overflow = null;
        }
        else
        {
            bucket.Overflow ??= new List<List<ISerializableEntity>>(2);
            bucket.Overflow.Add(targets);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EnsureDelayIndexSynced()
    {
        int curVer = getDelayListVersion!();
        if (indexedDelayListVersion == curVer) { return; }
        RebuildDelayIndex(curVer);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RebuildDelayIndex(int curVer)
    {
        delayIndex.Clear();
        int count = getDelayListCount!();
        var getElem = getDelayElemAt!;
        for (int i = 0; i < count; i++)
        {
            getElem(i, out StatusEffect parent, out List<ISerializableEntity> targets);
            if (parent != null && targets != null)
            {
                InsertIntoDelayIndex(parent, targets);
            }
        }
        indexedDelayListVersion = curVer;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool DelayIndexHasFirstTarget(StatusEffect parent, ISerializableEntity? target)
    {
        EnsureDelayIndexSynced();
        if (delayIndex.Count == 0) { return false; }
        return delayIndex.ContainsKey(new DelayKey(parent, target));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TargetsSequenceEqual(List<ISerializableEntity> a, IReadOnlyList<ISerializableEntity> b)
    {
        int count = a.Count;
        if (count != b.Count) { return false; }
        var cmp = EqualityComparer<ISerializableEntity>.Default;
        if (b is List<ISerializableEntity> bList)
        {
            for (int i = 0; i < count; i++)
            {
                if (!cmp.Equals(a[i], bList[i])) { return false; }
            }
            return true;
        }
        for (int i = 0; i < count; i++)
        {
            if (!cmp.Equals(a[i], b[i])) { return false; }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool DelayIndexHasExactTargets(StatusEffect parent, IReadOnlyList<ISerializableEntity> targets)
    {
        EnsureDelayIndexSynced();
        if (delayIndex.Count == 0) { return false; }
        ISerializableEntity? first = targets.Count > 0 ? targets[0] : null;
        if (!delayIndex.TryGetValue(new DelayKey(parent, first), out DelayBucket bucket))
        {
            return false;
        }
        if (TargetsSequenceEqual(bucket.First, targets)) { return true; }
        List<List<ISerializableEntity>>? ov = bucket.Overflow;
        if (ov != null)
        {
            int n = ov.Count;
            for (int i = 0; i < n; i++)
            {
                if (TargetsSequenceEqual(ov[i], targets)) { return true; }
            }
        }
        return false;
    }

    private static bool Pre_DelayedEffect_Apply_Single(
        StatusEffect __instance,
        ActionType type,
        float deltaTime,
        Entity entity,
        ISerializableEntity target,
        Vector2? worldPosition,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastDelayedApply || targetIdCache == null) { return true; }
        if (__instance.Type != type) { return false; }
#if CLIENT
        if (ShouldSkipServerOnlyOnClient(__instance, entity))
        {
            ServerOnlyClientSkips++;
            return false;
        }
#endif
        if (!HasRequiredItemsDirect(__instance, entity)) { return false; }

        if (!__instance.Stackable && DelayIndexHasFirstTarget(__instance, target))
        {
            DelayedIndexSkips++;
            return false;
        }

        if (getDelayedEffectDelayType!(__instance) != 0) { return true; }

        object? rawIds = getTargetIdentifiers!(__instance);
        TargetIdCache? cache = rawIds != null ? GetOrCreateTargetIdCache(rawIds) : null;
        if (!IsValidTargetEntityFast(__instance, target, cache)) { return false; }

        List<ISerializableEntity> curTargets = currentTargetsRef!(__instance);
        curTargets.Clear();
        curTargets.Add(target);

        List<PropertyConditional>? propConds = propertyConditionalsRef!(__instance);
        if (propConds != null && propConds.Count > 0)
        {
            bool condOk = canDirectHasRequiredConds
                ? HasRequiredConditionsFast(__instance, curTargets, propConds)
                : __instance.HasRequiredConditions(curTargets);
            if (!condOk) { return false; }
        }

        EnsureDelayIndexSynced();
        List<ISerializableEntity> addedTargets = addDelayedTimerSingle!(__instance, entity, curTargets, worldPosition);
        InsertIntoDelayIndex(__instance, addedTargets);
        indexedDelayListVersion = getDelayListVersion!();
        return false;
    }

    private static bool Pre_DelayedEffect_Apply_List(
        StatusEffect __instance,
        ActionType type,
        float deltaTime,
        Entity entity,
        IReadOnlyList<ISerializableEntity> targets,
        Vector2? worldPosition,
        bool __runOriginal)
    {
        if (!__runOriginal) { return false; }
        if (!canFastDelayedApply || targetIdCache == null) { return true; }
        if (__instance.Type != type || __instance.Disabled) { return false; }
#if CLIENT
        if (ShouldSkipServerOnlyOnClient(__instance, entity))
        {
            ServerOnlyClientSkips++;
            return false;
        }
#endif

        if (getDelayedEffectDelayType!(__instance) != 0) { return true; }

        if (ShouldWaitForIntervalDirect(__instance, entity, deltaTime)) { return false; }
        if (!HasRequiredItemsDirect(__instance, entity)) { return false; }

        if (!__instance.Stackable && DelayIndexHasExactTargets(__instance, targets))
        {
            DelayedIndexSkips++;
            return false;
        }

        List<ISerializableEntity> curTargets = currentTargetsRef!(__instance);
        curTargets.Clear();

        object? rawIds = getTargetIdentifiers!(__instance);
        bool unrestricted = rawIds == null && !__instance.OnlyInside && !__instance.OnlyOutside && __instance.TargetItemComponent.IsEmpty;
        if (unrestricted)
        {
            if (targets is List<ISerializableEntity> targetList)
            {
                if (targetList.Count > 0) { curTargets.AddRange(targetList); }
            }
            else
            {
                int tCount = targets.Count;
                for (int i = 0; i < tCount; i++) { curTargets.Add(targets[i]); }
            }
        }
        else
        {
            TargetIdCache? cache = rawIds != null ? GetOrCreateTargetIdCache(rawIds) : null;
            int tCount = targets.Count;
            for (int i = 0; i < tCount; i++)
            {
                ISerializableEntity t = targets[i];
                if (IsValidTargetEntityFast(__instance, t, cache))
                {
                    curTargets.Add(t);
                }
            }
        }

        List<PropertyConditional>? propConds = propertyConditionalsRef!(__instance);
        if (propConds != null && propConds.Count > 0)
        {
            bool condOk = canDirectHasRequiredConds
                ? HasRequiredConditionsFast(__instance, curTargets, propConds)
                : __instance.HasRequiredConditions(curTargets);
            if (!condOk) { return false; }
        }

        EnsureDelayIndexSynced();
        List<ISerializableEntity> addedTargets = addDelayedTimerList!(__instance, entity, curTargets, worldPosition);
        InsertIntoDelayIndex(__instance, addedTargets);
        indexedDelayListVersion = getDelayListVersion!();
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static CondMeta GetOrCreateCondMeta(PropertyConditional pc)
    {
        var table = condMetaCache!;
        if (table.TryGetValue(pc, out CondMeta? meta))
        {
            return meta;
        }
        return CreateAndStoreCondMeta(table, pc);
    }

    private static CondMeta CreateAndStoreCondMeta(ConditionalWeakTable<PropertyConditional, CondMeta> table, PropertyConditional pc)
    {
        bool isNotEquals = pc.ComparisonOperator == PropertyConditional.ComparisonOperatorType.NotEquals;
        bool isEqualsOrNotEquals = isNotEquals || pc.ComparisonOperator == PropertyConditional.ComparisonOperatorType.Equals;
        bool hasFloat = pc.FloatValue.HasValue;
        float floatVal = hasFloat ? pc.FloatValue!.Value : 0.0f;
        bool isAffliction = pc.Type == PropertyConditional.ConditionType.PropertyValueOrAffliction &&
                            AfflictionPrefab.Prefabs.ContainsKey(pc.AttributeName);
        bool boolVal = pc.AttributeValue != null && pc.AttributeValue.IsTrueString();
        Identifier attrValId = pc.Type == PropertyConditional.ConditionType.SpeciesGroup
            ? new Identifier(pc.AttributeValue)
            : Identifier.Empty;
        Identifier[] tags = (pc.Type == PropertyConditional.ConditionType.HasTag ||
                             pc.Type == PropertyConditional.ConditionType.HasStatusTag ||
                             pc.Type == PropertyConditional.ConditionType.HasSpecifierTag)
            ? ReadImmutableArray<Identifier>(pcAttrTagsField, pcAttrTagsIsDefaultProp, pc)
            : Array.Empty<Identifier>();

        EntityTypeTarget et = EntityTypeTarget.Invalid;
        if (pc.Type == PropertyConditional.ConditionType.EntityType && pc.AttributeValue != null)
        {
            et = pc.AttributeValue.ToLowerInvariant() switch
            {
                "character" => EntityTypeTarget.Character,
                "limb" => EntityTypeTarget.Limb,
                "item" => EntityTypeTarget.Item,
                "structure" => EntityTypeTarget.Structure,
                "null" => EntityTypeTarget.Null,
                _ => EntityTypeTarget.Invalid
            };
        }

        bool hasLimbType = false;
        LimbType limbTypeTarget = LimbType.None;
        if (pc.Type == PropertyConditional.ConditionType.LimbType &&
            Enum.TryParse(pc.AttributeValue, ignoreCase: true, out LimbType parsedLimb))
        {
            hasLimbType = true;
            limbTypeTarget = parsedLimb;
        }

        WorldHostilityOption hostility = cachedHostilityValueRef!(pc);

        var created = new CondMeta(
            isNotEquals,
            isEqualsOrNotEquals,
            hasFloat,
            floatVal,
            isAffliction,
            boolVal,
            attrValId,
            tags,
            et,
            hasLimbType,
            limbTypeTarget,
            hostility);
        table.AddOrUpdate(pc, created);
        return created;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static SeCondCache BuildSeCondCache(StatusEffect se, List<PropertyConditional> propConds, int ver)
    {
        bool isOr = condLogicalOpRef!(se) == PropertyConditional.LogicalOperatorType.Or;
        bool allMatchOnEmpty = false;
        List<RelatedItem>? reqItems = requiredItemsRef!(se);
        if (reqItems != null)
        {
            allMatchOnEmpty = true;
            for (int i = 0; i < reqItems.Count; i++)
            {
                if (!reqItems[i].MatchOnEmpty)
                {
                    allMatchOnEmpty = false;
                    break;
                }
            }
        }

        int count = propConds.Count;
        SeCondEntry[] entries = count == 0 ? Array.Empty<SeCondEntry>() : new SeCondEntry[count];
        for (int i = 0; i < count; i++)
        {
            PropertyConditional pc = propConds[i];
            string? targetComp = string.IsNullOrEmpty(pc.TargetItemComponent) ? null : pc.TargetItemComponent;
            entries[i] = new SeCondEntry
            {
                Cond = pc,
                Meta = GetOrCreateCondMeta(pc),
                TargetItemComponent = targetComp,
                TargetContainer = pc.TargetContainer,
                TargetGrandParent = pc.TargetGrandParent,
                TargetContainedItem = pc.TargetContainedItem,
                IsHasTag = pc.Type == PropertyConditional.ConditionType.HasTag,
                IsHasStatusTag = pc.Type == PropertyConditional.ConditionType.HasStatusTag
            };
        }

        var created = new SeCondCache(ver, isOr, allMatchOnEmpty, entries);
        seCondCache!.AddOrUpdate(se, created);
        return created;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EvalCondEntryFast(ref SeCondEntry entry, ISerializableEntity? target, bool directMatches)
    {
        if (!directMatches)
        {
            return entry.Cond.Matches(target);
        }
        CondMatches++;
        return entry.TargetContainedItem
            ? MatchesContainedFast(entry.Cond, entry.Meta, target)
            : MatchesDirectFast(entry.Cond, entry.Meta, target);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AnyTargetMatchesListFast(List<ISerializableEntity> targets, ref SeCondEntry entry, bool directMatches)
    {
        int count = targets.Count;
        string? compName = entry.TargetItemComponent;
        if (entry.TargetContainedItem && directMatches)
        {
            Item? lastParentItem = null;
            for (int i = 0; i < count; i++)
            {
                ISerializableEntity t = targets[i];
                if (compName != null && (t is not ItemComponent ic0 || ic0.Name != compName)) { continue; }
                Item? pItem = t as Item ?? (t as ItemComponent)?.Item;
                if (pItem != null)
                {
                    if (ReferenceEquals(pItem, lastParentItem)) { continue; }
                    lastParentItem = pItem;
                }
                if (EvalCondEntryFast(ref entry, t, directMatches: true)) { return true; }
            }
            return false;
        }
        if (compName == null)
        {
            for (int i = 0; i < count; i++)
            {
                if (EvalCondEntryFast(ref entry, targets[i], directMatches)) { return true; }
            }
            return false;
        }
        for (int i = 0; i < count; i++)
        {
            ISerializableEntity t = targets[i];
            if (t is not ItemComponent ic || ic.Name != compName) { continue; }
            if (EvalCondEntryFast(ref entry, t, directMatches)) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AnyTargetMatchesFast(IReadOnlyList<ISerializableEntity> targets, ref SeCondEntry entry, bool directMatches)
    {
        if (targets is List<ISerializableEntity> list)
        {
            return AnyTargetMatchesListFast(list, ref entry, directMatches);
        }
        int count = targets.Count;
        string? compName = entry.TargetItemComponent;
        if (entry.TargetContainedItem && directMatches)
        {
            Item? lastParentItem = null;
            for (int i = 0; i < count; i++)
            {
                ISerializableEntity t = targets[i];
                if (compName != null && (t is not ItemComponent ic0 || ic0.Name != compName)) { continue; }
                Item? pItem = t as Item ?? (t as ItemComponent)?.Item;
                if (pItem != null)
                {
                    if (ReferenceEquals(pItem, lastParentItem)) { continue; }
                    lastParentItem = pItem;
                }
                if (EvalCondEntryFast(ref entry, t, directMatches: true)) { return true; }
            }
            return false;
        }
        if (compName == null)
        {
            for (int i = 0; i < count; i++)
            {
                if (EvalCondEntryFast(ref entry, targets[i], directMatches)) { return true; }
            }
            return false;
        }
        for (int i = 0; i < count; i++)
        {
            ISerializableEntity t = targets[i];
            if (t is not ItemComponent ic || ic.Name != compName) { continue; }
            if (EvalCondEntryFast(ref entry, t, directMatches)) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Item? FindTargetItemFast(IReadOnlyList<ISerializableEntity> targets)
    {
        if (targets is List<ISerializableEntity> list)
        {
            int count = list.Count;
            for (int i = 0; i < count; i++)
            {
                ISerializableEntity t = list[i];
                if (t is Item it) { return it; }
                if (t is ItemComponent ic) { return ic.Item; }
            }
            return null;
        }
        int n = targets.Count;
        for (int i = 0; i < n; i++)
        {
            ISerializableEntity t = targets[i];
            if (t is Item it) { return it; }
            if (t is ItemComponent ic) { return ic.Item; }
        }
        return null;
    }

    private static bool HasRequiredConditionsFast(StatusEffect se, IReadOnlyList<ISerializableEntity> targets, List<PropertyConditional> propConds)
    {
        int ver = PropCondListVersion(propConds);
        if (!seCondCache!.TryGetValue(se, out SeCondCache? cache) || cache.CondListVersion != ver)
        {
            cache = BuildSeCondCache(se, propConds, ver);
        }

        if (targets.Count == 0 && cache.AllRequiredItemsMatchOnEmpty) { return true; }

        SeCondEntry[] entries = cache.Entries;
        bool isOr = cache.IsOrOperator;
        bool directMatches = canDirectCondMatches;

        for (int i = 0; i < entries.Length; i++)
        {
            ref SeCondEntry entry = ref entries[i];
            if (!entry.TargetContainer)
            {
                bool matched = AnyTargetMatchesFast(targets, ref entry, directMatches);
                if (isOr ? matched : !matched) { return matched; }
                continue;
            }

            Item? targetItem = FindTargetItemFast(targets);
            if (targetItem?.ParentInventory == null)
            {
                bool matched = entry.Meta.IsNotEquals;
                if (isOr ? matched : !matched) { return matched; }
                continue;
            }

            Entity? owner = targetItem.ParentInventory.Owner;
            if (entry.TargetGrandParent && owner is Item ownerItem)
            {
                owner = ownerItem.ParentInventory?.Owner;
            }

            if (owner is Item container)
            {
                bool matched;
                if (entry.IsHasTag)
                {
                    matched = EvalCondEntryFast(ref entry, container, directMatches);
                }
                else if (entry.IsHasStatusTag && directMatches && AnyStatusTagMissingGlobally(entry.Meta.Tags))
                {
                    matched = EvalMissingContainerStatusTag(container, entry.Meta.IsNotEquals, entry.TargetItemComponent);
                }
                else
                {
                    matched = AnyTargetMatchesListFast(ItemAllPropertyObjects(container), ref entry, directMatches);
                }
                if (isOr ? matched : !matched) { return matched; }
            }
            else if (owner is Character character)
            {
                bool matched = EvalCondEntryFast(ref entry, character, directMatches);
                if (isOr ? matched : !matched) { return matched; }
            }
        }

        return !isOr;
    }

    private static bool Pre_StatusEffect_HasRequiredConditions(StatusEffect __instance, IReadOnlyList<ISerializableEntity> targets, ref bool __result)
    {
        if (!hasRequiredCondsReady)
        {
            return true;
        }
        List<PropertyConditional>? propConds = propertyConditionalsRef!(__instance);
        if (propConds == null || propConds.Count == 0)
        {
            __result = true;
            return false;
        }
        __result = HasRequiredConditionsFast(__instance, targets, propConds);
        return false;
    }

    private static bool Pre_PropertyConditional_Matches(PropertyConditional __instance, ISerializableEntity? target, ref bool __result)
    {
        if (condMetaCache == null || inventorySlotsRef == null || itemSlotItemsRef == null ||
            getOwnInventoriesCount == null || getOwnInventoryAt == null ||
            headPresetTagSetContains == null || delayListHasStatusTag == null)
        {
            return true;
        }

        CondMatches++;
        CondMeta meta = GetOrCreateCondMeta(__instance);
        __result = __instance.TargetContainedItem
            ? MatchesContainedFast(__instance, meta, target)
            : MatchesDirectFast(__instance, meta, target);
        return false;
    }

    private static bool MatchesInventoryFast(PropertyConditional pc, CondMeta meta, Inventory inventory)
    {
        Inventory.ItemSlot[] slots = inventorySlotsRef!(inventory);
        var getSlotItems = itemSlotItemsRef!;
        for (int s = 0; s < slots.Length; s++)
        {
            List<Item> slotItems = getSlotItems(slots[s]);
            int count = slotItems.Count;
            for (int k = 0; k < count; k++)
            {
                Item contained = slotItems[k];
                if (contained != null && MatchesDirectFast(pc, meta, contained))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool MatchesContainedFast(PropertyConditional pc, CondMeta meta, ISerializableEntity? target)
    {
        Item? parentItem = target as Item;
        if (parentItem == null && target is ItemComponent ic)
        {
            parentItem = ic.Item;
        }

        if (parentItem != null)
        {
            int invCount = getOwnInventoriesCount!(parentItem);
            if (invCount == 0) { return false; }
            if (invCount == 1)
            {
                ItemInventory? ownInv = parentItem.OwnInventory;
                return ownInv != null && MatchesInventoryFast(pc, meta, ownInv);
            }
            for (int i = 0; i < invCount; i++)
            {
                ItemInventory inv = getOwnInventoryAt!(parentItem, i);
                if (inv != null && MatchesInventoryFast(pc, meta, inv))
                {
                    return true;
                }
            }
            return false;
        }

        if (target is Character { Inventory: { } characterInventory })
        {
            return MatchesInventoryFast(pc, meta, characterInventory);
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NumberMatchesRequirementFast(CondMeta meta, PropertyConditional.ComparisonOperatorType op, float testedValue)
    {
        if (!meta.HasFloatValue) { return meta.IsNotEquals; }
        return PropertyConditional.CompareFloat(testedValue, meta.FloatValue, op);
    }

    private static bool MatchesDirectFast(PropertyConditional pc, CondMeta meta, ISerializableEntity? target)
    {
        Character? targetChar = target as Character;
        if (target is Limb limb) { targetChar = limb.character; }

        switch (pc.Type)
        {
            case PropertyConditional.ConditionType.PropertyValueOrAffliction:
                if (meta.IsAffliction)
                {
                    if (targetChar is { CharacterHealth: { } health })
                    {
                        Affliction? affliction = health.GetAffliction(pc.AttributeName);
                        float afflictionStrength = affliction?.Strength ?? 0f;
                        return NumberMatchesRequirementFast(meta, pc.ComparisonOperator, afflictionStrength);
                    }
                    return meta.IsNotEquals;
                }

                if (target?.SerializableProperties is { } targetProps)
                {
                    if (meta.Cache.TryGetHit(targetProps, out PropHitCache? hit))
                    {
                        return EvalCachedHit(pc, meta, target, hit);
                    }
                    if (!meta.Cache.IsKnownMiss(targetProps))
                    {
                        if (targetProps.TryGetValue(pc.AttributeName, out SerializableProperty? property))
                        {
                            PropHitCache createdHit = CreatePropHitCache(meta, targetProps, property);
                            meta.Cache.RecordHit(createdHit);
                            return EvalCachedHit(pc, meta, target, createdHit);
                        }
                        meta.Cache.RecordMiss(targetProps);
                    }
                }

                if (targetChar != null)
                {
                    if (!ReferenceEquals(target, targetChar) &&
                        targetChar.SerializableProperties is { } charProps &&
                        charProps.TryGetValue(pc.AttributeName, out SerializableProperty? characterProperty))
                    {
                        return PropertyMatchesRequirementFast(pc, meta, targetChar, characterProperty);
                    }
                    if (targetChar.AnimController?.SerializableProperties is { } animProps &&
                        animProps.TryGetValue(pc.AttributeName, out SerializableProperty? animProperty))
                    {
                        return PropertyMatchesRequirementFast(pc, meta, targetChar.AnimController, animProperty);
                    }
                }
                return meta.IsNotEquals;

            case PropertyConditional.ConditionType.SkillRequirement:
                if (targetChar != null)
                {
                    float skillLevel = targetChar.GetSkillLevel(pc.AttributeName);
                    return NumberMatchesRequirementFast(meta, pc.ComparisonOperator, skillLevel);
                }
                return meta.IsNotEquals;

            case PropertyConditional.ConditionType.HasTag:
                if (targetChar != null)
                {
                    CharacterParams cParams = targetChar.Params;
                    Identifier[] tags = meta.Tags;
                    if (meta.IsNotEquals)
                    {
                        for (int i = 0; i < tags.Length; i++)
                        {
                            if (cParams.HasTag(tags[i])) { return false; }
                        }
                        return true;
                    }
                    else
                    {
                        for (int i = 0; i < tags.Length; i++)
                        {
                            if (!cParams.HasTag(tags[i])) { return false; }
                        }
                        return true;
                    }
                }
                if (target is Item item)
                {
                    Identifier[] tags = meta.Tags;
                    if (meta.IsNotEquals)
                    {
                        for (int i = 0; i < tags.Length; i++)
                        {
                            if (item.HasTag(tags[i])) { return false; }
                        }
                        return true;
                    }
                    else
                    {
                        for (int i = 0; i < tags.Length; i++)
                        {
                            if (!item.HasTag(tags[i])) { return false; }
                        }
                        return true;
                    }
                }
                return meta.IsNotEquals;

            case PropertyConditional.ConditionType.HasStatusTag:
                if (target == null) { return meta.IsNotEquals; }
                return MatchesHasStatusTagFast(meta, target);

            case PropertyConditional.ConditionType.LevelDifficulty:
                if (Level.Loaded is { } level)
                {
                    return NumberMatchesRequirementFast(meta, pc.ComparisonOperator, level.Difficulty);
                }
                return false;

            case PropertyConditional.ConditionType.WorldHostility:
                if (GameMain.GameSession?.Campaign is CampaignMode campaign)
                {
                    int left = (int)campaign.Settings.WorldHostility;
                    int right = (int)meta.HostilityValue;
                    return pc.ComparisonOperator switch
                    {
                        PropertyConditional.ComparisonOperatorType.NotEquals => left != right,
                        PropertyConditional.ComparisonOperatorType.GreaterThan => left > right,
                        PropertyConditional.ComparisonOperatorType.LessThan => left < right,
                        PropertyConditional.ComparisonOperatorType.GreaterThanEquals => left >= right,
                        PropertyConditional.ComparisonOperatorType.LessThanEquals => left <= right,
                        _ => left == right
                    };
                }
                return false;

            default:
                bool equals = CheckOnlyEqualityFast(pc, meta, target);
                return meta.IsNotEquals ? !equals : equals;
        }
    }

    private static void EnsureActiveStatusTagsSynced()
    {
        List<DurationListElement> durList = StatusEffect.DurationList;
        int durVer = DurationListVersion(durList);
        int delayVer = getDelayListVersion != null ? getDelayListVersion() : 0;
        double now = Timing.TotalTime;
        if (durVer == cachedActiveTagsDurVer && delayVer == cachedActiveTagsDelayVer && now == cachedActiveTagsTime)
        {
            return;
        }

        activeStatusTags.Clear();
        int durCount = durList.Count;
        for (int i = 0; i < durCount; i++)
        {
            HashSet<Identifier> tags = SeStatusEffectTags(durList[i].Parent);
            if (tags.Count > 0)
            {
                foreach (Identifier id in tags) { activeStatusTags.Add(id); }
            }
        }
        if (getDelayListCount != null && getDelayElemAt != null)
        {
            int delayCount = getDelayListCount();
            for (int i = 0; i < delayCount; i++)
            {
                getDelayElemAt(i, out StatusEffect parent, out _);
                if (parent != null)
                {
                    HashSet<Identifier> tags = SeStatusEffectTags(parent);
                    if (tags.Count > 0)
                    {
                        foreach (Identifier id in tags) { activeStatusTags.Add(id); }
                    }
                }
            }
        }

        cachedActiveTagsDurVer = durVer;
        cachedActiveTagsDelayVer = delayVer;
        cachedActiveTagsTime = now;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AnyStatusTagMissingGlobally(Identifier[] tags)
    {
        if (tags.Length == 0 || getDelayListCount == null || getDelayElemAt == null || getDelayListVersion == null)
        {
            return false;
        }
        EnsureActiveStatusTagsSynced();
        if (activeStatusTags.Count == 0) { return true; }
        for (int i = 0; i < tags.Length; i++)
        {
            if (!activeStatusTags.Contains(tags[i])) { return true; }
        }
        return false;
    }

    private static bool MatchesHasStatusTagFast(CondMeta meta, ISerializableEntity target)
    {
        Identifier[] tags = meta.Tags;
        if (AnyStatusTagMissingGlobally(tags))
        {
            return meta.IsNotEquals;
        }

        List<DurationListElement> durationList = StatusEffect.DurationList;
        int durCount = durationList.Count;
        var checkDelayList = delayListHasStatusTag!;

        for (int t = 0; t < tags.Length; t++)
        {
            Identifier tag = tags[t];
            bool tagFound = false;
            for (int i = 0; i < durCount; i++)
            {
                DurationListElement durationEffect = durationList[i];
                if (durationEffect.Parent.HasTag(tag) && durationEffect.Targets.Contains(target))
                {
                    tagFound = true;
                    break;
                }
            }
            if (!tagFound && checkDelayList(target, tag))
            {
                tagFound = true;
            }
            if (!tagFound)
            {
                return meta.IsNotEquals;
            }
        }
        return !meta.IsNotEquals;
    }

    private static bool CheckOnlyEqualityFast(PropertyConditional pc, CondMeta meta, ISerializableEntity? target)
    {
        switch (pc.Type)
        {
            case PropertyConditional.ConditionType.Name:
                return target != null && target.Name == pc.AttributeValue;

            case PropertyConditional.ConditionType.HasSpecifierTag:
                if (target is not Character { Info: { } characterInfo })
                {
                    return false;
                }
                CharacterInfo.HeadPreset preset = characterInfo.Head.Preset;
                Identifier[] tags = meta.Tags;
                var containsTag = headPresetTagSetContains!;
                for (int i = 0; i < tags.Length; i++)
                {
                    if (!containsTag(preset, tags[i])) { return false; }
                }
                return true;

            case PropertyConditional.ConditionType.SpeciesName:
                if (target is Character targetCharacter)
                {
                    return targetCharacter.SpeciesName == pc.AttributeValue;
                }
                if (target is Limb targetLimb)
                {
                    return targetLimb.character.SpeciesName == pc.AttributeValue;
                }
                return false;

            case PropertyConditional.ConditionType.SpeciesGroup:
                if (target is Character groupChar)
                {
                    return CharacterParams.CompareGroup(meta.AttributeValueId, groupChar.Params.Group);
                }
                if (target is Limb groupLimb)
                {
                    return CharacterParams.CompareGroup(meta.AttributeValueId, groupLimb.character.Params.Group);
                }
                return false;

            case PropertyConditional.ConditionType.EntityType:
                return meta.EntityTypeTarget switch
                {
                    EntityTypeTarget.Character => target is Character,
                    EntityTypeTarget.Limb => target is Limb,
                    EntityTypeTarget.Item => target is Item,
                    EntityTypeTarget.Structure => target is Structure,
                    EntityTypeTarget.Null => target == null,
                    _ => false
                };

            case PropertyConditional.ConditionType.LimbType:
                return meta.HasLimbType && target is Limb typeLimb && typeLimb.type == meta.LimbTypeTarget;

            default:
                return false;
        }
    }

    private static PropHitCache CreatePropHitCache(
        CondMeta meta,
        Dictionary<Identifier, SerializableProperty> props,
        SerializableProperty property)
    {
        Func<object, float>? floatGetter = null;
        Func<object, bool>? boolGetter = null;
        Type type = property.PropertyType;
        PropertyInfo? propInfo = property.PropertyInfo;

        if (propInfo != null)
        {
            if (type == typeof(float) || type == typeof(int))
            {
                if (!floatGetterCache.TryGetValue(propInfo, out floatGetter))
                {
                    floatGetter = BuildFloatGetter(propInfo);
                    floatGetterCache.TryAdd(propInfo, floatGetter);
                }
            }
            else if (type == typeof(bool) && meta.IsEqualsOrNotEquals)
            {
                if (!boolGetterCache.TryGetValue(propInfo, out boolGetter))
                {
                    boolGetter = BuildBoolGetter(propInfo);
                    boolGetterCache.TryAdd(propInfo, boolGetter);
                }
            }
        }

        return new PropHitCache(props, property, floatGetter, boolGetter);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EvalCachedHit(
        PropertyConditional pc,
        CondMeta meta,
        ISerializableEntity target,
        PropHitCache hit)
    {
        if (hit.FloatGetter != null)
        {
            float val;
            try
            {
                CompiledFloatGets++;
                val = hit.FloatGetter(target);
            }
            catch (Exception e)
            {
                BaroTurboPlugin.LogWarning("Error in SerializableProperty.GetValue: " + e.Message);
                val = 0.0f;
            }
            return NumberMatchesRequirementFast(meta, pc.ComparisonOperator, val);
        }

        if (hit.BoolGetter != null)
        {
            bool bVal;
            try
            {
                bVal = hit.BoolGetter(target);
            }
            catch (Exception e)
            {
                BaroTurboPlugin.LogWarning("Error in SerializableProperty.GetValue: " + e.Message);
                bVal = false;
            }
            bool equals = bVal == meta.BoolValue;
            return meta.IsNotEquals ? !equals : equals;
        }

        return PropertyMatchesRequirementFast(pc, meta, target, hit.Property);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PropertyMatchesRequirementFast(
        PropertyConditional pc,
        CondMeta meta,
        ISerializableEntity target,
        SerializableProperty property)
    {
        Type type = property.PropertyType;

        if (type == typeof(float) || type == typeof(int))
        {
            float floatValue = TryGetCompiledFloatValue(property, target, out float compiledVal)
                ? compiledVal
                : property.GetFloatValue(target);
            return NumberMatchesRequirementFast(meta, pc.ComparisonOperator, floatValue);
        }

        switch (pc.ComparisonOperator)
        {
            case PropertyConditional.ComparisonOperatorType.Equals:
            case PropertyConditional.ComparisonOperatorType.NotEquals:
                bool equals;
                if (type == typeof(bool))
                {
                    equals = property.GetBoolValue(target) == meta.BoolValue;
                }
                else
                {
                    object? value = property.GetValue(target);
                    equals = value == null
                        ? pc.AttributeValue.Equals("null", StringComparison.OrdinalIgnoreCase)
                        : (value.ToString() ?? "").Equals(pc.AttributeValue);
                }
                return meta.IsNotEquals ? !equals : equals;

            default:
                BaroTurboPlugin.LogWarning(
                    "Couldn't compare " + pc.AttributeValue + " (" + pc.AttributeValue.GetType() + ") to property \"" + property.Name + "\" (" + type + ")!");
                return false;
        }
    }

    private static Func<object, bool>? BuildBoolGetter(PropertyInfo propInfo)
    {
        if (propInfo.PropertyType != typeof(bool))
        {
            return null;
        }

        MethodInfo? getter = propInfo.GetGetMethod(nonPublic: true);
        if (getter == null || getter.IsStatic || getter.GetParameters().Length != 0)
        {
            return null;
        }

        Type? declaringType = propInfo.DeclaringType;
        if (declaringType == null || declaringType.IsValueType)
        {
            return null;
        }

        try
        {
            var dm = new DynamicMethod(
                "BaroTurbo_GetBool_" + propInfo.Name,
                typeof(bool),
                new[] { typeof(object) },
                declaringType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, declaringType);
            il.Emit(getter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, getter);
            il.Emit(OpCodes.Ret);
            return (Func<object, bool>)dm.CreateDelegate(typeof(Func<object, bool>));
        }
        catch
        {
            return null;
        }
    }

    private static Func<object, float>? BuildFloatGetter(PropertyInfo propInfo)
    {
        Type propType = propInfo.PropertyType;
        if (propType != typeof(float) && propType != typeof(int))
        {
            return null;
        }

        MethodInfo? getter = propInfo.GetGetMethod(nonPublic: true);
        if (getter == null || getter.IsStatic || getter.GetParameters().Length != 0)
        {
            return null;
        }

        Type? declaringType = propInfo.DeclaringType;
        if (declaringType == null || declaringType.IsValueType)
        {
            return null;
        }

        try
        {
            var dm = new DynamicMethod(
                "BaroTurbo_GetFloat_" + propInfo.Name,
                typeof(float),
                new[] { typeof(object) },
                declaringType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, declaringType);
            il.Emit(getter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, getter);
            if (propType == typeof(int))
            {
                il.Emit(OpCodes.Conv_R4);
            }
            il.Emit(OpCodes.Ret);
            return (Func<object, float>)dm.CreateDelegate(typeof(Func<object, float>));
        }
        catch
        {
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetCompiledFloatValue(SerializableProperty prop, object? parentObject, out float value)
    {
        PropertyInfo? propInfo = prop.PropertyInfo;
        if (parentObject == null || propInfo == null)
        {
            value = 0.0f;
            return true;
        }

        if (!floatGetterCache.TryGetValue(propInfo, out Func<object, float>? getter))
        {
            getter = BuildFloatGetter(propInfo);
            floatGetterCache.TryAdd(propInfo, getter);
        }

        if (getter == null)
        {
            value = 0.0f;
            return false;
        }

        try
        {
            CompiledFloatGets++;
            value = getter(parentObject);
            return true;
        }
        catch (Exception e)
        {
            BaroTurboPlugin.LogWarning("Error in SerializableProperty.GetValue: " + e.Message);
            value = 0.0f;
            return true;
        }
    }

    private static bool Pre_SerializableProperty_GetFloatValue(SerializableProperty __instance, object parentObject, ref float __result)
    {
        if (TryGetCompiledFloatValue(__instance, parentObject, out float val))
        {
            __result = val;
            return false;
        }
        return true;
    }
}
