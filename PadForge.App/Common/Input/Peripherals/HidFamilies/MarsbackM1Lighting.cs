using System;
using System.Collections.Generic;
using PadForge.Common.Input.Peripherals.HidFamilies;

namespace PadForge.Common.Input.Peripherals
{
    /// <summary>
    /// The Marsback M1 keyboard (31D6:006E), lit as OpenRGB's
    /// MarsbackM1Controller lights it (#557, line numbers at a4d6ce27).
    /// OpenRGB registers interface 2 with no usage
    /// (MarsbackM1ControllerDetect.cpp:44), so the family takes its collection
    /// whose reports carry the keyboard's 21 bytes both ways.
    ///
    /// <para>86 keys, two of them the lights on either side of the one under
    /// the space bar, and the underglow as one light
    /// (RGBController_MarsbackM1.cpp:46-95 and 192-254).</para>
    ///
    /// <para>Every packet is 20 bytes behind report ID 4, each byte XORed with
    /// a mask, and the keyboard's own use another mask (SendPacket and
    /// ReadReply, MarsbackM1Controller.cpp:66-82 and 383-448). A session reads
    /// the keyboard's settings (ReadSettings, lines 309-378), and changes three
    /// of their bytes: the keys' brightness to full, the underglow's to full,
    /// and the lighting layers, the keys' own effect off, the custom key colors
    /// and the underglow on (SetLightingSettings, lines 201-257, as
    /// DeviceUpdateMode calls it, RGBController_MarsbackM1.cpp:614-652). The
    /// other settings, the connection, the key memory slot and the key delay
    /// among them, go back as they were read. A keyboard whose settings do not
    /// arrive gets no session and no write.</para>
    ///
    /// <para>A picture is one packet a key and one for the underglow, and only
    /// those whose color changed go out, as OpenRGB skips a key that has its
    /// color (DeviceUpdateSingleLED, RGBController_MarsbackM1.cpp:575-612).
    /// The keyboard stores nothing until the save, F2, which is never sent
    /// (SaveLighting, MarsbackM1Controller.cpp:259-307).</para>
    ///
    /// <para>Hand-back: the settings are read again and the three bytes get
    /// back what they held, so the keyboard shows its own effect. The crash
    /// path sends the settings as they were read at the start. No reference
    /// reads the underglow's effect, so an underglow that was on keeps
    /// PadForge's last color until the user sets another or the keyboard loses
    /// power.</para>
    ///
    /// <para>No source names a Marsback program, so none is in the
    /// vendor-program table.</para>
    /// </summary>
    internal sealed class MarsbackM1Lighting : IHidLightingFamily
    {
        public static readonly MarsbackM1Lighting Instance = new();

        internal const string OpenRgbFamily = "MarsbackM1Controller";

        /// <summary>MARSBACK_VID (MarsbackM1ControllerDetect.cpp:19).</summary>
        internal const ushort VendorId = 0x31D6;

        /// <summary>The report and the packet in it (MarsbackM1Controller.cpp:17-18,
        /// MarsbackM1Controller.h:18).</summary>
        internal const byte ReportId = 0x04;
        internal const int PacketSize = 20, ReportSize = PacketSize + 1;

        /// <summary>The packet's first byte, the acknowledgment's, and the
        /// commands (MarsbackM1Controller.cpp:23-29).</summary>
        internal const byte Header = 0x08, HeaderAck = 0x04;
        internal const byte Read = 0x00, Settings = 0x02, KeyColor = 0x08, UnderglowMode = 0x0B;

        /// <summary>The underglow's static mode (MarsbackM1Controller.h:44).</summary>
        internal const byte UnderglowStatic = 0x07;

        /// <summary>The settings' bytes a session changes
        /// (MarsbackM1Controller.cpp:84-103) and what it sets: full brightness,
        /// the divider 1, which is full (lines 232-249), and the custom and
        /// underglow layers without the backlight's
        /// (MarsbackM1Controller.h:48-56).</summary>
        internal const int Brightness = 4, UnderglowDivider = 6, Layers = 8;
        internal const byte LayerBacklight = 0x01, LayerCustom = 0x02, LayerUnderglow = 0x08;

        /// <summary>A read's block, its size, the bytes of a chunk, the wait for
        /// a report and the reports read for one chunk
        /// (MarsbackM1Controller.cpp:54-64).</summary>
        internal const byte SettingsBlock = 0x01;
        internal const int SettingsSize = 16, ChunkSize = 12, AnswerMs = 100, ReadAttempts = 4, QueuedReports = 64;

        /// <summary>The shortest time between two pictures. No reference bounds
        /// it, so the bound is PadForge's.</summary>
        internal const int RepaintMs = 50;

        internal static readonly byte[] Mask =
        {
            0x8E, 0x96, 0xCE, 0x6A, 0xF2, 0x72, 0x99, 0x48, 0x58, 0x61,
            0x27, 0x58, 0xE8, 0x9A, 0x7F, 0x01, 0x95, 0xEE, 0xED, 0x2F,
        };

        internal static readonly byte[] ReplyMask =
        {
            0x62, 0x6D, 0x64, 0x66, 0x3F, 0x2E, 0xF0, 0x43, 0x0A, 0x41,
            0xEA, 0x8F, 0x2B, 0xFC, 0xE0, 0xE7, 0xD5, 0x52, 0x7B, 0xA5,
        };

        public string Name => "Marsback";

        private HidLightingModel _model;

        public HidLightingModel Match(HidCollectionInfo collection)
        {
            if (collection == null || collection.VendorId != VendorId
                || collection.OutputReportLength < ReportSize || collection.InputReportLength < ReportSize) return null;
            var registrations = OpenRgbRegistrations.Match(OpenRgbFamily, collection);
            return registrations.Count == 0 ? null : _model ??= Model(registrations[0].Name, collection.ProductId);
        }

        private static HidLightingModel Model(string name, ushort productId)
        {
            var layout = MatrixKeyboardLayouts.MarsbackM1;
            var lights = new List<LightInfo>(MatrixKeyboardLayouts.Lights(layout))
            {
                new(layout.Count, LightKind.Edge, 0, LightKeySource.None),
            };
            return new HidLightingModel
            {
                Family = Instance,
                Name = name,
                Map = new LightMap(lights) { Product = $"marsback:{VendorId:X4}:{productId:X4}" },
                RepaintMs = RepaintMs,
                Begin = Begin,
            };
        }

        /// <summary>A packet as a report: the ID, then each byte XORed
        /// (SendPacket, lines 420-448).</summary>
        internal static byte[] Report(params byte[] packet)
        {
            var report = new byte[ReportSize];
            report[0] = ReportId;
            for (int i = 0; i < PacketSize; i++) report[i + 1] = (byte)((i < packet.Length ? packet[i] : 0) ^ Mask[i]);
            return report;
        }

        /// <summary>SetKeyColor (lines 141-159): the key's column, its row, one
        /// key, on, static, the color.</summary>
        internal static byte[] KeyFrame(int key, int rgb)
        {
            byte address = MatrixKeyboardLayouts.MarsbackM1Addresses[key];
            return Report(Header, KeyColor, (byte)(address & 0x0F), (byte)(address >> 4), 0x01, 0x01, 0x01,
                (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        /// <summary>SetUnderglowMode with the static mode, speed 0 and no custom
        /// color flag (lines 180-199, RGBController_MarsbackM1.cpp:593).</summary>
        internal static byte[] UnderglowFrame(int rgb) => Report(Header, UnderglowMode, 0x00, UnderglowStatic,
            0x00, 0x00, 0x00, 0x00, 0x00, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        /// <summary>ReadSettings (lines 312-378): the settings as a complete
        /// settings packet, or null. Each chunk is acknowledged.</summary>
        internal static byte[] ReadSettings(IHidReportChannel io)
        {
            var report = new byte[ReportSize];
            for (int i = 0; i < QueuedReports && io.ReadInput(report, 0) > 0; i++) { }
            if (!io.WriteOutput(Report(Header, Read, SettingsBlock))) return null;
            var settings = new byte[PacketSize];
            settings[0] = Header;
            settings[1] = Settings;
            byte chunk = 1;
            for (int at = 0; at < SettingsSize; at += ChunkSize, chunk++)
            {
                if (ReadReply(io, report, chunk) is not { } reply) return null;
                Array.Copy(reply, 8, settings, 2 + at, Math.Min(ChunkSize, SettingsSize - at));
                if (!io.WriteOutput(Report(HeaderAck))) return null;
            }
            return settings;
        }

        /// <summary>ReadReply (lines 383-413): the chunk asked for, past other
        /// reports.</summary>
        private static byte[] ReadReply(IHidReportChannel io, byte[] report, byte chunk)
        {
            for (int attempt = 0; attempt < ReadAttempts; attempt++)
            {
                int read = io.ReadInput(report, AnswerMs);
                if (read <= 0) return null;
                if (read < ReportSize || report[0] != ReportId) continue;
                var reply = new byte[PacketSize];
                for (int i = 0; i < PacketSize; i++) reply[i] = (byte)(report[i + 1] ^ ReplyMask[i]);
                if (reply[2] == SettingsBlock && reply[5] == chunk) return reply;
            }
            return null;
        }

        /// <summary>Two tries, "in case a reply was lost" (lines 214-221).</summary>
        private static byte[] ReadSettingsTwice(IHidReportChannel io) => ReadSettings(io) ?? ReadSettings(io);

        /// <summary>The settings with the bytes of a session's lighting.</summary>
        internal static byte[] Lit(byte[] settings)
        {
            var lit = (byte[])settings.Clone();
            lit[Brightness] = 0xFF;
            lit[UnderglowDivider] = 0x01;
            lit[Layers] = (byte)(lit[Layers] & ~LayerBacklight | LayerCustom | LayerUnderglow);
            return lit;
        }

        private static HidLightingSession Begin(IHidReportChannel io, Action<int> wait)
        {
            if (io == null || ReadSettingsTwice(io) is not { } settings) return null;
            var lit = Lit(settings);
            if (!lit.AsSpan().SequenceEqual(settings) && !io.WriteOutput(Report(lit))) return null;
            return new Session(settings);
        }

        internal sealed class Session : HidLightingSession
        {
            private readonly byte[] _settings;
            private readonly int[] _sent = new int[MatrixKeyboardLayouts.MarsbackM1.Count + 1];
            private byte[][] _crash;

            public Session(byte[] settings)
            {
                _settings = settings;
                _crash = new[] { Report(settings) };
                Array.Fill(_sent, -1);
            }

            public override bool Feature => false;

            /// <summary>The settings as they were read.</summary>
            public override byte[][] CrashFrames => _crash;

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
            {
                if (io == null) return HidLightingPaint.Failed;
                var picture = CoolerMasterLighting.ByAddress(lights, colors, _sent.Length);
                for (int i = 0; i < picture.Length; i++)
                {
                    int rgb = picture[i] & 0xFFFFFF;
                    if (_sent[i] == rgb) continue;
                    // A packet that failed goes out again with the next picture.
                    _sent[i] = -1;
                    if (!io.WriteOutput(i < picture.Length - 1 ? KeyFrame(i, rgb) : UnderglowFrame(rgb)))
                        return HidLightingPaint.Failed;
                    _sent[i] = rgb;
                }
                return HidLightingPaint.Sent;
            }

            public override bool HandBack(IHidReportChannel io, Action<int> wait)
            {
                if (_crash.Length == 0) return true;
                if (io == null) return false;
                var now = ReadSettingsTwice(io);
                var back = (byte[])(now ?? _settings).Clone();
                foreach (int at in new[] { Brightness, UnderglowDivider, Layers }) back[at] = _settings[at];
                if ((now == null || !back.AsSpan().SequenceEqual(now)) && !io.WriteOutput(Report(back))) return false;
                _crash = Array.Empty<byte[]>();
                Array.Fill(_sent, -1);
                return true;
            }
        }
    }
}
