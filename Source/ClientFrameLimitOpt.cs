#if CLIENT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class ClientFrameLimitOpt : ITurboModule
{
    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private const int DefaultGameFrameLimit = 300;
    private const double HybridSleepThresholdSeconds = 0.002;

#if WINDOWS
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "FixRazerCortex")]
    private static extern void CallGameMainFixRazerCortex(GameMain gameMain);

    private static bool razerCortexLoaded;
#endif
    private static bool gameMainDrawTranspilerApplied;

    private static bool patched;
    private static int patchedCount;

    internal const int AutoMode = -1;
    internal const int UncappedMode = 0;
    internal const int MinCustomFps = 1;
    internal const int MaxCustomFps = 10000;
    internal const int RecommendedMaxFps = 800;

    internal static int FrameLimitOverrideMode { get; private set; } = AutoMode;
    internal static long FrameLimitWaitTicks;
    internal static long FrameLimitWaitCalls;
    internal static long SkippedRazerCortexFixes;

    public string Name => "ClientFrameLimitOpt";
    public int PatchedCount => patchedCount;

    internal static bool IsValidFrameLimitMode(int mode)
    {
        return mode == AutoMode || mode == UncappedMode || (mode >= MinCustomFps && mode <= MaxCustomFps);
    }

    internal static bool TryParseFrameLimitMode(string? arg, out int mode)
    {
        mode = FrameLimitOverrideMode;
        if (string.IsNullOrWhiteSpace(arg))
        {
            return false;
        }

        string trimmed = arg.Trim().ToLowerInvariant();
        if (trimmed == "auto" || trimmed == "default" || trimmed == "-1")
        {
            mode = AutoMode;
            return true;
        }
        if (trimmed == "off" || trimmed == "0" || trimmed == "uncapped" || trimmed == "unlimited" || trimmed == "none")
        {
            mode = UncappedMode;
            return true;
        }
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fps) &&
            fps >= MinCustomFps &&
            fps <= MaxCustomFps)
        {
            mode = fps;
            return true;
        }

        return false;
    }

    internal static bool TrySetFrameLimitMode(int mode)
    {
        if (!IsValidFrameLimitMode(mode))
        {
            return false;
        }

        FrameLimitOverrideMode = mode;
        return true;
    }

    internal static string SetFrameLimitMode(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return GetFrameLimitBrief();
        }

        if (TryParseFrameLimitMode(arg, out int parsed) && TrySetFrameLimitMode(parsed))
        {
            return GetFrameLimitBrief();
        }

        return $"Invalid framelimit '{arg}'. Usage: auto | off | <{MinCustomFps}..{MaxCustomFps}>. Current: {GetFrameLimitBrief()}";
    }

    internal static string GetFrameLimitBrief()
    {
        int mode = FrameLimitOverrideMode;
        string modeDesc;
        if (mode < 0)
        {
            int cfg = Timing.FrameLimit;
            modeDesc = cfg == DefaultGameFrameLimit
                ? $"AUTO(game={RecommendedMaxFps},menu={DefaultGameFrameLimit})"
                : $"AUTO(cfg={cfg})";
        }
        else if (mode == 0)
        {
            modeDesc = "UNCAPPED";
        }
        else
        {
            modeDesc = $"{mode}fps";
        }

        double waitMs = FrameLimitWaitTicks * 1000.0 / Stopwatch.Frequency;
        return $"FrameLimit={modeDesc} [wait={waitMs:F1}ms/{FrameLimitWaitCalls:N0}]";
    }

#if WINDOWS
    private static bool DetectRazerCortexLoaded()
    {
        try
        {
            using Process proc = Process.GetCurrentProcess();
            ProcessModuleCollection modules = proc.Modules;
            for (int i = 0; i < modules.Count; i++)
            {
                string? name = modules[i]?.ModuleName;
                if (string.IsNullOrEmpty(name)) { continue; }
                if (name.Contains("razer", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("cortex", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("k_fps", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return true;
        }
    }
#endif

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }
        int count = 0;

        try
        {
#if WINDOWS
            razerCortexLoaded = DetectRazerCortexLoaded();
#endif

            MethodInfo? mGameMainDraw = typeof(GameMain).GetMethod("Draw", AF, null, new[] { typeof(GameTime) }, null);
            if (mGameMainDraw != null)
            {
                gameMainDrawTranspilerApplied = false;
                harmony.Patch(mGameMainDraw, transpiler: new HarmonyMethod(typeof(ClientFrameLimitOpt), nameof(Transpile_GameMain_Draw)));
                if (gameMainDrawTranspilerApplied) { count++; }
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientFrameLimitOpt bind failed: {ex.Message}");
        }

        patchedCount = count;
        patched = count > 0;
    }

    public void OnRoundBoundary()
    {
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
#if WINDOWS
        razerCortexLoaded = false;
#endif
        gameMainDrawTranspilerApplied = false;
    }

    public void ResetCounters()
    {
        FrameLimitWaitTicks = 0;
        FrameLimitWaitCalls = 0;
        SkippedRazerCortexFixes = 0;
    }

    public string GetSummary()
    {
        return $"{GetFrameLimitBrief()}, skipRazer={SkippedRazerCortexFixes:N0}";
    }

#if WINDOWS
    internal static void FixRazerCortexIfNeeded(GameMain gameMain)
    {
        if (!razerCortexLoaded)
        {
            SkippedRazerCortexFixes++;
            return;
        }
        CallGameMainFixRazerCortex(gameMain);
    }
#endif

    internal static void ApplySmartFrameLimit(GameMain gameMain, Stopwatch sw, double deltaTime)
    {
        if (GameSettings.CurrentConfig.Graphics.VSync)
        {
            return;
        }

        int mode = FrameLimitOverrideMode;
        int effectiveLimit;
        if (mode == 0)
        {
            return;
        }
        if (mode > 0)
        {
            effectiveLimit = mode;
        }
        else
        {
            int cfgLimit = Timing.FrameLimit;
            if (cfgLimit <= 0)
            {
                return;
            }
            if (cfgLimit == DefaultGameFrameLimit &&
                !gameMain.LoadingScreenOpen &&
                ReferenceEquals(Screen.Selected, GameMain.GameScreen))
            {
                effectiveLimit = RecommendedMaxFps;
            }
            else
            {
                effectiveLimit = cfgLimit;
            }
        }

        double step = 1.0 / effectiveLimit;
        double remaining = step - (sw.Elapsed.TotalSeconds + deltaTime);
        if (remaining <= 0.0)
        {
            return;
        }

        long waitStart = Stopwatch.GetTimestamp();
        FrameLimitWaitCalls++;

        while (true)
        {
            if (remaining > HybridSleepThresholdSeconds)
            {
                Thread.Sleep(1);
            }
            else if (remaining > 0.0001)
            {
                Thread.SpinWait(64);
            }
            else
            {
                Thread.SpinWait(8);
            }

            remaining = step - (sw.Elapsed.TotalSeconds + deltaTime);
            if (remaining <= 0.0)
            {
                break;
            }
        }

        FrameLimitWaitTicks += Stopwatch.GetTimestamp() - waitStart;
    }

    private static IEnumerable<CodeInstruction> Transpile_GameMain_Draw(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mGetFrameLimit = typeof(Timing).GetProperty(nameof(Timing.FrameLimit), AF)?.GetGetMethod(true);
        MethodInfo? mThreadSleep = typeof(Thread).GetMethod(nameof(Thread.Sleep), AF, null, new[] { typeof(int) }, null);
        FieldInfo? fPerfCounter = typeof(GameMain).GetField(nameof(GameMain.PerformanceCounter), AF);
        MethodInfo? mFrameLimitHelper = typeof(ClientFrameLimitOpt).GetMethod(nameof(ApplySmartFrameLimit), AF);

        bool limitEdited = false;

#if WINDOWS
        MethodInfo? mFixRazer = typeof(GameMain).GetMethod("FixRazerCortex", AF, null, Type.EmptyTypes, null);
        MethodInfo? mFixRazerHelper = typeof(ClientFrameLimitOpt).GetMethod(nameof(FixRazerCortexIfNeeded), AF);
        bool razerEdited = false;

        if (mFixRazer != null && mFixRazerHelper != null)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Calls(mFixRazer))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = mFixRazerHelper;
                    razerEdited = true;
                    break;
                }
            }
        }
#endif

        if (mGetFrameLimit != null && mThreadSleep != null && fPerfCounter != null && mFrameLimitHelper != null)
        {
            int startIdx = -1;
            int endIdx = -1;
            bool sawSleep = false;

            for (int i = 0; i < list.Count; i++)
            {
                if (startIdx < 0 && list[i].Calls(mGetFrameLimit))
                {
                    startIdx = i;
                }
                else if (startIdx >= 0)
                {
                    if (list[i].Calls(mThreadSleep))
                    {
                        sawSleep = true;
                    }
                    else if (sawSleep && list[i].opcode == OpCodes.Ldsfld && Equals(list[i].operand, fPerfCounter))
                    {
                        endIdx = i - 1;
                        break;
                    }
                }
            }

            if (startIdx >= 0 && endIdx > startIdx)
            {
                var rep = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldloc_0),
                    new CodeInstruction(OpCodes.Ldloc_1),
                    new CodeInstruction(OpCodes.Call, mFrameLimitHelper)
                };
                rep[0].labels.AddRange(list[startIdx].labels);
                list.RemoveRange(startIdx, endIdx - startIdx + 1);
                list.InsertRange(startIdx, rep);
                limitEdited = true;
            }
        }

#if WINDOWS
        gameMainDrawTranspilerApplied = razerEdited && limitEdited;
#else
        gameMainDrawTranspilerApplied = limitEdited;
#endif
        return list;
    }
}
#endif
