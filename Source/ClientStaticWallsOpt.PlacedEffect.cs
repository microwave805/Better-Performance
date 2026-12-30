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
            Parameters["MatrixTransform"].SetValue(place * projection);
        }
    }
}
#endif
