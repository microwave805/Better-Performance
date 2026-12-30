#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using BodyType = FarseerPhysics.BodyType;
using ConvertUnits = FarseerPhysics.ConvertUnits;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    // [Karto] The game changes 60 times a second but draws more often, so the frames in between repeat what the items looked like.
    private sealed class ItemEcho
    {
        private readonly record struct Piece(MapEntity? Live, int Place, int Start, int Count);

        private const float Leeway = 16f;

        // [Karto] Abyss FM plays pictures on its screens at its own pace.
        private const string ScreenPrefix = "abyssfm";

        private readonly List<Piece> pieces = new();
        private readonly List<(Submarine? Submarine, Vector2 Origin)> places = new();
        private readonly Dictionary<ItemPrefab, bool> plain = new();
        private readonly SpriteOrder spriteOrder = new();
        private Vector2[] moves = Array.Empty<Vector2>();
        private Bounds[] room = Array.Empty<Bounds>();
        private int[] order = Array.Empty<int>();
        private float edge;
        private int total;
        private bool isWaiting;
        private bool isAnew;
        private bool isOrdered;
        private BatchSprite[] sprites = new BatchSprite[2048];
        private readonly LaidWires wires = new();
        private Batch? batch;
        private int count;
        private (double Tick, int Version, float Zoom) moment;

        public void Draw(SpriteBatch spriteBatch, List<MapEntity> visible, List<ResidentWall> walls, ResidentWalls kept, int version, Camera camera)
        {
            if (batch == null || !batch.IsFor(spriteBatch))
            {
                batch = new Batch(spriteBatch);
                pieces.Clear();
            }

            var now = (Timing.TotalTime, version, camera.Zoom);

            if (now == moment && pieces.Count > 0)
            {
                isAnew = false;
                MeasureMoves();
                isWaiting = Repeat(spriteBatch, batch);
                return;
            }

            moment = now;
            Record(spriteBatch, batch, visible, walls, kept, camera.Zoom);
            isAnew = true;
            isOrdered = false;
            isWaiting = batch.Count == count;
        }

        private void Record(SpriteBatch spriteBatch, Batch batch, List<MapEntity> visible, List<ResidentWall> walls, ResidentWalls kept, float zoom)
        {
            pieces.Clear();
            places.Clear();
            Array.Clear(sprites, 0, Math.Max(count, total));
            count = 0;

            foreach (ResidentWall wall in walls)
            {
                int start = batch.Count;
                wall.Submit(spriteBatch);
                Keep(batch, start, wall.Submarine);
            }

            foreach (MapEntity entity in visible)
            {
                if (entity.Removed || !entity.DrawBelowWater || (entity is Structure && entity.SpriteDepth >= 0.9f))
                {
                    continue;
                }

                int start = batch.Count;

                if (entity is Structure structure && kept.FindInPlace(structure) is { } solid)
                {
                    solid.Submit(spriteBatch);
                    Keep(batch, start, structure.Submarine);
                    continue;
                }

                if (LaidWires.Find(entity) is { } wire)
                {
                    if (!LaidWires.IsTooThin(wire, zoom))
                    {
                        Place(batch, wires.Draw(wire, spriteBatch, batch, LaidWires.Origin(entity.Submarine)), entity.Submarine);
                    }

                    continue;
                }

                entity.Draw(spriteBatch, editing: false);

                if (IsStill(entity))
                {
                    Keep(batch, start, entity.Submarine);
                }
                else if (batch.Count > start)
                {
                    KeepLive(batch, start, entity);
                }
            }
        }

        // [Karto] The crew and painted walls go into the same batch after the items and are sorted in between, so the order has to wait for them.
        public void Finish(Camera camera)
        {
            if (!isWaiting || batch == null || !batch.CanArrange)
            {
                return;
            }

            isWaiting = false;

            if (isAnew)
            {
                Order(batch, camera);
            }
            else if (!isOrdered || batch.Count != total || !StaysInOrder(batch))
            {
                OutgrownItemPasses++;
                return;
            }

            if (!isAnew) { ReusedItemPasses++; }
            batch.Arrange(order.AsSpan(0, total));
        }

        private void Order(Batch batch, Camera camera)
        {
            total = batch.Count;
            MakeRoom(total - count);

            if (order.Length < total)
            {
                room = new Bounds[sprites.Length];
                order = new int[sprites.Length];
            }

            for (int i = count; i < total; i++)
            {
                batch.Read(i, out sprites[i]);
            }

            // [Karto] Two pixels, because rounding can put a sprite on the next one.
            edge = 2f / camera.Zoom;

            foreach (Piece piece in pieces)
            {
                Reserve(piece.Start, piece.Count, piece.Live != null || piece.Place != 0 ? Leeway + Travel(piece.Live) : 0f);
            }

            Reserve(count, total - count, Leeway);
            spriteOrder.Build(sprites.AsSpan(0, total), room.AsSpan(0, total), camera.WorldView).CopyTo(order);
            isOrdered = true;
            SortedItemPasses++;
        }

        private void Reserve(int start, int amount, float leeway)
        {
            for (int i = start; i < start + amount; i++)
            {
                room[i] = Bounds.Of(sprites[i]).Grow(edge + leeway);
            }
        }

        private static float Travel(MapEntity? live)
        {
            return live is Item { body: { } body } ? ConvertUnits.ToDisplayUnits(Vector2.Distance(body.PrevPosition, body.SimPosition)) : 0f;
        }

        private bool StaysInOrder(Batch batch)
        {
            Vector2 first = places.Count > 0 ? moves[0] : Vector2.Zero;

            for (int i = 1; i < places.Count; i++)
            {
                Vector2 drift = moves[i] - first;

                if (MathF.Abs(drift.X) > Leeway || MathF.Abs(drift.Y) > Leeway)
                {
                    return false;
                }
            }

            foreach (Piece piece in pieces)
            {
                if (piece.Live != null && !StaysInRoom(batch, piece.Start, piece.Count, first))
                {
                    return false;
                }
            }

            return StaysInRoom(batch, count, total - count, first);
        }

        private bool StaysInRoom(Batch batch, int start, int amount, Vector2 first)
        {
            for (int i = start; i < start + amount; i++)
            {
                Bounds now = batch.BoundsOf(i, out float depth);

                if (depth != sprites[i].SortKey || !room[i].Contains(now.Move(-first).Grow(edge)))
                {
                    return false;
                }
            }

            return true;
        }

        private void MeasureMoves()
        {
            if (moves.Length < places.Count)
            {
                moves = new Vector2[places.Count];
            }

            for (int i = 0; i < places.Count; i++)
            {
                moves[i] = ResidentWall.Origin(places[i].Submarine) - places[i].Origin;
            }
        }

        private bool Repeat(SpriteBatch spriteBatch, Batch batch)
        {
            bool isAligned = true;

            foreach (Piece piece in pieces)
            {
                isAligned &= batch.Count == piece.Start;
                piece.Live?.Draw(spriteBatch, editing: false);

                if (piece.Live != null)
                {
                    continue;
                }

                Vector2 move = moves[piece.Place];

                for (int i = piece.Start; i < piece.Start + piece.Count; i++)
                {
                    batch.Write(sprites[i], move.X, move.Y);
                }
            }

            return isAligned && batch.Count == count;
        }

        private void Keep(Batch batch, int start, Submarine? submarine)
        {
            int added = batch.Count - start;

            if (added <= 0)
            {
                return;
            }

            Read(batch, start, added);
            Add(added, submarine);
        }

        private void KeepLive(Batch batch, int start, MapEntity entity)
        {
            int added = batch.Count - start;
            Read(batch, start, added);
            pieces.Add(new Piece(entity, 0, count, added));
            count += added;
        }

        private void Read(Batch batch, int start, int added)
        {
            MakeRoom(added);

            for (int i = 0; i < added; i++)
            {
                batch.Read(start + i, out sprites[count + i]);
            }
        }

        private void Place(Batch batch, BatchSprite[] drawn, Submarine? submarine)
        {
            if (drawn.Length == 0)
            {
                return;
            }

            Vector2 origin = LaidWires.Origin(submarine);
            MakeRoom(drawn.Length);

            for (int i = 0; i < drawn.Length; i++)
            {
                ref BatchSprite sprite = ref sprites[count + i];
                sprite = drawn[i];
                sprite.Move(origin.X, origin.Y);
                batch.Write(sprite, 0f, 0f);
            }

            Add(drawn.Length, submarine);
        }

        private void MakeRoom(int added)
        {
            if (sprites.Length < count + added)
            {
                Array.Resize(ref sprites, Math.Max(count + added, sprites.Length * 2));
            }
        }

        private void Add(int added, Submarine? submarine)
        {
            int place = PlaceOf(submarine);

            if (pieces.Count > 0 && pieces[^1] is { Live: null } last && last.Place == place)
            {
                pieces[^1] = last with { Count = last.Count + added };
            }
            else
            {
                pieces.Add(new Piece(null, place, count, added));
            }

            count += added;
        }

        private int PlaceOf(Submarine? submarine)
        {
            for (int i = places.Count - 1; i >= 0; i--)
            {
                if (places[i].Submarine == submarine)
                {
                    return i;
                }
            }

            places.Add((submarine, ResidentWall.Origin(submarine)));
            return places.Count - 1;
        }

        private bool IsStill(MapEntity entity)
        {
            if (entity is not Item item)
            {
                return entity is Structure;
            }

            if (item.body != null && item.body.BodyType != BodyType.Static && !IsAtRest(item, item.body))
            {
                return false;
            }

            if (!plain.TryGetValue(item.Prefab, out bool isPlain))
            {
                isPlain = !item.Prefab.Identifier.StartsWith(ScreenPrefix) && ItemDrawables(item).TrueForAll(IsPlain);
                plain[item.Prefab] = isPlain;
            }

            return isPlain;
        }

        private static bool IsAtRest(Item item, PhysicsBody body)
        {
            return item.ParentInventory == null
                && body.Submarine == item.Submarine
                && body.NetworkPositionErrorOffset == Vector2.Zero
                && body.PrevPosition == body.FarseerBody.Position
                && BodyPrevRotation(body) == body.FarseerBody.Rotation;
        }

        // [Karto] Turrets and ropes point at things that move on their own, and other mods' parts can do anything.
        private static bool IsPlain(IDrawableComponent component)
        {
            return component is not (Turret or Rope) && component.GetType().Assembly == typeof(Item).Assembly;
        }
    }
}
#endif
