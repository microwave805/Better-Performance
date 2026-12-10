using System;
#if CLIENT
using System.Collections.Generic;
using System.Reflection;
#endif
using System.Text;
#if CLIENT
using Barotrauma;
using Barotrauma.Networking;
using HarmonyLib;
#endif
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal static class BetterPerformanceCommands
{
    internal static readonly string[] PerfCommandAliases = { "bp_perf", "bp_profile", "baroperf" };
    internal static readonly string[] ConfigCommandAliases = { "betterperf", "bp" };
    internal static readonly string PerfCommandSpec = string.Join("|", PerfCommandAliases);
    internal static readonly string ConfigCommandSpec = string.Join("|", ConfigCommandAliases);

#if CLIENT
    private static readonly HashSet<string> ClientLocalAllowedCommands = CreateClientLocalAllowedCommands();
    private static bool consolePermPatched;

    private static HashSet<string> CreateClientLocalAllowedCommands()
    {
        var set = new HashSet<string>(PerfCommandAliases.Length + ConfigCommandAliases.Length, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < PerfCommandAliases.Length; i++) { set.Add(PerfCommandAliases[i]); }
        for (int i = 0; i < ConfigCommandAliases.Length; i++) { set.Add(ConfigCommandAliases[i]); }
        return set;
    }

    internal static void ApplyClientConsolePermissionPatch(Harmony harmony)
    {
        if (consolePermPatched) { return; }
        try
        {
            Type? dcType = typeof(GameMain).Assembly.GetType("Barotrauma.DebugConsole");
            MethodInfo? mPermitted = dcType?.GetMethod(
                "IsCommandPermitted",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null,
                new[] { typeof(Identifier), typeof(GameClient) },
                null);
            if (mPermitted == null) { return; }
            harmony.Patch(
                mPermitted,
                postfix: new HarmonyMethod(typeof(BetterPerformanceCommands), nameof(Post_DebugConsole_IsCommandPermitted)));
            consolePermPatched = true;
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"Client console permission patch failed: {ex.Message}");
        }
    }

    internal static void OnClientConsolePermissionUnpatched()
    {
        consolePermPatched = false;
    }

    internal static bool IsClientLocalCommandAllowed(Identifier command)
    {
        string? value = command.Value;
        return !string.IsNullOrEmpty(value) && ClientLocalAllowedCommands.Contains(value);
    }

    private static void Post_DebugConsole_IsCommandPermitted(Identifier __0, ref bool __result)
    {
        if (!__result && IsClientLocalCommandAllowed(__0))
        {
            __result = true;
        }
    }
#endif

    internal static void PrintStatusToConsole()
    {
        string text = BuildStatusText();
        BaroTurboPlugin.ConsoleService?.NewMessage(text, Color.Cyan);
    }

    internal static string Execute(string[]? args, out Color color)
    {
        if (args == null || args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            color = Color.Cyan;
            return BuildStatusText();
        }

        string arg = args[0].Trim().ToLowerInvariant();
        switch (arg)
        {
            case "help":
            case "?":
            case "-h":
            case "--help":
                color = Color.Cyan;
                return BuildHelpText();

            case "status":
                color = Color.Cyan;
                return BuildStatusText();

            case "on":
            case "1":
            case "true":
                BetterPerformanceSettings.SetOptimizationsEnabled(true);
                color = Color.LimeGreen;
                return FormatToggleSummary("ON");

            case "force":
                BetterPerformanceSettings.SetOptimizationsEnabled(true, forceIgnoreFingerprints: true);
                color = Color.Orange;
                return FormatToggleSummary("FORCE ON (IL and mod hash checks bypassed)");

            case "off":
            case "0":
            case "false":
                BetterPerformanceSettings.SetOptimizationsEnabled(false);
                color = Color.Yellow;
                return FormatToggleSummary("OFF");

            case "reset":
                BaroTurboPlugin.ResetAllCounters();
                color = Color.Cyan;
                return $"{BaroTurboPlugin.DisplayName}: Counters reset.";

            case "modopts":
            case "thirdparty":
            case "modguards":
                return HandleModOptsCommand(args, out color);

#if CLIENT
            case "settings":
            case "gui":
            case "menu":
                return HandleSettingsGuiCommand(out color);

            case "hudcache":
                return HandleHudCacheCommand(args, out color);

            case "framelimit":
            case "fpslimit":
            case "fpscap":
                return HandleFrameLimitCommand(args, out color);
#endif

            default:
                color = Color.OrangeRed;
                return $"{BaroTurboPlugin.DisplayName}: Unknown subcommand '{args[0]}'. Use 'betterperf help'.";
        }
    }

    private static bool TryParseOnOff(string arg, out bool enabled)
    {
        switch (arg.Trim().ToLowerInvariant())
        {
            case "on":
            case "1":
            case "true":
                enabled = true;
                return true;
            case "off":
            case "0":
            case "false":
                enabled = false;
                return true;
            default:
                enabled = false;
                return false;
        }
    }

    private static string HandleModOptsCommand(string[] args, out Color color)
    {
        if (args.Length >= 2 && TryParseOnOff(args[1], out bool enabled))
        {
            BetterPerformanceSettings.SetThirdPartyModOptimizationsEnabled(enabled);
            if (enabled)
            {
                color = Color.LimeGreen;
                string hhStatus = !BaroTurboPlugin.TurboEnabled
                    ? "Inactive (optimizations OFF)"
                    : HomeAndHarborOpt.IsDlcBound
                        ? $"Bound({HomeAndHarborOpt.BoundPatchCount})"
                        : "Not loaded";
                return $"{BaroTurboPlugin.DisplayName}: ThirdPartyModOpts=ON | LuaCs: {LuaCsFastPath.BindStatus} | HomeAndHarbor={hhStatus}";
            }

            color = Color.Yellow;
            return $"{BaroTurboPlugin.DisplayName}: ThirdPartyModOpts=OFF (third-party mod and DLC shortcuts disabled)";
        }

        color = Color.Cyan;
        return $"{BaroTurboPlugin.DisplayName}: ThirdPartyModOpts={(ThirdPartyModFingerprintGuard.Enabled ? "ON" : "OFF")} (auto-skipped={ThirdPartyModFingerprintGuard.GetSkippedCount()}). Usage: betterperf modopts on|off";
    }

    private static string FormatToggleSummary(string stateLabel)
    {
        RuntimeStatusSnapshot snap = BaroTurboPlugin.GetRuntimeStatusSnapshot();
        return $"{BaroTurboPlugin.DisplayName}: {stateLabel} | LuaCs: {LuaCsFastPath.BindStatus} | Vanilla: {snap.VanillaPatchedCount} | Modules: {snap.ModulePatchedCount} patches";
    }

#if CLIENT
    private static string HandleSettingsGuiCommand(out Color color)
    {
        if (ClientPauseMenuSettingsUi.TryOpenFromConsole(out string reason))
        {
            color = Color.LimeGreen;
            return $"{BaroTurboPlugin.DisplayName}: Opened settings GUI. Close F3 console to interact.";
        }

        color = Color.Yellow;
        return $"{BaroTurboPlugin.DisplayName}: {reason}";
    }

    private static string HandleHudCacheCommand(string[] args, out Color color)
    {
        if (args.Length >= 2 && TryParseOnOff(args[1], out bool enabled))
        {
            BetterPerformanceSettings.SetHudCacheEnabled(enabled);
            if (enabled)
            {
                color = Color.LimeGreen;
                return $"{BaroTurboPlugin.DisplayName}: {ClientDrawMapAndHudCacheOpt.GetHudCacheBrief()}";
            }

            color = Color.Yellow;
            return $"{BaroTurboPlugin.DisplayName}: HudCache=OFF";
        }

        color = Color.Cyan;
        return $"{BaroTurboPlugin.DisplayName}: {ClientDrawMapAndHudCacheOpt.GetHudCacheBrief()}. Usage: betterperf hudcache on|off";
    }

    private static string HandleFrameLimitCommand(string[] args, out Color color)
    {
        if (args.Length >= 2)
        {
            if (ClientFrameLimitOpt.TryParseFrameLimitMode(args[1], out int parsedMode) &&
                BetterPerformanceSettings.TrySetFrameLimitMode(parsedMode))
            {
                color = Color.LimeGreen;
                return $"{BaroTurboPlugin.DisplayName}: {ClientFrameLimitOpt.GetFrameLimitBrief()}";
            }

            color = Color.OrangeRed;
            return $"{BaroTurboPlugin.DisplayName}: Invalid framelimit '{args[1]}'. Usage: auto | off | <{ClientFrameLimitOpt.MinCustomFps}..{ClientFrameLimitOpt.MaxCustomFps}>. Current: {ClientFrameLimitOpt.GetFrameLimitBrief()}";
        }

        color = Color.Cyan;
        return $"{BaroTurboPlugin.DisplayName}: {ClientFrameLimitOpt.GetFrameLimitBrief()}. Usage: betterperf framelimit auto|off|<{ClientFrameLimitOpt.MinCustomFps}..{ClientFrameLimitOpt.MaxCustomFps}>";
    }
#endif

    private static string BuildHelpText()
    {
        var sb = new StringBuilder(512);
        sb.Append($"{BaroTurboPlugin.DisplayName} {BaroTurboPlugin.Version} Commands:\n");
        sb.Append("  betterperf help                     Show this command reference (alias: bp)\n");
        sb.Append("  betterperf on | off                 Toggle optimizations live and save setting\n");
        sb.Append("  betterperf modopts on | off         Toggle third-party mod and DLC optimizations and save\n");
        sb.Append("  betterperf status                   Show active patches and live hit counters\n");
        sb.Append("  betterperf reset                    Reset live hit counters\n");
#if CLIENT
        sb.Append("  betterperf settings                 Open the Better Performance settings GUI\n");
        sb.Append("  betterperf hudcache on | off        Toggle HUD draw caching and save setting\n");
        sb.Append($"  betterperf framelimit auto|off|<N>  Set frame rate limit ({ClientFrameLimitOpt.MinCustomFps}..{ClientFrameLimitOpt.MaxCustomFps}) and save\n");
#endif
        sb.Append("  betterperf force                    Bypass IL and mod hash skips after a game or mod update\n");
#if CLIENT
        sb.Append("  bp_perf [seconds]                   Profile client Update, Draw, and GC (aliases: bp_profile, baroperf)\n");
        sb.Append("  ESC Menu -> Better Performance      Open the in-game settings GUI");
#else
        sb.Append("  bp_perf [seconds]                   Profile server ticks and GC (aliases: bp_profile, baroperf)\n");
        sb.Append("  sv_betterperf <subcommand>          Run any command above remotely from client console (alias: sv_bp)\n");
        sb.Append("  sv_bp_perf [seconds]                Profile server remotely from client console (aliases: sv_bp_profile, sv_baroperf)");
#endif
        return sb.ToString();
    }

    private static string BuildStatusText()
    {
        var sb = new StringBuilder(512);
#if CLIENT
        sb.Append($"{BaroTurboPlugin.DisplayName} {BaroTurboPlugin.Version}: {(BaroTurboPlugin.TurboEnabled ? "ON" : "OFF")} (RoundActive={LuaCsFastPath.RoundActive}, ModOpts={(ThirdPartyModFingerprintGuard.Enabled ? "ON" : "OFF")}, HudCache={(ClientDrawMapAndHudCacheOpt.HudCacheEnabled ? "ON" : "OFF")}, {ClientFrameLimitOpt.GetFrameLimitBrief()})\n")
#else
        sb.Append($"{BaroTurboPlugin.DisplayName} {BaroTurboPlugin.Version}: {(BaroTurboPlugin.TurboEnabled ? "ON" : "OFF")} (RoundActive={LuaCsFastPath.RoundActive}, ModOpts={(ThirdPartyModFingerprintGuard.Enabled ? "ON" : "OFF")})\n")
#endif
          .Append($"  LuaCsFastPath: {LuaCsFastPath.BindStatus} (Enabled={LuaCsFastPath.Enabled})\n")
          .Append($"    {LuaCsFastPath.GetSubscriberSummary()}\n")
          .Append($"    Skipped total: sendSignal={LuaCsFastPath.SkippedSendSignal:N0}, statusEffect={LuaCsFastPath.SkippedStatusEffect:N0}, afflictionUpd={LuaCsFastPath.SkippedAfflictionUpdate:N0}, gapO2={LuaCsFastPath.SkippedGapOxygen:N0}, rawNet={LuaCsFastPath.SkippedRawNetMsg:N0}, other={LuaCsFastPath.SkippedOtherEvents:N0}\n");

        BaroTurboPlugin.AppendPatchStatusLines(sb);
        return sb.ToString();
    }
}
