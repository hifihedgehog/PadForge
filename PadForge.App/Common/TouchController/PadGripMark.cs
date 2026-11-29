using System;

namespace PadForge.Common.TouchController
{
    /// <summary>
    /// The Touch Controller's grip on a screen (#599): its size and where it
    /// sits. A pad keeps the grip's middle as shares of each arrangement's
    /// screen (TouchControllerGrip, FitPad.Grip). A pad that keeps none shows the
    /// grip at the top's middle. Arrange draws and moves the grip with these
    /// numbers, and the overlay's grip takes the same ones, so the grip is
    /// where Arrange left it.
    /// </summary>
    public static class PadGripMark
    {
        /// <summary>The grip's width and height in units of the screen's
        /// shorter side (PadPlacement.Short).</summary>
        public const double WidthUnits = 10, HeightUnits = 4;

        /// <summary>The room above the grip at its own place, in units.</summary>
        public const double TopUnits = 1;

        /// <summary>The least size in pixels, so a finger finds the grip on a
        /// small screen.</summary>
        public const double LeastWidthPixels = 48, LeastHeightPixels = 20;

        /// <summary>The grip's width and height in pixels on a screen of that
        /// size, never more than the screen.</summary>
        public static (double W, double H) Size(double width, double height)
        {
            double unit = Math.Min(width, height) / PadPlacement.Short;
            double w = Math.Max(LeastWidthPixels, WidthUnits * unit), h = Math.Max(LeastHeightPixels, HeightUnits * unit);
            return (Math.Min(w, Math.Max(0, width)), Math.Min(h, Math.Max(0, height)));
        }

        /// <summary>The grip's own place: the top's middle.</summary>
        public static PadGripPlace Default(double width, double height)
        {
            if (!(width > 0) || !(height > 0)) return new PadGripPlace(0.5, 0);
            double unit = Math.Min(width, height) / PadPlacement.Short;
            var (_, h) = Size(width, height);
            return new PadGripPlace(0.5, (TopUnits * unit + h / 2) / height);
        }

        /// <summary>Where the grip sits in the arrangement drawn: the pad's
        /// place for it in that arrangement, or its own place.</summary>
        public static PadGripPlace Of(FitPad pad, int face, double width, double height)
            => face is PadPlacement.Sideways or PadPlacement.Upright && pad?.Grip[face] is { } kept ? kept : Default(width, height);

        /// <summary>The grip's box in pixels for its middle at
        /// <paramref name="middle"/>, kept inside the screen.</summary>
        public static PadRect Rect(PadGripPlace middle, double width, double height)
        {
            var (w, h) = Size(width, height);
            double mx = double.IsFinite(middle.X) ? middle.X : 0.5, my = double.IsFinite(middle.Y) ? middle.Y : 0;
            double x = Math.Clamp(mx * width - w / 2, 0, Math.Max(0, width - w));
            double y = Math.Clamp(my * height - h / 2, 0, Math.Max(0, height - h));
            return new PadRect(x, y, w, h);
        }

        /// <summary>The middle of a grip box, as shares of the screen.</summary>
        public static PadGripPlace MiddleOf(PadRect box, double width, double height)
            => new((box.X + box.W / 2) / width, (box.Y + box.H / 2) / height);
    }
}
