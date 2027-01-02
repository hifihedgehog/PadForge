using System;
using System.Linq;
using System.Numerics;

namespace PadForge.Common.Shells
{
    /// <summary>The caps of the Xbox Series' face buttons below their letters.
    /// Each letter is a piece of its button's mesh in front of a cap that is
    /// whole, and the family's picture and its fine shading hold the letter's
    /// shadow on that cap. Where a shell leaves a letter out
    /// (<see cref="ShellRegions.LeavesOut"/>), the model shows the cap alone,
    /// and the cap is even.</summary>
    internal static class ShellCaps
    {
        internal const string Family = "XboxSeries";

        /// <summary>How many triangles of a face button's mesh are its cap.
        /// The ones after them are its letter.</summary>
        internal const int Triangles = 576;

        /// <summary>A cap's color in the family's picture, and the fine
        /// shading of plain plastic.</summary>
        internal const uint Color = 0x2C2C2C;
        internal const byte Shade = 128;

        /// <summary>How far a cap's face reaches from its middle in the
        /// atlas, which is 1 wide and high.</summary>
        internal const float Radius = 42 / 2048f;

        /// <summary>The middle of each cap's face, of A, B, X and Y: on the
        /// model as one looks straight at its front, and in the atlas. Both
        /// run from 0 to 1.</summary>
        private static readonly (Vector2 Model, Vector2 Atlas)[] s_middles =
        {
            (new(0.75346f, 0.36674f), new(0.03796f, 0.65402f)),
            (new(0.82181f, 0.26429f), new(0.95903f, 0.78236f)),
            (new(0.68665f, 0.26414f), new(0.97058f, 0.64406f)),
            (new(0.75366f, 0.16224f), new(0.19773f, 0.67244f)),
        };

        /// <summary>How far one goes in the atlas for a way on the
        /// model.</summary>
        private static readonly Vector2 s_scale = new(0.6296f, 0.4068f);

        /// <summary>The middles in the atlas of the caps without a letter, or
        /// none.</summary>
        internal static Vector2[] BlankIn(ShellDefinition shell)
            => shell.Family != Family || shell.LeftOut.Count == 0 ? Array.Empty<Vector2>()
                : s_middles.Where((_, i) => ShellRegions.LeavesOut(shell, ShellRegions.IndexOfLetterA + i)).Select(m => m.Atlas).ToArray();

        /// <summary>The place in the atlas of the cap below a letter, for a
        /// place on the model.</summary>
        internal static Vector2 Below(int letter, Vector2 place)
        {
            var (model, atlas) = s_middles[letter - ShellRegions.IndexOfLetterA];
            return atlas + (place - model) * s_scale;
        }
    }
}
