#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Extensions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    private static readonly Dictionary<List<ILevelRenderableObject>, Scenery> sceneries = new();

    internal static Scenery? KeepScenery(GraphicsDevice device, List<ILevelRenderableObject> objects, Camera camera, Color backgroundColor)
    {
        if (!patched || failed || Screen.Selected is not GameScreen) { return null; }

        try
        {
            if (!sceneries.TryGetValue(objects, out Scenery? scenery))
            {
                scenery = new Scenery(device);
                sceneries.Add(objects, scenery);
            }

            scenery.Update(objects, camera.WorldViewCenter, backgroundColor);
            return scenery;
        }
        catch (Exception error)
        {
            Fail(error);
            return null;
        }
    }

    internal static void DrawPiece(SpriteBatch batch, LevelObject piece, Vector2 camera, Color backgroundColor, float depth)
    {
        Sprite sprite = piece.Sprite!;
        Vector3 position = piece.Position;
        Vector2 away = new(position.X - camera.X, camera.Y - position.Y);
        Color color = piece.Prefab.SpriteColor;
        sprite.Draw(
            batch,
            new Vector2(position.X, -position.Y) - away * (position.Z * LevelObjectManager.ParallaxStrength),
            Color.Lerp(color, color.Multiply(backgroundColor), position.Z / piece.Prefab.FadeOutDepth),
            sprite.Origin,
            piece.CurrentRotation,
            piece.CurrentScale,
            SpriteEffects.None,
            depth);
    }

    private static void ForgetScenery()
    {
        foreach (Scenery scenery in sceneries.Values)
        {
            scenery.Dispose();
        }

        sceneries.Clear();
    }

    // [Karto] Rocks and plants of the cave. They shift with the camera by their depth, so the depth is baked into the corners and the graphics card does the shifting.
    internal sealed class Scenery : IDisposable
    {
        private readonly record struct Look(ILevelRenderableObject Source, Sprite? Sprite, Texture2D? Texture, Vector3 Position, float Rotation, Vector2 Scale);

        private readonly record struct Stretch(int First, int Count, int FirstRun, int RunCount);

        private const int ShortestStretch = 4;
        private const int LookBack = 64;

        // [Karto] Every piece changes once or twice while it loads. Only the ones that go on are swaying and stay with the game.
        private const int ChangesOfStill = 3;

        private const float Margin = 2f;

        // [Karto] Pieces of different depth drift apart when the camera moves. Until it moved this far, the pulled together textures are sure to stay in order.
        private const float LongestTrip = 500f;

        private readonly GraphicsDevice device;
        private readonly SpriteRecorder recorder;
        private readonly PlacedEffect placedEffect;
        private readonly Dictionary<ILevelRenderableObject, int> changes = new();
        private readonly List<Look> looks = new();
        private readonly List<Stretch> stretches = new();
        private readonly List<Run> runs = new();
        private readonly List<VertexPositionColorTexture> corners = new();
        private DynamicVertexBuffer? buffer;
        private Vector2 bakedAt;
        private Color bakedColor;
        private int nextStretch;

        public Scenery(GraphicsDevice device)
        {
            this.device = device;
            recorder = new SpriteRecorder(device);
            placedEffect = new PlacedEffect(device);
        }

        public void Update(List<ILevelRenderableObject> objects, Vector2 camera, Color backgroundColor)
        {
            nextStretch = 0;
            bool isSame = looks.Count == objects.Count && backgroundColor == bakedColor && Math.Abs(camera.X - bakedAt.X) < LongestTrip && Math.Abs(camera.Y - bakedAt.Y) < LongestTrip;

            for (int i = 0; i < objects.Count && i < looks.Count; i++)
            {
                if (objects[i] != looks[i].Source)
                {
                    isSame = false;
                }
                else if (looks[i].Sprite != null && LookOf(objects[i]) != looks[i])
                {
                    changes[objects[i]] = changes.GetValueOrDefault(objects[i]) + 1;
                    isSame = false;
                }
            }

            if (!isSame)
            {
                Bake(objects, camera, backgroundColor);
            }
        }

        public bool IsNext(int index, out int count)
        {
            bool isNext = nextStretch < stretches.Count && stretches[nextStretch].First == index;
            count = isNext ? stretches[nextStretch].Count : 0;
            return isNext;
        }

        public void DrawNext(Camera camera, SamplerState sampler)
        {
            Stretch stretch = stretches[nextStretch++];
            Vector2 trip = camera.WorldViewCenter - bakedAt;
            Matrix shift = Matrix.Identity;
            shift.M31 = trip.X;
            shift.M32 = -trip.Y;
            shift.M33 = 0f;

            device.BlendState = BlendState.NonPremultiplied;
            device.DepthStencilState = DepthStencilState.None;
            device.RasterizerState = RasterizerState.CullCounterClockwise;
            device.SamplerStates[0] = sampler;
            device.SetVertexBuffer(buffer);
            device.Indices = ResidentPass.Quads(device);
            placedEffect.Place(shift * camera.Transform);
            placedEffect.CurrentTechnique.Passes[0].Apply();

            for (int i = stretch.FirstRun; i < stretch.FirstRun + stretch.RunCount; i++)
            {
                device.Textures[0] = runs[i].Texture;
                device.DrawIndexedPrimitives(PrimitiveType.TriangleList, runs[i].Start, 0, runs[i].Corners.Count / 2);
            }

            device.SetVertexBuffer(null);
        }

        public void Dispose()
        {
            buffer?.Dispose();
            recorder.Dispose();
            placedEffect.Dispose();
        }

        private Look LookOf(ILevelRenderableObject source)
        {
            if (source is not LevelObject { ActivePrefab.DeformableSprite: null, Sprite: { } sprite } piece || changes.GetValueOrDefault(source) > ChangesOfStill)
            {
                return new Look(source, null, null, default, 0f, default);
            }

            return new Look(source, sprite, sprite.Texture, piece.Position, piece.CurrentRotation, piece.CurrentScale);
        }

        private void Bake(List<ILevelRenderableObject> objects, Vector2 camera, Color backgroundColor)
        {
            SceneryBakes++;
            bakedAt = camera;
            bakedColor = backgroundColor;
            looks.Clear();
            looks.AddRange(objects.Select(LookOf));
            stretches.Clear();
            runs.Clear();

            for (int first = 0, end; first < looks.Count; first = end + 1)
            {
                end = first;

                while (end < looks.Count && looks[end].Sprite != null)
                {
                    end++;
                }

                if (end - first >= ShortestStretch)
                {
                    AddStretch(first, end - first);
                }
            }

            corners.Clear();

            foreach (Run run in runs)
            {
                run.Start = corners.Count;
                corners.AddRange(run.Corners);
            }

            if (corners.Count == 0)
            {
                return;
            }

            if (buffer == null || buffer.IsDisposed || buffer.VertexCount < corners.Count)
            {
                buffer?.Dispose();
                buffer = new DynamicVertexBuffer(device, VertexPositionColorTexture.VertexDeclaration, corners.Capacity, BufferUsage.WriteOnly);
            }

            buffer.SetData(corners.ToArray(), 0, corners.Count, SetDataOptions.Discard);
        }

        private void AddStretch(int first, int count)
        {
            int firstRun = runs.Count;

            for (int i = first; i < first + count; i++)
            {
                LevelObject piece = (LevelObject)looks[i].Source;
                float shift = piece.Position.Z * LevelObjectManager.ParallaxStrength;

                foreach (Shape shape in recorder.Record(batch => DrawPiece(batch, piece, bakedAt, bakedColor, 0f), Vector2.Zero))
                {
                    for (int corner = 0; corner < shape.Vertices.Length; corner++)
                    {
                        shape.Vertices[corner].Position.Z = shift;
                    }

                    Bounds room = Bounds.Of(shape.Vertices).Grow(Margin + Math.Abs(shift) * LongestTrip);
                    FindRun(firstRun, shape.Texture, room).Add(shape.Vertices, room);
                }
            }

            stretches.Add(new Stretch(first, count, firstRun, runs.Count - firstRun));
        }

        private Run FindRun(int firstRun, Texture2D texture, Bounds room)
        {
            for (int i = runs.Count - 1; i >= Math.Max(firstRun, runs.Count - LookBack); i--)
            {
                if (runs[i].Texture == texture)
                {
                    return runs[i];
                }

                if (runs[i].Rooms.Exists(other => other.Touches(room)))
                {
                    break;
                }
            }

            runs.Add(new Run(texture));
            return runs[^1];
        }

        private sealed class Run
        {
            public readonly Texture2D Texture;
            public readonly List<Bounds> Rooms = new();
            public readonly List<VertexPositionColorTexture> Corners = new();
            public int Start;

            public Run(Texture2D texture)
            {
                Texture = texture;
            }

            public void Add(VertexPositionColorTexture[] corners, Bounds room)
            {
                Corners.AddRange(corners);
                Rooms.Add(room);
            }
        }
    }
}
#endif
