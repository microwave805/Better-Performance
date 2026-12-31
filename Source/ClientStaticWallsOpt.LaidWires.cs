#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using BodyType = FarseerPhysics.BodyType;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    // [Karto] A third of what the camera sees is wiring that nobody touches, so it is only drawn anew when something about it changed.
    private sealed class LaidWires
    {
        private readonly record struct Look(Texture2D Texture, Color Color, float Depth, float Width, bool UsesItemDepth, bool IsHighlighted, bool IsShown, Submarine? Submarine, int Version);

        private sealed class Kept
        {
            public Look Look;
            public BatchSprite[]? Sprites;
        }

        private readonly Dictionary<Wire, Kept> kept = new();

        public static Wire? Find(MapEntity entity)
        {
            return entity is Item { ParentInventory: null, body: { Enabled: false } body } item
                && body.BodyType != BodyType.Static
                && ItemDrawables(item) is [Wire { IsActive: false } wire]
                && WireConnections(wire) is [not null, not null]
                && !ConnectionPanel.ShouldDebugDrawWiring
                ? wire
                : null;
        }

        // [Karto] The game leaves out wires thinner than a pixel, and from the gunner's seat that is all of them.
        public static bool IsTooThin(Wire wire, float zoom)
        {
            return wire.Width * WireSprite(wire).size.Y * zoom < 1f;
        }

        public BatchSprite[] Draw(Wire wire, SpriteBatch spriteBatch, Batch batch, Vector2 origin)
        {
            Item item = wire.Item;
            var look = new Look(WireSprite(wire).Texture, item.Color, item.SpriteDepth, wire.Width, wire.UseSpriteDepth, item.IsHighlighted, item.Visible && !item.IsHidden && !wire.Hidden, item.Submarine, WireSectionsVersion(WireSections(wire)));

            if (!kept.TryGetValue(wire, out Kept? last))
            {
                kept[wire] = last = new Kept();
            }

            if (last.Sprites == null || last.Look != look)
            {
                last.Look = look;
                last.Sprites = Record(item, spriteBatch, batch, origin);
            }

            return last.Sprites;
        }

        public static Vector2 Origin(Submarine? submarine)
        {
            return submarine == null ? Vector2.Zero : ResidentWall.Origin(submarine) + new Vector2(submarine.HiddenSubPosition.X, -submarine.HiddenSubPosition.Y);
        }

        private static BatchSprite[] Record(Item item, SpriteBatch spriteBatch, Batch batch, Vector2 origin)
        {
            int start = batch.Count;
            item.Draw(spriteBatch, editing: false);
            var sprites = new BatchSprite[batch.Count - start];

            for (int i = 0; i < sprites.Length; i++)
            {
                batch.Read(start + i, out sprites[i]);
                sprites[i].Move(-origin.X, -origin.Y);
            }

            batch.TakeBack(start);
            return sprites;
        }
    }
}
#endif
