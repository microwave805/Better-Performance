using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;
#if CLIENT
using Barotrauma.Lights;
using Barotrauma.Particles;
using Microsoft.Xna.Framework.Graphics;
#endif

namespace BaroTurbo;

internal static class PerfProfiler
{
    internal static bool IsCapturing;

    internal enum SparsePhase : int
    {
        ExternalPre = 0,
        Hulls = 1,
        Structures = 2,
        Gaps = 3,
        Power = 4,
        PendingCond = 5,
        ActiveItems = 6,
        SpriteStates = 7,
        Spawner = 8,
        ExternalPost = 9,
        Count = 10
    }

    private enum CaptureState
    {
        Idle,
        Armed,
        BaselineUnhooked,
        Capturing
    }

    private sealed class BucketStats
    {
        public long Ticks;
        public long AllocBytes;
        public long Calls;
        public long OutpostTicks;
        public long OutpostCalls;
    }

    private struct ScopeTimer
    {
        public long Start;
        public long AllocStart;
        public int Depth;
    }

    private enum CharSubBucket : int
    {
        UpdateProjSpecific = 0,
        ApplyStatusEffects = 1,
        UpdateInvTransforms = 2,
        Control = 3,
        MustDeselect = 4,
        CharacterHealth = 5,
        Count = 6
    }

    private struct CharSubStats
    {
        public long Ticks;
        public long AllocBytes;
        public long Calls;
        public long OutpostTicks;
        public long OutpostAllocBytes;
    }

    internal struct CharSubHookState
    {
        public long StartTicks;
        public long StartAlloc;
        public byte Mode;
    }

    private static readonly string[] CharSubBucketNames =
    {
        "UpdateProjSpecific",
        "ApplyStatusEffects",
        "UpdateInvTransforms",
        "Control",
        "MustDeselect",
        "CharacterHealth",
    };

    private struct FrameSample
    {
        public int TickIndex;
        public long TotalTicks;
        public long GameScreenTicks;
        public long GameScreenAlloc;
        public long MapEntityTicks;
        public long MapEntityAlloc;
        public long ItemsLoopTicks;
        public long ItemsLoopAlloc;
        public long PoweredTicks;
        public long PoweredAlloc;
        public long SpriteStatesTicks;
        public long CharUpdateTicks;
        public long CharUpdateAlloc;
        public long HumanAiTicks;
        public long HumanAiAlloc;
        public long EnemyAiTicks;
        public long EnemyAiAlloc;
        public long CharHealthTicks;
        public long CharHealthAlloc;
        public long RagdollTicks;
        public long RagdollAlloc;
        public long WorldStepTicks;
        public long WorldStepAlloc;
        public long GameSessionTicks;
        public long GameSessionAlloc;
        public long StatusEffectTicks;
        public long StatusEffectAlloc;
        public long CharAnimTicks;
        public long CharAnimAlloc;
        public long LevelTicks;
        public long LevelAlloc;
        public long SubmarineTicks;
        public long SubmarineAlloc;
        public long DhdUpdateTicks;
        public long DhdUpdateAlloc;
#if CLIENT
        public long LightMgrTicks;
        public long LightMgrAlloc;
        public long ParticleMgrTicks;
        public long ParticleMgrAlloc;
        public long CameraTicks;
        public long CameraAlloc;
        public long AddToGuiTicks;
        public long AddToGuiAlloc;
        public long ClientAddToGuiTicks;
        public long ClientAddToGuiAlloc;
        public long DebugConsoleTicks;
        public long DebugConsoleAlloc;
        public long InputAndOverlayTicks;
        public long InputAndOverlayAlloc;
        public long SoundPlayerTicks;
        public long SoundPlayerAlloc;
#elif SERVER
        public long ServerNetTicks;
        public long ServerNetAlloc;
#endif
        public long ClientNetTicks;
        public long ClientNetAlloc;
        public long GuiTicks;
        public long GuiAlloc;
        public long SoundTicks;
        public long SoundAlloc;
        public long CoroutineTicks;
        public long CoroutineAlloc;
        public long LuaCsThinkTicks;
        public long LuaCsThinkAlloc;
        public long SteamTicks;
        public long SteamAlloc;
        public long TaskPoolTicks;
        public long TaskPoolAlloc;
        public long AllocBytes;
        public int Gc0;
        public int Gc1;
        public int Gc2;
    }

    private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;
    private const int UnhookedBaselineTicks = 60;
    private const int MaxDirectCompKinds = 32;

    private static readonly string[] SparsePhaseNames =
    {
        "ExternalPre",
        "Hulls",
        "Structures",
        "Gaps",
        "Power",
        "PendingCond",
        "ActiveItems",
        "SpriteStates",
        "Spawner",
        "ExternalPost",
    };

    private static CaptureState state = CaptureState.Idle;
    private static Harmony? profilerHarmony;
    private static int captureThreadId;
    private static int targetFrames = 180;
    private static int baselineCaptured = 0;
    private static int capturedFrames = 0;
    private static int patchedComponentMethodCount = 0;
    private static bool luaCsThinkPatched;
    private static bool dhdUpdatePatched;
    private static bool warmupPending;
    private static bool hasWarmupTick;
    private static long warmupTickTicks;
    private static long warmupTickAlloc;
    private static int warmupTickGc0, warmupTickGc1, warmupTickGc2;
    private static long captureWallStartTs;
    private static long captureWallEndTs;

    private static FrameSample[] baselineSamples = Array.Empty<FrameSample>();
    private static FrameSample[] frameSamples = Array.Empty<FrameSample>();
    private static FrameSample currentFrame;

    private static long preUpdateStart;
    private static long preUpdateAlloc;
    private static int preGc0, preGc1, preGc2;

    private static readonly Dictionary<string, BucketStats> componentBuckets = new(64, StringComparer.Ordinal);
    private static readonly Dictionary<string, BucketStats> prefabBuckets = new(256, StringComparer.Ordinal);
    private static readonly Dictionary<ActionType, BucketStats> itemSeBuckets = new(16);
    private static readonly Dictionary<ActionType, BucketStats> compSeBuckets = new(16);
    private static readonly Dictionary<Type, BucketStats> fallbackCompBuckets = new(64);

    private static readonly long[] sparsePhaseTicks = new long[(int)SparsePhase.Count];
    private static readonly long[] sparsePhaseAlloc = new long[(int)SparsePhase.Count];
    private static readonly long[] sparsePhaseCalls = new long[(int)SparsePhase.Count];

    private static readonly string?[] directCompNames = new string?[MaxDirectCompKinds];
    private static readonly long[] directCompTicks = new long[MaxDirectCompKinds];
    private static readonly long[] directCompAlloc = new long[MaxDirectCompKinds];
    private static readonly long[] directCompCalls = new long[MaxDirectCompKinds];

    private static long totalDirectItemSeTicks, totalDirectItemSeAlloc, totalDirectItemSeCalls;
    private static long totalDirectCompSeTicks, totalDirectCompSeAlloc, totalDirectCompSeCalls;
    private static long totalActiveCondTicks, totalActiveCondCalls;
    private static long totalClientSoundBlockTicks, totalClientSoundBlockAlloc, totalClientSoundBlockCalls;
    private static long totalFallbackCompTicks, totalFallbackCompAlloc, totalFallbackCompCalls;
    private static long totalLooseBodyWaterTicks, totalLooseBodyWaterAlloc, totalLooseBodyWaterCalls;

#if CLIENT
    private enum FixedEvtKind : int
    {
        Character = 0,
        Hull = 1,
        Structure = 2,
        Submarine = 3,
        Level = 4,
        LevelObjectManager = 5,
        EntitySpawner = 6,
        RespawnManager = 7,
        Plugin = 8,
        Count = 9
    }

    private enum NetSubPhase : int
    {
        IngameCampaign = 0,
        IngameLobbyToggle = 1,
        IngamePosChar = 2,
        IngamePosItem = 3,
        IngamePosSub = 4,
        IngameCharHealth = 5,
        IngameEvents = 6,
        IngameClientList = 7,
        IngameChat = 8,
        NetDecompress = 9,
        NetRomCopy = 10,
        NetSendIngame = 11,
        Count = 12
    }

    private struct NetHookState
    {
        public long StartTicks;
        public long StartAlloc;
        public int Tag;
    }

    private const int MaxItemEventBuckets = 256;

    private static readonly string[] FixedEvtNames =
    {
        "Evt:Character",
        "Evt:Hull",
        "Evt:Structure",
        "Evt:Submarine",
        "Evt:Level",
        "Evt:LevelObjectManager",
        "Evt:EntitySpawner",
        "Evt:RespawnManager",
        "Evt:Plugin",
    };

    private static readonly string[] NetSubPhaseNames =
    {
        "Ingame:Campaign",
        "Ingame:LobbyToggle",
        "Ingame:Pos:Char",
        "Ingame:Pos:Item",
        "Ingame:Pos:Sub",
        "Ingame:CharHealth",
        "Ingame:Events",
        "Ingame:ClientList",
        "Ingame:Chat",
        "Net:Decompress",
        "Net:RomCopy",
        "Net:SendIngame",
    };

    private static readonly string[] DrawMapSubKeys =
    {
        "Draw:Map:LOS",
        "Draw:Map:BackStructures",
        "Draw:Map:FrontDamageable",
        "Draw:Map:Lighting",
        "Draw:Map:BackLevel",
        "Draw:Map:BackCharactersItems",
        "Draw:Map:DeformableCharacters",
        "Draw:Map:FrontLevel",
        "Draw:Map:FrontParticles",
        "Draw:Map:FrontStructuresItems",
        "Draw:Map:FrontMisc",
        "Draw:Map:PostProcess",
    };

    private static readonly Dictionary<int, BucketStats> pktAllocBuckets = new(32);
    private static readonly Dictionary<string, BucketStats> itemEventBuckets = new(64, StringComparer.Ordinal);
    private static readonly BucketStats itemEventOverflowBucket = new();
    private static readonly long[] fixedEvtTicks = new long[(int)FixedEvtKind.Count];
    private static readonly long[] fixedEvtAlloc = new long[(int)FixedEvtKind.Count];
    private static readonly long[] fixedEvtCalls = new long[(int)FixedEvtKind.Count];
    private static readonly long[] netSubPhaseTicks = new long[(int)NetSubPhase.Count];
    private static readonly long[] netSubPhaseAlloc = new long[(int)NetSubPhase.Count];
    private static readonly long[] netSubPhaseCalls = new long[(int)NetSubPhase.Count];
    private static readonly double[] perfDrawMapSubSums = new double[DrawMapSubKeys.Length];
    private static double perfFpsSum, perfDrawMsSum, perfDrawMapMsSum, perfDrawHudMsSum, perfUpdateMsSum;
    private static int perfSamples;
    private static int baselineF3OpenTicks;
    private static Func<bool>? readDebugConsoleIsOpen;
    private static bool debugConsoleIsOpenProbed;
    private static double capPerfFpsSum;
    private static int capPerfSamples;
    private static (long waitTicks, long waitCalls, long hudRefreshTicks, long hudRefreshCalls) extDrawStart;
    private static (long waitTicks, long waitCalls, long hudRefreshTicks, long hudRefreshCalls) extDrawEnd;
    private static bool hasExtDrawStart;
    private static bool hasExtDrawSnapshot;
    private static int drawFrameCount;
    private static string presentHookTargetName = "";
    private static long presentStart;
    private static long presentTotalTicks, presentMaxTicks;
    private static int presentCount, presentSampleCount;
    private static long[] presentSamples = Array.Empty<long>();
    private static long metricsDrawCount, metricsPrimitiveCount, metricsSpriteCount, metricsTargetCount, metricsTextureCount;
    private static int metricsFrameCount;
    private static bool hudCharPatched, hudCharHealthPatched, hudGameModePatched, hudGuiPatched;
    private static ScopeTimer hudCharScope, hudCharHealthScope, hudGameSessionScope, hudGuiScope;
    private static long hudCharTicks, hudCharAlloc, hudCharCalls;
    private static long hudCharHealthTicks, hudCharHealthAlloc, hudCharHealthCalls;
    private static long hudGameSessionTicks, hudGameSessionAlloc, hudGameSessionCalls;
    private static long hudGuiTicks, hudGuiAlloc, hudGuiCalls;
    private static ScopeTimer lightMgrScope, particleMgrScope, cameraScope, addToGuiScope, clientAddToGuiScope, debugConsoleScope, inputOverlayScope, soundPlayerScope;
#elif SERVER
    private static WeakReference<Client>? reportTargetClient;
    private static ScopeTimer serverNetScope;
#endif

    private static long totalPlaySoundTicks, totalPlaySoundAlloc, totalPlaySoundCalls;
    private static long totalSePlaySoundTicks, totalSePlaySoundAlloc, totalSePlaySoundCalls;
    private static long totalSoundChCtorTicks, totalSoundChCtorAlloc, totalSoundChCtorCalls;
    private static long totalSendSignalTicks, totalSendSignalAlloc, totalSendSignalCalls;
    private static long totalIsInWaterTicks, totalIsInWaterCalls;
    private static long totalCondTicks, totalCondCalls;
    private static long totalSoundCompTicks, totalSoundCompAlloc, totalSoundCompCalls;
    private static long totalOutpostItemTicks, totalOutpostItemAlloc, totalOutpostItemCalls;
    private static long totalMainSubItemTicks, totalMainSubItemAlloc, totalMainSubItemCalls;
    private static long totalOtherItemTicks, totalOtherItemCalls;
    private static long totalOutpostCharTicks, totalOutpostCharAlloc, totalOutpostCharCalls;
    private static long totalCrewCharTicks, totalCrewCharAlloc, totalCrewCharCalls;
    private static string existingPatchesSummary = "";
    private static string pluginUpdateHooksSummary = "";

    private static long gameScreenStart, gameScreenAllocStart;
    private static long mapEntityStart, mapEntityAllocStart;
    private static long mapEntityExitTs, mapEntityExitAlloc;
    private static bool poweredHookedThisFrame;
    private static bool spriteStatesHookedThisFrame;
    private static long poweredStart, poweredAllocStart;
    private static long spriteStatesStart;
    private static long itemStart, itemAllocStart;
    private static int itemDepth;
    private static long compStart, compAllocStart;
    private static int compDepth;
    private static long itemSeStart, itemSeAllocStart;
    private static int itemSeDepth;
    private static long compSeStart, compSeAllocStart;
    private static int compSeDepth;
    private static long playSoundStart, playSoundAllocStart;
    private static int playSoundDepth;
    private static long sePlaySoundStart, sePlaySoundAllocStart;
    private static int sePlaySoundDepth;
    private static long soundChCtorStart, soundChCtorAllocStart;
    private static int soundChCtorDepth;
    private static long sendSignalStart, sendSignalAllocStart;
    private static int sendSignalDepth;
    private static long isInWaterStart;
    private static long condStart;
    private static int condDepth;
    private static long soundCompStart, soundCompAllocStart;
    private static int soundCompDepth;
    private static long charStart, charAllocStart;
    private static int charDepth;
    private static bool charCurrentIsOutpost;
    private static int charSubDepth;
    private static readonly CharSubStats[] charSubStats = new CharSubStats[(int)CharSubBucket.Count];
    private static bool charProjSpecPatched, charApplySePatched, charInvTransPatched, charInvTransUsingOptHelper, charControlPatched, charMustDeselectPatched;
    private static ScopeTimer humanAiScope, enemyAiScope;
    private static ScopeTimer charHealthScope;
    private static long ragdollStart, ragdollAllocStart;
    private static ScopeTimer worldStepScope, gameSessionScope, statusEffectScope, charAnimScope, levelScope, subScope, dhdScope, steamMgrScope, taskPoolScope;
    private static long clientNetStart, clientNetAllocStart;
    private static long guiStart, guiAllocStart;
    private static long soundMgrStart, soundMgrAllocStart;
    private static long coroutineStart, coroutineAllocStart;
    private static long luaCsThinkStart, luaCsThinkAllocStart;
    private static int luaCsThinkDepth;

    private static int snapTotalItems, snapActiveItems, snapOutpostItems, snapOutpostActiveItems;
    private static int snapTotalChars, snapEnabledChars, snapSimpleChars, snapOutpostChars;
    private static int snapHulls, snapGaps;
    private static bool snapIsMpClient, snapIsMpServer;

    private static long snapSkipSendSig0, snapSkipSe0, snapSkipAff0, snapSkipGap0, snapSkipNet0, snapSkipOth0;
    private static long snapUnwired0, snapNullSnd0, snapOorSnd0, snapEmptyDmg0;
    private static long baseSkipSendSig, baseSkipSe, baseSkipAff, baseSkipGap, baseSkipNet, baseSkipOth;
    private static long baseUnwired, baseNullSnd, baseOorSnd, baseEmptyDmg;
    private static bool snapTurboEnabled;

    public static string ReportPath => BetterPerformanceSettings.GetDataPath("betterperf_report.txt");

    public static string TaggedReportPath(bool turboOn) => BetterPerformanceSettings.GetDataPath(
#if CLIENT
        turboOn ? "betterperf_client_on.txt" : "betterperf_client_off.txt");
#elif SERVER
        turboOn ? "betterperf_server_on.txt" : "betterperf_server_off.txt");
#else
        turboOn ? "betterperf_on.txt" : "betterperf_off.txt");
#endif

    public static void HandleCommand(string[] args)
    {
#if SERVER
        ArmCapture(args, targetClient: null);
#else
        ArmCapture(args);
#endif
    }

#if SERVER
    public static void HandleCommandFromClient(Client? client, string[] args)
    {
        ArmCapture(args, targetClient: client);
    }

    private static void ArmCapture(string[] args, Client? targetClient)
#else
    private static void ArmCapture(string[] args)
#endif
    {
        if (!BaroTurboPlugin.IsActivated)
        {
            BaroTurboPlugin.ConsoleService?.NewMessage(BaroTurboPlugin.InitializingMessage, Color.Yellow);
#if SERVER
            if (targetClient != null)
            {
                BaroTurboPlugin.SendToClientConsole(targetClient, "[SV] " + BaroTurboPlugin.InitializingMessage, Color.Yellow);
            }
#endif
            return;
        }

        if (state != CaptureState.Idle)
        {
            const string busyMsg = $"{BaroTurboPlugin.DisplayName}: Already armed/capturing. Wait for current capture to finish.";
            BaroTurboPlugin.ConsoleService?.NewMessage(busyMsg, Color.Yellow);
#if SERVER
            if (targetClient != null)
            {
                BaroTurboPlugin.SendToClientConsole(targetClient, "[SV] " + busyMsg, Color.Yellow);
            }
#endif
            return;
        }

        double seconds = 3.0;
        if (args != null && args.Length > 0 && double.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            seconds = Math.Clamp(parsed, 1.0, 15.0);
        }

        targetFrames = Math.Max(30, (int)Math.Round(seconds * 60.0));
        ResetCounters(allocateFrameArrays: true);
        captureThreadId = Environment.CurrentManagedThreadId;
#if SERVER
        reportTargetClient = targetClient != null ? new WeakReference<Client>(targetClient) : null;
#endif
        SetState(CaptureState.Armed);

#if CLIENT
        bool isPaused = GameMain.Instance?.Paused == true;
        string hint = isPaused
            ? "Close F3 console to unpause; runs 1s unhooked baseline + detailed capture automatically."
            : "Running 1s unhooked baseline + detailed capture now...";
        BaroTurboPlugin.ConsoleService?.NewMessage(
            $"{BaroTurboPlugin.DisplayName} v{BaroTurboPlugin.Version} (Active={(BaroTurboPlugin.TurboEnabled ? "ON" : "OFF")}): Armed (1.0s unhooked + {seconds:F1}s detailed). {hint} Report: {ReportPath}",
            Color.Cyan);
#else
        string armedMsg = $"{BaroTurboPlugin.DisplayName} v{BaroTurboPlugin.Version} (Active={(BaroTurboPlugin.TurboEnabled ? "ON" : "OFF")}): Armed (1.0s unhooked + {seconds:F1}s detailed server ticks). Report: {ReportPath}";
        BaroTurboPlugin.ConsoleService?.NewMessage(armedMsg, Color.Cyan);
        if (targetClient != null)
        {
            BaroTurboPlugin.SendToClientConsole(targetClient, "[SV] " + armedMsg, Color.Cyan);
        }
#endif
    }

    private static void SetState(CaptureState next)
    {
        state = next;
        IsCapturing = next == CaptureState.Capturing;
    }

    internal static void OnRoundBoundary()
    {
        if (state == CaptureState.Idle && !IsCapturing) { return; }

        bool shouldNotify = state != CaptureState.Idle;
#if SERVER
        Client? abortedClient = null;
        if (shouldNotify)
        {
            reportTargetClient?.TryGetTarget(out abortedClient);
        }
#endif
        StopAndCleanup();
        if (shouldNotify)
        {
            const string abortMsg = $"{BaroTurboPlugin.DisplayName}: Profile capture aborted at round boundary.";
            BaroTurboPlugin.ConsoleService?.NewMessage(abortMsg, Color.Yellow);
#if SERVER
            if (abortedClient != null)
            {
                BaroTurboPlugin.SendToClientConsole(abortedClient, "[SV] " + abortMsg, Color.Yellow);
            }
#endif
        }
    }

    public static void StopAndCleanup()
    {
        SetState(CaptureState.Idle);
        UnpatchAll();
        ResetCounters(allocateFrameArrays: false);
        baselineSamples = Array.Empty<FrameSample>();
        frameSamples = Array.Empty<FrameSample>();
    }

    internal static long GetMapEntityStartTimestamp() => IsCapturing ? mapEntityStart : 0;

    internal static void SetMapEntityExitTimestamp(long exitTimestamp)
    {
        if (!IsCapturing) { return; }
        mapEntityExitTs = exitTimestamp;
        mapEntityExitAlloc = GC.GetAllocatedBytesForCurrentThread();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void AdvanceSparsePhase(SparsePhase phase, ref long pT0, ref long pA0)
    {
        long tNow = Stopwatch.GetTimestamp();
        long aNow = GC.GetAllocatedBytesForCurrentThread();
        RecordSparsePhase(phase, tNow - pT0, aNow - pA0);
        pT0 = tNow;
        pA0 = aNow;
    }

    internal static void RecordSparsePhase(SparsePhase phase, long elapsedTicks, long allocBytes)
    {
        if (!IsCapturing) { return; }
        int idx = (int)phase;
        if ((uint)idx >= (uint)SparsePhase.Count) { return; }

        long ticks = elapsedTicks > 0 ? elapsedTicks : 0;
        long alloc = allocBytes > 0 ? allocBytes : 0;
        sparsePhaseTicks[idx] += ticks;
        sparsePhaseAlloc[idx] += alloc;
        sparsePhaseCalls[idx]++;

        if (phase == SparsePhase.Power)
        {
            if (!poweredHookedThisFrame)
            {
                currentFrame.PoweredTicks += ticks;
                currentFrame.PoweredAlloc += alloc;
            }
        }
        else if (phase == SparsePhase.SpriteStates)
        {
            if (!spriteStatesHookedThisFrame)
            {
                currentFrame.SpriteStatesTicks += ticks;
            }
        }
    }

    internal static void RecordDirectComp(int compKind, string compName, long elapsedTicks, long allocBytes)
    {
        if (!IsCapturing) { return; }
        if ((uint)compKind >= MaxDirectCompKinds) { return; }

        if (directCompNames[compKind] == null && !string.IsNullOrEmpty(compName))
        {
            directCompNames[compKind] = compName;
        }
        if (elapsedTicks > 0) { directCompTicks[compKind] += elapsedTicks; }
        if (allocBytes > 0) { directCompAlloc[compKind] += allocBytes; }
        directCompCalls[compKind]++;
    }

    internal static void RecordDirectItem(Item item, long elapsedTicks, long allocBytes)
    {
        if (!IsCapturing || item == null) { return; }
        RecordItemSample(item, elapsedTicks > 0 ? elapsedTicks : 0, allocBytes > 0 ? allocBytes : 0);
    }

    internal static void RecordDirectItemSe(ActionType type, long elapsedTicks, long allocBytes)
    {
        if (!IsCapturing) { return; }
        long ticks = elapsedTicks > 0 ? elapsedTicks : 0;
        long alloc = allocBytes > 0 ? allocBytes : 0;
        totalDirectItemSeTicks += ticks;
        totalDirectItemSeAlloc += alloc;
        totalDirectItemSeCalls++;
        RecordActionBucket(itemSeBuckets, type, ticks, alloc);
    }

    internal static void RecordDirectCompSe(ActionType type, long elapsedTicks, long allocBytes)
    {
        if (!IsCapturing) { return; }
        long ticks = elapsedTicks > 0 ? elapsedTicks : 0;
        long alloc = allocBytes > 0 ? allocBytes : 0;
        totalDirectCompSeTicks += ticks;
        totalDirectCompSeAlloc += alloc;
        totalDirectCompSeCalls++;
        RecordActionBucket(compSeBuckets, type, ticks, alloc);
    }

    internal static void RecordActiveCond(long elapsedTicks)
    {
        if (!IsCapturing) { return; }
        if (elapsedTicks > 0) { totalActiveCondTicks += elapsedTicks; }
        totalActiveCondCalls++;
    }

    internal static void RecordClientSoundBlock(long elapsedTicks, long allocBytes)
    {
        if (!IsCapturing) { return; }
        if (elapsedTicks > 0) { totalClientSoundBlockTicks += elapsedTicks; }
        if (allocBytes > 0) { totalClientSoundBlockAlloc += allocBytes; }
        totalClientSoundBlockCalls++;
    }

    internal static void RecordFallbackComp(ItemComponent? ic, long elapsedTicks, long allocBytes)
    {
        if (!IsCapturing) { return; }
        if (elapsedTicks > 0) { totalFallbackCompTicks += elapsedTicks; }
        if (allocBytes > 0) { totalFallbackCompAlloc += allocBytes; }
        totalFallbackCompCalls++;
        if (ic == null) { return; }
        Type compType = ic.GetType();
        if (!fallbackCompBuckets.TryGetValue(compType, out BucketStats? bucket))
        {
            bucket = new BucketStats();
            fallbackCompBuckets[compType] = bucket;
        }
        if (elapsedTicks > 0) { bucket.Ticks += elapsedTicks; }
        if (allocBytes > 0) { bucket.AllocBytes += allocBytes; }
        bucket.Calls++;
    }

    internal static void RecordLooseBodyWater(long elapsedTicks, long allocBytes)
    {
        if (!IsCapturing) { return; }
        if (elapsedTicks > 0) { totalLooseBodyWaterTicks += elapsedTicks; }
        if (allocBytes > 0) { totalLooseBodyWaterAlloc += allocBytes; }
        totalLooseBodyWaterCalls++;
    }

    public static void OnPreUpdate(float deltaTime)
    {
        if (state == CaptureState.Idle) { return; }

#if CLIENT
        if (GameMain.Instance?.Paused == true || Screen.Selected != GameMain.GameScreen)
        {
            return;
        }
#endif

        captureThreadId = Environment.CurrentManagedThreadId;

        if (state == CaptureState.Armed)
        {
            CaptureEntitySnapshot();
            snapTurboEnabled = BaroTurboPlugin.TurboEnabled;
            snapSkipSendSig0 = LuaCsFastPath.SkippedSendSignal;
            snapSkipSe0 = LuaCsFastPath.SkippedStatusEffect;
            snapSkipAff0 = LuaCsFastPath.SkippedAfflictionUpdate;
            snapSkipGap0 = LuaCsFastPath.SkippedGapOxygen;
            snapSkipNet0 = LuaCsFastPath.SkippedRawNetMsg;
            snapSkipOth0 = LuaCsFastPath.SkippedOtherEvents;
            snapUnwired0 = VanillaFastPaths.SkippedUnwiredSignals;
            snapNullSnd0 = VanillaFastPaths.SkippedNullSounds;
            snapOorSnd0 = VanillaFastPaths.SkippedOutOfRangeStatusSounds;
            snapEmptyDmg0 = VanillaFastPaths.SkippedEmptyDamageReductions;
            SetState(CaptureState.BaselineUnhooked);
        }

        if (state == CaptureState.BaselineUnhooked)
        {
            currentFrame = new FrameSample { TickIndex = baselineCaptured };
            preGc0 = GC.CollectionCount(0);
            preGc1 = GC.CollectionCount(1);
            preGc2 = GC.CollectionCount(2);
            preUpdateAlloc = GC.GetAllocatedBytesForCurrentThread();
            preUpdateStart = Stopwatch.GetTimestamp();
            return;
        }

        if (state != CaptureState.Capturing) { return; }

        currentFrame = new FrameSample { TickIndex = warmupPending ? 0 : capturedFrames + 1 };
        ResetPerTickDepths();
        mapEntityStart = 0;
        mapEntityExitTs = 0;
        mapEntityExitAlloc = 0;
        poweredHookedThisFrame = false;
        spriteStatesHookedThisFrame = false;

        preGc0 = GC.CollectionCount(0);
        preGc1 = GC.CollectionCount(1);
        preGc2 = GC.CollectionCount(2);
        preUpdateAlloc = GC.GetAllocatedBytesForCurrentThread();
        preUpdateStart = Stopwatch.GetTimestamp();
    }

    public static void OnPostUpdate(float deltaTime)
    {
        if (state != CaptureState.BaselineUnhooked && state != CaptureState.Capturing) { return; }
        if (preUpdateStart == 0) { return; }

        long now = Stopwatch.GetTimestamp();
        currentFrame.TotalTicks = now - preUpdateStart;
        currentFrame.AllocBytes = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - preUpdateAlloc);
        currentFrame.Gc0 = GC.CollectionCount(0) - preGc0;
        currentFrame.Gc1 = GC.CollectionCount(1) - preGc1;
        currentFrame.Gc2 = GC.CollectionCount(2) - preGc2;
        preUpdateStart = 0;

        if (state == CaptureState.BaselineUnhooked)
        {
            if (baselineCaptured < baselineSamples.Length)
            {
                baselineSamples[baselineCaptured] = currentFrame;
            }
#if CLIENT
            if (IsDebugConsoleOpen())
            {
                baselineF3OpenTicks++;
            }
            PerformanceCounter? pc = GameMain.PerformanceCounter;
            if (pc != null)
            {
                perfFpsSum += pc.AverageFramesPerSecond;
                perfDrawMsSum += pc.GetAverageElapsedMillisecs("Draw");
                perfDrawMapMsSum += pc.GetAverageElapsedMillisecs("Draw:Map");
                perfDrawHudMsSum += pc.GetAverageElapsedMillisecs("Draw:HUD");
                perfUpdateMsSum += pc.GetAverageElapsedMillisecs("Update");
                for (int i = 0; i < DrawMapSubKeys.Length; i++)
                {
                    perfDrawMapSubSums[i] += pc.GetAverageElapsedMillisecs(DrawMapSubKeys[i]);
                }
                perfSamples++;
            }
#endif
            baselineCaptured++;
            if (baselineCaptured >= UnhookedBaselineTicks)
            {
                baseSkipSendSig = LuaCsFastPath.SkippedSendSignal - snapSkipSendSig0;
                baseSkipSe = LuaCsFastPath.SkippedStatusEffect - snapSkipSe0;
                baseSkipAff = LuaCsFastPath.SkippedAfflictionUpdate - snapSkipAff0;
                baseSkipGap = LuaCsFastPath.SkippedGapOxygen - snapSkipGap0;
                baseSkipNet = LuaCsFastPath.SkippedRawNetMsg - snapSkipNet0;
                baseSkipOth = LuaCsFastPath.SkippedOtherEvents - snapSkipOth0;
                baseUnwired = VanillaFastPaths.SkippedUnwiredSignals - snapUnwired0;
                baseNullSnd = VanillaFastPaths.SkippedNullSounds - snapNullSnd0;
                baseOorSnd = VanillaFastPaths.SkippedOutOfRangeStatusSounds - snapOorSnd0;
                baseEmptyDmg = VanillaFastPaths.SkippedEmptyDamageReductions - snapEmptyDmg0;

                InspectExistingHarmonyPatches();
                InspectPluginUpdateHooks();
                PatchAllForCapture();
                warmupPending = true;
                SetState(CaptureState.Capturing);
            }
            return;
        }

        if (warmupPending)
        {
            warmupTickTicks = currentFrame.TotalTicks;
            warmupTickAlloc = currentFrame.AllocBytes;
            warmupTickGc0 = currentFrame.Gc0;
            warmupTickGc1 = currentFrame.Gc1;
            warmupTickGc2 = currentFrame.Gc2;
            hasWarmupTick = true;
            ResetCaptureAccumulators(keepDictEntries: true);
            warmupPending = false;
            captureWallStartTs = Stopwatch.GetTimestamp();
#if CLIENT
            extDrawStart = (
                ClientFrameLimitOpt.FrameLimitWaitTicks,
                ClientFrameLimitOpt.FrameLimitWaitCalls,
                ClientDrawMapAndHudCacheOpt.HudCacheRefreshTicks,
                ClientDrawMapAndHudCacheOpt.HudCacheRefreshCalls);
            hasExtDrawStart = true;
#endif
            return;
        }

        if (capturedFrames < frameSamples.Length)
        {
            frameSamples[capturedFrames] = currentFrame;
        }
#if CLIENT
        PerformanceCounter? capPc = GameMain.PerformanceCounter;
        if (capPc != null)
        {
            capPerfFpsSum += capPc.AverageFramesPerSecond;
            capPerfSamples++;
        }
#endif
        capturedFrames++;

        if (capturedFrames >= targetFrames)
        {
            captureWallEndTs = now;
#if CLIENT
            if (hasExtDrawStart)
            {
                extDrawEnd = (
                    ClientFrameLimitOpt.FrameLimitWaitTicks,
                    ClientFrameLimitOpt.FrameLimitWaitCalls,
                    ClientDrawMapAndHudCacheOpt.HudCacheRefreshTicks,
                    ClientDrawMapAndHudCacheOpt.HudCacheRefreshCalls);
                hasExtDrawSnapshot = true;
            }
#endif
            SetState(CaptureState.Idle);
            UnpatchAll();
            EmitReport();
        }
    }

    private static void ResetPerTickDepths()
    {
        itemDepth = 0;
        compDepth = 0;
        itemSeDepth = 0;
        compSeDepth = 0;
        playSoundDepth = 0;
        sePlaySoundDepth = 0;
        soundChCtorDepth = 0;
        sendSignalDepth = 0;
        condDepth = 0;
        soundCompDepth = 0;
        charDepth = 0;
        charCurrentIsOutpost = false;
        charSubDepth = 0;
        charHealthScope = default;
        humanAiScope = default;
        enemyAiScope = default;
        luaCsThinkDepth = 0;
        worldStepScope = default;
        gameSessionScope = default;
        statusEffectScope = default;
        charAnimScope = default;
        levelScope = default;
        subScope = default;
        dhdScope = default;
        steamMgrScope = default;
        taskPoolScope = default;
#if CLIENT
        lightMgrScope = default;
        particleMgrScope = default;
        cameraScope = default;
        addToGuiScope = default;
        clientAddToGuiScope = default;
        debugConsoleScope = default;
        inputOverlayScope = default;
        soundPlayerScope = default;
        hudCharScope = default;
        hudCharHealthScope = default;
        hudGameSessionScope = default;
        hudGuiScope = default;
#elif SERVER
        serverNetScope = default;
#endif
    }

    private static void ResetBuckets<TKey>(Dictionary<TKey, BucketStats> dict, bool keepEntries) where TKey : notnull
    {
        if (!keepEntries)
        {
            dict.Clear();
            return;
        }
        foreach (BucketStats b in dict.Values)
        {
            b.Ticks = 0;
            b.AllocBytes = 0;
            b.Calls = 0;
            b.OutpostTicks = 0;
            b.OutpostCalls = 0;
        }
    }

    private static void ResetCaptureAccumulators(bool keepDictEntries)
    {
        capturedFrames = 0;
        mapEntityStart = 0;
        mapEntityExitTs = 0;
        mapEntityExitAlloc = 0;
        poweredHookedThisFrame = false;
        spriteStatesHookedThisFrame = false;
        captureWallStartTs = 0;
        captureWallEndTs = 0;
        ResetPerTickDepths();
        ResetBuckets(componentBuckets, keepDictEntries);
        ResetBuckets(prefabBuckets, keepDictEntries);
        ResetBuckets(itemSeBuckets, keepDictEntries);
        ResetBuckets(compSeBuckets, keepDictEntries);
        ResetBuckets(fallbackCompBuckets, keepDictEntries);
        Array.Clear(sparsePhaseTicks, 0, sparsePhaseTicks.Length);
        Array.Clear(sparsePhaseAlloc, 0, sparsePhaseAlloc.Length);
        Array.Clear(sparsePhaseCalls, 0, sparsePhaseCalls.Length);
        Array.Clear(directCompTicks, 0, directCompTicks.Length);
        Array.Clear(directCompAlloc, 0, directCompAlloc.Length);
        Array.Clear(directCompCalls, 0, directCompCalls.Length);
        totalDirectItemSeTicks = totalDirectItemSeAlloc = totalDirectItemSeCalls = 0;
        totalDirectCompSeTicks = totalDirectCompSeAlloc = totalDirectCompSeCalls = 0;
        totalActiveCondTicks = totalActiveCondCalls = 0;
        totalClientSoundBlockTicks = totalClientSoundBlockAlloc = totalClientSoundBlockCalls = 0;
        totalFallbackCompTicks = totalFallbackCompAlloc = totalFallbackCompCalls = 0;
        totalLooseBodyWaterTicks = totalLooseBodyWaterAlloc = totalLooseBodyWaterCalls = 0;
#if CLIENT
        ResetBuckets(pktAllocBuckets, keepDictEntries);
        ResetBuckets(itemEventBuckets, keepDictEntries);
        itemEventOverflowBucket.Ticks = 0;
        itemEventOverflowBucket.AllocBytes = 0;
        itemEventOverflowBucket.Calls = 0;
        itemEventOverflowBucket.OutpostTicks = 0;
        itemEventOverflowBucket.OutpostCalls = 0;
        Array.Clear(fixedEvtTicks, 0, fixedEvtTicks.Length);
        Array.Clear(fixedEvtAlloc, 0, fixedEvtAlloc.Length);
        Array.Clear(fixedEvtCalls, 0, fixedEvtCalls.Length);
        Array.Clear(netSubPhaseTicks, 0, netSubPhaseTicks.Length);
        Array.Clear(netSubPhaseAlloc, 0, netSubPhaseAlloc.Length);
        Array.Clear(netSubPhaseCalls, 0, netSubPhaseCalls.Length);
        capPerfFpsSum = 0.0;
        capPerfSamples = 0;
        extDrawStart = default;
        extDrawEnd = default;
        hasExtDrawStart = false;
        hasExtDrawSnapshot = false;
        drawFrameCount = 0;
        presentStart = 0;
        presentTotalTicks = 0;
        presentMaxTicks = 0;
        presentCount = 0;
        presentSampleCount = 0;
        metricsDrawCount = metricsPrimitiveCount = metricsSpriteCount = metricsTargetCount = metricsTextureCount = 0;
        metricsFrameCount = 0;
        hudCharScope = default; hudCharTicks = hudCharAlloc = hudCharCalls = 0;
        hudCharHealthScope = default; hudCharHealthTicks = hudCharHealthAlloc = hudCharHealthCalls = 0;
        hudGameSessionScope = default; hudGameSessionTicks = hudGameSessionAlloc = hudGameSessionCalls = 0;
        hudGuiScope = default; hudGuiTicks = hudGuiAlloc = hudGuiCalls = 0;
#endif
        totalPlaySoundTicks = totalPlaySoundAlloc = totalPlaySoundCalls = 0;
        totalSePlaySoundTicks = totalSePlaySoundAlloc = totalSePlaySoundCalls = 0;
        totalSoundChCtorTicks = totalSoundChCtorAlloc = totalSoundChCtorCalls = 0;
        totalSendSignalTicks = totalSendSignalAlloc = totalSendSignalCalls = 0;
        totalIsInWaterTicks = totalIsInWaterCalls = 0;
        totalCondTicks = totalCondCalls = 0;
        totalSoundCompTicks = totalSoundCompAlloc = totalSoundCompCalls = 0;
        totalOutpostItemTicks = totalOutpostItemAlloc = totalOutpostItemCalls = 0;
        totalMainSubItemTicks = totalMainSubItemAlloc = totalMainSubItemCalls = 0;
        totalOtherItemTicks = totalOtherItemCalls = 0;
        totalOutpostCharTicks = totalOutpostCharAlloc = totalOutpostCharCalls = 0;
        totalCrewCharTicks = totalCrewCharAlloc = totalCrewCharCalls = 0;
        Array.Clear(charSubStats, 0, charSubStats.Length);
    }

    private static void ResetCounters(bool allocateFrameArrays)
    {
        baselineCaptured = 0;
        preUpdateStart = 0;
        warmupPending = false;
        hasWarmupTick = false;
        warmupTickTicks = 0;
        warmupTickAlloc = 0;
        warmupTickGc0 = warmupTickGc1 = warmupTickGc2 = 0;
        ResetCaptureAccumulators(keepDictEntries: false);
        Array.Clear(directCompNames, 0, directCompNames.Length);
        if (allocateFrameArrays)
        {
            baselineSamples = new FrameSample[UnhookedBaselineTicks];
            frameSamples = new FrameSample[targetFrames];
#if CLIENT
            presentSamples = new long[Math.Max(2048, targetFrames * 10)];
#endif
        }
#if CLIENT
        else
        {
            presentSamples = Array.Empty<long>();
        }
        perfFpsSum = perfDrawMsSum = perfDrawMapMsSum = perfDrawHudMsSum = perfUpdateMsSum = 0.0;
        Array.Clear(perfDrawMapSubSums, 0, perfDrawMapSubSums.Length);
        perfSamples = 0;
        baselineF3OpenTicks = 0;
        presentHookTargetName = "";
        hudCharPatched = hudCharHealthPatched = hudGameModePatched = hudGuiPatched = false;
#elif SERVER
        reportTargetClient = null;
#endif
        patchedComponentMethodCount = 0;
        luaCsThinkPatched = false;
        dhdUpdatePatched = false;
        charProjSpecPatched = charApplySePatched = charInvTransPatched = charInvTransUsingOptHelper = charControlPatched = charMustDeselectPatched = false;
        existingPatchesSummary = "";
        pluginUpdateHooksSummary = "";
    }

    private static void CaptureEntitySnapshot()
    {
        snapIsMpClient = GameMain.NetworkMember is { IsClient: true };
        snapIsMpServer = GameMain.NetworkMember is { IsServer: true };
        snapTotalItems = Item.ItemList.Count;
        snapActiveItems = 0;
        snapOutpostItems = 0;
        snapOutpostActiveItems = 0;
        foreach (Item item in Item.ItemList)
        {
            bool active = item.IsActive && !item.IsDisabled && !item.IsInRemoveQueue;
            bool isOutpost = item.Submarine?.Info?.IsOutpost == true;
            if (active) { snapActiveItems++; }
            if (isOutpost)
            {
                snapOutpostItems++;
                if (active) { snapOutpostActiveItems++; }
            }
        }

        snapTotalChars = Character.CharacterList.Count;
        snapEnabledChars = 0;
        snapSimpleChars = 0;
        snapOutpostChars = 0;
        foreach (Character c in Character.CharacterList)
        {
            if (c.Enabled) { snapEnabledChars++; }
            if (c.AnimController?.SimplePhysicsEnabled == true) { snapSimpleChars++; }
            if (c.Submarine?.Info?.IsOutpost == true) { snapOutpostChars++; }
        }

        snapHulls = Hull.HullList.Count;
        snapGaps = Gap.GapList.Count;
    }

    private static void InspectExistingHarmonyPatches()
    {
        Assembly baroAsm = typeof(GameMain).Assembly;
        Type? steamMgrType = baroAsm.GetType("Barotrauma.Steam.SteamManager");
#if CLIENT
        Type? dcType = baroAsm.GetType("Barotrauma.DebugConsole");
        Type? piType = baroAsm.GetType("Barotrauma.PlayerInput");
        Type? gcType = baroAsm.GetType("Barotrauma.Networking.GameClient");
#endif
        var sb = new StringBuilder();
        MethodBase?[] interesting =
        {
            AccessTools.Method(typeof(MapEntity), nameof(MapEntity.UpdateAll), new[] { typeof(float), typeof(Camera) }),
            AccessTools.Method(typeof(Item), nameof(Item.Update), new[] { typeof(float), typeof(Camera) }),
            AccessTools.Method(typeof(Item), nameof(Item.SendSignal), new[] { typeof(Signal), typeof(Connection) }),
            AccessTools.Method(typeof(Connection), nameof(Connection.SendSignal), new[] { typeof(Signal) }),
            AccessTools.Method(typeof(StatusEffect), nameof(StatusEffect.Apply), new[] { typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) }),
            AccessTools.Method(typeof(Character), nameof(Character.Update), new[] { typeof(float), typeof(Camera) }),
            AccessTools.Method(typeof(CharacterHealth), nameof(CharacterHealth.Update), new[] { typeof(float) }),
            AccessTools.Method(typeof(Affliction), nameof(Affliction.Update), new[] { typeof(CharacterHealth), typeof(Limb), typeof(float) }),
            AccessTools.Method(typeof(GameScreen), nameof(GameScreen.Update), new[] { typeof(double) }),
            AccessTools.Method(typeof(CoroutineManager), nameof(CoroutineManager.Update), new[] { typeof(bool), typeof(float) }),
            steamMgrType != null ? AccessTools.Method(steamMgrType, "Update", new[] { typeof(float) }) : null,
            AccessTools.Method(typeof(TaskPool), nameof(TaskPool.Update), Type.EmptyTypes),
#if CLIENT
            AccessTools.Method(typeof(GameScreen), nameof(GameScreen.Draw), new[] { typeof(double), typeof(GraphicsDevice), typeof(SpriteBatch) }),
            AccessTools.Method(typeof(ItemComponent), "PlaySound", new[] { typeof(ActionType), typeof(Character) }),
            AccessTools.Method(typeof(ItemComponent), "UpdateSounds", Type.EmptyTypes),
            AccessTools.Method(typeof(GameMain), "Update", new[] { typeof(GameTime) }),
            dcType != null ? AccessTools.Method(dcType, "Update", new[] { typeof(float) }) : null,
            piType != null ? AccessTools.Method(piType, "Update", new[] { typeof(double) }) : null,
            gcType != null ? AccessTools.Method(gcType, "ReadDataMessage", new[] { typeof(IReadMessage) }) : null,
#elif SERVER
            AccessTools.Method(typeof(GameServer), nameof(GameServer.Update), new[] { typeof(float) }),
#endif
        };

        foreach (MethodBase? m in interesting)
        {
            if (m == null) { continue; }
            Patches? info = Harmony.GetPatchInfo(m);
            if (info == null || info.Owners.Count == 0) { continue; }
            string owners = string.Join(", ", info.Owners);
            sb.AppendLine($"  {m.DeclaringType?.Name}.{m.Name}: pre={info.Prefixes.Count} post={info.Postfixes.Count} trans={info.Transpilers.Count} owners=[{owners}]");
        }
        existingPatchesSummary = sb.Length > 0 ? sb.ToString() : "  (none on core Update methods)\n";
    }

    private static void InspectPluginUpdateHooks()
    {
        try
        {
            Type? pluginDataType = typeof(GameMain).Assembly.GetType("Barotrauma.PluginData");
            MethodInfo? getHooksOpen = pluginDataType?.GetMethod("GetHooks", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (getHooksOpen == null || !getHooksOpen.IsGenericMethodDefinition)
            {
                pluginUpdateHooksSummary = "";
                return;
            }

            List<string> preHooks = new();
            List<string> postHooks = new();
            CollectPluginHooksViaGetHooks(getHooksOpen, typeof(PluginOnPreUpdateDelegate), preHooks);
            CollectPluginHooksViaGetHooks(getHooksOpen, typeof(PluginOnPostUpdateDelegate), postHooks);

            var sb = new StringBuilder();
            sb.AppendLine($"    PluginOnPreUpdate ({preHooks.Count}):  {(preHooks.Count > 0 ? string.Join(", ", preHooks) : "(none)")}");
            sb.AppendLine($"    PluginOnPostUpdate ({postHooks.Count}): {(postHooks.Count > 0 ? string.Join(", ", postHooks) : "(none)")}");
            pluginUpdateHooksSummary = sb.ToString();
        }
        catch
        {
            pluginUpdateHooksSummary = "";
        }
    }

    private static void CollectPluginHooksViaGetHooks(MethodInfo getHooksOpen, Type delegateType, List<string> target)
    {
        try
        {
            object? result = getHooksOpen.MakeGenericMethod(delegateType).Invoke(null, null);
            if (result is not IEnumerable hooksEnum) { return; }
            foreach (object? item in hooksEnum)
            {
                if (item is Delegate d)
                {
                    target.Add(FormatPluginHookEntry(d));
                }
            }
        }
        catch
        {
        }
    }

    private static string FormatPluginHookEntry(Delegate d)
    {
        MethodInfo? m = d.Method;
        Type? dt = m?.DeclaringType;
        string? declType = dt == null
            ? null
            : (dt.IsNested && dt.DeclaringType != null ? $"{dt.DeclaringType.Name}+{dt.Name}" : dt.Name);
        string? methodName = m?.Name;
        string owner = dt?.Assembly?.GetName().Name ?? "?";
        string target = !string.IsNullOrEmpty(declType) ? $"{declType}.{methodName}" : (methodName ?? "?");
        return $"{owner}:{target}";
    }

    private static MethodInfo? FindLuaCsThinkMethod(MethodBase? coroutineUpdateMethod)
    {
        const string HarmonyEventsFullName = "Barotrauma.LuaCs.HarmonyEventPatchesService";
        const string ThinkMethodName = "CoroutineManager_Update_Post";

        static MethodInfo? MatchThinkPatch(IList<Patch> patches)
        {
            for (int i = 0; i < patches.Count; i++)
            {
                MethodInfo? pm = patches[i].PatchMethod;
                if (pm != null &&
                    pm.Name == ThinkMethodName &&
                    pm.DeclaringType?.FullName == HarmonyEventsFullName &&
                    !pm.IsAbstract && pm.HasMethodBody())
                {
                    return pm;
                }
            }
            return null;
        }

        try
        {
            if (coroutineUpdateMethod != null)
            {
                Patches? info = Harmony.GetPatchInfo(coroutineUpdateMethod);
                if (info != null)
                {
                    MethodInfo? found = MatchThinkPatch(info.Postfixes) ?? MatchThinkPatch(info.Prefixes);
                    if (found != null) { return found; }
                }
            }

            Type? liveType = LuaCsFastPath.GetLiveHarmonyEventPatchesType();
            if (liveType == null) { return null; }
            MethodInfo? m = liveType.GetMethod(
                ThinkMethodName,
                BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return m != null && !m.IsAbstract && m.HasMethodBody() ? m : null;
        }
        catch
        {
            return null;
        }
    }

    private static MethodInfo? FindDhdUpdateMethod(MethodBase? gameScreenUpdateMethod)
    {
        if (gameScreenUpdateMethod == null) { return null; }
        try
        {
            Patches? info = Harmony.GetPatchInfo(gameScreenUpdateMethod);
            if (info == null) { return null; }
            for (int i = 0; i < info.Postfixes.Count; i++)
            {
                Patch p = info.Postfixes[i];
                MethodInfo? pm = p.PatchMethod;
                if (pm == null || pm.IsAbstract || !pm.HasMethodBody()) { continue; }
                if (pm.Name == "GameScreenUpdatePostfix" ||
                    (p.owner != null && p.owner.StartsWith("directional.hull.deformation.", StringComparison.Ordinal)))
                {
                    return pm;
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private static MethodInfo? FindCharacterMustDeselectMethod()
    {
        MethodInfo[] methods = typeof(Character).GetMethods(
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
        for (int i = 0; i < methods.Length; i++)
        {
            MethodInfo m = methods[i];
            if (!m.IsAbstract && m.HasMethodBody() && m.ReturnType == typeof(bool) &&
                (m.Name == "MustDeselect" || m.Name.StartsWith("<Update>g__MustDeselect|", StringComparison.Ordinal)))
            {
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(Item))
                {
                    return m;
                }
            }
        }
        return null;
    }

#if CLIENT
    private static bool IsDebugConsoleOpen()
    {
        if (!debugConsoleIsOpenProbed)
        {
            debugConsoleIsOpenProbed = true;
            try
            {
                Type? dcType = typeof(GameMain).Assembly.GetType("Barotrauma.DebugConsole");
                MethodInfo? getter = dcType != null ? AccessTools.PropertyGetter(dcType, "IsOpen") : null;
                if (getter != null && getter.IsStatic && getter.ReturnType == typeof(bool))
                {
                    readDebugConsoleIsOpen = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter);
                }
            }
            catch
            {
                readDebugConsoleIsOpen = null;
            }
        }
        return readDebugConsoleIsOpen != null && readDebugConsoleIsOpen();
    }
#endif

    private static void PatchAllForCapture()
    {
        Harmony? provided = BaroTurboPlugin.HarmonyProvider?.GetHarmony();
        Harmony h = provided != null && provided.Id.StartsWith("BaroTurbo.", StringComparison.Ordinal)
            ? provided
            : (profilerHarmony ?? new Harmony("BaroTurbo.PerfProfiler"));
        profilerHarmony = h;
        BaroTurboPlugin.SafeUnpatchAll(h);
        luaCsThinkPatched = false;
        dhdUpdatePatched = false;
        charProjSpecPatched = charApplySePatched = charInvTransPatched = charInvTransUsingOptHelper = charControlPatched = charMustDeselectPatched = false;
#if CLIENT
        presentHookTargetName = "";
        hudCharPatched = hudCharHealthPatched = hudGameModePatched = hudGuiPatched = false;
#endif

        bool TryPatch(MethodBase? target, string? prefixName, string? postfixName)
        {
            if (target == null) { return false; }
            try
            {
                HarmonyMethod? pre = prefixName != null ? new HarmonyMethod(typeof(PerfProfiler), prefixName) { priority = Priority.First } : null;
                HarmonyMethod? post = postfixName != null ? new HarmonyMethod(typeof(PerfProfiler), postfixName) { priority = Priority.Last } : null;
                h.Patch(target, prefix: pre, postfix: post);
                return true;
            }
            catch (Exception ex)
            {
                BaroTurboPlugin.ConsoleService?.AddWarning($"{BaroTurboPlugin.DisplayName}: Could not patch {target.DeclaringType?.Name}.{target.Name}: {ex.Message}");
                return false;
            }
        }

        MethodBase? gameScreenUpdateMethod = AccessTools.Method(typeof(GameScreen), nameof(GameScreen.Update), new[] { typeof(double) });
        MethodInfo? dhdUpdateMethod = FindDhdUpdateMethod(gameScreenUpdateMethod);
        TryPatch(gameScreenUpdateMethod, nameof(GameScreenPre), nameof(GameScreenPost));
        if (dhdUpdateMethod != null)
        {
            dhdUpdatePatched = TryPatch(dhdUpdateMethod, nameof(DhdUpdatePre), nameof(DhdUpdatePost));
        }

        TryPatch(AccessTools.Method(typeof(MapEntity), nameof(MapEntity.UpdateAll), new[] { typeof(float), typeof(Camera) }), nameof(MapEntityPre), nameof(MapEntityPost));
        TryPatch(AccessTools.Method(typeof(Powered), nameof(Powered.UpdatePower), new[] { typeof(float) }), nameof(PoweredPre), nameof(PoweredPost));
        TryPatch(AccessTools.Method(typeof(MapEntity), "UpdateAllProjSpecific", new[] { typeof(float) }), nameof(SpriteStatesPre), nameof(SpriteStatesPost));
        TryPatch(AccessTools.Method(typeof(Item), nameof(Item.Update), new[] { typeof(float), typeof(Camera) }), nameof(ItemPre), nameof(ItemPost));
        TryPatch(AccessTools.Method(typeof(Item), nameof(Item.ApplyStatusEffect), new[] { typeof(StatusEffect), typeof(ActionType), typeof(float), typeof(Character), typeof(Limb), typeof(Entity), typeof(bool), typeof(bool), typeof(Vector2?) }), nameof(ItemSePre), nameof(ItemSePost));
        TryPatch(AccessTools.Method(typeof(ItemComponent), nameof(ItemComponent.ApplyStatusEffects), new[] { typeof(ActionType), typeof(float), typeof(Character), typeof(Limb), typeof(Entity), typeof(Character), typeof(Vector2?), typeof(float) }), nameof(CompSePre), nameof(CompSePost));
        TryPatch(AccessTools.Method(typeof(Item), nameof(Item.SendSignal), new[] { typeof(Signal), typeof(Connection) }), nameof(SendSignalPre), nameof(SendSignalPost));
        TryPatch(AccessTools.Method(typeof(Item), "IsInWater", Type.EmptyTypes), nameof(IsInWaterPre), nameof(IsInWaterPost));
        TryPatch(AccessTools.Method(typeof(Item), nameof(Item.ConditionalMatches), new[] { typeof(PropertyConditional) }), nameof(CondPre), nameof(CondPost));
        TryPatch(AccessTools.Method(typeof(ItemComponent), "UpdateSounds", Type.EmptyTypes), nameof(SoundCompPre), nameof(SoundCompPost));

        TryPatch(AccessTools.Method(typeof(Character), nameof(Character.Update), new[] { typeof(float), typeof(Camera) }), nameof(CharPre), nameof(CharPost));
#if CLIENT
        charProjSpecPatched = TryPatch(AccessTools.Method(typeof(Character), "UpdateProjSpecific", new[] { typeof(float), typeof(Camera) }), nameof(CharSubPre), nameof(CharProjSpecPost));
#endif
        charApplySePatched = TryPatch(AccessTools.Method(typeof(Character), nameof(Character.ApplyStatusEffects), new[] { typeof(ActionType), typeof(float), typeof(Limb), typeof(ISerializableEntity) }), nameof(CharSubPre), nameof(CharApplySePost));
        if (CharacterAndAfflictionOpt.UpdateTranspilerApplied)
        {
            charInvTransPatched = true;
            charInvTransUsingOptHelper = true;
        }
        if (!charInvTransPatched)
        {
            bool getAllOk = TryPatch(
                AccessTools.Method(typeof(Inventory), nameof(Inventory.GetAllItems), new[] { typeof(bool) }),
                nameof(CharInvGetAllPre),
                nameof(CharInvTransPost));
            bool setTransformOk = TryPatch(
                AccessTools.Method(typeof(Item), nameof(Item.SetTransform), new[] { typeof(Vector2), typeof(float), typeof(bool), typeof(bool), typeof(Submarine) }),
                nameof(CharInvSetTransformPre),
                nameof(CharInvTransPost));
            charInvTransPatched = getAllOk || setTransformOk;
            charInvTransUsingOptHelper = false;
        }
        charControlPatched = TryPatch(AccessTools.Method(typeof(Character), nameof(Character.Control), new[] { typeof(float), typeof(Camera) }), nameof(CharSubPre), nameof(CharControlPost));
        charMustDeselectPatched = TryPatch(FindCharacterMustDeselectMethod(), nameof(CharSubPre), nameof(CharMustDeselectPost));
        TryPatch(AccessTools.Method(typeof(HumanAIController), nameof(HumanAIController.Update), new[] { typeof(float) }), nameof(HumanAiPre), nameof(HumanAiPost));
        TryPatch(AccessTools.Method(typeof(EnemyAIController), nameof(EnemyAIController.Update), new[] { typeof(float) }), nameof(EnemyAiPre), nameof(EnemyAiPost));
        TryPatch(AccessTools.Method(typeof(CharacterHealth), nameof(CharacterHealth.Update), new[] { typeof(float) }), nameof(CharHealthPre), nameof(CharHealthPost));
        TryPatch(AccessTools.Method(typeof(Ragdoll), nameof(Ragdoll.UpdateAll), new[] { typeof(float), typeof(Camera) }), nameof(RagdollPre), nameof(RagdollPost));

        TryPatch(AccessTools.Method(typeof(World), nameof(World.Step), new[] { typeof(float), typeof(SolverIterations).MakeByRefType() }), nameof(WorldStepPre), nameof(WorldStepPost));
        TryPatch(AccessTools.Method(typeof(GameSession), nameof(GameSession.Update), new[] { typeof(float) }), nameof(GameSessionPre), nameof(GameSessionPost));
        TryPatch(AccessTools.Method(typeof(StatusEffect), nameof(StatusEffect.UpdateAll), new[] { typeof(float) }), nameof(StatusEffectPre), nameof(StatusEffectPost));
        TryPatch(AccessTools.Method(typeof(Character), nameof(Character.UpdateAnimAll), new[] { typeof(float) }), nameof(CharAnimPre), nameof(CharAnimPost));
        TryPatch(AccessTools.Method(typeof(Character), nameof(Character.UpdateAnimAllAfterPhysicsStep), Type.EmptyTypes), nameof(CharAnimPre), nameof(CharAnimPost));
        TryPatch(AccessTools.Method(typeof(Level), nameof(Level.Update), new[] { typeof(float), typeof(Camera) }), nameof(LevelPre), nameof(LevelPost));
        TryPatch(AccessTools.Method(typeof(Submarine), nameof(Submarine.Update), new[] { typeof(float) }), nameof(SubmarinePre), nameof(SubmarinePost));

        MethodBase? coroutineUpdateMethod = AccessTools.Method(typeof(CoroutineManager), nameof(CoroutineManager.Update), new[] { typeof(bool), typeof(float) });
        TryPatch(coroutineUpdateMethod, nameof(CoroutinePre), nameof(CoroutinePost));

        MethodInfo? luaCsThinkMethod = FindLuaCsThinkMethod(coroutineUpdateMethod);
        if (luaCsThinkMethod != null)
        {
            luaCsThinkPatched = TryPatch(luaCsThinkMethod, nameof(LuaCsThinkPre), nameof(LuaCsThinkPost));
        }

        Assembly baroAsm = typeof(GameMain).Assembly;
        Type? steamMgrType = baroAsm.GetType("Barotrauma.Steam.SteamManager");
        TryPatch(steamMgrType != null ? AccessTools.Method(steamMgrType, "Update", new[] { typeof(float) }) : null, nameof(SteamMgrPre), nameof(SteamMgrPost));
        TryPatch(AccessTools.Method(typeof(TaskPool), nameof(TaskPool.Update), Type.EmptyTypes), nameof(TaskPoolPre), nameof(TaskPoolPost));

#if CLIENT
        TryPatch(AccessTools.Method(typeof(GameScreen), nameof(GameScreen.Draw), new[] { typeof(double), typeof(GraphicsDevice), typeof(SpriteBatch) }), null, nameof(GameScreenDrawPost));
        if (TryPatch(AccessTools.Method(typeof(GraphicsDevice), "PlatformPresent", Type.EmptyTypes), nameof(PresentPre), nameof(PresentPost)))
        {
            presentHookTargetName = "PlatformPresent";
        }
        else if (TryPatch(AccessTools.Method(typeof(Game), "EndDraw", Type.EmptyTypes), nameof(PresentPre), nameof(PresentPost)))
        {
            presentHookTargetName = "Game.EndDraw";
        }
        hudCharPatched = TryPatch(AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.Draw), new[] { typeof(SpriteBatch), typeof(Character), typeof(Camera) }), nameof(HudCharPre), nameof(HudCharPost));
        hudCharHealthPatched = TryPatch(AccessTools.Method(typeof(CharacterHealth), nameof(CharacterHealth.DrawHUD), new[] { typeof(SpriteBatch) }), nameof(HudCharHealthPre), nameof(HudCharHealthPost));
        hudGameModePatched = TryPatch(AccessTools.Method(typeof(GameMode), nameof(GameMode.Draw), new[] { typeof(SpriteBatch) }), nameof(HudGameModePre), nameof(HudGameModePost));
        hudGuiPatched = TryPatch(AccessTools.Method(typeof(GUI), nameof(GUI.Draw), new[] { typeof(Camera), typeof(SpriteBatch) }), nameof(HudGuiPre), nameof(HudGuiPost));

        TryPatch(AccessTools.Method(typeof(LightManager), nameof(LightManager.Update), new[] { typeof(float) }), nameof(LightMgrPre), nameof(LightMgrPost));
        TryPatch(AccessTools.Method(typeof(ParticleManager), nameof(ParticleManager.Update), new[] { typeof(float) }), nameof(ParticleMgrPre), nameof(ParticleMgrPost));
        TryPatch(AccessTools.Method(typeof(Camera), nameof(Camera.MoveCamera), new[] { typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool?) }), nameof(CameraPre), nameof(CameraPost));
        TryPatch(AccessTools.Method(typeof(GameScreen), nameof(GameScreen.AddToGUIUpdateList), Type.EmptyTypes), nameof(AddToGuiPre), nameof(AddToGuiPost));
        TryPatch(AccessTools.Method(typeof(SoundPlayer), nameof(SoundPlayer.Update), new[] { typeof(float) }), nameof(SoundPlayerPre), nameof(SoundPlayerPost));

        TryPatch(AccessTools.Method(typeof(ItemComponent), "PlaySound", new[] { typeof(ActionType), typeof(Character) }), nameof(PlaySoundPre), nameof(PlaySoundPost));
        TryPatch(AccessTools.Method(typeof(StatusEffect), "PlaySound", new[] { typeof(Entity), typeof(Hull), typeof(Vector2) }), nameof(SePlaySoundPre), nameof(SePlaySoundPost));
        Type? soundChType = baroAsm.GetType("Barotrauma.Sounds.SoundChannel");
        if (soundChType != null)
        {
            foreach (ConstructorInfo ctor in soundChType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (ctor.GetParameters().Length >= 6)
                {
                    TryPatch(ctor, nameof(SoundChCtorPre), nameof(SoundChCtorPost));
                    break;
                }
            }
        }
        TryPatch(AccessTools.Method(typeof(GUI), nameof(GUI.Update), new[] { typeof(float) }), nameof(GuiPre), nameof(GuiPost));
        Type? soundMgrType = baroAsm.GetType("Barotrauma.Sounds.SoundManager");
        TryPatch(soundMgrType != null ? AccessTools.Method(soundMgrType, "Update", Type.EmptyTypes) : null, nameof(SoundMgrPre), nameof(SoundMgrPost));

        Type? debugConsoleType = baroAsm.GetType("Barotrauma.DebugConsole");
        TryPatch(debugConsoleType != null ? AccessTools.Method(debugConsoleType, "Update", new[] { typeof(float) }) : null, nameof(DebugConsolePre), nameof(DebugConsolePost));
        Type? playerInputType = baroAsm.GetType("Barotrauma.PlayerInput");
        TryPatch(playerInputType != null ? AccessTools.Method(playerInputType, "Update", new[] { typeof(double) }) : null, nameof(InputAndOverlayPre), nameof(InputAndOverlayPost));
        Type? socialOverlayType = baroAsm.GetType("Barotrauma.SocialOverlay");
        TryPatch(socialOverlayType != null ? AccessTools.Method(socialOverlayType, "Update", Type.EmptyTypes) : null, nameof(InputAndOverlayPre), nameof(InputAndOverlayPost));

        Type? gameClientType = baroAsm.GetType("Barotrauma.Networking.GameClient");
        TryPatch(gameClientType != null ? AccessTools.Method(gameClientType, "Update", new[] { typeof(float) }) : null, nameof(ClientNetPre), nameof(ClientNetPost));
        TryPatch(gameClientType != null ? AccessTools.Method(gameClientType, "AddToGUIUpdateList", Type.EmptyTypes) : null, nameof(ClientAddToGuiPre), nameof(ClientAddToGuiPost));
        TryPatch(gameClientType != null ? AccessTools.Method(gameClientType, "ReadDataMessage", new[] { typeof(IReadMessage) }) : null, nameof(ReadDataMsgPre), nameof(ReadDataMsgPost));

        Type[] evtSig = new[] { typeof(IReadMessage), typeof(float) };
        TryPatch(AccessTools.Method(typeof(Item), nameof(Item.ClientEventRead), evtSig), nameof(NetTimerPre), nameof(EvtItemPost));
        TryPatch(AccessTools.Method(typeof(Character), nameof(Character.ClientEventRead), evtSig), nameof(NetTimerPre), nameof(EvtCharacterPost));
        TryPatch(AccessTools.Method(typeof(Hull), nameof(Hull.ClientEventRead), evtSig), nameof(NetTimerPre), nameof(EvtHullPost));
        TryPatch(AccessTools.Method(typeof(Structure), nameof(Structure.ClientEventRead), evtSig), nameof(NetTimerPre), nameof(EvtStructurePost));
        TryPatch(AccessTools.Method(typeof(Submarine), nameof(Submarine.ClientEventRead), evtSig), nameof(NetTimerPre), nameof(EvtSubmarinePost));
        TryPatch(AccessTools.Method(typeof(Level), nameof(Level.ClientEventRead), evtSig), nameof(NetTimerPre), nameof(EvtLevelPost));
        TryPatch(AccessTools.Method(typeof(LevelObjectManager), nameof(LevelObjectManager.ClientEventRead), evtSig), nameof(NetTimerPre), nameof(EvtLevelObjectManagerPost));
        TryPatch(AccessTools.Method(typeof(EntitySpawner), nameof(EntitySpawner.ClientEventRead), evtSig), nameof(NetTimerPre), nameof(EvtEntitySpawnerPost));
        TryPatch(AccessTools.Method(typeof(RespawnManager), nameof(RespawnManager.ClientEventRead), evtSig), nameof(NetTimerPre), nameof(EvtRespawnManagerPost));
        Type? pluginDataType = baroAsm.GetType("Barotrauma.PluginData");
        MethodInfo? pluginReadEvt = pluginDataType != null
            ? (AccessTools.Method(pluginDataType, "ReadClientEvent", new[] { typeof(uint), typeof(IReadMessage), typeof(INetSerializable), typeof(float) })
               ?? pluginDataType.GetMethod("ReadClientEvent", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            : null;
        TryPatch(pluginReadEvt, nameof(NetTimerPre), nameof(EvtPluginPost));

        Type? clientEvtMgrType = baroAsm.GetType("Barotrauma.Networking.ClientEntityEventManager");
        TryPatch(AccessTools.Method(typeof(MultiPlayerCampaign), nameof(MultiPlayerCampaign.ClientRead), new[] { typeof(IReadMessage) }), nameof(NetTimerPre), nameof(IngameCampaignPost));
        TryPatch(AccessTools.Method(typeof(NetLobbyScreen), nameof(NetLobbyScreen.ToggleCampaignMode), new[] { typeof(bool) }), nameof(NetTimerPre), nameof(IngameLobbyTogglePost));
        TryPatch(AccessTools.Method(typeof(Character), nameof(Character.ClientReadPosition), evtSig), nameof(NetTimerPre), nameof(IngamePosCharPost));
        TryPatch(AccessTools.Method(typeof(Item), nameof(Item.ClientReadPosition), evtSig), nameof(NetTimerPre), nameof(IngamePosItemPost));
        TryPatch(AccessTools.Method(typeof(Submarine), nameof(Submarine.ClientReadPosition), evtSig), nameof(NetTimerPre), nameof(IngamePosSubPost));
        TryPatch(AccessTools.Method(typeof(CharacterHealth), nameof(CharacterHealth.ClientRead), new[] { typeof(IReadMessage) }), nameof(NetTimerPre), nameof(IngameCharHealthPost));
        TryPatch(clientEvtMgrType != null ? AccessTools.Method(clientEvtMgrType, "Read", new[] { typeof(ServerNetSegment), typeof(IReadMessage), typeof(float) }) : null, nameof(NetTimerPre), nameof(IngameEventsPost));
        TryPatch(gameClientType != null ? AccessTools.Method(gameClientType, "ReadClientList", new[] { typeof(IReadMessage) }) : null, nameof(NetTimerPre), nameof(IngameClientListPost));
        TryPatch(AccessTools.Method(typeof(ChatMessage), nameof(ChatMessage.ClientRead), new[] { typeof(IReadMessage) }), nameof(NetTimerPre), nameof(IngameChatPost));
        Type? romType = baroAsm.GetType("Barotrauma.Networking.ReadOnlyMessage");
        ConstructorInfo? romCtor = romType?.GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            new[] { typeof(byte[]), typeof(bool), typeof(int), typeof(int), typeof(NetworkConnection) },
            null);
        TryPatch(romCtor, nameof(RomCtorPre), nameof(RomCtorPost));
        TryPatch(gameClientType != null ? AccessTools.Method(gameClientType, "SendIngameUpdate", Type.EmptyTypes) : null, nameof(NetTimerPre), nameof(NetSendIngamePost));
#elif SERVER
        TryPatch(AccessTools.Method(typeof(GameServer), nameof(GameServer.Update), new[] { typeof(float) }), nameof(ServerNetPre), nameof(ServerNetPost));
#endif

        HashSet<MethodInfo> compMethods = new();
        Type[] compSig = new[] { typeof(float), typeof(Camera) };
        foreach (Item item in Item.ItemList)
        {
            foreach (ItemComponent comp in item.Components)
            {
                if (comp == null) { continue; }
                MethodInfo? m = AccessTools.Method(comp.GetType(), nameof(ItemComponent.Update), compSig);
                if (m != null && !m.IsAbstract && m.HasMethodBody())
                {
                    compMethods.Add(m);
                }
            }
        }

        HarmonyMethod compPre = new(typeof(PerfProfiler), nameof(CompPre)) { priority = Priority.First };
        HarmonyMethod compPost = new(typeof(PerfProfiler), nameof(CompPost)) { priority = Priority.Last };
        foreach (MethodInfo m in compMethods)
        {
            try
            {
                h.Patch(m, prefix: compPre, postfix: compPost);
                patchedComponentMethodCount++;
            }
            catch
            {
            }
        }
    }

    private static void UnpatchAll()
    {
        IsCapturing = false;
        try
        {
            if (profilerHarmony != null)
            {
                BaroTurboPlugin.SafeUnpatchAll(profilerHarmony);
                profilerHarmony = null;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.ConsoleService?.ThrowError($"{BaroTurboPlugin.DisplayName}: Failed to unpatch profiler hooks", ex);
        }
    }

    private static void RecordActionBucket(Dictionary<ActionType, BucketStats> buckets, ActionType type, long elapsed, long alloc)
    {
        if (!buckets.TryGetValue(type, out BucketStats? bucket))
        {
            bucket = new BucketStats();
            buckets[type] = bucket;
        }
        bucket.Ticks += elapsed;
        bucket.AllocBytes += alloc;
        bucket.Calls++;
    }

    private static void RecordItemSample(Item item, long elapsed, long alloc)
    {
        currentFrame.ItemsLoopTicks += elapsed;
        currentFrame.ItemsLoopAlloc += alloc;

        Submarine? sub = item.Submarine;
        bool isOutpost = sub?.Info?.IsOutpost == true;
        if (isOutpost)
        {
            totalOutpostItemTicks += elapsed;
            totalOutpostItemAlloc += alloc;
            totalOutpostItemCalls++;
        }
        else if (sub == Submarine.MainSub && sub != null)
        {
            totalMainSubItemTicks += elapsed;
            totalMainSubItemAlloc += alloc;
            totalMainSubItemCalls++;
        }
        else
        {
            totalOtherItemTicks += elapsed;
            totalOtherItemCalls++;
        }

        string id = item.Prefab?.Identifier.Value ?? "(null)";
        if (!prefabBuckets.TryGetValue(id, out BucketStats? bucket))
        {
            bucket = new BucketStats();
            prefabBuckets[id] = bucket;
        }
        bucket.Ticks += elapsed;
        bucket.AllocBytes += alloc;
        bucket.Calls++;
        if (isOutpost)
        {
            bucket.OutpostTicks += elapsed;
            bucket.OutpostCalls++;
        }
    }

    private static void GameScreenPre() { if (IsCapturing) { gameScreenAllocStart = GC.GetAllocatedBytesForCurrentThread(); gameScreenStart = Stopwatch.GetTimestamp(); } }
    private static void GameScreenPost() { if (IsCapturing) { currentFrame.GameScreenTicks += Stopwatch.GetTimestamp() - gameScreenStart; currentFrame.GameScreenAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - gameScreenAllocStart); } }

    private static void MapEntityPre()
    {
        if (!IsCapturing) { return; }
        mapEntityExitTs = 0;
        mapEntityExitAlloc = 0;
        poweredHookedThisFrame = false;
        spriteStatesHookedThisFrame = false;
        mapEntityAllocStart = GC.GetAllocatedBytesForCurrentThread();
        mapEntityStart = Stopwatch.GetTimestamp();
    }

    private static void MapEntityPost()
    {
        if (!IsCapturing || mapEntityStart == 0) { return; }
        long end = Stopwatch.GetTimestamp();
        long endAlloc = GC.GetAllocatedBytesForCurrentThread();
        currentFrame.MapEntityTicks += end - mapEntityStart;
        currentFrame.MapEntityAlloc += Math.Max(0, endAlloc - mapEntityAllocStart);
        long exitTs = mapEntityExitTs;
        if (exitTs != 0)
        {
            mapEntityExitTs = 0;
            long postTicks = Math.Max(0, end - exitTs);
            long postAlloc = Math.Max(0, endAlloc - mapEntityExitAlloc);
            RecordSparsePhase(SparsePhase.ExternalPost, postTicks, postAlloc);
        }
        mapEntityStart = 0;
    }

    private static void PoweredPre() { if (IsCapturing) { poweredAllocStart = GC.GetAllocatedBytesForCurrentThread(); poweredStart = Stopwatch.GetTimestamp(); } }
    private static void PoweredPost()
    {
        if (!IsCapturing) { return; }
        poweredHookedThisFrame = true;
        currentFrame.PoweredTicks += Stopwatch.GetTimestamp() - poweredStart;
        currentFrame.PoweredAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - poweredAllocStart);
    }

    private static void SpriteStatesPre() { if (IsCapturing) { spriteStatesStart = Stopwatch.GetTimestamp(); } }
    private static void SpriteStatesPost()
    {
        if (!IsCapturing) { return; }
        spriteStatesHookedThisFrame = true;
        currentFrame.SpriteStatesTicks += Stopwatch.GetTimestamp() - spriteStatesStart;
    }

    private static void ItemPre()
    {
        if (!IsCapturing) { return; }
        if (itemDepth++ == 0)
        {
            itemAllocStart = GC.GetAllocatedBytesForCurrentThread();
            itemStart = Stopwatch.GetTimestamp();
        }
    }

    private static void ItemPost(Item __instance)
    {
        if (!IsCapturing) { return; }
        if (--itemDepth != 0) { return; }

        long elapsed = Stopwatch.GetTimestamp() - itemStart;
        long alloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - itemAllocStart);
        RecordItemSample(__instance, elapsed, alloc);
    }

    private static void CompPre()
    {
        if (!IsCapturing) { return; }
        if (compDepth++ == 0)
        {
            compAllocStart = GC.GetAllocatedBytesForCurrentThread();
            compStart = Stopwatch.GetTimestamp();
        }
    }

    private static void CompPost(ItemComponent __instance)
    {
        if (!IsCapturing) { return; }
        if (--compDepth != 0) { return; }

        long elapsed = Stopwatch.GetTimestamp() - compStart;
        long alloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - compAllocStart);
        string name = __instance.GetType().Name;
        if (!componentBuckets.TryGetValue(name, out BucketStats? bucket))
        {
            bucket = new BucketStats();
            componentBuckets[name] = bucket;
        }
        bucket.Ticks += elapsed;
        bucket.AllocBytes += alloc;
        bucket.Calls++;
        if (__instance.Item?.Submarine?.Info?.IsOutpost == true)
        {
            bucket.OutpostTicks += elapsed;
            bucket.OutpostCalls++;
        }
    }

    private static void ItemSePre()
    {
        if (!IsCapturing) { return; }
        if (itemSeDepth++ == 0)
        {
            itemSeAllocStart = GC.GetAllocatedBytesForCurrentThread();
            itemSeStart = Stopwatch.GetTimestamp();
        }
    }

    private static void ItemSePost(ActionType type)
    {
        if (!IsCapturing) { return; }
        if (--itemSeDepth != 0) { return; }

        long elapsed = Stopwatch.GetTimestamp() - itemSeStart;
        long alloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - itemSeAllocStart);
        RecordActionBucket(itemSeBuckets, type, elapsed, alloc);
    }

    private static void CompSePre()
    {
        if (!IsCapturing) { return; }
        if (compSeDepth++ == 0)
        {
            compSeAllocStart = GC.GetAllocatedBytesForCurrentThread();
            compSeStart = Stopwatch.GetTimestamp();
        }
    }

    private static void CompSePost(ActionType type)
    {
        if (!IsCapturing) { return; }
        if (--compSeDepth != 0) { return; }

        long elapsed = Stopwatch.GetTimestamp() - compSeStart;
        long alloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - compSeAllocStart);
        RecordActionBucket(compSeBuckets, type, elapsed, alloc);
    }

    private static void PlaySoundPre()
    {
        if (!IsCapturing) { return; }
        if (playSoundDepth++ == 0)
        {
            playSoundAllocStart = GC.GetAllocatedBytesForCurrentThread();
            playSoundStart = Stopwatch.GetTimestamp();
        }
    }

    private static void PlaySoundPost()
    {
        if (!IsCapturing) { return; }
        if (--playSoundDepth != 0) { return; }
        totalPlaySoundTicks += Stopwatch.GetTimestamp() - playSoundStart;
        totalPlaySoundAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - playSoundAllocStart);
        totalPlaySoundCalls++;
    }

    private static void SePlaySoundPre()
    {
        if (!IsCapturing) { return; }
        if (sePlaySoundDepth++ == 0)
        {
            sePlaySoundAllocStart = GC.GetAllocatedBytesForCurrentThread();
            sePlaySoundStart = Stopwatch.GetTimestamp();
        }
    }

    private static void SePlaySoundPost()
    {
        if (!IsCapturing) { return; }
        if (--sePlaySoundDepth != 0) { return; }
        totalSePlaySoundTicks += Stopwatch.GetTimestamp() - sePlaySoundStart;
        totalSePlaySoundAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - sePlaySoundAllocStart);
        totalSePlaySoundCalls++;
    }

    private static void SoundChCtorPre()
    {
        if (!IsCapturing) { return; }
        if (soundChCtorDepth++ == 0)
        {
            soundChCtorAllocStart = GC.GetAllocatedBytesForCurrentThread();
            soundChCtorStart = Stopwatch.GetTimestamp();
        }
    }

    private static void SoundChCtorPost()
    {
        if (!IsCapturing) { return; }
        if (--soundChCtorDepth != 0) { return; }
        totalSoundChCtorTicks += Stopwatch.GetTimestamp() - soundChCtorStart;
        totalSoundChCtorAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - soundChCtorAllocStart);
        totalSoundChCtorCalls++;
    }

    private static void SendSignalPre()
    {
        if (!IsCapturing) { return; }
        if (sendSignalDepth++ == 0)
        {
            sendSignalAllocStart = GC.GetAllocatedBytesForCurrentThread();
            sendSignalStart = Stopwatch.GetTimestamp();
        }
    }

    private static void SendSignalPost()
    {
        if (!IsCapturing) { return; }
        if (--sendSignalDepth != 0) { return; }
        totalSendSignalTicks += Stopwatch.GetTimestamp() - sendSignalStart;
        totalSendSignalAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - sendSignalAllocStart);
        totalSendSignalCalls++;
    }

    private static void IsInWaterPre() { if (IsCapturing) { isInWaterStart = Stopwatch.GetTimestamp(); } }
    private static void IsInWaterPost() { if (IsCapturing) { totalIsInWaterTicks += Stopwatch.GetTimestamp() - isInWaterStart; totalIsInWaterCalls++; } }

    private static void CondPre() { if (IsCapturing && condDepth++ == 0) { condStart = Stopwatch.GetTimestamp(); } }
    private static void CondPost() { if (IsCapturing && --condDepth == 0) { totalCondTicks += Stopwatch.GetTimestamp() - condStart; totalCondCalls++; } }

    private static void SoundCompPre()
    {
        if (!IsCapturing) { return; }
        if (soundCompDepth++ == 0)
        {
            soundCompAllocStart = GC.GetAllocatedBytesForCurrentThread();
            soundCompStart = Stopwatch.GetTimestamp();
        }
    }

    private static void SoundCompPost()
    {
        if (!IsCapturing) { return; }
        if (--soundCompDepth != 0) { return; }
        totalSoundCompTicks += Stopwatch.GetTimestamp() - soundCompStart;
        totalSoundCompAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - soundCompAllocStart);
        totalSoundCompCalls++;
    }

    private static void CharPre(Character __instance)
    {
        if (!IsCapturing) { return; }
        if (charDepth++ == 0)
        {
            charSubDepth = 0;
            charCurrentIsOutpost = __instance?.Submarine?.Info?.IsOutpost == true;
            charAllocStart = GC.GetAllocatedBytesForCurrentThread();
            charStart = Stopwatch.GetTimestamp();
        }
    }

    private static void CharPost()
    {
        if (!IsCapturing) { return; }
        if (--charDepth != 0) { return; }

        long elapsed = Math.Max(0, Stopwatch.GetTimestamp() - charStart);
        long alloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - charAllocStart);
        currentFrame.CharUpdateTicks += elapsed;
        currentFrame.CharUpdateAlloc += alloc;
        if (charCurrentIsOutpost)
        {
            totalOutpostCharTicks += elapsed;
            totalOutpostCharAlloc += alloc;
            totalOutpostCharCalls++;
        }
        else
        {
            totalCrewCharTicks += elapsed;
            totalCrewCharAlloc += alloc;
            totalCrewCharCalls++;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BeginCharSubAt(long startTicks, long startAlloc, out CharSubHookState state, bool countCall)
    {
        if (charDepth == 0 || Environment.CurrentManagedThreadId != captureThreadId)
        {
            state = default;
            return;
        }
        if (charSubDepth++ == 0)
        {
            state = new CharSubHookState
            {
                StartTicks = startTicks,
                StartAlloc = startAlloc,
                Mode = countCall ? (byte)1 : (byte)2
            };
        }
        else
        {
            state = new CharSubHookState { Mode = 3 };
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BeginCharSub(out CharSubHookState state, bool countCall)
    {
        if (!IsCapturing || charDepth == 0 || Environment.CurrentManagedThreadId != captureThreadId)
        {
            state = default;
            return;
        }
        if (charSubDepth++ == 0)
        {
            state = new CharSubHookState
            {
                StartAlloc = GC.GetAllocatedBytesForCurrentThread(),
                StartTicks = Stopwatch.GetTimestamp(),
                Mode = countCall ? (byte)1 : (byte)2
            };
        }
        else
        {
            state = new CharSubHookState { Mode = 3 };
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EndCharSubAt(CharSubBucket bucket, CharSubHookState state, long endTicks, long endAlloc)
    {
        byte mode = state.Mode;
        if (mode == 0) { return; }
        if (charSubDepth > 0) { charSubDepth--; }
        if (mode == 3) { return; }

        long elapsed = Math.Max(0, endTicks - state.StartTicks);
        long alloc = Math.Max(0, endAlloc - state.StartAlloc);
        ref CharSubStats s = ref charSubStats[(int)bucket];
        s.Ticks += elapsed;
        s.AllocBytes += alloc;
        bool countCall = mode == 1;
        if (countCall) { s.Calls++; }
        if (charCurrentIsOutpost)
        {
            s.OutpostTicks += elapsed;
            s.OutpostAllocBytes += alloc;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EndCharSub(CharSubBucket bucket, CharSubHookState state)
    {
        byte mode = state.Mode;
        if (mode == 0) { return; }
        if (mode == 3 || !IsCapturing)
        {
            if (charSubDepth > 0) { charSubDepth--; }
            return;
        }
        EndCharSubAt(bucket, state, Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void BeginCharInvTransOpt(out CharSubHookState state) =>
        BeginCharSub(out state, countCall: true);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void EndCharInvTransOpt(CharSubHookState state) =>
        EndCharSub(CharSubBucket.UpdateInvTransforms, state);

    private static void CharSubPre(out CharSubHookState __state) => BeginCharSub(out __state, countCall: true);

    private static void CharInvGetAllPre(Inventory __instance, bool checkForDuplicates, out CharSubHookState __state)
    {
        if (checkForDuplicates || __instance is not CharacterInventory)
        {
            __state = default;
            return;
        }
        BeginCharSub(out __state, countCall: true);
    }

    private static void CharInvSetTransformPre(out CharSubHookState __state) => BeginCharSub(out __state, countCall: false);

#if CLIENT
    private static void CharProjSpecPost(CharSubHookState __state) => EndCharSub(CharSubBucket.UpdateProjSpecific, __state);
#endif
    private static void CharApplySePost(CharSubHookState __state) => EndCharSub(CharSubBucket.ApplyStatusEffects, __state);
    private static void CharInvTransPost(CharSubHookState __state) => EndCharSub(CharSubBucket.UpdateInvTransforms, __state);
    private static void CharControlPost(CharSubHookState __state) => EndCharSub(CharSubBucket.Control, __state);
    private static void CharMustDeselectPost(CharSubHookState __state) => EndCharSub(CharSubBucket.MustDeselect, __state);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BeginScope(ref ScopeTimer s)
    {
        if (s.Depth++ == 0)
        {
            s.AllocStart = GC.GetAllocatedBytesForCurrentThread();
            s.Start = Stopwatch.GetTimestamp();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EndScope(ref ScopeTimer s, ref long ticks, ref long alloc)
    {
        if (s.Depth <= 0) { return false; }
        if (--s.Depth != 0) { return false; }
        ticks += Math.Max(0, Stopwatch.GetTimestamp() - s.Start);
        alloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - s.AllocStart);
        return true;
    }

    private static void HumanAiPre() { if (IsCapturing) { BeginScope(ref humanAiScope); } }
    private static void HumanAiPost() { if (IsCapturing) { EndScope(ref humanAiScope, ref currentFrame.HumanAiTicks, ref currentFrame.HumanAiAlloc); } }

    private static void EnemyAiPre() { if (IsCapturing) { BeginScope(ref enemyAiScope); } }
    private static void EnemyAiPost() { if (IsCapturing) { EndScope(ref enemyAiScope, ref currentFrame.EnemyAiTicks, ref currentFrame.EnemyAiAlloc); } }

    private static void CharHealthPre(out CharSubHookState __state)
    {
        if (!IsCapturing)
        {
            __state = default;
            return;
        }
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        long ts = Stopwatch.GetTimestamp();
        if (charHealthScope.Depth++ == 0)
        {
            charHealthScope.AllocStart = alloc;
            charHealthScope.Start = ts;
        }
        BeginCharSubAt(ts, alloc, out __state, countCall: true);
    }

    private static void CharHealthPost(CharSubHookState __state)
    {
        if (!IsCapturing) { return; }
        long ts = Stopwatch.GetTimestamp();
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        if (charHealthScope.Depth > 0 && --charHealthScope.Depth == 0)
        {
            currentFrame.CharHealthTicks += Math.Max(0, ts - charHealthScope.Start);
            currentFrame.CharHealthAlloc += Math.Max(0, alloc - charHealthScope.AllocStart);
        }
        EndCharSubAt(CharSubBucket.CharacterHealth, __state, ts, alloc);
    }

    private static void RagdollPre() { if (IsCapturing) { ragdollAllocStart = GC.GetAllocatedBytesForCurrentThread(); ragdollStart = Stopwatch.GetTimestamp(); } }
    private static void RagdollPost() { if (IsCapturing) { currentFrame.RagdollTicks += Stopwatch.GetTimestamp() - ragdollStart; currentFrame.RagdollAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - ragdollAllocStart); } }

    private static void WorldStepPre() { if (IsCapturing) { BeginScope(ref worldStepScope); } }
    private static void WorldStepPost() { if (IsCapturing) { EndScope(ref worldStepScope, ref currentFrame.WorldStepTicks, ref currentFrame.WorldStepAlloc); } }

    private static void GameSessionPre() { if (IsCapturing) { BeginScope(ref gameSessionScope); } }
    private static void GameSessionPost() { if (IsCapturing) { EndScope(ref gameSessionScope, ref currentFrame.GameSessionTicks, ref currentFrame.GameSessionAlloc); } }

    private static void StatusEffectPre() { if (IsCapturing) { BeginScope(ref statusEffectScope); } }
    private static void StatusEffectPost() { if (IsCapturing) { EndScope(ref statusEffectScope, ref currentFrame.StatusEffectTicks, ref currentFrame.StatusEffectAlloc); } }

    private static void CharAnimPre() { if (IsCapturing) { BeginScope(ref charAnimScope); } }
    private static void CharAnimPost() { if (IsCapturing) { EndScope(ref charAnimScope, ref currentFrame.CharAnimTicks, ref currentFrame.CharAnimAlloc); } }

    private static void LevelPre() { if (IsCapturing) { BeginScope(ref levelScope); } }
    private static void LevelPost() { if (IsCapturing) { EndScope(ref levelScope, ref currentFrame.LevelTicks, ref currentFrame.LevelAlloc); } }

    private static void SubmarinePre() { if (IsCapturing) { BeginScope(ref subScope); } }
    private static void SubmarinePost() { if (IsCapturing) { EndScope(ref subScope, ref currentFrame.SubmarineTicks, ref currentFrame.SubmarineAlloc); } }

    private static void DhdUpdatePre() { if (IsCapturing) { BeginScope(ref dhdScope); } }
    private static void DhdUpdatePost() { if (IsCapturing) { EndScope(ref dhdScope, ref currentFrame.DhdUpdateTicks, ref currentFrame.DhdUpdateAlloc); } }

    private static bool IsCapturingOnMainThread() => IsCapturing && Environment.CurrentManagedThreadId == captureThreadId;
    private static bool IsCapturingOnMainTick() => IsCapturing && preUpdateStart != 0 && Environment.CurrentManagedThreadId == captureThreadId;

    private static void SteamMgrPre() { if (IsCapturingOnMainTick()) { BeginScope(ref steamMgrScope); } }
    private static void SteamMgrPost() { if (IsCapturingOnMainThread()) { EndScope(ref steamMgrScope, ref currentFrame.SteamTicks, ref currentFrame.SteamAlloc); } }

    private static void TaskPoolPre() { if (IsCapturingOnMainTick()) { BeginScope(ref taskPoolScope); } }
    private static void TaskPoolPost() { if (IsCapturingOnMainThread()) { EndScope(ref taskPoolScope, ref currentFrame.TaskPoolTicks, ref currentFrame.TaskPoolAlloc); } }

#if CLIENT
    private static void GameScreenDrawPost(GraphicsDevice graphics)
    {
        if (!IsCapturing || GameMain.Instance?.Paused == true) { return; }
        drawFrameCount++;
        GraphicsDevice? gd = graphics ?? GameMain.GraphicsDeviceManager?.GraphicsDevice;
        if (gd != null)
        {
            GraphicsMetrics m = gd.Metrics;
            metricsDrawCount += m.DrawCount;
            metricsPrimitiveCount += m.PrimitiveCount;
            metricsSpriteCount += m.SpriteCount;
            metricsTargetCount += m.TargetCount;
            metricsTextureCount += m.TextureCount;
            metricsFrameCount++;
        }
        hudCharScope.Depth = 0;
        hudCharHealthScope.Depth = 0;
        hudGameSessionScope.Depth = 0;
        hudGuiScope.Depth = 0;
    }

    private static void PresentPre()
    {
        if (!IsCapturing || GameMain.Instance?.Paused == true || Screen.Selected != GameMain.GameScreen) { return; }
        presentStart = Stopwatch.GetTimestamp();
    }

    private static void PresentPost()
    {
        if (!IsCapturing || presentStart == 0) { return; }
        long elapsed = Math.Max(0, Stopwatch.GetTimestamp() - presentStart);
        presentStart = 0;
        presentTotalTicks += elapsed;
        if (elapsed > presentMaxTicks) { presentMaxTicks = elapsed; }
        int idx = presentSampleCount;
        if ((uint)idx < (uint)presentSamples.Length)
        {
            presentSamples[idx] = elapsed;
            presentSampleCount = idx + 1;
        }
        presentCount++;
    }

    private static void HudCharPre() { if (IsCapturing && GameMain.Instance?.Paused != true && Screen.Selected == GameMain.GameScreen) { BeginScope(ref hudCharScope); } }
    private static void HudCharPost() { if (IsCapturing && EndScope(ref hudCharScope, ref hudCharTicks, ref hudCharAlloc)) { hudCharCalls++; } }

    private static void HudCharHealthPre() { if (IsCapturing && GameMain.Instance?.Paused != true && Screen.Selected == GameMain.GameScreen) { BeginScope(ref hudCharHealthScope); } }
    private static void HudCharHealthPost() { if (IsCapturing && EndScope(ref hudCharHealthScope, ref hudCharHealthTicks, ref hudCharHealthAlloc)) { hudCharHealthCalls++; } }

    private static void HudGameModePre() { if (IsCapturing && GameMain.Instance?.Paused != true && Screen.Selected == GameMain.GameScreen) { BeginScope(ref hudGameSessionScope); } }
    private static void HudGameModePost() { if (IsCapturing && EndScope(ref hudGameSessionScope, ref hudGameSessionTicks, ref hudGameSessionAlloc)) { hudGameSessionCalls++; } }

    private static void HudGuiPre() { if (IsCapturing && GameMain.Instance?.Paused != true && Screen.Selected == GameMain.GameScreen) { BeginScope(ref hudGuiScope); } }
    private static void HudGuiPost() { if (IsCapturing && EndScope(ref hudGuiScope, ref hudGuiTicks, ref hudGuiAlloc)) { hudGuiCalls++; } }

    private static void LightMgrPre() { if (IsCapturing) { BeginScope(ref lightMgrScope); } }
    private static void LightMgrPost() { if (IsCapturing) { EndScope(ref lightMgrScope, ref currentFrame.LightMgrTicks, ref currentFrame.LightMgrAlloc); } }

    private static void ParticleMgrPre() { if (IsCapturing) { BeginScope(ref particleMgrScope); } }
    private static void ParticleMgrPost() { if (IsCapturing) { EndScope(ref particleMgrScope, ref currentFrame.ParticleMgrTicks, ref currentFrame.ParticleMgrAlloc); } }

    private static void CameraPre() { if (IsCapturing && preUpdateStart != 0) { BeginScope(ref cameraScope); } }
    private static void CameraPost() { if (IsCapturing) { EndScope(ref cameraScope, ref currentFrame.CameraTicks, ref currentFrame.CameraAlloc); } }

    private static void AddToGuiPre() { if (IsCapturing && preUpdateStart != 0) { BeginScope(ref addToGuiScope); } }
    private static void AddToGuiPost() { if (IsCapturing) { EndScope(ref addToGuiScope, ref currentFrame.AddToGuiTicks, ref currentFrame.AddToGuiAlloc); } }

    private static void ClientAddToGuiPre() { if (IsCapturingOnMainTick()) { BeginScope(ref clientAddToGuiScope); } }
    private static void ClientAddToGuiPost() { if (IsCapturingOnMainThread()) { EndScope(ref clientAddToGuiScope, ref currentFrame.ClientAddToGuiTicks, ref currentFrame.ClientAddToGuiAlloc); } }

    private static void DebugConsolePre() { if (IsCapturingOnMainTick()) { BeginScope(ref debugConsoleScope); } }
    private static void DebugConsolePost() { if (IsCapturingOnMainThread()) { EndScope(ref debugConsoleScope, ref currentFrame.DebugConsoleTicks, ref currentFrame.DebugConsoleAlloc); } }

    private static void InputAndOverlayPre() { if (IsCapturingOnMainTick()) { BeginScope(ref inputOverlayScope); } }
    private static void InputAndOverlayPost() { if (IsCapturingOnMainThread()) { EndScope(ref inputOverlayScope, ref currentFrame.InputAndOverlayTicks, ref currentFrame.InputAndOverlayAlloc); } }

    private static void SoundPlayerPre() { if (IsCapturing) { BeginScope(ref soundPlayerScope); } }
    private static void SoundPlayerPost() { if (IsCapturing) { EndScope(ref soundPlayerScope, ref currentFrame.SoundPlayerTicks, ref currentFrame.SoundPlayerAlloc); } }
#elif SERVER
    private static void ServerNetPre() { if (IsCapturing) { BeginScope(ref serverNetScope); } }
    private static void ServerNetPost() { if (IsCapturing) { EndScope(ref serverNetScope, ref currentFrame.ServerNetTicks, ref currentFrame.ServerNetAlloc); } }
#endif

    private static void ClientNetPre() { if (IsCapturing) { clientNetAllocStart = GC.GetAllocatedBytesForCurrentThread(); clientNetStart = Stopwatch.GetTimestamp(); } }
    private static void ClientNetPost() { if (IsCapturing) { currentFrame.ClientNetTicks += Stopwatch.GetTimestamp() - clientNetStart; currentFrame.ClientNetAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - clientNetAllocStart); } }

#if CLIENT
    private static void ReadDataMsgPre(IReadMessage inc, out NetHookState __state)
    {
        if (!IsCapturing)
        {
            __state = default;
            return;
        }

        int headerByte = -1;
        if (inc != null && (inc.BitPosition & 7) == 0)
        {
            int bp = inc.BytePosition;
            byte[]? buf = inc.Buffer;
            if (buf != null && (uint)bp < (uint)inc.LengthBytes && (uint)bp < (uint)buf.Length)
            {
                headerByte = buf[bp];
            }
        }

        __state = new NetHookState
        {
            StartAlloc = GC.GetAllocatedBytesForCurrentThread(),
            StartTicks = Stopwatch.GetTimestamp(),
            Tag = headerByte
        };
    }

    private static void ReadDataMsgPost(NetHookState __state)
    {
        if (!IsCapturing || __state.StartTicks == 0) { return; }

        long elapsed = Stopwatch.GetTimestamp() - __state.StartTicks;
        long alloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - __state.StartAlloc);
        if (!pktAllocBuckets.TryGetValue(__state.Tag, out BucketStats? bucket))
        {
            bucket = new BucketStats();
            pktAllocBuckets[__state.Tag] = bucket;
        }
        bucket.Ticks += elapsed;
        bucket.AllocBytes += alloc;
        bucket.Calls++;
    }

    private static void NetTimerPre(out NetHookState __state)
    {
        if (!IsCapturing)
        {
            __state = default;
            return;
        }

        __state = new NetHookState
        {
            StartAlloc = GC.GetAllocatedBytesForCurrentThread(),
            StartTicks = Stopwatch.GetTimestamp()
        };
    }

    private static void RomCtorPre(bool isCompressed, out NetHookState __state)
    {
        if (!IsCapturing || Environment.CurrentManagedThreadId != captureThreadId)
        {
            __state = default;
            return;
        }

        __state = new NetHookState
        {
            StartAlloc = GC.GetAllocatedBytesForCurrentThread(),
            StartTicks = Stopwatch.GetTimestamp(),
            Tag = isCompressed ? (int)NetSubPhase.NetDecompress : (int)NetSubPhase.NetRomCopy
        };
    }

    private static void RomCtorPost(NetHookState __state)
    {
        if (!IsCapturing || __state.StartTicks == 0) { return; }
        RecordNetSubPhase((NetSubPhase)__state.Tag, __state);
    }

    private static void RecordFixedEvt(FixedEvtKind kind, NetHookState stateSample)
    {
        if (!IsCapturing || stateSample.StartTicks == 0) { return; }
        int idx = (int)kind;
        long elapsed = Stopwatch.GetTimestamp() - stateSample.StartTicks;
        long alloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - stateSample.StartAlloc);
        fixedEvtTicks[idx] += elapsed;
        fixedEvtAlloc[idx] += alloc;
        fixedEvtCalls[idx]++;
    }

    private static void RecordNetSubPhase(NetSubPhase phase, NetHookState stateSample)
    {
        if (!IsCapturing || stateSample.StartTicks == 0) { return; }
        int idx = (int)phase;
        long elapsed = Stopwatch.GetTimestamp() - stateSample.StartTicks;
        long alloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - stateSample.StartAlloc);
        netSubPhaseTicks[idx] += elapsed;
        netSubPhaseAlloc[idx] += alloc;
        netSubPhaseCalls[idx]++;
    }

    private static void EvtItemPost(Item __instance, NetHookState __state)
    {
        if (!IsCapturing || __state.StartTicks == 0) { return; }

        long elapsed = Stopwatch.GetTimestamp() - __state.StartTicks;
        long alloc = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - __state.StartAlloc);
        string key = __instance.Prefab?.Identifier.Value ?? "(null)";
        BucketStats? bucket;
        if (!itemEventBuckets.TryGetValue(key, out bucket))
        {
            if (itemEventBuckets.Count < MaxItemEventBuckets)
            {
                bucket = new BucketStats();
                itemEventBuckets[key] = bucket;
            }
            else
            {
                bucket = itemEventOverflowBucket;
            }
        }
        bucket.Ticks += elapsed;
        bucket.AllocBytes += alloc;
        bucket.Calls++;
    }

    private static void EvtCharacterPost(NetHookState __state) => RecordFixedEvt(FixedEvtKind.Character, __state);
    private static void EvtHullPost(NetHookState __state) => RecordFixedEvt(FixedEvtKind.Hull, __state);
    private static void EvtStructurePost(NetHookState __state) => RecordFixedEvt(FixedEvtKind.Structure, __state);
    private static void EvtSubmarinePost(NetHookState __state) => RecordFixedEvt(FixedEvtKind.Submarine, __state);
    private static void EvtLevelPost(NetHookState __state) => RecordFixedEvt(FixedEvtKind.Level, __state);
    private static void EvtLevelObjectManagerPost(NetHookState __state) => RecordFixedEvt(FixedEvtKind.LevelObjectManager, __state);
    private static void EvtEntitySpawnerPost(NetHookState __state) => RecordFixedEvt(FixedEvtKind.EntitySpawner, __state);
    private static void EvtRespawnManagerPost(NetHookState __state) => RecordFixedEvt(FixedEvtKind.RespawnManager, __state);
    private static void EvtPluginPost(NetHookState __state) => RecordFixedEvt(FixedEvtKind.Plugin, __state);

    private static void IngameCampaignPost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.IngameCampaign, __state);
    private static void IngameLobbyTogglePost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.IngameLobbyToggle, __state);
    private static void IngamePosCharPost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.IngamePosChar, __state);
    private static void IngamePosItemPost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.IngamePosItem, __state);
    private static void IngamePosSubPost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.IngamePosSub, __state);
    private static void IngameCharHealthPost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.IngameCharHealth, __state);
    private static void IngameEventsPost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.IngameEvents, __state);
    private static void IngameClientListPost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.IngameClientList, __state);
    private static void IngameChatPost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.IngameChat, __state);
    private static void NetSendIngamePost(NetHookState __state) => RecordNetSubPhase(NetSubPhase.NetSendIngame, __state);
#endif

    private static void GuiPre() { if (IsCapturing) { guiAllocStart = GC.GetAllocatedBytesForCurrentThread(); guiStart = Stopwatch.GetTimestamp(); } }
    private static void GuiPost() { if (IsCapturing) { currentFrame.GuiTicks += Stopwatch.GetTimestamp() - guiStart; currentFrame.GuiAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - guiAllocStart); } }

    private static void SoundMgrPre() { if (IsCapturing) { soundMgrAllocStart = GC.GetAllocatedBytesForCurrentThread(); soundMgrStart = Stopwatch.GetTimestamp(); } }
    private static void SoundMgrPost() { if (IsCapturing) { currentFrame.SoundTicks += Stopwatch.GetTimestamp() - soundMgrStart; currentFrame.SoundAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - soundMgrAllocStart); } }

    private static void CoroutinePre() { if (IsCapturing) { coroutineAllocStart = GC.GetAllocatedBytesForCurrentThread(); coroutineStart = Stopwatch.GetTimestamp(); } }
    private static void CoroutinePost() { if (IsCapturing) { currentFrame.CoroutineTicks += Stopwatch.GetTimestamp() - coroutineStart; currentFrame.CoroutineAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - coroutineAllocStart); } }

    private static void LuaCsThinkPre()
    {
        if (!IsCapturing) { return; }
        if (luaCsThinkDepth++ == 0)
        {
            luaCsThinkAllocStart = GC.GetAllocatedBytesForCurrentThread();
            luaCsThinkStart = Stopwatch.GetTimestamp();
        }
    }

    private static void LuaCsThinkPost()
    {
        if (!IsCapturing) { return; }
        if (--luaCsThinkDepth != 0) { return; }
        currentFrame.LuaCsThinkTicks += Stopwatch.GetTimestamp() - luaCsThinkStart;
        currentFrame.LuaCsThinkAlloc += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - luaCsThinkAllocStart);
    }

    private static void EmitReport()
    {
        int bn = Math.Max(1, baselineCaptured);
        FrameSample[] bValid = baselineSamples.Take(bn).ToArray();
        double[] bTotals = bValid.Select(f => f.TotalTicks * TicksToMs).OrderBy(x => x).ToArray();
        double bAllocKb = bValid.Average(f => f.AllocBytes) / 1024.0;
        double bAllocMbSec = (bValid.Sum(f => f.AllocBytes) / (1024.0 * 1024.0)) / (bn / 60.0);

        int n = Math.Max(1, capturedFrames);
        FrameSample[] valid = frameSamples.Take(n).ToArray();
        double[] totalsMs = valid.Select(f => f.TotalTicks * TicksToMs).OrderBy(x => x).ToArray();

        double avgTotal = totalsMs.Average();
        double p50 = totalsMs[n / 2];
        double p95 = totalsMs[Math.Min(n - 1, (int)(n * 0.95))];
        double maxTotal = totalsMs[n - 1];

        double AvgMs(Func<FrameSample, long> sel) => valid.Average(f => sel(f) * TicksToMs);
        double AvgKb(Func<FrameSample, long> sel) => valid.Average(f => sel(f)) / 1024.0;

        double avgGameScreen = AvgMs(f => f.GameScreenTicks), kbGameScreen = AvgKb(f => f.GameScreenAlloc);
        double avgMapEntity = AvgMs(f => f.MapEntityTicks), kbMapEntity = AvgKb(f => f.MapEntityAlloc);
        double avgItems = AvgMs(f => f.ItemsLoopTicks), kbItems = AvgKb(f => f.ItemsLoopAlloc);
        double avgPowered = AvgMs(f => f.PoweredTicks), kbPowered = AvgKb(f => f.PoweredAlloc);
        double avgSprites = AvgMs(f => f.SpriteStatesTicks);
        double avgChar = AvgMs(f => f.CharUpdateTicks), kbChar = AvgKb(f => f.CharUpdateAlloc);
        double avgHumanAi = AvgMs(f => f.HumanAiTicks), kbHumanAi = AvgKb(f => f.HumanAiAlloc);
        double avgEnemyAi = AvgMs(f => f.EnemyAiTicks), kbEnemyAi = AvgKb(f => f.EnemyAiAlloc);
        double avgCharHealth = AvgMs(f => f.CharHealthTicks), kbCharHealth = AvgKb(f => f.CharHealthAlloc);
        double avgRagdoll = AvgMs(f => f.RagdollTicks), kbRagdoll = AvgKb(f => f.RagdollAlloc);
        double avgWorldStep = AvgMs(f => f.WorldStepTicks), kbWorldStep = AvgKb(f => f.WorldStepAlloc);
        double avgGameSession = AvgMs(f => f.GameSessionTicks), kbGameSession = AvgKb(f => f.GameSessionAlloc);
        double avgStatusEffect = AvgMs(f => f.StatusEffectTicks), kbStatusEffect = AvgKb(f => f.StatusEffectAlloc);
        double avgCharAnim = AvgMs(f => f.CharAnimTicks), kbCharAnim = AvgKb(f => f.CharAnimAlloc);
        double avgLevel = AvgMs(f => f.LevelTicks), kbLevel = AvgKb(f => f.LevelAlloc);
        double avgSubmarine = AvgMs(f => f.SubmarineTicks), kbSubmarine = AvgKb(f => f.SubmarineAlloc);
        double avgDhdUpdate = AvgMs(f => f.DhdUpdateTicks), kbDhdUpdate = AvgKb(f => f.DhdUpdateAlloc);
#if CLIENT
        double avgLightMgr = AvgMs(f => f.LightMgrTicks), kbLightMgr = AvgKb(f => f.LightMgrAlloc);
        double avgParticleMgr = AvgMs(f => f.ParticleMgrTicks), kbParticleMgr = AvgKb(f => f.ParticleMgrAlloc);
        double avgCamera = AvgMs(f => f.CameraTicks), kbCamera = AvgKb(f => f.CameraAlloc);
        double avgAddToGui = AvgMs(f => f.AddToGuiTicks), kbAddToGui = AvgKb(f => f.AddToGuiAlloc);
        double avgClientAddToGui = AvgMs(f => f.ClientAddToGuiTicks), kbClientAddToGui = AvgKb(f => f.ClientAddToGuiAlloc);
        double avgDebugConsole = AvgMs(f => f.DebugConsoleTicks), kbDebugConsole = AvgKb(f => f.DebugConsoleAlloc);
        double avgInputOverlay = AvgMs(f => f.InputAndOverlayTicks), kbInputOverlay = AvgKb(f => f.InputAndOverlayAlloc);
        double avgSoundPlayer = AvgMs(f => f.SoundPlayerTicks), kbSoundPlayer = AvgKb(f => f.SoundPlayerAlloc);
        double avgClientNet = AvgMs(f => f.ClientNetTicks), kbClientNet = AvgKb(f => f.ClientNetAlloc);
        double avgGui = AvgMs(f => f.GuiTicks), kbGui = AvgKb(f => f.GuiAlloc);
        double avgSound = AvgMs(f => f.SoundTicks), kbSound = AvgKb(f => f.SoundAlloc);
#elif SERVER
        double avgServerNet = AvgMs(f => f.ServerNetTicks), kbServerNet = AvgKb(f => f.ServerNetAlloc);
#endif
        double avgCoro = AvgMs(f => f.CoroutineTicks), kbCoro = AvgKb(f => f.CoroutineAlloc);
        double avgLuaCsThink = AvgMs(f => f.LuaCsThinkTicks), kbLuaCsThink = AvgKb(f => f.LuaCsThinkAlloc);
        double avgSteam = AvgMs(f => f.SteamTicks), kbSteam = AvgKb(f => f.SteamAlloc);
        double avgTaskPool = AvgMs(f => f.TaskPoolTicks), kbTaskPool = AvgKb(f => f.TaskPoolAlloc);
        double avgAllocKb = AvgKb(f => f.AllocBytes);
        double avgGsKnown = avgMapEntity + avgChar + avgHumanAi + avgEnemyAi + avgRagdoll + avgWorldStep + avgGameSession + avgStatusEffect + avgCharAnim + avgLevel + avgSubmarine
#if CLIENT
            + avgLightMgr + avgParticleMgr + avgCamera
#endif
            + (dhdUpdatePatched ? avgDhdUpdate : 0.0);
        double kbGsKnown = kbMapEntity + kbChar + kbHumanAi + kbEnemyAi + kbRagdoll + kbWorldStep + kbGameSession + kbStatusEffect + kbCharAnim + kbLevel + kbSubmarine
#if CLIENT
            + kbLightMgr + kbParticleMgr + kbCamera
#endif
            + (dhdUpdatePatched ? kbDhdUpdate : 0.0);
        double avgGsOther = avgGameScreen - avgGsKnown;
        double kbGsOther = kbGameScreen - kbGsKnown;
#if CLIENT
        double avgOtherPost = avgTotal - avgGameScreen - avgClientNet - avgGui - avgAddToGui - avgClientAddToGui - avgSound - avgSoundPlayer - avgCoro - avgSteam - avgTaskPool - avgDebugConsole - avgInputOverlay;
        double kbOtherPost = avgAllocKb - kbGameScreen - kbClientNet - kbGui - kbAddToGui - kbClientAddToGui - kbSound - kbSoundPlayer - kbCoro - kbSteam - kbTaskPool - kbDebugConsole - kbInputOverlay;
#elif SERVER
        double avgOtherPost = avgTotal - avgGameScreen - avgServerNet - avgCoro - avgSteam - avgTaskPool;
        double kbOtherPost = avgAllocKb - kbGameScreen - kbServerNet - kbCoro - kbSteam - kbTaskPool;
#endif
        double allocMbPerSec = (valid.Sum(f => f.AllocBytes) / (1024.0 * 1024.0)) / (n / 60.0);
        string warmupSuffix = hasWarmupTick
            ? $" | tick0Warmup={warmupTickTicks * TicksToMs:F2}ms/{warmupTickAlloc / 1024.0:F1}KB (excluded)"
            : "";

        var sb = new StringBuilder(8192);
        sb.AppendLine($"=== {BaroTurboPlugin.DisplayName} v{BaroTurboPlugin.Version} Profile (Active={(snapTurboEnabled ? "ON" : "OFF")} | {bn} unhooked + {n} hooked ticks, {patchedComponentMethodCount} component types) ===");
        sb.AppendLine($"Mode: MPClient={snapIsMpClient} MPServer={snapIsMpServer} | Items={snapTotalItems} (active={snapActiveItems}, outpost={snapOutpostItems}, outpostActive={snapOutpostActiveItems}) | Chars={snapTotalChars} (enabled={snapEnabledChars}, simple={snapSimpleChars}, outpost={snapOutpostChars}) | Hulls={snapHulls} Gaps={snapGaps}");
        sb.AppendLine($"UNHOOKED BASELINE ({bn}t): avg={bTotals.Average():F2}ms p50={bTotals[bn/2]:F2}ms p95={bTotals[Math.Min(bn-1,(int)(bn*0.95))]:F2}ms max={bTotals[bn-1]:F2}ms | GC={bValid.Sum(f=>f.Gc0)}/{bValid.Sum(f=>f.Gc1)}/{bValid.Sum(f=>f.Gc2)} | alloc={bAllocKb:F1} KB/tick ({bAllocMbSec:F1} MB/sec)");
        sb.AppendLine($"HOOKED CAPTURE    ({n}t): avg={avgTotal:F2}ms p50={p50:F2}ms p95={p95:F2}ms max={maxTotal:F2}ms | GC={valid.Sum(f=>f.Gc0)}/{valid.Sum(f=>f.Gc1)}/{valid.Sum(f=>f.Gc2)} | alloc={avgAllocKb:F1} KB/tick ({allocMbPerSec:F1} MB/sec){warmupSuffix}");
        sb.AppendLine($"{BaroTurboPlugin.DisplayName} Opts: Active={(snapTurboEnabled ? "ON" : "OFF")} | LuaCs={LuaCsFastPath.BindStatus} | Vanilla={VanillaFastPaths.PatchedCount}");
        sb.AppendLine($"  LuaCs Subscribers: {LuaCsFastPath.GetSubscriberSummary()}");
        sb.AppendLine($"  Baseline Hits/tick: luaSendSig={baseSkipSendSig/(double)bn:F0}, luaSE={baseSkipSe/(double)bn:F0}, luaAff={baseSkipAff/(double)bn:F0}, luaGap={baseSkipGap/(double)bn:F0}, luaNet={baseSkipNet/(double)bn:F0}, luaOth={baseSkipOth/(double)bn:F0} | unwiredSig={baseUnwired/(double)bn:F0}, nullSnd={baseNullSnd/(double)bn:F0}, oorSnd={baseOorSnd/(double)bn:F0}, emptyDmg={baseEmptyDmg/(double)bn:F0}");
        sb.AppendLine($"  CharacterOpt: {CharacterAndAfflictionOpt.GetSummaryStatic()}");
        BaroTurboPlugin.AppendProfilerModuleSummaries(sb);
#if CLIENT
        sb.AppendLine();
        sb.AppendLine("--- Client Draw & FPS ---");
        double avgFps = 0.0, avgDrawMs = 0.0, avgDrawMapMs = 0.0, avgDrawHudMs = 0.0, avgPcUpdMs = 0.0;
        if (perfSamples > 0)
        {
            avgFps = perfFpsSum / perfSamples;
            avgDrawMs = perfDrawMsSum / perfSamples;
            avgDrawMapMs = perfDrawMapMsSum / perfSamples;
            avgDrawHudMs = perfDrawHudMsSum / perfSamples;
            avgPcUpdMs = perfUpdateMsSum / perfSamples;
        }
        else if (GameMain.PerformanceCounter != null)
        {
            avgFps = GameMain.PerformanceCounter.AverageFramesPerSecond;
            avgDrawMs = GameMain.PerformanceCounter.GetAverageElapsedMillisecs("Draw");
            avgDrawMapMs = GameMain.PerformanceCounter.GetAverageElapsedMillisecs("Draw:Map");
            avgDrawHudMs = GameMain.PerformanceCounter.GetAverageElapsedMillisecs("Draw:HUD");
            avgPcUpdMs = GameMain.PerformanceCounter.GetAverageElapsedMillisecs("Update");
        }
        int fpsFrames = drawFrameCount > 0 ? drawFrameCount : presentCount;
        double wallSec = captureWallEndTs > captureWallStartTs
            ? (captureWallEndTs - captureWallStartTs) / (double)Stopwatch.Frequency
            : n / 60.0;
        double trueFps = wallSec > 0.0 ? fpsFrames / wallSec : 0.0;
        double avgFrameMs = trueFps > 0.0 ? 1000.0 / trueFps : 0.0;
        double capPerfFps = capPerfSamples > 0 ? capPerfFpsSum / capPerfSamples : avgFps;
        string f3Flag = readDebugConsoleIsOpen == null
            ? "UNKNOWN"
            : (baselineF3OpenTicks > 0 ? $"YES ({baselineF3OpenTicks}/{bn}t)" : $"NO (0/{bn}t)");
        sb.AppendLine($"  Baseline PerfCounter: PerfCounterFPS={avgFps:F1} | Draw={avgDrawMs:F2}ms (Draw:Map={avgDrawMapMs:F2}ms, Draw:HUD={avgDrawHudMs:F2}ms) | Update={avgPcUpdMs:F2}ms | DebugConsoleOpen={f3Flag}");
        sb.AppendLine($"  Capture FPS:          TrueFPS={trueFps:F1} (avg frame={avgFrameMs:F2}ms, {fpsFrames}f/{wallSec:F2}s) | PerfCounterFPS={capPerfFps:F1}");
        if (presentCount > 0 && presentSampleCount > 0)
        {
            Array.Sort(presentSamples, 0, presentSampleCount);
            double avgPresMs = (presentTotalTicks * TicksToMs) / presentCount;
            double p50PresMs = presentSamples[presentSampleCount / 2] * TicksToMs;
            double p95PresMs = presentSamples[Math.Min(presentSampleCount - 1, (int)(presentSampleCount * 0.95))] * TicksToMs;
            double maxPresMs = presentMaxTicks * TicksToMs;
            sb.AppendLine($"  Present ({presentHookTargetName}): avg={avgPresMs:F2}ms p50={p50PresMs:F2}ms p95={p95PresMs:F2}ms max={maxPresMs:F2}ms ({presentCount} calls)");
        }
        if (metricsFrameCount > 0)
        {
            double mf = metricsFrameCount;
            sb.AppendLine($"  GraphicsDevice.Metrics/frame ({metricsFrameCount}f): DrawCount={metricsDrawCount / mf:F1} | PrimitiveCount={metricsPrimitiveCount / mf:F0} | SpriteCount={metricsSpriteCount / mf:F0} | TargetCount={metricsTargetCount / mf:F1} | TextureCount={metricsTextureCount / mf:F1}");
        }
        if (fpsFrames > 0 && (hudCharPatched || hudCharHealthPatched || hudGameModePatched || hudGuiPatched))
        {
            double df = fpsFrames;
            double msCharHud = hudCharTicks * TicksToMs / df, kbCharHud = hudCharAlloc / (1024.0 * df);
            double msCharHealthHud = hudCharHealthTicks * TicksToMs / df, kbCharHealthHud = hudCharHealthAlloc / (1024.0 * df);
            double msCharDrawHud = msCharHud + msCharHealthHud, kbCharDrawHud = kbCharHud + kbCharHealthHud;
            double msGameSessHud = hudGameSessionTicks * TicksToMs / df, kbGameSessHud = hudGameSessionAlloc / (1024.0 * df);
            double msGuiDraw = hudGuiTicks * TicksToMs / df, kbGuiDraw = hudGuiAlloc / (1024.0 * df);
            double msHudSum = msCharDrawHud + msGameSessHud + msGuiDraw;
            sb.AppendLine($"  Draw:HUD split ({fpsFrames}f, sum={msHudSum:F3}ms): Char.DrawHUD={msCharDrawHud:F3}ms/{kbCharDrawHud:F1}KB (HUD={msCharHud:F3}ms Health={msCharHealthHud:F3}ms) | GameSession.Draw={msGameSessHud:F3}ms/{kbGameSessHud:F1}KB | GUI.Draw={msGuiDraw:F3}ms/{kbGuiDraw:F1}KB");
        }
        sb.AppendLine($"  {ClientDrawMapAndHudCacheOpt.GetHudCacheBrief()}");
        if (hasExtDrawSnapshot && fpsFrames > 0)
        {
            double df = fpsFrames;
            long waitTicks = Math.Max(0, extDrawEnd.waitTicks - extDrawStart.waitTicks);
            long waitCalls = Math.Max(0, extDrawEnd.waitCalls - extDrawStart.waitCalls);
            long hudRefTicks = Math.Max(0, extDrawEnd.hudRefreshTicks - extDrawStart.hudRefreshTicks);
            long hudRefCalls = Math.Max(0, extDrawEnd.hudRefreshCalls - extDrawStart.hudRefreshCalls);
            sb.AppendLine($"  FrameLimitWait ({fpsFrames}f): avg={waitTicks * TicksToMs / df:F3}ms/frame ({waitCalls / df:F2} calls/frame, {waitCalls} total) | HudCacheRefresh: avg={hudRefTicks * TicksToMs / df:F3}ms/frame ({hudRefCalls / df:F2} calls/frame, {hudRefCalls} total)");
        }
        var drawMapSubs = new (string Key, double Ms)[DrawMapSubKeys.Length];
        double drawMapSubSum = 0.0;
        for (int i = 0; i < DrawMapSubKeys.Length; i++)
        {
            double ms = perfSamples > 0
                ? perfDrawMapSubSums[i] / perfSamples
                : (GameMain.PerformanceCounter?.GetAverageElapsedMillisecs(DrawMapSubKeys[i]) ?? 0.0);
            drawMapSubs[i] = (DrawMapSubKeys[i], ms);
            drawMapSubSum += ms;
        }
        Array.Sort(drawMapSubs, static (a, b) => b.Ms.CompareTo(a.Ms));
        sb.AppendLine($"  Draw:Map sub-buckets (baseline avg, sum={drawMapSubSum:F3}ms / Draw:Map={avgDrawMapMs:F3}ms):");
        for (int i = 0; i < drawMapSubs.Length; i++)
        {
            sb.AppendLine($"    {drawMapSubs[i].Key,-30} {drawMapSubs[i].Ms,6:F3} ms");
        }
        if (pktAllocBuckets.Count > 0)
        {
            var pktEntries = new List<(string Name, long Ticks, long Alloc, long Calls)>(pktAllocBuckets.Count);
            foreach (var kv in pktAllocBuckets)
            {
                if (kv.Value.Calls == 0) { continue; }
                string pktLabel = kv.Key < 0
                    ? "Pkt:unaligned"
                    : (Enum.IsDefined((ServerPacketHeader)kv.Key)
                        ? "Pkt:" + ((ServerPacketHeader)kv.Key).ToString()
                        : $"Pkt:0x{kv.Key:X2}");
                pktEntries.Add((pktLabel, kv.Value.Ticks, kv.Value.AllocBytes, kv.Value.Calls));
            }
            if (pktEntries.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("--- Top Client Net Packets (Pkt:*) ---");
                foreach (var entry in pktEntries.OrderByDescending(e => e.Alloc).ThenByDescending(e => e.Ticks).Take(8))
                {
                    sb.AppendLine($"  {entry.Name,-28} {entry.Alloc/(1024.0*n),6:F1} KB/tick | {entry.Ticks*TicksToMs/n,6:F3} ms | {entry.Calls/(double)n,6:F1} calls/tick");
                }
            }
        }

        var subPhaseEntries = new List<(string Name, long Ticks, long Alloc, long Calls)>((int)NetSubPhase.Count);
        for (int i = 0; i < (int)NetSubPhase.Count; i++)
        {
            if (netSubPhaseCalls[i] > 0)
            {
                subPhaseEntries.Add((NetSubPhaseNames[i], netSubPhaseTicks[i], netSubPhaseAlloc[i], netSubPhaseCalls[i]));
            }
        }
        if (subPhaseEntries.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- Inside UPDATE_INGAME & ClientNet (Ingame:* / Net:*) ---");
            foreach (var entry in subPhaseEntries.OrderByDescending(e => e.Alloc).ThenByDescending(e => e.Ticks))
            {
                sb.AppendLine($"  {entry.Name,-28} {entry.Alloc/(1024.0*n),6:F1} KB/tick | {entry.Ticks*TicksToMs/n,6:F3} ms | {entry.Calls/(double)n,6:F1} calls/tick");
            }
        }

        var evtEntries = new List<(string Name, long Ticks, long Alloc, long Calls)>(itemEventBuckets.Count + (int)FixedEvtKind.Count + 1);
        for (int i = 0; i < (int)FixedEvtKind.Count; i++)
        {
            if (fixedEvtCalls[i] > 0)
            {
                evtEntries.Add((FixedEvtNames[i], fixedEvtTicks[i], fixedEvtAlloc[i], fixedEvtCalls[i]));
            }
        }
        foreach (var kv in itemEventBuckets)
        {
            if (kv.Value.Calls == 0) { continue; }
            evtEntries.Add(("Evt:Item." + kv.Key, kv.Value.Ticks, kv.Value.AllocBytes, kv.Value.Calls));
        }
        if (itemEventOverflowBucket.Calls > 0)
        {
            evtEntries.Add(("Evt:Item.(other)", itemEventOverflowBucket.Ticks, itemEventOverflowBucket.AllocBytes, itemEventOverflowBucket.Calls));
        }
        if (evtEntries.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- Top 8 Entity Events (Evt:*) ---");
            foreach (var entry in evtEntries.OrderByDescending(e => e.Alloc).ThenByDescending(e => e.Ticks).Take(8))
            {
                sb.AppendLine($"  {entry.Name,-28} {entry.Alloc/(1024.0*n),6:F1} KB/tick | {entry.Ticks*TicksToMs/n,6:F3} ms | {entry.Calls/(double)n,6:F1} calls/tick");
            }
        }
#endif
        sb.AppendLine();
        sb.AppendLine("--- Existing Harmony Patches on Core Update Methods ---");
        sb.Append(existingPatchesSummary);
        sb.AppendLine();
        sb.AppendLine("--- Top-Level Update Breakdown (avg ms/tick | alloc KB/tick on main thread) ---");
        sb.AppendLine($"  GameScreen.Update:     {avgGameScreen,6:F3} ms | {kbGameScreen,7:F1} KB");
        sb.AppendLine($"    MapEntity.UpdateAll: {avgMapEntity,6:F3} ms | {kbMapEntity,7:F1} KB");
        sb.AppendLine($"      Item.Update loop:  {avgItems,6:F3} ms | {kbItems,7:F1} KB  (Outpost={totalOutpostItemTicks*TicksToMs/n:F3}ms/{totalOutpostItemAlloc/(1024.0*n):F1}KB  MainSub={totalMainSubItemTicks*TicksToMs/n:F3}ms/{totalMainSubItemAlloc/(1024.0*n):F1}KB)");
        sb.AppendLine($"      Powered.UpdatePwr: {avgPowered,6:F3} ms | {kbPowered,7:F1} KB");
        sb.AppendLine($"      SpriteStates:      {avgSprites,6:F3} ms");
        sb.AppendLine($"    Character.Update:    {avgChar,6:F3} ms | {kbChar,7:F1} KB  (Outpost={totalOutpostCharTicks*TicksToMs/n:F3}ms/{totalOutpostCharAlloc/(1024.0*n):F1}KB/{totalOutpostCharCalls/(double)n:F0}  Other={totalCrewCharTicks*TicksToMs/n:F3}ms/{totalCrewCharAlloc/(1024.0*n):F1}KB/{totalCrewCharCalls/(double)n:F0})");
        sb.AppendLine($"      CharacterHealth:   {avgCharHealth,6:F3} ms | {kbCharHealth,7:F1} KB");
        sb.AppendLine($"    HumanAIController:   {avgHumanAi,6:F3} ms | {kbHumanAi,7:F1} KB");
        sb.AppendLine($"    EnemyAIController:   {avgEnemyAi,6:F3} ms | {kbEnemyAi,7:F1} KB");
        sb.AppendLine($"    Char.UpdateAnimAll:  {avgCharAnim,6:F3} ms | {kbCharAnim,7:F1} KB");
        sb.AppendLine($"    Ragdoll.UpdateAll:   {avgRagdoll,6:F3} ms | {kbRagdoll,7:F1} KB");
        sb.AppendLine($"    World.Step:          {avgWorldStep,6:F3} ms | {kbWorldStep,7:F1} KB");
        sb.AppendLine($"    GameSession.Update:  {avgGameSession,6:F3} ms | {kbGameSession,7:F1} KB");
        sb.AppendLine($"    StatusEffect.UpdAll: {avgStatusEffect,6:F3} ms | {kbStatusEffect,7:F1} KB");
        sb.AppendLine($"    Level.Update:        {avgLevel,6:F3} ms | {kbLevel,7:F1} KB");
        sb.AppendLine($"    Submarine.Update:    {avgSubmarine,6:F3} ms | {kbSubmarine,7:F1} KB");
#if CLIENT
        sb.AppendLine($"    LightManager.Update: {avgLightMgr,6:F3} ms | {kbLightMgr,7:F1} KB");
        sb.AppendLine($"    ParticleMgr.Update:  {avgParticleMgr,6:F3} ms | {kbParticleMgr,7:F1} KB");
        sb.AppendLine($"    Camera.MoveCamera:   {avgCamera,6:F3} ms | {kbCamera,7:F1} KB");
#endif
        if (dhdUpdatePatched)
        {
            sb.AppendLine($"    DHD.Update:          {avgDhdUpdate,6:F3} ms | {kbDhdUpdate,7:F1} KB");
        }
        sb.AppendLine($"    GameScreen.Other:    {avgGsOther,6:F3} ms | {kbGsOther,7:F1} KB");
#if CLIENT
        sb.AppendLine($"  GameClient.Update:     {avgClientNet,6:F3} ms | {kbClientNet,7:F1} KB");
        sb.AppendLine($"  GUI.Update:            {avgGui,6:F3} ms | {kbGui,7:F1} KB");
        sb.AppendLine($"  GameScreen.AddToGUI:   {avgAddToGui,6:F3} ms | {kbAddToGui,7:F1} KB");
        sb.AppendLine($"  SoundManager.Update:   {avgSound,6:F3} ms | {kbSound,7:F1} KB");
        sb.AppendLine($"  SoundPlayer.Update:    {avgSoundPlayer,6:F3} ms | {kbSoundPlayer,7:F1} KB");
#elif SERVER
        sb.AppendLine($"  GameServer.Update:     {avgServerNet,6:F3} ms | {kbServerNet,7:F1} KB");
#endif
        if (luaCsThinkPatched)
        {
            double avgCoroVanilla = Math.Max(0.0, avgCoro - avgLuaCsThink);
            double kbCoroVanilla = Math.Max(0.0, kbCoro - kbLuaCsThink);
            sb.AppendLine($"  CoroutineManager:      {avgCoro,6:F3} ms | {kbCoro,7:F1} KB  (vanilla={avgCoroVanilla:F3}ms/{kbCoroVanilla:F1}KB)");
            sb.AppendLine($"    LuaCs Think:         {avgLuaCsThink,6:F3} ms | {kbLuaCsThink,7:F1} KB");
        }
        else
        {
            sb.AppendLine($"  CoroutineManager:      {avgCoro,6:F3} ms | {kbCoro,7:F1} KB");
        }
        sb.AppendLine($"  SteamManager.Update:   {avgSteam,6:F3} ms | {kbSteam,7:F1} KB");
        sb.AppendLine($"  TaskPool.Update:       {avgTaskPool,6:F3} ms | {kbTaskPool,7:F1} KB");
#if CLIENT
        sb.AppendLine($"  DebugConsole.Update:   {avgDebugConsole,6:F3} ms | {kbDebugConsole,7:F1} KB");
        sb.AppendLine($"  Client.AddToGUI:       {avgClientAddToGui,6:F3} ms | {kbClientAddToGui,7:F1} KB");
        sb.AppendLine($"  Input/SocialOverlay:   {avgInputOverlay,6:F3} ms | {kbInputOverlay,7:F1} KB");
#endif
        sb.AppendLine($"  Other (PluginHooks):   {avgOtherPost,6:F3} ms | {kbOtherPost,7:F1} KB");
        if (!string.IsNullOrEmpty(pluginUpdateHooksSummary))
        {
            sb.Append(pluginUpdateHooksSummary);
        }
        sb.AppendLine();

        bool anySparsePhase = false;
        for (int i = 0; i < (int)SparsePhase.Count; i++)
        {
            if (sparsePhaseTicks[i] > 0)
            {
                anySparsePhase = true;
                break;
            }
        }
        if (anySparsePhase)
        {
            long sumDirectCompTicks = 0, sumDirectCompAlloc = 0, sumDirectCompCalls = 0;
            for (int k = 0; k < MaxDirectCompKinds; k++)
            {
                sumDirectCompTicks += directCompTicks[k];
                sumDirectCompAlloc += directCompAlloc[k];
                sumDirectCompCalls += directCompCalls[k];
            }

            sb.AppendLine("--- MapEntity.UpdateAll Internal Phases (Turbo=ON) ---");
            for (int i = 0; i < (int)SparsePhase.Count; i++)
            {
                if (sparsePhaseCalls[i] == 0 && sparsePhaseTicks[i] == 0 && sparsePhaseAlloc[i] == 0) { continue; }
                sb.AppendLine($"  {SparsePhaseNames[i] + ":",-20} {sparsePhaseTicks[i]*TicksToMs/n,6:F3} ms | {sparsePhaseAlloc[i]/(1024.0*n),6:F1} KB | {sparsePhaseCalls[i]/(double)n,6:F1} calls/tick");
                if (i == (int)SparsePhase.ActiveItems)
                {
                    if (sumDirectCompCalls > 0)
                        sb.AppendLine($"    {"DirectComps:",-18} {sumDirectCompTicks*TicksToMs/n,6:F3} ms | {sumDirectCompAlloc/(1024.0*n),6:F1} KB | {sumDirectCompCalls/(double)n,6:F1} calls/tick");
                    if (totalFallbackCompCalls > 0)
                    {
                        sb.AppendLine($"    {"FallbackComps:",-18} {totalFallbackCompTicks*TicksToMs/n,6:F3} ms | {totalFallbackCompAlloc/(1024.0*n),6:F1} KB | {totalFallbackCompCalls/(double)n,6:F1} calls/tick");
                        foreach (var kv in fallbackCompBuckets.Where(k => k.Value.Calls > 0).OrderByDescending(k => k.Value.Ticks).Take(10))
                        {
                            sb.AppendLine($"      {kv.Key.Name + ":",-22} {kv.Value.Ticks*TicksToMs/n,6:F3} ms | {kv.Value.AllocBytes/(1024.0*n),6:F1} KB | {kv.Value.Calls/(double)n,6:F1} calls/tick");
                        }
                    }
                    if (totalClientSoundBlockCalls > 0)
                        sb.AppendLine($"    {"ClientSoundBlock:",-18} {totalClientSoundBlockTicks*TicksToMs/n,6:F3} ms | {totalClientSoundBlockAlloc/(1024.0*n),6:F1} KB | {totalClientSoundBlockCalls/(double)n,6:F1} calls/tick");
                    if (totalDirectItemSeCalls > 0)
                        sb.AppendLine($"    {"DirectItemSE:",-18} {totalDirectItemSeTicks*TicksToMs/n,6:F3} ms | {totalDirectItemSeAlloc/(1024.0*n),6:F1} KB | {totalDirectItemSeCalls/(double)n,6:F1} calls/tick");
                    if (totalDirectCompSeCalls > 0)
                        sb.AppendLine($"    {"DirectCompSE:",-18} {totalDirectCompSeTicks*TicksToMs/n,6:F3} ms | {totalDirectCompSeAlloc/(1024.0*n),6:F1} KB | {totalDirectCompSeCalls/(double)n,6:F1} calls/tick");
                    if (totalActiveCondCalls > 0)
                        sb.AppendLine($"    {"ActiveCond:",-18} {totalActiveCondTicks*TicksToMs/n,6:F3} ms |           | {totalActiveCondCalls/(double)n,6:F1} calls/tick");
                    if (totalLooseBodyWaterCalls > 0)
                        sb.AppendLine($"    {"LooseBodyWater:",-18} {totalLooseBodyWaterTicks*TicksToMs/n,6:F3} ms | {totalLooseBodyWaterAlloc/(1024.0*n),6:F1} KB | {totalLooseBodyWaterCalls/(double)n,6:F1} calls/tick");
                }
            }
            sb.AppendLine();
        }

        sb.AppendLine("--- Inside Character.Update: Sub-Buckets (avg ms/tick | KB/tick | calls/tick) ---");
        long knownCharTicks = 0, knownCharAlloc = 0;
        long knownOutpostCharTicks = 0, knownOutpostCharAlloc = 0;
        for (int i = 0; i < (int)CharSubBucket.Count; i++)
        {
#if SERVER
            if (i == (int)CharSubBucket.UpdateProjSpecific) { continue; }
#endif
            CharSubStats s = charSubStats[i];
            knownCharTicks += s.Ticks;
            knownCharAlloc += s.AllocBytes;
            knownOutpostCharTicks += s.OutpostTicks;
            knownOutpostCharAlloc += s.OutpostAllocBytes;

            string suffix = i switch
            {
                (int)CharSubBucket.UpdateProjSpecific => charProjSpecPatched ? "" : " [unpatched]",
                (int)CharSubBucket.ApplyStatusEffects => charApplySePatched ? "" : " [unpatched]",
                (int)CharSubBucket.UpdateInvTransforms => charInvTransPatched ? (charInvTransUsingOptHelper ? " [opt]" : " [vanilla]") : " [unpatched]",
                (int)CharSubBucket.Control => charControlPatched ? "" : " [unpatched]",
                (int)CharSubBucket.MustDeselect => charMustDeselectPatched ? "" : " [unpatched]",
                _ => ""
            };
            string label = CharSubBucketNames[i] + suffix + ":";
            double bMs = s.Ticks * TicksToMs / n;
            double bKb = s.AllocBytes / (1024.0 * n);
            double bCalls = s.Calls / (double)n;
            double outMs = s.OutpostTicks * TicksToMs / n;
            double outKb = s.OutpostAllocBytes / (1024.0 * n);
            double othMs = (s.Ticks - s.OutpostTicks) * TicksToMs / n;
            double othKb = (s.AllocBytes - s.OutpostAllocBytes) / (1024.0 * n);
            sb.AppendLine($"  {label,-32} {bMs,6:F3} ms | {bKb,6:F1} KB | {bCalls,6:F1} calls  (Outpost={outMs:F3}ms/{outKb:F1}KB  Other={othMs:F3}ms/{othKb:F1}KB)");
        }
        long totalCharTicks = totalOutpostCharTicks + totalCrewCharTicks;
        long totalCharAlloc = totalOutpostCharAlloc + totalCrewCharAlloc;
        long otherCharTicks = totalCharTicks - knownCharTicks;
        long otherCharAlloc = totalCharAlloc - knownCharAlloc;
        long otherOutpostCharTicks = totalOutpostCharTicks - knownOutpostCharTicks;
        long otherOutpostCharAlloc = totalOutpostCharAlloc - knownOutpostCharAlloc;
        long otherCrewCharTicks = otherCharTicks - otherOutpostCharTicks;
        long otherCrewCharAlloc = otherCharAlloc - otherOutpostCharAlloc;
        sb.AppendLine($"  {"Other (residual):",-32} {otherCharTicks*TicksToMs/n,6:F3} ms | {otherCharAlloc/(1024.0*n),6:F1} KB |               (Outpost={otherOutpostCharTicks*TicksToMs/n:F3}ms/{otherOutpostCharAlloc/(1024.0*n):F1}KB  Other={otherCrewCharTicks*TicksToMs/n:F3}ms/{otherCrewCharAlloc/(1024.0*n):F1}KB)");
        sb.AppendLine();

        sb.AppendLine("--- Inside Item.Update: Sub-Systems (avg ms/tick | KB/tick | calls/tick) ---");
        sb.AppendLine($"  ItemComponent.PlaySound: {totalPlaySoundTicks*TicksToMs/n,6:F3} ms | {totalPlaySoundAlloc/(1024.0*n),6:F1} KB | {totalPlaySoundCalls/(double)n,6:F0} calls");
        sb.AppendLine($"  StatusEffect.PlaySound:  {totalSePlaySoundTicks*TicksToMs/n,6:F3} ms | {totalSePlaySoundAlloc/(1024.0*n),6:F1} KB | {totalSePlaySoundCalls/(double)n,6:F0} calls");
        sb.AppendLine($"  SoundChannel..ctor:      {totalSoundChCtorTicks*TicksToMs/n,6:F3} ms | {totalSoundChCtorAlloc/(1024.0*n),6:F1} KB | {totalSoundChCtorCalls/(double)n,6:F0} calls");
        sb.AppendLine($"  Item.SendSignal:         {totalSendSignalTicks*TicksToMs/n,6:F3} ms | {totalSendSignalAlloc/(1024.0*n),6:F1} KB | {totalSendSignalCalls/(double)n,6:F0} calls");
        sb.AppendLine($"  Item.IsInWater:          {totalIsInWaterTicks*TicksToMs/n,6:F3} ms |           | {totalIsInWaterCalls/(double)n,6:F0} calls");
        sb.AppendLine($"  Component.UpdateSounds:  {totalSoundCompTicks*TicksToMs/n,6:F3} ms | {totalSoundCompAlloc/(1024.0*n),6:F1} KB | {totalSoundCompCalls/(double)n,6:F0} calls");
        sb.AppendLine($"  ConditionalMatches:      {totalCondTicks*TicksToMs/n,6:F3} ms |           | {totalCondCalls/(double)n,6:F0} calls");
        foreach (var kv in itemSeBuckets.Where(k => k.Value.Calls > 0).OrderByDescending(k => k.Value.Ticks))
            sb.AppendLine($"  Item.ApplySE[{kv.Key,-12}]: {kv.Value.Ticks*TicksToMs/n,6:F3} ms | {kv.Value.AllocBytes/(1024.0*n),6:F1} KB | {kv.Value.Calls/(double)n,6:F0} calls");
        foreach (var kv in compSeBuckets.Where(k => k.Value.Calls > 0).OrderByDescending(k => k.Value.Ticks))
            sb.AppendLine($"  Comp.ApplySE[{kv.Key,-12}]: {kv.Value.Ticks*TicksToMs/n,6:F3} ms | {kv.Value.AllocBytes/(1024.0*n),6:F1} KB | {kv.Value.Calls/(double)n,6:F0} calls");
        sb.AppendLine();

        var mergedComps = new List<(string Name, long Ticks, long Alloc, long Calls, long OutpostTicks, bool IsDirect)>(componentBuckets.Count + MaxDirectCompKinds);
        foreach (var kv in componentBuckets)
        {
            if (kv.Value.Calls == 0) { continue; }
            mergedComps.Add((kv.Key, kv.Value.Ticks, kv.Value.AllocBytes, kv.Value.Calls, kv.Value.OutpostTicks, false));
        }
        for (int k = 0; k < MaxDirectCompKinds; k++)
        {
            if (directCompCalls[k] > 0)
            {
                string label = (directCompNames[k] ?? $"CompKind#{k}") + " [direct]";
                mergedComps.Add((label, directCompTicks[k], directCompAlloc[k], directCompCalls[k], 0, true));
            }
        }
        sb.AppendLine("--- Top 15 ItemComponent.Update Types (by ms/tick) ---");
        foreach (var c in mergedComps.OrderByDescending(x => x.Ticks).Take(15))
        {
            if (c.IsDirect)
                sb.AppendLine($"  {c.Name,-26} {c.Ticks*TicksToMs/n,6:F3} ms | {c.Alloc/(1024.0*n),6:F1} KB | {c.Calls/(double)n,5:F0} calls");
            else
                sb.AppendLine($"  {c.Name,-26} {c.Ticks*TicksToMs/n,6:F3} ms | {c.Alloc/(1024.0*n),6:F1} KB | {c.Calls/(double)n,5:F0} calls (outpost={c.OutpostTicks*TicksToMs/n:F3}ms)");
        }
        sb.AppendLine();

        sb.AppendLine("--- Top 15 ItemPrefabs in Item.Update (by ms/tick) ---");
        foreach (var kv in prefabBuckets.Where(k => k.Value.Calls > 0).OrderByDescending(k => k.Value.Ticks).Take(15))
            sb.AppendLine($"  {kv.Key,-24} {kv.Value.Ticks*TicksToMs/n,6:F3} ms | {kv.Value.AllocBytes/(1024.0*n),6:F1} KB | {kv.Value.Calls/(double)n,5:F0} items (outpost={kv.Value.OutpostTicks*TicksToMs/n:F3}ms)");
        sb.AppendLine();

        sb.AppendLine("--- Top 10 ItemPrefabs by Allocation (KB/tick) ---");
        foreach (var kv in prefabBuckets.Where(k => k.Value.Calls > 0).OrderByDescending(k => k.Value.AllocBytes).Take(10))
            sb.AppendLine($"  {kv.Key,-24} {kv.Value.AllocBytes/(1024.0*n),6:F1} KB/tick | {kv.Value.Ticks*TicksToMs/n,6:F3} ms | {kv.Value.Calls/(double)n,5:F0} items");
        sb.AppendLine();

        sb.AppendLine("--- Top 5 Unhooked Baseline Spike Ticks ---");
        foreach (FrameSample f in bValid.OrderByDescending(x => x.TotalTicks).Take(5))
            sb.AppendLine($"  base#{f.TickIndex,2}: total={f.TotalTicks*TicksToMs,5:F2}ms | alloc={f.AllocBytes/1024.0,6:F1}KB | GC={f.Gc0}/{f.Gc1}/{f.Gc2}");
        sb.AppendLine();

        sb.AppendLine("--- Top 6 Hooked Spike Ticks ---");
        if (hasWarmupTick)
        {
            sb.AppendLine($"  tick#  0 (warmup excluded): tot={warmupTickTicks*TicksToMs,5:F2}ms | alloc={warmupTickAlloc/1024.0,6:F1}KB | GC={warmupTickGc0}/{warmupTickGc1}/{warmupTickGc2}");
        }
        foreach (FrameSample f in valid.OrderByDescending(x => x.TotalTicks).Take(6))
        {
            double tot = f.TotalTicks * TicksToMs;
            double gs = f.GameScreenTicks * TicksToMs;
            double it = f.ItemsLoopTicks * TicksToMs;
            double ch = f.CharUpdateTicks * TicksToMs;
            double stm = f.SteamTicks * TicksToMs;
            double tsk = f.TaskPoolTicks * TicksToMs;
#if CLIENT
            double net = f.ClientNetTicks * TicksToMs;
            double gui = f.GuiTicks * TicksToMs;
            double dbg = f.DebugConsoleTicks * TicksToMs;
            double plg = tot - gs - net - gui - f.AddToGuiTicks * TicksToMs - f.ClientAddToGuiTicks * TicksToMs - f.SoundTicks * TicksToMs - f.SoundPlayerTicks * TicksToMs - f.CoroutineTicks * TicksToMs - stm - tsk - dbg - f.InputAndOverlayTicks * TicksToMs;
            sb.AppendLine($"  tick#{f.TickIndex,3}: tot={tot,5:F2}ms | gs={gs,5:F2} it={it,4:F2} ch={ch,4:F2} net={net,4:F2} gui={gui,4:F2} stm={stm,4:F2} tsk={tsk,4:F2} dbg={dbg,4:F2} plg={plg,5:F2} | alloc={f.AllocBytes/1024.0,6:F1}KB | GC={f.Gc0}/{f.Gc1}/{f.Gc2}");
#elif SERVER
            double net = f.ServerNetTicks * TicksToMs;
            double plg = tot - gs - net - f.CoroutineTicks * TicksToMs - stm - tsk;
            sb.AppendLine($"  tick#{f.TickIndex,3}: tot={tot,5:F2}ms | gs={gs,5:F2} it={it,4:F2} ch={ch,4:F2} net={net,4:F2} stm={stm,4:F2} tsk={tsk,4:F2} plg={plg,5:F2} | alloc={f.AllocBytes/1024.0,6:F1}KB | GC={f.Gc0}/{f.Gc1}/{f.Gc2}");
#endif
        }

        string report = sb.ToString();
        string taggedPath = TaggedReportPath(snapTurboEnabled);
        try
        {
            string? dir = Path.GetDirectoryName(ReportPath);
            if (!string.IsNullOrEmpty(dir)) { Directory.CreateDirectory(dir); }
            File.WriteAllText(ReportPath, report, Encoding.UTF8);
            File.WriteAllText(taggedPath, report, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.ConsoleService?.AddWarning($"{BaroTurboPlugin.DisplayName}: Failed saving report file: {ex.Message}");
        }

        BaroTurboPlugin.ConsoleService?.NewMessage(report, Color.LightGreen);
        BaroTurboPlugin.ConsoleService?.NewMessage($"{BaroTurboPlugin.DisplayName} v{BaroTurboPlugin.Version}: Saved to {ReportPath} and {taggedPath}", Color.Cyan);
#if SERVER
        Client? targetClient = null;
        if (reportTargetClient != null)
        {
            reportTargetClient.TryGetTarget(out targetClient);
            reportTargetClient = null;
        }
        if (targetClient != null)
        {
            BaroTurboPlugin.SendToClientConsole(targetClient, report, Color.LightGreen);
            BaroTurboPlugin.SendToClientConsole(targetClient, $"[SV] {BaroTurboPlugin.DisplayName} v{BaroTurboPlugin.Version}: Saved to {ReportPath} and {taggedPath}", Color.Cyan);
        }
#endif
        ResetCounters(allocateFrameArrays: false);
        baselineSamples = Array.Empty<FrameSample>();
        frameSamples = Array.Empty<FrameSample>();
    }
}
