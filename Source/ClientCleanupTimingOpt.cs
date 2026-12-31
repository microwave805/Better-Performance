#if CLIENT
using System;
using System.Reflection;
using Barotrauma;
using HarmonyLib;

namespace BaroTurbo;

internal sealed class ClientCleanupTimingOpt : ITurboModule
{
    // [Karto] Just below the roughly 16 MB at which .NET starts a cleanup by itself. 5 MB was no smoother and ran twice as often.
    private const long BytesPerCleanup = 9L * 1024 * 1024;

    private static double lastTickTime;
    private static long bytesAtCleanup;
    private static int cleanups;

    private static bool patched;
    private static int patchedCount;

    internal static long PlacedCleanups;

    public string Name => "ClientCleanupTimingOpt";
    public int PatchedCount => patchedCount;

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        try
        {
            MethodInfo? mDraw = AccessTools.Method(typeof(GameMain), "Draw");
            if (mDraw != null)
            {
                RememberCleanup();
                harmony.Patch(mDraw, postfix: new HarmonyMethod(typeof(ClientCleanupTimingOpt), nameof(Post_GameMain_Draw)));
                patchedCount = 1;
                patched = true;
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientCleanupTimingOpt bind failed: {ex.Message}");
        }
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
    }

    public void OnRoundBoundary()
    {
    }

    public void ResetCounters()
    {
        PlacedCleanups = 0;
    }

    public string GetSummary() => $"placed={PlacedCleanups:N0}";

    private static void RememberCleanup()
    {
        cleanups = GC.CollectionCount(0);
        bytesAtCleanup = GC.GetTotalAllocatedBytes();
    }

    // [Karto] Cleanups tend to land in a tick, the longest part of a frame. A frame without a tick has time to spare for the same pause.
    private static void Post_GameMain_Draw()
    {
        bool ticked = Timing.TotalTime != lastTickTime;
        lastTickTime = Timing.TotalTime;

        if (GC.CollectionCount(0) != cleanups)
        {
            RememberCleanup();
            return;
        }
        if (ticked || GameMain.GameSession is not { IsRunning: true }) { return; }
        if (GC.GetTotalAllocatedBytes() - bytesAtCleanup < BytesPerCleanup) { return; }

        // [Karto] A blocking call would wait for a running background cleanup and freeze the game for up to 250 ms.
        GC.Collect(0, GCCollectionMode.Forced, blocking: false);
        if (GC.CollectionCount(0) != cleanups)
        {
            PlacedCleanups++;
            RememberCleanup();
        }
    }
}
#endif
