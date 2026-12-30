#if CLIENT
using System.Diagnostics;
using System.Reflection;
using Barotrauma;
using Barotrauma.Sounds;
using HarmonyLib;

namespace BaroTurbo;

internal sealed partial class ClientMemoryOpt
{
    private const string LuaAssembly = "MoonSharp.Interpreter";
    private const long LongestSoundWait = 5000;

    private static readonly Type oggSoundType = AccessTools.TypeByName("Barotrauma.Sounds.OggSound");
    private static readonly AccessTools.FieldRef<object, short[]> sampleBuffer = AccessTools.FieldRefAccess<short[]>(oggSoundType, "sampleBuffer");
    private static readonly AccessTools.FieldRef<object, short[]> muffleBuffer = AccessTools.FieldRefAccess<short[]>(oggSoundType, "muffleBuffer");
    private static readonly MethodInfo loadSamples = AccessTools.Method(oggSoundType, "LoadSamples");
    private static readonly List<RoundSound> roundSounds = (List<RoundSound>)AccessTools.Field(typeof(RoundSound), "roundSounds").GetValue(null)!;

    private static readonly List<Sound> endingSounds = new();
    private static readonly List<Sound> stillLoading = new();
    private static readonly List<(WeakReference Engine, Sound Sound)> luaSounds = new();
    private static readonly List<Sound> replacedLuaSounds = new();

    private static Harmony? refillHarmony;

    private static void ForgetSounds()
    {
        endingSounds.Clear();
        stillLoading.Clear();
        replacedLuaSounds.Clear();
        lock (luaSounds) { luaSounds.Clear(); }
    }

    // [Karto] An emptied sound stays silent without this patch, so it has its own owner and stays when the mod is turned off.
    private static void KeepEmptiedSoundsPlayable()
    {
        if (refillHarmony != null) { return; }

        refillHarmony = new Harmony("BaroTurbo.EmptiedSounds");
        refillHarmony.Patch(AccessTools.Method(oggSoundType, "FillAlBuffers"), prefix: Own(nameof(Pre_OggSound_FillAlBuffers)));
    }

    private static void Pre_RoundSound_RemoveAllRoundSounds()
    {
        endingSounds.Clear();
        endingSounds.AddRange(roundSounds.Select(s => s.Sound).OfType<Sound>().Distinct());
    }

    private static void Post_RoundSound_RemoveAllRoundSounds()
    {
        // [Karto] The game loads the affliction sounds of the coming round just before it throws the old ones away, and plays them like that.
        HashSet<Sound> coming = AfflictionPrefab.Prefabs
            .SelectMany(p => p.Effects.SelectMany(e => e.StatusEffects).Concat(p.PeriodicEffects.SelectMany(e => e.StatusEffects)))
            .SelectMany(e => e.Sounds)
            .Select(s => s.Sound)
            .OfType<Sound>()
            .ToHashSet();

        foreach (Sound sound in endingSounds)
        {
            if (!coming.Contains(sound)) { Free(sound); }
        }
        endingSounds.Clear();
    }

    // [Karto] Scripts load their sounds again for every save and never free the old ones. An old one only goes once the next engine has loaded the same file.
    private static void Post_SoundManager_LoadSound(Sound? __result)
    {
        if (__result == null || !IsCalledByLua() || LuaEngine is not { } engine) { return; }

        lock (luaSounds)
        {
            for (int i = luaSounds.Count - 1; i >= 0; i--)
            {
                (WeakReference oldEngine, Sound sound) = luaSounds[i];
                if (sound.Filename == __result.Filename && oldEngine.Target != engine)
                {
                    replacedLuaSounds.Add(sound);
                    luaSounds.RemoveAt(i);
                }
            }

            luaSounds.RemoveAll(entry => entry.Sound.Disposed);
            luaSounds.Add((new WeakReference(engine), __result));
        }
    }

    private static bool IsCalledByLua()
    {
        foreach (StackFrame frame in new StackTrace(2, false).GetFrames())
        {
            string? assembly = frame.GetMethod()?.DeclaringType?.Assembly.GetName().Name;
            if (assembly == null || assembly.StartsWith("System", StringComparison.Ordinal) || assembly.StartsWith("MonoMod", StringComparison.Ordinal) || assembly == "0Harmony") { continue; }
            return assembly == LuaAssembly;
        }

        return false;
    }

    private static void FreeReplacedLuaSounds()
    {
        lock (luaSounds)
        {
            for (int i = replacedLuaSounds.Count - 1; i >= 0; i--)
            {
                Sound sound = replacedLuaSounds[i];
                if (!sound.Disposed && (sound.Loading || sound.IsPlaying())) { continue; }

                if (!sound.Disposed)
                {
                    sound.Dispose();
                    OldLuaSounds++;
                }
                Free(sound);
                replacedLuaSounds.RemoveAt(i);
            }
        }
    }

    private static void Free(Sound sound)
    {
        if (!sound.Disposed || sound.Stream || sound.GetType() != oggSoundType) { return; }

        if (sound.Loading)
        {
            stillLoading.Add(sound);
        }
        else
        {
            Empty(sound);
        }
    }

    private static void EmptyLoadedSounds()
    {
        for (int i = stillLoading.Count - 1; i >= 0; i--)
        {
            if (stillLoading[i].Loading) { continue; }
            Empty(stillLoading[i]);
            stillLoading.RemoveAt(i);
        }
    }

    private static void Empty(Sound sound)
    {
        BytesOfOldSounds += (sampleBuffer(sound).LongLength + muffleBuffer(sound).LongLength) * sizeof(short);
        sampleBuffer(sound) = Array.Empty<short>();
        muffleBuffer(sound) = Array.Empty<short>();
    }

    private static void Pre_OggSound_FillAlBuffers(Sound __instance)
    {
        if (!__instance.Disposed || __instance.Stream || __instance.Loading || sampleBuffer(__instance).Length > 0) { return; }

        using IDisposable reader = (IDisposable)Activator.CreateInstance(loadSamples.GetParameters()[0].ParameterType, __instance.Filename)!;
        Task task = (Task)loadSamples.Invoke(null, new object[] { reader })!;
        task.GetAwaiter().GetResult();
        object result = AccessTools.Property(task.GetType(), "Result").GetValue(task)!;
        sampleBuffer(__instance) = (short[])AccessTools.Property(result.GetType(), "SampleBuffer").GetValue(result)!;
        muffleBuffer(__instance) = (short[])AccessTools.Property(result.GetType(), "MuffleBuffer").GetValue(result)!;
        SoundsReadAgain++;
    }

    private static HashSet<Sound> SoundsInUse()
    {
        return roundSounds.Select(s => s.Sound).Concat(SoundPrefab.Prefabs.Select(p => p.Sound)).OfType<Sound>().ToHashSet();
    }

    // [Karto] A sound that is still being decoded holds a copy twice its size.
    private static void WaitForSounds()
    {
        Stopwatch watch = Stopwatch.StartNew();
        List<Sound> loading = SoundsInUse().Where(s => s.Loading).ToList();
        while (loading.Any(s => s.Loading) && watch.ElapsedMilliseconds < LongestSoundWait)
        {
            Thread.Sleep(1);
            TaskPool.Update();
        }
    }

    // [Karto] Soundproof Walls loads every sound again on the first drawn frame of a round, which then stands still for a second or two.
    private static void ReloadWallSounds()
    {
        if (!ThirdPartyModFingerprintGuard.Enabled) { return; }

        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name != "SoundproofWalls") { continue; }

            Type? manager = assembly.GetType("SoundproofWalls.BufferManager");
            FieldInfo? ready = manager?.GetField("ReadyToReload");
            MethodInfo? update = manager?.GetMethod("Update", Type.EmptyTypes);

            // [Karto] Copies from earlier saves linger. Only the current one is waiting for a reload.
            if (ready == null || update == null || manager!.GetField("ActiveReloadRequest")?.GetValue(null) == null) { continue; }

            HashSet<Sound> replaced = SoundsInUse();
            ready.SetValue(null, true);
            update.Invoke(null, null);
            replaced.ExceptWith(SoundsInUse());
            foreach (Sound sound in replaced) { Free(sound); }
        }
    }
}
#endif
