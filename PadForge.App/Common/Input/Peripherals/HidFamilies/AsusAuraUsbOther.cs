using System;
using System.Collections.Generic;
using System.Text;

namespace PadForge.Common.Input.Peripherals
{
    /// <summary>
    /// The ASUS Aura devices of OpenRGB's AsusAuraUSBController that are no
    /// keyboard or mouse (#557).
    ///
    /// <para>Mousemats. The ROG Balteus and Balteus Qi: report EE, C0 81 and
    /// fifteen LEDs, each 00 and its color (AsusAuraMousematController.cpp:69-93,
    /// RGBController_AsusAuraMousemat.cpp:190-217).</para>
    ///
    /// <para>Headset stands. The ROG Throne family: two frames, C0 81 00 00
    /// with the first fifteen LEDs and C0 81 01 00 with the last three, the
    /// seventeen underglow LEDs then the logo
    /// (AsusAuraHeadsetStandController.cpp:69-113,
    /// RGBController_AsusAuraHeadsetStand.cpp:120-158).</para>
    ///
    /// <para>Monitors. Feature report 03 of eight bytes, 02 A1 80, then a
    /// register and a value: the PG32UQ, XG32VC and XG32VQ first take 20 and 30, each
    /// LED takes its red, blue and green at three registers from 16, or from
    /// 0 on the XG279Q, and A0 01 applies them
    /// (AsusAuraMonitorController.cpp:53-123, RGBController_AsusAuraMonitor.cpp:77-91).</para>
    ///
    /// <para>Mainboards, addressable controllers, the AURA Terminal and the
    /// Strix LC III. The session reads the firmware string (EC 82) and the
    /// config table (EC B0) as the controller does when it is made
    /// (AsusAuraUSBController.cpp:17-25 and 70-146), and its map from
    /// them (AsusAuraMainboardController.cpp:18-126 at a4d6ce27, as every line
    /// of that file here, AsusAuraAddressableController.cpp:15-24): the
    /// mainboard's own LEDs first, then one light per addressable header. A
    /// mainboard also says which of its effect channels drives its own LEDs
    /// and which each header (EC 31 with the channel, EC B1, lines 172-214).
    /// Where it does not, the numbering is OpenRGB's by firmware (lines
    /// 75-115). It then takes SetGen1 (EC 52 53 00 01, lines 132-161), and
    /// every effect channel goes into Direct mode (EC 35 with the channel and
    /// FF, lines 163-169 and 288-316). Its own LEDs take EC 40 frames of
    /// twenty LEDs, the last one
    /// marked with 80 (AsusAuraUSBController.cpp:148-212). OpenRGB sizes an
    /// addressable header only when the user says how many LEDs it has, and
    /// lights none until then (RGBController_AsusAuraUSB.cpp:233-270 and
    /// 359-365). PadForge lights a header with no count as one zone through
    /// OpenRGB's Static effect for that channel, and sends it only when the
    /// header's color changes: EC 3B on an addressable controller
    /// (AsusAuraAddressableController.cpp:60-96), and EC 35 then EC 36 with
    /// the header's bit in the mask on a mainboard
    /// (AsusAuraMainboardController.cpp:239-281 and 318-353). A header given a
    /// count in the Lighting group lights LED by LED as OpenRGB's sized zone
    /// does: its Direct effect once, and then EC 40 frames with that many
    /// colors (RGBController_AsusAuraUSB.cpp:311-366,
    /// AsusAuraUSBController.cpp:148-212). None of these frames is followed
    /// by the commit, EC 3F 55, that saves a mainboard's effect (lines
    /// 227-247).</para>
    ///
    /// <para>Coolers. The Ryuo and Ryujin take their Direct mode (EC 3B 00 22
    /// FF) and then EC 40 80 00 with the LED count and colors, twelve LEDs on
    /// a Ryuo and five on a Ryujin (AsusAuraRyuoAIOController.cpp:15-26,
    /// 71-125). The Strix LC takes EC 3B 00 FF and then EC 40 00 FF 04 with
    /// its four LEDs from byte 5 and 77 10 F3 after them
    /// (AsusROGStrixLCController.cpp:14-23, 67-128).</para>
    ///
    /// <para>The ROG Ally. Feature report 5A of 64 bytes. The controller
    /// sends 5D B9 and 5D with "ASUS Tech.Inc." when it is made, and OpenRGB's
    /// Direct mode sets the brightness to its maximum, 3, with 5A BA C5 C4
    /// (AsusROGAllyController.cpp:16-23, 58-106,
    /// RGBController_AsusROGAlly.cpp:37-45 and 186-193). Its four LEDs, two
    /// per stick, take 5A D1 08 0C and their colors (lines 108-130).</para>
    /// </summary>
    internal sealed partial class AsusAuraUsbLighting
    {
        // ─────────────────────────────────────────────
        //  Mousemats and headset stands
        // ─────────────────────────────────────────────

        /// <summary>The mousemat's report ID (AsusAuraMousematController.cpp:78).</summary>
        internal const byte MousematReport = 0xEE;

        internal const int MousematLeds = 15, HeadsetStandLeds = 18;

        private HidLightingModel Mousemat(string name, int productId)
            => Model(name, productId,
                new LightMap(Edges(MousematLeds)) { Product = ProductKey(productId) },
                (io, wait) => io == null ? null : new FramesSession(MousematFrames, MousematHandBack(io)));

        /// <summary>The seven colors Rainbow takes from byte 10 (Balteus.cs:6).</summary>
        private static readonly byte[] MousematRainbow =
        {
            0xF5, 0x00, 0xFF, 0x00, 0x06, 0xFF, 0x00, 0xFA, 0xFF, 0x01, 0xFF, 0x00, 0xFF, 0xF6, 0x00, 0xFF, 0x78, 0x07, 0xFF, 0x00, 0x0D,
        };

        /// <summary>What puts a Balteus back as the session found it, as G-Helper reads and
        /// writes it (BalteusQi, Balteus.cs:12 and 100-136): 12 03 answers the mode at 5, the
        /// brightness at 7, the pattern at 8 and the color at 10, and 51 28 takes the mode, a
        /// speed and a pattern by mode, the brightness and the color. Nothing for a mode G-Helper
        /// does not list (lines 69-76), or a mat that does not answer. 51 28 stores nothing
        /// until 50 03, as on the mice.</summary>
        internal static byte[][] MousematHandBack(IHidReportChannel io)
        {
            var answer = AskLighting(io, MousematReport, 0);
            if (answer == null || answer[5] is not (0 or 1 or 2 or 3 or 5)) return Array.Empty<byte[]>();
            byte mode = answer[5];
            byte speed = mode switch { 0 => 0, 3 => 14, 5 => 2, _ => 1 };
            byte pattern = mode switch { 1 => (byte)(answer[8] == 2 ? 2 : 0), 3 => 0x71, 5 => 1, _ => 0xFF };
            var frame = Frame(PacketSize, MousematReport, 0x51, 0x28, 0x00, 0x00, mode, speed, Math.Min(answer[7], (byte)4), pattern, 0x00);
            if (mode == 3) MousematRainbow.CopyTo(frame, 10);
            else Array.Copy(answer, 10, frame, 10, 3);
            return new[] { frame };
        }

        /// <summary>UpdateLeds of a mousemat (AsusAuraMousematController.cpp:69-93).</summary>
        internal static List<byte[]> MousematFrames(IReadOnlyList<int> colors)
        {
            var frame = Frame(PacketSize, MousematReport, 0xC0, 0x81, 0x00, 0x00);
            for (int i = 0; i < MousematLeds; i++) Put(frame, 6 + i * 4, At(colors, i));
            return new List<byte[]> { frame };
        }

        /// <summary>The stand's seventeen underglow LEDs and its logo
        /// (RGBController_AsusAuraHeadsetStand.cpp:120-158).</summary>
        private HidLightingModel HeadsetStand(string name, int productId)
        {
            var lights = new LightInfo[HeadsetStandLeds];
            for (int i = 0; i < HeadsetStandLeds - 1; i++) lights[i] = Edge(i);
            lights[HeadsetStandLeds - 1] = Logo(HeadsetStandLeds - 1);
            return Model(name, productId,
                new LightMap(lights) { Product = ProductKey(productId) },
                (io, wait) => io == null ? null : new FramesSession(HeadsetStandFrames));
        }

        /// <summary>UpdateLeds of a headset stand (AsusAuraHeadsetStandController.cpp:69-113).</summary>
        internal static List<byte[]> HeadsetStandFrames(IReadOnlyList<int> colors)
        {
            var first = Frame(PacketSize, 0x00, 0xC0, 0x81, 0x00, 0x00);
            for (int i = 0; i < 15; i++) Put(first, 6 + i * 4, At(colors, i));
            var second = Frame(PacketSize, 0x00, 0xC0, 0x81, 0x01, 0x00);
            for (int i = 0; i < 3; i++) Put(second, 6 + i * 4, At(colors, 15 + i));
            return new List<byte[]> { first, second };
        }

        private static int At(IReadOnlyList<int> colors, int index)
            => colors != null && index < colors.Count ? colors[index] : 0;

        /// <summary>A session whose every picture is a list of output frames,
        /// and which hands back the frames it was given, none by default.</summary>
        internal sealed class FramesSession : HidLightingSession
        {
            private readonly Func<IReadOnlyList<int>, List<byte[]>> _frames;
            private readonly byte[][] _handBack;
            private byte[][] _crash = Array.Empty<byte[]>();

            public FramesSession(Func<IReadOnlyList<int>, List<byte[]>> frames, byte[][] handBack = null)
            {
                _frames = frames;
                _handBack = handBack ?? Array.Empty<byte[]>();
            }

            public override bool Feature => false;

            /// <summary>The hand-back, once a picture may have gone out.</summary>
            public override byte[][] CrashFrames => _crash;

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
            {
                // Marked first: a write that reports a failure may still
                // have landed.
                _crash = _handBack;
                foreach (var frame in _frames(colors))
                    if (!io.WriteOutput(frame)) return HidLightingPaint.Failed;
                return HidLightingPaint.Sent;
            }

            public override bool HandBack(IHidReportChannel io, Action<int> wait)
            {
                foreach (var frame in _crash)
                    if (!io.WriteOutput(frame)) return false;
                _crash = Array.Empty<byte[]>();
                return true;
            }
        }

        // ─────────────────────────────────────────────
        //  Monitors
        // ─────────────────────────────────────────────

        /// <summary>The monitor PIDs that take the two opening registers, and
        /// the XG279Q, whose LEDs start at register 0
        /// (AsusAuraMonitorController.h:19-26 and
        /// AsusAuraMonitorController.cpp:53-61 at a4d6ce27).</summary>
        internal const int Pg32uq = 0x19B9, Xg32vc = 0x1968, Xg32vq = 0x186E, Xg279q = 0x1919;

        internal const int MonitorLength = 8, MonitorLeds = 3;

        /// <summary>The monitor's three backlight LEDs
        /// (RGBController_AsusAuraMonitor.cpp:53-75), lighting behind the
        /// screen.</summary>
        private HidLightingModel Monitor(string name, int productId)
        {
            var lights = new LightInfo[MonitorLeds];
            for (int i = 0; i < MonitorLeds; i++) lights[i] = Other(i);
            return Model(name, productId,
                new LightMap(lights) { Product = ProductKey(productId) },
                (io, wait) => io == null ? null : new MonitorSession(productId));
        }

        private static byte[] MonitorFrame(byte register, byte value)
            => Frame(MonitorLength, 0x03, 0x02, 0xA1, 0x80, register, value);

        /// <summary>DeviceUpdateLEDs' feature reports
        /// (RGBController_AsusAuraMonitor.cpp:77-91).</summary>
        internal static List<byte[]> MonitorFrames(int productId, IReadOnlyList<int> colors)
        {
            var frames = new List<byte[]>();
            if (productId is Pg32uq or Xg32vc or Xg32vq)
            {
                frames.Add(MonitorFrame(0x20, 0x00));
                frames.Add(MonitorFrame(0x30, 0x00));
            }
            int offset = productId == Xg279q ? 0 : 16;
            for (int led = 0; led < MonitorLeds; led++)
            {
                int rgb = At(colors, led);
                frames.Add(MonitorFrame((byte)(offset + led * 3), (byte)(rgb >> 16)));
                frames.Add(MonitorFrame((byte)(offset + led * 3 + 1), (byte)rgb));
                frames.Add(MonitorFrame((byte)(offset + led * 3 + 2), (byte)(rgb >> 8)));
            }
            frames.Add(MonitorFrame(0xA0, 0x01));
            return frames;
        }

        internal sealed class MonitorSession : HidLightingSession
        {
            private readonly int _productId;

            public MonitorSession(int productId) => _productId = productId;

            public override bool Feature => true;

            public override byte[][] CrashFrames => Array.Empty<byte[]>();

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
            {
                foreach (var frame in MonitorFrames(_productId, colors))
                    if (!io.SetFeature(frame)) return HidLightingPaint.Failed;
                return HidLightingPaint.Sent;
            }

            public override bool HandBack(IHidReportChannel io, Action<int> wait) => true;
        }

        // ─────────────────────────────────────────────
        //  Mainboards, addressable controllers, the Terminal
        // ─────────────────────────────────────────────

        /// <summary>The report ID and the commands of the Aura USB
        /// controllers (AsusAuraUSBController.h:44-55,
        /// AsusAuraAddressableController.h:19-22, AsusAuraMainboardController.h:19-24).</summary>
        internal const byte AuraReport = 0xEC, AuraFirmware = 0x82, AuraConfig = 0xB0, AuraDirect = 0x40,
            AuraApply = 0x80, AuraOverflow = 0x10, AddressableEffect = 0x3B, MainboardEffect = 0x35,
            MainboardEffectColor = 0x36;

        /// <summary>AURA_MODE_STATIC and AURA_MODE_DIRECT (AsusAuraUSBController.h:23 and 41).</summary>
        internal const byte AuraModeStatic = 0x01, AuraModeDirect = 0xFF;

        /// <summary>The most LEDs a header takes, AURA_ADDRESSABLE_MAX_LEDS
        /// (RGBController_AsusAuraUSB.h:17).</summary>
        internal const int AuraHeaderMaxLeds = 500;

        /// <summary>A light's address: its channel, then its LED on the
        /// channel.</summary>
        internal static int AuraAddress(int channel, int led) => channel << 12 | led;

        /// <summary>LEDS_PER_PACKET (AsusAuraUSBController.h:63).</summary>
        internal const int AuraLedsPerPacket = 0x14;

        /// <summary>One channel of an Aura USB controller, an AuraDeviceInfo
        /// (AsusAuraUSBController.h:65-72).</summary>
        internal readonly record struct AuraChannel(byte EffectChannel, byte DirectChannel, byte Leds, byte Headers,
                                                    bool Addressable);

        /// <summary>An effect channel a mainboard describes: its number and its
        /// type, whose high four bits say what it drives, the board's own LEDs
        /// and 12 V headers (10) or an addressable header (20), and whose low
        /// four are the header's number (AsusAuraMainboardController.h:32-38 at
        /// a4d6ce27).</summary>
        internal readonly record struct AuraEffectChannel(byte Channel, byte Type)
        {
            public bool Fixed => (Type & 0xF0) == 0x10;
            public int Header => (Type & 0xF0) == 0x20 ? Type & 0x0F : -1;
        }

        /// <summary>AURA_MAINBOARD_MAX_EFFECT_CHANNELS
        /// (AsusAuraMainboardController.h:30 at a4d6ce27).</summary>
        internal const int AuraMaxEffectChannels = 16;

        /// <summary>The waits of the controller at a4d6ce27: for a report that
        /// is dropped before a question (AsusAuraUSBController.cpp,
        /// ClearReadBuffer), for an answer (AURA_READ_TIMEOUT_MS,
        /// AsusAuraUSBController.h), and for the reply to SetGen1 and the
        /// switch after it (AsusAuraMainboardController.cpp:156-161).</summary>
        internal const int AuraStaleMs = 10, AuraAnswerMs = 500, AuraGen1ReplyMs = 100, AuraGen1Ms = 50;

        /// <summary>The channels a config table, a firmware string and the
        /// effect channels a mainboard described give: on a mainboard its own
        /// LEDs first, where it has any, then each header
        /// (AsusAuraMainboardController.cpp:18-126 at a4d6ce27), and on an
        /// addressable controller each header alone
        /// (AsusAuraAddressableController.cpp:15-24). The effect channels are
        /// the described ones where the board described one for its own LEDs and
        /// one for every header, else numbered from 0, the board's own LEDs
        /// first and on AULA3-AR32 firmware last. <paramref name="effects"/> is
        /// every effect channel a mainboard's session puts into Direct
        /// mode.</summary>
        internal static List<AuraChannel> AuraChannels(byte[] config, string firmware, bool mainboard,
            IReadOnlyList<AuraEffectChannel> described, out List<byte> effects)
        {
            effects = new List<byte>();
            var channels = new List<AuraChannel>();
            byte headers = config[0x02];
            if (!mainboard)
            {
                for (int i = 0; i < headers; i++) channels.Add(new AuraChannel(0x01, (byte)i, 0x01, 0, true));
                return channels;
            }
            byte boardLeds = config[0x1B];
            byte rgbHeaders = config[0x1D];
            if (boardLeds < rgbHeaders) rgbHeaders = 0;

            int board = -1;
            var header = new int[headers];
            Array.Fill(header, -1);
            foreach (var channel in described ?? Array.Empty<AuraEffectChannel>())
            {
                if (channel.Fixed && board < 0) board = channel.Channel;
                if (channel.Header >= 0 && channel.Header < headers) header[channel.Header] = channel.Channel;
            }
            bool use = described is { Count: > 0 } && (boardLeds == 0 || board >= 0) && Array.TrueForAll(header, c => c >= 0);

            byte effect = 0;
            if (boardLeds > 0)
            {
                bool fromZero = firmware != null && firmware.StartsWith("AULA3-AR32", StringComparison.Ordinal);
                channels.Add(new AuraChannel(use ? (byte)board : fromZero ? headers : effect, 0x04, boardLeds, rgbHeaders, false));
                if (!fromZero) effect++;
            }
            for (int i = 0; i < headers; i++)
                channels.Add(new AuraChannel(use ? (byte)header[i] : effect++, (byte)i, 0x01, 0, true));
            if (use)
                foreach (var channel in described) effects.Add(channel.Channel);
            else
                foreach (var channel in channels) effects.Add(channel.EffectChannel);
            return channels;
        }

        internal static LightMap AuraUsbMap(int productId, IReadOnlyList<AuraChannel> channels)
            => AuraUsbMap(ProductKey(productId), channels, null);

        /// <summary>The lights of the channels: each of a mainboard's own LEDs
        /// and 12 V headers, a zone numbered in order, then each addressable
        /// header: one zone, or with a count set for it that many edge lights.
        /// A header keeps its zone number whatever its count, so the zones
        /// after it keep theirs.</summary>
        internal static LightMap AuraUsbMap(string product, IReadOnlyList<AuraChannel> channels, IReadOnlyList<int> counts)
        {
            var lights = new List<LightInfo>();
            var strips = new List<LightStrip>();
            int zone = 0;
            for (int c = 0; c < channels.Count; c++)
            {
                if (!channels[c].Addressable)
                {
                    for (int led = 0; led < channels[c].Leds; led++) lights.Add(Zone(AuraAddress(c, led), ++zone));
                    continue;
                }
                int leds = Math.Min(StripCounts.At(counts, strips.Count + 1), AuraHeaderMaxLeds);
                strips.Add(new LightStrip(strips.Count + 1, AuraHeaderMaxLeds, leds));
                zone++;
                if (leds == 0) lights.Add(Zone(AuraAddress(c, 0), zone));
                for (int led = 0; led < leds; led++)
                    lights.Add(new LightInfo(AuraAddress(c, led), LightKind.Edge, 0, LightKeySource.None) { Zone = zone });
            }
            return new LightMap(lights) { Product = product, Strips = strips };
        }

        private HidLightingModel AuraUsb(string name, int productId, bool mainboard)
            => Model(name, productId,
                new LightMap(Array.Empty<LightInfo>()) { Product = ProductKey(productId) },
                (io, wait) => BeginAuraUsb(io, wait, productId, mainboard));

        /// <summary>GetFirmwareVersion and GetConfigTable
        /// (AsusAuraUSBController.cpp:70-146): a reply 02 carries the
        /// firmware string, a reply 30 the config table from byte 4. Then, on a
        /// mainboard, the effect channels it describes, SetGen1, and Direct mode
        /// on every one of them (AsusAuraMainboardController.cpp:35-73 and
        /// 132-170 at a4d6ce27). The reports that wait are dropped before each
        /// question. Null when the config table did not come.</summary>
        internal static HidLightingSession BeginAuraUsb(IHidReportChannel io, Action<int> wait, int productId, bool mainboard)
        {
            if (io == null) return null;
            DropWaitingReports(io);
            var version = Ask(io, Frame(PacketSize, AuraReport, AuraFirmware));
            string firmware = version != null && version[1] == 0x02
                ? Encoding.ASCII.GetString(version, 2, 16).TrimEnd('\0')
                : null;
            DropWaitingReports(io);
            var table = Ask(io, Frame(PacketSize, AuraReport, AuraConfig));
            if (table == null || table[1] != 0x30) return null;
            var config = new byte[60];
            Array.Copy(table, 4, config, 0, 60);
            var channels = AuraChannels(config, firmware, mainboard, mainboard ? DescribedChannels(io) : null, out var effects);
            if (mainboard)
            {
                if (!io.WriteOutput(Frame(PacketSize, AuraReport, 0x52, 0x53, 0x00, 0x01))) return null;
                if (io.ReadInput(new byte[Math.Max(PacketSize, io.InputReportLength)], AuraGen1ReplyMs) < 0) return null;
                wait(AuraGen1Ms);
                foreach (byte effect in effects)
                    if (!io.WriteOutput(MainboardEffectFrame(effect, AuraModeDirect))) return null;
            }
            return new AuraUsbSession(AuraUsbMap(productId, channels), channels, mainboard);
        }

        /// <summary>ClearReadBuffer (AsusAuraUSBController.cpp at a4d6ce27), so
        /// the next read takes the answer to the question about to go
        /// out.</summary>
        private static void DropWaitingReports(IHidReportChannel io)
        {
            var report = new byte[Math.Max(PacketSize, io.InputReportLength)];
            for (int i = 0; i < 64 && io.ReadInput(report, AuraStaleMs) > 0; i++) { }
        }

        /// <summary>ReadChannelInfo (AsusAuraMainboardController.cpp:172-214 at
        /// a4d6ce27): each effect channel from 0, selected and then asked for,
        /// until one that does not answer as the one asked for or whose type is
        /// 0.</summary>
        internal static List<AuraEffectChannel> DescribedChannels(IHidReportChannel io)
        {
            var described = new List<AuraEffectChannel>();
            for (byte channel = 0; channel < AuraMaxEffectChannels; channel++)
            {
                DropWaitingReports(io);
                if (!io.WriteOutput(Frame(PacketSize, AuraReport, 0x31, channel))
                    || !io.WriteOutput(Frame(PacketSize, AuraReport, 0xB1))) break;
                var report = new byte[Math.Max(PacketSize, io.InputReportLength)];
                if (io.ReadInput(report, AuraAnswerMs) <= 0) break;
                var answer = AsHidapiRead(report);
                if (answer[1] != 0x31 || answer[2] != channel || answer[3] == 0x00) break;
                described.Add(new AuraEffectChannel(channel, answer[3]));
            }
            return described;
        }

        /// <summary>SendEffect of a mainboard (AsusAuraMainboardController.cpp:288-316 at a4d6ce27),
        /// with no shutdown effect.</summary>
        internal static byte[] MainboardEffectFrame(byte effectChannel, byte mode)
            => Frame(PacketSize, AuraReport, MainboardEffect, effectChannel, 0x00, 0x00, mode);

        /// <summary>SendEffect of an addressable controller
        /// (AsusAuraAddressableController.cpp:60-96).</summary>
        internal static byte[] AddressableEffectFrame(byte channel, byte mode, int rgb)
        {
            var frame = Frame(PacketSize, AuraReport, AddressableEffect, channel, 0x00, mode);
            Put(frame, 0x05, rgb);
            return frame;
        }

        /// <summary>SendColor of a mainboard (AsusAuraMainboardController.cpp:318-353 at a4d6ce27):
        /// the mask of LEDs from <paramref name="start"/>, high byte first, and
        /// the colors at their places.</summary>
        internal static byte[] MainboardColorFrame(int start, int count, int rgb)
        {
            int mask = ((1 << count) - 1) << start;
            var frame = Frame(PacketSize, AuraReport, MainboardEffectColor, (byte)(mask >> 8), (byte)mask, 0x00);
            for (int led = 0; led < count; led++)
                if (0x05 + 3 * (start + led) + 2 < PacketSize) Put(frame, 0x05 + 3 * (start + led), rgb);
            return frame;
        }

        /// <summary>SendDirect (AsusAuraUSBController.cpp:148-212): twenty LEDs
        /// to a frame from an offset, the apply bit on the last frame, and the
        /// 8-bit overflow flag and offset past 255 LEDs.</summary>
        internal static List<byte[]> AuraDirectFrames(byte device, IReadOnlyList<int> colors)
        {
            var frames = new List<byte[]>();
            int count = colors?.Count ?? 0;
            byte command = device;
            byte offset = 0;
            int inPacket = AuraLedsPerPacket;
            int configured = 0;
            while (configured < count)
            {
                if (configured + inPacket < count)
                {
                    configured += inPacket;
                }
                else
                {
                    command |= AuraApply;
                    inPacket = count - configured;
                    configured = count;
                }
                var frame = Frame(PacketSize, AuraReport, AuraDirect, command, offset, (byte)inPacket);
                for (int i = 0; i < inPacket; i++) Put(frame, 0x05 + i * 3, colors[configured - inPacket + i]);
                frames.Add(frame);
                offset += (byte)inPacket;
                if (configured > 255)
                {
                    command |= AuraOverflow;
                    offset = (byte)(configured - 256);
                }
            }
            return frames;
        }

        internal sealed class AuraUsbSession : HidLightingSession
        {
            private LightMap _map;
            private readonly List<AuraChannel> _channels;
            private readonly bool _mainboard;
            private readonly int?[] _headerColors;

            /// <summary>The count set for each channel's header, and whether
            /// the header takes its Direct effect now.</summary>
            private readonly int[] _headerLeds;
            private readonly bool[] _headerDirect;

            public AuraUsbSession(LightMap map, List<AuraChannel> channels, bool mainboard)
            {
                _map = map;
                _channels = channels;
                _mainboard = mainboard;
                _headerColors = new int?[channels.Count];
                _headerLeds = new int[channels.Count];
                _headerDirect = new bool[channels.Count];
            }

            /// <summary>Nothing goes out here. OpenRGB's sized zones reach the
            /// device only as frames, so each header changes over at its next
            /// picture (<see cref="Paint"/>).</summary>
            public override bool SizeStrips(IHidReportChannel io, Action<int> wait, IReadOnlyList<int> counts)
            {
                _map = AuraUsbMap(_map.Product, _channels, counts);
                int strip = 0;
                for (int c = 0; c < _channels.Count; c++)
                    if (_channels[c].Addressable)
                        _headerLeds[c] = Math.Min(StripCounts.At(counts, ++strip), AuraHeaderMaxLeds);
                return true;
            }

            public override bool Feature => false;

            public override LightMap Map => _map;

            public override byte[][] CrashFrames => Array.Empty<byte[]>();

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
            {
                int count = Math.Min(lights?.Count ?? 0, colors?.Count ?? 0);
                for (int c = 0; c < _channels.Count; c++)
                {
                    var channel = _channels[c];
                    var mine = new List<int>();
                    for (int i = 0; i < count; i++)
                        if (lights[i].Address >> 12 == c) mine.Add(colors[i]);
                    if (mine.Count == 0) continue;
                    if (!channel.Addressable || _headerLeds[c] > 0)
                    {
                        if (channel.Addressable && !_headerDirect[c])
                        {
                            if (!SendDirectEffect(io, c, channel)) return HidLightingPaint.Failed;
                            _headerDirect[c] = true;
                            _headerColors[c] = null;
                        }
                        foreach (var frame in AuraDirectFrames(channel.DirectChannel, mine))
                            if (!io.WriteOutput(frame)) return HidLightingPaint.Failed;
                        continue;
                    }
                    int rgb = mine[0] & 0xFFFFFF;
                    if (_headerColors[c] == rgb) continue;
                    if (!SendStatic(io, c, channel, rgb)) return HidLightingPaint.Failed;
                    _headerColors[c] = rgb;
                    _headerDirect[c] = false;
                }
                return HidLightingPaint.Sent;
            }

            /// <summary>OpenRGB's Direct mode on one header channel: SetMode of
            /// an addressable controller, with no color of its own, or of a
            /// mainboard, which sends only the effect for it
            /// (AsusAuraMainboardController.cpp:239-256 at a4d6ce27).</summary>
            private bool SendDirectEffect(IHidReportChannel io, int index, AuraChannel channel)
                => io.WriteOutput(_mainboard
                    ? MainboardEffectFrame(channel.EffectChannel, AuraModeDirect)
                    : AddressableEffectFrame((byte)index, AuraModeDirect, 0));

            /// <summary>OpenRGB's Static mode on one header channel: SetMode
            /// of an addressable controller, or of a mainboard, whose color
            /// frame starts at the LEDs of the channels before it
            /// (AsusAuraMainboardController.cpp:239-281 at a4d6ce27).</summary>
            private bool SendStatic(IHidReportChannel io, int index, AuraChannel channel, int rgb)
            {
                if (!_mainboard) return io.WriteOutput(AddressableEffectFrame((byte)index, AuraModeStatic, rgb));
                if (!io.WriteOutput(MainboardEffectFrame(channel.EffectChannel, AuraModeStatic))) return false;
                int start = 0;
                for (int i = 0; i < index; i++) start += _channels[i].Leds;
                return io.WriteOutput(MainboardColorFrame((byte)start, channel.Leds, rgb));
            }

            public override bool HandBack(IHidReportChannel io, Action<int> wait) => true;
        }

        // ─────────────────────────────────────────────
        //  Coolers
        // ─────────────────────────────────────────────

        private HidLightingModel Ryuo(string name, int productId)
        {
            int leds = name.Contains("Ryujin", StringComparison.Ordinal) ? 5 : 12;
            return Model(name, productId,
                new LightMap(Edges(leds)) { Product = ProductKey(productId) },
                (io, wait) =>
                {
                    // SetMode(MODE_DIRECT) with the Direct mode's speed and
                    // direction, 0 (RGBController_AsusAuraRyuoAIO.cpp:194-199,
                    // RGBControllerInterface.h:325-343).
                    if (io == null || !io.WriteOutput(Frame(PacketSize, AuraReport, AddressableEffect, 0x00, 0x22, 0xFF)))
                        return null;
                    return new FramesSession(c => RyuoFrames(leds, c));
                });
        }

        /// <summary>SetLedsDirect of a Ryuo (AsusAuraRyuoAIOController.cpp:71-88).</summary>
        internal static List<byte[]> RyuoFrames(int leds, IReadOnlyList<int> colors)
        {
            var frame = Frame(PacketSize, AuraReport, AuraDirect, 0x80, 0x00, (byte)leds);
            for (int i = 0; i < leds; i++) Put(frame, 5 + i * 3, At(colors, i));
            return new List<byte[]> { frame };
        }

        internal const int StrixLcLeds = 4;

        private HidLightingModel StrixLc(string name, int productId)
            => Model(name, productId,
                new LightMap(Edges(StrixLcLeds)) { Product = ProductKey(productId) },
                (io, wait) =>
                {
                    // SetMode(MODE_DIRECT) (RGBController_AsusROGStrixLC.cpp:195-199).
                    if (io == null || !io.WriteOutput(Frame(PacketSize, AuraReport, AddressableEffect, 0x00, 0xFF)))
                        return null;
                    return new FramesSession(StrixLcFrames);
                });

        /// <summary>SetLedsDirect of a Strix LC (AsusROGStrixLCController.cpp:67-92).</summary>
        internal static List<byte[]> StrixLcFrames(IReadOnlyList<int> colors)
        {
            var frame = Frame(PacketSize, AuraReport, AuraDirect, 0x00, 0xFF, StrixLcLeds);
            for (int i = 0; i < StrixLcLeds; i++) Put(frame, 5 + i * 3, At(colors, i));
            frame[5 + StrixLcLeds * 3] = 0x77;
            frame[6 + StrixLcLeds * 3] = 0x10;
            frame[7 + StrixLcLeds * 3] = 0xF3;
            return new List<byte[]> { frame };
        }

        // ─────────────────────────────────────────────
        //  The ROG Ally
        // ─────────────────────────────────────────────

        internal const int AllyLength = 64, AllyLeds = 4;

        /// <summary>The Ally's sticks, two LEDs each, left then right
        /// (RGBController_AsusROGAlly.cpp:125-166).</summary>
        private HidLightingModel Ally(string name, int productId)
            => Model(name, productId,
                new LightMap(new[] { Zone(0, 1), Zone(1, 1), Zone(2, 2), Zone(3, 2) })
                {
                    Product = ProductKey(productId),
                },
                (io, wait) =>
                {
                    if (io == null) return null;
                    foreach (var frame in AllyOpening())
                        if (!io.SetFeature(frame)) return null;
                    return new AllySession();
                });

        /// <summary>SendInitialization and UpdateBrightness(3)
        /// (AsusROGAllyController.cpp:58-106).</summary>
        internal static List<byte[]> AllyOpening()
        {
            var id = Frame(AllyLength, 0x5D);
            Encoding.ASCII.GetBytes("ASUS Tech.Inc.").CopyTo(id, 1);
            return new List<byte[]>
            {
                Frame(AllyLength, 0x5D, 0xB9),
                id,
                Frame(AllyLength, 0x5A, 0xBA, 0xC5, 0xC4, 0x03),
            };
        }

        /// <summary>UpdateLeds of the Ally (AsusROGAllyController.cpp:108-130).</summary>
        internal static byte[] AllyFrame(IReadOnlyList<int> colors)
        {
            var frame = Frame(AllyLength, 0x5A, 0xD1, 0x08, 0x0C);
            for (int i = 0; i < AllyLeds; i++) Put(frame, 4 + i * 3, At(colors, i));
            return frame;
        }

        internal sealed class AllySession : HidLightingSession
        {
            public override bool Feature => true;

            public override byte[][] CrashFrames => Array.Empty<byte[]>();

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
                => io.SetFeature(AllyFrame(colors)) ? HidLightingPaint.Sent : HidLightingPaint.Failed;

            public override bool HandBack(IHidReportChannel io, Action<int> wait) => true;
        }
    }
}
