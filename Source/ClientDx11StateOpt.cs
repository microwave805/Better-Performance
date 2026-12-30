#if CLIENT
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Lights;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientDx11StateOpt : ITurboModule
{
    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_RenderTargetUsage")]
    private static extern void SetRenderTargetUsage(RenderTarget2D rt, RenderTargetUsage usage);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "renderTargetDamageable")]
    private static extern ref RenderTarget2D? GsRenderTargetDamageable(GameScreen gs);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "renderTargetBackground")]
    private static extern ref RenderTarget2D? GsRenderTargetBackground(GameScreen gs);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "renderTargetWater")]
    private static extern ref RenderTarget2D? GsRenderTargetWater(GameScreen gs);

    private static bool rtAndLatencyDirty;
    private static GraphicsDevice? trackedGraphicsDevice;

    private static bool patched;
    private static int patchedCount;

    internal static long FlippedSwapChainCount;
    internal static long AppliedFrameLatencyCount;
    internal static long FlippedRenderTargetCount;
    internal static long SuppressedBackbufferClearFrames;
    internal static long SkippedConstantBufferBinds;
    internal static long SkippedTopologyBinds;

    public string Name => "ClientDx11StateOpt";
    public int PatchedCount => patchedCount;
    public bool IncludeInProfilerSummary(bool isSkipped) => true;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FlipRenderTargetUsage(RenderTarget2D? rt, RenderTargetUsage targetUsage, bool countFlip)
    {
        if (rt == null || rt.IsDisposed || rt.RenderTargetUsage == targetUsage) { return; }
        SetRenderTargetUsage(rt, targetUsage);
        if (countFlip)
        {
            FlippedRenderTargetCount++;
        }
    }

    private static void ApplyRenderTargetUsageToGameScreen(GameScreen? gs, RenderTargetUsage usage, bool countFlip)
    {
        if (gs == null) { return; }
        FlipRenderTargetUsage(GsRenderTargetDamageable(gs), usage, countFlip);
        FlipRenderTargetUsage(GsRenderTargetBackground(gs), usage, countFlip);
        FlipRenderTargetUsage(GsRenderTargetWater(gs), usage, countFlip);
    }

    private static void ApplyRenderTargetUsageToLightManager(LightManager? lm, RenderTargetUsage usage, bool countFlip)
    {
        if (lm == null) { return; }
        FlipRenderTargetUsage(lm.LosTexture, usage, countFlip);
        FlipRenderTargetUsage(lm.LightMap, usage, countFlip);
        FlipRenderTargetUsage(lm.LimbLightMap, usage, countFlip);
    }

    private static void DetachDeviceEvents()
    {
        GraphicsDevice? prev = trackedGraphicsDevice;
        trackedGraphicsDevice = null;
        if (prev != null)
        {
            try
            {
                prev.DeviceResetting -= OnDeviceResettingOrReset;
                prev.DeviceReset -= OnDeviceResettingOrReset;
                prev.Disposing -= OnDeviceDisposing;
            }
            catch { }
        }
    }

    private static void AttachDeviceEvents(GraphicsDevice device)
    {
        DetachDeviceEvents();
        trackedGraphicsDevice = device;
        try
        {
            device.DeviceResetting += OnDeviceResettingOrReset;
            device.DeviceReset += OnDeviceResettingOrReset;
            device.Disposing += OnDeviceDisposing;
        }
        catch { }
    }

    private static void OnDeviceResettingOrReset(object? sender, EventArgs e)
    {
        InvalidateDx11BackendState();
        InvalidateSpriteMatrixCaches();
    }

    private static void OnDeviceDisposing(object? sender, EventArgs e)
    {
        InvalidateDx11BackendState();
        InvalidateSpriteMatrixCaches();
        DetachDeviceEvents();
    }

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }
        int count = 0;

        try
        {
            Assembly mgAsm = typeof(SpriteBatch).Assembly;
            InitSpriteMatrixCaches();

            MethodInfo? mGsCreateRt = typeof(GameScreen).GetMethod("CreateRenderTargets", AF, null, new[] { typeof(GraphicsDevice) }, null);
            if (mGsCreateRt != null)
            {
                harmony.Patch(mGsCreateRt, postfix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Post_GameScreen_CreateRenderTargets)));
                count++;
            }

            MethodInfo? mLmCreateRt = typeof(LightManager).GetMethod("CreateRenderTargets", AF, null, new[] { typeof(GraphicsDevice) }, null);
            if (mLmCreateRt != null)
            {
                harmony.Patch(mLmCreateRt, postfix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Post_LightManager_CreateRenderTargets)));
                count++;
            }

            MethodInfo? mGsDraw = typeof(GameScreen).GetMethod(
                nameof(GameScreen.Draw),
                AF,
                null,
                new[] { typeof(double), typeof(GraphicsDevice), typeof(SpriteBatch) },
                null);
            if (mGsDraw != null)
            {
                harmony.Patch(
                    mGsDraw,
                    prefix: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Pre_GameScreen_Draw)) { priority = Priority.First },
                    finalizer: new HarmonyMethod(typeof(ClientDx11StateOpt), nameof(Final_GameScreen_Draw)) { priority = Priority.Last });
                count++;
            }

            ApplySpriteMatrixPatches(harmony, ref count);
            ApplyDx11BackendPatches(harmony, mgAsm, ref count);
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientDx11StateOpt bind failed: {ex.Message}");
        }

        RefreshSpriteMatrixPatchSafety();
        patchedCount = count;
        patched = count > 0;

        if (patched)
        {
            rtAndLatencyDirty = true;
            InvalidateDx11BackendState();
            EnsureDx11FrameLatencyActive();
            ApplyRenderTargetUsageToGameScreen(GameMain.GameScreen, RenderTargetUsage.PreserveContents, countFlip: true);
            ApplyRenderTargetUsageToLightManager(GameMain.LightManager, RenderTargetUsage.PreserveContents, countFlip: true);
        }
    }

    public void OnRoundBoundary()
    {
        if (!patched) { return; }
        RefreshSpriteMatrixPatchSafety();
        InvalidateDx11BackendState();
        InvalidateSpriteMatrixCaches();
        rtAndLatencyDirty = true;
        EnsureDx11FrameLatencyActive();
        ApplyRenderTargetUsageToGameScreen(GameMain.GameScreen, RenderTargetUsage.PreserveContents, countFlip: true);
        ApplyRenderTargetUsageToLightManager(GameMain.LightManager, RenderTargetUsage.PreserveContents, countFlip: true);
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;

        RestoreDx11FrameLatency();

        try
        {
            ApplyRenderTargetUsageToGameScreen(GameMain.GameScreen, RenderTargetUsage.DiscardContents, countFlip: false);
            ApplyRenderTargetUsageToLightManager(GameMain.LightManager, RenderTargetUsage.DiscardContents, countFlip: false);
        }
        catch { }

        InvalidateDx11BackendState();
        CleanupSpriteMatrixState();
        DetachDeviceEvents();

        rtAndLatencyDirty = false;
        CleanupDx11BackendState();
    }

    public void ResetCounters()
    {
        FlippedSwapChainCount = 0;
        AppliedFrameLatencyCount = 0;
        FlippedRenderTargetCount = 0;
        SuppressedBackbufferClearFrames = 0;
        SkippedConstantBufferBinds = 0;
        SkippedTopologyBinds = 0;
        SkippedSpriteMatrixSets = 0;
    }

    public string GetSummary()
    {
        return $"flip={FlippedSwapChainCount:N0}, lat={AppliedFrameLatencyCount:N0}, rtFlip={FlippedRenderTargetCount:N0}, bbNoClr={SuppressedBackbufferClearFrames:N0}, skipCb={SkippedConstantBufferBinds:N0}, skipTopo={SkippedTopologyBinds:N0}, skipMat={SkippedSpriteMatrixSets:N0}";
    }

    private static void Post_GameScreen_CreateRenderTargets(GameScreen __instance)
    {
        if (!patched) { return; }
        rtAndLatencyDirty = true;
        ApplyRenderTargetUsageToGameScreen(__instance, RenderTargetUsage.PreserveContents, countFlip: true);
    }

    private static void Post_LightManager_CreateRenderTargets(LightManager __instance)
    {
        if (!patched) { return; }
        rtAndLatencyDirty = true;
        ApplyRenderTargetUsageToLightManager(__instance, RenderTargetUsage.PreserveContents, countFlip: true);
    }

    private static void Pre_GameScreen_Draw(GameScreen __instance, GraphicsDevice graphics, out RenderTargetUsage __state)
    {
        if (graphics == null || graphics.IsDisposed)
        {
            __state = RenderTargetUsage.DiscardContents;
            return;
        }

        if (!ReferenceEquals(trackedGraphicsDevice, graphics))
        {
            InvalidateDx11BackendState();
            AttachDeviceEvents(graphics);
        }

        if (rtAndLatencyDirty)
        {
            EnsureDx11FrameLatency(graphics);
            ApplyRenderTargetUsageToGameScreen(__instance, RenderTargetUsage.PreserveContents, countFlip: true);
            ApplyRenderTargetUsageToLightManager(GameMain.LightManager, RenderTargetUsage.PreserveContents, countFlip: true);
            rtAndLatencyDirty = false;
        }

        PresentationParameters pp = graphics.PresentationParameters;
        __state = pp.RenderTargetUsage;
        if (__state != RenderTargetUsage.PreserveContents)
        {
            pp.RenderTargetUsage = RenderTargetUsage.PreserveContents;
            SuppressedBackbufferClearFrames++;
        }
    }

    private static void Final_GameScreen_Draw(GraphicsDevice graphics, RenderTargetUsage __state)
    {
        if (graphics == null || graphics.IsDisposed) { return; }
        PresentationParameters pp = graphics.PresentationParameters;
        if (pp.RenderTargetUsage != __state)
        {
            pp.RenderTargetUsage = __state;
        }
    }
}
#endif
