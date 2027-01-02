using System;
using System.Linq;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Where a column of the picture's legend puts its chips
    /// (<see cref="LegendColumn"/>). A chip stands beside its control, chips
    /// never overlap, and the column keeps clear of the buttons in the
    /// picture's corners. A picked control's bar leaves the picture about
    /// 320 tall in a window 1040 tall, and eleven chips at the usual gap
    /// ran under Reset View there (seen 2026-11-15): the gap closes up
    /// first.
    /// </summary>
    public class LegendColumnTests
    {
        private const double Chip = LegendColumn.ChipHeight, Gap = LegendColumn.Gap, Edge = LegendColumn.EdgeMargin;

        /// <summary>The layout before the column knew of the corners: down
        /// from the edge's margin at the usual gap, then up from the foot.</summary>
        private static double[] Before(double[] anchors, double height)
        {
            var y = new double[anchors.Length];
            double previousBottom = Edge - Gap;
            for (int i = 0; i < y.Length; i++)
            {
                y[i] = Math.Max(anchors[i] - Chip / 2, previousBottom + Gap);
                previousBottom = y[i] + Chip;
            }
            if (y[^1] + Chip > height - Edge)
            {
                y[^1] = height - Edge - Chip;
                for (int i = y.Length - 2; i >= 0; i--) y[i] = Math.Min(y[i], y[i + 1] - Chip - Gap);
                y[0] = Math.Max(y[0], Edge);
            }
            return y;
        }

        private static void AssertClose(double[] expected, double[] actual)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], 6);
        }

        [Fact]
        public void TheNumbersAreTheLegendsOwn()
        {
            Assert.Equal((20.0, 18.0, 6.0, 2.0, 8.0), (LegendColumn.ChipHeight, LegendColumn.LeastChipHeight, LegendColumn.Gap, LegendColumn.LeastGap, LegendColumn.EdgeMargin));
            Assert.Empty(LegendColumn.Tops(Array.Empty<double>(), 400, 44));
            Assert.Empty(LegendColumn.Tops(null, 400, 44));
        }

        /// <summary>In a tall picture a chip stands beside its control, a
        /// chip is pushed down by the one over it, and a column that would
        /// run past the foot is pushed up from the foot.</summary>
        [Fact]
        public void InATallPictureAChipStandsBesideItsControl()
        {
            AssertClose(new[] { 90.0, 190, 290 }, LegendColumn.Tops(new[] { 100.0, 200, 300 }, 600, 44));
            AssertClose(new[] { 90.0, 116, 142 }, LegendColumn.Tops(new[] { 100.0, 105, 110 }, 600, 44));
            AssertClose(new[] { 520.0, 546, 572 }, LegendColumn.Tops(new[] { 570.0, 580, 590 }, 600, 44));
            // One chip, low and high.
            AssertClose(new[] { 572.0 }, LegendColumn.Tops(new[] { 599.0 }, 600, 44));
            AssertClose(new[] { 290.0 }, LegendColumn.Tops(new[] { 300.0 }, 600, 44));

            // With no control up in a corner's band, the column stands
            // where it stood before it knew of the corners.
            foreach (var anchors in new[]
                     {
                         new[] { 60.0, 61, 62, 300, 301, 580, 590 },
                         new[] { 200.0, 210, 220, 230, 240, 250, 260, 270, 280, 290, 300 },
                         new[] { 70.0, 500 },
                     })
                AssertClose(Before(anchors, 600), LegendColumn.Tops(anchors, 600, 44));
        }

        /// <summary>A control drawn up in a corner's band has its chip a
        /// gap under the buttons. With no buttons the chip stands at the
        /// edge's margin.</summary>
        [Fact]
        public void AColumnKeepsClearOfTheCornersButtons()
        {
            AssertClose(new[] { 50.0, 76 }, LegendColumn.Tops(new[] { 20.0, 30 }, 600, 44));
            AssertClose(new[] { 50.0 }, LegendColumn.Tops(new[] { 5.0 }, 600, 44));
            AssertClose(new[] { 10.0, 36 }, LegendColumn.Tops(new[] { 20.0, 30 }, 600, 0));
            AssertClose(new[] { 8.0, 34 }, LegendColumn.Tops(new[] { 5.0, 6 }, 600, 0));
            // Buttons that end inside the edge's margin change nothing.
            AssertClose(new[] { 8.0, 34 }, LegendColumn.Tops(new[] { 5.0, 6 }, 600, 1));
        }

        /// <summary>The window the defect was seen in: 1040 tall, a
        /// control picked, the picture 322 tall, eleven chips at the
        /// right. The gap closes up and the column stands between the
        /// buttons and the foot. At the usual gap it started 34 down,
        /// under buttons that end 44 down.</summary>
        [Fact]
        public void InAShortPictureTheGapClosesUp_BeforeAChipGoesUnderAButton()
        {
            var anchors = Enumerable.Range(0, 11).Select(i => 120.0 + i * 8).ToArray();
            var tops = LegendColumn.Tops(anchors, 322, 44);
            Assert.Equal(50, tops[0], 6);
            Assert.Equal(294, tops[10], 6);
            for (int i = 1; i < tops.Length; i++) Assert.Equal(24.4, tops[i] - tops[i - 1], 6);
            // Before: the first chip 34 down.
            Assert.Equal(34, Before(anchors, 322)[0], 6);
            Assert.Equal(34, LegendColumn.Tops(anchors, 322, 0)[0], 6);

            // Ten chips have room under the buttons at the usual gap.
            var ten = LegendColumn.Tops(anchors.Take(10).ToArray(), 322, 44);
            Assert.Equal(60, ten[0], 6);
            Assert.Equal(294, ten[9], 6);
            for (int i = 1; i < ten.Length; i++) Assert.Equal(26, ten[i] - ten[i - 1], 6);

            // The gap never closes past the least one while the column
            // stands under the buttons: 11 chips need 240 there.
            var tight = LegendColumn.Tops(anchors, 298, 44);
            Assert.Equal(50, tight[0], 6);
            Assert.Equal(22, tight[1] - tight[0], 6);
            Assert.Equal(270, tight[10], 6);
        }

        /// <summary>A picture too short for the column under the buttons,
        /// even at the least gap: the chips get lower, down to the height
        /// their text needs, and then the column shows as many as fit, the
        /// picked control's own first. No chip covers another one or stands
        /// behind a button.</summary>
        [Fact]
        public void InAPictureTooShortEvenForThat_TheChipsGetLower_AndThenFewer()
        {
            var anchors = Enumerable.Range(0, 11).Select(i => 120.0 + i * 8).ToArray();
            (double Chip, int[] Shown) Fit(double height, params int[] picked)
            {
                var (chip, shown) = LegendColumn.Fit(Enumerable.Range(0, 11).Select(i => picked.Contains(i)).ToArray(), height, 44);
                var at = Enumerable.Range(0, 11).Where(i => shown[i]).ToArray();
                var tops = LegendColumn.Tops(at.Select(i => anchors[i]).ToArray(), height, 44, chip);
                Assert.True(tops[0] >= 50 - 0.01 && tops[^1] + chip <= height - Edge + 0.01, $"{tops[0]} to {tops[^1] + chip} in {height}");
                for (int i = 1; i < tops.Length; i++) Assert.True(tops[i] - tops[i - 1] - chip >= LegendColumn.LeastGap - 0.01);
                return (chip, at);
            }
            int[] all = Enumerable.Range(0, 11).ToArray();

            // The height the page gives the picture is the one the usual chips need.
            Assert.Equal(298, LegendColumn.HeightFor(11, 44));
            Assert.Equal((20.0, 11), (Fit(298).Chip, Fit(298).Shown.Length));
            Assert.Equal(19, Fit(287).Chip, 3);
            Assert.Equal(all, Fit(287).Shown);
            Assert.Equal(18, Fit(276).Chip, 3);
            Assert.Equal(all, Fit(276).Shown);

            // One has no room left. The column fills from the top, and the
            // picked control's own chips come before the others.
            Assert.Equal(all[..10], Fit(275).Shown);
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, Fit(200).Shown);
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 10 }, Fit(200, 10).Shown);
            Assert.Equal(new[] { 0, 1, 2, 7, 8, 9, 10 }, Fit(200, 7, 8, 9, 10).Shown);
            Assert.Equal(all[..7], Fit(200, all).Shown);

            Assert.Empty(LegendColumn.Fit(null, 200, 44).Shown);
            Assert.Equal(new[] { false }, LegendColumn.Fit(new[] { true }, 60, 44).Shown);
        }

        /// <summary>A column ends over the row of controls in the middle of
        /// the foot when its widest chip would come nearer to the row than
        /// the usual gap. A column that stands beside the row takes the whole
        /// height, and so does every column of a picture with no row.</summary>
        [Fact]
        public void AColumnEndsOverTheRowItWouldTouch()
        {
            var row = new System.Windows.Size(446, 32);
            // The row lies from 158 to 604 in a picture 762 wide, and a chip
            // starts 8 in: one of 144 ends 6 before the row.
            Assert.Equal(600, LegendColumn.Foot(762, 600, 144, row));
            Assert.Equal(568, LegendColumn.Foot(762, 600, 144.5, row));
            Assert.Equal(568, LegendColumn.Foot(562, 600, 60, row));
            Assert.Equal(600, LegendColumn.Foot(562, 600, 300, default));
            // The last chip then ends as far over the row as it does over the foot.
            Assert.Equal(568 - Edge - Chip, LegendColumn.Tops(new[] { 590.0 }, LegendColumn.Foot(562, 600, 60, row), 44)[0], 6);
        }

        /// <summary>No two leaders of a column cross. The Xbox picture's
        /// right column, measured in the 6.1.0 screenshot pad-mapping-annotations
        /// (pixels at 150 percent, so a unit is 1.5): X, Start, Share and A
        /// from the top, in their controls' order. Share's control is beside
        /// the Xbox button and A's far to the right, 11 units lower, so
        /// Share's leader ran under A's control and crossed A's leader just
        /// right of it. A takes the place over Share's and nothing crosses.</summary>
        [Fact]
        public void NoTwoLeadersOfAColumnCross()
        {
            static System.Windows.Point At(double x, double y) => new System.Windows.Point(x / 1.5, y / 1.5);
            var anchors = new[] { At(1750, 948), At(1584, 950), At(1478, 1004), At(1840, 1020) };
            var ends = new[] { 2462 / 1.5, 2437 / 1.5, 2428 / 1.5, 2462 / 1.5 };
            var tops = new[] { 980.0, 1020, 1059, 1098 }.Select(mid => mid / 1.5 - Chip / 2).ToArray();
            System.Windows.Point End(int chip, int place) => new System.Windows.Point(ends[chip], tops[place] + Chip / 2);

            // As drawn: Share's leader and A's cross.
            Assert.True(LegendColumn.Cross(anchors[2], End(2, 2), anchors[3], End(3, 3)));

            var order = LegendColumn.Order(anchors, ends, tops);
            Assert.Equal(new[] { 0, 1, 3, 2 }, order);
            for (int i = 0; i < order.Length; i++)
                for (int j = i + 1; j < order.Length; j++)
                    Assert.False(LegendColumn.Cross(anchors[order[i]], End(order[i], i), anchors[order[j]], End(order[j], j)), $"places {i} and {j} cross");

            // A column whose leaders do not cross keeps its order, and leaders
            // that only meet at a shared end do not count as crossing.
            Assert.Equal(new[] { 0, 1, 2 }, LegendColumn.Order(new[] { At(100, 100), At(100, 200), At(100, 300) }, new[] { 400.0, 400, 400 }, new[] { 50.0, 120, 190 }));
            Assert.False(LegendColumn.Cross(At(0, 0), At(30, 30), At(30, 30), At(60, 0)));
            Assert.Empty(LegendColumn.Order(Array.Empty<System.Windows.Point>(), Array.Empty<double>(), Array.Empty<double>()));

            // Both pictures place their chips in that order.
            foreach (string view in new[] { "ControllerModelView.Annotations.cs", "ControllerModel2DView.Annotations.cs" })
                Assert.Contains("int[] order = LegendColumn.Order(anchors, ends, y, chipHeight);", ExtrasPageTests.RepoText("PadForge.App", "Views", view));
        }
    }
}
