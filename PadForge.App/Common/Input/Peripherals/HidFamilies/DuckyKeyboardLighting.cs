using System;
using System.Collections.Generic;
using PadForge.Common.Input.Peripherals.HidFamilies;

namespace PadForge.Common.Input.Peripherals
{
    /// <summary>
    /// Ducky's One 2 RGB and Shine 7 keyboards, lit as OpenRGB's
    /// DuckyKeyboardController lights them (#557), key by key, with the keys
    /// of its led_names table (RGBController_DuckyKeyboard.cpp:55-189), the
    /// full table for the Shine 7 and One 2 RGB and its first 108 for the
    /// One 2 RGB TKL (zone_sizes and zone_sizes_tkl, lines 45-53 and
    /// 236-272).
    ///
    /// <para>A session takes the lighting over with 41 01, as OpenRGB's
    /// controller does when it opens (SendInitialize,
    /// DuckyKeyboardController.cpp:81-102) and Aurora's Ducky device does
    /// (DuckyTakeover, Aurora DuckyRGBMappings.cs:16). Each picture is a
    /// start frame (56 81), eight frames of colors (56 83) and the apply,
    /// 51 28 00 00 FF, each followed by OpenRGB's 2 ms wait (SendColors,
    /// lines 59-79 and 104-215). None is a save. OpenRGB's color buffer is 465
    /// bytes, and the bytes past the keyboard's colors are whatever the stack
    /// held (RGBController_DuckyKeyboard.cpp:279-291). Here they are 0.</para>
    ///
    /// <para>Hand-back: 41 00, Aurora's DuckyRelease
    /// (DuckyRGBMappings.cs:17), which its Shutdown sends to hand the LEDs
    /// back to the keyboard (DuckyDevice.cs:67-80). OpenRGB sends nothing
    /// when it closes. No source names a Ducky program that lights these
    /// keyboards, so none is in the vendor-program table.</para>
    ///
    /// <para>The One Series RGB (04D9:0245) speaks another protocol
    /// (DuckyOneSeriesController, line numbers at a4d6ce27). Every frame is
    /// 64 bytes behind report ID 0, and the keyboard answers each with a
    /// report of 64 bytes, which OpenRGB waits for up to 100 ms and whose
    /// content none of the lighting calls reads (DuckyOneSeriesController.cpp:258-304).
    /// A session sends OpenRGB's opening sequence (RunInitSequence, lines
    /// 1170-1261), which switches no profile. The first picture stops the
    /// keyboard's effect and enters its paint mode (StopAnimation and
    /// EnterPaintMode, lines 365-398 and 770-808). A picture of one color is
    /// one fill (PaintFill, lines 810-823). Any other goes out as reports of
    /// up to 15 keys, each an index and its color, 5 ms apart (PaintKeys,
    /// lines 825-857). A painted picture lives in the keyboard's RAM alone
    /// (RGBController_DuckyOneSeries.cpp:655-662). Its save, 50 55, is never
    /// sent.</para>
    ///
    /// <para>OpenRGB has a US and an EU grid and asks the user which one the
    /// keyboard has. No reference reads that from the keyboard, so PadForge
    /// lists the keys of both: the US backslash and the EU's two keys go in a
    /// report of their own at the end, and a keyboard that refuses a key it
    /// lacks refuses no other with it. Hand-back: 41 00, which clears the
    /// paint mode, and the keyboard shows its profile's effect again
    /// (LeaveAllModes, lines 319-331, and the note on it at SetStatic, lines
    /// 912-922).</para>
    /// </summary>
    internal sealed class DuckyKeyboardLighting : IHidLightingFamily
    {
        public static readonly DuckyKeyboardLighting Instance = new();

        internal const string OpenRgbFamily = "DuckyKeyboardController";

        /// <summary>DUCKY_VID and the two PIDs (DuckyKeyboardController.h:21-27).</summary>
        internal const ushort VendorId = 0x04D9;
        internal const ushort OneTwoTkl = 0x0356;

        /// <summary>DUCKY_ONE_SERIES_RGB_PID (DuckyOneSeriesController.h:34).</summary>
        internal const ushort OneSeriesRgb = 0x0245;

        /// <summary>The size of OpenRGB's color buffer, 155 colors
        /// (RGBController_DuckyKeyboard.cpp:281).</summary>
        internal const int ColorBytes = 155 * 3;

        /// <summary>The wait after every frame (DuckyKeyboardController.cpp:101
        /// and the frames after it).</summary>
        internal const int GapMs = 2;

        /// <summary>The shortest time between two pictures. No reference bounds
        /// it, so the bound is PadForge's, as the Cooler Master family's.</summary>
        internal const int RepaintMs = 50;

        public string Name => "Ducky";

        private HidLightingModel _full, _tkl, _oneSeries;

        /// <summary>Every frame's length, the report ID included
        /// (DuckyKeyboardController.cpp:59-215). OpenRGB registers interface 1
        /// with no usage (DuckyKeyboardControllerDetect.cpp:35-36) and hidapi on
        /// Linux opens it as one device. Windows gives each of its collections
        /// a path of its own, so the family takes the one whose output report
        /// carries a frame. Aurora picks its collection by a 65-byte input
        /// report (DuckyDevice.cs:177) and writes 65-byte frames to it
        /// (line 149).</summary>
        internal const int FrameLength = 65;

        public HidLightingModel Match(HidCollectionInfo collection)
        {
            if (collection == null || collection.VendorId != VendorId || collection.OutputReportLength < FrameLength) return null;
            var registrations = OpenRgbRegistrations.Match(OpenRgbFamily, collection);
            if (registrations.Count == 0) return null;
            var registration = registrations[0];
            if (collection.ProductId == OneSeriesRgb) return _oneSeries ??= OneSeriesModel(registration.Name);
            bool tkl = collection.ProductId == OneTwoTkl;
            if (tkl) return _tkl ??= Model(registration.Name, collection.ProductId, 108);
            return _full ??= Model(registration.Name, collection.ProductId, 132);
        }

        internal static HidLightingModel Model(string name, ushort productId, int count)
        {
            var names = new string[count];
            Array.Copy(OpenRgbLedNames.DuckyKeyboard, names, count);
            return new HidLightingModel
            {
                Family = Instance,
                Name = name,
                Map = new LightMap(HyperXKeyboardLighting.Named(names))
                {
                    Product = $"ducky:{VendorId:X4}:{productId:X4}",
                },
                RepaintMs = RepaintMs,
                Begin = (io, wait) => Begin(io, wait),
            };
        }

        private static byte[] Frame(params (int At, byte Value)[] bytes)
        {
            var frame = new byte[FrameLength];
            foreach (var (at, value) in bytes) frame[at] = value;
            return frame;
        }

        /// <summary>41 01 and 41 00, Aurora's DuckyTakeover and DuckyRelease
        /// (DuckyRGBMappings.cs:16-17), the first OpenRGB's SendInitialize.</summary>
        internal static byte[] Control(bool takeover) => Frame((1, 0x41), (2, takeover ? (byte)0x01 : (byte)0x00));

        /// <summary>A picture's frames (DuckyKeyboardController.cpp:59-215).</summary>
        internal static List<byte[]> PictureFrames(int[] colors)
        {
            var data = new byte[ColorBytes];
            for (int i = 0; i < colors.Length && i * 3 + 2 < data.Length; i++)
            {
                data[i * 3] = (byte)(colors[i] >> 16);
                data[i * 3 + 1] = (byte)(colors[i] >> 8);
                data[i * 3 + 2] = (byte)colors[i];
            }
            var frames = new List<byte[]>
            {
                Frame((1, 0x56), (2, 0x81), (5, 0x01), (9, 0x08), (0x0D, 0xAA), (0x0E, 0xAA), (0x0F, 0xAA), (0x10, 0xAA)),
            };
            int at = 0;
            for (int id = 0; id < 8; id++)
            {
                var frame = Frame((1, 0x56), (2, 0x83), (3, (byte)id));
                int start = 0x05, room = FrameLength - 0x05;
                if (id == 0)
                {
                    frame[0x05] = 0x01;
                    frame[0x09] = 0x80;
                    frame[0x0A] = 0x01;
                    frame[0x0C] = 0xC1;
                    frame[0x11] = 0xFF;
                    frame[0x12] = 0xFF;
                    frame[0x13] = 0xFF;
                    frame[0x14] = 0xFF;
                    start = 0x19;
                    room = FrameLength - 0x19;
                }
                int count = Math.Min(room, data.Length - at);
                Array.Copy(data, at, frame, start, count);
                at += count;
                frames.Add(frame);
            }
            frames.Add(Frame((1, 0x51), (2, 0x28), (5, 0xFF)));
            return frames;
        }

        private static HidLightingSession Begin(IHidReportChannel io, Action<int> wait)
        {
            if (io == null || !io.WriteOutput(Control(true))) return null;
            wait(GapMs);
            return new Session();
        }

        internal sealed class Session : HidLightingSession
        {
            private byte[][] _crash = { Control(false) };

            public override bool Feature => false;

            /// <summary>The release, from the takeover on.</summary>
            public override byte[][] CrashFrames => _crash;

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
            {
                if (io == null) return HidLightingPaint.Failed;
                foreach (var frame in PictureFrames(CoolerMasterLighting.ByAddress(lights, colors, lights.Count)))
                {
                    if (!io.WriteOutput(frame)) return HidLightingPaint.Failed;
                    wait(GapMs);
                }
                return HidLightingPaint.Sent;
            }

            public override bool HandBack(IHidReportChannel io, Action<int> wait)
            {
                if (_crash.Length == 0) return true;
                if (io == null || !io.WriteOutput(_crash[0])) return false;
                _crash = Array.Empty<byte[]>();
                return true;
            }
        }

        // ─────────────────────────────────────────────
        //  The One Series
        // ─────────────────────────────────────────────

        /// <summary>How long an answer is waited for, DUCKY_READ_TIMEOUT_MS
        /// (DuckyOneSeriesController.cpp:20-25). The keyboard answers in about
        /// 2 ms. Once an answer did not come, no frame after it waits until
        /// one comes again.</summary>
        internal const int OneSeriesAnswerMs = 100;

        /// <summary>The waits between two frames: of a picture, of a step and
        /// at a change of mode (DuckyOneSeriesController.cpp:36-38).</summary>
        internal const int ChunkMs = 5, StepMs = 10, ModeMs = 20;

        /// <summary>DUCKY_PAINT_MAX_KEYS_PER_REPORT (DuckyOneSeriesController.h:79).</summary>
        internal const int KeysPerReport = 15;

        /// <summary>The keys only one of the two layouts has: the US backslash,
        /// the EU's key beside the left Shift and its Enter
        /// (RGBController_DuckyOneSeries.cpp:54-86, 141, 208 and 209).</summary>
        internal static readonly byte[] OneLayoutKeys = { 51, 118, 119 };

        private static HidLightingModel OneSeriesModel(string name)
        {
            // OpenRGB paints no number outside its grid (PaintColors,
            // DuckyOneSeriesController.cpp:859-907), and those are no lights.
            var lights = new List<LightInfo>();
            foreach (var light in MatrixKeyboardLayouts.Lights(MatrixKeyboardLayouts.DuckyOneSeries))
                if (light.HasPosition) lights.Add(light);
            return new HidLightingModel
            {
                Family = Instance,
                Name = name,
                Map = new LightMap(lights) { Product = $"ducky:{VendorId:X4}:{OneSeriesRgb:X4}" },
                RepaintMs = RepaintMs,
                Begin = BeginOneSeries,
            };
        }

        /// <summary>A One Series frame: report ID 0, then its bytes
        /// (SendReport, DuckyOneSeriesController.cpp:258-271).</summary>
        private static byte[] OneSeriesFrame(params byte[] bytes)
        {
            var frame = new byte[FrameLength];
            bytes.CopyTo(frame, 1);
            return frame;
        }

        /// <summary>RunInitSequence's frames (lines 1170-1261), 10 ms after
        /// each.</summary>
        internal static byte[][] OneSeriesOpening() => new[]
        {
            OneSeriesFrame(0x42, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x01, 0x01),
            OneSeriesFrame(0x40, 0x63),
            OneSeriesFrame(0x41, 0x01),
            OneSeriesFrame(0x52, 0x00),
            OneSeriesFrame(0x52, 0x01, 0x01),
            OneSeriesFrame(0x52, 0x29, 0x01),
            OneSeriesFrame(0x52, 0x28),
        };

        /// <summary>The frames that stop the keyboard's effect and enter its
        /// paint mode, each with the wait after it (lines 365-398 and
        /// 770-808): the config session, the effect marker FE, paint mode, and
        /// a commit that makes every paint show at once.</summary>
        internal static (byte[] Frame, int WaitMs)[] EnterPaintMode() => new[]
        {
            (OneSeriesFrame(0x41, 0x01), StepMs),
            (OneSeriesFrame(0x51, 0x28, 0x00, 0x00, 0xFE), ModeMs),
            (OneSeriesFrame(0x41, 0x02), ModeMs),
            (OneSeriesFrame(0xC0, 0xF0, 0x00, 0x00, 0x01), 0),
        };

        /// <summary>A picture's frames: one fill when every key has one color
        /// (PaintColors and PaintFill, lines 810-823 and 873-891), else up to 15
        /// keys a frame (PaintKeys, lines 825-857), the keys of one layout last
        /// and by themselves.</summary>
        internal static List<byte[]> OneSeriesPicture(IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
        {
            var frames = new List<byte[]>();
            int count = Math.Min(lights?.Count ?? 0, colors?.Count ?? 0);
            if (count == 0) return frames;
            bool one = true;
            for (int i = 1; i < count && one; i++) one = (colors[i] & 0xFFFFFF) == (colors[0] & 0xFFFFFF);
            if (one)
            {
                frames.Add(OneSeriesFrame(0xC0, 0x00, 0x00, 0x00,
                    (byte)(colors[0] >> 16), (byte)(colors[0] >> 8), (byte)colors[0]));
                return frames;
            }
            foreach (bool oneLayout in new[] { false, true })
            {
                byte[] frame = null;
                for (int i = 0; i < count; i++)
                {
                    byte key = (byte)lights[i].Address;
                    if (OneLayoutKeys.AsSpan().Contains(key) != oneLayout) continue;
                    if (frame == null || frame[3] == KeysPerReport) frames.Add(frame = OneSeriesFrame(0xC0, 0x01));
                    int at = 5 + frame[3]++ * 4;
                    frame[at] = key;
                    frame[at + 1] = (byte)(colors[i] >> 16);
                    frame[at + 2] = (byte)(colors[i] >> 8);
                    frame[at + 3] = (byte)colors[i];
                }
            }
            return frames;
        }

        private static HidLightingSession BeginOneSeries(IHidReportChannel io, Action<int> wait)
        {
            if (io == null) return null;
            var session = new OneSeriesSession();
            foreach (var frame in OneSeriesOpening())
            {
                if (!session.Send(io, frame)) return null;
                wait(StepMs);
            }
            return session;
        }

        internal sealed class OneSeriesSession : HidLightingSession
        {
            private readonly byte[] _answer = new byte[FrameLength];
            private byte[][] _crash = { OneSeriesFrame(0x41, 0x00) };
            private bool _silent, _painting;

            public override bool Feature => false;

            /// <summary>The way back to the keyboard's profile, from the opening
            /// sequence on.</summary>
            public override byte[][] CrashFrames => _crash;

            /// <summary>One frame and its answer (SendCommand, lines 294-304).
            /// False only when the write or the read failed: an answer that did
            /// not come, or one that refuses the frame, stops nothing in
            /// OpenRGB's lighting calls.</summary>
            internal bool Send(IHidReportChannel io, byte[] frame)
            {
                if (!io.WriteOutput(frame)) return false;
                int read = io.ReadInput(_answer, _silent ? 0 : OneSeriesAnswerMs);
                _silent = read == 0;
                return read >= 0;
            }

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
            {
                if (io == null) return HidLightingPaint.Failed;
                if (!_painting)
                {
                    foreach (var (frame, ms) in EnterPaintMode())
                    {
                        if (!Send(io, frame)) return HidLightingPaint.Failed;
                        if (ms > 0) wait(ms);
                    }
                    _painting = true;
                }
                var frames = OneSeriesPicture(lights, colors);
                foreach (var frame in frames)
                {
                    if (!Send(io, frame)) return HidLightingPaint.Failed;
                    if (frames.Count > 1) wait(ChunkMs);
                }
                return HidLightingPaint.Sent;
            }

            public override bool HandBack(IHidReportChannel io, Action<int> wait)
            {
                if (_crash.Length == 0) return true;
                if (io == null || !Send(io, _crash[0])) return false;
                _crash = Array.Empty<byte[]>();
                _painting = false;
                return true;
            }
        }
    }
}
