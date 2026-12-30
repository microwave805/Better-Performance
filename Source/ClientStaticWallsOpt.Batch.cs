#if CLIENT
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    private struct BatchSprite
    {
        public Texture2D? Texture;
        public SpriteBatch.EffectWithParams Effect;
        public float SortKey;
        public VertexPositionColorTexture TopLeft;
        public VertexPositionColorTexture TopRight;
        public VertexPositionColorTexture BottomLeft;
        public VertexPositionColorTexture BottomRight;

        public void Move(float x, float y)
        {
            Move(ref TopLeft.Position, x, y);
            Move(ref TopRight.Position, x, y);
            Move(ref BottomLeft.Position, x, y);
            Move(ref BottomRight.Position, x, y);
        }

        private static void Move(ref Vector3 position, float x, float y)
        {
            position.X += x;
            position.Y += y;
        }
    }

    // [Karto] MonoGame keeps the waiting sprites to itself, and these are the only ones that say what the game really drew.
    private sealed class Batch
    {
        private static readonly FieldInfo batcherField = AccessTools.Field(typeof(SpriteBatch), "_batcher");
        private static readonly FieldInfo itemsField = AccessTools.Field(batcherField.FieldType, "_batchItemList");
        private static readonly Type itemType = itemsField.FieldType.GetElementType()!;
        private static readonly AccessTools.FieldRef<object, object[]> items = AccessTools.FieldRefAccess<object, object[]>(itemsField);
        private static readonly AccessTools.FieldRef<object, int> itemCount = AccessTools.FieldRefAccess<object, int>(AccessTools.Field(batcherField.FieldType, "_batchItemCount"));
        private static readonly AccessTools.FieldRef<object, Texture2D?> texture = Access<Texture2D?>("Texture");
        private static readonly AccessTools.FieldRef<object, SpriteBatch.EffectWithParams> effect = Access<SpriteBatch.EffectWithParams>("Effect");
        private static readonly AccessTools.FieldRef<object, float> sortKey = Access<float>("SortKey");
        private static readonly AccessTools.FieldRef<object, VertexPositionColorTexture> topLeft = Access<VertexPositionColorTexture>("vertexTL");
        private static readonly AccessTools.FieldRef<object, VertexPositionColorTexture> topRight = Access<VertexPositionColorTexture>("vertexTR");
        private static readonly AccessTools.FieldRef<object, VertexPositionColorTexture> bottomLeft = Access<VertexPositionColorTexture>("vertexBL");
        private static readonly AccessTools.FieldRef<object, VertexPositionColorTexture> bottomRight = Access<VertexPositionColorTexture>("vertexBR");

        // [Karto] Looks like the game's own state and tells ClientSpriteBatcherOpt that this batch is already in order.
        public static readonly BlendState Arranged = new()
        {
            Name = "BaroTurbo.Arranged",
            ColorSourceBlend = BlendState.NonPremultiplied.ColorSourceBlend,
            ColorDestinationBlend = BlendState.NonPremultiplied.ColorDestinationBlend,
            ColorBlendFunction = BlendState.NonPremultiplied.ColorBlendFunction,
            AlphaSourceBlend = BlendState.NonPremultiplied.AlphaSourceBlend,
            AlphaDestinationBlend = BlendState.NonPremultiplied.AlphaDestinationBlend,
            AlphaBlendFunction = BlendState.NonPremultiplied.AlphaBlendFunction
        };

        private readonly SpriteBatch spriteBatch;
        private readonly object batcher;
        private readonly Func<object> createItem;
        private object[] unarranged = Array.Empty<object>();

        public Batch(SpriteBatch spriteBatch)
        {
            this.spriteBatch = spriteBatch;
            batcher = batcherField.GetValue(spriteBatch)!;
            createItem = AccessTools.MethodDelegate<Func<object>>(AccessTools.Method(batcher.GetType(), "CreateBatchItem"), batcher);
        }

        public int Count => itemCount(batcher);

        public bool CanArrange => SbSortMode(spriteBatch) == SpriteSortMode.BackToFront && SbBlendState(spriteBatch) == BlendState.NonPremultiplied;

        public bool IsFor(SpriteBatch other)
        {
            return spriteBatch == other;
        }

        public void Read(int index, out BatchSprite sprite)
        {
            object item = items(batcher)[index];
            sprite.Texture = texture(item);
            sprite.Effect = effect(item);
            sprite.SortKey = sortKey(item);
            sprite.TopLeft = topLeft(item);
            sprite.TopRight = topRight(item);
            sprite.BottomLeft = bottomLeft(item);
            sprite.BottomRight = bottomRight(item);
        }

        public Bounds BoundsOf(int index, out float depth)
        {
            object item = items(batcher)[index];
            depth = sortKey(item);
            return Bounds.Of(topLeft(item).Position, topRight(item).Position, bottomLeft(item).Position, bottomRight(item).Position);
        }

        public void Write(in BatchSprite sprite, float x, float y)
        {
            object item = createItem();
            texture(item) = sprite.Texture;
            effect(item) = sprite.Effect;
            sortKey(item) = sprite.SortKey;
            Move(ref topLeft(item), sprite.TopLeft, x, y);
            Move(ref topRight(item), sprite.TopRight, x, y);
            Move(ref bottomLeft(item), sprite.BottomLeft, x, y);
            Move(ref bottomRight(item), sprite.BottomRight, x, y);
        }

        public void Arrange(ReadOnlySpan<int> order)
        {
            object[] waiting = items(batcher);

            if (unarranged.Length < order.Length)
            {
                unarranged = new object[waiting.Length];
            }

            Array.Copy(waiting, unarranged, order.Length);

            for (int i = 0; i < order.Length; i++)
            {
                waiting[i] = unarranged[order[i]];
            }

            SbSortMode(spriteBatch) = SpriteSortMode.Deferred;
            SbBlendState(spriteBatch) = Arranged;
        }

        public void Empty()
        {
            TakeBack(0);
        }

        public void TakeBack(int start)
        {
            for (int i = start; i < Count; i++)
            {
                texture(items(batcher)[i]) = null;
            }

            itemCount(batcher) = start;
        }

        public void Abandon()
        {
            Empty();
            SbBeginCalled(spriteBatch) = false;
        }

        private static void Move(ref VertexPositionColorTexture corner, in VertexPositionColorTexture from, float x, float y)
        {
            corner = from;
            corner.Position.X += x;
            corner.Position.Y += y;
        }

        private static AccessTools.FieldRef<object, T> Access<T>(string name)
        {
            return AccessTools.FieldRefAccess<object, T>(AccessTools.Field(itemType, name));
        }
    }
}
#endif
