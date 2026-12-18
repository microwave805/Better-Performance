using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
#if CLIENT
using Barotrauma.Sounds;
#endif
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal static class VanillaFastPaths
{
    private static AccessTools.FieldRef<Item, Dictionary<string, Connection>>? itemConnectionsRef;
    private static AccessTools.FieldRef<Connection, HashSet<Wire>>? connectionWiresRef;
    private static AccessTools.FieldRef<Connection, Signal>? connectionLastSentRef;
    private static FieldInfo? charHealthAfflictionsField;
#if CLIENT
    private static AccessTools.FieldRef<StatusEffect, List<RoundSound>>? statusEffectSoundsRef;
    private static AccessTools.FieldRef<StatusEffect, SoundChannel?>? seSoundChannelRef;
    private static AccessTools.FieldRef<StatusEffect, bool>? seForcePlaySoundsRef;
    private static AccessTools.FieldRef<StatusEffect, bool>? seLoopSoundRef;
    private static Func<StatusEffect, bool>? seIsSoundSelectionModeAll;
    private static AccessTools.FieldRef<StatusEffect, CoroutineHandle?>? sePlaySoundCoroutineRef;

    private sealed class SoundRetryState
    {
        public double NextRetryTime;
        public double LastFailedDistSq;
        public WeakReference<Entity>? LastFailedEntity;
        public WeakReference<Hull>? LastFailedHull;
        public bool LastFailedEntityWasNull;
        public bool LastFailedHullWasNull;
    }

    private const double LoopSoundRetryBackoffSeconds = 0.25;
    private static ConditionalWeakTable<StatusEffect, SoundRetryState>? soundRetryStates;

    private static bool spwActive;
    private static bool canCullStatusEffectSounds = true;
    private static MethodBase? trackedSoundPlayerPlaySound;
    private static MethodBase? trackedStatusEffectPlaySound;
    private static Func<bool>? spwGetEnabled;
    private static Func<float>? spwGetRangeMultMaster;
    private static Func<float>? spwGetOutdoorRangeMult;
    private static Func<bool>? spwGetIsUsingHydrophones;
    private static Func<Hull?>? spwGetCurrentHull;
    private static Func<Sound, float>? spwGetSoundRangeMult;
#endif

    private static bool patched;
    private static int patchedCount;

    internal static long SkippedUnwiredSignals;
    internal static long SkippedEmptyDamageReductions;
    internal static long SkippedNullSounds;
    public static long SkippedOutOfRangeStatusSounds;
    public static long SkippedLoopSoundRetryBackoff;

    public static bool IsPatched => patched;
    public static int PatchedCount => patchedCount;

    public static void ResetCounters()
    {
        Interlocked.Exchange(ref SkippedUnwiredSignals, 0);
        Interlocked.Exchange(ref SkippedEmptyDamageReductions, 0);
        Interlocked.Exchange(ref SkippedNullSounds, 0);
        Interlocked.Exchange(ref SkippedOutOfRangeStatusSounds, 0);
        Interlocked.Exchange(ref SkippedLoopSoundRetryBackoff, 0);
    }

    public static void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;

        // 1. Item.SendSignal(Signal, Connection) unwired pin fast-path
        try
        {
            itemConnectionsRef = AccessTools.FieldRefAccess<Item, Dictionary<string, Connection>>("connections");
            connectionWiresRef = AccessTools.FieldRefAccess<Connection, HashSet<Wire>>("wires");
            connectionLastSentRef = AccessTools.FieldRefAccess<Connection, Signal>("<LastSentSignal>k__BackingField");

            var mSendSignal = AccessTools.Method(typeof(Item), "SendSignal", new[] { typeof(Signal), typeof(Connection) });
            if (mSendSignal != null && itemConnectionsRef != null && connectionWiresRef != null && connectionLastSentRef != null)
            {
                harmony.Patch(mSendSignal, prefix: new HarmonyMethod(typeof(VanillaFastPaths), nameof(Pre_Item_SendSignal)));
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"VanillaFastPaths.SendSignal bind failed: {ex.Message}");
        }

        // 2. CharacterHealth.UpdateDamageReductions skip when afflictions.Count == 0
        try
        {
            charHealthAfflictionsField = AccessTools.Field(typeof(CharacterHealth), "afflictions");
            var mUpdateDmgRed = AccessTools.Method(typeof(CharacterHealth), "UpdateDamageReductions", new[] { typeof(float) });
            if (mUpdateDmgRed != null && charHealthAfflictionsField != null)
            {
                harmony.Patch(mUpdateDmgRed, prefix: new HarmonyMethod(typeof(VanillaFastPaths), nameof(Pre_UpdateDamageReductions)));
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"VanillaFastPaths.UpdateDamageReductions bind failed: {ex.Message}");
        }

#if CLIENT
        // 4. StatusEffect.PlaySound & SoundPlayer.PlaySound null-sound + out-of-range fast path:
        //    Avoids calling Environment.StackTrace.CleanupStackTrace() TWICE (~25.5 KB/call!) every tick
        //    on broken/disposed RoundSound entries, and distance-culls out-of-range StatusEffect sounds
        //    before SoundPlayer.PlaySound (preventing Lua patches like Real Sonar from allocating per tick).
        try
        {
            statusEffectSoundsRef = AccessTools.FieldRefAccess<StatusEffect, List<RoundSound>>("sounds");
            try { seSoundChannelRef = AccessTools.FieldRefAccess<StatusEffect, SoundChannel?>("soundChannel"); } catch { seSoundChannelRef = null; }
            try { seForcePlaySoundsRef = AccessTools.FieldRefAccess<StatusEffect, bool>("forcePlaySounds"); } catch { seForcePlaySoundsRef = null; }
            try { seLoopSoundRef = AccessTools.FieldRefAccess<StatusEffect, bool>("loopSound"); } catch { seLoopSoundRef = null; }
            try { seIsSoundSelectionModeAll = BuildSeIsSoundSelectionModeAll(); } catch { seIsSoundSelectionModeAll = null; }
            try { sePlaySoundCoroutineRef = AccessTools.FieldRefAccess<StatusEffect, CoroutineHandle?>("playSoundAfterLoadedCoroutine"); } catch { sePlaySoundCoroutineRef = null; }
            var mSpPlaySound = AccessTools.Method(typeof(SoundPlayer), nameof(SoundPlayer.PlaySound), new[]
            {
                typeof(Sound), typeof(Vector2), typeof(float?), typeof(float?), typeof(float?), typeof(Hull), typeof(bool), typeof(bool)
            });
            var mSePlaySound = AccessTools.Method(typeof(StatusEffect), "PlaySound", new[] { typeof(Entity), typeof(Hull), typeof(Vector2) });
            trackedSoundPlayerPlaySound = mSpPlaySound;
            trackedStatusEffectPlaySound = mSePlaySound;
            RefreshSpwAudioState();

            if (mSePlaySound != null && statusEffectSoundsRef != null)
            {
                harmony.Patch(
                    mSePlaySound,
                    prefix: new HarmonyMethod(typeof(VanillaFastPaths), nameof(Pre_StatusEffect_PlaySound)),
                    postfix: new HarmonyMethod(typeof(VanillaFastPaths), nameof(Post_StatusEffect_PlaySound)));
                count++;
            }

            if (mSpPlaySound != null)
            {
                harmony.Patch(mSpPlaySound, prefix: new HarmonyMethod(typeof(VanillaFastPaths), nameof(Pre_SoundPlayer_PlaySound)));
                count++;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"VanillaFastPaths.NullSound bind failed: {ex.Message}");
        }
#endif

        patchedCount = count;
        patched = true;
    }

    public static void OnRoundBoundary()
    {
#if CLIENT
        soundRetryStates?.Clear();
        soundRetryStates = null;
        if (patched)
        {
            RefreshSpwAudioState();
        }
#endif
    }

    public static void ResetPatchState()
    {
        patched = false;
        patchedCount = 0;
#if CLIENT
        statusEffectSoundsRef = null;
        seSoundChannelRef = null;
        seForcePlaySoundsRef = null;
        seLoopSoundRef = null;
        seIsSoundSelectionModeAll = null;
        sePlaySoundCoroutineRef = null;
        soundRetryStates?.Clear();
        soundRetryStates = null;
        trackedSoundPlayerPlaySound = null;
        trackedStatusEffectPlaySound = null;
        canCullStatusEffectSounds = true;
        ClearSpwAudioState();
#endif
    }

    // Fast path for unwired output connections (e.g., PowerTransfer power_value_out/load_value_out,
    // Repairable condition_out, unwired MotionSensor/WaterDetector outputs).
    private static bool Pre_Item_SendSignal(Item __instance, Signal signal, Connection connection)
    {
        if (!LuaCsFastPath.RoundActive) { return true; }
        if (connection == null) { return true; }
        if (itemConnectionsRef!(__instance) == null) { return true; }

        if (connectionWiresRef!(connection).Count == 0 &&
            connection.CircuitBoxConnections.Count == 0 &&
            connection.Effects == null)
        {
            if (__instance.LastSentSignalRecipients.Count > 0)
            {
                __instance.LastSentSignalRecipients.Clear();
            }
            signal.source ??= __instance;
            connectionLastSentRef!(connection) = signal;
            SkippedUnwiredSignals++;
            return false;
        }

        return true;
    }

    // When a character has 0 afflictions, ReduceAfflictionOnAllLimbs("damage"/"burn"/"bleeding") are guaranteed no-ops.
    private static bool Pre_UpdateDamageReductions(CharacterHealth __instance)
    {
        if (charHealthAfflictionsField?.GetValue(__instance) is ICollection col && col.Count == 0)
        {
            SkippedEmptyDamageReductions++;
            return false;
        }
        return true;
    }

#if CLIENT
    private static void ClearSpwAudioState()
    {
        spwActive = false;
        spwGetEnabled = null;
        spwGetRangeMultMaster = null;
        spwGetOutdoorRangeMult = null;
        spwGetIsUsingHydrophones = null;
        spwGetCurrentHull = null;
        spwGetSoundRangeMult = null;
    }

    private static MemberInfo? FindMember(Type type, string name, bool isStatic)
    {
        BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        PropertyInfo? prop = type.GetProperty(name, flags);
        if (prop?.GetGetMethod(true) != null) { return prop; }
        return type.GetField(name, flags);
    }

    private static Func<bool>? BuildSpwConfigBoolGetter(Type pluginType, MemberInfo configMember, MemberInfo valueMember)
    {
        Type? cfgType = configMember is PropertyInfo cp ? cp.PropertyType : (configMember as FieldInfo)?.FieldType;
        Type? valType = valueMember is PropertyInfo vp ? vp.PropertyType : (valueMember as FieldInfo)?.FieldType;
        if (cfgType == null || cfgType.IsValueType || valType != typeof(bool)) { return null; }

        var dm = new DynamicMethod("BaroTurbo_SpwCfgBool_" + valueMember.Name, typeof(bool), Type.EmptyTypes, pluginType, skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locCfg = il.DeclareLocal(cfgType);
        Label lblNotNull = il.DefineLabel();

        if (configMember is PropertyInfo pCfg) { il.Emit(OpCodes.Call, pCfg.GetGetMethod(true)!); }
        else { il.Emit(OpCodes.Ldsfld, (FieldInfo)configMember); }
        il.Emit(OpCodes.Stloc, locCfg);
        il.Emit(OpCodes.Ldloc, locCfg);
        il.Emit(OpCodes.Brtrue_S, lblNotNull);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNotNull);
        il.Emit(OpCodes.Ldloc, locCfg);
        if (valueMember is PropertyInfo pVal) { il.Emit(OpCodes.Callvirt, pVal.GetGetMethod(true)!); }
        else { il.Emit(OpCodes.Ldfld, (FieldInfo)valueMember); }
        il.Emit(OpCodes.Ret);

        return (Func<bool>)dm.CreateDelegate(typeof(Func<bool>));
    }

    private static Func<float>? BuildSpwConfigFloatGetter(Type pluginType, MemberInfo configMember, MemberInfo valueMember)
    {
        Type? cfgType = configMember is PropertyInfo cp ? cp.PropertyType : (configMember as FieldInfo)?.FieldType;
        Type? valType = valueMember is PropertyInfo vp ? vp.PropertyType : (valueMember as FieldInfo)?.FieldType;
        if (cfgType == null || cfgType.IsValueType || valType != typeof(float)) { return null; }

        var dm = new DynamicMethod("BaroTurbo_SpwCfgFloat_" + valueMember.Name, typeof(float), Type.EmptyTypes, pluginType, skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locCfg = il.DeclareLocal(cfgType);
        Label lblNotNull = il.DefineLabel();

        if (configMember is PropertyInfo pCfg) { il.Emit(OpCodes.Call, pCfg.GetGetMethod(true)!); }
        else { il.Emit(OpCodes.Ldsfld, (FieldInfo)configMember); }
        il.Emit(OpCodes.Stloc, locCfg);
        il.Emit(OpCodes.Ldloc, locCfg);
        il.Emit(OpCodes.Brtrue_S, lblNotNull);
        il.Emit(OpCodes.Ldc_R4, 1.0f);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblNotNull);
        il.Emit(OpCodes.Ldloc, locCfg);
        if (valueMember is PropertyInfo pVal) { il.Emit(OpCodes.Callvirt, pVal.GetGetMethod(true)!); }
        else { il.Emit(OpCodes.Ldfld, (FieldInfo)valueMember); }
        il.Emit(OpCodes.Ret);

        return (Func<float>)dm.CreateDelegate(typeof(Func<float>));
    }

    private static Func<T>? BuildSpwStaticGetter<T>(Type ownerType, MemberInfo member)
    {
        Type? valType = member is PropertyInfo vp ? vp.PropertyType : (member as FieldInfo)?.FieldType;
        if (valType != typeof(T)) { return null; }

        MethodInfo? getter = null;
        if (member is PropertyInfo pVal)
        {
            getter = pVal.GetGetMethod(true);
            if (getter == null) { return null; }
        }

        var dm = new DynamicMethod("BaroTurbo_SpwStatic_" + member.Name, typeof(T), Type.EmptyTypes, ownerType, skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        if (getter != null) { il.Emit(OpCodes.Call, getter); }
        else { il.Emit(OpCodes.Ldsfld, (FieldInfo)member); }
        il.Emit(OpCodes.Ret);

        return (Func<T>)dm.CreateDelegate(typeof(Func<T>));
    }

    private static Func<Sound, float>? BuildSpwSoundRangeMultGetter(Type soundInfoManagerType, MethodInfo ensureGetSoundInfo, MemberInfo rangeMultMember)
    {
        if (ensureGetSoundInfo.ReturnType == typeof(void) || ensureGetSoundInfo.ReturnType.IsValueType) { return null; }

        Type? valType = rangeMultMember is PropertyInfo vp ? vp.PropertyType : (rangeMultMember as FieldInfo)?.FieldType;
        if (valType != typeof(float)) { return null; }

        MethodInfo? rangeMultGetter = null;
        if (rangeMultMember is PropertyInfo pVal)
        {
            rangeMultGetter = pVal.GetGetMethod(true);
            if (rangeMultGetter == null) { return null; }
        }

        var dm = new DynamicMethod("BaroTurbo_SpwSoundRangeMult", typeof(float), new[] { typeof(Sound) }, soundInfoManagerType, skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        Label lblFallback = il.DefineLabel();
        Label lblPopFallback = il.DefineLabel();

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brfalse_S, lblFallback);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, ensureGetSoundInfo);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brfalse_S, lblPopFallback);

        if (rangeMultGetter != null) { il.Emit(OpCodes.Callvirt, rangeMultGetter); }
        else { il.Emit(OpCodes.Ldfld, (FieldInfo)rangeMultMember); }
        il.Emit(OpCodes.Ret);

        il.MarkLabel(lblPopFallback);
        il.Emit(OpCodes.Pop);

        il.MarkLabel(lblFallback);
        il.Emit(OpCodes.Ldc_R4, 1.0f);
        il.Emit(OpCodes.Ret);

        return (Func<Sound, float>)dm.CreateDelegate(typeof(Func<Sound, float>));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetSpwSoundRangeMult(Sound sound)
    {
        Func<Sound, float>? getter = spwGetSoundRangeMult;
        if (getter == null) { return 2.0f; }
        float mult = getter(sound);
        return mult > 0f ? mult : 1.0f;
    }

    internal static void RefreshSpwAudioState()
    {
        ClearSpwAudioState();

        bool playSafe = PatchSafety.HasOnlyKnownPatches(
            trackedSoundPlayerPlaySound,
            PatchAllow.LuaCs | PatchAllow.SoundproofWalls,
            out bool spwOnPlay,
            out Assembly? spwAsmPlay);
        bool seSafe = PatchSafety.HasOnlyKnownPatches(
            trackedStatusEffectPlaySound,
            PatchAllow.LuaCs | PatchAllow.SoundproofWalls,
            out bool spwOnSe,
            out Assembly? spwAsmSe);
        if (!playSafe || !seSafe)
        {
            canCullStatusEffectSounds = false;
            return;
        }

        Assembly? lastLoadedSpwAsm = null;
        Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
        for (int i = 0; i < loaded.Length; i++)
        {
            if (string.Equals(loaded[i].GetName().Name, "SoundproofWalls", StringComparison.OrdinalIgnoreCase))
            {
                lastLoadedSpwAsm = loaded[i];
            }
        }

        if (lastLoadedSpwAsm == null && !spwOnPlay && !spwOnSe)
        {
            canCullStatusEffectSounds = true;
            return;
        }

        Assembly? liveSpwAsm = spwAsmPlay ?? spwAsmSe ?? lastLoadedSpwAsm;
        if (!ThirdPartyModFingerprintGuard.Enabled || (!spwOnPlay && !spwOnSe) || liveSpwAsm == null)
        {
            canCullStatusEffectSounds = false;
            return;
        }

        canCullStatusEffectSounds = TryBindSpwAudio(liveSpwAsm);
    }

    private static bool TryBindSpwAudio(Assembly spwAsm)
    {
        try
        {
            Type? pluginType = spwAsm.GetType("SoundproofWalls.Plugin");
            Type? listenerType = spwAsm.GetType("SoundproofWalls.Listener");
            if (pluginType == null || listenerType == null) { return false; }

            MemberInfo? configMember = FindMember(pluginType, "config", isStatic: true);
            Type? configType = configMember is PropertyInfo cp ? cp.PropertyType : (configMember as FieldInfo)?.FieldType;
            if (configMember == null || configType == null) { return false; }

            MemberInfo? enabledMember = FindMember(configType, "Enabled", isStatic: false);
            MemberInfo? rangeMultMember = FindMember(configType, "SoundRangeMultiplierMaster", isStatic: false);
            MemberInfo? outdoorMultMember = FindMember(configType, "OutdoorSoundRangeMultiplier", isStatic: false);
            MemberInfo? hydrophonesMember = FindMember(listenerType, "IsUsingHydrophones", isStatic: true);
            if (enabledMember == null || rangeMultMember == null || outdoorMultMember == null || hydrophonesMember == null)
            {
                return false;
            }

            Func<bool>? getEnabled = BuildSpwConfigBoolGetter(pluginType, configMember, enabledMember);
            Func<float>? getRangeMult = BuildSpwConfigFloatGetter(pluginType, configMember, rangeMultMember);
            Func<float>? getOutdoorMult = BuildSpwConfigFloatGetter(pluginType, configMember, outdoorMultMember);
            Func<bool>? getHydrophones = BuildSpwStaticGetter<bool>(listenerType, hydrophonesMember);
            if (getEnabled == null || getRangeMult == null || getOutdoorMult == null || getHydrophones == null)
            {
                return false;
            }

            MemberInfo? currentHullMember = FindMember(listenerType, "CurrentHull", isStatic: true);
            Func<Hull?>? getCurrentHull = currentHullMember != null
                ? BuildSpwStaticGetter<Hull>(listenerType, currentHullMember)
                : null;

            Func<Sound, float>? getSoundRangeMult = null;
            Type? soundInfoMgrType = spwAsm.GetType("SoundproofWalls.SoundInfoManager");
            if (soundInfoMgrType != null)
            {
                MethodInfo? mEnsureGet = soundInfoMgrType.GetMethod(
                    "EnsureGetSoundInfo",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                    binder: null,
                    types: new[] { typeof(Sound) },
                    modifiers: null);
                if (mEnsureGet != null)
                {
                    MemberInfo? soundRangeMultMember = FindMember(mEnsureGet.ReturnType, "RangeMult", isStatic: false);
                    if (soundRangeMultMember != null)
                    {
                        getSoundRangeMult = BuildSpwSoundRangeMultGetter(soundInfoMgrType, mEnsureGet, soundRangeMultMember);
                    }
                }
            }

            spwGetEnabled = getEnabled;
            spwGetRangeMultMaster = getRangeMult;
            spwGetOutdoorRangeMult = getOutdoorMult;
            spwGetIsUsingHydrophones = getHydrophones;
            spwGetCurrentHull = getCurrentHull;
            spwGetSoundRangeMult = getSoundRangeMult;
            spwActive = true;
            return true;
        }
        catch
        {
            ClearSpwAudioState();
            return false;
        }
    }

    private static Func<StatusEffect, bool>? BuildSeIsSoundSelectionModeAll()
    {
        FieldInfo? f = AccessTools.Field(typeof(StatusEffect), "soundSelectionMode");
        if (f == null || f.IsStatic || !f.FieldType.IsEnum) { return null; }
        int allValue = Convert.ToInt32(Enum.Parse(f.FieldType, "All"));

        var dm = new DynamicMethod(
            "BaroTurbo_SeIsSoundSelectionModeAll",
            typeof(bool),
            new[] { typeof(StatusEffect) },
            typeof(StatusEffect),
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, f);
        il.Emit(OpCodes.Ldc_I4, allValue);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);
        return (Func<StatusEffect, bool>)dm.CreateDelegate(typeof(Func<StatusEffect, bool>));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool SameWeakTarget<T>(WeakReference<T>? wr, bool wasNull, T? current) where T : class
    {
        if (current == null) { return wasNull; }
        return !wasNull && wr != null && wr.TryGetTarget(out T? prev) && ReferenceEquals(prev, current);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetWeakTarget<T>(ref WeakReference<T>? wr, out bool wasNull, T? current) where T : class
    {
        if (current == null)
        {
            wasNull = true;
            wr?.SetTarget(null!);
            return;
        }
        wasNull = false;
        if (wr == null) { wr = new WeakReference<T>(current); }
        else { wr.SetTarget(current); }
    }

    private static bool Pre_StatusEffect_PlaySound(StatusEffect __instance, Entity? entity, Hull? hull, Vector2 worldPosition, ref bool __state)
    {
        __state = false;
        var sounds = statusEffectSoundsRef!(__instance);
        int count = sounds.Count;
        if (count == 0) { return false; }

        if (count == 1)
        {
            if (sounds[0]?.Sound == null)
            {
                SkippedNullSounds++;
                return false;
            }
        }
        else
        {
            bool anyValid = false;
            for (int i = 0; i < count; i++)
            {
                if (sounds[i]?.Sound != null)
                {
                    anyValid = true;
                    break;
                }
            }
            if (!anyValid)
            {
                SkippedNullSounds++;
                return false;
            }
        }

        if (canCullStatusEffectSounds && seSoundChannelRef != null && seForcePlaySoundsRef != null)
        {
            SoundChannel? ch = seSoundChannelRef(__instance);
            bool forcePlay = seForcePlaySoundsRef(__instance);
            if ((ch == null || !ch.IsPlaying) && !forcePlay)
            {
                SoundManager? sm = GameMain.SoundManager;
                if (sm != null)
                {
                    bool spwEnabled = false;
                    float spwRangeMultMaster = 1.0f;
                    float spwOutdoorRangeMult = 1.0f;
                    Hull? listenerHull = null;
                    if (spwActive)
                    {
                        if (spwGetIsUsingHydrophones != null && spwGetIsUsingHydrophones())
                        {
                            return true;
                        }
                        if (spwGetEnabled != null && spwGetEnabled())
                        {
                            spwEnabled = true;
                            spwRangeMultMaster = spwGetRangeMultMaster != null ? spwGetRangeMultMaster() : 1.0f;
                            spwOutdoorRangeMult = spwGetOutdoorRangeMult != null ? spwGetOutdoorRangeMult() : 1.0f;
                            listenerHull = spwGetCurrentHull != null ? spwGetCurrentHull() : null;
                        }
                    }

                    Vector3 listenerPos = sm.ListenerPosition;
                    double dx = (double)listenerPos.X - worldPosition.X;
                    double dy = (double)listenerPos.Y - worldPosition.Y;
                    double distSq = dx * dx + dy * dy;

                    ActionType seType = __instance.Type;
                    bool isContinuous = (seLoopSoundRef != null && seLoopSoundRef(__instance)) ||
                        seType == ActionType.Always ||
                        seType == ActionType.OnActive;
                    bool canBackoff = isContinuous &&
                        (count <= 1 || (seIsSoundSelectionModeAll != null && !seIsSoundSelectionModeAll(__instance)));
                    if (canBackoff &&
                        soundRetryStates != null &&
                        soundRetryStates.TryGetValue(__instance, out SoundRetryState? retryState) &&
                        Timing.TotalTime < retryState.NextRetryTime &&
                        distSq >= retryState.LastFailedDistSq &&
                        SameWeakTarget(retryState.LastFailedEntity, retryState.LastFailedEntityWasNull, entity) &&
                        SameWeakTarget(retryState.LastFailedHull, retryState.LastFailedHullWasNull, hull))
                    {
                        SkippedLoopSoundRetryBackoff++;
                        return false;
                    }

                    float maxRange = 0f;
                    bool roundActive = LuaCsFastPath.RoundActive;
                    for (int i = 0; i < count; i++)
                    {
                        RoundSound? rs = sounds[i];
                        if (rs?.Sound == null) { continue; }

                        string? fn = rs.Filename;
                        if (LuaCsFastPath.IsRealSonarVolumeSoundName(fn))
                        {
                            return true;
                        }

                        string? sfn = rs.Sound.Filename;
                        if (!ReferenceEquals(sfn, fn) && LuaCsFastPath.IsRealSonarVolumeSoundName(sfn))
                        {
                            return true;
                        }

                        float r = rs.Range > 0f ? rs.Range : rs.Sound.BaseFar;
                        if (r <= 0f)
                        {
                            return true;
                        }

                        float effectiveRange = r;
                        if (spwEnabled)
                        {
                            effectiveRange = r * spwRangeMultMaster * GetSpwSoundRangeMult(rs.Sound);
                            if (!roundActive && effectiveRange < r)
                            {
                                effectiveRange = r;
                            }
                        }
                        if (effectiveRange <= 0f)
                        {
                            return true;
                        }
                        if (effectiveRange > maxRange) { maxRange = effectiveRange; }
                    }

                    if (maxRange > 0f)
                    {
                        if (spwEnabled && listenerHull == null && hull == null && spwOutdoorRangeMult > 1.0f)
                        {
                            maxRange *= spwOutdoorRangeMult;
                        }

                        double safeMaxRange = maxRange;
                        if (distSq > safeMaxRange * safeMaxRange)
                        {
                            SkippedOutOfRangeStatusSounds++;
                            return false;
                        }
                    }

                    if (canBackoff &&
                        entity is not { Submarine.Loading: true } &&
                        (sePlaySoundCoroutineRef == null || sePlaySoundCoroutineRef(__instance) == null))
                    {
                        __state = true;
                    }
                }
            }
        }

        return true;
    }

    private static void Post_StatusEffect_PlaySound(StatusEffect __instance, Entity? entity, Hull? hull, Vector2 worldPosition, bool __state)
    {
        if (!__state || seSoundChannelRef == null) { return; }
        if (sePlaySoundCoroutineRef != null && sePlaySoundCoroutineRef(__instance) != null) { return; }

        SoundChannel? ch = seSoundChannelRef(__instance);
        if (ch != null && ch.IsPlaying)
        {
            if (soundRetryStates != null && soundRetryStates.TryGetValue(__instance, out SoundRetryState? existing))
            {
                existing.NextRetryTime = 0.0;
                existing.LastFailedEntity?.SetTarget(null!);
                existing.LastFailedHull?.SetTarget(null!);
            }
            return;
        }

        SoundManager? sm = GameMain.SoundManager;
        if (sm == null) { return; }

        Vector3 listenerPos = sm.ListenerPosition;
        double dx = (double)listenerPos.X - worldPosition.X;
        double dy = (double)listenerPos.Y - worldPosition.Y;
        double distSq = dx * dx + dy * dy;

        var table = soundRetryStates ??= new ConditionalWeakTable<StatusEffect, SoundRetryState>();
        if (!table.TryGetValue(__instance, out SoundRetryState? state))
        {
            state = new SoundRetryState();
            table.AddOrUpdate(__instance, state);
        }
        state.NextRetryTime = Timing.TotalTime + LoopSoundRetryBackoffSeconds;
        state.LastFailedDistSq = distSq;
        SetWeakTarget(ref state.LastFailedEntity, out state.LastFailedEntityWasNull, entity);
        SetWeakTarget(ref state.LastFailedHull, out state.LastFailedHullWasNull, hull);
    }

    private static bool Pre_SoundPlayer_PlaySound(Sound? sound, ref SoundChannel? __result)
    {
        if (sound == null)
        {
            SkippedNullSounds++;
            __result = null;
            return false;
        }
        return true;
    }
#endif
}
