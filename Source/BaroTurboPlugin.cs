using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Barotrauma;
#if SERVER
using Barotrauma.Networking;
#endif
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal readonly struct RuntimeStatusSnapshot
{
    public readonly bool TurboEnabled;
    public readonly bool ThirdPartyModOptimizationsEnabled;
    public readonly int VanillaPatchedCount;
    public readonly int ModulePatchedCount;
    public readonly int IlSkippedCount;
    public readonly int ThirdPartySkippedCount;
    public readonly bool HomeAndHarborBound;
    public readonly int HomeAndHarborPatchCount;
    public readonly Version RunningGameVersion;

    public RuntimeStatusSnapshot(
        bool turboEnabled,
        bool thirdPartyModOptimizationsEnabled,
        int vanillaPatchedCount,
        int modulePatchedCount,
        int ilSkippedCount,
        int thirdPartySkippedCount,
        bool homeAndHarborBound,
        int homeAndHarborPatchCount,
        Version runningGameVersion)
    {
        TurboEnabled = turboEnabled;
        ThirdPartyModOptimizationsEnabled = thirdPartyModOptimizationsEnabled;
        VanillaPatchedCount = vanillaPatchedCount;
        ModulePatchedCount = modulePatchedCount;
        IlSkippedCount = ilSkippedCount;
        ThirdPartySkippedCount = thirdPartySkippedCount;
        HomeAndHarborBound = homeAndHarborBound;
        HomeAndHarborPatchCount = homeAndHarborPatchCount;
        RunningGameVersion = runningGameVersion;
    }
}

public sealed class BaroTurboPlugin : IBarotraumaPlugin
{
    internal const string DisplayName = "Better Performance";
    internal const string Version = "1.1.2";
    internal const string InitializingMessage = $"{DisplayName}: Plugin is still initializing; try again after loading finishes.";

    internal static IDebugConsole? ConsoleService;
    internal static IHarmonyProvider HarmonyProvider = null!;
    internal static ISimpleHookService HookService = null!;

    internal static bool TurboEnabled { get; private set; } = true;
    internal static bool ThirdPartyModOptimizationsEnabled => ThirdPartyModFingerprintGuard.Enabled;

    private static readonly ITurboModule[] modules =
    {
        new PoweredOpt(),
        new WearableAndContainerOpt(),
        new StatusEffectAndConditionalOpt(),
        new CharacterAndAfflictionOpt(),
        new RagdollAndSimplePhysicsOpt(),
        new ComponentSleepAndMotionSensorOpt(),
        new MapEntitySparseLoopOpt(),
        new FarseerPhysicsOpt(),
        new NetworkingOpt(),
        new ServerAiAndWorldOpt(),
        new RoundLoadingOpt(),
        new HomeAndHarborOpt(),
        new ClientDrawCoreOpt(),
#if CLIENT
        new ClientDrawMapAndHudCacheOpt(),
        new ClientFrameLimitOpt(),
        new ClientSpriteBatcherOpt(),
        new ClientDx11StateOpt(),
        new ClientCleanupTimingOpt(),
        new ClientEffectArrayOpt(),
        new ClientStaticWallsOpt(),
        new ClientMemoryOpt(),
#endif
    };

    private enum ModuleAccessorState : byte
    {
        Unchecked = 0,
        Passed = 1,
        Mismatch = 2,
        IlChanged = 3,
    }

    private static readonly ModuleAccessorState[] moduleUnsafeAccessorState = new ModuleAccessorState[modules.Length];
    private static readonly string?[] moduleSkipReasons = new string?[modules.Length];
    private static bool vanillaFastPathsSkippedByIl;
    private static string? vanillaFastPathsSkipReason;
    private static bool forceIgnoreVersionFingerprints;

    private enum ActivationState : int
    {
        NotLoaded = 0,
        PendingMainThread = 1,
        Active = 2,
        Disposed = 3,
    }

    private static Harmony? luaCsHarmony;
    private static Harmony? vanillaHarmony;
#if CLIENT
    private static Harmony? uiHarmony;
#endif
    private static int activationState;
    private static bool triedLateLuaCsBind;
    private static bool lastRoundRunning;

    internal static bool IsActivated => Volatile.Read(ref activationState) == (int)ActivationState.Active;

    internal static int GetIlSkippedModuleCount()
    {
        int skipped = vanillaFastPathsSkippedByIl ? 1 : 0;
        for (int i = 0; i < moduleUnsafeAccessorState.Length; i++)
        {
            if (moduleUnsafeAccessorState[i] == ModuleAccessorState.IlChanged) { skipped++; }
        }
        return skipped;
    }

    internal static bool HasAnyActivePatches() =>
        VanillaFastPaths.IsPatched || GetModulePatchedCount() > 0 || HomeAndHarborOpt.IsDlcBound;

    internal static void EnableForceIgnoreVersionFingerprints()
    {
        forceIgnoreVersionFingerprints = true;
        ThirdPartyModFingerprintGuard.ForceIgnoreFingerprints = true;
        ThirdPartyModFingerprintGuard.ResetSkipped();
        LuaCsFastPath.InvalidateThirdPartyGuards();
    }

    internal static void ApplyRuntimeSettings(
        bool optimizationsEnabled,
        bool thirdPartyModOptimizationsEnabled,
        bool resetForceIgnore)
    {
        if (resetForceIgnore)
        {
            forceIgnoreVersionFingerprints = false;
            ThirdPartyModFingerprintGuard.ForceIgnoreFingerprints = false;
        }

        ThirdPartyModFingerprintGuard.Enabled = thirdPartyModOptimizationsEnabled;
        ThirdPartyModFingerprintGuard.ResetSkipped();
        LuaCsFastPath.InvalidateThirdPartyGuards();

        if (optimizationsEnabled && HasAnyActivePatches())
        {
            SetTurboEnabled(false, quiet: true);
        }
        SetTurboEnabled(optimizationsEnabled, quiet: true);
        if (optimizationsEnabled)
        {
            LuaCsFastPath.SyncThirdPartyGuardsIfBound();
        }
    }

    internal static void SetOptimizationsEnabledFromSettings(bool enabled, bool forceIgnoreFingerprints)
    {
        if (forceIgnoreFingerprints)
        {
            EnableForceIgnoreVersionFingerprints();
            if (enabled && HasAnyActivePatches())
            {
                SetTurboEnabled(false, quiet: true);
            }
        }

        SetTurboEnabled(enabled, quiet: true);
        if (enabled)
        {
            LuaCsFastPath.SyncThirdPartyGuardsIfBound();
        }
    }

    internal static void SetThirdPartyModOptimizationsEnabledFromSettings(bool enabled)
    {
        ThirdPartyModFingerprintGuard.Enabled = enabled;
        ThirdPartyModFingerprintGuard.ResetSkipped();
        LuaCsFastPath.InvalidateThirdPartyGuards();
        if (TurboEnabled)
        {
            if (HasAnyActivePatches())
            {
                SetTurboEnabled(false, quiet: true);
            }
            SetTurboEnabled(true, quiet: true);
            LuaCsFastPath.SyncThirdPartyGuardsIfBound();
        }
    }

    internal static RuntimeStatusSnapshot GetRuntimeStatusSnapshot()
    {
        return new RuntimeStatusSnapshot(
            turboEnabled: TurboEnabled,
            thirdPartyModOptimizationsEnabled: ThirdPartyModFingerprintGuard.Enabled,
            vanillaPatchedCount: VanillaFastPaths.PatchedCount,
            modulePatchedCount: GetModulePatchedCount(),
            ilSkippedCount: GetIlSkippedModuleCount(),
            thirdPartySkippedCount: ThirdPartyModFingerprintGuard.GetSkippedCount(),
            homeAndHarborBound: HomeAndHarborOpt.IsDlcBound,
            homeAndHarborPatchCount: HomeAndHarborOpt.BoundPatchCount,
            runningGameVersion: VanillaMethodFingerprintGuard.GetRunningGameVersion());
    }

    internal static void ResetAllCounters()
    {
        LuaCsFastPath.ResetCounters();
        VanillaFastPaths.ResetCounters();
        for (int i = 0; i < modules.Length; i++)
        {
            modules[i].ResetCounters();
        }
    }

    internal static void AppendPatchStatusLines(StringBuilder sb)
    {
        Version runningVer = VanillaMethodFingerprintGuard.GetRunningGameVersion();
        sb.Append(vanillaFastPathsSkippedByIl
            ? $"  VanillaFastPaths: 0 patches (auto-skipped on Barotrauma {runningVer}: {vanillaFastPathsSkipReason})\n"
            : $"  VanillaFastPaths: {VanillaFastPaths.PatchedCount} patches\n")
          .Append($"    Hits total: unwiredSignals={VanillaFastPaths.SkippedUnwiredSignals:N0}, nullSounds={VanillaFastPaths.SkippedNullSounds:N0}, outOfRangeSnd={VanillaFastPaths.SkippedOutOfRangeStatusSounds:N0}, loopSndBackoff={VanillaFastPaths.SkippedLoopSoundRetryBackoff:N0}, emptyDmgRed={VanillaFastPaths.SkippedEmptyDamageReductions:N0}");

        for (int i = 0; i < modules.Length; i++)
        {
            sb.Append("\n  ");
            AppendModuleStatusLine(sb, i, runningVer);
        }

        ThirdPartyModFingerprintGuard.AppendSkippedSummary(sb);
    }

    internal static void AppendProfilerModuleSummaries(StringBuilder sb)
    {
        Version runningVer = VanillaMethodFingerprintGuard.GetRunningGameVersion();
        for (int i = 0; i < modules.Length; i++)
        {
            bool isSkipped = moduleUnsafeAccessorState[i] == ModuleAccessorState.Mismatch ||
                moduleUnsafeAccessorState[i] == ModuleAccessorState.IlChanged;
            if (!modules[i].IncludeInProfilerSummary(isSkipped)) { continue; }
            sb.Append("  ");
            AppendModuleStatusLine(sb, i, runningVer);
            sb.AppendLine();
        }
    }

    private static void AppendModuleStatusLine(StringBuilder sb, int index, Version runningVer)
    {
        ITurboModule m = modules[index];
        if (moduleUnsafeAccessorState[index] == ModuleAccessorState.Mismatch)
        {
            sb.Append($"{m.Name}: 0 patches (skipped: Barotrauma version mismatch)");
        }
        else if (moduleUnsafeAccessorState[index] == ModuleAccessorState.IlChanged)
        {
            sb.Append($"{m.Name}: 0 patches (auto-skipped on Barotrauma {runningVer}: {moduleSkipReasons[index]})");
        }
        else
        {
            sb.Append($"{m.Name}: {m.PatchedCount} patches ({m.GetSummary()})");
        }
    }

    internal static void SafeUnpatchAll(Harmony? harmony)
    {
        if (harmony == null) { return; }

        List<MethodBase> methods;
        try
        {
            methods = new List<MethodBase>(harmony.GetPatchedMethods());
        }
        catch (Exception ex)
        {
            LogWarning($"Failed enumerating patched methods for {harmony.Id}: {ex.Message}");
            try
            {
                harmony.UnpatchSelf();
            }
            catch (Exception fallbackEx)
            {
                LogWarning($"Fallback UnpatchSelf failed for {harmony.Id}: {fallbackEx.Message}");
            }
            return;
        }

        string id = harmony.Id;
        for (int i = 0; i < methods.Count; i++)
        {
            MethodBase? method = methods[i];
            if (method == null) { continue; }
            try
            {
                harmony.Unpatch(method, HarmonyPatchType.All, id);
            }
            catch (Exception ex)
            {
                string methodName = method.DeclaringType != null
                    ? $"{method.DeclaringType.Name}.{method.Name}"
                    : method.Name;
                LogWarning($"Failed unpatching {methodName} ({id}): {ex.Message}");
            }
        }
    }

    internal static void LogWarning(string msg)
    {
        try
        {
            ConsoleService?.AddWarning($"{DisplayName}: {msg}");
        }
        catch
        {
        }
    }

#if CLIENT
    private static void LogError(string msg, Exception ex)
    {
        try
        {
            ConsoleService?.ThrowError($"{DisplayName}: {msg}", ex);
        }
        catch
        {
        }
    }
#endif

    public void Init()
    {
        Volatile.Write(ref activationState, (int)ActivationState.NotLoaded);
        triedLateLuaCsBind = false;
        lastRoundRunning = false;
        ConsoleService = PluginServiceProvider.GetService<IDebugConsole>();
        HarmonyProvider = PluginServiceProvider.GetService<IHarmonyProvider>();
        HookService = PluginServiceProvider.GetService<ISimpleHookService>();

        luaCsHarmony = new Harmony("BaroTurbo.LuaCsFastPath");
        vanillaHarmony = new Harmony("BaroTurbo.VanillaFastPaths");
#if CLIENT
        uiHarmony = new Harmony("BaroTurbo.SettingsUi");
#endif

        HookService.RegisterHook<PluginOnPreUpdateDelegate>(OnPreUpdate);
        HookService.RegisterHook<PluginOnPostUpdateDelegate>(PerfProfiler.OnPostUpdate);
#if CLIENT
        HookService.RegisterHook<PluginOnPostUpdateDelegate>(ClientMemoryOpt.OnPostUpdate);
        HookService.RegisterHook<PluginHandleEscapeKeyDelegate>(ClientPauseMenuSettingsUi.HandleEscapeKey);
#endif

#if CLIENT
        CommandFlags flags = CommandFlags.DoNotRelayToServer;
#else
        CommandFlags flags = CommandFlags.None;
#endif

        ConsoleService.RegisterCommand(
            command: BetterPerformanceCommands.PerfCommandSpec,
            helpMessage: "bp_perf [seconds]: Profile Barotrauma Update, Items, Components, Characters, GC, and spike frames (default 3s).",
            flags: flags,
            onCommandExecuted: PerfProfiler.HandleCommand);

#if CLIENT
        ConsoleService.RegisterCommand(
            command: BetterPerformanceCommands.ConfigCommandSpec,
            helpMessage: "betterperf [help|on|off|force|status|reset|settings|modopts on|off|hudcache on|off|framelimit auto|off|N]: Configure Better Performance live or view help.",
            flags: flags,
            onCommandExecuted: HandleTurboCommand);
#else
        ConsoleService.RegisterCommand(
            command: BetterPerformanceCommands.ConfigCommandSpec,
            helpMessage: "betterperf [help|on|off|force|status|reset|modopts on|off]: Configure Better Performance optimizations live or view help.",
            flags: flags,
            onCommandExecuted: HandleTurboCommand);
        ConsoleService.RegisterCommand(
            command: "sv_betterperf|sv_bp",
            helpMessage: "sv_betterperf [help|on|off|force|status|reset|modopts on|off]: Run Better Performance command on the server and relay the response to your console.",
            flags: CommandFlags.None,
            onCommandExecuted: HandleTurboCommand,
            onCommandExecutedByClient: HandleServerTurboCommandByClient);
        ConsoleService.RegisterCommand(
            command: "sv_bp_perf|sv_bp_profile|sv_baroperf",
            helpMessage: "sv_bp_perf [seconds]: Profile the server (default 3s) and relay the report back to your console.",
            flags: CommandFlags.None,
            onCommandExecuted: PerfProfiler.HandleCommand,
            onCommandExecutedByClient: (client, _, args) => PerfProfiler.HandleCommandFromClient(client, args));
#endif

        ConsoleService?.NewMessage($"{DisplayName} {Version}: Native plugin initialized.", Color.LimeGreen);
    }

#if CLIENT
    private static bool IsClientStartupComplete() =>
        GameMain.Instance is { HasLoaded: true } &&
        ReferenceEquals(Thread.CurrentThread, GameMain.MainThread);
#endif

    public void OnContentLoaded()
    {
#if CLIENT
        if (!IsClientStartupComplete())
        {
            Interlocked.CompareExchange(
                ref activationState,
                (int)ActivationState.PendingMainThread,
                (int)ActivationState.NotLoaded);
            return;
        }
#endif
        if (Interlocked.CompareExchange(
                ref activationState,
                (int)ActivationState.Active,
                (int)ActivationState.NotLoaded) == (int)ActivationState.NotLoaded)
        {
            ActivatePluginContent();
        }
    }

    private static void ActivatePluginContent()
    {
        triedLateLuaCsBind = false;
#if CLIENT
        if (uiHarmony != null)
        {
            ClientPauseMenuSettingsUi.Apply(uiHarmony);
            BetterPerformanceCommands.ApplyClientConsolePermissionPatch(uiHarmony);
        }
#endif
        BetterPerformanceSettings.Apply(BetterPerformanceSettings.Load(), save: false);
#if CLIENT
        const string loadHint = "Use 'betterperf help' or open ESC -> Better Performance.";
#else
        const string loadHint = "Use 'betterperf help' or 'sv_betterperf help'.";
#endif
        ConsoleService?.NewMessage(
            $"{DisplayName} {Version} loaded (Active={(TurboEnabled ? "ON" : "OFF")} | {LuaCsFastPath.BindStatus} | Vanilla={VanillaFastPaths.PatchedCount} | Modules={GetModulePatchedCount()} patches). {loadHint}",
            Color.LimeGreen);
    }

    internal static bool VerifyModuleUnsafeAccessors(ITurboModule module)
    {
        if (VerifyTypeUnsafeAccessors(module.GetType(), out _, out string? detail))
        {
            return true;
        }

        LogWarning($"Skipping {module.Name} due to Barotrauma version mismatch ({detail}).");
        return false;
    }

    internal static bool VerifyTypeUnsafeAccessors(Type moduleType, out int validatedCount, out string? failureDetail)
    {
        validatedCount = 0;
        failureDetail = null;

        try
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
            MethodInfo[] methods = moduleType.GetMethods(flags);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                UnsafeAccessorAttribute? attr = m.GetCustomAttribute<UnsafeAccessorAttribute>(inherit: false);
                if (attr == null || m.IsGenericMethodDefinition)
                {
                    continue;
                }

                try
                {
                    RuntimeHelpers.PrepareMethod(m.MethodHandle);
                }
                catch (Exception ex)
                {
                    string target = string.IsNullOrEmpty(attr.Name)
                        ? $"{m.Name} ({attr.Kind})"
                        : $"{m.Name} -> {attr.Kind}:{attr.Name}";
                    failureDetail = $"{target}: {ex.GetType().Name}: {ex.Message}";
                    return false;
                }

                validatedCount++;
            }

            return true;
        }
        catch (Exception ex)
        {
            failureDetail = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static int GetModulePatchedCount()
    {
        int total = 0;
        for (int i = 0; i < modules.Length; i++)
        {
            total += modules[i].PatchedCount;
        }
        return total;
    }

    internal static void NotifyRoundBoundary()
    {
        ThirdPartyModFingerprintGuard.ResetSkippedForRound();
        PerfProfiler.OnRoundBoundary();
        VanillaFastPaths.OnRoundBoundary();
        for (int i = 0; i < modules.Length; i++)
        {
            if (moduleUnsafeAccessorState[i] != ModuleAccessorState.Passed) { continue; }
            modules[i].OnRoundBoundary();
        }
#if CLIENT
        ClientPauseMenuSettingsUi.OnRoundBoundary();
#endif
    }

    private static void OnPreUpdate(float deltaTime)
    {
        int state = Volatile.Read(ref activationState);
        if (state == (int)ActivationState.Disposed || state == (int)ActivationState.NotLoaded)
        {
            return;
        }
#if CLIENT
        if (GameMain.Instance is not { HasLoaded: true })
        {
            return;
        }
        if (state == (int)ActivationState.PendingMainThread)
        {
            if (Interlocked.CompareExchange(
                    ref activationState,
                    (int)ActivationState.Active,
                    (int)ActivationState.PendingMainThread) != (int)ActivationState.PendingMainThread)
            {
                return;
            }
            try
            {
                ActivatePluginContent();
            }
            catch (Exception ex)
            {
                LogError("Failed to activate plugin content", ex);
            }
        }
#endif

        bool roundRunning = GameMain.GameSession is { IsRunning: true };
        if (roundRunning != lastRoundRunning)
        {
            lastRoundRunning = roundRunning;
            NotifyRoundBoundary();
#if SERVER
            if (roundRunning)
            {
                SendServerRoundStartBanner();
            }
#endif
        }

        if (!LuaCsFastPath.IsBound && !triedLateLuaCsBind && luaCsHarmony != null)
        {
            triedLateLuaCsBind = true;
            LuaCsFastPath.TryBind(luaCsHarmony);
            LuaCsFastPath.Enabled = TurboEnabled;
        }

        LuaCsFastPath.OnTick(roundRunning);
        HomeAndHarborOpt.OnTick(roundRunning);

#if CLIENT
        ClientDrawMapAndHudCacheOpt.NotifySimTick();
        ClientPauseMenuSettingsUi.OnTick();
#endif

        PerfProfiler.OnPreUpdate(deltaTime);
    }

    internal static void SetTurboEnabled(bool enable, bool quiet = false)
    {
        TurboEnabled = enable;

        if (enable)
        {
            ThirdPartyModFingerprintGuard.ResetSkipped();
        }

        if (luaCsHarmony != null)
        {
            if (!LuaCsFastPath.IsBound)
            {
                LuaCsFastPath.TryBind(luaCsHarmony);
            }
            LuaCsFastPath.Enabled = enable;
            if (enable)
            {
                LuaCsFastPath.MarkDirty();
            }
        }

        if (vanillaHarmony != null)
        {
            if (enable)
            {
                bool checkIl = !forceIgnoreVersionFingerprints &&
                    !VanillaMethodFingerprintGuard.IsExactTargetGameVersion() &&
                    VanillaMethodFingerprintGuard.ExpectedHashes.Count > 0;
                ApplyVanillaAndModules(vanillaHarmony, checkIl, VanillaMethodFingerprintGuard.ExpectedHashes);
            }
            else
            {
                if (VanillaFastPaths.IsPatched || GetModulePatchedCount() > 0)
                {
                    SafeUnpatchAll(vanillaHarmony);
                    VanillaFastPaths.ResetPatchState();
                }
                for (int i = 0; i < modules.Length; i++)
                {
                    if (moduleUnsafeAccessorState[i] != ModuleAccessorState.Passed) { continue; }
                    modules[i].OnUnpatched();
                }
            }
        }

        if (!enable)
        {
            ThirdPartyModFingerprintGuard.ResetSkipped();
        }

        if (!quiet)
        {
            ConsoleService?.NewMessage(
                $"{DisplayName}: {(enable ? "ON" : "OFF")} | LuaCs: {LuaCsFastPath.BindStatus} | Vanilla: {VanillaFastPaths.PatchedCount} | Modules: {GetModulePatchedCount()} patches",
                enable ? Color.LimeGreen : Color.Yellow);
        }
    }

    internal static void ApplyVanillaAndModules(
        Harmony harmony,
        bool checkIlFingerprints,
        IReadOnlyDictionary<string, ulong> expectedHashes)
    {
        Version runningVersion = VanillaMethodFingerprintGuard.GetRunningGameVersion();
        vanillaFastPathsSkippedByIl = false;
        vanillaFastPathsSkipReason = null;

        VanillaFastPaths.Apply(harmony);
        if (checkIlFingerprints &&
            !VanillaMethodFingerprintGuard.VerifyOwnerPrefixFingerprints(
                harmony,
                typeof(VanillaFastPaths),
                expectedHashes,
                out string? vfpMismatch))
        {
            VanillaMethodFingerprintGuard.UnpatchOwnerFromHarmony(harmony, typeof(VanillaFastPaths));
            VanillaFastPaths.ResetPatchState();
            vanillaFastPathsSkippedByIl = true;
            vanillaFastPathsSkipReason = vfpMismatch;
            LogWarning($"Barotrauma {runningVersion} changed {vfpMismatch}; auto-skipped VanillaFastPaths.");
        }

        for (int i = 0; i < modules.Length; i++)
        {
            ModuleAccessorState state = moduleUnsafeAccessorState[i];
            if (state == ModuleAccessorState.IlChanged && !checkIlFingerprints)
            {
                state = ModuleAccessorState.Passed;
                moduleUnsafeAccessorState[i] = state;
                moduleSkipReasons[i] = null;
            }
            if (state == ModuleAccessorState.Unchecked)
            {
                state = VerifyModuleUnsafeAccessors(modules[i])
                    ? ModuleAccessorState.Passed
                    : ModuleAccessorState.Mismatch;
                moduleUnsafeAccessorState[i] = state;
            }
            if (state != ModuleAccessorState.Passed)
            {
                continue;
            }

            modules[i].Apply(harmony);
            if (checkIlFingerprints &&
                !VanillaMethodFingerprintGuard.VerifyOwnerPrefixFingerprints(
                    harmony,
                    modules[i].GetType(),
                    expectedHashes,
                    out string? modMismatch,
                    modules[i].GetExtraFingerprintedMethods()))
            {
                VanillaMethodFingerprintGuard.UnpatchOwnerFromHarmony(harmony, modules[i].GetType());
                modules[i].OnUnpatched();
                moduleUnsafeAccessorState[i] = ModuleAccessorState.IlChanged;
                moduleSkipReasons[i] = modMismatch;
                LogWarning($"Barotrauma {runningVersion} changed {modMismatch}; auto-skipped {modules[i].Name}.");
            }
        }
    }

    internal static IEnumerable<MethodBase> CollectExtraFingerprintedMethods()
    {
        for (int i = 0; i < modules.Length; i++)
        {
            IEnumerable<MethodBase>? extra = modules[i].GetExtraFingerprintedMethods();
            if (extra == null) { continue; }
            foreach (MethodBase m in extra)
            {
                if (m != null) { yield return m; }
            }
        }
    }

#if SERVER
    internal static void SendToClientConsole(Client? client, string message, Color color)
    {
        GameServer? server = GameMain.Server;
        if (server == null || client == null || string.IsNullOrEmpty(message)) { return; }
        if (server.ConnectedClients == null || !server.ConnectedClients.Contains(client)) { return; }

        const int MaxChunkChars = 600;
        if (message.Length <= MaxChunkChars)
        {
            server.SendConsoleMessage(message, client, color);
            return;
        }

        var chunk = new StringBuilder(MaxChunkChars);
        int start = 0;
        while (start < message.Length)
        {
            int nl = message.IndexOf('\n', start);
            int lineEnd = nl >= 0 ? nl : message.Length;
            int lineLen = lineEnd - start;
            if (lineLen > 0 && message[start + lineLen - 1] == '\r')
            {
                lineLen--;
            }

            if (lineLen > MaxChunkChars)
            {
                if (chunk.Length > 0)
                {
                    server.SendConsoleMessage(chunk.ToString(), client, color);
                    chunk.Clear();
                }
                int pos = start;
                int end = start + lineLen;
                while (pos < end)
                {
                    int take = Math.Min(MaxChunkChars, end - pos);
                    server.SendConsoleMessage(message.Substring(pos, take), client, color);
                    pos += take;
                }
            }
            else
            {
                int needed = chunk.Length > 0 ? lineLen + 1 : lineLen;
                if (chunk.Length > 0 && chunk.Length + needed > MaxChunkChars)
                {
                    server.SendConsoleMessage(chunk.ToString(), client, color);
                    chunk.Clear();
                }
                if (chunk.Length > 0)
                {
                    chunk.Append('\n');
                }
                if (lineLen > 0)
                {
                    chunk.Append(message, start, lineLen);
                }
            }

            start = nl >= 0 ? nl + 1 : message.Length;
        }

        if (chunk.Length > 0)
        {
            server.SendConsoleMessage(chunk.ToString(), client, color);
        }
    }

    private static void SendServerRoundStartBanner()
    {
        GameServer? server = GameMain.Server;
        NetworkConnection? ownerConn = server?.OwnerConnection;
        if (server == null || ownerConn == null || server.ConnectedClients == null) { return; }

        Client? ownerClient = null;
        for (int i = 0; i < server.ConnectedClients.Count; i++)
        {
            Client c = server.ConnectedClients[i];
            if (c != null && c.Connection == ownerConn)
            {
                ownerClient = c;
                break;
            }
        }
        if (ownerClient == null) { return; }

        string banner = $"[SV] {DisplayName} {Version} active (Active={(TurboEnabled ? "ON" : "OFF")} | LuaCs={LuaCsFastPath.BindStatus} | Vanilla={VanillaFastPaths.PatchedCount} | Modules={GetModulePatchedCount()} patches). Use 'sv_betterperf help' or 'sv_bp_perf 5'.";
        server.SendConsoleMessage(banner, ownerClient, Color.LimeGreen);
    }

    private static void HandleServerTurboCommandByClient(Client client, Vector2 cursorPos, string[] args)
    {
        if (!IsActivated)
        {
            ConsoleService?.NewMessage(InitializingMessage, Color.Yellow);
            SendToClientConsole(client, "[SV] " + InitializingMessage, Color.Yellow);
            return;
        }
        string reply = BetterPerformanceCommands.Execute(args, out Color color);
        ConsoleService?.NewMessage(reply, color);
        SendToClientConsole(client, "[SV] " + reply, color);
    }
#endif

    private static void HandleTurboCommand(string[] args)
    {
        if (!IsActivated)
        {
            ConsoleService?.NewMessage(InitializingMessage, Color.Yellow);
            return;
        }
        string reply = BetterPerformanceCommands.Execute(args, out Color color);
        ConsoleService?.NewMessage(reply, color);
    }

    public void Dispose()
    {
        int prevState = Interlocked.Exchange(ref activationState, (int)ActivationState.Disposed);
        if (prevState == (int)ActivationState.Disposed) { return; }

        BetterPerformanceSettings.ClearSubscribers();
        PerfProfiler.StopAndCleanup();
        if (prevState == (int)ActivationState.Active)
        {
            SafeUnpatchAll(vanillaHarmony);
            VanillaFastPaths.ResetPatchState();
            for (int i = 0; i < modules.Length; i++)
            {
                try
                {
                    modules[i].OnUnpatched();
                }
                catch (Exception ex)
                {
                    LogWarning($"{modules[i].Name} cleanup failed during unload: {ex.Message}");
                }
            }
            HomeAndHarborOpt.ClearUnloadTracking();
            Array.Clear(moduleUnsafeAccessorState, 0, moduleUnsafeAccessorState.Length);
            Array.Clear(moduleSkipReasons, 0, moduleSkipReasons.Length);
            vanillaFastPathsSkippedByIl = false;
            vanillaFastPathsSkipReason = null;
            forceIgnoreVersionFingerprints = false;
            ThirdPartyModFingerprintGuard.ForceIgnoreFingerprints = false;
            ThirdPartyModFingerprintGuard.Enabled = true;
            ThirdPartyModFingerprintGuard.ResetSkipped();
            SafeUnpatchAll(luaCsHarmony);
            LuaCsFastPath.OnUnpatched();
            ThirdPartyModFingerprintGuard.ClearCaches();
#if CLIENT
            SafeUnpatchAll(uiHarmony);
            BetterPerformanceCommands.OnClientConsolePermissionUnpatched();
            try
            {
                ClientPauseMenuSettingsUi.OnUnpatched();
            }
            catch (Exception ex)
            {
                LogWarning($"ClientPauseMenuSettingsUi cleanup failed during unload: {ex.Message}");
            }
#endif
        }

        vanillaHarmony = null;
        luaCsHarmony = null;
#if CLIENT
        uiHarmony = null;
#endif
        ConsoleService = null;
        HarmonyProvider = null!;
        HookService = null!;
        lastRoundRunning = false;
        triedLateLuaCsBind = false;
    }
}
