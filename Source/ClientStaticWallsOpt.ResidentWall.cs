#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    private enum Change
    {
        None,
        Corners,
        Layout
    }

    private sealed class ResidentWall
    {
        private readonly record struct Appearance(Color Color, Rectangle Rect, Vector2 TextureOffset, Vector2 TextureScale, float Depth, float Scale, float Rotation, bool Hidden, bool Highlighted, Dent Dent, float Damage);

        private const int TicksToSettle = 60;

        private readonly Structure structure;
        private readonly bool animated;
        private readonly bool canDent;
        private readonly List<VertexPositionColorTexture[]> placed = new();
        private Vector2 placedOrigin;
        private Appearance look;
        private bool recorded;
        private int ticksAtRest = TicksToSettle;

        public Shape[] Back { get; private set; } = Array.Empty<Shape>();

        public Shape[] Front { get; private set; } = Array.Empty<Shape>();

        public Submarine? Submarine => structure.Submarine;

        // [Karto] The game splits its two passes at this depth, and pieces with a background sprite are in both.
        public bool InBackPass => (structure.SpriteDepth >= 0.9f || structure.Prefab.BackgroundSprite != null) && !IsBehindSubs(structure);

        public bool InItemPass => structure.SpriteDepth < 0.9f;

        public float FrontDepth { get; private set; }

        // [Karto] Bending walls and torn off panels move every tick, so they get their own draws that can be rewritten in place.
        public bool IsLoose { get; private set; }

        public bool IsInView { get; private set; }

        public bool IsTorn => look.Dent.IsTorn;

        public bool IsRestless => !recorded || IsLoose || look.Damage > 0f || look.Dent != default || structure.HasDamage || structure.IsHighlighted != look.Highlighted || (structure.Removed && !look.Hidden);

        public ResidentWall(Structure structure)
        {
            this.structure = structure;
            animated = structure.Prefab.DecorativeSprites.Length > 0;
            canDent = structure.Prefab.Body;
        }

        public static Vector2 Origin(Submarine? submarine)
        {
            return submarine == null ? Vector2.Zero : new Vector2(submarine.DrawPosition.X, -submarine.DrawPosition.Y);
        }

        public static bool CanLeaveList(Structure structure)
        {
            return structure.Submarine != null
                && !IsBehindSubs(structure)
                && structure.Prefab is { Sprite: not null, Body: false }
                && structure.SpriteDepth > 0.5f;
        }

        public bool Look(Rectangle view)
        {
            IsInView = structure.IsVisible(view);
            return IsInView || !recorded;
        }

        // [Karto] Nothing in the game reports a repainted, moved or hurt wall, so its look is compared instead.
        public Change Refresh(SpriteRecorder recorder, Effect damageEffect, bool force)
        {
            Dent dent = canDent ? DentState.Of(structure) : default;
            var current = new Appearance(structure.SpriteColor, structure.Rect, structure.TextureOffset, structure.TextureScale, structure.SpriteDepth, structure.Scale, structure.RotationRad, structure.IsHidden || structure.Removed, structure.IsHighlighted, dent, Damage());

            ticksAtRest = current == look || !recorded ? ticksAtRest + 1 : 0;
            bool loose = animated || dent.IsTorn || ticksAtRest < TicksToSettle;

            if (recorded && !force && !animated && !dent.IsTorn && current == look && loose == IsLoose)
            {
                return Change.None;
            }

            look = current;
            recorded = true;
            Vector2 origin = Origin(structure.Submarine);

            if (dent != default)
            {
                DentState.RefillDetail();
            }

            Shape[] back = structure.DrawBelowWater && !structure.Removed ? recorder.Record(batch => structure.Draw(batch, editing: false), origin) : Array.Empty<Shape>();
            Shape[] front = Array.Empty<Shape>();

            if (structure.DrawDamageEffect && !structure.Removed)
            {
                Submarine.DamageEffectCutoff = 0f;
                front = recorder.Record(batch => structure.DrawDamage(batch, damageEffect, editing: false), origin);
                Submarine.DamageEffectCutoff = 0f;
            }

            float frontDepth = structure.GetDrawDepth();

            bool sameLayout = loose == IsLoose && frontDepth == FrontDepth && Same(back, Back, IsSameLayout) && Same(front, Front, IsSameLayout);

            if (sameLayout && Same(back, Back, IsSameShape) && Same(front, Front, IsSameShape))
            {
                return Change.None;
            }

            Back = back;
            Front = front;
            FrontDepth = frontDepth;
            IsLoose = loose;
            placed.Clear();
            return sameLayout && loose ? Change.Corners : Change.Layout;
        }

        public void Submit(SpriteBatch spriteBatch)
        {
            Vector2 origin = Origin(structure.Submarine);

            if (placed.Count != Back.Length || placedOrigin != origin)
            {
                Place(origin);
            }

            for (int i = 0; i < Back.Length; i++)
            {
                spriteBatch.Draw(Back[i].Texture, placed[i], Back[i].Depth);
            }
        }

        // [Karto] Always from the fixed corners, or rounding pulls the tiles apart on a long trip.
        private void Place(Vector2 origin)
        {
            if (placed.Count != Back.Length)
            {
                placed.Clear();
                placed.AddRange(Back.Select(shape => (VertexPositionColorTexture[])shape.Vertices.Clone()));
            }

            placedOrigin = origin;

            for (int i = 0; i < Back.Length; i++)
            {
                for (int corner = 0; corner < placed[i].Length; corner++)
                {
                    placed[i][corner].Position.X = origin.X + Back[i].Vertices[corner].Position.X;
                    placed[i][corner].Position.Y = origin.Y + Back[i].Vertices[corner].Position.Y;
                }
            }
        }

        private static bool IsBehindSubs(Structure structure)
        {
            return structure.Submarine?.Info?.OutpostGenerationParams?.DrawBehindSubs == true;
        }

        private float Damage()
        {
            float sum = 0f;

            for (int i = 0; i < structure.Sections.Length; i++)
            {
                // [Karto] Weighted, so damage moving from one section to the next still counts as a change.
                sum += structure.Sections[i].damage * (i + 1);
            }

            return sum;
        }

        private static bool Same(Shape[] a, Shape[] b, Func<Shape, Shape, bool> isSame)
        {
            return a.Length == b.Length && a.Zip(b).All(pair => isSame(pair.First, pair.Second));
        }

        private static bool IsSameLayout(Shape a, Shape b)
        {
            return a.Texture == b.Texture && a.Depth == b.Depth && a.Vertices.Length == b.Vertices.Length;
        }

        private static bool IsSameShape(Shape a, Shape b)
        {
            return a.Cutoff == b.Cutoff && MemoryMarshal.AsBytes<VertexPositionColorTexture>(a.Vertices).SequenceEqual(MemoryMarshal.AsBytes<VertexPositionColorTexture>(b.Vertices));
        }
    }
}
#endif
