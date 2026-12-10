#if CLIENT
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientSpriteBatcherOpt
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SpriteQuadDesc
    {
        public float X;
        public float Y;
        public float Dx;
        public float Dy;
        public float W;
        public float H;
        public float Sin;
        public float Cos;
        public Color Color;
        public Vector2 TlUv;
        public Vector2 BrUv;
        public float Depth;
        public bool Rotated;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_texture")]
    private static extern Texture2D? SpriteGetTexture(Sprite sprite);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "sourceRect")]
    private static extern ref Rectangle SpriteSourceRect(Sprite sprite);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "offset")]
    private static extern ref Vector2 SpriteOffset(Sprite sprite);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "depth")]
    private static extern ref float SpriteDepth(Sprite sprite);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "cachedWidth")]
    private static extern ref float WireSectionCachedWidth(Wire.WireSection section);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_TexelWidth")]
    private static extern float TexTexelWidth(Texture2D tex);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_TexelHeight")]
    private static extern float TexTexelHeight(Texture2D tex);

    private static MethodBase? trackedSpriteDraw;
    private static MethodBase? trackedSpriteDrawTiled;
    private static MethodBase? trackedWireSectionDraw;
    private static MethodBase? trackedSbDrawSprite;
    private static MethodBase? trackedSbDrawVertices;

    private static bool canFastSpriteDraw;
    private static bool canFastSpriteDrawTiled;
    private static bool canFastWireSectionDraw;

    internal static long FastSubmittedSprites;

    private static int ApplySubmitPatches(Harmony harmony)
    {
        int count = 0;

        trackedSbDrawSprite = typeof(SpriteBatch).GetMethod(
            nameof(SpriteBatch.Draw),
            BindingFlags.Public | BindingFlags.Instance,
            null,
            new[] { typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color), typeof(float), typeof(Vector2), typeof(Vector2), typeof(SpriteEffects), typeof(float) },
            null);
        trackedSbDrawVertices = typeof(SpriteBatch).GetMethod(
            nameof(SpriteBatch.Draw),
            BindingFlags.Public | BindingFlags.Instance,
            null,
            new[] { typeof(Texture2D), typeof(VertexPositionColorTexture[]), typeof(float), typeof(int?) },
            null);

        if (submitSpriteQuad != null && trackedSbDrawSprite != null)
        {
            MethodInfo? mSpriteDraw = typeof(Sprite).GetMethod(
                nameof(Sprite.Draw),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null,
                new[] { typeof(ISpriteBatch), typeof(Vector2), typeof(Color), typeof(Vector2), typeof(float), typeof(Vector2), typeof(SpriteEffects), typeof(float?) },
                null);
            if (mSpriteDraw != null)
            {
                trackedSpriteDraw = mSpriteDraw;
                harmony.Patch(mSpriteDraw, prefix: new HarmonyMethod(typeof(ClientSpriteBatcherOpt), nameof(Pre_Sprite_Draw)) { priority = Priority.Last });
                count++;
            }

            MethodInfo? mSpriteDrawTiled = typeof(Sprite).GetMethod(
                nameof(Sprite.DrawTiled),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null,
                new[] { typeof(ISpriteBatch), typeof(Vector2), typeof(Vector2), typeof(SpriteEffects), typeof(float), typeof(Vector2?), typeof(Color?), typeof(Vector2?), typeof(Vector2?), typeof(float?) },
                null);
            if (mSpriteDrawTiled != null)
            {
                trackedSpriteDrawTiled = mSpriteDrawTiled;
                harmony.Patch(mSpriteDrawTiled, prefix: new HarmonyMethod(typeof(ClientSpriteBatcherOpt), nameof(Pre_Sprite_DrawTiled)) { priority = Priority.Last });
                count++;
            }
        }

        if (submitWireQuad != null && trackedSbDrawVertices != null)
        {
            MethodInfo? mWireSectionDraw = typeof(Wire.WireSection).GetMethod(
                nameof(Wire.WireSection.Draw),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null,
                new[] { typeof(ISpriteBatch), typeof(Sprite), typeof(Color), typeof(Vector2), typeof(float), typeof(float) },
                null);
            if (mWireSectionDraw != null)
            {
                trackedWireSectionDraw = mWireSectionDraw;
                harmony.Patch(mWireSectionDraw, prefix: new HarmonyMethod(typeof(ClientSpriteBatcherOpt), nameof(Pre_WireSection_Draw)) { priority = Priority.Last });
                count++;
            }
        }

        return count;
    }

    private static void RefreshSubmitPatchSafety()
    {
        bool sbSpriteSafe = trackedSbDrawSprite != null && PatchSafety.HasOnlyKnownPatches(trackedSbDrawSprite, PatchAllow.None);
        bool sbVertsSafe = trackedSbDrawVertices != null && PatchSafety.HasOnlyKnownPatches(trackedSbDrawVertices, PatchAllow.None);
        canFastSpriteDraw = sbSpriteSafe && PatchSafety.HasOnlyKnownPatches(trackedSpriteDraw, PatchAllow.LuaCs);
        canFastSpriteDrawTiled = sbSpriteSafe && PatchSafety.HasOnlyKnownPatches(trackedSpriteDrawTiled, PatchAllow.LuaCs);
        canFastWireSectionDraw = sbVertsSafe && PatchSafety.HasOnlyKnownPatches(trackedWireSectionDraw, PatchAllow.LuaCs);
    }

    private static void ResetSubmitPatchState()
    {
        trackedSpriteDraw = null;
        trackedSpriteDrawTiled = null;
        trackedWireSectionDraw = null;
        trackedSbDrawSprite = null;
        trackedSbDrawVertices = null;
        canFastSpriteDraw = false;
        canFastSpriteDrawTiled = false;
        canFastWireSectionDraw = false;
    }

    private static void ResetSubmitCounters()
    {
        FastSubmittedSprites = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ComputeSortKey(SpriteSortMode sortMode, Texture2D tex, float layerDepth) => sortMode switch
    {
        SpriteSortMode.Texture => tex.SortingKey,
        SpriteSortMode.FrontToBack => layerDepth,
        SpriteSortMode.BackToFront => -layerDepth,
        _ => 0f
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSpriteQuad(
        in SpriteQuadDesc q,
        ref VertexPositionColorTexture tl,
        ref VertexPositionColorTexture tr,
        ref VertexPositionColorTexture bl,
        ref VertexPositionColorTexture br)
    {
        float depth = q.Depth;
        Color color = q.Color;
        float u0 = q.TlUv.X;
        float v0 = q.TlUv.Y;
        float u1 = q.BrUv.X;
        float v1 = q.BrUv.Y;

        if (!q.Rotated)
        {
            float x = q.X;
            float y = q.Y;
            float xw = x + q.W;
            float yh = y + q.H;

            tl.Position.X = x;
            tl.Position.Y = y;
            tl.Position.Z = depth;
            tl.Color = color;
            tl.TextureCoordinate.X = u0;
            tl.TextureCoordinate.Y = v0;

            tr.Position.X = xw;
            tr.Position.Y = y;
            tr.Position.Z = depth;
            tr.Color = color;
            tr.TextureCoordinate.X = u1;
            tr.TextureCoordinate.Y = v0;

            bl.Position.X = x;
            bl.Position.Y = yh;
            bl.Position.Z = depth;
            bl.Color = color;
            bl.TextureCoordinate.X = u0;
            bl.TextureCoordinate.Y = v1;

            br.Position.X = xw;
            br.Position.Y = yh;
            br.Position.Z = depth;
            br.Color = color;
            br.TextureCoordinate.X = u1;
            br.TextureCoordinate.Y = v1;
        }
        else
        {
            float x = q.X;
            float y = q.Y;
            float dx = q.Dx;
            float dy = q.Dy;
            float dxw = dx + q.W;
            float dyh = dy + q.H;
            float sin = q.Sin;
            float cos = q.Cos;

            float dxCos = dx * cos;
            float dxSin = dx * sin;
            float dySin = dy * sin;
            float dyCos = dy * cos;
            float dxwCos = dxw * cos;
            float dxwSin = dxw * sin;
            float dyhSin = dyh * sin;
            float dyhCos = dyh * cos;

            tl.Position.X = x + dxCos - dySin;
            tl.Position.Y = y + dxSin + dyCos;
            tl.Position.Z = depth;
            tl.Color = color;
            tl.TextureCoordinate.X = u0;
            tl.TextureCoordinate.Y = v0;

            tr.Position.X = x + dxwCos - dySin;
            tr.Position.Y = y + dxwSin + dyCos;
            tr.Position.Z = depth;
            tr.Color = color;
            tr.TextureCoordinate.X = u1;
            tr.TextureCoordinate.Y = v0;

            bl.Position.X = x + dxCos - dyhSin;
            bl.Position.Y = y + dxSin + dyhCos;
            bl.Position.Z = depth;
            bl.Color = color;
            bl.TextureCoordinate.X = u0;
            bl.TextureCoordinate.Y = v1;

            br.Position.X = x + dxwCos - dyhSin;
            br.Position.Y = y + dxwSin + dyhCos;
            br.Position.Z = depth;
            br.Color = color;
            br.TextureCoordinate.X = u1;
            br.TextureCoordinate.Y = v1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyShiftedWireVert(
        in VertexPositionColorTexture src,
        float offsetX,
        float offsetY,
        Color color,
        ref VertexPositionColorTexture dst)
    {
        dst.Position.X = src.Position.X + offsetX;
        dst.Position.Y = src.Position.Y - offsetY;
        dst.Position.Z = src.Position.Z;
        dst.Color = color;
        dst.TextureCoordinate = src.TextureCoordinate;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyShiftedWireQuad(
        VertexPositionColorTexture[] verts,
        float offsetX,
        float offsetY,
        Color color,
        ref VertexPositionColorTexture tl,
        ref VertexPositionColorTexture tr,
        ref VertexPositionColorTexture bl,
        ref VertexPositionColorTexture br)
    {
        ref VertexPositionColorTexture src = ref MemoryMarshal.GetArrayDataReference(verts);
        CopyShiftedWireVert(in src, offsetX, offsetY, color, ref tl);
        CopyShiftedWireVert(in Unsafe.Add(ref src, 1), offsetX, offsetY, color, ref tr);
        CopyShiftedWireVert(in Unsafe.Add(ref src, 2), offsetX, offsetY, color, ref bl);
        CopyShiftedWireVert(in Unsafe.Add(ref src, 3), offsetX, offsetY, color, ref br);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryBeginFastSubmit(
        ISpriteBatch spriteBatch,
        Sprite? sprite,
        out SpriteBatch sb,
        out SpriteSortMode sortMode,
        out Texture2D? tex)
    {
        if (sprite == null || spriteBatch is not SpriteBatch concreteSb || concreteSb.IsDisposed || !SbBeginCalled(concreteSb))
        {
            sb = null!;
            sortMode = default;
            tex = null;
            return false;
        }

        SpriteSortMode mode = SbSortMode(concreteSb);
        if (mode == SpriteSortMode.Immediate)
        {
            sb = null!;
            sortMode = default;
            tex = null;
            return false;
        }

        Texture2D? resolvedTex = SpriteGetTexture(sprite) ?? sprite.Texture;
        if (resolvedTex != null && resolvedTex.IsDisposed)
        {
            sb = null!;
            sortMode = default;
            tex = null;
            return false;
        }

        sb = concreteSb;
        sortMode = mode;
        tex = resolvedTex;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeTileSlice(
        int srcOrigin,
        int srcSize,
        ref float currDraw,
        bool isLastTile,
        float axisScale,
        float targetSpan,
        float texelSize,
        bool flip,
        out float tileSize,
        out float tilePos,
        out float uv0,
        out float uv1)
    {
        int sliceStart = srcOrigin;
        int sliceSpan = srcSize;

        if (currDraw < 0f)
        {
            float diff = -currDraw;
            currDraw += diff;
            int iDiff = (int)diff;
            sliceSpan -= iDiff;
            sliceStart += iDiff;
        }
        if (isLastTile)
        {
            int diff = (int)(((currDraw + sliceSpan * axisScale) - targetSpan) / axisScale);
            sliceSpan -= diff;
        }

        tileSize = sliceSpan * axisScale;
        tilePos = flip ? (targetSpan - currDraw - tileSize) : currDraw;
        uv0 = sliceStart * texelSize;
        uv1 = (sliceStart + sliceSpan) * texelSize;
        if (flip) { (uv0, uv1) = (uv1, uv0); }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Pre_Sprite_Draw(
        bool __runOriginal,
        Sprite __instance,
        ISpriteBatch spriteBatch,
        Vector2 pos,
        Color color,
        Vector2 origin,
        float rotate,
        Vector2 scale,
        SpriteEffects spriteEffect,
        float? depth)
    {
        if (!__runOriginal || !canFastSpriteDraw) { return true; }

        SubmitSpriteQuadDelegate? submit = submitSpriteQuad;
        if (submit == null || !TryBeginFastSubmit(spriteBatch, __instance, out SpriteBatch sb, out SpriteSortMode sortMode, out Texture2D? tex)) { return true; }
        if (tex == null) { return false; }

        ref Vector2 off = ref SpriteOffset(__instance);
        ref Rectangle srcRect = ref SpriteSourceRect(__instance);
        float posX = pos.X + off.X;
        float posY = pos.Y + off.Y;
        float rot = __instance.rotation + rotate;
        float d = depth ?? SpriteDepth(__instance);
        float ox = origin.X * scale.X;
        float oy = origin.Y * scale.Y;
        float w = srcRect.Width * scale.X;
        float h = srcRect.Height * scale.Y;

        float texelW = TexTexelWidth(tex);
        float texelH = TexTexelHeight(tex);
        float u0 = srcRect.X * texelW;
        float v0 = srcRect.Y * texelH;
        float u1 = (srcRect.X + srcRect.Width) * texelW;
        float v1 = (srcRect.Y + srcRect.Height) * texelH;

        if (spriteEffect != SpriteEffects.None)
        {
            if ((spriteEffect & SpriteEffects.FlipVertically) != 0) { (v0, v1) = (v1, v0); }
            if ((spriteEffect & SpriteEffects.FlipHorizontally) != 0) { (u0, u1) = (u1, u0); }
        }

        float sortKey = ComputeSortKey(sortMode, tex, d);
        SpriteQuadDesc quad;
        quad.W = w;
        quad.H = h;
        quad.Color = color;
        quad.TlUv.X = u0;
        quad.TlUv.Y = v0;
        quad.BrUv.X = u1;
        quad.BrUv.Y = v1;
        quad.Depth = d;

        if (rot == 0f)
        {
            quad.X = posX - ox;
            quad.Y = posY - oy;
            quad.Dx = 0f;
            quad.Dy = 0f;
            quad.Sin = 0f;
            quad.Cos = 1f;
            quad.Rotated = false;
        }
        else
        {
            (double sinD, double cosD) = Math.SinCos(rot);
            quad.X = posX;
            quad.Y = posY;
            quad.Dx = -ox;
            quad.Dy = -oy;
            quad.Sin = (float)sinD;
            quad.Cos = (float)cosD;
            quad.Rotated = true;
        }

        submit(sb, tex, sortKey, in quad);
        FastSubmittedSprites++;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Pre_Sprite_DrawTiled(
        bool __runOriginal,
        Sprite __instance,
        ISpriteBatch spriteBatch,
        Vector2 position,
        Vector2 targetSize,
        SpriteEffects spriteEffects,
        float rotation,
        Vector2? origin,
        Color? color,
        Vector2? startOffset,
        Vector2? textureScale,
        float? depth)
    {
        if (!__runOriginal || !canFastSpriteDrawTiled) { return true; }

        SubmitSpriteQuadDelegate? submit = submitSpriteQuad;
        if (submit == null || !TryBeginFastSubmit(spriteBatch, __instance, out SpriteBatch sb, out SpriteSortMode sortMode, out Texture2D? tex)) { return true; }
        if (tex == null) { return false; }

        bool flipHorizontal = (spriteEffects & SpriteEffects.FlipHorizontally) == SpriteEffects.FlipHorizontally;
        bool flipVertical = (spriteEffects & SpriteEffects.FlipVertically) == SpriteEffects.FlipVertically;

        float addedRotation = rotation + __instance.rotation;
        if (flipHorizontal != flipVertical) { addedRotation = -addedRotation; }

        float sin = 0f;
        float cos = 1f;
        bool rotated = addedRotation != 0f;
        if (rotated)
        {
            (double sinD, double cosD) = Math.SinCos(addedRotation);
            sin = (float)sinD;
            cos = (float)cosD;
        }

        Vector2 drawOffset = startOffset ?? Vector2.Zero;
        Vector2 scale = textureScale ?? Vector2.One;
        Color drawColor = color ?? Color.White;
        float originX = origin.HasValue ? origin.Value.X : 0f;
        float originY = origin.HasValue ? origin.Value.Y : 0f;

        float basePosX;
        float basePosY;
        if (!rotated)
        {
            basePosX = position.X - originX;
            basePosY = position.Y - originY;
        }
        else
        {
            float transformedOriginX = cos * originX + (-sin) * originY;
            float transformedOriginY = sin * originX + cos * originY;
            basePosX = position.X - transformedOriginX;
            basePosY = position.Y - transformedOriginY;
        }

        ref Rectangle srcRect = ref SpriteSourceRect(__instance);
        drawOffset.X = (drawOffset.X / scale.X) % srcRect.Width;
        drawOffset.Y = (drawOffset.Y / scale.Y) % srcRect.Height;

        int xTiles = (int)Math.Ceiling((targetSize.X + drawOffset.X * scale.X) / (srcRect.Width * scale.X));
        int yTiles = (int)Math.Ceiling((targetSize.Y + drawOffset.Y * scale.Y) / (srcRect.Height * scale.Y));
        if (xTiles <= 0 || yTiles <= 0) { return false; }

        float d = depth ?? SpriteDepth(__instance);
        float sortKey = ComputeSortKey(sortMode, tex, d);
        float texelW = TexTexelWidth(tex);
        float texelH = TexTexelHeight(tex);

        float currDrawX = -drawOffset.X;
        int submitted = 0;

        SpriteQuadDesc quad = default;
        quad.Sin = sin;
        quad.Cos = cos;
        quad.Color = drawColor;
        quad.Depth = d;
        quad.Rotated = rotated;

        for (int x = 0; x < xTiles; x++)
        {
            ComputeTileSlice(
                srcRect.X, srcRect.Width, ref currDrawX, x == xTiles - 1,
                scale.X, targetSize.X, texelW, flipHorizontal,
                out float tileW, out float tilePosX, out float u0, out float u1);

            quad.W = tileW;
            quad.TlUv.X = u0;
            quad.BrUv.X = u1;

            float advXx = cos * tilePosX;
            float advXy = sin * tilePosX;
            if (!rotated) { quad.X = tilePosX + basePosX; }

            float currDrawY = -drawOffset.Y;

            for (int y = 0; y < yTiles; y++)
            {
                ComputeTileSlice(
                    srcRect.Y, srcRect.Height, ref currDrawY, y == yTiles - 1,
                    scale.Y, targetSize.Y, texelH, flipVertical,
                    out float tileH, out float tilePosY, out float v0, out float v1);

                quad.H = tileH;
                quad.TlUv.Y = v0;
                quad.BrUv.Y = v1;

                if (!rotated)
                {
                    quad.Y = tilePosY + basePosY;
                }
                else
                {
                    quad.X = (advXx + (-sin) * tilePosY) + basePosX;
                    quad.Y = (advXy + cos * tilePosY) + basePosY;
                }

                submit(sb, tex, sortKey, in quad);

                currDrawY += tileH;
                submitted++;
            }

            currDrawX += tileW;
        }

        FastSubmittedSprites += submitted;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Pre_WireSection_Draw(
        bool __runOriginal,
        Wire.WireSection __instance,
        ISpriteBatch spriteBatch,
        Sprite wireSprite,
        Color color,
        Vector2 offset,
        float depth,
        float width)
    {
        if (!__runOriginal || !canFastWireSectionDraw) { return true; }
        if (width <= 0f) { return false; }

        if (!MathUtils.NearlyEqual(WireSectionCachedWidth(__instance), width)) { return true; }

        VertexPositionColorTexture[]? verts = __instance.vertices;
        if (verts == null || verts.Length != 4) { return true; }

        SubmitWireQuadDelegate? submit = submitWireQuad;
        if (submit == null || !TryBeginFastSubmit(spriteBatch, wireSprite, out SpriteBatch sb, out SpriteSortMode sortMode, out Texture2D? tex) || tex == null) { return true; }

        float sortKey = ComputeSortKey(sortMode, tex, depth);
        submit(sb, tex, sortKey, verts, offset.X, offset.Y, color);
        FastSubmittedSprites++;
        return false;
    }
}
#endif
