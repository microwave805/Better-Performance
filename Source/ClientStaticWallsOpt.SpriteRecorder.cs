#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    private sealed record Shape(Texture2D Texture, float Depth, float Cutoff, VertexPositionColorTexture[] Vertices);

    // [Karto] Lets the game's own code draw a wall and keeps what comes out, so the kept shapes match the game and its mods exactly.
    private sealed class SpriteRecorder : IDisposable
    {
        private readonly SpriteBatch spriteBatch;
        private readonly Batch batch;
        private readonly BatchEndEffect batchEnd;
        private readonly List<Shape> shapes = new();
        private readonly List<VertexPositionColorTexture> corners = new();
        private Vector2 origin;

        public SpriteRecorder(GraphicsDevice device)
        {
            spriteBatch = new SpriteBatch(device);
            batch = new Batch(spriteBatch);
            batchEnd = new BatchEndEffect(device, Collect);
            AccessTools.Field(typeof(SpriteBatch), "_spriteEffect").SetValue(spriteBatch, batchEnd);
        }

        public Shape[] Record(Action<SpriteBatch> draw, Vector2 origin)
        {
            this.origin = origin;
            shapes.Clear();
            spriteBatch.Begin();

            try
            {
                draw(spriteBatch);
                Collect();
            }
            finally
            {
                batch.Abandon();
            }

            return shapes.ToArray();
        }

        public void Dispose()
        {
            spriteBatch.Dispose();
            batchEnd.Dispose();
        }

        private void Collect()
        {
            Texture2D? texture = null;
            float depth = 0f;

            for (int i = 0; i < batch.Count; i++)
            {
                batch.Read(i, out BatchSprite sprite);

                if (sprite.Texture != texture || sprite.TopLeft.Position.Z != depth)
                {
                    AddShape(texture, depth);
                    texture = sprite.Texture;
                    depth = sprite.TopLeft.Position.Z;
                }

                AddCorner(sprite.TopLeft);
                AddCorner(sprite.TopRight);
                AddCorner(sprite.BottomLeft);
                AddCorner(sprite.BottomRight);
            }

            AddShape(texture, depth);
            batch.Empty();
        }

        private void AddCorner(VertexPositionColorTexture corner)
        {
            corner.Position.X -= origin.X;
            corner.Position.Y -= origin.Y;
            corners.Add(corner);
        }

        private void AddShape(Texture2D? texture, float depth)
        {
            if (corners.Count > 0)
            {
                shapes.Add(new Shape(texture!, depth, Submarine.DamageEffectCutoff, corners.ToArray()));
                corners.Clear();
            }
        }

        // [Karto] A damaged wall ends the batch halfway for every damage level, and this is the last stop before its sprites get drawn.
        private sealed class BatchEndEffect : SpriteEffect
        {
            private readonly Action ending;

            public BatchEndEffect(GraphicsDevice device, Action ending) : base(device)
            {
                this.ending = ending;
            }

            protected override void OnApply()
            {
                base.OnApply();
                ending();
            }
        }
    }
}
#endif
