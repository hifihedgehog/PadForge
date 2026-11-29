using System;
using System.Collections.Generic;

namespace PadForge.Common.TouchController
{
    /// <summary>A control's box, in units on a pad's board, as shares of a
    /// screen, or in a screen's pixels, by where it is used.</summary>
    public readonly record struct PadRect(double X, double Y, double W, double H)
    {
        public double Right => X + W;
        public double Bottom => Y + H;
    }

    /// <summary>The grip's middle in one arrangement, as shares of that
    /// arrangement's screen.</summary>
    public readonly record struct PadGripPlace(double X, double Y);

    /// <summary>One control of a pad as placement works on it: its kind,
    /// slot code, label and choices, and its place in each arrangement,
    /// sideways at index 0 and upright at 1, as shares of that arrangement's
    /// screen (null where it has none).</summary>
    public sealed class FitControl
    {
        public string Kind = TouchControllerControlKinds.Button;
        public int Code;
        public string Label = "";

        /// <summary>The control as the store keeps it, for its kind's
        /// choice (shape, mode, style). Written back as it came.</summary>
        public TouchControllerControl Choices = new();

        public readonly PadRect?[] At = new PadRect?[2];

        public FitControl Clone()
        {
            var copy = new FitControl { Kind = Kind, Code = Code, Label = Label, Choices = Choices.Clone() };
            copy.At[0] = At[0];
            copy.At[1] = At[1];
            return copy;
        }
    }

    /// <summary>A pad as placement works on it (<see cref="PadPlacement.Read"/>):
    /// the shape of the screen of each arrangement, sideways at index 0 and
    /// upright at 1, 0 where the pad has none, its controls and the grip's
    /// place in each.</summary>
    public sealed class FitPad
    {
        public string Id;
        public string Name = "";
        public readonly double[] Faces = new double[2];
        public List<FitControl> Controls = new();
        public readonly PadGripPlace?[] Grip = new PadGripPlace?[2];

        public FitPad Clone()
        {
            var copy = new FitPad { Id = Id, Name = Name };
            copy.Faces[0] = Faces[0];
            copy.Faces[1] = Faces[1];
            copy.Grip[0] = Grip[0];
            copy.Grip[1] = Grip[1];
            foreach (var w in Controls) copy.Controls.Add(w.Clone());
            return copy;
        }
    }

    /// <summary>Where a pad's controls go on a screen (PadPlacement.Place),
    /// in the screen's pixels.</summary>
    public sealed class PadPlacementResult
    {
        /// <summary>The arrangement drawn: 0 sideways, 1 upright.</summary>
        public int Face;

        /// <summary>Whether the arrangement drawn was made for a screen held
        /// this way.</summary>
        public bool Own = true;

        /// <summary>The pixels one unit is drawn at.</summary>
        public double Scale;

        /// <summary>The pixels one unit is drawn at when nothing had to
        /// shrink.</summary>
        public double Natural;

        /// <summary>Each control's box in the screen's pixels, in the pad's
        /// order.</summary>
        public PadRect[] Rects = Array.Empty<PadRect>();

        /// <summary>Each control's cluster: controls with the same number
        /// sit together and keep their shape. The Touch Controller draws one
        /// window per cluster.</summary>
        public int[] Clusters = Array.Empty<int>();
    }

    /// <summary>
    /// Where each control of a Touch Controller pad goes on a screen of any
    /// shape (#599), for the overlay, Arrange and the page's pictures of
    /// each pad. TouchControllerPlacementTests holds each rule below on the
    /// starters and on pads made from a seed, on screens from 800 by 480 to
    /// 3840 by 2160 held both ways.
    ///
    /// <para>Sizes: a control is kept in units of the screen's shorter side,
    /// which is 100 units, so a stick and a D-pad stay square and a button
    /// keeps its shape on any screen. Eden's touch overlay sizes its controls
    /// against the shorter side the same way (InputOverlay.kt, the scale
    /// from the screen's smaller dimension).</para>
    ///
    /// <para>Groups: controls no farther apart than <see cref="Near"/> units
    /// are a cluster, which moves as one. A cluster on the left keeps its
    /// distance from the left edge, one on the right from the right edge,
    /// one within <see cref="Middle"/> of the middle stays at the middle, and
    /// each keeps its distance from the bottom. A wider screen moves the two
    /// sides apart toward their edges, as RetroArch moves an overlay's
    /// controls left of its middle to the left and those right of it to the
    /// right, toward the screen's edges, when the screen is wider than the
    /// overlay (input_driver.c, the layout's auto X separation), and as the
    /// Touch Adaptation Kit keeps its left and right wheels under the
    /// thumbs.</para>
    ///
    /// <para>A screen too small: where clusters would come closer than
    /// <see cref="GapLeast"/> units, or one would leave the screen, the whole
    /// pad is drawn smaller, at the largest size that fits, and only
    /// then.</para>
    ///
    /// <para>Arrangements: a pad keeps one for a screen held sideways, one
    /// for a screen held upright, or both, and a screen uses its own when
    /// the pad has it and the other when not. The first edit on a screen
    /// held the other way makes that screen's own (<see cref="Adopt"/>), and
    /// Auto-fit gives it up to be fitted from the other again
    /// (<see cref="AutoFit"/>).</para>
    /// </summary>
    public static class PadPlacement
    {
        /// <summary>A screen's shorter side, in the units sizes are kept in.</summary>
        public const double Short = 100;
        /// <summary>Controls no farther apart than this sit together.</summary>
        public const double Near = 5;
        /// <summary>The least room kept between two clusters.</summary>
        public const double GapLeast = 2;
        /// <summary>A cluster this near the middle, as a share of the
        /// board's width, is at the middle.</summary>
        public const double Middle = 0.05;
        /// <summary>A button this near square is a round one.</summary>
        public const double NearSquareShare = 0.12;
        /// <summary>The editor's grid, in units.</summary>
        public const double Grid = 2;
        /// <summary>The smallest a control's side can be made, in units.</summary>
        public const double Smallest = 6;
        /// <summary>The narrowest and the widest screen an arrangement is
        /// kept for, as width over height: every single display made, from
        /// 32:9 (3.56) to the same held upright (0.28), with room.</summary>
        public const double AspectLeast = 0.2, AspectMost = 5;
        /// <summary>The screen a pad with no shape of its own is read as made
        /// on: 16:9 held sideways, the starters' sideways screen.</summary>
        public const double FallbackAspect = 16.0 / 9;

        public const int Sideways = 0, Upright = 1;

        /// <summary>A new control's width and height, in units, by kind.</summary>
        public static (double W, double H) SizeOf(string kind) => kind switch
        {
            TouchControllerControlKinds.Button => (16, 16),
            TouchControllerControlKinds.Stick => (34, 34),
            TouchControllerControlKinds.Dpad => (34, 34),
            TouchControllerControlKinds.Slider => (14, 40),
            TouchControllerControlKinds.Touch => (64, 36),
            _ => (16, 16),
        };

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;

        private static double Num(double v) => double.IsFinite(v) ? v : 0;

        private static bool IsAspect(double a) => a >= AspectLeast && a <= AspectMost;

        /// <summary>The board of a screen of that shape, in units.</summary>
        public static (double W, double H) Board(double aspect)
            => aspect >= 1 ? (Short * aspect, Short) : (Short, Short / aspect);

        /// <summary>Sideways or upright: the way a screen of that shape is held.</summary>
        public static int Held(double width, double height) => width >= height ? Sideways : Upright;

        /// <summary>A stick and a D-pad are as wide as they are tall.</summary>
        public static bool IsSquare(string kind) => kind is TouchControllerControlKinds.Stick or TouchControllerControlKinds.Dpad;

        public static bool NearSquare(double w, double h)
        {
            double big = Math.Max(w, h);
            return big > 0 && Math.Abs(w - h) <= NearSquareShare * big;
        }

        private static PadRect Box(double x, double y, double w, double h) => new(Num(x), Num(y), Num(w), Num(h));

        /// <summary>A pad as the store keeps it, made into the pad placement
        /// works on. The first arrangement goes where its screen's shape puts
        /// it, sideways or upright, and the second goes on the other side
        /// when its screen is held the other way. A control the second
        /// arrangement lacks is given a place at that board's middle at the
        /// same size. A pad without a screen's shape inside the range reads
        /// as made on <see cref="FallbackAspect"/> (the store never keeps
        /// one).</summary>
        public static FitPad Read(TouchControllerPad stored)
        {
            var list = stored?.Controls ?? new List<TouchControllerControl>();
            bool known = IsAspect(stored?.Aspect ?? 0);
            double aspect = known ? stored.Aspect : FallbackAspect;
            int one = aspect >= 1 ? Sideways : Upright;
            bool two = known && IsAspect(stored.Aspect2) && (stored.Aspect2 >= 1 ? Sideways : Upright) != one;
            var pad = new FitPad { Id = stored?.Id, Name = stored?.Name ?? "" };
            pad.Faces[one] = aspect;
            if (two) pad.Faces[1 - one] = stored.Aspect2;
            foreach (var wd in list)
            {
                var made = new FitControl { Kind = wd.Kind, Code = wd.Code, Label = wd.Label ?? "", Choices = wd.Clone() };
                var first = Box(wd.X, wd.Y, wd.W, wd.H);
                made.At[one] = first;
                if (two)
                {
                    made.At[1 - one] = wd.HasSecond && wd.W2 > 0 && wd.H2 > 0
                        ? Box(wd.X2, wd.Y2, wd.W2, wd.H2)
                        : MiddleOf(pad.Faces[1 - one], first, aspect);
                }
                pad.Controls.Add(made);
            }
            // The Touch Controller's grip, by its middle in each arrangement.
            var g = stored?.Grip;
            if (g != null)
            {
                if (g.HasFirst) pad.Grip[one] = new PadGripPlace(Num(g.X), Num(g.Y));
                if (two && g.HasSecond) pad.Grip[1 - one] = new PadGripPlace(Num(g.X2), Num(g.Y2));
            }
            return pad;
        }

        /// <summary>The pad as the store keeps it: the sideways arrangement
        /// first when it has one, and the upright one second.</summary>
        public static TouchControllerPad Write(FitPad pad)
        {
            int one = pad.Faces[Sideways] != 0 ? Sideways : Upright;
            bool two = pad.Faces[Sideways] != 0 && pad.Faces[Upright] != 0;
            var output = new TouchControllerPad { Id = pad.Id, Name = pad.Name ?? "", Aspect = pad.Faces[one] };
            if (two) output.Aspect2 = pad.Faces[Upright];
            foreach (var wd in pad.Controls)
            {
                var a = wd.At[one] ?? default;
                var w = wd.Choices?.Clone() ?? new TouchControllerControl();
                w.Kind = wd.Kind;
                w.X = a.X; w.Y = a.Y; w.W = a.W; w.H = a.H;
                w.Code = wd.Code;
                w.Label = wd.Label ?? "";
                w.HasSecond = two;
                if (two)
                {
                    var u = wd.At[Upright] ?? default;
                    w.X2 = u.X; w.Y2 = u.Y; w.W2 = u.W; w.H2 = u.H;
                }
                else
                {
                    w.X2 = w.Y2 = w.W2 = w.H2 = 0;
                }
                output.Controls.Add(w);
            }
            var gOne = pad.Grip[one];
            var gTwo = two ? pad.Grip[Upright] : null;
            if (gOne != null || gTwo != null)
            {
                output.Grip = new TouchControllerGrip();
                if (gOne is { } p) { output.Grip.HasFirst = true; output.Grip.X = p.X; output.Grip.Y = p.Y; }
                if (gTwo is { } q) { output.Grip.HasSecond = true; output.Grip.X2 = q.X; output.Grip.Y2 = q.Y; }
            }
            return output;
        }

        /// <summary>A place at the middle of another board for a control of
        /// the same size.</summary>
        private static PadRect MiddleOf(double aspect, PadRect from, double fromAspect)
        {
            var a = Board(fromAspect);
            var b = Board(aspect);
            double w = Math.Min(from.W * a.W, b.W), h = Math.Min(from.H * a.H, b.H);
            return Box((b.W - w) / 2 / b.W, (b.H - h) / 2 / b.H, w / b.W, h / b.H);
        }

        /// <summary>Each control's box on one arrangement's board, in units.</summary>
        private static PadRect[] Boxes(FitPad pad, int face)
        {
            var b = Board(pad.Faces[face]);
            var result = new PadRect[pad.Controls.Count];
            for (int i = 0; i < result.Length; i++)
            {
                var wd = pad.Controls[i];
                var at = wd.At[face] ?? default;
                double w = Clamp(at.W, 0, 1) * b.W, h = Clamp(at.H, 0, 1) * b.H;
                double x = Clamp(at.X, 0, 1) * b.W, y = Clamp(at.Y, 0, 1) * b.H;
                if (IsSquare(wd.Kind))
                {
                    double side = Math.Min(w, h);
                    x += (w - side) / 2;
                    y += (h - side) / 2;
                    w = h = side;
                }
                result[i] = new PadRect(Clamp(x, 0, b.W - w), Clamp(y, 0, b.H - h), w, h);
            }
            return result;
        }

        /// <summary>The room between two boxes along one axis. Below zero
        /// they overlap.</summary>
        public static double Apart(double aFrom, double aSize, double bFrom, double bSize)
            => Math.Max(aFrom, bFrom) - Math.Min(aFrom + aSize, bFrom + bSize);

        /// <summary>Which cluster each control is in: controls no farther
        /// apart than <see cref="Near"/>, along and down, sit together, and
        /// so do the ones they sit with.</summary>
        private static int[] Clusters(PadRect[] units)
        {
            var of = new int[units.Length];
            for (int i = 0; i < of.Length; i++) of[i] = i;
            int Root(int i)
            {
                while (of[i] != i) { of[i] = of[of[i]]; i = of[i]; }
                return i;
            }
            for (int i = 0; i < units.Length; i++)
                for (int j = i + 1; j < units.Length; j++)
                    if (Apart(units[i].X, units[i].W, units[j].X, units[j].W) <= Near &&
                        Apart(units[i].Y, units[i].H, units[j].Y, units[j].H) <= Near)
                        of[Root(i)] = Root(j);
            var result = new int[units.Length];
            for (int k = 0; k < result.Length; k++) result[k] = Root(k);
            return result;
        }

        /// <summary>Each cluster's side of its board: -1 left, 0 the middle,
        /// 1 right, by where the middle of its box is.</summary>
        private static Dictionary<int, int> Sides(PadRect[] units, int[] cluster, double width)
        {
            var from = new Dictionary<int, double>();
            var to = new Dictionary<int, double>();
            for (int i = 0; i < units.Length; i++)
            {
                int c = cluster[i];
                var u = units[i];
                from[c] = from.TryGetValue(c, out double f) ? Math.Min(f, u.X) : u.X;
                to[c] = to.TryGetValue(c, out double t) ? Math.Max(t, u.X + u.W) : u.X + u.W;
            }
            var side = new Dictionary<int, int>();
            foreach (var (c, f) in from)
            {
                double off = (f + to[c]) / 2 - width / 2;
                side[c] = off < -Middle * width ? -1 : off > Middle * width ? 1 : 0;
            }
            return side;
        }

        /// <summary>
        /// Where each control goes on a screen of that width and height, in
        /// the screen's pixels, by the rules in the class's summary.
        /// <paramref name="size"/>, above 0, draws the pad that many times its
        /// own size, the Touch Controller's Size, before anything shrinks to
        /// fit.
        /// </summary>
        public static PadPlacementResult Place(FitPad pad, double width, double height, double size = 0)
        {
            int way = Held(width, height);
            int face = pad.Faces[way] != 0 ? way : 1 - way;
            var output = new PadPlacementResult { Face = face, Own = face == way };
            if (pad.Controls.Count == 0 || !(width > 0) || !(height > 0) || pad.Faces[face] == 0) return output;
            var b = Board(pad.Faces[face]);
            var units = Boxes(pad, face);
            var cluster = Clusters(units);
            var side = Sides(units, cluster, b.W);

            // The pad at so many pixels a unit: each cluster from its own
            // edge of the screen, or from the middle, and from the bottom.
            PadRect[] Drawn(double scale)
            {
                var rects = new PadRect[units.Length];
                for (int i = 0; i < units.Length; i++)
                {
                    var u = units[i];
                    int s = side[cluster[i]];
                    double x = s < 0 ? u.X * scale
                             : s > 0 ? width - (b.W - u.X) * scale
                             : width / 2 + (u.X - b.W / 2) * scale;
                    rects[i] = new PadRect(x, height - (b.H - u.Y) * scale, u.W * scale, u.H * scale);
                }
                return rects;
            }

            // Nothing off the screen, and no two clusters closer than they may be.
            bool Fits(PadRect[] rects, double scale)
            {
                double slip = 0.01, room = GapLeast * scale - slip;
                for (int i = 0; i < rects.Length; i++)
                {
                    var r = rects[i];
                    if (r.X < -slip || r.Y < -slip || r.X + r.W > width + slip || r.Y + r.H > height + slip) return false;
                    for (int j = i + 1; j < rects.Length; j++)
                    {
                        if (cluster[i] == cluster[j]) continue;
                        var q = rects[j];
                        if (Apart(r.X, r.W, q.X, q.W) < room && Apart(r.Y, r.H, q.Y, q.H) < room) return false;
                    }
                }
                return true;
            }

            output.Natural = Math.Min(width, height) / Short * (size > 0 ? size : 1);
            double scale = output.Natural;
            var placed = Drawn(scale);
            if (!Fits(placed, scale))
            {
                // The largest the pad can be drawn, found by halving. A
                // smaller drawing always fits: clusters anchored to
                // different places draw apart toward the left edge, the
                // middle and the right edge, and two anchored to one place
                // keep their distance in units, more than Near along one
                // way, so more than GapLeast at any scale. So the halving
                // ends on a scale above 0 that fits.
                double least = 0, most = output.Natural;
                for (int step = 0; step < 40; step++)
                {
                    double mid = (least + most) / 2;
                    if (Fits(Drawn(mid), mid)) least = mid; else most = mid;
                }
                scale = least;
                placed = Drawn(scale);
            }
            output.Scale = scale;
            output.Rects = placed;
            output.Clusters = cluster;
            return output;
        }

        /// <summary>Makes the pad as it is drawn on this screen the pad's own
        /// arrangement for a screen held this way. An edit is made on the
        /// screen in hand, so the first one takes this, and the pad looks
        /// after it as it did before.</summary>
        public static FitPad Adopt(FitPad pad, IReadOnlyList<PadRect> rects, double width, double height)
        {
            int way = Held(width, height);
            pad.Faces[way] = Clamp(width / height, AspectLeast, AspectMost);
            for (int i = 0; i < pad.Controls.Count; i++)
            {
                var wd = pad.Controls[i];
                if (rects != null && i < rects.Count)
                {
                    var r = rects[i];
                    wd.At[way] = Box(r.X / width, r.Y / height, r.W / width, r.H / height);
                }
            }
            return pad;
        }

        /// <summary>Gives up the arrangement made for a screen held this way,
        /// when the pad has the other one to be fitted from: Arrange's
        /// Auto-fit. True when it did.</summary>
        public static bool Drop(FitPad pad, double width, double height)
        {
            int way = Held(width, height);
            if (pad.Faces[way] == 0 || pad.Faces[1 - way] == 0) return false;
            pad.Faces[way] = 0;
            foreach (var wd in pad.Controls) wd.At[way] = null;
            pad.Grip[way] = null;
            return true;
        }

        /// <summary>Auto-fit: <see cref="Drop"/>, by the name the panels show.</summary>
        public static bool AutoFit(FitPad pad, double width, double height) => Drop(pad, width, height);

        /// <summary>A new control on this screen, at the free place nearest
        /// its middle, on the grid, at least <see cref="GapLeast"/> units from
        /// every other control. The pad's arrangement for this screen is its
        /// own by now. In the other arrangement, when there is one, it goes
        /// at that board's middle at the same size.</summary>
        public static FitControl Add(FitPad pad, string kind, int code, string label, double width, double height)
        {
            int way = Held(width, height);
            double unit = Math.Min(width, height) / Short;
            var size = SizeOf(kind);
            double w = Math.Min(size.W * unit, width), h = Math.Min(size.H * unit, height);
            double step = Grid * unit, room = GapLeast * unit;
            var there = new PadRect?[pad.Controls.Count];
            for (int i = 0; i < there.Length; i++)
            {
                var a = pad.Controls[i].At[way];
                there[i] = a is { } p ? new PadRect(p.X * width, p.Y * height, p.W * width, p.H * height) : null;
            }
            bool Free(double x0, double y0)
            {
                foreach (var o in there)
                    if (o is { } q && Apart(x0, w, q.X, q.W) < room && Apart(y0, h, q.Y, q.H) < room) return false;
                return true;
            }
            // The middle when nothing is there, else the grid place nearest it.
            double x = (width - w) / 2, y = (height - h) / 2;
            if (step > 0 && !Free(x, y))
            {
                double best = double.PositiveInfinity;
                for (double gy = 0; gy + h <= height + 0.01; gy += step)
                {
                    for (double gx = 0; gx + w <= width + 0.01; gx += step)
                    {
                        double far = Math.Pow(gx + w / 2 - width / 2, 2) + Math.Pow(gy + h / 2 - height / 2, 2);
                        if (far < best && Free(gx, gy)) { best = far; x = gx; y = gy; }
                    }
                }
            }
            var wd = new FitControl { Kind = kind, Code = code, Label = label ?? "" };
            wd.Choices.Kind = kind;
            wd.Choices.Code = code;
            wd.Choices.Label = label ?? "";
            wd.At[way] = Box(x / width, y / height, w / width, h / height);
            if (pad.Faces[1 - way] != 0) wd.At[1 - way] = MiddleOf(pad.Faces[1 - way], wd.At[way].Value, pad.Faces[way]);
            pad.Controls.Add(wd);
            return wd;
        }

        /// <summary>A small pad made on this screen alone: a stick at the
        /// lower left, A and B at the lower right and the right trigger above
        /// them. The four starters New Pad offers are
        /// <see cref="TouchControllerStarters"/>.</summary>
        public static FitPad Starter(double width, double height)
        {
            // A screen of no size yet is taken as 1280 by 720.
            if (!(width > 0) || !(height > 0)) { width = 1280; height = 720; }
            double unit = Math.Min(width, height) / Short;
            var pad = new FitPad { Name = "Custom Pad" };
            int way = Held(width, height);
            pad.Faces[way] = Clamp(width / height, AspectLeast, AspectMost);
            // The screen in units, and a control put on it by its left, top,
            // width and height.
            double wide = width / unit, tall = height / unit;
            void Put(string kind, int code, double x, double y, double w, double h)
            {
                var wd = new FitControl { Kind = kind, Code = code, Label = "" };
                wd.Choices.Kind = kind;
                wd.Choices.Code = code;
                wd.At[way] = Box(x / wide, y / tall, w / wide, h / tall);
                pad.Controls.Add(wd);
            }
            Put(TouchControllerControlKinds.Stick, 0, 8, tall - 44, 34, 34);
            Put(TouchControllerControlKinds.Button, 0, wide - 38, tall - 28, 16, 16);
            Put(TouchControllerControlKinds.Button, 1, wide - 22, tall - 44, 16, 16);
            Put(TouchControllerControlKinds.Slider, 5, wide - 21, tall - 84, 14, 34);
            return pad;
        }
    }
}
