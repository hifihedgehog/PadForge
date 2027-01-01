using System;

namespace PadForge.Models2D
{
    /// <summary>Where a canted trackpad lies in its picture: its middle, its
    /// width and height along its own edges, and the angle it is turned
    /// clockwise, in degrees. Everything else is in the picture's pixels.
    ///
    /// <para>A trackpad reports a finger along its own edges, 0 to 1 from its
    /// left and from its top. On an upright pad those are the edges of the
    /// layout entry's box, so its entry carries no frame. The pads of the 2026
    /// Steam Controller are turned by ten degrees: read against the box, a
    /// swipe along an edge ran off at an angle and a finger in a corner
    /// showed up beside the pad.</para></summary>
    public sealed record PadFrame(double CenterX, double CenterY, double Width, double Height, double Angle)
    {
        /// <summary>The point of the picture a reading stands for.</summary>
        public (double X, double Y) At(double u, double v)
        {
            double across = (u - 0.5) * Width, down = (v - 0.5) * Height;
            var (sin, cos) = Math.SinCos(Angle * Math.PI / 180);
            return (CenterX + across * cos - down * sin, CenterY + across * sin + down * cos);
        }
    }
}
