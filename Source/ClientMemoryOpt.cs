#if CLIENT
using System.Reflection;
using System.Runtime;
using Barotrauma;
using Barotrauma.Sounds;
using HarmonyLib;

namespace BaroTurbo;

internal sealed partial class ClientMemoryOpt : ITurboModule
{
    private const float FullyLoaded = 100f;
    private const double SecondsPerCheck = 1.0;

    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static bool cleanedThisLoad;
    private static bool wasSummary;
    private static double nextCheck;

    private static bool patched;
    private static int patchedCount;

    internal static long BytesGivenBack;
    internal static long BytesOfOldSounds;
    internal static int SoundsReadAgain;
    internal static int OldLuaSounds;
    internal static int OldLuaEngines;

    public string Name => "ClientMemoryOpt";
    public int PatchedCount => patchedCount;

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        try
        {
            harmony.Patch(
                AccessTools.Method(typeof(RoundSound), nameof(RoundSound.RemoveAllRoundSounds)),
                prefix: Own(nameof(Pre_RoundSound_RemoveAllRoundSounds)),
                postfix: Own(nameof(Post_RoundSound_RemoveAllRoundSounds)));
            harmony.Patch(
                AccessTools.Method(typeof(SoundManager), nameof(SoundManager.LoadSound), new[] { typeof(string), typeof(bool) }),
                postfix: Own(nameof(Post_SoundManager_LoadSound)));
            KeepEmptiedSoundsPlayable();
            patchedCount = 3;
            patched = true;
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientMemoryOpt bind failed: {ex.Message}");
        }
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        ForgetSounds();
        ForgetEngines();
    }

    public void OnRoundBoundary()
    {
    }

    public void ResetCounters()
    {
        BytesGivenBack = 0;
        BytesOfOldSounds = 0;
        SoundsReadAgain = 0;
        OldLuaSounds = 0;
        OldLuaEngines = 0;
    }

    public string GetSummary()
    {
        return $"givenBack={BytesGivenBack >> 20:N0}MB, oldSounds={BytesOfOldSounds >> 20:N0}MB(readAgain={SoundsReadAgain:N0}), luaSounds={OldLuaSounds:N0}, luaEngines={OldLuaEngines:N0}";
    }

    internal static void OnPostUpdate(float deltaTime)
    {
        if (!patched) { return; }

        try
        {
            if (IsLoadingDone())
            {
                // [Karto] What the old round still holds has to go first, or the cleanup can't take it.
                ReloadWallSounds();
                WaitForSounds();
                LetGo();
                GiveBack();
            }
            else if (Timing.TotalTime >= nextCheck)
            {
                LetGo();
            }
        }
        catch (Exception ex)
        {
            patched = false;
            BaroTurboPlugin.LogWarning($"ClientMemoryOpt stopped: {ex}");
        }
    }

    private static HarmonyMethod Own(string name) => new(typeof(ClientMemoryOpt), name);

    // [Karto] The last moment where nobody sees the pause. Later rounds have no loading screen and load behind the round summary.
    private static bool IsLoadingDone()
    {
        bool isNextRound = wasSummary && Screen.Selected is GameScreen;
        wasSummary = Screen.Selected is RoundSummaryScreen;
        if (isNextRound) { return true; }

        if (!GameMain.Instance.LoadingScreenOpen || GameMain.TitleScreen.LoadState < FullyLoaded)
        {
            cleanedThisLoad = false;
            return false;
        }

        return !cleanedThisLoad;
    }

    private static void LetGo()
    {
        nextCheck = Timing.TotalTime + SecondsPerCheck;
        ReleaseOldEngines();
        FreeReplacedLuaSounds();
        EmptyLoadedSounds();
    }

    // [Karto] Loading leaves gigabytes of garbage, and .NET keeps the empty space until it is told to give it back.
    private static void GiveBack()
    {
        cleanedThisLoad = true;
        long before = GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes;
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        BytesGivenBack += Math.Max(0L, before - GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes);
    }
}
#endif
