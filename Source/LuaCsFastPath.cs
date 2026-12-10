using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
#if CLIENT
using Microsoft.Xna.Framework.Input;
#endif

namespace BaroTurbo;

internal static class LuaCsFastPath
{
    internal static volatile bool Enabled = true;
    internal static volatile bool RoundActive = false;

    private static Harmony? boundHarmony;
    private static bool bound;
    private static bool luaCsDetected;
    private static int boundMethodCount;
    private static string bindStatus = "Not initialized";
    private static int luaCsAssemblyCount;

    private static Type? harmonyEventPatchesType;
    private static Type? eventServiceType;
    private static FieldInfo? eventServiceField;
    private static FieldInfo? subscribersField;
    private static FieldInfo? legacySubscribersField;
    private static PropertyInfo? keyTypeNameProp;
    private static MethodInfo? eventServiceCallMethod;
    private static Action<object, string, object[]>? eventServiceCallDelegate;
    private static AccessTools.FieldRef<Connection, HashSet<Wire>>? connectionWiresRef;
    private static AccessTools.FieldRef<Connection, bool>? connectionEnumeratingWiresRef;
    private static AccessTools.FieldRef<Connection, HashSet<Wire>>? connectionRemovedWiresRef;
    private static AccessTools.FieldRef<Item, List<ItemComponent>>? itemComponentsRef;
    private static AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]>? inventorySlotsRef;
    private static AccessTools.FieldRef<Inventory.ItemSlot, List<Item>>? itemSlotItemsRef;
    private static AccessTools.FieldRef<Reactor, float>? reactorMeltdownTimerRef;
#if CLIENT
    private static AccessTools.FieldRef<CharacterInventory, Dictionary<InvSlotType, List<Inventory.ItemSlot>>>? charInvSlotsByTypeRef;
    private static AccessTools.FieldRef<Camera, float>? cameraGlobalZoomScaleRef;
    private static Func<bool>? debugConsoleIsOpenGetter;
#endif

    private static object? lastEventService;
    private static volatile bool cacheDirty = true;
    private static int refreshTickCounter;

    private sealed class FastGuardEntry
    {
        public readonly int ExpectedCount;
        public readonly Func<bool>? GlobalGuard;
        public readonly Func<object?, bool>? InstanceGuard;
        public readonly Func<object?, bool>? Arg0Guard;

        public FastGuardEntry(
            int expectedCount,
            Func<bool>? globalGuard,
            Func<object?, bool>? instanceGuard,
            Func<object?, bool>? arg0Guard = null)
        {
            ExpectedCount = expectedCount;
            GlobalGuard = globalGuard;
            InstanceGuard = instanceGuard;
            Arg0Guard = arg0Guard;
        }
    }

    private sealed class CompatFastGuardEntry
    {
        public readonly MethodBase TargetMethod;
        public readonly object Callbacks;
        public readonly Func<object, int> GetCount;
        public readonly int ExpectedCount;
        public readonly Func<object?, bool> Guard;

        public CompatFastGuardEntry(
            MethodBase targetMethod,
            object callbacks,
            Func<object, int> getCount,
            int expectedCount,
            Func<object?, bool> guard)
        {
            TargetMethod = targetMethod;
            Callbacks = callbacks;
            GetCount = getCount;
            ExpectedCount = expectedCount;
            Guard = guard;
        }
    }

    private readonly struct UcTrackedReactorEntry
    {
        public readonly Item Item;
        public readonly Reactor Reactor;
        public readonly float CachedCondition;
        public readonly bool CachedLive;

        public UcTrackedReactorEntry(Item item, Reactor reactor, float cachedCondition, bool cachedLive)
        {
            Item = item;
            Reactor = reactor;
            CachedCondition = cachedCondition;
            CachedLive = cachedLive;
        }
    }

    private delegate bool NextTableEntryDelegate(object table, ref object? keyDv, out object? valDv);
    private delegate bool TryPluginMgmtGetTypeDelegate(string fullName, out Type? type);

    private struct LuaPatchSlot
    {
        public ICollection? Callbacks;
        public FastGuardEntry? Guard;
    }

    private static readonly object wrongTypeSentinel = new();
    private static readonly FieldInfo wrongTypeSentinelField =
        typeof(LuaCsFastPath).GetField(nameof(wrongTypeSentinel), BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly record struct MoonSharpTypeCodes(
        int Nil,
        int Void,
        int Boolean,
        int Number,
        int UserData);

    private sealed class MoonSharpReaders
    {
        public readonly WeakReference<Type> ScriptTypeRef;
        public readonly WeakReference<Type> ClosureTypeRef;
        private readonly MoonSharpTypeCodes typeCodes;

        public required Func<object, object?> GetGlobals { get; init; }
        public required Func<object, int, object?> GetUpvalue { get; init; }
        public required Func<object, int> GetTypeCode { get; init; }
        public required Func<object, bool> GetBoolean { get; init; }
        public required Func<object, object?> GetTable { get; init; }
        public required Func<object, object?> GetMetaTable { get; init; }
        public required Func<object, string, object?> RawGet { get; init; }

        public Func<object, double>? GetNumber { get; init; }
        public Func<object, int>? GetTableLen { get; init; }
        public Func<object, object?>? GetUserDataObject { get; init; }
        public Func<object, object?>? GetFunction { get; init; }
        public Func<object, bool>? IsTableEmpty { get; init; }
        public Func<object, double, bool>? CanDecrementDynValueIfAbove { get; init; }
        public Func<object, double, bool>? TryDecrementDynValueIfAbove { get; init; }
        public Action<object, string, double>? SetTableFieldNumber { get; init; }
        public NextTableEntryDelegate? NextTableEntry { get; init; }
        public Func<DateTime>? GetOsClockTime0 { get; init; }
        public Func<object, int, int, bool>? TryIncrementUpvalueCounterSkipMod { get; init; }

        public bool HasNumberReader => GetNumber != null;
        public bool HasTableLenReader => GetTableLen != null;
        public bool HasUserDataReader => GetUserDataObject != null;
        public bool HasFunctionReader => GetFunction != null;
        public bool HasTableEmptyCheck => IsTableEmpty != null;
        public bool HasDecrementHelper => TryDecrementDynValueIfAbove != null && CanDecrementDynValueIfAbove != null;
        public bool HasTableIterator => NextTableEntry != null;
        public bool HasOsClockTime0 => GetOsClockTime0 != null;

        public MoonSharpReaders(Type scriptType, Type closureType, MoonSharpTypeCodes typeCodes)
        {
            ScriptTypeRef = new WeakReference<Type>(scriptType);
            ClosureTypeRef = new WeakReference<Type>(closureType);
            this.typeCodes = typeCodes;
        }

        public bool Matches(Type scriptType, Type closureType) =>
            ScriptTypeRef.TryGetTarget(out Type? st) &&
            ReferenceEquals(st, scriptType) &&
            ClosureTypeRef.TryGetTarget(out Type? ct) &&
            ReferenceEquals(ct, closureType);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsDynValueFalsy(object? dv)
        {
            if (dv == null) { return true; }
            int dt = GetTypeCode(dv);
            return dt == typeCodes.Nil || dt == typeCodes.Void || (dt == typeCodes.Boolean && !GetBoolean(dv));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private object? GetPlainUpvalueTable(object closure, int index)
        {
            object? dv = GetUpvalue(closure, index);
            if (dv == null || ReferenceEquals(dv, wrongTypeSentinel)) { return null; }
            object? tbl = GetTable(dv);
            return tbl != null && GetMetaTable(tbl) == null ? tbl : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private object? GetPlainGlobalSubTable(object script, string globalName)
        {
            object? globals = GetGlobals(script);
            if (globals == null || GetMetaTable(globals) != null) { return null; }
            object? subDv = RawGet(globals, globalName);
            if (subDv == null) { return null; }
            object? subTbl = GetTable(subDv);
            return subTbl != null && GetMetaTable(subTbl) == null ? subTbl : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueNil(object closure, int index)
        {
            object? dv = GetUpvalue(closure, index);
            if (ReferenceEquals(dv, wrongTypeSentinel)) { return false; }
            if (dv == null) { return true; }
            int dt = GetTypeCode(dv);
            return dt == typeCodes.Nil || dt == typeCodes.Void;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueFalsy(object closure, int index)
        {
            object? dv = GetUpvalue(closure, index);
            if (ReferenceEquals(dv, wrongTypeSentinel)) { return false; }
            return IsDynValueFalsy(dv);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueTableFieldFalsy(object closure, int index, string field)
        {
            object? tbl = GetPlainUpvalueTable(closure, index);
            return tbl != null && IsDynValueFalsy(RawGet(tbl, field));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueTableEmpty(object closure, int index) =>
            IsTableEmpty is { } isEmpty && GetPlainUpvalueTable(closure, index) is { } tbl && isEmpty(tbl);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsGlobalSubTableFieldFalsy(object script, string globalName, string field)
        {
            object? subTbl = GetPlainGlobalSubTable(script, globalName);
            return subTbl != null && IsDynValueFalsy(RawGet(subTbl, field));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsTableKeyFalsy(object table, string key) =>
            GetMetaTable(table) == null && IsDynValueFalsy(RawGet(table, key));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueNumberZero(object closure, int index)
        {
            if (GetNumber is not { } getNum) { return false; }
            object? dv = GetUpvalue(closure, index);
            return dv != null && !ReferenceEquals(dv, wrongTypeSentinel) && GetTypeCode(dv) == typeCodes.Number && getNum(dv) == 0.0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueNumberLeZero(object closure, int index)
        {
            if (GetNumber is not { } getNum) { return false; }
            object? dv = GetUpvalue(closure, index);
            return dv != null && !ReferenceEquals(dv, wrongTypeSentinel) && GetTypeCode(dv) == typeCodes.Number && getNum(dv) <= 0.0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueNumberGreaterThan(object closure, int index, double threshold)
        {
            if (GetNumber is not { } getNum) { return false; }
            object? dv = GetUpvalue(closure, index);
            return dv != null && !ReferenceEquals(dv, wrongTypeSentinel) && GetTypeCode(dv) == typeCodes.Number && getNum(dv) > threshold;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueTableFieldNumberZero(object closure, int index, string field)
        {
            if (GetNumber is not { } getNum) { return false; }
            object? tbl = GetPlainUpvalueTable(closure, index);
            if (tbl == null) { return false; }
            object? dv = RawGet(tbl, field);
            return dv != null && GetTypeCode(dv) == typeCodes.Number && getNum(dv) == 0.0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueTableSubTableLenZero(object closure, int index, string field)
        {
            if (GetTableLen is not { } getLen) { return false; }
            object? tbl = GetPlainUpvalueTable(closure, index);
            if (tbl == null) { return false; }
            object? subDv = RawGet(tbl, field);
            if (subDv == null) { return false; }
            object? subTbl = GetTable(subDv);
            return subTbl != null && GetMetaTable(subTbl) == null && getLen(subTbl) == 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueUserDataSameRef(object closure, int index, object? expected)
        {
            if (GetUserDataObject is not { } getUdObj) { return false; }
            object? dv = GetUpvalue(closure, index);
            if (ReferenceEquals(dv, wrongTypeSentinel)) { return false; }
            if (expected == null)
            {
                if (dv == null) { return true; }
                int dt = GetTypeCode(dv);
                if (dt == typeCodes.Nil || dt == typeCodes.Void) { return true; }
                return dt == typeCodes.UserData && getUdObj(dv) == null;
            }
            return dv != null && GetTypeCode(dv) == typeCodes.UserData && ReferenceEquals(getUdObj(dv), expected);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsGlobalSubTableFieldSameObject(object script, string globalName, string field, object expected)
        {
            if (GetFunction is not { } getFn) { return false; }
            object? subTbl = GetPlainGlobalSubTable(script, globalName);
            if (subTbl == null) { return false; }
            object? dv = RawGet(subTbl, field);
            return dv != null && ReferenceEquals(getFn(dv), expected);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsUpvalueNumberGreaterOrEqual(object closure, int index, double threshold)
        {
            if (GetNumber is not { } getNum) { return false; }
            object? dv = GetUpvalue(closure, index);
            return dv != null && !ReferenceEquals(dv, wrongTypeSentinel) && GetTypeCode(dv) == typeCodes.Number && getNum(dv) >= threshold;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsGlobalFalsy(object script, string globalName)
        {
            object? globals = GetGlobals(script);
            if (globals == null || GetMetaTable(globals) != null) { return false; }
            return IsDynValueFalsy(RawGet(globals, globalName));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsGlobalTruthy(object script, string globalName)
        {
            object? globals = GetGlobals(script);
            if (globals == null || GetMetaTable(globals) != null) { return false; }
            return !IsDynValueFalsy(RawGet(globals, globalName));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public object? GetGlobalUserDataObject(object script, string globalName)
        {
            if (GetUserDataObject is not { } getUdObj) { return null; }
            object? globals = GetGlobals(script);
            if (globals == null || GetMetaTable(globals) != null) { return null; }
            object? dv = RawGet(globals, globalName);
            return dv != null && GetTypeCode(dv) == typeCodes.UserData ? getUdObj(dv) : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsGlobalSubTableFieldNilOrEmptyTable(object script, string globalName, string field)
        {
            if (IsTableEmpty is not { } isEmpty) { return false; }
            object? subTbl = GetPlainGlobalSubTable(script, globalName);
            if (subTbl == null) { return false; }
            object? dv = RawGet(subTbl, field);
            if (dv == null) { return true; }
            int dt = GetTypeCode(dv);
            if (dt == typeCodes.Nil || dt == typeCodes.Void) { return true; }
            object? tbl = GetTable(dv);
            return tbl != null && isEmpty(tbl);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public object? GetPlainGlobalSubTableFieldTable(object script, string globalName, string field)
        {
            object? subTbl = GetPlainGlobalSubTable(script, globalName);
            if (subTbl == null) { return null; }
            object? dv = RawGet(subTbl, field);
            if (dv == null) { return null; }
            object? tbl = GetTable(dv);
            return tbl != null && GetMetaTable(tbl) == null ? tbl : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryDecrementGlobalSubTableFieldIfAbove(object script, string globalName, string field, double minExclusive)
        {
            if (TryDecrementDynValueIfAbove is not { } tryDec) { return false; }
            object? subTbl = GetPlainGlobalSubTable(script, globalName);
            if (subTbl == null) { return false; }
            object? dv = RawGet(subTbl, field);
            if (dv == null) { return false; }
            if (tryDec(dv, minExclusive)) { return true; }
            if (SetTableFieldNumber is { } setField && GetNumber is { } getNum && GetTypeCode(dv) == typeCodes.Number)
            {
                double cur = getNum(dv);
                if (cur > minExclusive && cur < 9007199254740992.0)
                {
                    setField(subTbl, field, cur - 1.0);
                    return true;
                }
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryDecrementUpvalueIfAbove(object closure, int index, double minExclusive)
        {
            if (TryDecrementDynValueIfAbove is not { } tryDec) { return false; }
            object? dv = GetUpvalue(closure, index);
            return dv != null && !ReferenceEquals(dv, wrongTypeSentinel) && tryDec(dv, minExclusive);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryDecrementTwoUpvaluesIfBothAbove(object closure, int idxA, int idxB, double minExclusive)
        {
            if (CanDecrementDynValueIfAbove is not { } canDec || TryDecrementDynValueIfAbove is not { } tryDec) { return false; }
            object? dvA = GetUpvalue(closure, idxA);
            if (dvA == null || ReferenceEquals(dvA, wrongTypeSentinel) || !canDec(dvA, minExclusive)) { return false; }
            object? dvB = GetUpvalue(closure, idxB);
            if (dvB == null || ReferenceEquals(dvB, wrongTypeSentinel) || !canDec(dvB, minExclusive)) { return false; }
            return tryDec(dvA, minExclusive) && tryDec(dvB, minExclusive);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetNextTableEntry(object table, ref object? keyDv, out object? valDv)
        {
            if (NextTableEntry is not { } nextEntry)
            {
                keyDv = null;
                valDv = null;
                return false;
            }
            return nextEntry(table, ref keyDv, out valDv);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public object? GetDynValueUserDataObject(object? dv)
        {
            if (dv == null || GetUserDataObject is not { } getUdObj) { return null; }
            return GetTypeCode(dv) == typeCodes.UserData ? getUdObj(dv) : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public object? GetPlainDynValueTable(object? dv)
        {
            if (dv == null) { return null; }
            object? tbl = GetTable(dv);
            return tbl != null && GetMetaTable(tbl) == null ? tbl : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetTableFieldNumber(object table, string key, out double val)
        {
            val = 0.0;
            if (GetNumber is not { } getNum || GetMetaTable(table) != null) { return false; }
            object? dv = RawGet(table, key);
            if (dv == null) { return true; }
            int dt = GetTypeCode(dv);
            if (dt == typeCodes.Nil || dt == typeCodes.Void) { return true; }
            if (dt == typeCodes.Number)
            {
                val = getNum(dv);
                return true;
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double GetOsClockSeconds()
        {
            if (GetOsClockTime0 is not { } getTime0) { return double.PositiveInfinity; }
            double elapsed = (DateTime.UtcNow - getTime0()).TotalSeconds;
            return elapsed > 0.0 ? elapsed : 0.0;
        }
    }

    private static Type? luaPatcherServiceType;
    private static FieldInfo? luaPatcherInstanceField;
    private static FieldInfo? luaPatcherRegisteredPatchesField;
    private static FieldInfo? luaPatcherCompatPostfixField;
    private static PropertyInfo? patchedMethodPrefixMethodProp;
    private static PropertyInfo? patchedMethodPostfixMethodProp;
    private static PropertyInfo? patchedMethodPrefixesProp;
    private static PropertyInfo? patchedMethodPostfixesProp;
    private static PropertyInfo? methodKeyModuleHandleProp;
    private static PropertyInfo? methodKeyMetadataTokenProp;
    private static PropertyInfo? luaCsPatchIdentifierProp;
    private static PropertyInfo? luaCsPatchFuncProp;
    private static MethodInfo? hookLuaCsPatchMethod;
    private static MethodInfo? compatHookSetCountGetter;
    private static Func<object, int>? compatHookSetCountDelegate;
    private static int compatHookAfterValue = -1;
    private static bool hookLuaCsPatchTranspiled;
    private static readonly ConditionalWeakTable<MethodBase, string?[]> hookParamNamesCache = new();
    private static object? lastLuaPatcherInstance;
    private static volatile bool luaPatcherDirty = true;
    private static readonly object luaPatcherSyncLock = new();
    private static readonly HashSet<MethodBase> patchedLuaMethods = new();
    private static readonly Dictionary<RuntimeMethodHandle, (int SlotId, bool IsPrefix)> luaPatchMethodSlots = new();
    private static volatile LuaPatchSlot[] luaPatchSlots = Array.Empty<LuaPatchSlot>();
    private static int luaPatchSlotCount;
    private static int wrappedLuaPatchSides;
    private static int activeFastGuardCount;
    private static volatile CompatFastGuardEntry? compatControlLocalPlayerGuard;

    private static MethodInfo? itemExtGetComponentStringMethod;
    private static TryPluginMgmtGetTypeDelegate? pluginMgmtTryGetTypeDelegate;
    private static bool itemExtGetComponentStringPatched;
    private static readonly ConcurrentDictionary<string, Type?> itemComponentTypeCache = new(StringComparer.Ordinal);

    private static MethodInfo? luaUserDataMakeFieldAccessibleMethod;
    private static Func<object?, string?, bool>? isFieldAlreadyAccessibleDelegate;
    private static bool makeFieldAccessiblePatched;

    private static readonly Identifier reactorTagIdentifier = new("reactor");
    private static readonly Identifier effectReactorCriticalIdentifier = new("effect_reactorcritical");
    private const float UcMinSafeMeltdownDelay = 1.0f;
    private const float UcReactorWarningConditionThreshold = 55f;
    private const float UcReactorConditionJumpThreshold = 4.0f;
    private const float UcReactorLiveThreshold = 1.0f;

    private static MoonSharpReaders? moonSharpReaders;
    private static Func<bool>? cachedUcFastSkipGuard;
    private static WeakReference<object>? cachedUcScriptRef;
    private static WeakReference<object>? cachedUcSourceRef;

    private static MethodInfo? luaCsTimerOnUpdateMethod;
    private static Func<object, object?>? luaCsTimerGetList;
    private static Func<object, double>? luaCsTimerGetFirstExecTime;
    private static bool luaCsTimerPatched;

    private static Type? thinkWrapperType;
    private static MethodInfo? thinkWrapperOnUpdateMethod;
    private static FieldInfo? luaWrapperFuncsField;
    private static bool thinkWrapperPatched;
    private static readonly ConditionalWeakTable<object, Func<bool>> thinkWrapperGuards = new();
    private static readonly object thinkGuardSyncLock = new();
    private static volatile int activeThinkGuardCount;
    private static volatile bool thinkGuardsDirty = true;
    private static int lastThinkSubCount = -1;

#if CLIENT
    private static readonly Identifier periscopeIdentifier = new("periscope");

    // Verified in Real Sonar (2936760984/Lua/soundvolume.lua:21-38):
    // SoundPlayer.PlaySound prefix only scales volume when sound.Filename contains one of these 9 case-sensitive strings.
    private static readonly string[] realSonarVolumeSubstrings =
    {
        "sonarPingWater",
        "sonarTailWater",
        "sonarPingAir",
        "sonarTailAir",
        "sonarPingSuit",
        "sonarTailSuit",
        "Tinnitus",
        "sonarDistortion",
        "sonarAmbience",
    };

    private static readonly object boxedTrue = true;
    private static readonly object boxedFalse = false;
    private static readonly ConditionalWeakTable<Barotrauma.Sounds.Sound, object> realSonarSoundMatchCache = new();

    internal static bool IsRealSonarVolumeSoundName(string? name)
    {
        if (string.IsNullOrEmpty(name)) { return false; }
        for (int i = 0; i < realSonarVolumeSubstrings.Length; i++)
        {
            if (name.Contains(realSonarVolumeSubstrings[i], StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static readonly Func<object?, bool> realSonarSoundVolumeFastSkipGuard = static arg0 =>
    {
        if (arg0 == null) { return true; }
        if (arg0 is not Barotrauma.Sounds.Sound sound) { return false; }
        if (realSonarSoundMatchCache.TryGetValue(sound, out object? cached))
        {
            return ReferenceEquals(cached, boxedFalse);
        }
        string? fn = sound.Filename;
        if (fn == null) { return false; }
        bool matches = IsRealSonarVolumeSoundName(fn);
        realSonarSoundMatchCache.AddOrUpdate(sound, matches ? boxedTrue : boxedFalse);
        return !matches;
    };

    private static readonly Func<bool> limbHotkeysFastSkipGuard = static () =>
        CharacterHealth.OpenHealthWindow == null || GUI.KeyboardDispatcher?.Subscriber != null;

    private static readonly Func<object?, bool> unconsciousHealthbarsFastSkipGuard = static instance =>
        instance is Character c &&
        c.Params != null &&
        c.CharacterHealth != null &&
        (!c.Params.ShowHealthBar || c.IsDead || !(c.CharacterHealth.DisplayedVitality <= 0.0f));

    private static readonly Func<bool> gunnerOverlayFastSkipGuard = static () =>
    {
        Character? controlled = Character.Controlled;
        if (controlled == null || controlled.IsDead) { return true; }
        Item? selected = controlled.SelectedItem;
        if (selected == null) { return true; }
        return selected.Prefab != null && selected.Prefab.Identifier != periscopeIdentifier;
    };

    private static readonly Func<object?, bool> enhancedImmersionControlLocalPlayerGuard = static instance =>
    {
        if (GUI.PauseMenuOpen || (debugConsoleIsOpenGetter != null && debugConsoleIsOpenGetter())) { return true; }
        if (instance is not Character c) { return false; }
        Item? sel = c.SelectedItem;
        if (sel != null && sel.HasTag(periscopeIdentifier)) { return false; }
        return !PlayerInput.SecondaryMouseButtonHeld();
    };
#endif

    // Verified frozen-only prefixes from Unforeseen Consequences (3810833207/Lua/Scripts/shared.lua:319-371).
    // Excludes client.lua hooks (uc.soundupdate, uc.camblock*, uc.camfix*) which run even when UC.Frozen is false.
    private static readonly HashSet<string> ucFrozenOnlyPatchIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "uc.gamesessionupdate",
        "uc.mapentityupdateall",
        "uc.characterupdateall",
        "uc.characterupdateanimall",
        "uc.statuseffectupdateall",
        "uc.ragdollupdateall",
        "uc.submarineupdate",
        "uc.levelupdate",
        "uc.eventmanagerupdate",
        "uc.gamescreenupdate",
        "uc.particlemanagerupdate",
        "uc.getafflictionoverlaymultiplier",
        "uc.getscreenblurstrength",
        "uc.getscreendistortstrength",
        "uc.getradialdistortstrength",
        "uc.getchromaticaberrationstrength",
        "uc.getscreengrainstrength",
    };

    // Fast-path flags (all lowercased IEvent type names as stored by EventService.TypeStringKey)
    private static volatile bool hasSignalReceived;
    private static volatile bool hasAfflictionUpdate;
    private static volatile bool hasGapOxygenUpdate;
    private static volatile bool hasApplyAffliction;
    private static volatile bool hasApplyDamage;
    private static volatile bool hasDamageLimb;
    private static volatile bool hasWifiTransmit;
    private static volatile bool hasItemUse;
    private static volatile bool hasItemSecondaryUse;
    private static volatile bool hasPutItem;
    private static volatile bool hasItemSwap;
    private static volatile bool hasRawNetMsg;
    private static volatile bool hasKeyUpdate;

    // Immutable snapshots swapped atomically on refresh (zero-lock reads on hot path)
    private static volatile HashSet<Identifier> signalReceivedIds = new();
    private static volatile Dictionary<Identifier, string> signalEventNames = new();
    private static volatile HashSet<Identifier> statusEffectApplyIds = new();

    private static string cachedSubscriberSummary = "LuaCs not detected";

    // Diagnostic counters (reset per baroperf capture or read by baroturbo status)
    internal static long SkippedSendSignal;
    internal static long SkippedStatusEffect;
    internal static long SkippedAfflictionUpdate;
    internal static long SkippedGapOxygen;
    internal static long SkippedRawNetMsg;
    internal static long SkippedOtherEvents;
    internal static long SkippedEmptyLuaPatchSides;
    internal static long SkippedFastGuardLuaPatches;
    internal static long SkippedLuaCsTimers;
    internal static long SkippedThinkHooks;
    internal static long FastItemGetComponentStringHits;
    internal static long SkippedRedundantMakeFieldAccessible;

    private const string SignalPrefix = "signalreceived.";
    private const string StatusEffectPrefix = "statuseffect.apply.";

    public static bool IsBound => bound;
    public static bool LuaCsDetected => luaCsDetected;
    public static int BoundMethodCount => boundMethodCount;
    public static string BindStatus => bound
        ? $"Bound ({boundMethodCount} hooks, luaPatchWrapped={wrappedLuaPatchSides}, fastGuards={activeFastGuardCount}, thinkGuards={activeThinkGuardCount}, hookParamCache={(hookLuaCsPatchTranspiled ? "ON" : "OFF")}, getCompCache={(itemExtGetComponentStringPatched ? "ON" : "OFF")}, makeFieldGuard={(makeFieldAccessiblePatched ? "ON" : "OFF")}, timerSkip={(luaCsTimerPatched ? "ON" : "OFF")}, thinkWrap={(thinkWrapperPatched ? "ON" : "OFF")}, plcAsms={luaCsAssemblyCount})"
        : bindStatus;
    public static string CompactBindStatus => bound
        ? $"Bound ({boundMethodCount} hooks, fast={activeFastGuardCount}, think={activeThinkGuardCount})"
        : bindStatus;

    public static void ResetCounters()
    {
        Interlocked.Exchange(ref SkippedSendSignal, 0);
        Interlocked.Exchange(ref SkippedStatusEffect, 0);
        Interlocked.Exchange(ref SkippedAfflictionUpdate, 0);
        Interlocked.Exchange(ref SkippedGapOxygen, 0);
        Interlocked.Exchange(ref SkippedRawNetMsg, 0);
        Interlocked.Exchange(ref SkippedOtherEvents, 0);
        Interlocked.Exchange(ref SkippedEmptyLuaPatchSides, 0);
        Interlocked.Exchange(ref SkippedFastGuardLuaPatches, 0);
        Interlocked.Exchange(ref SkippedLuaCsTimers, 0);
        Interlocked.Exchange(ref SkippedThinkHooks, 0);
        Interlocked.Exchange(ref FastItemGetComponentStringHits, 0);
        Interlocked.Exchange(ref SkippedRedundantMakeFieldAccessible, 0);
    }

    public static void MarkDirty()
    {
        cacheDirty = true;
        luaPatcherDirty = true;
        thinkGuardsDirty = true;
    }

    private static void ClearThirdPartyGuardCaches()
    {
        ClearThinkGuardEntriesOnly();
        lock (luaPatcherSyncLock)
        {
            cachedUcFastSkipGuard = null;
            cachedUcScriptRef = null;
            cachedUcSourceRef = null;
            compatControlLocalPlayerGuard = null;
#if CLIENT
            realSonarSoundMatchCache.Clear();
#endif
            LuaPatchSlot[] slots = luaPatchSlots;
            int limit = Math.Min(luaPatchSlotCount, slots.Length);
            for (int i = 0; i < limit; i++)
            {
                slots[i].Guard = null;
            }
            activeFastGuardCount = 0;
            luaPatcherDirty = true;
        }
    }

    internal static void InvalidateThirdPartyGuards()
    {
        ClearThirdPartyGuardCaches();
        cacheDirty = true;
    }

    internal static void SyncThirdPartyGuardsIfBound()
    {
        if (!bound || !Enabled) { return; }
        RefreshCacheIfNeeded(force: true);
        SyncLuaPatcherEmptySides(force: true);
    }

    public static string GetSubscriberSummary()
    {
        if (!luaCsDetected) { return "LuaCs not detected"; }
        RefreshCacheIfNeeded(force: true);
        SyncLuaPatcherEmptySides(force: false);
        return $"{cachedSubscriberSummary} | LuaPatches(wrapped={wrappedLuaPatchSides}, emptyPatchSides={SkippedEmptyLuaPatchSides:N0}, fastGuards={activeFastGuardCount}, fastGuardSkips={SkippedFastGuardLuaPatches:N0}, thinkGuards={activeThinkGuardCount}, thinkSkips={SkippedThinkHooks:N0}, timerSkips={SkippedLuaCsTimers:N0})";
    }

    public static void TryBind(Harmony harmony)
    {
        boundHarmony = harmony;
        Type? liveHpType = FindLiveHarmonyEventPatchesType(out int asmCount);
        luaCsAssemblyCount = asmCount;

        if (liveHpType == null)
        {
            if (!bound)
            {
                luaCsDetected = false;
                bindStatus = asmCount > 0 ? "LuaCs pending initialization" : "LuaCs not loaded";
            }
            return;
        }

        if (bound && ReferenceEquals(harmonyEventPatchesType, liveHpType))
        {
            return;
        }

        if (bound)
        {
            try { harmony.UnpatchSelf(); } catch { }
            ClearPatcherState(unpatchFromHarmony: false, clearHookPatch: true);
            ClearItemExtensionsState(unpatchFromHarmony: false);
            ClearMakeFieldAccessibleState(unpatchFromHarmony: false);
            ClearTimerState(unpatchFromHarmony: false);
            ClearThinkGuardState(unpatchFromHarmony: false);
            bound = false;
            boundMethodCount = 0;
            lastEventService = null;
            eventServiceCallDelegate = null;
            SetAllConservativeTrue();
        }

        harmonyEventPatchesType = liveHpType;
        eventServiceType = liveHpType.Assembly.GetType("Barotrauma.LuaCs.EventService", throwOnError: false);

        if (eventServiceType == null)
        {
            luaCsDetected = false;
            bindStatus = "LuaCs EventService not found in live assembly";
            return;
        }

        luaCsDetected = true;

        eventServiceField = harmonyEventPatchesType.GetField("_eventService", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        subscribersField = eventServiceType.GetField("_subscribers", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        legacySubscribersField = eventServiceType.GetField("_luaLegacyEventsSubscribers", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        eventServiceCallMethod = null;
        eventServiceCallDelegate = null;
        foreach (MethodInfo m in eventServiceType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
        {
            if (m.Name == "Call" && !m.IsGenericMethodDefinition && !m.IsGenericMethod)
            {
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(object[]))
                {
                    eventServiceCallMethod = m;
                    eventServiceCallDelegate = BuildEventServiceCallDelegate(eventServiceType, m);
                    break;
                }
            }
        }

        Type? keyType = eventServiceType.GetNestedType("TypeStringKey", BindingFlags.NonPublic | BindingFlags.Public);
        keyTypeNameProp = keyType?.GetProperty("TypeName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        connectionWiresRef = AccessTools.FieldRefAccess<Connection, HashSet<Wire>>("wires");
        try { connectionEnumeratingWiresRef = AccessTools.FieldRefAccess<Connection, bool>("enumeratingWires"); } catch { connectionEnumeratingWiresRef = null; }
        try { connectionRemovedWiresRef = AccessTools.FieldRefAccess<Connection, HashSet<Wire>>("removedWires"); } catch { connectionRemovedWiresRef = null; }
        try { itemComponentsRef = AccessTools.FieldRefAccess<Item, List<ItemComponent>>("components"); } catch { itemComponentsRef = null; }
        try { inventorySlotsRef = AccessTools.FieldRefAccess<Inventory, Inventory.ItemSlot[]>("slots"); } catch { inventorySlotsRef = null; }
        try { itemSlotItemsRef = AccessTools.FieldRefAccess<Inventory.ItemSlot, List<Item>>("items"); } catch { itemSlotItemsRef = null; }
        try { reactorMeltdownTimerRef = AccessTools.FieldRefAccess<Reactor, float>("meltDownTimer"); } catch { reactorMeltdownTimerRef = null; }
#if CLIENT
        try { charInvSlotsByTypeRef = AccessTools.FieldRefAccess<CharacterInventory, Dictionary<InvSlotType, List<Inventory.ItemSlot>>>("slotsByType"); } catch { charInvSlotsByTypeRef = null; }
        try { cameraGlobalZoomScaleRef = AccessTools.FieldRefAccess<Camera, float>("globalZoomScale"); } catch { cameraGlobalZoomScaleRef = null; }
        try
        {
            Type? dcType = typeof(Character).Assembly.GetType("Barotrauma.DebugConsole", throwOnError: false);
            MethodInfo? mDcIsOpen = dcType?.GetProperty("IsOpen", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetGetMethod(true);
            debugConsoleIsOpenGetter = mDcIsOpen != null ? (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), mDcIsOpen) : null;
        }
        catch
        {
            debugConsoleIsOpenGetter = null;
        }
#endif

        if (eventServiceField == null || subscribersField == null || legacySubscribersField == null || keyTypeNameProp == null)
        {
            bindStatus = "LuaCs version mismatch (missing expected internal fields)";
            return;
        }

        int patched = 0;

        // Patch non-generic EventService mutation methods to invalidate cache immediately on Hook.Add / Hook.Remove / Reset
        var invalidatePost = new HarmonyMethod(typeof(LuaCsFastPath), nameof(OnEventServiceMutated));
        PatchAllOverloads(harmony, eventServiceType, "Add", postfix: invalidatePost);
        PatchAllOverloads(harmony, eventServiceType, "Remove", postfix: invalidatePost);
        PatchAllOverloads(harmony, eventServiceType, "Unsubscribe", postfix: invalidatePost);
        PatchAllOverloads(harmony, eventServiceType, "ClearAllSubscribers", postfix: invalidatePost);
        PatchAllOverloads(harmony, eventServiceType, "Reset", postfix: invalidatePost);
        PatchAllOverloads(harmony, eventServiceType, "Dispose", postfix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(OnEventServiceDisposed)));

        // Also invalidate cache on HarmonyEventPatchesService.Reset / StartRound / EndRound
        var roundBoundaryPre = new HarmonyMethod(typeof(LuaCsFastPath), nameof(OnRoundBoundary));
        PatchAllOverloads(harmony, harmonyEventPatchesType, "Reset", postfix: invalidatePost);
        PatchAllOverloads(harmony, typeof(GameSession), "StartRound", prefix: roundBoundaryPre, postfix: invalidatePost);
        PatchAllOverloads(harmony, typeof(GameSession), "EndRound", prefix: roundBoundaryPre, postfix: invalidatePost);

        // Patch the hot HarmonyEventPatchesService hooks
        if (PatchMethod(harmony, harmonyEventPatchesType, "Connection_SendSignal_Post",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_Connection_SendSignal_Post))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "StatusEffect_Apply_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_StatusEffect_Apply_Pre))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "Affliction_Update_Post",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_Affliction_Update_Post))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "Gap_UpdateOxygen_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_Gap_UpdateOxygen_Pre))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "CharacterHealth_AddLimbAffliction_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_CharacterHealth_AddLimbAffliction_Pre))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "CharacterHealth_ApplyDamage_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_CharacterHealth_ApplyDamage_Pre))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "Character_DamageLimb_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_Character_DamageLimb_Pre))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "WifiComponent_TransmitSignal_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_WifiComponent_TransmitSignal_Pre))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "Item_Use_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_Item_Use_Pre))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "Item_SecondaryUse_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_Item_SecondaryUse_Pre))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "Inventory_PutItem_Prefix",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_Inventory_PutItem_Prefix))))
            patched++;

#if CLIENT
        if (PatchMethod(harmony, harmonyEventPatchesType, "GameClient_ReadDataMessage_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_RawNetMsg_Pre))))
            patched++;

        if (PatchMethod(harmony, harmonyEventPatchesType, "PlayerInput_Update_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_PlayerInput_Update_Pre))))
            patched++;
#else
        if (PatchMethod(harmony, harmonyEventPatchesType, "GameServer_ReadDataMessage_Pre",
            prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_RawNetMsg_Pre))))
            patched++;
#endif

        boundMethodCount = patched;
        bound = patched > 0;
        TryBindLuaPatcher(harmony, liveHpType.Assembly);
        TryBindItemExtensionsGetComponentString(harmony, liveHpType.Assembly);
        TryBindMakeFieldAccessibleGuard(harmony, liveHpType.Assembly);
        TryBindLuaCsTimer(harmony, liveHpType.Assembly);
        TryBindThinkWrapper(harmony, liveHpType.Assembly);
        bindStatus = bound
            ? "Bound"
            : "No matching LuaCs hooks found";
        cacheDirty = true;
        thinkGuardsDirty = true;
        RefreshCacheIfNeeded(force: true);
    }

    public static void OnTick(bool isRoundRunning)
    {
        RoundActive = isRoundRunning;
        refreshTickCounter++;

        // Detect late LuaCs load OR PluginLoadContext reload (where Harmony points at a newer live type
        // than the stale/leaked assembly we bound earlier).
        if (boundHarmony != null && (!bound || lastEventService == null || (refreshTickCounter & 63) == 0))
        {
            Type? live = FindLiveHarmonyEventPatchesType(out int asmCount);
            luaCsAssemblyCount = asmCount;
            if (live != null && (!bound || !ReferenceEquals(live, harmonyEventPatchesType)))
            {
                TryBind(boundHarmony);
            }
        }

        if (!bound || !isRoundRunning) { return; }

        // Periodic refresh every 15 ticks (~0.25s) catches generic C# Subscribe<T>/Unsubscribe<T> calls
        // that cannot be directly Harmony-patched as open generics, plus immediate invalidation on Lua Add/Remove.
        if (cacheDirty || lastEventService == null || (refreshTickCounter & 15) == 0)
        {
            RefreshCacheIfNeeded(force: false);
        }

        if (luaPatcherDirty || lastLuaPatcherInstance == null || (refreshTickCounter & 63) == 0)
        {
            SyncLuaPatcherEmptySides(force: false);
        }
    }

    internal static void OnUnpatched()
    {
        ClearPatcherState(unpatchFromHarmony: false, clearHookPatch: true);
        ClearItemExtensionsState(unpatchFromHarmony: false);
        ClearMakeFieldAccessibleState(unpatchFromHarmony: false);
        ClearTimerState(unpatchFromHarmony: false);
        ClearThinkGuardState(unpatchFromHarmony: false);
        Enabled = false;
        RoundActive = false;
        boundHarmony = null;
        bound = false;
        luaCsDetected = false;
        boundMethodCount = 0;
        bindStatus = "Not initialized";
        luaCsAssemblyCount = 0;

        harmonyEventPatchesType = null;
        eventServiceType = null;
        eventServiceField = null;
        subscribersField = null;
        legacySubscribersField = null;
        keyTypeNameProp = null;
        eventServiceCallMethod = null;
        eventServiceCallDelegate = null;
        connectionWiresRef = null;
        connectionEnumeratingWiresRef = null;
        connectionRemovedWiresRef = null;
        itemComponentsRef = null;
        inventorySlotsRef = null;
        itemSlotItemsRef = null;
        reactorMeltdownTimerRef = null;
#if CLIENT
        charInvSlotsByTypeRef = null;
        cameraGlobalZoomScaleRef = null;
        debugConsoleIsOpenGetter = null;
#endif
        lastEventService = null;
        cacheDirty = true;
        luaPatcherDirty = true;
        thinkGuardsDirty = true;
        refreshTickCounter = 0;

        ClearLuaPatcherMetadata();

        SetAllConservativeTrue();
        signalReceivedIds = new HashSet<Identifier>();
        signalEventNames = new Dictionary<Identifier, string>();
        statusEffectApplyIds = new HashSet<Identifier>();
        cachedSubscriberSummary = "LuaCs not detected";
    }

    internal static Type? GetLiveHarmonyEventPatchesType()
        => harmonyEventPatchesType ?? FindLiveHarmonyEventPatchesType(out _);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool CanBypassSignalLua(out HashSet<Identifier>? prefabSignalIds)
    {
        if (!luaCsDetected)
        {
            prefabSignalIds = null;
            return true;
        }
        if (!bound || !Enabled || !RoundActive || cacheDirty || hasSignalReceived)
        {
            prefabSignalIds = null;
            return false;
        }
        HashSet<Identifier>? sigIds = signalReceivedIds;
        if (sigIds == null)
        {
            prefabSignalIds = null;
            return false;
        }
        if (sigIds.Count == 0)
        {
            prefabSignalIds = null;
            return true;
        }
        if (signalEventNames != null && lastEventService != null && (eventServiceCallDelegate != null || eventServiceCallMethod != null))
        {
            prefabSignalIds = sigIds;
            return true;
        }
        prefabSignalIds = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void DispatchPrefabSignalHooks(Connection conn, Signal signal, HashSet<Identifier> sigIds, bool includeCircuitBox = false)
    {
        Dictionary<Identifier, string>? sigNames = signalEventNames;
        object? svc = lastEventService;
        if (sigNames == null || svc == null || (eventServiceCallDelegate == null && eventServiceCallMethod == null)) { return; }

        if (connectionWiresRef != null)
        {
            HashSet<Wire> wires = connectionWiresRef(conn);
            if (wires.Count > 0)
            {
                var enumRef = connectionEnumeratingWiresRef;
                var remRef = connectionRemovedWiresRef;
                bool prevEnumerating = false;
                if (enumRef != null)
                {
                    ref bool enumFlag = ref enumRef(conn);
                    prevEnumerating = enumFlag;
                    enumFlag = true;
                }
                try
                {
                    foreach (Wire wire in wires)
                    {
                        Connection? recipient = wire.OtherConnection(conn);
                        if (recipient?.Item?.Prefab == null) { continue; }
                        Identifier id = recipient.Item.Prefab.Identifier;
                        if (sigIds.Contains(id) && sigNames.TryGetValue(id, out string? eventName))
                        {
                            InvokeEventServiceCall(svc, eventName, new object[] { signal, recipient });
                        }
                        else
                        {
                            SkippedSendSignal++;
                        }
                    }
                }
                finally
                {
                    if (enumRef != null)
                    {
                        enumRef(conn) = prevEnumerating;
                    }
                    if (!prevEnumerating && remRef != null)
                    {
                        HashSet<Wire> removed = remRef(conn);
                        if (removed.Count > 0)
                        {
                            foreach (Wire rw in removed)
                            {
                                wires.Remove(rw);
                            }
                            removed.Clear();
                        }
                    }
                }
            }
        }
        else
        {
            foreach (Wire wire in conn.Wires)
            {
                Connection? recipient = wire.OtherConnection(conn);
                if (recipient?.Item?.Prefab == null) { continue; }
                Identifier id = recipient.Item.Prefab.Identifier;
                if (sigIds.Contains(id) && sigNames.TryGetValue(id, out string? eventName))
                {
                    InvokeEventServiceCall(svc, eventName, new object[] { signal, recipient });
                }
                else
                {
                    SkippedSendSignal++;
                }
            }
        }

        if (includeCircuitBox)
        {
            var cbConns = conn.CircuitBoxConnections;
            for (int i = 0; i < cbConns.Count; i++)
            {
                Connection? recipient = cbConns[i]?.Connection;
                if (recipient?.Item?.Prefab == null) { continue; }
                Identifier id = recipient.Item.Prefab.Identifier;
                if (sigIds.Contains(id) && sigNames.TryGetValue(id, out string? eventName))
                {
                    InvokeEventServiceCall(svc, eventName, new object[] { signal, recipient });
                }
                else
                {
                    SkippedSendSignal++;
                }
            }
        }
    }

    private static Action<object, string, object[]>? BuildEventServiceCallDelegate(Type esType, MethodInfo callMethod)
    {
        try
        {
            var dm = new DynamicMethod(
                "BaroTurbo_EventService_Call",
                typeof(void),
                new[] { typeof(object), typeof(string), typeof(object[]) },
                esType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, esType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Callvirt, callMethod);
            if (callMethod.ReturnType != typeof(void))
            {
                il.Emit(OpCodes.Pop);
            }
            il.Emit(OpCodes.Ret);
            return (Action<object, string, object[]>)dm.CreateDelegate(typeof(Action<object, string, object[]>));
        }
        catch
        {
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InvokeEventServiceCall(object svc, string eventName, object[] args)
    {
        Action<object, string, object[]>? fastCall = eventServiceCallDelegate;
        if (fastCall != null)
        {
            fastCall(svc, eventName, args);
        }
        else
        {
            eventServiceCallMethod?.Invoke(svc, new object[] { eventName, args });
        }
    }

    private static void OnRoundBoundary()
    {
        RoundActive = false;
        SetAllConservativeTrue();
        cacheDirty = true;
        itemComponentTypeCache.Clear();
        ClearThirdPartyGuardCaches();
    }

    private static void OnEventServiceMutated()
    {
        // Immediately fall back to pass-through until the next tick rebuilds the snapshot,
        // preventing any newly-registered subscriber from being missed mid-tick or during StartRound.
        SetAllConservativeTrue();
        cacheDirty = true;
        thinkGuardsDirty = true;
    }

    private static void OnEventServiceDisposed()
    {
        OnEventServiceMutated();
        ClearPatcherState(unpatchFromHarmony: true, clearHookPatch: false);
        ClearTimerState(unpatchFromHarmony: true);
        ClearThinkGuardState(unpatchFromHarmony: true);
        itemComponentTypeCache.Clear();
        lastEventService = null;
    }

    private static void RefreshCacheIfNeeded(bool force)
    {
        if (eventServiceField == null || subscribersField == null || legacySubscribersField == null || keyTypeNameProp == null)
        {
            return;
        }

        object? svc = eventServiceField.GetValue(null);
        if (svc == null || !eventServiceType!.IsInstanceOfType(svc))
        {
            // Conservative fallback: if _eventService is null or a custom mock, let original methods run.
            if (svc != lastEventService || force)
            {
                lastEventService = svc;
                SetAllConservativeTrue();
                cachedSubscriberSummary = svc == null ? "EventService=null (pass-through)" : $"Custom IEventService={svc.GetType().Name} (pass-through)";
            }
            cacheDirty = false;
            return;
        }

        bool instanceChanged = !ReferenceEquals(svc, lastEventService);
        if (!force && !cacheDirty && !instanceChanged && (refreshTickCounter & 15) != 0)
        {
            return;
        }

        lastEventService = svc;
        cacheDirty = false;
        if (instanceChanged && !luaCsTimerPatched && boundHarmony != null && harmonyEventPatchesType != null)
        {
            TryBindLuaCsTimer(boundHarmony, harmonyEventPatchesType.Assembly);
        }
        if (instanceChanged && !thinkWrapperPatched && boundHarmony != null && harmonyEventPatchesType != null)
        {
            TryBindThinkWrapper(boundHarmony, harmonyEventPatchesType.Assembly);
        }

        try
        {
            var subs = subscribersField.GetValue(svc) as IDictionary;
            var legacy = legacySubscribersField.GetValue(svc) as IDictionary;
            if (subs == null || legacy == null)
            {
                SetAllConservativeTrue();
                return;
            }

            bool sig = false, aff = false, gap = false, addAff = false, appDmg = false, dmgLimb = false;
            bool wifi = false, itemUse = false, itemSec = false, putItem = false, swapItem = false;
            bool rawNet = false, keyUpd = false;
            IDictionary? thinkSubsDict = null;

            var summarySb = new StringBuilder(256);
            int totalTypedSubs = 0;

            foreach (DictionaryEntry entry in subs)
            {
                int count = (entry.Value as ICollection)?.Count ?? 0;
                if (count <= 0) { continue; }

                string? name = keyTypeNameProp.GetValue(entry.Key) as string;
                if (string.IsNullOrEmpty(name)) { continue; }

                totalTypedSubs += count;
                if (summarySb.Length > 0) { summarySb.Append(", "); }
                summarySb.Append(name).Append('=').Append(count);

                switch (name)
                {
                    case "ieventupdate": thinkSubsDict = entry.Value as IDictionary; break;
                    case "ieventsignalreceived": sig = true; break;
                    case "ieventafflictionupdate": aff = true; break;
                    case "ieventgapoxygenupdate": gap = true; break;
                    case "ieventcharacterapplyaffliction": addAff = true; break;
                    case "ieventcharacterapplydamage": appDmg = true; break;
                    case "ieventcharacterdamagelimb": dmgLimb = true; break;
                    case "ieventwifisignaltransmitted": wifi = true; break;
                    case "ieventitemuse": itemUse = true; break;
                    case "ieventitemsecondaryuse": itemSec = true; break;
                    case "ieventinventoryputitem": putItem = true; break;
                    case "ieventinventoryitemswap": swapItem = true; break;
                    case "ieventserverrawnetmessagereceived":
                    case "ieventclientrawnetmessagereceived": rawNet = true; break;
                    case "ieventkeyupdate": keyUpd = true; break;
                }
            }

            var newSigIds = new HashSet<Identifier>();
            var newSigNames = new Dictionary<Identifier, string>();
            var newSeIds = new HashSet<Identifier>();
            int totalLegacyEvents = 0;

            foreach (DictionaryEntry entry in legacy)
            {
                int count = (entry.Value as ICollection)?.Count ?? 0;
                if (count <= 0) { continue; }

                string? name = keyTypeNameProp.GetValue(entry.Key) as string;
                if (string.IsNullOrEmpty(name)) { continue; }

                totalLegacyEvents++;
                if (name.StartsWith(SignalPrefix, StringComparison.Ordinal))
                {
                    string suffix = name.Substring(SignalPrefix.Length);
                    if (suffix.Length > 0)
                    {
                        var id = new Identifier(suffix);
                        newSigIds.Add(id);
                        newSigNames[id] = name;
                    }
                }
                else if (name.StartsWith(StatusEffectPrefix, StringComparison.Ordinal))
                {
                    string suffix = name.Substring(StatusEffectPrefix.Length);
                    if (suffix.Length > 0)
                    {
                        newSeIds.Add(new Identifier(suffix));
                    }
                }
            }

            hasSignalReceived = sig;
            hasAfflictionUpdate = aff;
            hasGapOxygenUpdate = gap;
            hasApplyAffliction = addAff;
            hasApplyDamage = appDmg;
            hasDamageLimb = dmgLimb;
            hasWifiTransmit = wifi;
            hasItemUse = itemUse;
            hasItemSecondaryUse = itemSec;
            hasPutItem = putItem;
            hasItemSwap = swapItem;
            hasRawNetMsg = rawNet;
            hasKeyUpdate = keyUpd;

            signalReceivedIds = newSigIds;
            signalEventNames = newSigNames;
            statusEffectApplyIds = newSeIds;

            cachedSubscriberSummary =
                $"TypedEvents({totalTypedSubs}): [{summarySb}] | Legacy({totalLegacyEvents}): signalReceived={newSigIds.Count}, statusEffect.apply={newSeIds.Count}";

            SyncThinkWrapperGuards(thinkSubsDict, force || instanceChanged);
        }
        catch (Exception ex)
        {
            SetAllConservativeTrue();
            cachedSubscriberSummary = $"Refresh error (pass-through): {ex.Message}";
        }
    }

    private static void SetAllConservativeTrue()
    {
        hasSignalReceived = true;
        hasAfflictionUpdate = true;
        hasGapOxygenUpdate = true;
        hasApplyAffliction = true;
        hasApplyDamage = true;
        hasDamageLimb = true;
        hasWifiTransmit = true;
        hasItemUse = true;
        hasItemSecondaryUse = true;
        hasPutItem = true;
        hasItemSwap = true;
        hasRawNetMsg = true;
        hasKeyUpdate = true;
    }

    // --- Fast-path Harmony Prefixes on HarmonyEventPatchesService ---

    private static bool Pre_Connection_SendSignal_Post([HarmonyArgument(0)] Connection conn, [HarmonyArgument(1)] Signal signal)
    {
        if (!Enabled || !RoundActive) { return true; }
        if (hasSignalReceived) { return true; }

        var sigIds = signalReceivedIds;
        if (sigIds.Count == 0)
        {
            SkippedSendSignal++;
            return false;
        }

        if (lastEventService == null || (eventServiceCallDelegate == null && eventServiceCallMethod == null)) { return true; }
        DispatchPrefabSignalHooks(conn, signal, sigIds, includeCircuitBox: true);
        return false;
    }

    internal static bool IsStatusEffectApplyIdleFor(Entity? entity)
    {
        if (!LuaCsDetected) { return true; }
        if (!bound || !Enabled || !RoundActive || cacheDirty) { return false; }
        var seIds = statusEffectApplyIds;
        if (seIds.Count == 0) { return true; }
        if (entity is Item item) { return !seIds.Contains(item.Prefab.Identifier); }
        if (entity is Character ch) { return !seIds.Contains(ch.SpeciesName); }
        return false;
    }

    private static bool Pre_StatusEffect_Apply_Pre([HarmonyArgument(2)] Entity entity, ref bool __result)
    {
        if (!Enabled || !RoundActive) { return true; }

        var seIds = statusEffectApplyIds;
        if (seIds.Count == 0)
        {
            SkippedStatusEffect++;
            __result = true;
            return false;
        }

        if (entity is Item item)
        {
            if (!seIds.Contains(item.Prefab.Identifier))
            {
                SkippedStatusEffect++;
                __result = true;
                return false;
            }
            return true;
        }

        if (entity is Character character)
        {
            if (!seIds.Contains(character.SpeciesName))
            {
                SkippedStatusEffect++;
                __result = true;
                return false;
            }
            return true;
        }

        SkippedStatusEffect++;
        __result = true;
        return false;
    }

    private static bool Pre_Affliction_Update_Post()
    {
        if (!Enabled || !RoundActive || hasAfflictionUpdate) { return true; }
        SkippedAfflictionUpdate++;
        return false;
    }

    private static bool Pre_Gap_UpdateOxygen_Pre(ref bool __result)
    {
        if (!Enabled || !RoundActive || hasGapOxygenUpdate) { return true; }
        SkippedGapOxygen++;
        __result = true;
        return false;
    }

    private static bool Pre_CharacterHealth_AddLimbAffliction_Pre(ref bool __result)
    {
        if (!Enabled || !RoundActive || hasApplyAffliction) { return true; }
        SkippedOtherEvents++;
        __result = true;
        return false;
    }

    private static bool Pre_CharacterHealth_ApplyDamage_Pre(ref bool __result)
    {
        if (!Enabled || !RoundActive || hasApplyDamage) { return true; }
        SkippedOtherEvents++;
        __result = true;
        return false;
    }

    private static bool Pre_Character_DamageLimb_Pre(ref bool __result)
    {
        if (!Enabled || !RoundActive || hasDamageLimb) { return true; }
        SkippedOtherEvents++;
        __result = true;
        return false;
    }

    private static bool Pre_WifiComponent_TransmitSignal_Pre(ref bool __result)
    {
        if (!Enabled || !RoundActive || hasWifiTransmit) { return true; }
        SkippedOtherEvents++;
        __result = true;
        return false;
    }

    private static bool Pre_Item_Use_Pre(ref bool __result)
    {
        if (!Enabled || !RoundActive || hasItemUse) { return true; }
        SkippedOtherEvents++;
        __result = true;
        return false;
    }

    private static bool Pre_Item_SecondaryUse_Pre(ref bool __result)
    {
        if (!Enabled || !RoundActive || hasItemSecondaryUse) { return true; }
        SkippedOtherEvents++;
        __result = true;
        return false;
    }

    private static bool Pre_Inventory_PutItem_Prefix(ref bool __result)
    {
        if (!Enabled || !RoundActive || hasPutItem) { return true; }
        SkippedOtherEvents++;
        __result = true;
        return false;
    }

    private static bool Pre_RawNetMsg_Pre(ref bool __result)
    {
        if (!Enabled || !RoundActive || hasRawNetMsg) { return true; }
        SkippedRawNetMsg++;
        __result = true;
        return false;
    }

    private static bool Pre_PlayerInput_Update_Pre()
    {
        if (!Enabled || !RoundActive || hasKeyUpdate) { return true; }
        SkippedOtherEvents++;
        return false;
    }

    private static void ClearItemExtensionsState(bool unpatchFromHarmony = true)
    {
        MethodInfo? target = itemExtGetComponentStringMethod;
        Harmony? h = boundHarmony;
        if (unpatchFromHarmony && h != null && target != null)
        {
            try { h.Unpatch(target, HarmonyPatchType.Prefix, h.Id); } catch { }
        }
        itemExtGetComponentStringMethod = null;
        pluginMgmtTryGetTypeDelegate = null;
        itemExtGetComponentStringPatched = false;
        itemComponentTypeCache.Clear();
    }

    private static void TryBindItemExtensionsGetComponentString(Harmony harmony, Assembly luaAsm)
    {
        ClearItemExtensionsState(unpatchFromHarmony: true);

        try
        {
            Type? itemExtType = luaAsm.GetType("Barotrauma.ItemExtensions", throwOnError: false);
            MethodInfo? target = itemExtType?.GetMethod(
                "GetComponentString",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                types: new[] { typeof(Item), typeof(string) },
                modifiers: null);
            if (target == null) { return; }

            Type? setupType = luaAsm.GetType("Barotrauma.LuaCsSetup", throwOnError: false);
            if (setupType != null)
            {
                MemberInfo? instMember = FindStaticOrInstanceMember(setupType, "Instance", isStatic: true);
                Type? instType = instMember is PropertyInfo ip ? ip.PropertyType : (instMember as FieldInfo)?.FieldType;
                MemberInfo? pmsMember = instType != null ? FindStaticOrInstanceMember(instType, "PluginManagementService", isStatic: false) : null;
                Type? pmsType = pmsMember is PropertyInfo pp ? pp.PropertyType : (pmsMember as FieldInfo)?.FieldType;
                MethodInfo? mGetType = pmsType?.GetMethod(
                    "GetType",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    binder: null,
                    types: new[] { typeof(string), typeof(bool), typeof(bool), typeof(bool) },
                    modifiers: null);

                if (instMember != null && pmsMember != null && mGetType != null && mGetType.ReturnType == typeof(Type))
                {
                    pluginMgmtTryGetTypeDelegate = BuildTryPluginMgmtGetTypeDelegate(setupType, instMember, pmsMember, mGetType);
                }
            }

            itemExtGetComponentStringMethod = target;
            harmony.Patch(
                target,
                prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_ItemExtensions_GetComponentString)));
            itemExtGetComponentStringPatched = true;
        }
        catch
        {
            ClearItemExtensionsState(unpatchFromHarmony: true);
        }
    }

    private static MemberInfo? FindStaticOrInstanceMember(Type type, string name, bool isStatic)
    {
        BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        PropertyInfo? prop = type.GetProperty(name, flags);
        if (prop?.GetGetMethod(true) != null) { return prop; }
        return type.GetField(name, flags);
    }

    private static TryPluginMgmtGetTypeDelegate BuildTryPluginMgmtGetTypeDelegate(
        Type setupType,
        MemberInfo instMember,
        MemberInfo pmsMember,
        MethodInfo mGetType)
    {
        var dm = new DynamicMethod(
            "BaroTurbo_PluginMgmt_TryGetType",
            typeof(bool),
            new[] { typeof(string), typeof(Type).MakeByRefType() },
            setupType,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locType = il.DeclareLocal(typeof(Type));
        Label lblNull = il.DefineLabel();

        if (instMember is PropertyInfo ip) { il.Emit(OpCodes.Call, ip.GetGetMethod(true)!); }
        else { il.Emit(OpCodes.Ldsfld, (FieldInfo)instMember); }
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblNull);

        if (pmsMember is PropertyInfo pp) { il.Emit(OpCodes.Callvirt, pp.GetGetMethod(true)!); }
        else { il.Emit(OpCodes.Ldfld, (FieldInfo)pmsMember); }
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblNull);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Callvirt, mGetType);
        il.Emit(OpCodes.Stloc, locType);

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloc, locType);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNull);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (TryPluginMgmtGetTypeDelegate)dm.CreateDelegate(typeof(TryPluginMgmtGetTypeDelegate));
    }

    private static bool TryResolveItemComponentType(string component, out Type? resolved, out bool cacheResult)
    {
        string fullName = "Barotrauma.Items.Components." + component;
        Type? baroType = typeof(ItemComponent).Assembly.GetType(fullName, throwOnError: false);
        if (baroType != null)
        {
            resolved = baroType;
            cacheResult = true;
            return true;
        }

        TryPluginMgmtGetTypeDelegate? tryGetPluginType = pluginMgmtTryGetTypeDelegate;
        if (tryGetPluginType != null)
        {
            try
            {
                bool hasPluginMgmt = tryGetPluginType(fullName, out Type? pluginType);
                resolved = pluginType;
                cacheResult = hasPluginMgmt;
                return true;
            }
            catch
            {
                resolved = null;
                cacheResult = false;
                return false;
            }
        }

        resolved = null;
        cacheResult = false;
        return false;
    }

    private static bool Pre_ItemExtensions_GetComponentString(
        [HarmonyArgument(0)] Item? item,
        [HarmonyArgument(1)] string? component,
        ref object? __result)
    {
        if (!Enabled || item == null || string.IsNullOrEmpty(component)) { return true; }

        if (!itemComponentTypeCache.TryGetValue(component, out Type? type))
        {
            if (!TryResolveItemComponentType(component, out type, out bool cacheResult))
            {
                return true;
            }
            if (cacheResult)
            {
                itemComponentTypeCache[component] = type;
            }
        }

        if (type == null)
        {
            FastItemGetComponentStringHits++;
            __result = null;
            return false;
        }

        if (!typeof(ItemComponent).IsAssignableFrom(type) || type.IsInterface)
        {
            return true;
        }

        FastItemGetComponentStringHits++;
        var getComps = itemComponentsRef;
        if (getComps != null)
        {
            List<ItemComponent>? comps = getComps(item);
            if (comps != null)
            {
                int n = comps.Count;
                for (int i = 0; i < n; i++)
                {
                    ItemComponent c = comps[i];
                    if (type.IsInstanceOfType(c))
                    {
                        __result = c;
                        return false;
                    }
                }
            }
            __result = null;
            return false;
        }

        foreach (ItemComponent c in item.Components)
        {
            if (type.IsInstanceOfType(c))
            {
                __result = c;
                return false;
            }
        }
        __result = null;
        return false;
    }

    private static void ClearMakeFieldAccessibleState(bool unpatchFromHarmony = true)
    {
        MethodInfo? target = luaUserDataMakeFieldAccessibleMethod;
        Harmony? h = boundHarmony;
        if (unpatchFromHarmony && h != null && target != null)
        {
            try { h.Unpatch(target, HarmonyPatchType.Prefix, h.Id); } catch { }
        }
        luaUserDataMakeFieldAccessibleMethod = null;
        isFieldAlreadyAccessibleDelegate = null;
        makeFieldAccessiblePatched = false;
    }

    private static void TryBindMakeFieldAccessibleGuard(Harmony harmony, Assembly luaAsm)
    {
        ClearMakeFieldAccessibleState(unpatchFromHarmony: true);

        try
        {
            Type? serviceType = luaAsm.GetType("Barotrauma.LuaCs.LuaUserDataService", throwOnError: false);
            if (serviceType == null) { return; }

            MethodInfo? target = null;
            Type? iudType = null;
            foreach (MethodInfo m in serviceType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (m.Name != "MakeFieldAccessible" || m.IsGenericMethodDefinition || m.IsGenericMethod) { continue; }
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length == 2 && ps[1].ParameterType == typeof(string) && !ps[0].ParameterType.IsValueType)
                {
                    target = m;
                    iudType = ps[0].ParameterType;
                    break;
                }
            }
            if (target == null || iudType == null) { return; }

            Assembly msAsm = iudType.Assembly;
            Type? stdDescType = msAsm.GetType("MoonSharp.Interpreter.Interop.StandardUserDataDescriptor", throwOnError: false);
            Type? dispDescType = msAsm.GetType("MoonSharp.Interpreter.Interop.BasicDescriptors.DispatchingUserDataDescriptor", throwOnError: false);
            Type? fieldDescType = msAsm.GetType("MoonSharp.Interpreter.Interop.FieldMemberDescriptor", throwOnError: false);
            MethodInfo? mFindMember = dispDescType?.GetMethod("FindMember", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            MethodInfo? mGetFieldInfo = fieldDescType?.GetProperty("FieldInfo", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            MethodInfo? mGetIsPublic = typeof(FieldInfo).GetProperty(nameof(FieldInfo.IsPublic), BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            MethodInfo? mGetMemberName = typeof(MemberInfo).GetProperty(nameof(MemberInfo.Name), BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            MethodInfo? mStrEquals = typeof(string).GetMethod(nameof(string.Equals), new[] { typeof(string), typeof(string), typeof(StringComparison) });

            if (stdDescType == null || dispDescType == null || fieldDescType == null ||
                mFindMember == null || mGetFieldInfo == null || mGetIsPublic == null ||
                mGetMemberName == null || mStrEquals == null)
            {
                return;
            }

            var dm = new DynamicMethod(
                "BaroTurbo_IsFieldAlreadyAccessible",
                typeof(bool),
                new[] { typeof(object), typeof(string) },
                typeof(LuaCsFastPath),
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            LocalBuilder locFi = il.DeclareLocal(typeof(FieldInfo));
            Label lblFalse = il.DefineLabel();
            Label lblPopFalse = il.DefineLabel();

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Isinst, stdDescType);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Brfalse_S, lblPopFalse);

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, mFindMember);
            il.Emit(OpCodes.Isinst, fieldDescType);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Brfalse_S, lblPopFalse);

            il.Emit(OpCodes.Callvirt, mGetFieldInfo);
            il.Emit(OpCodes.Stloc, locFi);
            il.Emit(OpCodes.Ldloc, locFi);
            il.Emit(OpCodes.Brfalse_S, lblFalse);

            il.Emit(OpCodes.Ldloc, locFi);
            il.Emit(OpCodes.Callvirt, mGetIsPublic);
            il.Emit(OpCodes.Brtrue_S, lblFalse);

            il.Emit(OpCodes.Ldloc, locFi);
            il.Emit(OpCodes.Callvirt, mGetMemberName);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_I4, (int)StringComparison.Ordinal);
            il.Emit(OpCodes.Call, mStrEquals);
            il.Emit(OpCodes.Ret);

            il.MarkLabel(lblPopFalse);
            il.Emit(OpCodes.Pop);

            il.MarkLabel(lblFalse);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);

            isFieldAlreadyAccessibleDelegate = (Func<object?, string?, bool>)dm.CreateDelegate(typeof(Func<object?, string?, bool>));
            luaUserDataMakeFieldAccessibleMethod = target;
            harmony.Patch(
                target,
                prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_LuaUserDataService_MakeFieldAccessible)));
            makeFieldAccessiblePatched = true;
        }
        catch
        {
            ClearMakeFieldAccessibleState(unpatchFromHarmony: true);
        }
    }

    private static bool Pre_LuaUserDataService_MakeFieldAccessible(
        [HarmonyArgument(0)] object? descriptor,
        [HarmonyArgument(1)] string? fieldName)
    {
        if (!Enabled || descriptor == null || string.IsNullOrEmpty(fieldName)) { return true; }
        var check = isFieldAlreadyAccessibleDelegate;
        if (check != null && check(descriptor, fieldName))
        {
            SkippedRedundantMakeFieldAccessible++;
            return false;
        }
        return true;
    }

    private static void ClearTimerState(bool unpatchFromHarmony = true)
    {
        MethodInfo? onUpdate = luaCsTimerOnUpdateMethod;
        Harmony? h = boundHarmony;
        if (unpatchFromHarmony && h != null && onUpdate != null)
        {
            try { h.Unpatch(onUpdate, HarmonyPatchType.Prefix, h.Id); } catch { }
        }
        luaCsTimerOnUpdateMethod = null;
        luaCsTimerGetList = null;
        luaCsTimerGetFirstExecTime = null;
        luaCsTimerPatched = false;
    }

    private static void TryBindLuaCsTimer(Harmony harmony, Assembly luaAsm)
    {
        ClearTimerState(unpatchFromHarmony: true);

        try
        {
            Type? timerType = luaAsm.GetType("Barotrauma.LuaCsTimer", throwOnError: false);
            if (timerType == null) { return; }

            FieldInfo? timedActionsField = timerType.GetField(
                "timedActions",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            MethodInfo? onUpdateMethod = timerType.GetMethod(
                "OnUpdate",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                types: new[] { typeof(double) },
                modifiers: null);
            if (timedActionsField == null || onUpdateMethod == null) { return; }

            Type listType = timedActionsField.FieldType;
            if (!listType.IsGenericType || listType.GetGenericTypeDefinition() != typeof(List<>)) { return; }

            Type elemType = listType.GetGenericArguments()[0];
            if (elemType.IsValueType) { return; }
            MethodInfo? getCount = listType.GetProperty("Count", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            MethodInfo? getItem = listType.GetMethod("get_Item", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
            PropertyInfo? execTimeProp = elemType.GetProperty("ExecutionTime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo? getExecTime = execTimeProp?.GetGetMethod(true);
            if (getCount == null || getItem == null || getExecTime == null || execTimeProp?.PropertyType != typeof(double))
            {
                return;
            }

            var dmGetList = new DynamicMethod(
                "BaroTurbo_LuaCsTimer_GetList",
                typeof(object),
                new[] { typeof(object) },
                timerType,
                skipVisibility: true);
            ILGenerator ilList = dmGetList.GetILGenerator();
            ilList.Emit(OpCodes.Ldarg_0);
            ilList.Emit(OpCodes.Castclass, timerType);
            ilList.Emit(OpCodes.Ldfld, timedActionsField);
            ilList.Emit(OpCodes.Ret);

            var dmFirstExec = new DynamicMethod(
                "BaroTurbo_LuaCsTimer_FirstExecTime",
                typeof(double),
                new[] { typeof(object) },
                elemType,
                skipVisibility: true);
            ILGenerator ilExec = dmFirstExec.GetILGenerator();
            LocalBuilder locList = ilExec.DeclareLocal(listType);
            LocalBuilder locElem = ilExec.DeclareLocal(elemType);
            Label lblNonEmpty = ilExec.DefineLabel();
            Label lblNonNull = ilExec.DefineLabel();

            ilExec.Emit(OpCodes.Ldarg_0);
            ilExec.Emit(OpCodes.Castclass, listType);
            ilExec.Emit(OpCodes.Stloc, locList);

            ilExec.Emit(OpCodes.Ldloc, locList);
            ilExec.Emit(OpCodes.Callvirt, getCount);
            ilExec.Emit(OpCodes.Brtrue_S, lblNonEmpty);
            ilExec.Emit(OpCodes.Ldc_R8, double.PositiveInfinity);
            ilExec.Emit(OpCodes.Ret);

            ilExec.MarkLabel(lblNonEmpty);
            ilExec.Emit(OpCodes.Ldloc, locList);
            ilExec.Emit(OpCodes.Ldc_I4_0);
            ilExec.Emit(OpCodes.Callvirt, getItem);
            ilExec.Emit(OpCodes.Stloc, locElem);

            ilExec.Emit(OpCodes.Ldloc, locElem);
            ilExec.Emit(OpCodes.Brtrue_S, lblNonNull);
            ilExec.Emit(OpCodes.Ldc_R8, double.NegativeInfinity);
            ilExec.Emit(OpCodes.Ret);

            ilExec.MarkLabel(lblNonNull);
            ilExec.Emit(OpCodes.Ldloc, locElem);
            ilExec.Emit(OpCodes.Callvirt, getExecTime);
            ilExec.Emit(OpCodes.Ret);

            luaCsTimerGetList = (Func<object, object?>)dmGetList.CreateDelegate(typeof(Func<object, object?>));
            luaCsTimerGetFirstExecTime = (Func<object, double>)dmFirstExec.CreateDelegate(typeof(Func<object, double>));

            luaCsTimerOnUpdateMethod = onUpdateMethod;
            harmony.Patch(onUpdateMethod, prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_LuaCsTimer_OnUpdate)));
            luaCsTimerPatched = true;
        }
        catch
        {
            ClearTimerState(unpatchFromHarmony: true);
        }
    }

    // Verified in LuaCsForBarotraumaPlugin{Client,Server}.dll: LuaCsTimer.AddTimer inserts into
    // timedActions via BinarySearch(TimerComparer) sorted ascending by ExecutionTime, and OnUpdate
    // breaks on the first entry with Time < ExecutionTime after allocating timedActions.ToArray().
    private static bool Pre_LuaCsTimer_OnUpdate(object __instance)
    {
        if (!Enabled) { return true; }
        var getList = luaCsTimerGetList;
        var getFirstExec = luaCsTimerGetFirstExecTime;
        if (getList == null || getFirstExec == null) { return true; }

        object? listObj = getList(__instance);
        if (listObj == null) { return true; }

        lock (listObj)
        {
            double firstExecTime = getFirstExec(listObj);
            if (Timing.TotalTime < firstExecTime)
            {
                SkippedLuaCsTimers++;
                return false;
            }
        }

        return true;
    }

    private static void ClearThinkGuardEntriesOnly()
    {
        lock (thinkGuardSyncLock)
        {
            thinkWrapperGuards.Clear();
            activeThinkGuardCount = 0;
            lastThinkSubCount = -1;
            thinkGuardsDirty = true;
        }
    }

    private static void ClearThinkGuardState(bool unpatchFromHarmony = true)
    {
        lock (thinkGuardSyncLock)
        {
            MethodInfo? onUpdate = thinkWrapperOnUpdateMethod;
            Harmony? h = boundHarmony;
            if (unpatchFromHarmony && h != null && onUpdate != null)
            {
                try { h.Unpatch(onUpdate, HarmonyPatchType.Prefix, h.Id); } catch { }
            }
            thinkWrapperGuards.Clear();
            activeThinkGuardCount = 0;
            lastThinkSubCount = -1;
            thinkGuardsDirty = true;
            thinkWrapperType = null;
            thinkWrapperOnUpdateMethod = null;
            luaWrapperFuncsField = null;
            thinkWrapperPatched = false;
        }
    }

    private static void TryBindThinkWrapper(Harmony harmony, Assembly luaAsm)
    {
        ClearThinkGuardState(unpatchFromHarmony: true);

        try
        {
            Type? wrapperType = luaAsm.GetType("Barotrauma.LuaCs.Events.IEventUpdate+LuaWrapper", throwOnError: false);
            Type? baseType = luaAsm.GetType("Barotrauma.LuaCs.Events.IEvent+LuaWrapperBase", throwOnError: false);
            if (wrapperType == null || baseType == null) { return; }

            MethodInfo? onUpdateMethod = wrapperType.GetMethod(
                "OnUpdate",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                types: new[] { typeof(double) },
                modifiers: null);
            FieldInfo? funcsField = baseType.GetField(
                "LuaFuncs",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (onUpdateMethod == null || funcsField == null) { return; }

            harmony.Patch(
                onUpdateMethod,
                prefix: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Pre_IEventUpdate_LuaWrapper_OnUpdate)));

            thinkWrapperType = wrapperType;
            thinkWrapperOnUpdateMethod = onUpdateMethod;
            luaWrapperFuncsField = funcsField;
            thinkWrapperPatched = true;
            thinkGuardsDirty = true;
        }
        catch
        {
            ClearThinkGuardState(unpatchFromHarmony: true);
        }
    }

    private static bool Pre_IEventUpdate_LuaWrapper_OnUpdate(object __instance)
    {
        if (!Enabled || !RoundActive || activeThinkGuardCount == 0) { return true; }
        if (thinkWrapperGuards.TryGetValue(__instance, out Func<bool>? guard) && guard())
        {
            SkippedThinkHooks++;
            return false;
        }
        return true;
    }

    private static void SyncThinkWrapperGuards(IDictionary? thinkSubsDict, bool forceSync)
    {
        if (!thinkWrapperPatched || thinkWrapperType == null || luaWrapperFuncsField == null)
        {
            return;
        }

        if (!ThirdPartyModFingerprintGuard.Enabled || thinkSubsDict == null || thinkSubsDict.Count == 0)
        {
            int targetSubCount = thinkSubsDict?.Count ?? 0;
            if (activeThinkGuardCount != 0 || thinkGuardsDirty || lastThinkSubCount != targetSubCount)
            {
                lock (thinkGuardSyncLock)
                {
                    thinkWrapperGuards.Clear();
                    activeThinkGuardCount = 0;
                    lastThinkSubCount = targetSubCount;
                    thinkGuardsDirty = false;
                }
            }
            return;
        }

        int subCount = thinkSubsDict.Count;
        if (!forceSync && !thinkGuardsDirty && subCount == lastThinkSubCount)
        {
            return;
        }

        lock (thinkGuardSyncLock)
        {
            thinkWrapperGuards.Clear();
            int guardCount = 0;
            PropertyInfo? oneOfValueProp = null;

            foreach (DictionaryEntry de in thinkSubsDict)
            {
                object? wrapper = de.Value;
                if (wrapper == null || !thinkWrapperType.IsInstanceOfType(wrapper)) { continue; }

                string? hookId = null;
                if (de.Key != null)
                {
                    oneOfValueProp ??= de.Key.GetType().GetProperty("Value", BindingFlags.Instance | BindingFlags.Public);
                    hookId = oneOfValueProp?.GetValue(de.Key) as string;
                }

                if (luaWrapperFuncsField.GetValue(wrapper) is not IDictionary luaFuncs || !luaFuncs.Contains("OnUpdate"))
                {
                    continue;
                }

                if (luaFuncs["OnUpdate"] is not Delegate del) { continue; }

                Func<bool>? guard = TryBuildThinkHookGuard(hookId, del);
                if (guard != null)
                {
                    thinkWrapperGuards.AddOrUpdate(wrapper, guard);
                    guardCount++;
                }
            }

            activeThinkGuardCount = guardCount;
            lastThinkSubCount = subCount;
            thinkGuardsDirty = false;
        }
    }

    private static Func<bool>? TryBuildThinkHookGuard(string? hookId, Delegate del)
    {
        if (!ThirdPartyModFingerprintGuard.Enabled) { return null; }

        try
        {
            MethodInfo method = del.Method;
            if (method.DeclaringType != null &&
                method.DeclaringType.FullName == "Neurotrauma.Hooks" &&
                method.Name == "OnThinkUpdate")
            {
                return ThirdPartyModFingerprintGuard.VerifyCSharpMethod("Neurotrauma::Hooks.OnThinkUpdate", method)
                    ? TryBuildNeurotraumaThinkGuard(method.DeclaringType.Assembly)
                    : null;
            }

            if (string.Equals(hookId, "MovableWrecks.CrewSyncThink", StringComparison.OrdinalIgnoreCase) &&
                method.DeclaringType != null &&
                method.DeclaringType.FullName == "MovableAndSellableWrecks.Plugin" &&
                method.Name == "ThinkHook")
            {
                return ThirdPartyModFingerprintGuard.VerifyCSharpMethod("MovableWrecks::Plugin.ThinkHook", method)
                    ? TryBuildMovableWrecksThinkGuard(method.DeclaringType)
                    : null;
            }

#if !CLIENT
            if (string.Equals(hookId, "spw_serverupdate", StringComparison.OrdinalIgnoreCase) &&
                method.DeclaringType?.FullName != null &&
                method.DeclaringType.FullName.StartsWith("SoundproofWalls.Plugin", StringComparison.Ordinal))
            {
                return ThirdPartyModFingerprintGuard.VerifyCSharpMethod("SoundproofWalls::spw_serverupdate", method)
                    ? TryBuildSpwServerUpdateThinkGuard(method.DeclaringType.Assembly)
                    : null;
            }
#else
            if (string.Equals(hookId, "AC6TargetingUpdate", StringComparison.OrdinalIgnoreCase) &&
                method.DeclaringType != null &&
                method.DeclaringType.FullName == "NTCeHUDAutoMod.AC6TargetingHUDAuto.AC6TargetingHUDAuto" &&
                method.Name == "UpdateTargeting")
            {
                return ThirdPartyModFingerprintGuard.VerifyCSharpMethod("AC6Targeting::UpdateTargeting", method)
                    ? TryBuildAc6TargetingThinkGuard(method.DeclaringType)
                    : null;
            }
#endif

            object? closure = TryExtractMoonSharpClosure(del);
            if (closure == null) { return null; }

            if (string.Equals(hookId, "EnhancedReactors.Update", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildEnhancedReactorsThinkGuard(closure);
            }
            if (string.Equals(hookId, "UC.ServerThink", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildUcServerThinkGuard(closure);
            }
            if (string.Equals(hookId, "MidiMod.Player.Think", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildMidiPlayerThinkGuard(closure);
            }
            if (string.Equals(hookId, "think", StringComparison.Ordinal))
            {
                return TryBuildRealSonarThinkGuard(closure);
            }

#if !CLIENT
            if (string.Equals(hookId, "MidiMod.Server.BuffApply", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildMidiServerBuffGuard(closure);
            }
#else
            if (string.Equals(hookId, "repeatedlyUndoSelectionLock", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildLimbHotkeysThinkGuard(closure);
            }
            if (string.Equals(hookId, "updateHudColor", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildUnconsciousHealthbarsThinkGuard(closure);
            }
            if (string.Equals(hookId, "UC.ClientThink", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildUcClientThinkGuard(closure);
            }
            if (string.Equals(hookId, "NTCS_Lobotomy.ClientUpdate", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildNtcsLobotomyClientUpdateGuard(closure);
            }
            if (string.Equals(hookId, "MidiMod.GUI.Think", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildMidiGuiThinkGuard(closure);
            }
            if (string.Equals(hookId, "midi_parse_pump", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildMidiParsePumpGuard(closure);
            }
            if (string.Equals(hookId, "MidiMod.Network.JitterPump", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildMidiJitterPumpGuard(closure);
            }
            if (string.Equals(hookId, "midi_sound_tick", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildMidiSoundTickGuard(closure);
            }
            if (string.Equals(hookId, "MidiMod.SpwCompatibility.Load", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildMidiSpwCompatLoadGuard(closure);
            }
            if (!string.IsNullOrEmpty(hookId) && hookId.EndsWith(".Sync", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildMidiRangeSyncGuard(closure);
            }
            if (string.Equals(hookId, "midi_live_config", StringComparison.OrdinalIgnoreCase))
            {
                return TryBuildMidiLiveConfigGuard(closure);
            }
#endif
        }
        catch
        {
        }

        return null;
    }

    // Verified in Neurotrauma.dll (3744761298): NTHumanUpdate.ThinkUpdate() returns immediately if
    // !HF.InGame() || HF.GameIsPaused(), otherwise allocates new List<AfflictionPriority>() before
    // incrementing TickHigh/Medium/Low/Monster and returning early if none hit their UpdateInterval.
    private static Func<bool>? TryBuildNeurotraumaThinkGuard(Assembly ntAsm)
    {
        try
        {
            Type? ntUpdateType = ntAsm.GetType("Neurotrauma.NTHumanUpdate", throwOnError: false);
            Type? hfType = ntAsm.GetType("Neurotrauma.HF", throwOnError: false);
            if (ntUpdateType == null || hfType == null) { return null; }

            BindingFlags sf = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            MethodInfo? mThinkUpdate = ntUpdateType.GetMethod("ThinkUpdate", sf, null, Type.EmptyTypes, null);
            if (!ThirdPartyModFingerprintGuard.VerifyCSharpMethod("Neurotrauma::NTHumanUpdate.ThinkUpdate", mThinkUpdate))
            {
                return null;
            }
            FieldInfo? fTickHigh = ntUpdateType.GetField("TickHigh", sf);
            FieldInfo? fTickMed = ntUpdateType.GetField("TickMedium", sf);
            FieldInfo? fTickLow = ntUpdateType.GetField("TickLow", sf);
            FieldInfo? fTickMon = ntUpdateType.GetField("TickMonster", sf);
            FieldInfo? fIntHigh = ntUpdateType.GetField("UpdateIntervalHigh", sf);
            FieldInfo? fIntMed = ntUpdateType.GetField("UpdateIntervalMedium", sf);
            FieldInfo? fIntLow = ntUpdateType.GetField("UpdateIntervalLow", sf);
            FieldInfo? fIntMon = ntUpdateType.GetField("UpdateIntervalMonster", sf);

            MethodInfo? mInGame = hfType.GetMethod("InGame", sf, null, Type.EmptyTypes, null);
            MethodInfo? mPaused = hfType.GetMethod("GameIsPaused", sf, null, Type.EmptyTypes, null);

            if (fTickHigh?.FieldType != typeof(int) || fTickMed?.FieldType != typeof(int) ||
                fTickLow?.FieldType != typeof(int) || fTickMon?.FieldType != typeof(int) ||
                fIntHigh?.FieldType != typeof(int) || fIntMed?.FieldType != typeof(int) ||
                fIntLow?.FieldType != typeof(int) || fIntMon?.FieldType != typeof(int) ||
                mInGame?.ReturnType != typeof(bool) || mPaused?.ReturnType != typeof(bool))
            {
                return null;
            }

            var dm = new DynamicMethod(
                "BaroTurbo_NT_ThinkUpdateGuard",
                typeof(bool),
                Type.EmptyTypes,
                ntUpdateType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            LocalBuilder locH = il.DeclareLocal(typeof(int));
            LocalBuilder locM = il.DeclareLocal(typeof(int));
            LocalBuilder locL = il.DeclareLocal(typeof(int));
            LocalBuilder locMon = il.DeclareLocal(typeof(int));
            Label lblSkip = il.DefineLabel();
            Label lblRun = il.DefineLabel();

            il.Emit(OpCodes.Call, mInGame);
            il.Emit(OpCodes.Brfalse, lblSkip);

            il.Emit(OpCodes.Call, mPaused);
            il.Emit(OpCodes.Brtrue, lblSkip);

            il.Emit(OpCodes.Ldsfld, fTickHigh);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, locH);
            il.Emit(OpCodes.Ldloc, locH);
            il.Emit(OpCodes.Ldsfld, fIntHigh);
            il.Emit(OpCodes.Bge, lblRun);

            il.Emit(OpCodes.Ldsfld, fTickMed);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, locM);
            il.Emit(OpCodes.Ldloc, locM);
            il.Emit(OpCodes.Ldsfld, fIntMed);
            il.Emit(OpCodes.Bge, lblRun);

            il.Emit(OpCodes.Ldsfld, fTickLow);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, locL);
            il.Emit(OpCodes.Ldloc, locL);
            il.Emit(OpCodes.Ldsfld, fIntLow);
            il.Emit(OpCodes.Bge, lblRun);

            il.Emit(OpCodes.Ldsfld, fTickMon);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, locMon);
            il.Emit(OpCodes.Ldloc, locMon);
            il.Emit(OpCodes.Ldsfld, fIntMon);
            il.Emit(OpCodes.Bge, lblRun);

            il.Emit(OpCodes.Ldloc, locH);
            il.Emit(OpCodes.Stsfld, fTickHigh);
            il.Emit(OpCodes.Ldloc, locM);
            il.Emit(OpCodes.Stsfld, fTickMed);
            il.Emit(OpCodes.Ldloc, locL);
            il.Emit(OpCodes.Stsfld, fTickLow);
            il.Emit(OpCodes.Ldloc, locMon);
            il.Emit(OpCodes.Stsfld, fTickMon);

            il.MarkLabel(lblSkip);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);

            il.MarkLabel(lblRun);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);

            return (Func<bool>)dm.CreateDelegate(typeof(Func<bool>));
        }
        catch
        {
            return null;
        }
    }

    // Verified in Enhanced Reactors (3045796581/Lua/hooks.lua:13 + enhancedreactors.lua:177-188):
    // EnhancedReactors.Update checks `if Timer.GetTime() < timer then return end` (Timer.GetTime() == Timing.TotalTime).
    private static Func<bool>? TryBuildEnhancedReactorsThinkGuard(object hookClosure)
    {
        try
        {
            string? hookSrc = TryGetClosureSourceName(hookClosure);
            if (string.IsNullOrEmpty(hookSrc)) { return null; }
            bool matchesHook =
                hookSrc.Contains("3045796581", StringComparison.OrdinalIgnoreCase) ||
                hookSrc.Contains("EnhancedReactors", StringComparison.OrdinalIgnoreCase) ||
                hookSrc.EndsWith("hooks.lua", StringComparison.OrdinalIgnoreCase);
            if (!matchesHook) { return null; }

            object? script = hookClosure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(hookClosure);
            if (script == null) { return null; }

            object? erTbl = TryGetGlobalTable(script, "EnhancedReactors");
            if (erTbl == null) { return null; }
            MethodInfo? rawGet = erTbl.GetType().GetMethod("RawGet", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            object? updDv = rawGet?.Invoke(erTbl, new object[] { "Update" });
            object? updClosure = updDv?.GetType().GetProperty("Function", BindingFlags.Instance | BindingFlags.Public)?.GetValue(updDv);
            if (updClosure == null || updClosure.GetType().FullName != "MoonSharp.Interpreter.Closure") { return null; }

            string? updSrc = TryGetClosureSourceName(updClosure);
            if (string.IsNullOrEmpty(updSrc) || !updSrc.EndsWith("enhancedreactors.lua", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (!TryGetClosureUpvalueIndex(updClosure, "timer", out int idxTimer)) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::EnhancedReactors.Update", hookClosure, updClosure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), updClosure.GetType());
            if (readers == null || !readers.HasFunctionReader || !readers.HasNumberReader)
            {
                return null;
            }

            var weakScript = new WeakReference<object>(script);
            var weakUpd = new WeakReference<object>(updClosure);
            return () =>
                weakScript.TryGetTarget(out object? s) &&
                weakUpd.TryGetTarget(out object? uc) &&
                readers.IsGlobalSubTableFieldSameObject(s, "EnhancedReactors", "Update", uc) &&
                readers.IsUpvalueNumberGreaterThan(uc, idxTimer, Timing.TotalTime);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsMidiSource(string? sourceName, string fileSuffix)
    {
        if (string.IsNullOrEmpty(sourceName)) { return false; }
        return sourceName.Contains("3692939185", StringComparison.OrdinalIgnoreCase) ||
            sourceName.Contains("midi", StringComparison.OrdinalIgnoreCase) ||
            sourceName.EndsWith(fileSuffix, StringComparison.OrdinalIgnoreCase);
    }

    private static Reactor? GetItemReactorFast(Item item)
    {
        var getComps = itemComponentsRef;
        if (getComps != null)
        {
            List<ItemComponent>? comps = getComps(item);
            if (comps != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    if (comps[i] is Reactor r) { return r; }
                }
            }
            return null;
        }
        return item.GetComponent<Reactor>();
    }

    private static bool InventoryContainsIdentifier(Inventory? inv, Identifier id)
    {
        if (inv == null) { return false; }
        var getSlots = inventorySlotsRef;
        var getItems = itemSlotItemsRef;
        if (getSlots != null && getItems != null)
        {
            Inventory.ItemSlot[]? slots = getSlots(inv);
            if (slots == null) { return false; }
            for (int i = 0; i < slots.Length; i++)
            {
                List<Item>? items = getItems(slots[i]);
                if (items == null) { continue; }
                for (int j = 0; j < items.Count; j++)
                {
                    Item contained = items[j];
                    if (contained != null && !contained.Removed && contained.Prefab != null && contained.Prefab.Identifier == id)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        foreach (Item contained in inv.AllItems)
        {
            if (contained != null && !contained.Removed && contained.Prefab != null && contained.Prefab.Identifier == id)
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasReactorCriticalEffect(Item item)
    {
        ItemInventory? ownInv = item.OwnInventory;
        if (InventoryContainsIdentifier(ownInv, effectReactorCriticalIdentifier)) { return true; }

        var getComps = itemComponentsRef;
        if (getComps != null)
        {
            List<ItemComponent>? comps = getComps(item);
            if (comps != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    if (comps[i] is ItemContainer ic &&
                        ic.Inventory != null &&
                        !ReferenceEquals(ic.Inventory, ownInv) &&
                        InventoryContainsIdentifier(ic.Inventory, effectReactorCriticalIdentifier))
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    private static bool SyncUcTrackedReactors(
        MoonSharpReaders readers,
        object trackedTbl,
        List<UcTrackedReactorEntry> entries)
    {
        entries.Clear();
        int liveReactorCount = 0;
        List<Item> allItems = Item.ItemList;
        int totalItems = allItems.Count;
        for (int i = 0; i < totalItems; i++)
        {
            Item it = allItems[i];
            if (it == null || it.Removed || !it.HasTag(reactorTagIdentifier)) { continue; }
            if (GetItemReactorFast(it) != null)
            {
                liveReactorCount++;
            }
        }
        if (liveReactorCount == 0) { return false; }

        object? iterKey = null;
        while (readers.TryGetNextTableEntry(trackedTbl, ref iterKey, out object? valDv))
        {
            if (readers.GetDynValueUserDataObject(iterKey) is not Item trackedItem || trackedItem.Removed)
            {
                entries.Clear();
                return false;
            }
            Reactor? reactor = GetItemReactorFast(trackedItem);
            if (reactor == null) { entries.Clear(); return false; }
            object? prevTbl = readers.GetPlainDynValueTable(valDv);
            if (prevTbl == null) { entries.Clear(); return false; }
            if (!readers.TryGetTableFieldNumber(prevTbl, "condition", out double prevCond) ||
                !readers.TryGetTableFieldNumber(prevTbl, "fuel", out double prevFuel) ||
                !readers.TryGetTableFieldNumber(prevTbl, "fission", out double prevFission))
            {
                entries.Clear();
                return false;
            }
            bool cachedLive = prevFuel > UcReactorLiveThreshold || prevFission > UcReactorLiveThreshold;
            entries.Add(new UcTrackedReactorEntry(trackedItem, reactor, (float)prevCond, cachedLive));
        }

        if (entries.Count == 0 || entries.Count != liveReactorCount)
        {
            entries.Clear();
            return false;
        }

        return true;
    }

    private static Func<bool>? TryBuildUcServerThinkGuard(object closure)
    {
        try
        {
            string? src = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(src) ||
                (!src.Contains("3810833207", StringComparison.OrdinalIgnoreCase) &&
                 !src.Contains("Unforeseen", StringComparison.OrdinalIgnoreCase) &&
                 !src.EndsWith("server.lua", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            if (!TryGetClosureUpvalueIndex(closure, "checkReactorsForMeltdown", out _)) { return null; }

            var getMeltdownTimer = reactorMeltdownTimerRef;
            if (getMeltdownTimer == null) { return null; }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "UC") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::UC.ServerThink", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null ||
                !readers.HasNumberReader ||
                !readers.HasUserDataReader ||
                !readers.HasTableEmptyCheck ||
                !readers.HasTableIterator)
            {
                return null;
            }

            var weakScript = new WeakReference<object>(script);
            var entries = new List<UcTrackedReactorEntry>(4);
            WeakReference<object>? cachedTrackedTblRef = null;
            int lastItemListCount = -1;
            int syncTicks = 0;

            bool InvalidateAndFail()
            {
                cachedTrackedTblRef = null;
                if (entries.Count > 0) { entries.Clear(); }
                return false;
            }

            return () =>
            {
                if (!weakScript.TryGetTarget(out object? s)) { return InvalidateAndFail(); }

                if (!readers.IsGlobalSubTableFieldFalsy(s, "UC", "Frozen") ||
                    !readers.IsGlobalSubTableFieldFalsy(s, "UC", "SequenceActive") ||
                    !readers.IsGlobalSubTableFieldFalsy(s, "UC", "AwaitingBoomFreeze") ||
                    !readers.IsGlobalSubTableFieldFalsy(s, "UC", "Pending") ||
                    !readers.IsGlobalSubTableFieldFalsy(s, "UC", "PlayedThisRound") ||
                    !readers.IsGlobalSubTableFieldFalsy(s, "UC", "AlyxPlayedThisRound") ||
                    !readers.IsGlobalSubTableFieldNilOrEmptyTable(s, "UC", "SpentReactors") ||
                    !readers.IsGlobalSubTableFieldNilOrEmptyTable(s, "UC", "RepairAlyxAt"))
                {
                    return InvalidateAndFail();
                }

                object? trackedTbl = readers.GetPlainGlobalSubTableFieldTable(s, "UC", "TrackedReactors");
                if (trackedTbl == null)
                {
                    return InvalidateAndFail();
                }

                int curItemCount = Item.ItemList.Count;
                bool sameTrackedTbl = cachedTrackedTblRef != null &&
                    cachedTrackedTblRef.TryGetTarget(out object? prevTrackedTbl) &&
                    ReferenceEquals(trackedTbl, prevTrackedTbl);
                if (!sameTrackedTbl ||
                    curItemCount != lastItemListCount ||
                    (++syncTicks & 63) == 0)
                {
                    if (!SyncUcTrackedReactors(readers, trackedTbl, entries))
                    {
                        return InvalidateAndFail();
                    }
                    if (cachedTrackedTblRef == null) { cachedTrackedTblRef = new WeakReference<object>(trackedTbl); }
                    else { cachedTrackedTblRef.SetTarget(trackedTbl); }
                    lastItemListCount = curItemCount;
                }

                int count = entries.Count;
                if (count == 0)
                {
                    return InvalidateAndFail();
                }

                for (int i = 0; i < count; i++)
                {
                    UcTrackedReactorEntry e = entries[i];
                    if (e.Item.Removed)
                    {
                        return InvalidateAndFail();
                    }
                    if (getMeltdownTimer(e.Reactor) != 0f || e.Reactor.MeltdownDelay <= UcMinSafeMeltdownDelay)
                    {
                        return InvalidateAndFail();
                    }
                    float cond = e.Item.Condition;
                    if (cond <= UcReactorWarningConditionThreshold || MathF.Abs(cond - e.CachedCondition) >= UcReactorConditionJumpThreshold)
                    {
                        return InvalidateAndFail();
                    }
                    bool liveNow = e.Reactor.AvailableFuel > UcReactorLiveThreshold || e.Reactor.FissionRate > UcReactorLiveThreshold;
                    if (liveNow != e.CachedLive)
                    {
                        return InvalidateAndFail();
                    }
                    if (HasReactorCriticalEffect(e.Item))
                    {
                        return InvalidateAndFail();
                    }
                }

                return true;
            };
        }
        catch
        {
            return null;
        }
    }

    // Verified in Movable and Sellable Wrecks (2772926011/CSharp/Shared/Plugin.cs:101,132-192):
    // Server build compiles out the body inside #if CLIENT; Client throttles on _nextCrewSyncTime (2s) and IsWreckRescueActive().
    private static Func<bool>? TryBuildMovableWrecksThinkGuard(Type pluginType)
    {
#if !CLIENT
        return static () => true;
#else
        try
        {
            BindingFlags sf = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            FieldInfo? fNextSync = pluginType.GetField("_nextCrewSyncTime", sf);
            MethodInfo? mIsActive = pluginType.GetMethod("IsWreckRescueActive", sf, null, Type.EmptyTypes, null);
            if (fNextSync?.FieldType != typeof(double) || mIsActive?.ReturnType != typeof(bool))
            {
                return null;
            }

            var dmGetNext = new DynamicMethod("BaroTurbo_MW_GetNextSync", typeof(double), Type.EmptyTypes, pluginType, skipVisibility: true);
            ILGenerator ilGet = dmGetNext.GetILGenerator();
            ilGet.Emit(OpCodes.Ldsfld, fNextSync);
            ilGet.Emit(OpCodes.Ret);
            var getNext = (Func<double>)dmGetNext.CreateDelegate(typeof(Func<double>));

            var dmSetNext = new DynamicMethod("BaroTurbo_MW_SetNextSync", typeof(void), new[] { typeof(double) }, pluginType, skipVisibility: true);
            ILGenerator ilSet = dmSetNext.GetILGenerator();
            ilSet.Emit(OpCodes.Ldarg_0);
            ilSet.Emit(OpCodes.Stsfld, fNextSync);
            ilSet.Emit(OpCodes.Ret);
            var setNext = (Action<double>)dmSetNext.CreateDelegate(typeof(Action<double>));

            var dmIsActive = new DynamicMethod("BaroTurbo_MW_IsWreckRescue", typeof(bool), Type.EmptyTypes, pluginType, skipVisibility: true);
            ILGenerator ilAct = dmIsActive.GetILGenerator();
            ilAct.Emit(OpCodes.Call, mIsActive);
            ilAct.Emit(OpCodes.Ret);
            var isWreckRescue = (Func<bool>)dmIsActive.CreateDelegate(typeof(Func<bool>));

            return () =>
            {
                double now = Timing.TotalTime;
                if (now < getNext()) { return true; }
                if (!isWreckRescue())
                {
                    setNext(now + 2.0);
                    return true;
                }
                return false;
            };
        }
        catch
        {
            return null;
        }
#endif
    }

    // Verified in Real Sonar (2936760984/Lua/think.lua:1-22):
    // Decrements updateAfflictionCooldown (and enemySonarCooldown when RealSonar.EnemySub is set) until <= 0.
    private static Func<bool>? TryBuildRealSonarThinkGuard(object closure)
    {
        try
        {
            string? src = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(src) ||
                (!src.Contains("2936760984", StringComparison.OrdinalIgnoreCase) &&
                 !src.Contains("RealSonar", StringComparison.OrdinalIgnoreCase) &&
                 !src.Contains("Real Sonar", StringComparison.OrdinalIgnoreCase) &&
                 !src.EndsWith("think.lua", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            if (!TryGetClosureUpvalueIndex(closure, "enemySonarCooldown", out int idxEnemy) ||
                !TryGetClosureUpvalueIndex(closure, "updateAfflictionCooldown", out int idxAff))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "RealSonar") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::RealSonar.Think", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasDecrementHelper) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            var weakScript = new WeakReference<object>(script);
            return () =>
            {
#if CLIENT
                if (GameMain.Instance?.Paused == true) { return true; }
#endif
                if (!weakClosure.TryGetTarget(out object? c) || !weakScript.TryGetTarget(out object? s))
                {
                    return false;
                }
                if (readers.IsGlobalSubTableFieldFalsy(s, "RealSonar", "EnemySub"))
                {
                    return readers.TryDecrementUpvalueIfAbove(c, idxAff, 0.0);
                }
                return readers.TryDecrementTwoUpvaluesIfBothAbove(c, idxEnemy, idxAff, 0.0);
            };
        }
        catch
        {
            return null;
        }
    }

    private static Func<bool>? TryBuildMidiPlayerThinkGuard(object closure)
    {
        try
        {
            if (!IsMidiSource(TryGetClosureSourceName(closure), "player.lua")) { return null; }
            if (!TryGetClosureUpvalueIndex(closure, "Player", out int idxPlayer) ||
                !TryGetClosureUpvalueIndex(closure, "mirrorThink", out _))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.Player.Think", closure)) { return null; }
            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return () =>
                weakClosure.TryGetTarget(out object? c) &&
                readers.IsUpvalueTableFieldFalsy(c, idxPlayer, "jamLeaderID") &&
                readers.IsUpvalueTableFieldFalsy(c, idxPlayer, "playing");
        }
        catch
        {
            return null;
        }
    }

#if !CLIENT
    // Verified in Soundproof Walls (3153737715/bin/Server/Windows/SoundproofWalls.dll, SoundproofWalls.Plugin:107-123):
    // spw_serverupdate only sends config requests when !ReceivedConfig && Timing.TotalTime > LastConfigRequestTime + 10f.
    private static Func<bool>? TryBuildSpwServerUpdateThinkGuard(Assembly spwAsm)
    {
        try
        {
            Type? pluginType = spwAsm.GetType("SoundproofWalls.Plugin", throwOnError: false);
            if (pluginType == null) { return null; }

            BindingFlags sf = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            FieldInfo? fReceived = pluginType.GetField("ReceivedConfig", sf);
            FieldInfo? fLastReq = pluginType.GetField("LastConfigRequestTime", sf);
            MethodInfo? mTotalTime = typeof(Timing).GetProperty(nameof(Timing.TotalTime), BindingFlags.Static | BindingFlags.Public)?.GetGetMethod(true);
            if (fReceived?.FieldType != typeof(bool) || fLastReq?.FieldType != typeof(float) || mTotalTime == null)
            {
                return null;
            }

            var dm = new DynamicMethod(
                "BaroTurbo_SPW_ServerUpdateGuard",
                typeof(bool),
                Type.EmptyTypes,
                pluginType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            Label lblSkip = il.DefineLabel();

            il.Emit(OpCodes.Ldsfld, fReceived);
            il.Emit(OpCodes.Brtrue_S, lblSkip);

            il.Emit(OpCodes.Call, mTotalTime);
            il.Emit(OpCodes.Ldsfld, fLastReq);
            il.Emit(OpCodes.Ldc_R4, 10.0f);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Conv_R8);
            il.Emit(OpCodes.Cgt);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ceq);
            il.Emit(OpCodes.Ret);

            il.MarkLabel(lblSkip);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);

            return (Func<bool>)dm.CreateDelegate(typeof(Func<bool>));
        }
        catch
        {
            return null;
        }
    }

    // Verified in MIDI Instruments (3692939185/Lua/player.lua:710-748):
    // MidiMod.Server.BuffApply loops `for charID in pairs(playing)` once/sec; no-op when `playing` is empty.
    private static Func<bool>? TryBuildMidiServerBuffGuard(object closure)
    {
        try
        {
            string? src = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(src) ||
                (!src.Contains("3692939185", StringComparison.OrdinalIgnoreCase) &&
                 !src.Contains("midi", StringComparison.OrdinalIgnoreCase) &&
                 !src.EndsWith("player.lua", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            if (!TryGetClosureUpvalueIndex(closure, "playing", out int idxPlaying) ||
                !TryGetClosureUpvalueIndex(closure, "acc", out _))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.Server.BuffApply", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasTableEmptyCheck) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return () => weakClosure.TryGetTarget(out object? c) && readers.IsUpvalueTableEmpty(c, idxPlaying);
        }
        catch
        {
            return null;
        }
    }
#else
    // Verified in NTCeHUDAutoMod (3816467889/CSharp/Client/AC6TargetingHUDAuto.cs:83,159-189 + TechCrosshairHUDAuto.cs:31,66-74):
    // UpdateTargeting performs no state mutations and returns null whenever !LockModeEnabled.
    private static Func<bool>? TryBuildAc6TargetingThinkGuard(Type ac6Type)
    {
        try
        {
            MethodInfo? mGetLock = ac6Type.GetProperty("LockModeEnabled", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetGetMethod(true);
            if (mGetLock == null || mGetLock.ReturnType != typeof(bool)) { return null; }

            var dm = new DynamicMethod(
                "BaroTurbo_AC6_TargetingGuard",
                typeof(bool),
                Type.EmptyTypes,
                ac6Type,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Call, mGetLock);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ceq);
            il.Emit(OpCodes.Ret);
            return (Func<bool>)dm.CreateDelegate(typeof(Func<bool>));
        }
        catch
        {
            return null;
        }
    }

    // Verified in NTCS Lobotomy (3816471654/Lua/Scripts/Client/effects.lua:1-15):
    // Returns when GameIsPaused or Level.Loaded is nil; otherwise decrements NTCS_Lobotomy.ClientUpdateCooldown until <= 0.
    private static Func<bool>? TryBuildNtcsLobotomyClientUpdateGuard(object closure)
    {
        try
        {
            string? src = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(src) ||
                (!src.Contains("3816471654", StringComparison.OrdinalIgnoreCase) &&
                 !src.Contains("Lobotomy", StringComparison.OrdinalIgnoreCase) &&
                 !src.EndsWith("effects.lua", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null) { return null; }
            object? loboTbl = TryGetGlobalTable(script, "NTCS_Lobotomy");
            if (loboTbl == null) { return null; }

            MethodInfo? rawGet = loboTbl.GetType().GetMethod("RawGet", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            if (rawGet?.Invoke(loboTbl, new object[] { "ClientUpdateCooldown" }) == null ||
                rawGet?.Invoke(loboTbl, new object[] { "ClientUpdateInterval" }) == null)
            {
                return null;
            }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::NTCSLobotomy.ClientUpdate", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasDecrementHelper) { return null; }

            var weakScript = new WeakReference<object>(script);
            return () =>
            {
                if (GameMain.Instance?.Paused == true || Level.Loaded == null) { return true; }
                return weakScript.TryGetTarget(out object? s) &&
                    readers.TryDecrementGlobalSubTableFieldIfAbove(s, "NTCS_Lobotomy", "ClientUpdateCooldown", 1.0);
            };
        }
        catch
        {
            return null;
        }
    }

    // Verified in MIDI Instruments (3692939185/Lua/spw_compat.lua:34-40):
    // Returns immediately while os.clock() < nextAttempt.
    private static Func<bool>? TryBuildMidiSpwCompatLoadGuard(object closure)
    {
        try
        {
            if (!IsMidiSource(TryGetClosureSourceName(closure), "spw_compat.lua")) { return null; }
            if (!TryGetClosureUpvalueIndex(closure, "nextAttempt", out int idxNextAttempt) ||
                !TryGetClosureUpvalueIndex(closure, "install", out _))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.SpwCompatLoad", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasNumberReader || !readers.HasOsClockTime0) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return () =>
                weakClosure.TryGetTarget(out object? c) &&
                readers.IsUpvalueNumberGreaterThan(c, idxNextAttempt, readers.GetOsClockSeconds());
        }
        catch
        {
            return null;
        }
    }

    private static bool HasUpperChar(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsUpper(s[i])) { return true; }
        }
        return false;
    }

    private static bool IsHoldingAnyMidiInstrument(
        Character controlled,
        object instrumentsTable,
        MoonSharpReaders readers)
    {
        CharacterInventory? inv = controlled.Inventory;
        if (inv == null) { return false; }

        var getSlotsByType = charInvSlotsByTypeRef;
        var getSlotItems = itemSlotItemsRef;
        if (getSlotsByType == null || getSlotItems == null) { return true; }

        Dictionary<InvSlotType, List<Inventory.ItemSlot>> slotsByType = getSlotsByType(inv);
        Item? rightItem = null;
        if (slotsByType.TryGetValue(InvSlotType.RightHand, out List<Inventory.ItemSlot>? rList) && rList.Count > 0)
        {
            List<Item> rItems = getSlotItems(rList[0]);
            if (rItems.Count > 0) { rightItem = rItems[0]; }
        }
        if (rightItem?.Prefab != null)
        {
            string id = rightItem.Prefab.Identifier.Value;
            if (!string.IsNullOrEmpty(id))
            {
                string key = HasUpperChar(id) ? id.ToLowerInvariant() : id;
                if (!readers.IsTableKeyFalsy(instrumentsTable, key)) { return true; }
            }
        }

        Item? leftItem = null;
        if (slotsByType.TryGetValue(InvSlotType.LeftHand, out List<Inventory.ItemSlot>? lList) && lList.Count > 0)
        {
            List<Item> lItems = getSlotItems(lList[0]);
            if (lItems.Count > 0) { leftItem = lItems[0]; }
        }
        if (leftItem != null && !ReferenceEquals(leftItem, rightItem) && leftItem.Prefab != null)
        {
            string id = leftItem.Prefab.Identifier.Value;
            if (!string.IsNullOrEmpty(id))
            {
                string key = HasUpperChar(id) ? id.ToLowerInvariant() : id;
                if (!readers.IsTableKeyFalsy(instrumentsTable, key)) { return true; }
            }
        }

        return false;
    }

    // Verified in Limb Hotkeys (3290017634/Lua/Autorun/main.lua:346):
    // Body is strictly `limbAlreadySelectedThisFrame = false`.
    private static Func<bool>? TryBuildLimbHotkeysThinkGuard(object closure)
    {
        try
        {
            string? src = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(src) ||
                (!src.Contains("3290017634", StringComparison.OrdinalIgnoreCase) &&
                 !src.Contains("Limb Hotkeys", StringComparison.OrdinalIgnoreCase) &&
                 !src.EndsWith("main.lua", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            if (!TryGetClosureUpvalueIndex(closure, "limbAlreadySelectedThisFrame", out int idxFlag)) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::LimbHotkeys.Think", closure)) { return null; }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null) { return null; }
            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return () => weakClosure.TryGetTarget(out object? c) && readers.IsUpvalueFalsy(c, idxFlag);
        }
        catch
        {
            return null;
        }
    }

    // Verified in Unconscious Healthbars (3189828754/Lua/Autorun/mod.lua:13-38):
    // `color` is only consumed by Character.DrawFront when a character has ShowHealthBar && DisplayedVitality <= 0 && !IsDead.
    private static Func<bool>? TryBuildUnconsciousHealthbarsThinkGuard(object closure)
    {
        try
        {
            string? src = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(src) ||
                (!src.Contains("3189828754", StringComparison.OrdinalIgnoreCase) &&
                 !src.Contains("Unconscious", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            if (!TryGetClosureUpvalueIndex(closure, "alpha", out _) ||
                !TryGetClosureUpvalueIndex(closure, "color", out _) ||
                !TryGetClosureUpvalueIndex(closure, "colorPhase", out _))
            {
                return null;
            }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::UnconsciousHealthbars.Think", closure)) { return null; }

            return static () =>
            {
                List<Character>? chars = Character.CharacterList;
                if (chars == null) { return true; }
                int n = chars.Count;
                for (int i = 0; i < n; i++)
                {
                    Character c = chars[i];
                    if (c != null && !c.Removed && !c.IsDead &&
                        c.Params != null && c.Params.ShowHealthBar &&
                        c.CharacterHealth != null && c.CharacterHealth.DisplayedVitality <= 0.0f)
                    {
                        return false;
                    }
                }
                return true;
            };
        }
        catch
        {
            return null;
        }
    }

    // Verified in Unforeseen Consequences (3810833207/Lua/Scripts/client.lua:1381-1425):
    // No-op when stepCamera, stepFlash, enforceMute, sequenceActive, alyxVideo, and UC.Frozen are all inactive.
    private static Func<bool>? TryBuildUcClientThinkGuard(object closure)
    {
        try
        {
            if (!ThirdPartyModFingerprintGuard.TryGetLuaSourceCode(closure, out string? srcName, out _, out object? srcObj) ||
                srcObj == null ||
                !IsUcClientSource(srcName))
            {
                return null;
            }

            if (!TryGetClosureUpvalueIndex(closure, "stepCamera", out int idxStepCam) ||
                !TryGetClosureUpvalueIndex(closure, "stepFlash", out int idxStepFlash) ||
                !TryGetClosureUpvalueIndex(closure, "enforceMute", out int idxEnforceMute) ||
                !TryGetClosureUpvalueIndex(closure, "sequenceActive", out int idxSeqActive) ||
                !TryGetClosureUpvalueIndex(closure, "alyxVideo", out int idxAlyxVideo))
            {
                return null;
            }

            object? stepCamDv = TryGetClosureUpvalueDynValue(closure, idxStepCam);
            object? stepCamClosure = stepCamDv?.GetType().GetProperty("Function", BindingFlags.Instance | BindingFlags.Public)?.GetValue(stepCamDv);
            object? stepFlashDv = TryGetClosureUpvalueDynValue(closure, idxStepFlash);
            object? stepFlashClosure = stepFlashDv?.GetType().GetProperty("Function", BindingFlags.Instance | BindingFlags.Public)?.GetValue(stepFlashDv);
            object? enforceDv = TryGetClosureUpvalueDynValue(closure, idxEnforceMute);
            object? enforceClosure = enforceDv?.GetType().GetProperty("Function", BindingFlags.Instance | BindingFlags.Public)?.GetValue(enforceDv);
            if (stepCamClosure == null || stepFlashClosure == null || enforceClosure == null) { return null; }
            if (!HasSameLuaSource(srcObj, stepCamClosure) ||
                !HasSameLuaSource(srcObj, stepFlashClosure) ||
                !HasSameLuaSource(srcObj, enforceClosure))
            {
                return null;
            }

            if (!TryGetClosureUpvalueIndex(stepCamClosure, "camMode", out int idxCamMode) ||
                !TryGetClosureUpvalueIndex(stepFlashClosure, "flashAlpha", out int idxFlashAlpha) ||
                !TryGetClosureUpvalueIndex(stepFlashClosure, "flashRoot", out int idxFlashRoot) ||
                !TryGetClosureUpvalueIndex(enforceClosure, "audioMuted", out int idxAudioMuted) ||
                !TryGetClosureUpvalueIndex(enforceClosure, "alyxBoostChannel", out int idxAlyxBoost) ||
                !TryGetClosureUpvalueIndex(enforceClosure, "applyCategoryPolicy", out _))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "UC") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::UC.ClientThink", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasNumberReader) { return null; }

            var weakThink = new WeakReference<object>(closure);
            var weakStepCam = new WeakReference<object>(stepCamClosure);
            var weakStepFlash = new WeakReference<object>(stepFlashClosure);
            var weakEnforce = new WeakReference<object>(enforceClosure);
            var weakScript = new WeakReference<object>(script);

            return () =>
                weakThink.TryGetTarget(out object? tc) &&
                weakStepCam.TryGetTarget(out object? sc) &&
                weakStepFlash.TryGetTarget(out object? sf) &&
                weakEnforce.TryGetTarget(out object? ec) &&
                weakScript.TryGetTarget(out object? s) &&
                readers.IsUpvalueNil(sc, idxCamMode) &&
                (readers.IsUpvalueNumberLeZero(sf, idxFlashAlpha) || readers.IsUpvalueNil(sf, idxFlashRoot)) &&
                readers.IsUpvalueFalsy(ec, idxAudioMuted) &&
                readers.IsUpvalueNil(ec, idxAlyxBoost) &&
                readers.IsGlobalSubTableFieldFalsy(s, "UC", "MusicDucked") &&
                readers.IsUpvalueFalsy(tc, idxSeqActive) &&
                readers.IsUpvalueNil(tc, idxAlyxVideo) &&
                readers.IsGlobalSubTableFieldFalsy(s, "UC", "Frozen");
        }
        catch
        {
            return null;
        }
    }

    private static Func<bool>? TryBuildMidiGuiThinkGuard(object closure)
    {
        try
        {
            if (!IsMidiSource(TryGetClosureSourceName(closure), "gui.lua")) { return null; }
            if (!TryGetClosureUpvalueIndex(closure, "wasHoldingInstrument", out int idxWasHolding) ||
                !TryGetClosureUpvalueIndex(closure, "MGUI", out int idxMgui) ||
                !TryGetClosureUpvalueIndex(closure, "pendingRebuild", out int idxPendingRebuild))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null) { return null; }
            object? midiTbl = TryGetGlobalTable(script, "MidiMod");
            if (midiTbl == null) { return null; }
            MethodInfo? rawGet = midiTbl.GetType().GetMethod("RawGet", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            object? instDv = rawGet?.Invoke(midiTbl, new object[] { "Instruments" });
            object? instTbl = instDv?.GetType().GetProperty("Table", BindingFlags.Instance | BindingFlags.Public)?.GetValue(instDv);
            if (instTbl == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.GUI.Think", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            var weakInstTbl = new WeakReference<object>(instTbl);

            return () =>
            {
                if (!weakClosure.TryGetTarget(out object? c) || !weakInstTbl.TryGetTarget(out object? inst))
                {
                    return false;
                }
                if (!readers.IsUpvalueFalsy(c, idxWasHolding) ||
                    !readers.IsUpvalueFalsy(c, idxPendingRebuild) ||
                    !readers.IsUpvalueTableFieldFalsy(c, idxMgui, "isOpen"))
                {
                    return false;
                }
                Character? controlled = Character.Controlled;
                return controlled == null || !IsHoldingAnyMidiInstrument(controlled, inst, readers);
            };
        }
        catch
        {
            return null;
        }
    }

    private static Func<bool>? TryBuildMidiParsePumpGuard(object closure)
    {
        try
        {
            if (!IsMidiSource(TryGetClosureSourceName(closure), "midi_parser.lua")) { return null; }
            if (!TryGetClosureUpvalueIndex(closure, "MidiParser", out int idxParser)) { return null; }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.ParsePump", closure)) { return null; }
            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return () => weakClosure.TryGetTarget(out object? c) && readers.IsUpvalueTableFieldFalsy(c, idxParser, "_parseState");
        }
        catch
        {
            return null;
        }
    }

    private static Func<bool>? TryBuildMidiJitterPumpGuard(object closure)
    {
        try
        {
            if (!IsMidiSource(TryGetClosureSourceName(closure), "network.lua")) { return null; }
            if (!TryGetClosureUpvalueIndex(closure, "_noteBufLen", out int idxLen)) { return null; }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.JitterPump", closure)) { return null; }
            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasNumberReader) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return () => weakClosure.TryGetTarget(out object? c) && readers.IsUpvalueNumberZero(c, idxLen);
        }
        catch
        {
            return null;
        }
    }

    private static Func<bool>? TryBuildMidiSoundTickGuard(object closure)
    {
        try
        {
            if (!IsMidiSource(TryGetClosureSourceName(closure), "sound_engine.lua")) { return null; }
            if (!TryGetClosureUpvalueIndex(closure, "pumpLoadQueue", out int idxPump) ||
                !TryGetClosureUpvalueIndex(closure, "SoundEngine", out int idxSe))
            {
                return null;
            }

            object? pumpDv = TryGetClosureUpvalueDynValue(closure, idxPump);
            object? pumpClosure = pumpDv?.GetType().GetProperty("Function", BindingFlags.Instance | BindingFlags.Public)?.GetValue(pumpDv);
            if (pumpClosure == null) { return null; }
            if (!TryGetClosureUpvalueIndex(pumpClosure, "_loadQueue", out int idxLoadQueue) ||
                !TryGetClosureUpvalueIndex(pumpClosure, "_loadDone", out int idxLoadDone))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.SoundTick", closure)) { return null; }
            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasNumberReader || !readers.HasTableLenReader)
            {
                return null;
            }

            var weakClosure = new WeakReference<object>(closure);
            var weakPump = new WeakReference<object>(pumpClosure);

            return () =>
                weakClosure.TryGetTarget(out object? c) &&
                weakPump.TryGetTarget(out object? pc) &&
                (readers.IsUpvalueNil(pc, idxLoadQueue) || !readers.IsUpvalueFalsy(pc, idxLoadDone)) &&
                readers.IsUpvalueTableFieldNumberZero(c, idxSe, "notesThisFrame") &&
                readers.IsUpvalueTableSubTableLenZero(c, idxSe, "activeChannels") &&
                readers.IsUpvalueTableSubTableLenZero(c, idxSe, "noteQueue");
        }
        catch
        {
            return null;
        }
    }

    private static Func<bool>? TryBuildMidiRangeSyncGuard(object closure)
    {
        try
        {
            if (!IsMidiSource(TryGetClosureSourceName(closure), "range_settings.lua")) { return null; }
            if (!TryGetClosureUpvalueIndex(closure, "lastClient", out int idxLastClient) ||
                !TryGetClosureUpvalueIndex(closure, "synced", out int idxSynced) ||
                !TryGetClosureUpvalueIndex(closure, "requestState", out _))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.RangeSync", closure)) { return null; }
            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasUserDataReader) { return null; }

            var weakClosure = new WeakReference<object>(closure);

            return () =>
            {
                if (!weakClosure.TryGetTarget(out object? c)) { return false; }
                object? curClient = GameMain.Client;
                if (!readers.IsUpvalueUserDataSameRef(c, idxLastClient, curClient)) { return false; }
                return curClient == null || GameMain.IsSingleplayer || !readers.IsUpvalueFalsy(c, idxSynced);
            };
        }
        catch
        {
            return null;
        }
    }

    // Verified in MIDI Instruments (3692939185/Lua/Autorun/init.lua:180-193):
    // Increments `checkCounter` and returns unless `checkCounter % 60 == 0`.
    private static Func<bool>? TryBuildMidiLiveConfigGuard(object closure)
    {
        try
        {
            if (!IsMidiSource(TryGetClosureSourceName(closure), "init.lua")) { return null; }
            if (!TryGetClosureUpvalueIndex(closure, "checkCounter", out int idxCounter) ||
                !TryGetClosureUpvalueIndex(closure, "readVolumeFromXML", out _) ||
                !TryGetClosureUpvalueIndex(closure, "lastKnownVolume", out _))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.LiveConfig", closure)) { return null; }
            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers?.TryIncrementUpvalueCounterSkipMod == null) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            var tryIncSkip = readers.TryIncrementUpvalueCounterSkipMod;
            return () => weakClosure.TryGetTarget(out object? c) && tryIncSkip(c, idxCounter, 60);
        }
        catch
        {
            return null;
        }
    }
#endif

    private static void ClearLuaPatcherMetadata()
    {
        luaPatcherServiceType = null;
        luaPatcherInstanceField = null;
        luaPatcherRegisteredPatchesField = null;
        luaPatcherCompatPostfixField = null;
        patchedMethodPrefixMethodProp = null;
        patchedMethodPostfixMethodProp = null;
        patchedMethodPrefixesProp = null;
        patchedMethodPostfixesProp = null;
        methodKeyModuleHandleProp = null;
        methodKeyMetadataTokenProp = null;
        luaCsPatchIdentifierProp = null;
        luaCsPatchFuncProp = null;
        hookLuaCsPatchMethod = null;
        compatHookSetCountGetter = null;
        compatHookSetCountDelegate = null;
        compatHookAfterValue = -1;
        hookLuaCsPatchTranspiled = false;
    }

    private static void TryBindLuaPatcher(Harmony harmony, Assembly luaAsm)
    {
        ClearPatcherState(unpatchFromHarmony: false, clearHookPatch: true);
        ClearLuaPatcherMetadata();

        luaPatcherServiceType = luaAsm.GetType("Barotrauma.LuaCs.LuaPatcherService", throwOnError: false);
        if (luaPatcherServiceType == null) { return; }

        luaPatcherInstanceField = luaPatcherServiceType.GetField(
            "instance",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        luaPatcherRegisteredPatchesField = luaPatcherServiceType.GetField(
            "registeredPatches",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        luaPatcherCompatPostfixField = luaPatcherServiceType.GetField(
            "compatHookPostfixMethods",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        Type? patchedMethodType = luaPatcherServiceType.GetNestedType(
            "PatchedMethod",
            BindingFlags.NonPublic | BindingFlags.Public);
        patchedMethodPrefixMethodProp = patchedMethodType?.GetProperty(
            "HarmonyPrefixMethod",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        patchedMethodPostfixMethodProp = patchedMethodType?.GetProperty(
            "HarmonyPostfixMethod",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        patchedMethodPrefixesProp = patchedMethodType?.GetProperty(
            "Prefixes",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        patchedMethodPostfixesProp = patchedMethodType?.GetProperty(
            "Postfixes",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        Type? methodKeyType = luaPatcherServiceType.GetNestedType(
            "MethodKey",
            BindingFlags.NonPublic | BindingFlags.Public);
        methodKeyModuleHandleProp = methodKeyType?.GetProperty(
            "ModuleHandle",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        methodKeyMetadataTokenProp = methodKeyType?.GetProperty(
            "MetadataToken",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        Type? luaCsPatchType = luaPatcherServiceType.GetNestedType(
            "LuaCsPatch",
            BindingFlags.NonPublic | BindingFlags.Public);
        luaCsPatchIdentifierProp = luaCsPatchType?.GetProperty(
            "Identifier",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        luaCsPatchFuncProp = luaCsPatchType?.GetProperty(
            "PatchFunc",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        if (luaPatcherInstanceField == null ||
            luaPatcherRegisteredPatchesField == null ||
            patchedMethodPrefixMethodProp == null ||
            patchedMethodPostfixMethodProp == null ||
            patchedMethodPrefixesProp == null ||
            patchedMethodPostfixesProp == null)
        {
            ClearLuaPatcherMetadata();
            return;
        }

        // Hook the core 4-arg private Patch(string, MethodBase, LuaCsPatchFunc, HookMethodType)
        // that all public Hook.Patch overloads delegate to.
        MethodInfo? corePatchMethod = null;
        foreach (MethodInfo m in luaPatcherServiceType.GetMethods(
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
        {
            if (m.Name != "Patch" || m.IsGenericMethodDefinition || m.IsGenericMethod) { continue; }
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length == 4 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(MethodBase))
            {
                corePatchMethod = m;
                break;
            }
        }

        var patchMutatedPost = new HarmonyMethod(typeof(LuaCsFastPath), nameof(OnLuaPatcherPatched));
        if (corePatchMethod != null)
        {
            try
            {
                harmony.Patch(corePatchMethod, postfix: patchMutatedPost);
            }
            catch
            {
                // Continue; periodic OnTick scan will still catch registeredPatches
            }
        }
        PatchAllOverloads(harmony, luaPatcherServiceType, "RemovePatch", postfix: patchMutatedPost);
        PatchAllOverloads(harmony, luaPatcherServiceType, "HookMethod", postfix: patchMutatedPost);
        PatchAllOverloads(harmony, luaPatcherServiceType, "UnhookMethod", postfix: patchMutatedPost);

        var clearPost = new HarmonyMethod(typeof(LuaCsFastPath), nameof(OnLuaPatcherCleared));
        if (!PatchMethod(harmony, luaPatcherServiceType, "ClearAll", postfix: clearPost))
        {
            PatchAllOverloads(harmony, luaPatcherServiceType, "Reset", postfix: clearPost);
            PatchAllOverloads(harmony, luaPatcherServiceType, "Dispose", postfix: clearPost);
        }

        TryBindHookLuaCsPatchParamCache(harmony);

        luaPatcherDirty = true;
        SyncLuaPatcherEmptySides(force: true);
    }

    private static void TryBindHookLuaCsPatchParamCache(Harmony harmony)
    {
        hookLuaCsPatchMethod = null;
        compatHookSetCountGetter = null;
        compatHookSetCountDelegate = null;
        compatHookAfterValue = -1;
        hookLuaCsPatchTranspiled = false;
        if (luaPatcherServiceType == null) { return; }

        try
        {
            MethodInfo? target = null;
            foreach (MethodInfo m in luaPatcherServiceType.GetMethods(
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (m.Name != "_hookLuaCsPatch" || m.IsGenericMethodDefinition || m.IsGenericMethod) { continue; }
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length == 5 &&
                    ps[0].ParameterType == typeof(MethodBase) &&
                    ps[1].ParameterType == typeof(object[]) &&
                    ps[2].ParameterType == typeof(object) &&
                    ps[3].ParameterType == typeof(object).MakeByRefType())
                {
                    target = m;
                    break;
                }
            }
            if (target == null) { return; }

            Type hookTypeEnum = target.GetParameters()[4].ParameterType;
            if (hookTypeEnum.IsEnum)
            {
                try { compatHookAfterValue = Convert.ToInt32(Enum.Parse(hookTypeEnum, "After")); } catch { compatHookAfterValue = -1; }
            }

            FieldInfo? compatField = luaPatcherServiceType.GetField(
                "compatHookPrefixMethods",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (compatField != null &&
                compatField.FieldType.IsGenericType &&
                compatField.FieldType.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                Type[] dictArgs = compatField.FieldType.GetGenericArguments();
                if (dictArgs.Length == 2 && !dictArgs[1].IsValueType)
                {
                    PropertyInfo? countProp = dictArgs[1].GetProperty("Count", BindingFlags.Instance | BindingFlags.Public);
                    if (countProp?.PropertyType == typeof(int))
                    {
                        compatHookSetCountGetter = countProp.GetGetMethod(true);
                        if (compatHookSetCountGetter != null)
                        {
                            compatHookSetCountDelegate = BuildIntGetter("BaroTurbo_CompatSetCount", dictArgs[1], compatHookSetCountGetter, -1);
                        }
                    }
                }
            }

            hookLuaCsPatchMethod = target;
            harmony.Patch(
                target,
                transpiler: new HarmonyMethod(typeof(LuaCsFastPath), nameof(Transpile_HookLuaCsPatch)));
            if (hookLuaCsPatchTranspiled)
            {
                RuntimeHelpers.PrepareMethod(target.MethodHandle);
            }
            else
            {
                try { harmony.Unpatch(target, HarmonyPatchType.Transpiler, harmony.Id); } catch { }
                hookLuaCsPatchMethod = null;
            }
        }
        catch
        {
            MethodInfo? m = hookLuaCsPatchMethod;
            if (m != null)
            {
                try { harmony.Unpatch(m, HarmonyPatchType.Transpiler, harmony.Id); } catch { }
            }
            hookLuaCsPatchMethod = null;
            compatHookSetCountGetter = null;
            compatHookSetCountDelegate = null;
            hookLuaCsPatchTranspiled = false;
        }
    }

    public static bool ShouldSkipCompatLuaPatch(MethodBase? originalMethod, object? instance, int hookType)
    {
        if (!Enabled || !RoundActive || hookType != compatHookAfterValue) { return false; }
        CompatFastGuardEntry? entry = compatControlLocalPlayerGuard;
        if (entry == null || !ReferenceEquals(originalMethod, entry.TargetMethod)) { return false; }
        if (entry.GetCount(entry.Callbacks) != entry.ExpectedCount) { return false; }
        if (entry.Guard(instance))
        {
            SkippedFastGuardLuaPatches++;
            return true;
        }
        return false;
    }

    public static Dictionary<string, object> BuildHookArgDictionary(MethodBase originalMethod, object[]? args)
    {
        string?[] names = hookParamNamesCache.GetValue(originalMethod, static m =>
        {
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length == 0) { return Array.Empty<string?>(); }
            var arr = new string?[ps.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                arr[i] = ps[i].Name;
            }
            return arr;
        });

        int len = names.Length;
        var dict = new Dictionary<string, object>(len);
        for (int i = 0; i < len; i++)
        {
            dict.Add(names[i]!, args![i]);
        }
        return dict;
    }

    private static bool IsStloc(OpCode op) =>
        op == OpCodes.Stloc_0 || op == OpCodes.Stloc_1 || op == OpCodes.Stloc_2 || op == OpCodes.Stloc_3 ||
        op == OpCodes.Stloc_S || op == OpCodes.Stloc;

    private static bool TryGetLdlocIndex(CodeInstruction ci, out int localIdx)
    {
        OpCode op = ci.opcode;
        if (op == OpCodes.Ldloc_0) { localIdx = 0; return true; }
        if (op == OpCodes.Ldloc_1) { localIdx = 1; return true; }
        if (op == OpCodes.Ldloc_2) { localIdx = 2; return true; }
        if (op == OpCodes.Ldloc_3) { localIdx = 3; return true; }
        if (op == OpCodes.Ldloc_S || op == OpCodes.Ldloc)
        {
            switch (ci.operand)
            {
                case LocalBuilder lb:
                    localIdx = lb.LocalIndex;
                    return true;
                case LocalVariableInfo lvi:
                    localIdx = lvi.LocalIndex;
                    return true;
                case int i:
                    localIdx = i;
                    return true;
                case byte b:
                    localIdx = b;
                    return true;
                case sbyte sb:
                    localIdx = sb;
                    return true;
                case short s:
                    localIdx = s;
                    return true;
                case ushort us:
                    localIdx = us;
                    return true;
            }
        }
        localIdx = -1;
        return false;
    }

    private static bool IsBrfalse(OpCode op) => op == OpCodes.Brfalse || op == OpCodes.Brfalse_S;

    private static IEnumerable<CodeInstruction> Transpile_HookLuaCsPatch(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mGetParams = AccessTools.Method(typeof(MethodBase), nameof(MethodBase.GetParameters), Type.EmptyTypes);
        ConstructorInfo? ctorDict = AccessTools.Constructor(typeof(Dictionary<string, object>), Type.EmptyTypes);
        MethodInfo? mParamName = AccessTools.PropertyGetter(typeof(ParameterInfo), nameof(ParameterInfo.Name));
        MethodInfo? mDictAdd = AccessTools.Method(typeof(Dictionary<string, object>), nameof(Dictionary<string, object>.Add), new[] { typeof(string), typeof(object) });
        MethodInfo? mHelper = AccessTools.Method(typeof(LuaCsFastPath), nameof(BuildHookArgDictionary), new[] { typeof(MethodBase), typeof(object[]) });

        if (mGetParams == null || ctorDict == null || mParamName == null || mDictAdd == null || mHelper == null)
        {
            return list;
        }

        int startIdx = -1;
        int endIdx = -1;
        CodeInstruction? stlocDict = null;

        for (int i = 1; i <= list.Count - 5; i++)
        {
            if (list[i - 1].opcode == OpCodes.Ldarg_0 &&
                (list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                ReferenceEquals(list[i].operand, mGetParams) &&
                IsStloc(list[i + 1].opcode) &&
                list[i + 2].opcode == OpCodes.Newobj &&
                ReferenceEquals(list[i + 2].operand, ctorDict) &&
                IsStloc(list[i + 3].opcode))
            {
                bool sawParamName = false;
                bool sawDictAdd = false;
                for (int j = i + 4; j < Math.Min(list.Count, i + 35); j++)
                {
                    if ((list[j].opcode == OpCodes.Callvirt || list[j].opcode == OpCodes.Call) &&
                        ReferenceEquals(list[j].operand, mParamName))
                    {
                        sawParamName = true;
                    }
                    else if ((list[j].opcode == OpCodes.Callvirt || list[j].opcode == OpCodes.Call) &&
                        ReferenceEquals(list[j].operand, mDictAdd))
                    {
                        sawDictAdd = true;
                    }
                    else if ((list[j].opcode == OpCodes.Blt || list[j].opcode == OpCodes.Blt_S) &&
                        j >= 2 &&
                        list[j - 1].opcode == OpCodes.Conv_I4 &&
                        list[j - 2].opcode == OpCodes.Ldlen &&
                        sawParamName &&
                        sawDictAdd)
                    {
                        startIdx = i - 1;
                        endIdx = j;
                        stlocDict = new CodeInstruction(list[i + 3].opcode, list[i + 3].operand);
                        break;
                    }
                }
                if (startIdx >= 0) { break; }
            }
        }

        if (startIdx < 0 || endIdx < startIdx || stlocDict == null)
        {
            return list;
        }

        var preservedLabels = new List<Label>(list[startIdx].labels);
        var replacement = new List<CodeInstruction>(7);

        MethodInfo? countGetter = compatHookSetCountGetter;
        IList<LocalVariableInfo>? locals = original?.GetMethodBody()?.LocalVariables;
        if (countGetter != null &&
            countGetter.DeclaringType != null &&
            locals != null &&
            startIdx >= 2 &&
            IsBrfalse(list[startIdx - 1].opcode) &&
            list[startIdx - 1].operand is Label exitLabel &&
            TryGetLdlocIndex(list[startIdx - 2], out int localIdx) &&
            (uint)localIdx < (uint)locals.Count &&
            countGetter.DeclaringType.IsAssignableFrom(locals[localIdx].LocalType))
        {
            var loadSet = new CodeInstruction(list[startIdx - 2].opcode, list[startIdx - 2].operand);
            loadSet.labels.AddRange(preservedLabels);
            preservedLabels.Clear();
            replacement.Add(loadSet);
            replacement.Add(new CodeInstruction(OpCodes.Callvirt, countGetter));
            replacement.Add(new CodeInstruction(OpCodes.Brfalse, exitLabel));
#if CLIENT
            MethodInfo? mCompatSkip = AccessTools.Method(
                typeof(LuaCsFastPath),
                nameof(ShouldSkipCompatLuaPatch),
                new[] { typeof(MethodBase), typeof(object), typeof(int) });
            if (mCompatSkip != null)
            {
                replacement.Add(new CodeInstruction(OpCodes.Ldarg_0));
                replacement.Add(new CodeInstruction(OpCodes.Ldarg_2));
                replacement.Add(new CodeInstruction(OpCodes.Ldarg_S, (byte)4));
                replacement.Add(new CodeInstruction(OpCodes.Call, mCompatSkip));
                replacement.Add(new CodeInstruction(OpCodes.Brtrue, exitLabel));
            }
#endif
        }

        var loadOrig = new CodeInstruction(OpCodes.Ldarg_0);
        if (preservedLabels.Count > 0)
        {
            loadOrig.labels.AddRange(preservedLabels);
        }
        replacement.Add(loadOrig);
        replacement.Add(new CodeInstruction(OpCodes.Ldarg_1));
        replacement.Add(new CodeInstruction(OpCodes.Call, mHelper));
        replacement.Add(stlocDict);

        list.RemoveRange(startIdx, endIdx - startIdx + 1);
        list.InsertRange(startIdx, replacement);
        hookLuaCsPatchTranspiled = true;
        return list;
    }

    private static void OnLuaPatcherPatched()
    {
        luaPatcherDirty = true;
        SyncLuaPatcherEmptySides(force: true);
    }

    private static void OnLuaPatcherCleared()
    {
        ClearPatcherState(unpatchFromHarmony: true);
        luaPatcherDirty = true;
    }

    internal static void ClearPatcherState(bool unpatchFromHarmony = true, bool clearHookPatch = false)
    {
        lock (luaPatcherSyncLock)
        {
            Harmony? h = boundHarmony;
            if (unpatchFromHarmony && h != null)
            {
                if (patchedLuaMethods.Count > 0)
                {
                    foreach (MethodBase m in patchedLuaMethods)
                    {
                        try { h.Unpatch(m, HarmonyPatchType.Transpiler, h.Id); } catch { }
                    }
                }
                if (clearHookPatch && hookLuaCsPatchMethod != null)
                {
                    try { h.Unpatch(hookLuaCsPatchMethod, HarmonyPatchType.Transpiler, h.Id); } catch { }
                }
            }
            patchedLuaMethods.Clear();
            luaPatchMethodSlots.Clear();
            luaPatchSlots = Array.Empty<LuaPatchSlot>();
            luaPatchSlotCount = 0;
            wrappedLuaPatchSides = 0;
            activeFastGuardCount = 0;
            lastLuaPatcherInstance = null;
            if (clearHookPatch)
            {
                hookLuaCsPatchMethod = null;
                compatHookSetCountGetter = null;
                compatHookSetCountDelegate = null;
                compatHookAfterValue = -1;
                hookLuaCsPatchTranspiled = false;
            }
            compatControlLocalPlayerGuard = null;
#if CLIENT
            realSonarSoundMatchCache.Clear();
#endif
            hookParamNamesCache.Clear();
            moonSharpReaders = null;
            cachedUcFastSkipGuard = null;
            cachedUcScriptRef = null;
            cachedUcSourceRef = null;
        }
    }

    private static MethodBase? TryResolveTargetMethodFromKey(object? methodKey)
    {
        if (methodKey == null || methodKeyModuleHandleProp == null || methodKeyMetadataTokenProp == null)
        {
            return null;
        }

        object? mhObj = methodKeyModuleHandleProp.GetValue(methodKey);
        object? tokObj = methodKeyMetadataTokenProp.GetValue(methodKey);
        if (mhObj is not ModuleHandle mh || tokObj is not int token) { return null; }

        Module baroModule = typeof(Character).Module;
        if (mh.Equals(baroModule.ModuleHandle))
        {
            try
            {
                return baroModule.ResolveMethod(token);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is BadImageFormatException)
            {
                return null;
            }
        }
        return null;
    }

    private static object? TryExtractMoonSharpClosure(Delegate? patchDelegate)
    {
        if (patchDelegate == null) { return null; }
        object? target = patchDelegate.Target;
        if (target == null) { return null; }

        try
        {
            return FindClosureInObject(target, depth: 0);
        }
        catch
        {
            return null;
        }
    }

    private static object? FindClosureInObject(object obj, int depth)
    {
        if (depth > 2) { return null; }

        Type t = obj.GetType();
        if (t.FullName == "MoonSharp.Interpreter.Closure")
        {
            return obj;
        }
        if (t.FullName == "MoonSharp.Interpreter.DynValue")
        {
            PropertyInfo? fnProp = t.GetProperty("Function", BindingFlags.Instance | BindingFlags.Public);
            return fnProp?.GetValue(obj);
        }

        FieldInfo[] fields = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        for (int i = 0; i < fields.Length; i++)
        {
            Type ft = fields[i].FieldType;
            if (ft.IsPrimitive || ft == typeof(string)) { continue; }

            object? val = fields[i].GetValue(obj);
            if (val == null) { continue; }

            string? fullName = val.GetType().FullName;
            if (fullName == "MoonSharp.Interpreter.Closure")
            {
                return val;
            }
            if (fullName == "MoonSharp.Interpreter.DynValue")
            {
                PropertyInfo? fnProp = val.GetType().GetProperty("Function", BindingFlags.Instance | BindingFlags.Public);
                object? fn = fnProp?.GetValue(val);
                if (fn != null) { return fn; }
            }
            else if (depth < 2 && ft.Name.Contains("DisplayClass", StringComparison.Ordinal))
            {
                object? nested = FindClosureInObject(val, depth + 1);
                if (nested != null) { return nested; }
            }
        }

        return null;
    }

    private static string? TryGetClosureSourceName(object closure)
    {
        return ThirdPartyModFingerprintGuard.TryGetLuaSourceCode(closure, out string? name, out _, out _) ? name : null;
    }

    private static bool TryGetClosureUpvalueIndex(object closure, string targetName, out int index)
    {
        index = -1;
        try
        {
            Type closureType = closure.GetType();
            MethodInfo? mCount = closureType.GetMethod("GetUpvaluesCount", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            MethodInfo? mName = closureType.GetMethod("GetUpvalueName", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
            if (mCount == null || mName == null) { return false; }

            if (mCount.Invoke(closure, null) is not int count || count <= 0) { return false; }
            for (int i = 0; i < count; i++)
            {
                if (string.Equals(mName.Invoke(closure, new object[] { i }) as string, targetName, StringComparison.Ordinal))
                {
                    index = i;
                    return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    private static object? TryGetClosureUpvalueDynValue(object closure, int index)
    {
        try
        {
            MethodInfo? mGetUpval = closure.GetType().GetMethod("GetUpvalue", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
            return mGetUpval?.Invoke(closure, new object[] { index });
        }
        catch
        {
            return null;
        }
    }

    private static object? TryGetGlobalTable(object script, string globalName)
    {
        try
        {
            object? globals = script.GetType().GetProperty("Globals", BindingFlags.Instance | BindingFlags.Public)?.GetValue(script);
            if (globals == null) { return null; }
            MethodInfo? rawGet = globals.GetType().GetMethod("RawGet", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            object? dv = rawGet?.Invoke(globals, new object[] { globalName });
            return dv?.GetType().GetProperty("Table", BindingFlags.Instance | BindingFlags.Public)?.GetValue(dv);
        }
        catch
        {
            return null;
        }
    }

    private static Func<object, object?> BuildObjGetter(
        string name,
        Type ownerType,
        MethodInfo getter,
        bool sentinelOnMismatch = false)
    {
        var dm = new DynamicMethod(name, typeof(object), new[] { typeof(object) }, typeof(LuaCsFastPath), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblMismatch = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, ownerType);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblMismatch);
        il.Emit(OpCodes.Callvirt, getter);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblMismatch);
        il.Emit(OpCodes.Pop);
        if (sentinelOnMismatch)
        {
            il.Emit(OpCodes.Ldsfld, wrongTypeSentinelField);
        }
        else
        {
            il.Emit(OpCodes.Ldnull);
        }
        il.Emit(OpCodes.Ret);

        return (Func<object, object?>)dm.CreateDelegate(typeof(Func<object, object?>));
    }

    private static Func<object, TArg, object?> BuildObjArgCall<TArg>(
        string name,
        Type ownerType,
        MethodInfo method,
        bool sentinelOnMismatch = false)
    {
        var dm = new DynamicMethod(name, typeof(object), new[] { typeof(object), typeof(TArg) }, typeof(LuaCsFastPath), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblMismatch = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, ownerType);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblMismatch);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, method);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblMismatch);
        il.Emit(OpCodes.Pop);
        if (sentinelOnMismatch)
        {
            il.Emit(OpCodes.Ldsfld, wrongTypeSentinelField);
        }
        else
        {
            il.Emit(OpCodes.Ldnull);
        }
        il.Emit(OpCodes.Ret);

        return (Func<object, TArg, object?>)dm.CreateDelegate(typeof(Func<object, TArg, object?>));
    }

    private static Func<object, int> BuildIntGetter(string name, Type ownerType, MethodInfo getter, int fallback)
    {
        var dm = new DynamicMethod(name, typeof(int), new[] { typeof(object) }, typeof(LuaCsFastPath), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblMismatch = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, ownerType);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblMismatch);
        il.Emit(OpCodes.Callvirt, getter);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblMismatch);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldc_I4, fallback);
        il.Emit(OpCodes.Ret);

        return (Func<object, int>)dm.CreateDelegate(typeof(Func<object, int>));
    }

    private static Func<object, bool> BuildBoolGetter(string name, Type ownerType, MethodInfo getter)
    {
        var dm = new DynamicMethod(name, typeof(bool), new[] { typeof(object) }, typeof(LuaCsFastPath), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblMismatch = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, ownerType);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblMismatch);
        il.Emit(OpCodes.Callvirt, getter);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblMismatch);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<object, bool>)dm.CreateDelegate(typeof(Func<object, bool>));
    }

    private static Func<object, double> BuildDoubleGetter(string name, Type ownerType, MethodInfo getter)
    {
        var dm = new DynamicMethod(name, typeof(double), new[] { typeof(object) }, typeof(LuaCsFastPath), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblMismatch = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, ownerType);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblMismatch);
        il.Emit(OpCodes.Callvirt, getter);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblMismatch);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldc_R8, double.NaN);
        il.Emit(OpCodes.Ret);

        return (Func<object, double>)dm.CreateDelegate(typeof(Func<object, double>));
    }

    private static Func<object, object?> BuildUserDataObjectGetter(
        Type dynValType,
        MethodInfo getUserData,
        MethodInfo getUdObj)
    {
        var dm = new DynamicMethod("BaroTurbo_MS_GetUserDataObj", typeof(object), new[] { typeof(object) }, typeof(LuaCsFastPath), skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblNull = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, dynValType);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblNull);
        il.Emit(OpCodes.Callvirt, getUserData);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblNull);
        il.Emit(OpCodes.Callvirt, getUdObj);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNull);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);

        return (Func<object, object?>)dm.CreateDelegate(typeof(Func<object, object?>));
    }

    private sealed class TableNextKeyIlHelper(
        Type dynValType,
        Type tableType,
        Type dataTypeEnum,
        Type nullablePairType,
        Type pairType,
        MethodInfo getMetaTable,
        MethodInfo getTypeMethod,
        MethodInfo tableNextKey,
        MethodInfo getDynValNil,
        MethodInfo hasValueGetter,
        MethodInfo getValueOrDefault,
        MethodInfo pairGetKey,
        MethodInfo? pairGetValue,
        MoonSharpTypeCodes typeCodes)
    {
        public Type DynValType => dynValType;
        public MethodInfo GetDynValNil => getDynValNil;
        public MethodInfo? PairGetValue => pairGetValue;

        public static TableNextKeyIlHelper? TryCreate(
            Type dynValType,
            Type tableType,
            Type dataTypeEnum,
            MethodInfo getMetaTable,
            MethodInfo getTypeMethod,
            MethodInfo? tableNextKey,
            MethodInfo? getDynValNil,
            MoonSharpTypeCodes typeCodes)
        {
            if (tableNextKey == null || getDynValNil == null) { return null; }

            Type nullablePairType = tableNextKey.ReturnType;
            Type? pairType = Nullable.GetUnderlyingType(nullablePairType);
            MethodInfo? hasValueGetter = pairType != null ? nullablePairType.GetProperty("HasValue")?.GetGetMethod(true) : null;
            MethodInfo? getValOrDef = pairType != null ? nullablePairType.GetMethod("GetValueOrDefault", Type.EmptyTypes) : null;
            MethodInfo? pairGetKey = pairType?.GetProperty("Key", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            if (pairType == null || !pairType.IsValueType || hasValueGetter == null || getValOrDef == null ||
                pairGetKey == null || pairGetKey.ReturnType != dynValType)
            {
                return null;
            }

            MethodInfo? pairGetValue = pairType.GetProperty("Value", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            if (pairGetValue != null && pairGetValue.ReturnType != dynValType)
            {
                pairGetValue = null;
            }

            return new TableNextKeyIlHelper(
                dynValType, tableType, dataTypeEnum, nullablePairType, pairType,
                getMetaTable, getTypeMethod, tableNextKey, getDynValNil,
                hasValueGetter, getValOrDef, pairGetKey, pairGetValue, typeCodes);
        }

        public LocalBuilder EmitLoadPlainTable(ILGenerator il, Label lblInvalid)
        {
            LocalBuilder locTable = il.DeclareLocal(tableType);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Isinst, tableType);
            il.Emit(OpCodes.Stloc, locTable);
            il.Emit(OpCodes.Ldloc, locTable);
            il.Emit(OpCodes.Brfalse, lblInvalid);

            il.Emit(OpCodes.Ldloc, locTable);
            il.Emit(OpCodes.Callvirt, getMetaTable);
            il.Emit(OpCodes.Brtrue, lblInvalid);
            return locTable;
        }

        public void EmitNextKeyAndUnpack(
            ILGenerator il,
            LocalBuilder locTable,
            LocalBuilder? locKeyIn,
            Label lblNoPair,
            Label lblEmptyKey,
            out LocalBuilder locPair,
            out LocalBuilder locKeyOut)
        {
            LocalBuilder locNullablePair = il.DeclareLocal(nullablePairType);
            locPair = il.DeclareLocal(pairType);
            locKeyOut = il.DeclareLocal(dynValType);
            LocalBuilder locDataType = il.DeclareLocal(dataTypeEnum);

            il.Emit(OpCodes.Ldloc, locTable);
            if (locKeyIn != null)
            {
                il.Emit(OpCodes.Ldloc, locKeyIn);
            }
            else
            {
                il.Emit(OpCodes.Call, getDynValNil);
            }
            il.Emit(OpCodes.Callvirt, tableNextKey);
            il.Emit(OpCodes.Stloc, locNullablePair);

            il.Emit(OpCodes.Ldloca, locNullablePair);
            il.Emit(OpCodes.Call, hasValueGetter);
            il.Emit(OpCodes.Brfalse, lblNoPair);

            il.Emit(OpCodes.Ldloca, locNullablePair);
            il.Emit(OpCodes.Call, getValueOrDefault);
            il.Emit(OpCodes.Stloc, locPair);

            il.Emit(OpCodes.Ldloca, locPair);
            il.Emit(OpCodes.Call, pairGetKey);
            il.Emit(OpCodes.Stloc, locKeyOut);
            il.Emit(OpCodes.Ldloc, locKeyOut);
            il.Emit(OpCodes.Brfalse, lblEmptyKey);

            il.Emit(OpCodes.Ldloc, locKeyOut);
            il.Emit(OpCodes.Callvirt, getTypeMethod);
            il.Emit(OpCodes.Stloc, locDataType);

            il.Emit(OpCodes.Ldloc, locDataType);
            il.Emit(OpCodes.Ldc_I4, typeCodes.Nil);
            il.Emit(OpCodes.Beq, lblEmptyKey);

            il.Emit(OpCodes.Ldloc, locDataType);
            il.Emit(OpCodes.Ldc_I4, typeCodes.Void);
            il.Emit(OpCodes.Beq, lblEmptyKey);
        }
    }

    private static Func<object, bool>? BuildIsTableEmpty(TableNextKeyIlHelper? helper)
    {
        if (helper == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_IsTableEmpty",
            typeof(bool),
            new[] { typeof(object) },
            typeof(LuaCsFastPath),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblTrue = il.DefineLabel();
        Label lblFalse = il.DefineLabel();

        LocalBuilder locTable = helper.EmitLoadPlainTable(il, lblFalse);
        helper.EmitNextKeyAndUnpack(il, locTable, locKeyIn: null, lblNoPair: lblFalse, lblEmptyKey: lblTrue, out _, out _);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblTrue);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        return (Func<object, bool>)dm.CreateDelegate(typeof(Func<object, bool>));
    }

    private static Func<object, double, bool>? BuildDynValueDecrementHelper(
        Type dynValType,
        MethodInfo getType,
        FieldInfo? fReadOnly,
        FieldInfo? fNumber,
        FieldInfo? fHashCode,
        int dtNumber,
        bool mutate)
    {
        if (fReadOnly == null || fReadOnly.FieldType != typeof(bool) ||
            fNumber == null || fNumber.FieldType != typeof(double) ||
            (mutate && (fHashCode == null || fHashCode.FieldType != typeof(int))))
        {
            return null;
        }

        var dm = new DynamicMethod(
            mutate ? "BaroTurbo_TryDecrementDynValueIfAbove" : "BaroTurbo_CanDecrementDynValueIfAbove",
            typeof(bool),
            new[] { typeof(object), typeof(double) },
            typeof(LuaCsFastPath),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locDyn = il.DeclareLocal(dynValType);
        LocalBuilder locCur = il.DeclareLocal(typeof(double));
        Label lblFalse = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, dynValType);
        il.Emit(OpCodes.Stloc, locDyn);
        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Brfalse_S, lblFalse);

        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Ldfld, fReadOnly);
        il.Emit(OpCodes.Brtrue_S, lblFalse);

        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Callvirt, getType);
        il.Emit(OpCodes.Ldc_I4, dtNumber);
        il.Emit(OpCodes.Bne_Un_S, lblFalse);

        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Ldfld, fNumber);
        il.Emit(OpCodes.Stloc, locCur);

        il.Emit(OpCodes.Ldloc, locCur);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ble_Un_S, lblFalse);

        il.Emit(OpCodes.Ldloc, locCur);
        il.Emit(OpCodes.Ldc_R8, 9007199254740992.0);
        il.Emit(OpCodes.Bge_Un_S, lblFalse);

        if (mutate)
        {
            il.Emit(OpCodes.Ldloc, locDyn);
            il.Emit(OpCodes.Ldloc, locCur);
            il.Emit(OpCodes.Ldc_R8, 1.0);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Stfld, fNumber);

            il.Emit(OpCodes.Ldloc, locDyn);
            il.Emit(OpCodes.Ldc_I4_M1);
            il.Emit(OpCodes.Stfld, fHashCode!);
        }

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<object, double, bool>)dm.CreateDelegate(typeof(Func<object, double, bool>));
    }

    private static Action<object, string, double>? BuildSetTableFieldNumber(
        Type tableType,
        Type dynValType,
        MethodInfo? tableSetStr,
        MethodInfo? dynValNewNumber)
    {
        if (tableSetStr == null || dynValNewNumber == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_SetTableFieldNumber",
            typeof(void),
            new[] { typeof(object), typeof(string), typeof(double) },
            typeof(LuaCsFastPath),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblRet = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, tableType);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblRet);

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Call, dynValNewNumber);
        il.Emit(OpCodes.Callvirt, tableSetStr);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblRet);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ret);

        return (Action<object, string, double>)dm.CreateDelegate(typeof(Action<object, string, double>));
    }

    private static NextTableEntryDelegate? BuildNextTableEntry(TableNextKeyIlHelper? helper)
    {
        if (helper?.PairGetValue == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_NextTableEntry",
            typeof(bool),
            new[] { typeof(object), typeof(object).MakeByRefType(), typeof(object).MakeByRefType() },
            typeof(LuaCsFastPath),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locKeyIn = il.DeclareLocal(helper.DynValType);
        Label lblHaveKey = il.DefineLabel();
        Label lblFalse = il.DefineLabel();

        LocalBuilder locTable = helper.EmitLoadPlainTable(il, lblFalse);

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldind_Ref);
        il.Emit(OpCodes.Isinst, helper.DynValType);
        il.Emit(OpCodes.Stloc, locKeyIn);
        il.Emit(OpCodes.Ldloc, locKeyIn);
        il.Emit(OpCodes.Brtrue_S, lblHaveKey);

        il.Emit(OpCodes.Call, helper.GetDynValNil);
        il.Emit(OpCodes.Stloc, locKeyIn);

        il.MarkLabel(lblHaveKey);
        helper.EmitNextKeyAndUnpack(il, locTable, locKeyIn, lblNoPair: lblFalse, lblEmptyKey: lblFalse, out LocalBuilder locPair, out LocalBuilder locKeyOut);

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloc, locKeyOut);
        il.Emit(OpCodes.Stind_Ref);

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloca, locPair);
        il.Emit(OpCodes.Call, helper.PairGetValue);
        il.Emit(OpCodes.Stind_Ref);

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (NextTableEntryDelegate)dm.CreateDelegate(typeof(NextTableEntryDelegate));
    }

    private static Func<DateTime>? BuildGetOsClockTime0(Assembly moonSharpAsm)
    {
        Type? osTimeType = moonSharpAsm.GetType("MoonSharp.Interpreter.CoreLib.OsTimeModule", throwOnError: false);
        FieldInfo? fTime0 = osTimeType?.GetField("Time0", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (osTimeType == null || fTime0 == null || fTime0.FieldType != typeof(DateTime))
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_MS_GetOsClockTime0",
            typeof(DateTime),
            Type.EmptyTypes,
            osTimeType,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldsfld, fTime0);
        il.Emit(OpCodes.Ret);
        return (Func<DateTime>)dm.CreateDelegate(typeof(Func<DateTime>));
    }

    private static Func<object, int, int, bool>? BuildTryIncrementUpvalueCounterSkipMod(
        Type closureType,
        Type dynValType,
        MethodInfo getUpvalue,
        MethodInfo getType,
        FieldInfo? fReadOnly,
        FieldInfo? fNumber,
        FieldInfo? fHashCode,
        int dtNumber)
    {
        if (fReadOnly == null || fReadOnly.FieldType != typeof(bool) ||
            fNumber == null || fNumber.FieldType != typeof(double) ||
            fHashCode == null || fHashCode.FieldType != typeof(int))
        {
            return null;
        }

        var dmIncMod = new DynamicMethod(
            "BaroTurbo_TryIncrementUpvalueCounterSkipMod",
            typeof(bool),
            new[] { typeof(object), typeof(int), typeof(int) },
            typeof(LuaCsFastPath),
            skipVisibility: true);
        ILGenerator il = dmIncMod.GetILGenerator();
        LocalBuilder locClosure = il.DeclareLocal(closureType);
        LocalBuilder locDyn = il.DeclareLocal(dynValType);
        LocalBuilder locNext = il.DeclareLocal(typeof(double));
        LocalBuilder locNextLong = il.DeclareLocal(typeof(long));
        Label lblFalse = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ble, lblFalse);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, closureType);
        il.Emit(OpCodes.Stloc, locClosure);
        il.Emit(OpCodes.Ldloc, locClosure);
        il.Emit(OpCodes.Brfalse, lblFalse);

        il.Emit(OpCodes.Ldloc, locClosure);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, getUpvalue);
        il.Emit(OpCodes.Stloc, locDyn);
        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Brfalse, lblFalse);

        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Ldfld, fReadOnly);
        il.Emit(OpCodes.Brtrue, lblFalse);

        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Callvirt, getType);
        il.Emit(OpCodes.Ldc_I4, dtNumber);
        il.Emit(OpCodes.Bne_Un, lblFalse);

        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Ldfld, fNumber);
        il.Emit(OpCodes.Ldc_R8, 1.0);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, locNext);

        il.Emit(OpCodes.Ldloc, locNext);
        il.Emit(OpCodes.Ldc_R8, 0.0);
        il.Emit(OpCodes.Blt_Un, lblFalse);

        il.Emit(OpCodes.Ldloc, locNext);
        il.Emit(OpCodes.Ldc_R8, 9007199254740992.0);
        il.Emit(OpCodes.Bge_Un, lblFalse);

        il.Emit(OpCodes.Ldloc, locNext);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Stloc, locNextLong);

        il.Emit(OpCodes.Ldloc, locNextLong);
        il.Emit(OpCodes.Conv_R8);
        il.Emit(OpCodes.Ldloc, locNext);
        il.Emit(OpCodes.Bne_Un, lblFalse);

        il.Emit(OpCodes.Ldloc, locNextLong);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Rem);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Beq, lblFalse);

        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Ldloc, locNext);
        il.Emit(OpCodes.Stfld, fNumber);

        il.Emit(OpCodes.Ldloc, locDyn);
        il.Emit(OpCodes.Ldc_I4_M1);
        il.Emit(OpCodes.Stfld, fHashCode);

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblFalse);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        return (Func<object, int, int, bool>)dmIncMod.CreateDelegate(typeof(Func<object, int, int, bool>));
    }

    private static MoonSharpReaders? GetOrBuildMoonSharpReaders(Type scriptType, Type closureType)
    {
        MoonSharpReaders? cached = moonSharpReaders;
        if (cached != null && cached.Matches(scriptType, closureType))
        {
            return cached;
        }

        try
        {
            if (scriptType.IsValueType || closureType.IsValueType) { return null; }

            PropertyInfo? globalsProp = scriptType.GetProperty("Globals", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo? getGlobals = globalsProp?.GetGetMethod(true);
            Type? tableType = globalsProp?.PropertyType;
            if (getGlobals == null || tableType == null || tableType.IsValueType) { return null; }

            MethodInfo? rawGetStr = tableType.GetMethod("RawGet", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            PropertyInfo? metaTableProp = tableType.GetProperty("MetaTable", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo? getMetaTable = metaTableProp?.GetGetMethod(true);
            Type? dynValType = rawGetStr?.ReturnType;
            if (rawGetStr == null || metaTableProp == null || getMetaTable == null ||
                metaTableProp.PropertyType != tableType || dynValType == null || dynValType.IsValueType)
            {
                return null;
            }

            MethodInfo? getUpvalue = closureType.GetMethod("GetUpvalue", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
            PropertyInfo? dvTableProp = dynValType.GetProperty("Table", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo? getTable = dvTableProp?.GetGetMethod(true);
            PropertyInfo? typeProp = dynValType.GetProperty("Type", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo? getType = typeProp?.GetGetMethod(true);
            PropertyInfo? boolProp = dynValType.GetProperty("Boolean", BindingFlags.Instance | BindingFlags.Public);
            MethodInfo? getBoolean = boolProp?.GetGetMethod(true);

            if (getUpvalue == null || getUpvalue.ReturnType != dynValType ||
                dvTableProp == null || getTable == null || dvTableProp.PropertyType != tableType ||
                typeProp == null || getType == null || !typeProp.PropertyType.IsEnum ||
                boolProp == null || getBoolean == null || boolProp.PropertyType != typeof(bool))
            {
                return null;
            }

            Type dataTypeEnum = typeProp.PropertyType;
            Type enumUnderlying = Enum.GetUnderlyingType(dataTypeEnum);
            if (enumUnderlying != typeof(int) && enumUnderlying != typeof(byte) &&
                enumUnderlying != typeof(sbyte) && enumUnderlying != typeof(short) && enumUnderlying != typeof(ushort))
            {
                return null;
            }

            var typeCodes = new MoonSharpTypeCodes(
                Nil: Convert.ToInt32(Enum.Parse(dataTypeEnum, "Nil")),
                Void: Convert.ToInt32(Enum.Parse(dataTypeEnum, "Void")),
                Boolean: Convert.ToInt32(Enum.Parse(dataTypeEnum, "Boolean")),
                Number: Convert.ToInt32(Enum.Parse(dataTypeEnum, "Number")),
                UserData: Convert.ToInt32(Enum.Parse(dataTypeEnum, "UserData")));

            MethodInfo? getNumber = dynValType.GetProperty("Number", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            MethodInfo? getFunction = dynValType.GetProperty("Function", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            MethodInfo? getUserData = dynValType.GetProperty("UserData", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            MethodInfo? getDynValNil = dynValType.GetProperty("Nil", BindingFlags.Static | BindingFlags.Public)?.GetGetMethod(true);
            MethodInfo? dynValNewNumber = dynValType.GetMethod("NewNumber", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(double) }, null);
            MethodInfo? tableSetStr = tableType.GetMethod("Set", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string), dynValType }, null);
            MethodInfo? getTableLength = tableType.GetProperty("Length", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
            MethodInfo? tableNextKey = tableType.GetMethod("NextKey", BindingFlags.Instance | BindingFlags.Public, null, new[] { dynValType }, null);
            FieldInfo? fReadOnly = dynValType.GetField("m_ReadOnly", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo? fNumber = dynValType.GetField("m_Number", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo? fHashCode = dynValType.GetField("m_HashCode", BindingFlags.Instance | BindingFlags.NonPublic);

            Func<object, double>? fnGetNumber = getNumber != null && getNumber.ReturnType == typeof(double)
                ? BuildDoubleGetter("BaroTurbo_MS_GetNumber", dynValType, getNumber)
                : null;
            Func<object, int>? fnGetTableLen = getTableLength != null && getTableLength.ReturnType == typeof(int)
                ? BuildIntGetter("BaroTurbo_MS_GetTableLen", tableType, getTableLength, -1)
                : null;
            Func<object, object?>? fnGetFunction = getFunction != null && !getFunction.ReturnType.IsValueType
                ? BuildObjGetter("BaroTurbo_MS_GetFunction", dynValType, getFunction)
                : null;

            Func<object, object?>? fnGetUserDataObj = null;
            if (getUserData != null && !getUserData.ReturnType.IsValueType)
            {
                MethodInfo? getUdObj = getUserData.ReturnType.GetProperty("Object", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod(true);
                if (getUdObj != null && !getUdObj.ReturnType.IsValueType)
                {
                    fnGetUserDataObj = BuildUserDataObjectGetter(dynValType, getUserData, getUdObj);
                }
            }

            TableNextKeyIlHelper? nextKeyHelper = TableNextKeyIlHelper.TryCreate(
                dynValType, tableType, dataTypeEnum, getMetaTable, getType, tableNextKey, getDynValNil, typeCodes);

            var built = new MoonSharpReaders(scriptType, closureType, typeCodes)
            {
                GetGlobals = BuildObjGetter("BaroTurbo_MS_GetGlobals", scriptType, getGlobals),
                GetUpvalue = BuildObjArgCall<int>("BaroTurbo_MS_GetUpvalue", closureType, getUpvalue, sentinelOnMismatch: true),
                GetTypeCode = BuildIntGetter("BaroTurbo_MS_GetType", dynValType, getType, -1),
                GetBoolean = BuildBoolGetter("BaroTurbo_MS_GetBool", dynValType, getBoolean),
                GetTable = BuildObjGetter("BaroTurbo_MS_GetTable", dynValType, getTable),
                GetMetaTable = BuildObjGetter("BaroTurbo_MS_GetMetaTable", tableType, getMetaTable, sentinelOnMismatch: true),
                RawGet = BuildObjArgCall<string>("BaroTurbo_MS_RawGet", tableType, rawGetStr),
                GetNumber = fnGetNumber,
                GetTableLen = fnGetTableLen,
                GetUserDataObject = fnGetUserDataObj,
                GetFunction = fnGetFunction,
                IsTableEmpty = BuildIsTableEmpty(nextKeyHelper),
                TryIncrementUpvalueCounterSkipMod = BuildTryIncrementUpvalueCounterSkipMod(closureType, dynValType, getUpvalue, getType, fReadOnly, fNumber, fHashCode, typeCodes.Number),
                CanDecrementDynValueIfAbove = BuildDynValueDecrementHelper(dynValType, getType, fReadOnly, fNumber, fHashCode: null, typeCodes.Number, mutate: false),
                TryDecrementDynValueIfAbove = BuildDynValueDecrementHelper(dynValType, getType, fReadOnly, fNumber, fHashCode, typeCodes.Number, mutate: true),
                SetTableFieldNumber = BuildSetTableFieldNumber(tableType, dynValType, tableSetStr, dynValNewNumber),
                NextTableEntry = BuildNextTableEntry(nextKeyHelper),
                GetOsClockTime0 = BuildGetOsClockTime0(scriptType.Assembly),
            };
            moonSharpReaders = built;
            return built;
        }
        catch
        {
            return null;
        }
    }

#if CLIENT
    private static bool IsVerifiedLimbHotkeysClosure(object closure)
    {
        try
        {
            if (!TryGetClosureUpvalueIndex(closure, "isHealthInterfaceFocused", out _) ||
                !TryGetClosureUpvalueIndex(closure, "activeHotkeys", out _))
            {
                return false;
            }

            string? sourceName = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(sourceName)) { return false; }

            bool matchesSource =
                sourceName.Contains("3290017634", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("Limb Hotkeys", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("limb_hotkeys", StringComparison.OrdinalIgnoreCase) ||
                sourceName.EndsWith("main.lua", StringComparison.OrdinalIgnoreCase);
            return matchesSource && ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::LimbHotkeys.Patch", closure);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsVerifiedUnconsciousHealthbarsClosure(object closure)
    {
        try
        {
            if (!TryGetClosureUpvalueIndex(closure, "clamp", out _) ||
                !TryGetClosureUpvalueIndex(closure, "color", out _))
            {
                return false;
            }

            string? sourceName = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(sourceName)) { return false; }

            bool matchesSource =
                sourceName.Contains("3189828754", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("Unconscious", StringComparison.OrdinalIgnoreCase);
            return matchesSource && ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::UnconsciousHealthbars.DrawFront", closure);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUcClientSource(string? sourceName)
    {
        if (string.IsNullOrEmpty(sourceName)) { return false; }
        return sourceName.Contains("3810833207", StringComparison.OrdinalIgnoreCase) ||
            sourceName.Contains("Unforeseen", StringComparison.OrdinalIgnoreCase) ||
            sourceName.EndsWith("client.lua", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasSameLuaSource(object expectedSourceObj, object closure) =>
        ThirdPartyModFingerprintGuard.TryGetLuaSourceCode(closure, out _, out _, out object? srcObj) &&
        ReferenceEquals(srcObj, expectedSourceObj);

    private static Func<bool>? TryBuildUcSoundUpdateGuard(object closure)
    {
        try
        {
            if (!ThirdPartyModFingerprintGuard.TryGetLuaSourceCode(closure, out string? srcName, out _, out object? srcObj) ||
                srcObj == null ||
                !IsUcClientSource(srcName))
            {
                return null;
            }
            if (!TryGetClosureUpvalueIndex(closure, "enforceMute", out int idxEnforce)) { return null; }

            object? enforceDv = TryGetClosureUpvalueDynValue(closure, idxEnforce);
            object? enforceClosure = enforceDv?.GetType().GetProperty("Function", BindingFlags.Instance | BindingFlags.Public)?.GetValue(enforceDv);
            if (enforceClosure == null || enforceClosure.GetType().FullName != "MoonSharp.Interpreter.Closure") { return null; }
            if (!HasSameLuaSource(srcObj, enforceClosure)) { return null; }

            if (!TryGetClosureUpvalueIndex(enforceClosure, "audioMuted", out int idxAudioMuted) ||
                !TryGetClosureUpvalueIndex(enforceClosure, "alyxBoostChannel", out int idxAlyxBoostChannel) ||
                !TryGetClosureUpvalueIndex(enforceClosure, "applyCategoryPolicy", out _))
            {
                return null;
            }

            object? script = enforceClosure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(enforceClosure);
            if (script == null || TryGetGlobalTable(script, "UC") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::UC.SoundUpdate", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), enforceClosure.GetType());
            if (readers == null) { return null; }

            var weakEnforce = new WeakReference<object>(enforceClosure);
            var weakScript = new WeakReference<object>(script);

            return () =>
                weakEnforce.TryGetTarget(out object? ec) &&
                weakScript.TryGetTarget(out object? s) &&
                readers.IsUpvalueFalsy(ec, idxAudioMuted) &&
                readers.IsUpvalueNil(ec, idxAlyxBoostChannel) &&
                readers.IsGlobalSubTableFieldFalsy(s, "UC", "MusicDucked");
        }
        catch
        {
            return null;
        }
    }

    private static Func<bool>? TryBuildUcCamGuard(object closure, bool isPrefix)
    {
        try
        {
            if (!IsUcClientSource(TryGetClosureSourceName(closure))) { return null; }
            if (!TryGetClosureUpvalueIndex(closure, "camMode", out int idxCamMode)) { return null; }
            if (!isPrefix && !TryGetClosureUpvalueIndex(closure, "placeCamera", out _)) { return null; }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "UC") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::UC.CamGuard", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return () => weakClosure.TryGetTarget(out object? c) && readers.IsUpvalueNil(c, idxCamMode);
        }
        catch
        {
            return null;
        }
    }

    private static Func<bool>? TryBuildMidiModControlLocalPlayerGuard(object closure)
    {
        try
        {
            string? sourceName = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(sourceName)) { return null; }
            bool matchesSource =
                sourceName.Contains("3692939185", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("midi", StringComparison.OrdinalIgnoreCase) ||
                sourceName.EndsWith("player.lua", StringComparison.OrdinalIgnoreCase);
            if (!matchesSource) { return null; }

            if (!TryGetClosureUpvalueIndex(closure, "Player", out int idxPlayer) ||
                !TryGetClosureUpvalueIndex(closure, "forceAim", out _))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }

            object? playerDv = TryGetClosureUpvalueDynValue(closure, idxPlayer);
            object? playerTbl = playerDv?.GetType().GetProperty("Table", BindingFlags.Instance | BindingFlags.Public)?.GetValue(playerDv);
            if (playerTbl == null) { return null; }
            MethodInfo? rawGet = playerTbl.GetType().GetMethod("RawGet", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            if (rawGet?.Invoke(playerTbl, new object[] { "playing" }) == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.ControlLocalPlayer", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return () =>
                weakClosure.TryGetTarget(out object? c) &&
                readers.IsUpvalueTableFieldFalsy(c, idxPlayer, "playing") &&
                readers.IsUpvalueTableFieldFalsy(c, idxPlayer, "jamLeaderID");
        }
        catch
        {
            return null;
        }
    }

    private static Func<bool>? TryBuildMidiModGuiGuard(object closure)
    {
        try
        {
            string? sourceName = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(sourceName)) { return null; }
            bool matchesSource =
                sourceName.Contains("3692939185", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("midi", StringComparison.OrdinalIgnoreCase) ||
                sourceName.EndsWith("gui.lua", StringComparison.OrdinalIgnoreCase);
            if (!matchesSource) { return null; }

            if (!TryGetClosureUpvalueIndex(closure, "frame", out int idxFrame) ||
                !TryGetClosureUpvalueIndex(closure, "MGUI", out int idxMgui))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "MidiMod") == null) { return null; }

            object? mguiDv = TryGetClosureUpvalueDynValue(closure, idxMgui);
            object? mguiTbl = mguiDv?.GetType().GetProperty("Table", BindingFlags.Instance | BindingFlags.Public)?.GetValue(mguiDv);
            if (mguiTbl == null) { return null; }
            MethodInfo? rawGet = mguiTbl.GetType().GetMethod("RawGet", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            if (rawGet?.Invoke(mguiTbl, new object[] { "isOpen" }) == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::MidiMod.GuiPatch", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return () =>
                weakClosure.TryGetTarget(out object? c) &&
                (readers.IsUpvalueFalsy(c, idxFrame) || readers.IsUpvalueTableFieldFalsy(c, idxMgui, "isOpen"));
        }
        catch
        {
            return null;
        }
    }

    private static bool IsVerifiedGunnerOverlayClosure(object closure)
    {
        try
        {
            if (!TryGetClosureUpvalueIndex(closure, "normalizeRotation", out _) ||
                !TryGetClosureUpvalueIndex(closure, "textBlock", out _) ||
                !TryGetClosureUpvalueIndex(closure, "frame", out _))
            {
                return false;
            }

            string? sourceName = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(sourceName)) { return false; }

            bool matchesSource =
                sourceName.Contains("3172965454", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("gunner_overlay", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("gunner", StringComparison.OrdinalIgnoreCase);
            return matchesSource && ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::GunnerOverlay.Patch", closure);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsVerifiedRealSonarSoundVolumeClosure(object closure, MethodBase targetMethod)
    {
        try
        {
            ParameterInfo[] ps = targetMethod.GetParameters();
            if (ps.Length != 8 || ps[0].ParameterType != typeof(Barotrauma.Sounds.Sound))
            {
                return false;
            }

            string? sourceName = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(sourceName)) { return false; }
            bool matchesSource =
                sourceName.Contains("2936760984", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("RealSonar", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("Real Sonar", StringComparison.OrdinalIgnoreCase) ||
                sourceName.EndsWith("soundvolume.lua", StringComparison.OrdinalIgnoreCase);
            if (!matchesSource) { return false; }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            return script != null &&
                TryGetGlobalTable(script, "RealSonar") != null &&
                ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::RealSonar.SoundVolume", closure);
        }
        catch
        {
            return false;
        }
    }

    // Verified in Enhanced Immersion (2968896556/Lua/EnhancedImmersion/Scripts/Hooks/client.lua:47-71):
    // PatchControlLocalPlayer is a no-op when paused/console open, or when not on a periscope and RMB is not held.
    private static Func<object?, bool>? TryBuildEnhancedImmersionControlLocalPlayerGuard(object closure)
    {
        try
        {
            string? src = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(src) ||
                (!src.Contains("2968896556", StringComparison.OrdinalIgnoreCase) &&
                 !src.Contains("EnhancedImmersion", StringComparison.OrdinalIgnoreCase) &&
                 !src.EndsWith("client.lua", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            if (!TryGetClosureUpvalueIndex(closure, "DebugConsole", out _) ||
                !TryGetClosureUpvalueIndex(closure, "lerp", out _))
            {
                return null;
            }
            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null || TryGetGlobalTable(script, "EI") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::EnhancedImmersion.ControlLocalPlayer", closure)) { return null; }
            return enhancedImmersionControlLocalPlayerGuard;
        }
        catch
        {
            return null;
        }
    }

    // Verified in Unzoom (3316135951/Lua/Autorun/init.lua:10-22):
    // Unzoom only clamps Game.GameScreen.Cam.globalZoomScale when globalZoomScale > ActualZoomScale.
    private static Func<object?, bool>? TryBuildUnzoomControlLocalPlayerGuard(object closure)
    {
        try
        {
            var getZoomScale = cameraGlobalZoomScaleRef;
            if (getZoomScale == null) { return null; }

            string? src = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(src) ||
                (!src.Contains("3316135951", StringComparison.OrdinalIgnoreCase) &&
                 !src.EndsWith("init.lua", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            if (!TryGetClosureUpvalueIndex(closure, "ActualZoomScale", out int idxActualZoom)) { return null; }
            MethodInfo? mCount = closure.GetType().GetMethod("GetUpvaluesCount", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (mCount?.Invoke(closure, null) is not int upvalCount || upvalCount > 3) { return null; }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::Unzoom.ControlLocalPlayer", closure)) { return null; }
            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasNumberReader) { return null; }

            var weakClosure = new WeakReference<object>(closure);
            return _ =>
                weakClosure.TryGetTarget(out object? c) &&
                GameMain.GameScreen?.Cam is Camera cam &&
                readers.IsUpvalueNumberGreaterOrEqual(c, idxActualZoom, getZoomScale(cam));
        }
        catch
        {
            return null;
        }
    }

    // Verified in Zoom Key (LocalMods/Zoom Key/Lua/ForcedAutorun/zoomkey.lua:67-127):
    // No-op when gzsDefault is initialized, gzsUpd and zoomOn are falsy, and zHeld is falsy with zKey not held.
    private static Func<object?, bool>? TryBuildZoomKeyControlLocalPlayerGuard(object closure)
    {
        try
        {
            string? src = TryGetClosureSourceName(closure);
            if (string.IsNullOrEmpty(src) || !src.Contains("zoomkey.lua", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null) { return null; }
            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null || !readers.HasUserDataReader) { return null; }
            if (readers.GetGlobalUserDataObject(script, "zKey") is not Keys) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::ZoomKey.ControlLocalPlayer", closure)) { return null; }

            var weakScript = new WeakReference<object>(script);
            return _ =>
            {
                if (!weakScript.TryGetTarget(out object? s)) { return false; }
                if (!readers.IsGlobalFalsy(s, "gzsUpd") ||
                    !readers.IsGlobalTruthy(s, "gzsDefault") ||
                    !readers.IsGlobalFalsy(s, "zoomOn"))
                {
                    return false;
                }
                if (Character.DisableControls || Character.Controlled == null)
                {
                    return true;
                }
                if (!readers.IsGlobalFalsy(s, "zHeld")) { return false; }
                return readers.GetGlobalUserDataObject(s, "zKey") is Keys zKey && !PlayerInput.KeyDown(zKey);
            };
        }
        catch
        {
            return null;
        }
    }

    private static void SyncCompatHookGuards(object patcher)
    {
        compatControlLocalPlayerGuard = null;
        if (!ThirdPartyModFingerprintGuard.Enabled) { return; }
        Func<object, int>? getSetCount = compatHookSetCountDelegate;
        if (luaPatcherCompatPostfixField == null || getSetCount == null) { return; }

        try
        {
            if (luaPatcherCompatPostfixField.GetValue(patcher) is not IDictionary postDict || postDict.Count == 0)
            {
                return;
            }

            MethodInfo? mControl = typeof(Character).GetMethod(
                nameof(Character.ControlLocalPlayer),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (mControl == null) { return; }

            long key = mControl.MethodHandle.GetFunctionPointer().ToInt64();
            if (!postDict.Contains(key)) { return; }
            object? setObj = postDict[key];
            if (setObj is not IEnumerable setEnum) { return; }
            int totalCount = getSetCount(setObj);
            if (totalCount <= 0) { return; }

            List<Func<object?, bool>>? guards = null;
            FieldInfo? item2Field = null;
            int verifiedCount = 0;

            foreach (object? tupleObj in setEnum)
            {
                if (tupleObj == null) { return; }
                item2Field ??= tupleObj.GetType().GetField("Item2", BindingFlags.Instance | BindingFlags.Public);
                Delegate? del = item2Field?.GetValue(tupleObj) as Delegate;
                object? closure = TryExtractMoonSharpClosure(del);
                if (closure == null) { return; }

                Func<object?, bool>? guard =
                    TryBuildEnhancedImmersionControlLocalPlayerGuard(closure) ??
                    TryBuildUnzoomControlLocalPlayerGuard(closure) ??
                    TryBuildZoomKeyControlLocalPlayerGuard(closure);
                if (guard == null) { return; }

                verifiedCount++;
                AddDistinctRef(ref guards, guard, totalCount);
            }

            if (verifiedCount != totalCount || guards == null || guards.Count == 0) { return; }

            Func<object?, bool> combined = CombineAnd(guards)!;

            compatControlLocalPlayerGuard = new CompatFastGuardEntry(mControl, setObj, getSetCount, verifiedCount, combined);
        }
        catch
        {
            compatControlLocalPlayerGuard = null;
        }
    }
#endif

    private static Func<bool>? TryBuildUcFastSkipGuard(object closure)
    {
        try
        {
            if (!ThirdPartyModFingerprintGuard.TryGetLuaSourceCode(closure, out string? sourceName, out _, out object? sourceCodeObj) ||
                string.IsNullOrEmpty(sourceName))
            {
                return null;
            }

            object? script = closure.GetType().GetProperty("OwnerScript", BindingFlags.Instance | BindingFlags.Public)?.GetValue(closure);
            if (script == null) { return null; }

            if (sourceCodeObj != null &&
                cachedUcFastSkipGuard != null &&
                cachedUcScriptRef != null &&
                cachedUcScriptRef.TryGetTarget(out object? prevScript) &&
                ReferenceEquals(prevScript, script) &&
                cachedUcSourceRef != null &&
                cachedUcSourceRef.TryGetTarget(out object? prevSource) &&
                ReferenceEquals(prevSource, sourceCodeObj))
            {
                return cachedUcFastSkipGuard;
            }

            bool matchesSource =
                sourceName.Contains("3810833207", StringComparison.OrdinalIgnoreCase) ||
                sourceName.Contains("Unforeseen", StringComparison.OrdinalIgnoreCase) ||
                sourceName.EndsWith("shared.lua", StringComparison.OrdinalIgnoreCase);
            if (!matchesSource) { return null; }

            if (TryGetGlobalTable(script, "UC") == null) { return null; }
            if (!ThirdPartyModFingerprintGuard.VerifyLuaClosures("Lua::UC.FrozenPatch", closure)) { return null; }

            MoonSharpReaders? readers = GetOrBuildMoonSharpReaders(script.GetType(), closure.GetType());
            if (readers == null) { return null; }

            var weakScript = new WeakReference<object>(script);
            Func<bool> guard = () => weakScript.TryGetTarget(out object? s) && readers.IsGlobalSubTableFieldFalsy(s, "UC", "Frozen");
            cachedUcScriptRef = weakScript;
            cachedUcSourceRef = sourceCodeObj != null ? new WeakReference<object>(sourceCodeObj) : null;
            cachedUcFastSkipGuard = guard;
            return guard;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryResolveSingleCallbackGuard(
        MethodBase? targetMethod,
        string? entryId,
        object closure,
        bool isPrefix,
        out Func<bool>? globalGuard,
        out Func<object?, bool>? instanceGuard,
        out Func<object?, bool>? arg0Guard)
    {
        globalGuard = null;
        instanceGuard = null;
        arg0Guard = null;

#if CLIENT
        if (isPrefix)
        {
            if (targetMethod?.DeclaringType == typeof(SoundPlayer) &&
                targetMethod.Name == nameof(SoundPlayer.PlaySound) &&
                IsVerifiedRealSonarSoundVolumeClosure(closure, targetMethod))
            {
                arg0Guard = realSonarSoundVolumeFastSkipGuard;
                return true;
            }
            if (targetMethod?.DeclaringType == typeof(PlayerInput) && IsVerifiedLimbHotkeysClosure(closure))
            {
                globalGuard = limbHotkeysFastSkipGuard;
                return true;
            }
            if (targetMethod?.DeclaringType == typeof(Camera) &&
                targetMethod.Name == nameof(Camera.MoveCamera) &&
                !string.IsNullOrEmpty(entryId) &&
                entryId.StartsWith("uc.camblock", StringComparison.OrdinalIgnoreCase))
            {
                globalGuard = TryBuildUcCamGuard(closure, isPrefix: true);
                return globalGuard != null;
            }
            if (targetMethod?.DeclaringType == typeof(GameScreen) &&
                targetMethod.Name == nameof(GameScreen.AddToGUIUpdateList))
            {
                if (IsVerifiedGunnerOverlayClosure(closure))
                {
                    globalGuard = gunnerOverlayFastSkipGuard;
                    return true;
                }
                globalGuard = TryBuildMidiModGuiGuard(closure);
                if (globalGuard != null) { return true; }
            }
        }
        else
        {
            if (targetMethod?.DeclaringType == typeof(Character) &&
                targetMethod.Name == nameof(Character.DrawFront) &&
                IsVerifiedUnconsciousHealthbarsClosure(closure))
            {
                instanceGuard = unconsciousHealthbarsFastSkipGuard;
                return true;
            }
            if (targetMethod?.DeclaringType == typeof(Barotrauma.Sounds.SoundManager) &&
                targetMethod.Name == nameof(Barotrauma.Sounds.SoundManager.Update) &&
                string.Equals(entryId, "uc.soundupdate", StringComparison.OrdinalIgnoreCase))
            {
                globalGuard = TryBuildUcSoundUpdateGuard(closure);
                return globalGuard != null;
            }
            if (targetMethod?.DeclaringType == typeof(Camera) &&
                targetMethod.Name == nameof(Camera.MoveCamera) &&
                !string.IsNullOrEmpty(entryId) &&
                entryId.StartsWith("uc.camfix", StringComparison.OrdinalIgnoreCase))
            {
                globalGuard = TryBuildUcCamGuard(closure, isPrefix: false);
                return globalGuard != null;
            }
            if (targetMethod?.DeclaringType == typeof(Character) &&
                targetMethod.Name == nameof(Character.ControlLocalPlayer))
            {
                globalGuard = TryBuildMidiModControlLocalPlayerGuard(closure);
                if (globalGuard != null) { return true; }
            }
        }
#endif

        if (isPrefix && !string.IsNullOrEmpty(entryId) && ucFrozenOnlyPatchIds.Contains(entryId))
        {
            globalGuard = TryBuildUcFastSkipGuard(closure);
            return globalGuard != null;
        }

        return false;
    }

    private static void AddDistinctRef<T>(ref List<T>? list, T item, int cap) where T : class
    {
        list ??= new List<T>(cap);
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], item)) { return; }
        }
        list.Add(item);
    }

    private static Func<bool>? CombineAnd(List<Func<bool>>? guards)
    {
        if (guards == null || guards.Count == 0) { return null; }
        if (guards.Count == 1) { return guards[0]; }
        if (guards.Count == 2)
        {
            Func<bool> g0 = guards[0];
            Func<bool> g1 = guards[1];
            return () => g0() && g1();
        }
        Func<bool>[] arr = guards.ToArray();
        return () =>
        {
            for (int i = 0; i < arr.Length; i++)
            {
                if (!arr[i]()) { return false; }
            }
            return true;
        };
    }

    private static Func<object?, bool>? CombineAnd(List<Func<object?, bool>>? guards)
    {
        if (guards == null || guards.Count == 0) { return null; }
        if (guards.Count == 1) { return guards[0]; }
        if (guards.Count == 2)
        {
            Func<object?, bool> g0 = guards[0];
            Func<object?, bool> g1 = guards[1];
            return arg => g0(arg) && g1(arg);
        }
        Func<object?, bool>[] arr = guards.ToArray();
        return arg =>
        {
            for (int i = 0; i < arr.Length; i++)
            {
                if (!arr[i](arg)) { return false; }
            }
            return true;
        };
    }

    private static FastGuardEntry? ResolveFastGuardForSide(MethodBase? targetMethod, ICollection callbacks, bool isPrefix)
    {
        if (!ThirdPartyModFingerprintGuard.Enabled) { return null; }
        int totalCount = callbacks.Count;
        if (totalCount <= 0) { return null; }
        if (callbacks is not IDictionary dict) { return null; }
        if (luaCsPatchIdentifierProp == null || luaCsPatchFuncProp == null) { return null; }

        List<Func<bool>>? globalGuards = null;
        List<Func<object?, bool>>? instanceGuards = null;
        List<Func<object?, bool>>? arg0Guards = null;
        int verifiedCount = 0;

        foreach (DictionaryEntry de in dict)
        {
            string? identifier = de.Key as string;
            object? patchEntry = de.Value;
            if (patchEntry == null) { return null; }

            string? entryId = luaCsPatchIdentifierProp.GetValue(patchEntry) as string ?? identifier;
            Delegate? patchDelegate = luaCsPatchFuncProp.GetValue(patchEntry) as Delegate;
            object? closure = TryExtractMoonSharpClosure(patchDelegate);
            if (closure == null) { return null; }

            if (!TryResolveSingleCallbackGuard(
                    targetMethod,
                    entryId,
                    closure,
                    isPrefix,
                    out Func<bool>? gGuard,
                    out Func<object?, bool>? iGuard,
                    out Func<object?, bool>? a0Guard))
            {
                return null;
            }

            verifiedCount++;
            if (gGuard != null) { AddDistinctRef(ref globalGuards, gGuard, totalCount); }
            if (iGuard != null) { AddDistinctRef(ref instanceGuards, iGuard, totalCount); }
            if (a0Guard != null) { AddDistinctRef(ref arg0Guards, a0Guard, totalCount); }
        }

        if (verifiedCount != totalCount) { return null; }

        Func<bool>? combinedGlobal = CombineAnd(globalGuards);
        Func<object?, bool>? combinedArg0 = CombineAnd(arg0Guards);
        Func<object?, bool>? combinedInstance = CombineAnd(instanceGuards);

        if (combinedInstance == null)
        {
            return (combinedGlobal != null || combinedArg0 != null)
                ? new FastGuardEntry(verifiedCount, combinedGlobal, null, combinedArg0)
                : null;
        }

        if (combinedGlobal != null)
        {
            Func<bool> g = combinedGlobal;
            Func<object?, bool> ig = combinedInstance;
            combinedInstance = inst => g() && ig(inst);
        }

        return new FastGuardEntry(verifiedCount, null, combinedInstance, combinedArg0);
    }

    private static void SyncLuaPatcherEmptySides(bool force)
    {
        if (luaPatcherServiceType == null ||
            luaPatcherInstanceField == null ||
            luaPatcherRegisteredPatchesField == null ||
            patchedMethodPrefixMethodProp == null ||
            patchedMethodPostfixMethodProp == null ||
            patchedMethodPrefixesProp == null ||
            patchedMethodPostfixesProp == null)
        {
            return;
        }

        Harmony? harmony = boundHarmony;
        if (harmony == null) { return; }

        lock (luaPatcherSyncLock)
        {
            object? patcher;
            try
            {
                patcher = luaPatcherInstanceField.GetValue(null);
            }
            catch
            {
                return;
            }

            if (patcher == null)
            {
                if (lastLuaPatcherInstance != null)
                {
                    ClearPatcherState(unpatchFromHarmony: true);
                }
                luaPatcherDirty = false;
                return;
            }

            bool instanceChanged = !ReferenceEquals(patcher, lastLuaPatcherInstance);
            if (instanceChanged && lastLuaPatcherInstance != null)
            {
                ClearPatcherState(unpatchFromHarmony: true);
            }

            if (!force && !luaPatcherDirty && !instanceChanged && (refreshTickCounter & 63) != 0)
            {
                return;
            }

            lastLuaPatcherInstance = patcher;
            luaPatcherDirty = false;

            IDictionary? regDict;
            try
            {
                regDict = luaPatcherRegisteredPatchesField.GetValue(patcher) as IDictionary;
            }
            catch
            {
                return;
            }

            if (regDict == null) { return; }
            if (regDict.Count == 0)
            {
                if (patchedLuaMethods.Count > 0)
                {
                    ClearPatcherState(unpatchFromHarmony: true);
                    lastLuaPatcherInstance = patcher;
                }
#if CLIENT
                SyncCompatHookGuards(patcher);
                activeFastGuardCount = compatControlLocalPlayerGuard != null ? 1 : 0;
#endif
                return;
            }

            var transpiler = new HarmonyMethod(typeof(LuaCsFastPath), nameof(Transpile_SkipEmptyLuaPatchSide));
            foreach (DictionaryEntry entry in regDict)
            {
                object? pm = entry.Value;
                if (pm == null) { continue; }

                MethodBase? targetMethod = TryResolveTargetMethodFromKey(entry.Key);
                MethodInfo? hPrefix = patchedMethodPrefixMethodProp.GetValue(pm) as MethodInfo;
                MethodInfo? hPostfix = patchedMethodPostfixMethodProp.GetValue(pm) as MethodInfo;
                ICollection? prefixes = patchedMethodPrefixesProp.GetValue(pm) as ICollection;
                ICollection? postfixes = patchedMethodPostfixesProp.GetValue(pm) as ICollection;

                if (hPrefix != null && prefixes != null)
                {
                    FastGuardEntry? guard = ResolveFastGuardForSide(targetMethod, prefixes, isPrefix: true);
                    EnsureEmptySideTranspiler(harmony, transpiler, hPrefix, prefixes, guard, isPrefix: true);
                }
                if (hPostfix != null && postfixes != null)
                {
                    FastGuardEntry? guard = ResolveFastGuardForSide(targetMethod, postfixes, isPrefix: false);
                    EnsureEmptySideTranspiler(harmony, transpiler, hPostfix, postfixes, guard, isPrefix: false);
                }
            }

            int guardCount = 0;
            LuaPatchSlot[] slotsSnapshot = luaPatchSlots;
            int slotLimit = Math.Min(luaPatchSlotCount, slotsSnapshot.Length);
            for (int i = 0; i < slotLimit; i++)
            {
                if (slotsSnapshot[i].Guard != null) { guardCount++; }
            }
#if CLIENT
            SyncCompatHookGuards(patcher);
            if (compatControlLocalPlayerGuard != null) { guardCount++; }
#endif
            activeFastGuardCount = guardCount;
        }
    }

    private static void EnsureEmptySideTranspiler(
        Harmony harmony,
        HarmonyMethod transpiler,
        MethodInfo dynMethod,
        ICollection callbacks,
        FastGuardEntry? guardEntry,
        bool isPrefix)
    {
        if (patchedLuaMethods.Contains(dynMethod))
        {
            if (luaPatchMethodSlots.TryGetValue(dynMethod.MethodHandle, out var existing))
            {
                LuaPatchSlot[] cur = luaPatchSlots;
                if ((uint)existing.SlotId < (uint)cur.Length)
                {
                    cur[existing.SlotId].Callbacks = callbacks;
                    cur[existing.SlotId].Guard = guardEntry;
                }
            }
            return;
        }

        int slotId = luaPatchSlotCount++;
        LuaPatchSlot[] slots = luaPatchSlots;
        if (slotId >= slots.Length)
        {
            int newLen = Math.Max(32, slots.Length * 2);
            var nextSlots = new LuaPatchSlot[newLen];
            if (slots.Length > 0) { Array.Copy(slots, nextSlots, slots.Length); }
            nextSlots[slotId] = new LuaPatchSlot { Callbacks = callbacks, Guard = guardEntry };
            luaPatchSlots = nextSlots;
        }
        else
        {
            slots[slotId].Guard = guardEntry;
            slots[slotId].Callbacks = callbacks;
        }

        luaPatchMethodSlots[dynMethod.MethodHandle] = (slotId, isPrefix);
        try
        {
            harmony.Patch(dynMethod, transpiler: transpiler);
            patchedLuaMethods.Add(dynMethod);
            wrappedLuaPatchSides = patchedLuaMethods.Count;
        }
        catch
        {
            luaPatchMethodSlots.Remove(dynMethod.MethodHandle);
            LuaPatchSlot[] cur = luaPatchSlots;
            if ((uint)slotId < (uint)cur.Length)
            {
                cur[slotId] = default;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetActiveGuardSlot(
        int slotId,
        out bool skipEmpty,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out FastGuardEntry? entry)
    {
        skipEmpty = false;
        entry = null;
        if (!Enabled || !RoundActive) { return false; }
        LuaPatchSlot[] slots = luaPatchSlots;
        if ((uint)slotId >= (uint)slots.Length) { return false; }

        ICollection? col = slots[slotId].Callbacks;
        if (col == null) { return false; }

        int count = col.Count;
        if (count == 0)
        {
            SkippedEmptyLuaPatchSides++;
            skipEmpty = true;
            return false;
        }

        FastGuardEntry? candidate = slots[slotId].Guard;
        if (candidate == null || count != candidate.ExpectedCount) { return false; }
        entry = candidate;
        return true;
    }

    public static bool ShouldSkipEmptyLuaPatchSide(int slotId)
    {
        if (!TryGetActiveGuardSlot(slotId, out bool skipEmpty, out FastGuardEntry? entry)) { return skipEmpty; }
        if (entry.InstanceGuard == null && entry.Arg0Guard == null &&
            entry.GlobalGuard != null && entry.GlobalGuard())
        {
            SkippedFastGuardLuaPatches++;
            return true;
        }
        return false;
    }

    public static bool ShouldSkipEmptyLuaPatchSideWithInstance(int slotId, object? instance)
    {
        if (!TryGetActiveGuardSlot(slotId, out bool skipEmpty, out FastGuardEntry? entry)) { return skipEmpty; }
        if (entry.Arg0Guard == null)
        {
            bool skip = entry.InstanceGuard != null
                ? entry.InstanceGuard(instance)
                : (entry.GlobalGuard != null && entry.GlobalGuard());
            if (skip)
            {
                SkippedFastGuardLuaPatches++;
                return true;
            }
        }
        return false;
    }

    public static bool ShouldSkipEmptyLuaPatchSideWithArgs(int slotId, object? instance, object? arg0)
    {
        if (!TryGetActiveGuardSlot(slotId, out bool skipEmpty, out FastGuardEntry? entry)) { return skipEmpty; }
        if (entry.GlobalGuard != null && !entry.GlobalGuard()) { return false; }
        if (entry.InstanceGuard != null && !entry.InstanceGuard(instance)) { return false; }
        if (entry.Arg0Guard != null && !entry.Arg0Guard(arg0)) { return false; }
        if (entry.GlobalGuard != null || entry.InstanceGuard != null || entry.Arg0Guard != null)
        {
            SkippedFastGuardLuaPatches++;
            return true;
        }
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpile_SkipEmptyLuaPatchSide(
        IEnumerable<CodeInstruction> instructions,
        ILGenerator il,
        MethodBase original)
    {
        int slotId;
        bool isPrefix;
        lock (luaPatcherSyncLock)
        {
            if (!luaPatchMethodSlots.TryGetValue(original.MethodHandle, out var info))
            {
                return instructions;
            }
            slotId = info.SlotId;
            isPrefix = info.IsPrefix;
        }

        var list = new List<CodeInstruction>(instructions);
        if (list.Count == 0) { return list; }

        ParameterInfo[] ps = original.GetParameters();
        bool hasInstanceParam =
            ps.Length >= 2 &&
            ps[0].ParameterType == typeof(MethodBase) &&
            ps[1].ParameterType == typeof(object) &&
            string.Equals(ps[1].Name, "__instance", StringComparison.Ordinal);

        int firstArgIdx = -1;
        bool firstArgIsByRef = false;
        if (hasInstanceParam)
        {
            int candIdx = ps.Length >= 3 && string.Equals(ps[2].Name, "__result", StringComparison.Ordinal) ? 3 : 2;
            if (ps.Length > candIdx)
            {
                Type pt = ps[candIdx].ParameterType;
                if (pt.IsByRef)
                {
                    Type? elem = pt.GetElementType();
                    if (elem != null && !elem.IsValueType)
                    {
                        firstArgIdx = candIdx;
                        firstArgIsByRef = true;
                    }
                }
                else if (!pt.IsValueType)
                {
                    firstArgIdx = candIdx;
                    firstArgIsByRef = false;
                }
            }
        }

        MethodInfo? mCheck = firstArgIdx >= 0
            ? AccessTools.Method(typeof(LuaCsFastPath), nameof(ShouldSkipEmptyLuaPatchSideWithArgs), new[] { typeof(int), typeof(object), typeof(object) })
            : hasInstanceParam
                ? AccessTools.Method(typeof(LuaCsFastPath), nameof(ShouldSkipEmptyLuaPatchSideWithInstance), new[] { typeof(int), typeof(object) })
                : AccessTools.Method(typeof(LuaCsFastPath), nameof(ShouldSkipEmptyLuaPatchSide), new[] { typeof(int) });
        if (mCheck == null) { return list; }

        Label origStart = il.DefineLabel();
        list[0].labels.Add(origStart);

        var injected = new List<CodeInstruction>(8)
        {
            new CodeInstruction(OpCodes.Ldc_I4, slotId)
        };
        if (hasInstanceParam)
        {
            injected.Add(new CodeInstruction(OpCodes.Ldarg_1));
        }
        if (firstArgIdx >= 0)
        {
            injected.Add(new CodeInstruction(OpCodes.Ldarg_S, (byte)firstArgIdx));
            if (firstArgIsByRef)
            {
                injected.Add(new CodeInstruction(OpCodes.Ldind_Ref));
            }
        }
        injected.Add(new CodeInstruction(OpCodes.Call, mCheck));
        injected.Add(new CodeInstruction(OpCodes.Brfalse, origStart));
        if (isPrefix)
        {
            injected.Add(new CodeInstruction(OpCodes.Ldc_I4_1));
        }
        injected.Add(new CodeInstruction(OpCodes.Ret));

        list.InsertRange(0, injected);
        return list;
    }

    // --- Reflection helpers ---

    private static Type? FindLiveHarmonyEventPatchesType(out int luaCsAsmCount)
    {
        luaCsAsmCount = 0;
        Type? nonNullSvcCandidate = null;

        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? t = asm.GetType("Barotrauma.LuaCs.HarmonyEventPatchesService", throwOnError: false);
            if (t == null) { continue; }
            luaCsAsmCount++;
            FieldInfo? f = t.GetField("_eventService", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (f?.GetValue(null) != null)
            {
                nonNullSvcCandidate = t;
            }
        }

        // Primary: ask Harmony itself which exact DeclaringType currently owns the active live patch
        // on Connection.SendSignal, Affliction.Update, or StatusEffect.Apply.
        // This guarantees we bind to the LIVE PluginLoadContext even if an older leaked LuaCs assembly
        // still sits earlier in AppDomain.CurrentDomain.GetAssemblies().
        MethodBase?[] probes =
        {
            AccessTools.Method(typeof(Connection), nameof(Connection.SendSignal), new[] { typeof(Signal) }),
            AccessTools.Method(typeof(Affliction), nameof(Affliction.Update), new[] { typeof(CharacterHealth), typeof(Limb), typeof(float) }),
            AccessTools.Method(typeof(StatusEffect), nameof(StatusEffect.Apply), new[] { typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) }),
        };

        foreach (MethodBase? target in probes)
        {
            if (target == null) { continue; }
            Patches? info = Harmony.GetPatchInfo(target);
            if (info == null) { continue; }

            foreach (Patch p in info.Postfixes)
            {
                Type? dt = p.PatchMethod?.DeclaringType;
                if (dt != null && dt.FullName == "Barotrauma.LuaCs.HarmonyEventPatchesService")
                {
                    return dt;
                }
            }
            foreach (Patch p in info.Prefixes)
            {
                Type? dt = p.PatchMethod?.DeclaringType;
                if (dt != null && dt.FullName == "Barotrauma.LuaCs.HarmonyEventPatchesService")
                {
                    return dt;
                }
            }
        }

        return nonNullSvcCandidate;
    }

    private static bool PatchMethod(Harmony harmony, Type type, string methodName, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null)
    {
        try
        {
            MethodInfo? method = type.GetMethod(methodName, BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null) { return false; }
            harmony.Patch(method, prefix: prefix, postfix: postfix);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void PatchAllOverloads(Harmony harmony, Type type, string methodName, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null)
    {
        foreach (MethodInfo m in type.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            if (m.Name != methodName || m.IsGenericMethodDefinition || m.IsGenericMethod) { continue; }
            try
            {
                harmony.Patch(m, prefix: prefix, postfix: postfix);
            }
            catch
            {
                // Skip unpatchable overloads safely
            }
        }
    }
}
