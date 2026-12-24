using System.Windows;
using PadForge.Views;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>Where a watching window stands, in the desktop's
    /// pixels.</summary>
    /// <param name="Maximized">The rest is its place from before
    /// that.</param>
    internal readonly record struct WatchPlace(int Left, int Top, int Width, int Height, bool Maximized = false)
    {
        /// <summary>So much of a display's work area the first window
        /// takes at most.</summary>
        private const double Share = 0.8;

        /// <summary>The first place, in the middle of a display: as large as
        /// <see cref="Share"/> allows in the shape of the other PC's picture, so
        /// that there are no bars beside it.</summary>
        /// <param name="shape">The picture's width by its height.</param>
        /// <param name="above">What the window has over the picture, in
        /// DIPs.</param>
        /// <param name="least">The window's least size, in DIPs.</param>
        internal static WatchPlace First(FlyoutPlacement.WorkArea area, double shape, double above, Size least)
        {
            above *= area.Scale;
            double wide = Math.Min(area.Width * Share, (area.Height * Share - above) * shape);
            int width = (int)Math.Round(Math.Clamp(wide, Math.Min(least.Width * area.Scale, area.Width), area.Width));
            int height = (int)Math.Round(Math.Clamp(wide / shape + above, Math.Min(least.Height * area.Scale, area.Height), area.Height));
            return new WatchPlace(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
        }

        /// <summary>This place on a display that may be another one than it was
        /// made for: no larger than the work area, and all of it
        /// there.</summary>
        internal WatchPlace Inside(FlyoutPlacement.WorkArea area)
        {
            int width = Math.Min(Width, area.Width), height = Math.Min(Height, area.Height);
            return this with
            {
                Left = Math.Clamp(Left, area.Left, area.Right - width), Top = Math.Clamp(Top, area.Top, area.Bottom - height),
                Width = width, Height = height,
            };
        }
    }
}
