#if CLIENT
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    private readonly record struct Bounds(float Left, float Top, float Right, float Bottom)
    {
        public static readonly Bounds Everywhere = new(float.NegativeInfinity, float.NegativeInfinity, float.PositiveInfinity, float.PositiveInfinity);

        public bool IsSomewhere => Left <= Right && Top <= Bottom;

        public static Bounds Of(in BatchSprite sprite)
        {
            return Of(sprite.TopLeft.Position, sprite.TopRight.Position, sprite.BottomLeft.Position, sprite.BottomRight.Position);
        }

        public static Bounds Of(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            return new Bounds(
                MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X)),
                MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y)),
                MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X)),
                MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y)));
        }

        public static Bounds Of(VertexPositionColorTexture[] corners)
        {
            var all = new Bounds(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);

            foreach (VertexPositionColorTexture corner in corners)
            {
                all = all.With(new Bounds(corner.Position.X, corner.Position.Y, corner.Position.X, corner.Position.Y));
            }

            return all;
        }

        public Bounds Grow(float by)
        {
            return new Bounds(Left - by, Top - by, Right + by, Bottom + by);
        }

        public Bounds Move(Vector2 by)
        {
            return new Bounds(Left + by.X, Top + by.Y, Right + by.X, Bottom + by.Y);
        }

        public Bounds With(in Bounds other)
        {
            return new Bounds(MathF.Min(Left, other.Left), MathF.Min(Top, other.Top), MathF.Max(Right, other.Right), MathF.Max(Bottom, other.Bottom));
        }

        public bool Touches(in Bounds other)
        {
            return Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;
        }

        public bool Contains(in Bounds other)
        {
            return other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom;
        }
    }

    // [Karto] Back to front, with sprites of one texture pulled together where nothing between them can touch. Same idea as in ClientSpriteBatcherOpt, but this order outlives the frame.
    private sealed class SpriteOrder
    {
        private struct Group
        {
            public int Texture;
            public int First;
            public int Last;
            public int Previous;
        }

        private const int Columns = 128;
        private const int Rows = 64;
        private const int DigitBits = 11;
        private const int Digits = 1 << DigitBits;
        private const int TextureBits = 20;
        private const int KeyBits = 32 + TextureBits + 1;

        private readonly int[] highest = new int[Columns * Rows];
        private readonly Dictionary<Texture2D, int> textures = new();
        private readonly List<int> latest = new();
        private Group[] groups = Array.Empty<Group>();
        private readonly int[] amounts = new int[Digits];
        private (ulong Key, int Index)[] keys = Array.Empty<(ulong, int)>();
        private (ulong Key, int Index)[] spare = Array.Empty<(ulong, int)>();
        private int[] next = Array.Empty<int>();
        private int[] order = Array.Empty<int>();

        public ReadOnlySpan<int> Build(ReadOnlySpan<BatchSprite> sprites, ReadOnlySpan<Bounds> room, Rectangle view)
        {
            int count = sprites.Length;
            MakeRoom(count);
            Array.Clear(highest);
            textures.Clear();
            latest.Clear();

            for (int i = 0; i < count; i++)
            {
                keys[i] = (KeyOf(sprites[i]), i);
            }

            SortByDepth(count);

            float left = view.X;
            float top = -view.Y;
            float across = Columns / (float)Math.Max(view.Width, 1);
            float down = Rows / (float)Math.Max(view.Height, 1);
            int made = 0;
            int fixedPoint = 0;
            Texture2D? lastTexture = null;
            int texture = 0;

            for (int k = 0; k < count; k++)
            {
                int i = keys[k].Index;
                next[i] = -1;

                // [Karto] Tinted hair and faces can build on the settings of the one before, so they keep their place among all the others.
                if (sprites[i].Effect.Effect != null)
                {
                    fixedPoint = ++made;
                    groups[made] = new Group { Texture = -1, First = i, Last = i };
                    continue;
                }

                if (sprites[i].Texture != lastTexture)
                {
                    lastTexture = sprites[i].Texture;
                    texture = IdOf(lastTexture!);
                }

                // [Karto] Broken physics can leave a sprite at NaN. Nobody sees it, but it still needs a place in the order.
                Bounds area = room[i].IsSomewhere ? room[i] : Bounds.Everywhere;
                int x0 = Cell((area.Left - left) * across, Columns);
                int x1 = Cell((area.Right - left) * across, Columns);
                int y0 = Cell((area.Top - top) * down, Rows);
                int y1 = Cell((area.Bottom - top) * down, Rows);
                int below = fixedPoint;

                for (int y = y0; y <= y1; y++)
                {
                    foreach (int group in highest.AsSpan(y * Columns + x0, x1 - x0 + 1))
                    {
                        below = Math.Max(below, group);
                    }
                }

                int earliest = below > 0 && groups[below].Texture == texture ? below : below + 1;
                int home = latest[texture];

                if (home < earliest)
                {
                    groups[++made] = new Group { Texture = texture, First = i, Last = i, Previous = home };
                    latest[texture] = home = made;
                }
                else
                {
                    while (groups[home].Previous >= earliest)
                    {
                        home = groups[home].Previous;
                    }

                    next[groups[home].Last] = i;
                    groups[home].Last = i;
                }

                for (int y = y0; y <= y1; y++)
                {
                    highest.AsSpan(y * Columns + x0, x1 - x0 + 1).Fill(home);
                }
            }

            int placed = 0;

            for (int group = 1; group <= made; group++)
            {
                for (int i = groups[group].First; i >= 0; i = next[i])
                {
                    order[placed++] = i;
                }
            }

            return order.AsSpan(0, count);
        }

        // [Karto] Digit by digit, because sprites of the same depth have to stay in the order they were drawn.
        private void SortByDepth(int count)
        {
            for (int shift = 0; shift < KeyBits; shift += DigitBits)
            {
                Array.Clear(amounts);

                for (int i = 0; i < count; i++)
                {
                    amounts[(int)(keys[i].Key >> shift) & (Digits - 1)]++;
                }

                int start = 0;

                for (int digit = 0; digit < Digits; digit++)
                {
                    (amounts[digit], start) = (start, start + amounts[digit]);
                }

                for (int i = 0; i < count; i++)
                {
                    spare[amounts[(int)(keys[i].Key >> shift) & (Digits - 1)]++] = keys[i];
                }

                (keys, spare) = (spare, keys);
            }
        }

        // [Karto] Many things share one depth. ClientSpriteBatcherOpt then goes by texture, and anything else would put other parts on top.
        private static ulong KeyOf(in BatchSprite sprite)
        {
            uint bits = BitConverter.SingleToUInt32Bits(sprite.SortKey + 0f);
            uint depth = (bits & 0x80000000) != 0 ? ~bits : bits | 0x80000000;
            uint texture = (uint)sprite.Texture!.SortingKey & ((1 << TextureBits) - 1);
            uint tinted = sprite.Effect.Effect != null ? 1u : 0u;
            return (ulong)depth << (TextureBits + 1) | texture << 1 | tinted;
        }

        private static int Cell(float at, int cells)
        {
            return (int)Math.Clamp(at, 0f, cells - 1);
        }

        private int IdOf(Texture2D texture)
        {
            ref int id = ref CollectionsMarshal.GetValueRefOrAddDefault(textures, texture, out bool known);

            if (!known)
            {
                id = latest.Count;
                latest.Add(0);
            }

            return id;
        }

        private void MakeRoom(int count)
        {
            if (order.Length >= count)
            {
                return;
            }

            int size = Math.Max(count, order.Length * 2);
            keys = new (ulong, int)[size];
            spare = new (ulong, int)[size];
            next = new int[size];
            order = new int[size];
            groups = new Group[size + 1];
        }
    }
}
#endif
