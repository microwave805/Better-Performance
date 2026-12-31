#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt : ITurboModule
{
    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "visibleEntities")]
    private static extern ref List<MapEntity>? SubVisibleEntities(Submarine? _);
    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "prevCullTime")]
    private static extern ref double SubPrevCullTime(Submarine? _);
    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "prevCullArea")]
    private static extern ref Rectangle SubPrevCullArea(Submarine? _);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int MapEntityListVersion(List<MapEntity> list);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_version")]
    private static extern ref int WireSectionsVersion(List<Wire.WireSection> list);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "sections")]
    private static extern ref List<Wire.WireSection> WireSections(Wire wire);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "connections")]
    private static extern ref Connection?[] WireConnections(Wire wire);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "wireSprite")]
    private static extern ref Sprite WireSprite(Wire wire);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "drawableComponents")]
    private static extern ref List<IDrawableComponent> ItemDrawables(Item item);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevRotation")]
    private static extern ref float BodyPrevRotation(PhysicsBody body);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_beginCalled")]
    private static extern ref bool SbBeginCalled(SpriteBatch sb);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sortMode")]
    private static extern ref SpriteSortMode SbSortMode(SpriteBatch sb);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_blendState")]
    private static extern ref BlendState SbBlendState(SpriteBatch sb);

    private static readonly List<ResidentWall> itemPass = new();
    private static ItemEcho? items;
    private static ResidentWalls? walls;
    private static Level? level;
    private static (List<MapEntity>? List, int Version) filtered;
    private static (double Time, Rectangle Area) culled;

    private static MethodBase? trackedDrawMap;
    private static MethodBase? trackedDrawBack;
    private static MethodBase? trackedDrawDamageable;
    private static bool drawMapTranspilerApplied;
    private static bool canKeepWalls;
    private static bool failed;
    private static bool patched;
    private static int patchedCount;

    internal static long WallBuilds;
    internal static long SortedItemPasses;
    internal static long ReusedItemPasses;
    internal static long OutgrownItemPasses;
    internal static long SceneryBakes;

    public string Name => "ClientStaticWallsOpt";
    public int PatchedCount => patchedCount;

    public IEnumerable<MethodBase> GetExtraFingerprintedMethods()
    {
        if (trackedDrawMap != null) { yield return trackedDrawMap; }
        if (trackedDrawBack != null) { yield return trackedDrawBack; }
        if (trackedDrawDamageable != null) { yield return trackedDrawDamageable; }
    }

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        try
        {
            trackedDrawMap = AccessTools.Method(typeof(GameScreen), nameof(GameScreen.DrawMap));
            trackedDrawBack = AccessTools.Method(typeof(Submarine), nameof(Submarine.DrawBack));
            trackedDrawDamageable = AccessTools.Method(typeof(Submarine), nameof(Submarine.DrawDamageable));
            if (trackedDrawMap == null || trackedDrawBack == null || trackedDrawDamageable == null) { return; }

            failed = false;
            drawMapTranspilerApplied = false;
            harmony.Patch(
                trackedDrawMap,
                prefix: new HarmonyMethod(typeof(ClientStaticWallsOpt), nameof(Pre_GameScreen_DrawMap)),
                transpiler: new HarmonyMethod(typeof(ClientStaticWallsOpt), nameof(Transpile_GameScreen_DrawMap)));
            patchedCount = drawMapTranspilerApplied ? 1 : 0;
            patched = true;
            RefreshPatchSafety();
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientStaticWallsOpt bind failed: {ex.Message}");
        }
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        canKeepWalls = false;
        trackedDrawMap = null;
        trackedDrawBack = null;
        trackedDrawDamageable = null;
        Reset();
    }

    public void OnRoundBoundary()
    {
        if (!patched) { return; }
        Reset();
        RefreshPatchSafety();
    }

    public void ResetCounters()
    {
        WallBuilds = 0;
        SortedItemPasses = 0;
        ReusedItemPasses = 0;
        OutgrownItemPasses = 0;
        SceneryBakes = 0;
    }

    public string GetSummary()
    {
        return $"walls={walls?.Count ?? 0:N0}, builds={WallBuilds:N0}, itemOrder={SortedItemPasses:N0}(reused={ReusedItemPasses:N0}, outgrown={OutgrownItemPasses:N0}), scenery={SceneryBakes:N0}{(failed ? ", stopped" : "")}";
    }

    internal static bool IsArranged(BlendState? state)
    {
        return ReferenceEquals(state, Batch.Arranged);
    }

    private static void RefreshPatchSafety()
    {
        canKeepWalls = PatchSafety.HasOnlyKnownPatches(trackedDrawBack, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedDrawDamageable, PatchAllow.LuaCs);
    }

    private static void Reset()
    {
        walls?.Dispose();
        walls = null;
        items = null;
        ForgetScenery();
        level = null;
        itemPass.Clear();
        filtered = default;
        culled = default;

        // [Karto] Kept pieces were taken off the game's list, so it has to be made again.
        Submarine.ForceVisibilityRecheck();
    }

    private static void Pre_GameScreen_DrawMap(GameScreen __instance, GraphicsDevice graphics)
    {
        if (!canKeepWalls || !drawMapTranspilerApplied || failed) { return; }

        try
        {
            // [Karto] The collapse shakes every piece on its own, and debug drawing adds lines that must not be kept.
            bool unsteady = GameMain.DebugDraw || Level.Loaded?.Renderer?.CollapseEffectStrength > 0f;

            if (walls != null && (unsteady || Level.Loaded != level))
            {
                Reset();
                Submarine.CullEntities(__instance.Cam);
            }

            if (unsteady)
            {
                return;
            }

            level = Level.Loaded;
            walls ??= new ResidentWalls(graphics);
            items ??= new ItemEcho();
            walls.Update(__instance.Cam, __instance.DamageEffect);
            Filter();
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    // [Karto] First in line, so it sees the game's own calls before ClientDrawMapAndHudCacheOpt swaps them. It counts them too, so they have to stay.
    [HarmonyPriority(Priority.First)]
    private static IEnumerable<CodeInstruction> Transpile_GameScreen_DrawMap(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        List<CodeInstruction> code = instructions.ToList();
        MethodInfo drawBack = AccessTools.Method(typeof(Submarine), nameof(Submarine.DrawBack));
        MethodInfo drawDamageable = AccessTools.Method(typeof(Submarine), nameof(Submarine.DrawDamageable));
        List<int> backs = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(drawBack)).ToList();
        List<int> fronts = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(drawDamageable)).ToList();

        // [Karto] Back walls, outposts behind subs, then items, with the front walls between the first two. Anything else means the game changed.
        if (backs.Count != 3 || fronts.Count != 1 || fronts[0] < backs[0] || fronts[0] > backs[1])
        {
            drawMapTranspilerApplied = false;
            return code;
        }

        drawMapTranspilerApplied = true;
        int end = code.FindIndex(backs[2], c => c.operand is MethodInfo { Name: nameof(SpriteBatch.End) });
        code.InsertRange(end, new CodeInstruction[] { new(OpCodes.Ldarg_0), new(OpCodes.Call, AccessTools.Method(typeof(ClientStaticWallsOpt), nameof(FinishItemPass))) });
        Insert(code, backs[2], nameof(DrawItemPass), generator);
        Insert(code, fronts[0], nameof(DrawFrontPass), generator);
        Insert(code, backs[0], nameof(DrawBackPass), generator);
        return code;
    }

    private static void Insert(List<CodeInstruction> code, int pass, string method, ILGenerator generator)
    {
        int begin = code.FindLastIndex(pass, c => c.operand is MethodInfo { Name: nameof(SpriteBatch.Begin) });
        Label after = generator.DefineLabel();
        code[pass + 1].labels.Add(after);
        var added = new List<CodeInstruction>
        {
            new(OpCodes.Ldarg_0),
            new(OpCodes.Ldarg_2),
            new(OpCodes.Call, AccessTools.Method(typeof(ClientStaticWallsOpt), method)),
            new(OpCodes.Brtrue, after)
        };

        code.InsertRange(begin + 1, added);
    }

    private static bool DrawBackPass(GameScreen screen, SpriteBatch spriteBatch)
    {
        return Draw(kept => kept.DrawBack(screen.Cam));
    }

    private static bool DrawFrontPass(GameScreen screen, SpriteBatch spriteBatch)
    {
        return Draw(kept => kept.DrawFront(screen.Cam, screen.DamageEffect));
    }

    private static bool DrawItemPass(GameScreen screen, SpriteBatch spriteBatch)
    {
        return SubVisibleEntities(null) is { } visible && Draw(kept => items!.Draw(spriteBatch, visible, itemPass, kept, MapEntityListVersion(visible), screen.Cam));
    }

    private static void FinishItemPass(GameScreen screen)
    {
        Draw(_ => items!.Finish(screen.Cam));
    }

    private static bool Draw(Action<ResidentWalls> pass)
    {
        if (walls == null)
        {
            return false;
        }

        try
        {
            pass(walls);
            return true;
        }
        catch (Exception error)
        {
            Fail(error);
            return false;
        }
    }

    private static void Filter()
    {
        List<MapEntity>? visible = SubVisibleEntities(null);

        // [Karto] The game refills the same list, sometimes twice in a tick, so only the list itself can tell.
        if (visible == null || filtered == (visible, MapEntityListVersion(visible)))
        {
            return;
        }

        (double, Rectangle) now = (SubPrevCullTime(null), SubPrevCullArea(null));

        // [Karto] The game also takes single items off the list. Then the walls taken earlier still count.
        if (now != culled || visible.Exists(entity => walls!.Find(entity) != null))
        {
            itemPass.Clear();
            visible.RemoveAll(Take);
            culled = now;
        }

        filtered = (visible, MapEntityListVersion(visible));
    }

    private static bool Take(MapEntity entity)
    {
        ResidentWall? wall = walls!.Find(entity);

        if (wall == null)
        {
            return false;
        }

        if (wall.InItemPass)
        {
            itemPass.Add(wall);
        }

        return true;
    }

    private static void Fail(Exception error)
    {
        failed = true;
        Reset();
        BaroTurboPlugin.LogWarning($"ClientStaticWallsOpt stopped, the game draws the walls again: {error}");
    }
}
#endif
