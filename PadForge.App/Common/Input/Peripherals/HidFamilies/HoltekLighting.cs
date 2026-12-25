using System;
using System.Collections.Generic;
using PadForge.Common.Input.Peripherals.HidFamilies;

namespace PadForge.Common.Input.Peripherals
{
    /// <summary>
    /// Holtek's USB gaming mouse (04D9:A070), mousemat (04D9:A1FA) and the
    /// Motospeed V70 mouse (04D9:A1E8), lit as OpenRGB's HoltekController
    /// family lights them (#557). The collections are OpenRGB's
    /// registrations: the mouse's on interface 1, usage page 0xFF00, usage 2
    /// (HoltekA070ControllerDetect.cpp:43), the mat's and the V70's on
    /// interface 2, usage page and usage 0xFF00 (HoltekA1FAControllerDetect.cpp:43,
    /// HoltekA1E8ControllerDetect.cpp:44 at a4d6ce27, as every line of the
    /// V70's files here). Each has one light.
    ///
    /// <para>The mouse. A picture is OpenRGB's SET RGB command, a feature
    /// report of 8 bytes: 07 0A 00 and the color (SendCustomColor,
    /// HoltekA070Controller.cpp:55-89, which DeviceUpdateLEDs sends,
    /// RGBController_HoltekA070.cpp:79-86). Its save byte is 0 and "does
    /// not work with SET RGB", and the color "will therefore reset after a
    /// power cycle" (lines 74 and 81-83). The mode command is the one that
    /// saves (07 0B with 01 at byte 2, SendMode, lines 91-120), so it is
    /// never sent: the mouse keeps the mode it has, and in its breathing
    /// modes breathes in PadForge's color. Nothing is stored, so pictures go
    /// out with no hold.</para>
    ///
    /// <para>The mat. A picture is OpenRGB's Static mode, a feature report
    /// of 9 bytes: 00 08, the mode 0, the brightness 0x20 OpenRGB fixes
    /// ("When brightness support is added, change this"), the speed 0, no
    /// preset, and the color (SendData, HoltekA1FAController.cpp:55-75,
    /// DeviceUpdateLEDs and the Static mode's value and speed,
    /// RGBController_HoltekA1FA.cpp:36-45 and 107-118). OpenRGB lists no
    /// save for it ("@save :x:", line 18), and no reference says whether
    /// the mat keeps that mode and color in its memory, so a changed
    /// picture is held and pictures are spaced as the Lenovo Gen 10
    /// keyboard's stored writes are (<see cref="LenovoLegionLighting"/>).</para>
    ///
    /// <para>The V70 has no live mode: "every change is stored in the mouse's
    /// onboard memory" (RGBController_HoltekA1E8.cpp:22-24), so a changed
    /// picture is held and pictures are spaced as the mat's are. Its memory
    /// holds blocks of 128 bytes, with DPI and button settings beside the
    /// lighting, so a picture reads a block, changes the lighting bytes and
    /// writes it back only when they differ (SetLighting,
    /// HoltekA1E8Controller.cpp:178-244): the color in all eight entries of
    /// the palette in block 0, and the Static effect, full brightness and
    /// speed 0 in the block of the active profile. A block that did not
    /// arrive whole writes nothing.</para>
    ///
    /// <para>Hand-back. The V70 gets back the lighting bytes its blocks held
    /// before the first picture, each block read again first, so a DPI or a
    /// button set meanwhile stays. That takes a read, which the crash path
    /// cannot make, so after a crash it keeps PadForge's color. The other two
    /// get nothing: OpenRGB reads neither device's state, and no other
    /// reference drives them. The mouse shows PadForge's last color until it
    /// powers off, and the mat keeps its last picture until the user sets
    /// another. No source names a Holtek program, so none is in the
    /// vendor-program table.</para>
    /// </summary>
    internal sealed class HoltekLighting : IHidLightingFamily
    {
        public static readonly HoltekLighting Instance = new();

        internal const string OpenRgbFamily = "HoltekController";

        /// <summary>HOLTEK_VID (HoltekA070ControllerDetect.cpp:18).</summary>
        internal const ushort HoltekVid = 0x04D9;

        /// <summary>The detectors of the mouse and the mat
        /// (HoltekA070ControllerDetect.cpp:43, HoltekA1FAControllerDetect.cpp:43).</summary>
        internal const string MouseDetector = "DetectHoltekA070Controllers";
        internal const string MatDetector = "DetectHoltekA1FAControllers";

        /// <summary>The V70's (HoltekA1E8ControllerDetect.cpp:44).</summary>
        internal const string V70Detector = "DetectHoltekA1E8Controllers";

        /// <summary>The mouse's 8-byte report and the mat's 9-byte one
        /// (HoltekA070Controller.cpp:62, HoltekA1FAController.cpp:57).</summary>
        internal const int MouseReportSize = 8;
        internal const int MatReportSize = 9;

        /// <summary>The brightness OpenRGB sends the mat
        /// (RGBController_HoltekA1FA.cpp:110).</summary>
        internal const byte MatBrightness = 0x20;

        /// <summary>The mouse's shortest time between two pictures. No
        /// reference bounds it, so the bound is PadForge's, as the HyperX
        /// mice's.</summary>
        internal const int MouseRepaintMs = HyperXKeyboardLighting.RepaintMs;

        /// <summary>The mat's bounds, those of a device whose writes may be
        /// stored.</summary>
        internal const int MatHoldMs = LenovoLegionLighting.HoldMs;
        internal const int MatRepaintMs = LenovoLegionLighting.RepaintMs;

        public string Name => "Holtek";

        private readonly object _gate = new();
        private HidLightingModel _mouse, _mat, _v70;

        public HidLightingModel Match(HidCollectionInfo collection)
        {
            if (collection == null || collection.VendorId != HoltekVid) return null;
            var registrations = OpenRgbRegistrations.Match(OpenRgbFamily, collection);
            if (registrations.Count == 0) return null;
            var registration = registrations[0];
            if (registration.Detector == V70Detector)
            {
                if (collection.FeatureReportLength < V70CommandSize || collection.OutputReportLength < V70DataSize) return null;
                lock (_gate) return _v70 ??= V70Model(registration.Name, collection.ProductId);
            }
            bool mat = registration.Detector == MatDetector;
            if (!mat && registration.Detector != MouseDetector) return null;
            if (collection.FeatureReportLength < (mat ? MatReportSize : MouseReportSize)) return null;
            lock (_gate)
                return mat
                    ? _mat ??= Model(registration.Name, collection.ProductId, mat: true)
                    : _mouse ??= Model(registration.Name, collection.ProductId, mat: false);
        }

        internal static HidLightingModel Model(string name, ushort productId, bool mat) => new()
        {
            Family = Instance,
            Name = name,
            // One zone, "Mouse" or "Mousemat" (RGBController_HoltekA070.cpp:62-77,
            // RGBController_HoltekA1FA.cpp:90-105).
            Map = new LightMap(SinowealthLighting.OneLight())
            {
                Product = $"holtek:{HoltekVid:X4}:{productId:X4}",
            },
            HoldMs = mat ? MatHoldMs : 0,
            RepaintMs = mat ? MatRepaintMs : MouseRepaintMs,
            Begin = (io, wait) => io == null ? null : new Session(mat),
        };

        /// <summary>SET RGB: 07 0A 00, the color, 00 00
        /// (HoltekA070Controller.cpp:62-88).</summary>
        internal static byte[] MouseFrame(int rgb) => new byte[]
        {
            0x07, 0x0A, 0x00, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 0x00, 0x00,
        };

        /// <summary>The Static mode: 00 08, the mode 0, the brightness, the
        /// speed 0, the preset 0, the color (HoltekA1FAController.cpp:55-75).</summary>
        internal static byte[] MatFrame(int rgb) => new byte[]
        {
            0x00, 0x08, 0x00, MatBrightness, 0x00, 0x00, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb,
        };

        internal sealed class Session : HidLightingSession
        {
            public Session(bool mat) => Mat = mat;

            public bool Mat { get; }

            public override bool Feature => true;

            /// <summary>Nothing hands either device back.</summary>
            public override byte[][] CrashFrames => Array.Empty<byte[]>();

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
            {
                if (io == null) return HidLightingPaint.Failed;
                int rgb = CoolerMasterLighting.ByAddress(lights, colors, 1)[0];
                return io.SetFeature(Mat ? MatFrame(rgb) : MouseFrame(rgb)) ? HidLightingPaint.Sent : HidLightingPaint.Failed;
            }

            /// <summary>Nothing to send: see the class comment.</summary>
            public override bool HandBack(IHidReportChannel io, Action<int> wait) => true;
        }

        // ─────────────────────────────────────────────
        //  Motospeed V70
        // ─────────────────────────────────────────────

        /// <summary>A command and a report of data, each with report ID 0
        /// before it (HOLTEK_A1E8_PACKET_SIZE and HOLTEK_A1E8_DATA_PACKET_SIZE,
        /// HoltekA1E8Controller.h:30-31), and a block (line 32).</summary>
        internal const int V70CommandSize = 9, V70DataSize = 65, V70BlockSize = 128;

        /// <summary>The commands (HoltekA1E8Controller.h:21-23).</summary>
        internal const byte V70SetBlock = 0x0C, V70GetProfile = 0x82, V70GetBlock = 0x8C;

        /// <summary>The palette's block and place, and the effect's, the
        /// brightness's and the speed's in a profile's block (lines 33-38).</summary>
        internal const byte V70PaletteBlock = 0;
        internal const int V70Palette = 0x18, V70PaletteBytes = 8 * 3, V70Effect = 0x47, V70EffectBytes = 3;

        /// <summary>The waits: after a command and after each report of data
        /// (HoltekA1E8Controller.cpp:86 and 172), and for each report of a
        /// block (line 137).</summary>
        internal const int V70GapMs = 20, V70AnswerMs = 500;

        /// <summary>The Static effect at full brightness, speed 0
        /// (HoltekA1E8Controller.h:43 and 63, RGBController_HoltekA1E8.cpp:133-134).</summary>
        internal static readonly byte[] V70Static = { 0x01, 0xFF, 0x00 };

        private static HidLightingModel V70Model(string name, ushort productId) => new()
        {
            Family = Instance,
            Name = name,
            // One zone, "Mouse" (RGBController_HoltekA1E8.cpp:98-113).
            Map = new LightMap(SinowealthLighting.OneLight())
            {
                Product = $"holtek:{HoltekVid:X4}:{productId:X4}",
            },
            HoldMs = MatHoldMs,
            RepaintMs = MatRepaintMs,
            Begin = V70Session.Begin,
        };

        /// <summary>A command: report ID 0, the command, its two arguments,
        /// four zeros and FF less their sum (SendCommand,
        /// HoltekA1E8Controller.cpp:55-79).</summary>
        internal static byte[] V70Command(byte command, byte first = 0, byte second = 0)
        {
            var report = new byte[V70CommandSize];
            report[1] = command;
            report[2] = first;
            report[3] = second;
            report[8] = (byte)(0xFF - (byte)(command + first + second));
            return report;
        }

        internal sealed class V70Session : HidLightingSession
        {
            /// <summary>The lighting bytes the mouse held before the first
            /// picture: the palette, and each profile's effect, brightness and
            /// speed.</summary>
            private readonly byte[] _palette;
            private readonly Dictionary<byte, byte[]> _effects = new();

            private V70Session(byte[] palette) => _palette = palette;

            public override bool Feature => true;

            /// <summary>None: a hand-back takes a read of the block it
            /// changes.</summary>
            public override byte[][] CrashFrames => Array.Empty<byte[]>();

            /// <summary>Reads the palette and the active profile's effect, and
            /// writes nothing. Null when a block did not arrive.</summary>
            internal static HidLightingSession Begin(IHidReportChannel io, Action<int> wait)
            {
                if (io == null || !ReadBlock(io, wait, V70PaletteBlock, out var block)) return null;
                var session = new V70Session(block.AsSpan(V70Palette, V70PaletteBytes).ToArray());
                byte profile = ActiveProfile(io, wait);
                if (profile != V70PaletteBlock && !ReadBlock(io, wait, profile, out block)) return null;
                session._effects[profile] = block.AsSpan(V70Effect, V70EffectBytes).ToArray();
                return session;
            }

            /// <summary>One command and its answer, which has to start with the
            /// command (lines 81-100).</summary>
            private static bool Command(IHidReportChannel io, Action<int> wait, byte[] command, out byte[] answer)
            {
                answer = new byte[V70CommandSize];
                if (!io.SetFeature(command)) return false;
                wait(V70GapMs);
                return io.GetFeature(0x00, answer) && answer[1] == command[1];
            }

            /// <summary>GetCurrentProfile (lines 103-113): a mouse that did not
            /// answer is taken to use block 0.</summary>
            private static byte ActiveProfile(IHidReportChannel io, Action<int> wait)
                => Command(io, wait, V70Command(V70GetProfile), out var answer) ? answer[2] : V70PaletteBlock;

            /// <summary>ReadProfile (lines 119-146): the reports that wait are
            /// dropped, then the block comes as two input reports. The drop is
            /// bounded here.</summary>
            private static bool ReadBlock(IHidReportChannel io, Action<int> wait, byte profile, out byte[] block)
            {
                block = new byte[V70BlockSize];
                var report = new byte[V70DataSize];
                for (int i = 0; i < 64 && io.ReadInput(report, 0) > 0; i++) { }
                if (!Command(io, wait, V70Command(V70GetBlock, profile), out _)) return false;
                for (int at = 0; at < V70BlockSize; at += V70DataSize - 1)
                {
                    if (io.ReadInput(report, V70AnswerMs) < V70DataSize) return false;
                    Array.Copy(report, 1, block, at, V70DataSize - 1);
                }
                return true;
            }

            /// <summary>WriteProfile (lines 153-176).</summary>
            private static bool WriteBlock(IHidReportChannel io, Action<int> wait, byte profile, byte[] block)
            {
                if (!Command(io, wait, V70Command(V70SetBlock, profile, V70BlockSize), out _)) return false;
                for (int at = 0; at < V70BlockSize; at += V70DataSize - 1)
                {
                    var report = new byte[V70DataSize];
                    Array.Copy(block, at, report, 1, V70DataSize - 1);
                    if (!io.WriteOutput(report)) return false;
                    wait(V70GapMs);
                }
                return true;
            }

            /// <summary>Reads a block, puts the palette and the effect given in
            /// it, and writes it back when that changed it. The effect the
            /// block held is kept the first time.</summary>
            private bool Patch(IHidReportChannel io, Action<int> wait, byte profile, byte[] palette, byte[] effect)
            {
                if (!ReadBlock(io, wait, profile, out var block)) return false;
                var changed = (byte[])block.Clone();
                palette?.CopyTo(changed, V70Palette);
                if (effect != null)
                {
                    _effects.TryAdd(profile, block.AsSpan(V70Effect, V70EffectBytes).ToArray());
                    effect.CopyTo(changed, V70Effect);
                }
                return changed.AsSpan().SequenceEqual(block) || WriteBlock(io, wait, profile, changed);
            }

            /// <summary>SetLighting (lines 183-244).</summary>
            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
            {
                if (io == null) return HidLightingPaint.Failed;
                int rgb = CoolerMasterLighting.ByAddress(lights, colors, 1)[0];
                var palette = new byte[V70PaletteBytes];
                for (int i = 0; i < V70PaletteBytes; i += 3)
                {
                    palette[i] = (byte)(rgb >> 16);
                    palette[i + 1] = (byte)(rgb >> 8);
                    palette[i + 2] = (byte)rgb;
                }
                byte profile = ActiveProfile(io, wait);
                bool one = profile == V70PaletteBlock;
                if (!Patch(io, wait, V70PaletteBlock, palette, one ? V70Static : null)) return HidLightingPaint.Failed;
                if (!one && !Patch(io, wait, profile, null, V70Static)) return HidLightingPaint.Failed;
                return HidLightingPaint.Sent;
            }

            public override bool HandBack(IHidReportChannel io, Action<int> wait)
            {
                if (io == null) return false;
                _effects.TryGetValue(V70PaletteBlock, out var effect);
                bool done = Patch(io, wait, V70PaletteBlock, _palette, effect);
                foreach (var (profile, bytes) in new Dictionary<byte, byte[]>(_effects))
                    if (profile != V70PaletteBlock) done &= Patch(io, wait, profile, null, bytes);
                return done;
            }
        }
    }
}
