using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input.Peripherals;
using PadForge.ViewModels;

namespace PadForge.Common.Input.ScreenColor
{
    /// <summary>
    /// What the Screen Color lighting mode shows (#559): the color or the
    /// picture one device's settings ask of the screen right now. Reading is what
    /// keeps a display's capture running (<see cref="ScreenCaptureWorker"/>), and
    /// devices with the same settings share one result, so a slot's devices cost
    /// one calculation between them. Called from the lighting threads at up to 30
    /// a second, and it holds its lock only for arithmetic on a small picture, a
    /// few thousand cells at the most.
    /// </summary>
    internal static class ScreenColorSource
    {
        /// <summary>Set by the test assembly for the life of its process, never
        /// by the app. While this is set and no test seam is, no capture
        /// starts.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>Test seam: how a display's grabber is made. Null in
        /// production.</summary>
        internal static Func<string, IScreenGrabber> GrabberSeam;

        /// <summary>Test seam: whether Windows lists a display as attached.
        /// Null in production.</summary>
        internal static Func<string, bool> ListedSeam;

        /// <summary>Test seam: whether a capture built now would read that
        /// display. Null in production.</summary>
        internal static Func<string, bool> ResolvesSeam;

        /// <summary>Test seam: the time in milliseconds. Null in production.</summary>
        internal static Func<long> ClockSeam;

        /// <summary>Test seam: how a new worker starts. Null in production,
        /// where it gets its own thread.</summary>
        internal static Action<ScreenCaptureWorker> StartSeam;

        /// <summary>How long a result no device has asked for stays.</summary>
        private const long ForgetMs = 10000;

        /// <summary>The most columns or rows a spread picture keeps. A keyboard
        /// has about 22 by 6 lights, and a light should show its part of the
        /// screen and not one cell's speck of it.</summary>
        internal const int PictureMaxCols = 32, PictureMaxRows = 16;

        private static readonly object s_gate = new();
        private static readonly Dictionary<string, ScreenCaptureWorker> s_workers = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<ResultKey, ColorResult> s_colors = new();
        private static readonly Dictionary<ResultKey, PictureResult> s_pictures = new();

        private readonly record struct ResultKey(string Display, ScreenRect Area, ScreenColorMethod Method,
            int Saturation, int Brightness, int Smoothing);

        private sealed class ColorResult
        {
            public ScreenFrame Frame;
            public bool HasColor;
            public int Target;
            public float R, G, B;
            public long LastMs;
            public int Held;
        }

        private sealed class PictureResult
        {
            public ScreenFrame Frame;
            public int Cols, Rows;
            public int[] Target;
            public float[] Now;
            public ScreenPicture Picture;
            public long LastMs;
            public int Held;
        }

        private static long Now => ClockSeam?.Invoke() ?? Environment.TickCount64;

        /// <summary>The time the smoothing steps by, in milliseconds.</summary>
        internal static long NowMs => Now;

        /// <summary>What wakes each holder of a display's results when the
        /// display's capture has a new picture.</summary>
        private static readonly Dictionary<string, List<Action>> s_wakes = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Results and captures a sleeping writer keeps, and what wakes
        /// it.</summary>
        internal sealed class ScreenHold
        {
            internal readonly Action Wake;
            internal readonly List<(object Result, ScreenCaptureWorker Worker)> Items = new();
            internal ScreenHold(Action wake) => Wake = wake;
        }

        private static ResultKey KeyOf(DeviceSlotConfig cfg) => new(cfg.ScreenColorDisplay ?? string.Empty,
            ScreenColorMath.RectOf(cfg.ScreenColorArea, cfg.ScreenColorLeft, cfg.ScreenColorTop, cfg.ScreenColorWidth, cfg.ScreenColorHeight),
            cfg.ScreenColorMethod, cfg.ScreenColorSaturation, cfg.ScreenColorBrightness, cfg.ScreenColorSmoothing);

        /// <summary>The one color a device's settings ask for. Black until the
        /// display's first picture, and the last color while the capture waits
        /// on Windows.</summary>
        public static (byte R, byte G, byte B) ColorFor(DeviceSlotConfig cfg)
        {
            var key = KeyOf(cfg);
            long now = Now;
            lock (s_gate)
            {
                var frame = WorkerFor(key.Display)?.Latest;
                if (!s_colors.TryGetValue(key, out var result))
                {
                    Forget(s_colors, now, r => r.Held > 0 ? now : r.LastMs);
                    result = new ColorResult { LastMs = now };
                    s_colors[key] = result;
                }
                if (frame != null && !ReferenceEquals(frame, result.Frame))
                {
                    result.Frame = frame;
                    result.Target = Process(key, Pick(frame, key));
                    if (!result.HasColor)
                    {
                        result.HasColor = true;
                        result.R = (result.Target >> 16) & 0xFF;
                        result.G = (result.Target >> 8) & 0xFF;
                        result.B = result.Target & 0xFF;
                    }
                }
                float step = ScreenColorMath.SmoothingStep(now - result.LastMs, key.Smoothing);
                result.LastMs = now;
                result.R = Toward(result.R, (result.Target >> 16) & 0xFF, step);
                result.G = Toward(result.G, (result.Target >> 8) & 0xFF, step);
                result.B = Toward(result.B, result.Target & 0xFF, step);
                var color = (ToByte(result.R), ToByte(result.G), ToByte(result.B));
                t_uses?.Add(new ScreenUse(key, result, result.Frame, (color.Item1 << 16) | (color.Item2 << 8) | color.Item3, null));
                return color;
            }
        }

        /// <summary>One smoothing step of one channel, the same arithmetic for a
        /// read and for its repeat (<see cref="TryRepeat"/>).</summary>
        private static float Toward(float now, int target, float step) => now + (target - now) * step;

        /// <summary>What one read handed a light: the result it came from, the
        /// picture behind it, and the color or the picture it gave.</summary>
        internal sealed class ScreenUse
        {
            internal readonly object Key;
            internal readonly object Result;
            internal readonly ScreenFrame Frame;
            internal readonly int Rgb;
            internal readonly ScreenPicture Picture;

            internal ScreenUse(object key, object result, ScreenFrame frame, int rgb, ScreenPicture picture)
            {
                Key = key;
                Result = result;
                Frame = frame;
                Rgb = rgb;
                Picture = picture;
            }
        }

        [ThreadStatic] private static List<ScreenUse> t_uses;

        /// <summary>Starts a list, on this thread, of every read
        /// <see cref="ColorFor"/> and <see cref="PictureFor"/> answer until
        /// <see cref="EndUses"/>, or with <paramref name="listed"/> false
        /// lists none until then. The list it replaces, which
        /// <see cref="EndUses"/> puts back.</summary>
        internal static List<ScreenUse> BeginUses(bool listed = true)
        {
            var outer = t_uses;
            t_uses = listed ? new List<ScreenUse>() : null;
            return outer;
        }

        /// <summary>The reads listed on this thread since <see cref="BeginUses"/>.</summary>
        internal static List<ScreenUse> CurrentUses => t_uses;

        /// <summary>Ends this thread's list and puts back <paramref name="outer"/>.</summary>
        internal static void EndUses(List<ScreenUse> outer) => t_uses = outer;

        /// <summary>Reads again every result <paramref name="uses"/> came from,
        /// as <see cref="ColorFor"/> and <see cref="PictureFor"/> would now,
        /// taking a new picture the way they take it, and keeps the reads only
        /// when each would hand its light what it handed it then. True then:
        /// each result took the picture and the one smoothing step a read takes,
        /// and the lights need nothing new. False takes no smoothing step. A new
        /// picture it read stays taken, as the next read would take it (see
        /// <see cref="CanRepeat"/>), and the capture's last read moves, as every
        /// read moves it.</summary>
        internal static bool TryRepeat(IReadOnlyList<ScreenUse> uses)
        {
            long now = Now;
            lock (s_gate)
            {
                var plans = new List<(object Result, ScreenFrame Frame, int Target, int[] Cells, float Step)>(uses.Count);
                if (!CheckLocked(uses, now, plans)) return false;
                var stepped = new HashSet<object>(ReferenceEqualityComparer.Instance);
                foreach (var plan in plans)
                {
                    if (!stepped.Add(plan.Result)) continue;
                    if (plan.Result is ColorResult color)
                    {
                        color.Frame = plan.Frame;
                        color.Target = plan.Target;
                        color.LastMs = now;
                        color.R = Toward(color.R, (color.Target >> 16) & 0xFF, plan.Step);
                        color.G = Toward(color.G, (color.Target >> 8) & 0xFF, plan.Step);
                        color.B = Toward(color.B, color.Target & 0xFF, plan.Step);
                    }
                    else if (plan.Result is PictureResult picture)
                    {
                        picture.Frame = plan.Frame;
                        picture.Target = plan.Cells;
                        picture.LastMs = now;
                        StepCells(picture, plan.Step, commit: true);
                    }
                }
                return true;
            }
        }

        /// <summary>Whether <see cref="TryRepeat"/> would succeed now, with no
        /// smoothing step taken. A new picture is taken into each result it
        /// reads, the target the next <see cref="ColorFor"/> or
        /// <see cref="PictureFor"/> would pick from it, so a read that follows
        /// a false answer picks nothing again. Cheap enough to ask before the
        /// rest of a repeat's checks.</summary>
        internal static bool CanRepeat(IReadOnlyList<ScreenUse> uses)
        {
            long now = Now;
            lock (s_gate) return CheckLocked(uses, now, null);
        }

        /// <summary>The checks of <see cref="TryRepeat"/>, each result's plan
        /// added to <paramref name="plans"/> when it is given. Takes a new
        /// picture into a result the way a read takes it, and steps nothing.
        /// Caller holds <see cref="s_gate"/>.</summary>
        private static bool CheckLocked(IReadOnlyList<ScreenUse> uses, long now,
            List<(object Result, ScreenFrame Frame, int Target, int[] Cells, float Step)> plans)
        {
            foreach (var use in uses)
            {
                var key = (ResultKey)use.Key;
                var frame = WorkerFor(key.Display)?.Latest;
                if (use.Result is ColorResult color)
                {
                    if (!s_colors.TryGetValue(key, out var held) || !ReferenceEquals(held, color) || !color.HasColor) return false;
                    if (frame != null && !ReferenceEquals(frame, color.Frame))
                    {
                        color.Frame = frame;
                        color.Target = Process(key, Pick(frame, key));
                    }
                    int target = color.Target;
                    float step = ScreenColorMath.SmoothingStep(now - color.LastMs, key.Smoothing);
                    int rgb = (ToByte(Toward(color.R, (target >> 16) & 0xFF, step)) << 16)
                        | (ToByte(Toward(color.G, (target >> 8) & 0xFF, step)) << 8)
                        | ToByte(Toward(color.B, target & 0xFF, step));
                    if (rgb != use.Rgb) return false;
                    plans?.Add((color, color.Frame, target, null, step));
                }
                else if (use.Result is PictureResult picture)
                {
                    if (!s_pictures.TryGetValue(key, out var held) || !ReferenceEquals(held, picture)) return false;
                    if (use.Picture == null || picture.Target == null || !ReferenceEquals(picture.Picture, use.Picture)) return false;
                    if (frame != null && !ReferenceEquals(frame, picture.Frame))
                    {
                        Crop(frame, key, out int cols, out int rows, out int[] cells);
                        // A new shape is the read's to take: it starts the
                        // smoothing over.
                        if (cols != picture.Cols || rows != picture.Rows) return false;
                        picture.Frame = frame;
                        picture.Target = cells;
                    }
                    float step = ScreenColorMath.SmoothingStep(now - picture.LastMs, key.Smoothing);
                    if (!picture.Picture.SameCells(picture.Cols, picture.Rows, StepCells(picture, step, commit: false))) return false;
                    plans?.Add((picture, picture.Frame, 0, picture.Target, step));
                }
                else return false;
            }
            return true;
        }

        /// <summary>Whether no read of these results would move their smoothing
        /// any more: a step of <paramref name="longestGapMs"/>, and so any
        /// shorter one, leaves every channel where it is.</summary>
        internal static bool AtRest(IReadOnlyList<ScreenUse> uses, long longestGapMs)
        {
            lock (s_gate)
            {
                foreach (var use in uses)
                {
                    var key = (ResultKey)use.Key;
                    float step = ScreenColorMath.SmoothingStep(longestGapMs, key.Smoothing);
                    if (use.Result is ColorResult c)
                    {
                        if (Toward(c.R, (c.Target >> 16) & 0xFF, step) != c.R
                            || Toward(c.G, (c.Target >> 8) & 0xFF, step) != c.G
                            || Toward(c.B, c.Target & 0xFF, step) != c.B) return false;
                    }
                    else if (use.Result is PictureResult p && p.Target != null)
                    {
                        for (int i = 0; i < p.Target.Length; i++)
                        {
                            int t = p.Target[i];
                            if (Toward(p.Now[i * 3], (t >> 16) & 0xFF, step) != p.Now[i * 3]
                                || Toward(p.Now[i * 3 + 1], (t >> 8) & 0xFF, step) != p.Now[i * 3 + 1]
                                || Toward(p.Now[i * 3 + 2], t & 0xFF, step) != p.Now[i * 3 + 2]) return false;
                        }
                    }
                    else return false;
                }
                return true;
            }
        }

        /// <summary>Keeps the results <paramref name="uses"/> came from and
        /// their captures for a writer that stops reading them, and calls
        /// <paramref name="wake"/> when a capture has a new picture. Null, with
        /// nothing kept, when a capture is gone or already has a picture the
        /// results have not read.</summary>
        internal static ScreenHold Hold(IReadOnlyList<ScreenUse> uses, Action wake)
        {
            lock (s_gate)
            {
                var hold = new ScreenHold(wake);
                foreach (var use in uses)
                {
                    var key = (ResultKey)use.Key;
                    if (!s_workers.TryGetValue(key.Display, out var worker))
                    {
                        ReleaseLocked(hold, long.MinValue);
                        return null;
                    }
                    if (use.Result is ColorResult c) c.Held++;
                    else if (use.Result is PictureResult p) p.Held++;
                    System.Threading.Interlocked.Increment(ref worker.Holds);
                    hold.Items.Add((use.Result, worker));
                    if (!s_wakes.TryGetValue(key.Display, out var wakes)) s_wakes[key.Display] = wakes = new List<Action>();
                    if (!wakes.Contains(wake)) wakes.Add(wake);
                }
                // A picture the capture took before the wake was listed would
                // wake nothing, so it is looked for after.
                foreach (var use in uses)
                {
                    var key = (ResultKey)use.Key;
                    var latest = s_workers[key.Display].Latest;
                    var taken = use.Result is ColorResult c ? c.Frame : ((PictureResult)use.Result).Frame;
                    if (latest != null && !ReferenceEquals(latest, taken))
                    {
                        ReleaseLocked(hold, long.MinValue);
                        return null;
                    }
                }
                return hold;
            }
        }

        /// <summary>Lets go of what <see cref="Hold"/> kept. Each result's last
        /// read moves up to <paramref name="lastReadMs"/>, where the writer's
        /// reads would have left it, so the next read steps from there.</summary>
        internal static void Release(ScreenHold hold, long lastReadMs)
        {
            if (hold == null) return;
            lock (s_gate) ReleaseLocked(hold, lastReadMs);
        }

        private static void ReleaseLocked(ScreenHold hold, long lastReadMs)
        {
            foreach (var (result, worker) in hold.Items)
            {
                if (result is ColorResult c)
                {
                    c.Held--;
                    c.LastMs = Math.Max(c.LastMs, lastReadMs);
                }
                else if (result is PictureResult p)
                {
                    p.Held--;
                    p.LastMs = Math.Max(p.LastMs, lastReadMs);
                }
                System.Threading.Interlocked.Decrement(ref worker.Holds);
                if (s_wakes.TryGetValue(worker.Display, out var wakes))
                {
                    wakes.Remove(hold.Wake);
                    if (wakes.Count == 0) s_wakes.Remove(worker.Display);
                }
            }
            hold.Items.Clear();
        }

        /// <summary>A capture has a new picture: wakes its holders, outside the
        /// lock. Called on the capture's thread.</summary>
        private static void Published(ScreenCaptureWorker worker)
        {
            Action[] wakes;
            lock (s_gate)
            {
                if (!s_wakes.TryGetValue(worker.Display, out var list) || list.Count == 0) return;
                wakes = list.ToArray();
            }
            foreach (var wake in wakes)
            {
                try { wake(); }
                catch (Exception e) { PadForge.Engine.SdlDiagLog.WriteLine($"SCREEN wake failed: {e.GetType().Name}"); }
            }
        }

        /// <summary>A picture's cells one smoothing step on, and with
        /// <paramref name="commit"/> that step taken.</summary>
        private static int[] StepCells(PictureResult result, float step, bool commit)
        {
            var cells = new int[result.Target.Length];
            for (int i = 0; i < cells.Length; i++)
            {
                int target = result.Target[i];
                float r = Toward(result.Now[i * 3], (target >> 16) & 0xFF, step);
                float g = Toward(result.Now[i * 3 + 1], (target >> 8) & 0xFF, step);
                float b = Toward(result.Now[i * 3 + 2], target & 0xFF, step);
                if (commit)
                {
                    result.Now[i * 3] = r;
                    result.Now[i * 3 + 1] = g;
                    result.Now[i * 3 + 2] = b;
                }
                cells[i] = (ToByte(r) << 16) | (ToByte(g) << 8) | ToByte(b);
            }
            return cells;
        }

        /// <summary>The chosen area as a picture for a device's lights, or null
        /// until the display's first picture. The same instance while nothing on
        /// it changes, so a device with nothing new to show gets no write.</summary>
        public static ScreenPicture PictureFor(DeviceSlotConfig cfg)
        {
            var key = KeyOf(cfg);
            long now = Now;
            lock (s_gate)
            {
                var frame = WorkerFor(key.Display)?.Latest;
                if (!s_pictures.TryGetValue(key, out var result))
                {
                    Forget(s_pictures, now, r => r.Held > 0 ? now : r.LastMs);
                    result = new PictureResult { LastMs = now };
                    s_pictures[key] = result;
                }
                if (frame != null && !ReferenceEquals(frame, result.Frame))
                {
                    result.Frame = frame;
                    Crop(frame, key, out int cols, out int rows, out int[] target);
                    if (result.Now == null || cols != result.Cols || rows != result.Rows)
                    {
                        result.Cols = cols;
                        result.Rows = rows;
                        result.Now = new float[target.Length * 3];
                        for (int i = 0; i < target.Length; i++)
                        {
                            result.Now[i * 3] = (target[i] >> 16) & 0xFF;
                            result.Now[i * 3 + 1] = (target[i] >> 8) & 0xFF;
                            result.Now[i * 3 + 2] = target[i] & 0xFF;
                        }
                    }
                    result.Target = target;
                }
                if (result.Target == null)
                {
                    t_uses?.Add(new ScreenUse(key, result, result.Frame, 0, null));
                    return null;
                }
                float step = ScreenColorMath.SmoothingStep(now - result.LastMs, key.Smoothing);
                result.LastMs = now;
                var cells = StepCells(result, step, commit: true);
                if (result.Picture == null || !result.Picture.SameCells(result.Cols, result.Rows, cells))
                    result.Picture = new ScreenPicture(result.Cols, result.Rows, cells);
                t_uses?.Add(new ScreenUse(key, result, result.Frame, 0, result.Picture));
                return result.Picture;
            }
        }

        /// <summary>What a display's capture is doing, without keeping it
        /// running.</summary>
        public static ScreenCaptureState StateOf(string display)
        {
            lock (s_gate)
                return s_workers.TryGetValue(display ?? string.Empty, out var worker) ? worker.State : ScreenCaptureState.Stopped;
        }

        /// <summary>The worker reading a display, started if none is. Null when
        /// the test host has no seam.</summary>
        private static ScreenCaptureWorker WorkerFor(string display)
        {
            if (OffLimitsForTest && GrabberSeam == null) return null;
            if (!s_workers.TryGetValue(display, out var worker))
            {
                worker = new ScreenCaptureWorker(display, GrabberSeam ?? MakeGrabber, () => Now, Retire, CanReadAgain, Published, StreamOf);
                s_workers[display] = worker;
                if (StartSeam != null) StartSeam(worker);
                else worker.Start();
            }
            worker.Touch();
            return worker;
        }

        /// <summary>Lets a worker go if nothing has read it since it asked, so a
        /// read that came in at the last moment finds a live worker.</summary>
        private static bool Retire(ScreenCaptureWorker worker)
        {
            lock (s_gate)
            {
                if (!worker.IsIdle) return false;
                if (s_workers.TryGetValue(worker.Display, out var held) && ReferenceEquals(held, worker))
                    s_workers.Remove(worker.Display);
                return true;
            }
        }

        /// <summary>Whether a capture built now would read <paramref name="display"/>
        /// and not fall back to the primary. The display list answers first,
        /// since it costs no DXGI factory while the display stays away. A display
        /// it lists as attached is then asked of DXGI, the walk the rebuild makes
        /// (<see cref="ScreenDxgi.Resolves"/>): an indirect or virtual display the
        /// list holds and DXGI does not enumerate would otherwise rebuild the
        /// capture onto the primary every second.</summary>
        private static bool CanReadAgain(string display)
            => (ListedSeam ?? ScreenDxgi.IsAttached)(display) && (ResolvesSeam ?? ScreenDxgi.Resolves)(display);

        private static IScreenGrabber MakeGrabber(string display)
        {
            bool any;
            lock (s_streamed) any = s_streamed.Count > 0;
            if (any)
            {
                ScreenDxgi.FindOutput(display, out nint adapter, out nint output, out var info);
                ScreenDxgi.Release(ref output);
                ScreenDxgi.Release(ref adapter);
                if (StreamOf(info.Name) is { } screen) return new StreamedGrabber(screen, info.Name);
            }
            return FirstThatRuns(display, d => new DesktopDuplicationGrabber(d), d => new WindowsCaptureGrabber(d));
        }

        /// <summary>The displays Remote Play reads now, by GDI name. One may
        /// stand here twice for a moment, when a new stream begins as the last
        /// one ends.</summary>
        private static readonly List<(string Output, StreamedScreen Screen)> s_streamed = new();

        /// <summary>Remote Play begins or ends to read a display. The lighting
        /// lets go of the display at once, since the picture somebody plays by
        /// needs Windows' one duplication of it more than a light, and takes
        /// Remote Play's small pictures until that ends.</summary>
        /// <param name="output">The display's GDI name as
        /// <see cref="ScreenDxgi.FindOutput(string, out nint, out nint, out ScreenDxgi.OutputInfo)"/>
        /// gives it.</param>
        internal static void Streamed(string output, StreamedScreen screen, bool on)
        {
            lock (s_streamed)
            {
                if (on) s_streamed.Add((output, screen));
                else s_streamed.Remove((output, screen));
            }
        }

        /// <summary>Remote Play's small pictures of that display, or null while
        /// it does not read it.</summary>
        internal static StreamedScreen StreamOf(string output)
        {
            lock (s_streamed)
            {
                for (int i = s_streamed.Count - 1; i >= 0; i--) if (s_streamed[i].Output == output) return s_streamed[i].Screen;
                return null;
            }
        }

        /// <summary>The second way of reading a display, only when the first
        /// cannot run on this PC. A desktop Windows holds for now is no reason to
        /// change ways, so that wait reaches the worker.</summary>
        internal static IScreenGrabber FirstThatRuns(string display, Func<string, IScreenGrabber> first, Func<string, IScreenGrabber> second)
        {
            try
            {
                return first(display);
            }
            catch (ScreenGrabberUnavailable e)
            {
                PadForge.Engine.SdlDiagLog.WriteLine($"SCREEN Desktop Duplication is unavailable: {e.Message}");
                return second(display);
            }
        }

        private static int Pick(ScreenFrame frame, in ResultKey key)
        {
            t_picks++;
            return key.Method == ScreenColorMethod.MostCommon
                ? ScreenColorMath.MostCommon(frame, key.Area)
                : ScreenColorMath.Average(frame, key.Area);
        }

        /// <summary>How many times this thread picked a color from a
        /// picture's cells, for tests.</summary>
        [ThreadStatic] private static long t_picks;
        internal static long PicksForTest => t_picks;

        private static int Process(in ResultKey key, int rgb)
            => ScreenColorMath.Dim(ScreenColorMath.Saturate(rgb, key.Saturation), key.Brightness);

        /// <summary>The chosen area's cells, brought down to
        /// <see cref="PictureMaxCols"/> by <see cref="PictureMaxRows"/> at the
        /// most by the device's Color choice, Most Common or Average, each with
        /// the device's saturation and brightness. Every cell of the area lands
        /// in one cell of the result, so no edge of the screen goes missing.</summary>
        private static void Crop(ScreenFrame frame, in ResultKey key, out int cols, out int rows, out int[] cells)
        {
            ScreenColorMath.CellRange(frame, key.Area, out int left, out int top, out int right, out int bottom);
            int width = right - left, height = bottom - top;
            cols = Math.Min(width, PictureMaxCols);
            rows = Math.Min(height, PictureMaxRows);
            cells = new int[cols * rows];
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                {
                    int x0 = left + x * width / cols, x1 = left + (x + 1) * width / cols;
                    int y0 = top + y * height / rows, y1 = top + (y + 1) * height / rows;
                    var part = new ScreenRect(x0 / (float)frame.Cols, y0 / (float)frame.Rows, x1 / (float)frame.Cols, y1 / (float)frame.Rows);
                    cells[y * cols + x] = Process(key, Pick(frame, key with { Area = part }));
                }
        }

        private static void Forget<T>(Dictionary<ResultKey, T> results, long now, Func<T, long> lastUsed)
        {
            if (results.Count == 0) return;
            foreach (var stale in results.Where(p => now - lastUsed(p.Value) > ForgetMs).Select(p => p.Key).ToList())
                results.Remove(stale);
        }

        private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);

        /// <summary>Test seam: forgets every worker and result.</summary>
        internal static void ResetForTest()
        {
            lock (s_gate)
            {
                s_workers.Clear();
                s_colors.Clear();
                s_pictures.Clear();
                s_wakes.Clear();
            }
        }

        /// <summary>Test seam: the worker reading a display now, or null.</summary>
        internal static ScreenCaptureWorker WorkerForTest(string display)
        {
            lock (s_gate)
                return s_workers.TryGetValue(display ?? string.Empty, out var worker) ? worker : null;
        }
    }
}
