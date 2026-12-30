#if CLIENT
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    private sealed class PlacedEffect : SpriteEffect
    {
        private Matrix place;

        public PlacedEffect(GraphicsDevice device) : base(device)
        {
        }

        public void Place(Matrix toView)
        {
            place = toView;
        }

        protected override void OnApply()
        {
            Viewport viewport = GraphicsDevice.Viewport;
            Matrix.CreateOrthographicOffCenter(0f, viewport.Width, viewport.Height, 0f, 0f, -1f, out Matrix projection);

            // [Karto] On OpenGL the engine shifts its own sprites like this, so anything else ends up beside them.
            if (ClientDx11StateOpt.SbNeedsHalfPixelOffset(null))
            {
                projection.M41 -= 0.5f * projection.M11;
                projection.M42 -= 0.5f * projection.M22;
            }

            Parameters["MatrixTransform"].SetValue(place * projection);
        }
    }
}
#endif
