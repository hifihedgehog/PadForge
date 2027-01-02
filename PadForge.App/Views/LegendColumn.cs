using System;
using System.Collections.Generic;
using System.Windows;

namespace PadForge.Views
{
    /// <summary>
    /// Where a column of the picture's legend puts its chips. The 3D
    /// picture and the 2D one share it, so their legends stand alike.
    ///
    /// <para>A chip stands beside its control where it can. Chips never
    /// overlap: one is pushed down by the chip over it, and a column that
    /// would run past the picture's foot is pushed up from the foot.</para>
    ///
    /// <para>The column keeps clear of the buttons in the picture's
    /// corners (the view switch at the left, the colorway picker, the
    /// legend's own switch and Reset View at the right): its first chip
    /// stands a gap under them. In a picture too short for the column at
    /// its usual gap, the gap closes up, down to the least one. A picked
    /// control's bar leaves the picture about 320 tall in a window 1040
    /// tall, where eleven chips at the usual gap ran under Reset View
    /// (seen 2026-11-15). With no control picked the page gives the picture
    /// at least the height its fuller column has room in that way
    /// (<see cref="HeightFor"/>).</para>
    ///
    /// <para>A picked control's bar takes that height back, and a controller
    /// turned until its controls stand at one side has one long column. In a
    /// picture too short for the column at the least gap, the chips lose the
    /// room over and under their text, and if that is not enough, the column
    /// shows as many as fit (<see cref="Fit"/>).</para>
    /// </summary>
    internal static class LegendColumn
    {
        /// <summary>A chip's height.</summary>
        internal const double ChipHeight = 20;

        /// <summary>A chip's height with its border close around the text,
        /// which has the same 16 in it as in a chip of the usual height.</summary>
        internal const double LeastChipHeight = 18;

        /// <summary>The room between two chips, where the picture has it.</summary>
        internal const double Gap = 6;

        /// <summary>The least room between two chips, in a short picture.</summary>
        internal const double LeastGap = 2;

        /// <summary>The room a column keeps to the picture's top and foot.</summary>
        internal const double EdgeMargin = 8;

        /// <summary>Where a column's first chip may stand, under the buttons
        /// in its corner, which reach down to <paramref name="cornerBottom"/>.</summary>
        private static double Top(double cornerBottom) => Math.Max(EdgeMargin, cornerBottom + Gap);

        /// <summary>How tall a column's chips are, and which of them show:
        /// all of them where they have room under the buttons at the least
        /// gap, else as many as fit. The picked control's own come first and
        /// the others follow from the top one down. <paramref name="picked"/>
        /// tells for each chip, from the top one down, whether its control is
        /// the picked one. <paramref name="height"/> and
        /// <paramref name="cornerBottom"/> are those of
        /// <see cref="Tops"/>.</summary>
        internal static (double Chip, bool[] Shown) Fit(IReadOnlyList<bool> picked, double height, double cornerBottom)
        {
            int count = picked?.Count ?? 0;
            var shown = new bool[count];
            if (count == 0) return (ChipHeight, shown);

            // The thousandth keeps a picture of exactly the column's height
            // from missing it by a rounding.
            double room = height - EdgeMargin - Top(cornerBottom) + 0.001;
            int left = (int)Math.Clamp(Math.Floor((room + LeastGap) / (LeastChipHeight + LeastGap)), 0, count);
            foreach (bool own in new[] { true, false })
                for (int i = 0; i < count && left > 0; i++)
                {
                    if (picked[i] != own) continue;
                    shown[i] = true;
                    left--;
                }
            return (Math.Clamp((room - (count - 1) * LeastGap) / count, LeastChipHeight, ChipHeight), shown);
        }

        /// <summary>The top of each chip of a column.
        /// <paramref name="anchors"/> are the heights the column's controls
        /// are drawn at, from the top one down. <paramref name="height"/>
        /// is the picture's, or how much of it the column may take
        /// (<see cref="Foot"/>), and <paramref name="cornerBottom"/> is how
        /// far down the buttons in its corners reach, 0 for none. The chips
        /// are <paramref name="chip"/> tall, and no more of them than
        /// <see cref="Fit"/> shows.</summary>
        internal static double[] Tops(IReadOnlyList<double> anchors, double height, double cornerBottom, double chip = ChipHeight)
        {
            int count = anchors?.Count ?? 0;
            var tops = new double[count];
            if (count == 0) return tops;

            double foot = height - EdgeMargin;
            double top = Top(cornerBottom);
            // The gap at which the column ends on the foot from its top,
            // never more than the usual one.
            double gap = count > 1 ? Math.Clamp((foot - top - count * chip) / (count - 1), LeastGap, Gap) : Gap;

            // Down from the top: beside its control, or under the chip over it.
            double previousBottom = top - gap;
            for (int i = 0; i < count; i++)
            {
                tops[i] = Math.Max(anchors[i] - chip / 2, previousBottom + gap);
                previousBottom = tops[i] + chip;
            }

            // Past the foot: up from the foot.
            if (tops[count - 1] + chip > foot)
            {
                tops[count - 1] = foot - chip;
                for (int i = count - 2; i >= 0; i--)
                    tops[i] = Math.Min(tops[i], tops[i + 1] - chip - gap);
                tops[0] = Math.Max(tops[0], top);
            }
            return tops;
        }

        /// <summary>The least height in which a column of
        /// <paramref name="count"/> chips stands under the buttons in its
        /// corner, which reach down to <paramref name="cornerBottom"/>, at the
        /// least gap. Nothing for no chips.</summary>
        internal static double HeightFor(int count, double cornerBottom)
            => count == 0 ? 0
                : Top(cornerBottom) + count * ChipHeight + (count - 1) * LeastGap + EdgeMargin;

        /// <summary>How far down a column may reach: to the picture's foot,
        /// or to the top of the row of controls in the middle of the foot
        /// where the column's widest chip would come nearer to it than the
        /// usual gap. <paramref name="footRow"/> is the row's width and how
        /// far up from the foot it reaches, nothing for none.</summary>
        internal static double Foot(double width, double height, double widest, Size footRow)
            => footRow.Width > 0 && EdgeMargin + widest + Gap > (width - footRow.Width) / 2
                ? height - footRow.Height : height;

        /// <summary>Which chip stands at each of a column's places, so that
        /// no two leaders cross. <paramref name="anchors"/> are the controls'
        /// points in the order <see cref="Tops"/> was given their heights,
        /// <paramref name="ends"/> where each chip's leader meets its chip
        /// (the chip's near edge), <paramref name="tops"/> the places, and
        /// <paramref name="chip"/> how tall the chips are.
        /// The chips stand in their controls' order from the top, and two
        /// neighbors whose leaders cross trade places. Controls at one height
        /// but far apart crossed: on the Xbox picture Share's leader ran from
        /// beside the Xbox button, under A's, to the chip over A's (seen in
        /// the 6.1.0 screenshots). Returns, for each place from the top, the
        /// index of the chip there.</summary>
        internal static int[] Order(IReadOnlyList<Point> anchors, IReadOnlyList<double> ends, IReadOnlyList<double> tops, double chip = ChipHeight)
        {
            int count = anchors?.Count ?? 0;
            var order = new int[count];
            for (int i = 0; i < count; i++) order[i] = i;

            Point End(int place) => new Point(ends[order[place]], tops[place] + chip / 2);

            // A trade shortens the two leaders, so the passes end. The cap
            // holds a column whose chips differ in width, where the ends move
            // with the chips.
            for (int pass = 0; pass < count; pass++)
            {
                bool traded = false;
                for (int i = 0; i + 1 < count; i++)
                {
                    if (!Cross(anchors[order[i]], End(i), anchors[order[i + 1]], End(i + 1))) continue;
                    (order[i], order[i + 1]) = (order[i + 1], order[i]);
                    traded = true;
                }
                if (!traded) break;
            }
            return order;
        }

        /// <summary>Whether segment p1 p2 and segment q1 q2 cross at a point
        /// inside both.</summary>
        internal static bool Cross(Point p1, Point p2, Point q1, Point q2)
        {
            static double Side(Point a, Point b, Point c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            double d1 = Side(q1, q2, p1), d2 = Side(q1, q2, p2);
            double d3 = Side(p1, p2, q1), d4 = Side(p1, p2, q2);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0))
                && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }
    }
}
