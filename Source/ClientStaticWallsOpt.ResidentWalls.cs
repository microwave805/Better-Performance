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
    // [Karto] Keeps every wall of the submarines around the camera, so turning the camera never means building anything.
    private sealed class ResidentWalls : IDisposable
    {
        private const int NearView = 1500;
        private const int ViewMargin = 150;
        private const int TicksPerLook = 8;
        private const int TicksPerRecord = 600;

        public int Count => inPlace.Count;

        private readonly SpriteRecorder recorder;
        private readonly ResidentPass back;
        private readonly ResidentPass front;
        private readonly Dictionary<Structure, ResidentWall> walls = new();
        private readonly List<ResidentWall> inPlace = new();
        private readonly List<ResidentWall> torn = new();
        private readonly List<Submarine> near = new();
        private readonly List<Submarine> nearNow = new();
        private readonly HashSet<(Submarine?, Submarine?)> touching = new();
        private readonly HashSet<(Submarine?, Submarine?)> touchingNow = new();
        private readonly List<Placed> ordered = new();
        private int entityCount;
        private double tick;
        private int check;

        public ResidentWalls(GraphicsDevice device)
        {
            recorder = new SpriteRecorder(device);
            back = new ResidentPass(device, wall => wall.Back);
            front = new ResidentPass(device, wall => wall.Front);
            DentState.Connect();
        }

        public void Update(Camera camera, Effect damageEffect)
        {
            Change change;

            if (tick == Timing.TotalTime && back.IsUsable && front.IsUsable)
            {
                change = Change.None;

                foreach (ResidentWall wall in torn)
                {
                    change = Bigger(change, wall.Refresh(recorder, damageEffect, false));
                }

                Apply(change);
                return;
            }

            tick = Timing.TotalTime;
            torn.Clear();
            change = FindWalls(camera) ? Change.Layout : Change.None;
            bool lost = !back.IsUsable || !front.IsUsable;
            check = (check + 1) % TicksPerRecord;
            Rectangle view = camera.WorldView;
            view = new Rectangle(view.X - ViewMargin, view.Y + ViewMargin, view.Width + ViewMargin * 2, view.Height + ViewMargin * 2);

            for (int i = 0; i < inPlace.Count; i++)
            {
                bool due = inPlace[i].IsRestless || i % TicksPerLook == check % TicksPerLook;

                if (!lost && (!due || !inPlace[i].Look(view)))
                {
                    continue;
                }

                change = Bigger(change, inPlace[i].Refresh(recorder, damageEffect, lost || i % TicksPerRecord == check));

                if (inPlace[i].IsTorn)
                {
                    torn.Add(inPlace[i]);
                }
            }

            Apply(change);
        }

        public void DrawBack(Camera camera)
        {
            back.Draw(camera.Transform, SamplerState.LinearClamp, null);
        }

        public void DrawFront(Camera camera, Effect damageEffect)
        {
            front.Draw(camera.Transform, SamplerState.LinearWrap, damageEffect);
        }

        public ResidentWall? Find(MapEntity entity)
        {
            return entity is Structure structure && ResidentWall.CanLeaveList(structure) ? walls.GetValueOrDefault(structure) : null;
        }

        public ResidentWall? FindInPlace(Structure structure)
        {
            return walls.TryGetValue(structure, out ResidentWall? wall) && wall.IsInView && wall.InItemPass ? wall : null;
        }

        public void Dispose()
        {
            recorder.Dispose();
            back.Dispose();
            front.Dispose();
        }

        private static Change Bigger(Change a, Change b)
        {
            return a > b ? a : b;
        }

        private void Apply(Change change)
        {
            if (change == Change.Layout)
            {
                Build();
            }
            else if (change == Change.Corners)
            {
                back.MoveLoose();
                front.MoveLoose();
            }
        }

        private bool FindWalls(Camera camera)
        {
            nearNow.Clear();
            touchingNow.Clear();

            foreach (Submarine submarine in Submarine.Loaded)
            {
                if (Submarine.RectsOverlap(Around(submarine, NearView), camera.WorldView))
                {
                    nearNow.Add(submarine);
                }
            }

            for (int i = 0; i < nearNow.Count; i++)
            {
                for (int j = i + 1; j < nearNow.Count; j++)
                {
                    if (Submarine.RectsOverlap(Around(nearNow[i], 200), Around(nearNow[j], 200)))
                    {
                        touchingNow.Add((nearNow[i], nearNow[j]));
                        touchingNow.Add((nearNow[j], nearNow[i]));
                    }
                }
            }

            bool changed = !touchingNow.SetEquals(touching);

            if (changed)
            {
                touching.Clear();
                touching.UnionWith(touchingNow);
            }

            if (nearNow.SequenceEqual(near) && entityCount == MapEntity.MapEntityList.Count)
            {
                return changed;
            }

            near.Clear();
            near.AddRange(nearNow);
            entityCount = MapEntity.MapEntityList.Count;
            List<Structure> found = MapEntity.MapEntityList.OfType<Structure>().Where(s => !s.Removed && s.Prefab.Sprite != null && (s.Submarine == null || near.Contains(s.Submarine))).ToList();
            var kept = new List<ResidentWall>(found.Count);

            foreach (Structure structure in found)
            {
                if (!walls.TryGetValue(structure, out ResidentWall? wall))
                {
                    walls[structure] = wall = new ResidentWall(structure);
                }

                kept.Add(wall);
            }

            if (kept.SequenceEqual(inPlace))
            {
                return changed;
            }

            inPlace.Clear();
            inPlace.AddRange(kept);
            return true;
        }

        private void Build()
        {
            WallBuilds++;
            ordered.Clear();

            foreach (ResidentWall wall in inPlace.Where(wall => wall.InBackPass))
            {
                AddShapes(wall, wall.Back.Length);
            }

            back.Build(ordered.OrderByDescending(placed => placed.Wall.Back[placed.Index].Depth).ToList(), CanOverlap);
            ordered.Clear();

            foreach (ResidentWall wall in inPlace.OrderByDescending(wall => wall.FrontDepth))
            {
                AddShapes(wall, wall.Front.Length);
            }

            front.Build(ordered, CanOverlap);
        }

        private void AddShapes(ResidentWall wall, int count)
        {
            for (int i = 0; i < count; i++)
            {
                ordered.Add(new Placed(wall, i));
            }
        }

        private bool CanOverlap(Submarine? a, Submarine? b)
        {
            return a == null || b == null || touching.Contains((a, b));
        }

        private static Rectangle Around(Submarine submarine, int margin)
        {
            Rectangle borders = submarine.VisibleBorders;
            return new Rectangle(borders.X + (int)submarine.WorldPosition.X - margin, borders.Y + (int)submarine.WorldPosition.Y + margin, borders.Width + margin * 2, borders.Height + margin * 2);
        }
    }
}
#endif
