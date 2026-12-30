#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    private readonly record struct Placed(ResidentWall Wall, int Index);

    private sealed class ResidentPass : IDisposable
    {
        private const int MaxQuads = 16383;
        private const int LookBack = 48;

        // [Karto] Smooth texture edges reach a little past the sprite.
        private const float Margin = 2f;

        private static IndexBuffer? quads;

        public int RunCount => runs.Count;

        public int SpriteCount { get; private set; }

        private readonly GraphicsDevice device;
        private readonly Func<ResidentWall, Shape[]> shapesOf;
        private readonly PlacedEffect placedEffect;
        private readonly List<Run> runs = new();
        private DynamicVertexBuffer? buffer;
        private VertexPositionColorTexture[] vertices = Array.Empty<VertexPositionColorTexture>();

        public ResidentPass(GraphicsDevice device, Func<ResidentWall, Shape[]> shapesOf)
        {
            this.shapesOf = shapesOf;
            this.device = device;
            placedEffect = new PlacedEffect(device);
        }

        public bool IsUsable => runs.TrueForAll(run => !run.Texture.IsDisposed);

        public void Build(List<Placed> ordered, Func<Submarine?, Submarine?, bool> canOverlap)
        {
            runs.Clear();

            foreach (Placed placed in ordered)
            {
                Shape shape = shapesOf(placed.Wall)[placed.Index];
                FindRun(placed, shape, canOverlap).Add(shape);
            }

            SpriteCount = runs.Sum(run => run.Corners) / 4;
            int total = SpriteCount * 4;

            if (vertices.Length < total)
            {
                vertices = new VertexPositionColorTexture[Math.Max(total, vertices.Length * 2)];
            }

            int next = 0;

            foreach (Run run in runs)
            {
                run.Start = next;

                foreach (Shape shape in run.Shapes)
                {
                    shape.Vertices.CopyTo(vertices, next);
                    next += shape.Vertices.Length;
                }
            }

            Upload(total);
        }

        public void MoveLoose()
        {
            foreach (Run run in runs)
            {
                if (run.Loose is { } loose)
                {
                    Shape shape = shapesOf(loose.Wall)[loose.Index];
                    run.Cutoff = shape.Cutoff;
                    shape.Vertices.CopyTo(vertices, run.Start);
                }
            }

            Upload(SpriteCount * 4);
        }

        private void Upload(int total)
        {
            if (total == 0)
            {
                return;
            }

            if (buffer == null || buffer.IsDisposed || buffer.VertexCount < total)
            {
                buffer?.Dispose();
                buffer = new DynamicVertexBuffer(device, VertexPositionColorTexture.VertexDeclaration, vertices.Length, BufferUsage.WriteOnly);
            }

            buffer.SetData(vertices, 0, total, SetDataOptions.Discard);
        }

        public void Draw(Matrix camera, SamplerState sampler, Effect? damageEffect)
        {
            if (runs.Count == 0)
            {
                return;
            }

            device.BlendState = BlendState.NonPremultiplied;
            device.DepthStencilState = DepthStencilState.None;
            device.RasterizerState = RasterizerState.CullCounterClockwise;
            device.SamplerStates[0] = sampler;
            device.SetVertexBuffer(buffer);
            device.Indices = Quads(device);
            Run? last = null;

            foreach (Run run in runs)
            {
                if (run.Loose is { Wall.IsInView: false })
                {
                    continue;
                }

                bool moved = last == null || last.Submarine != run.Submarine;

                if (moved)
                {
                    placedEffect.Place(ResidentWall.Origin(run.Submarine), camera);
                    placedEffect.CurrentTechnique.Passes[0].Apply();
                }

                if (damageEffect != null && (moved || last!.Cutoff != run.Cutoff))
                {
                    damageEffect.Parameters["aCutoff"].SetValue(run.Cutoff);
                    damageEffect.Parameters["cCutoff"].SetValue(run.Cutoff * 1.2f);
                    damageEffect.CurrentTechnique.Passes[0].Apply();
                }

                last = run;
                device.Textures[0] = run.Texture;

                for (int start = 0; start < run.Corners; start += MaxQuads * 4)
                {
                    int count = Math.Min(run.Corners - start, MaxQuads * 4);
                    device.DrawIndexedPrimitives(PrimitiveType.TriangleList, run.Start + start, 0, count / 2);
                }
            }

            // [Karto] Left bound, the next pass that writes this buffer would stall on it.
            device.SetVertexBuffer(null);
        }

        public void Dispose()
        {
            buffer?.Dispose();
            placedEffect.Dispose();
        }

        private Run FindRun(Placed placed, Shape shape, Func<Submarine?, Submarine?, bool> canOverlap)
        {
            Bounds bounds = Bounds.Of(shape.Vertices).Grow(Margin);
            Submarine? submarine = placed.Wall.Submarine;

            for (int i = runs.Count - 1; i >= Math.Max(0, runs.Count - LookBack) && !placed.Wall.IsLoose && runs[i].Loose == null; i--)
            {
                Run run = runs[i];

                if (run.Texture == shape.Texture && run.Submarine == submarine && run.Cutoff == shape.Cutoff)
                {
                    run.Bounds = run.Bounds.With(bounds);
                    return run;
                }

                if (run.Submarine == submarine ? run.Covers(bounds) : canOverlap(run.Submarine, submarine))
                {
                    break;
                }
            }

            var added = new Run(shape.Texture, submarine, shape.Cutoff, bounds, placed.Wall.IsLoose ? placed : null);
            runs.Add(added);
            return added;
        }

        private static IndexBuffer Quads(GraphicsDevice device)
        {
            if (quads != null && !quads.IsDisposed && quads.GraphicsDevice == device)
            {
                return quads;
            }

            var indices = new ushort[MaxQuads * 6];

            for (int quad = 0; quad < MaxQuads; quad++)
            {
                int corner = quad * 4;
                int[] order = { corner, corner + 1, corner + 2, corner + 1, corner + 3, corner + 2 };

                for (int i = 0; i < order.Length; i++)
                {
                    indices[quad * 6 + i] = (ushort)order[i];
                }
            }

            quads = new IndexBuffer(device, IndexElementSize.SixteenBits, indices.Length, BufferUsage.WriteOnly);
            quads.SetData(indices);
            return quads;
        }

        private sealed class Run
        {
            public readonly Texture2D Texture;
            public readonly Submarine? Submarine;
            public readonly Placed? Loose;
            public readonly List<Shape> Shapes = new();
            public float Cutoff;
            public Bounds Bounds;
            public int Start;
            public int Corners;
            private readonly List<Bounds> parts = new();

            public Run(Texture2D texture, Submarine? submarine, float cutoff, Bounds bounds, Placed? loose)
            {
                Texture = texture;
                Submarine = submarine;
                Cutoff = cutoff;
                Bounds = bounds;
                Loose = loose;
            }

            public void Add(Shape shape)
            {
                Shapes.Add(shape);
                parts.Add(Bounds.Of(shape.Vertices).Grow(Margin));
                Corners += shape.Vertices.Length;
            }

            public bool Covers(Bounds other)
            {
                return Bounds.Touches(other) && parts.Exists(part => part.Touches(other));
            }
        }

        private sealed class PlacedEffect : SpriteEffect
        {
            private Matrix place;

            public PlacedEffect(GraphicsDevice device) : base(device)
            {
            }

            public void Place(Vector2 origin, Matrix camera)
            {
                place = Matrix.CreateTranslation(origin.X, origin.Y, 0f) * camera;
            }

            protected override void OnApply()
            {
                Viewport viewport = GraphicsDevice.Viewport;
                Matrix.CreateOrthographicOffCenter(0f, viewport.Width, viewport.Height, 0f, 0f, -1f, out Matrix projection);
                Parameters["MatrixTransform"].SetValue(place * projection);
            }
        }
    }
}
#endif
