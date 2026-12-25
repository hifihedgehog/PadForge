using System;
using System.Collections.Generic;
using PadForge.Common.Input.Peripherals.HidFamilies;

namespace PadForge.Common.Input.Peripherals
{
    /// <summary>
    /// The Fractal Design Scape headset, through its dongle (36BC:0001) and by
    /// cable (36BC:2001), lit as OpenRGB's FractalDesignController lights it
    /// (#557, line numbers at a4d6ce27): the collection of usage page 0xFF00
    /// and usage 1 (FractalDesignScapeControllerDetect.cpp:44-45).
    ///
    /// <para>Twelve lights, six in each cup's ring, the left cup zone 1 and the
    /// right cup zone 2 (SetupZones, RGBController_FractalDesignScape.cpp:83-111).</para>
    ///
    /// <para>A picture is OpenRGB's Direct mode, a stream the headset shows as
    /// it comes and does not store. A session selects the headset's effect slot
    /// 1, without which the headset shows no stream, waits for the answer and
    /// starts the stream (StartStream, FractalDesignScapeController.cpp:349-382).
    /// Each picture is one report, 02 A5 01 00 FF and the twelve colors, with no
    /// answer (SendStream, lines 195-215). While a picture shows, it goes out
    /// again every two seconds (StreamKeepAliveThread, lines 405-423). The
    /// effects OpenRGB stores in the slot (WriteEffect, lines 99-175) are never
    /// written.</para>
    ///
    /// <para>Hand-back: the end of the stream, 02 A5 F1 00 FF (StopStream, lines
    /// 384-403), and the headset shows its slot's effect again. No reference
    /// reads which slot the headset showed, so one whose lights were off, slot 0
    /// (RGBController_FractalDesignScape.cpp:191-195), shows the effect of slot 1
    /// afterwards.</para>
    ///
    /// <para>No source names a Fractal Design program that lights the headset, so
    /// none is in the vendor-program table.</para>
    /// </summary>
    internal sealed class FractalDesignLighting : IHidLightingFamily
    {
        public static readonly FractalDesignLighting Instance = new();

        internal const string OpenRgbFamily = "FractalDesignController";

        /// <summary>FRACTAL_DESIGN_VID (FractalDesignScapeControllerDetect.cpp:18).</summary>
        internal const ushort VendorId = 0x36BC;

        /// <summary>The report's ID and its length with it, the commands and
        /// the slot (FractalDesignScapeController.h:23-59).</summary>
        internal const byte ReportId = 0x02;
        internal const int ReportSize = 64;
        internal const byte Stream = 0xA5, StreamFrame = 0x01, StreamStart = 0xF0, StreamStop = 0xF1, FullBrightness = 0xFF;
        internal const byte Effect = 0xA4, SelectSlot = 0x04, EffectSlot = 1;

        internal const int LedsPerCup = 6, LedCount = 2 * LedsPerCup;

        /// <summary>How long the headset has to answer. OpenRGB waits two
        /// seconds for each of up to ten reports (FractalDesignScapeController.h:27-28).
        /// One thread lights every HID device, and a headset that is off does
        /// not answer its dongle's reports, so PadForge waits as long as for the
        /// other families' answers and tries again at the next open.</summary>
        internal const int AnswerMs = 1000;
        internal const int ReadAttempts = 10;

        /// <summary>FRACTAL_SCAPE_FRAME_RATE is 20 pictures a second (line 38).</summary>
        internal const int RepaintMs = 50;

        /// <summary>The time between two sends of a picture that stays
        /// (FractalDesignScapeController.cpp:411).</summary>
        internal const int KeepAliveMs = 2000;

        public string Name => "Fractal Design";

        private readonly KeyboardLedNames.ModelCache _models = new();

        public HidLightingModel Match(HidCollectionInfo collection)
        {
            if (collection == null || collection.VendorId != VendorId || collection.OutputReportLength < ReportSize) return null;
            var registrations = OpenRgbRegistrations.Match(OpenRgbFamily, collection);
            if (registrations.Count == 0) return null;
            var registration = registrations[0];
            return _models.Get(registration.Name, () => Model(registration.Name, collection.ProductId));
        }

        private static HidLightingModel Model(string name, ushort productId)
        {
            var lights = new LightInfo[LedCount];
            for (int i = 0; i < LedCount; i++)
                lights[i] = new LightInfo(i, LightKind.Zone, 0, LightKeySource.None) { Zone = 1 + i / LedsPerCup };
            return new HidLightingModel
            {
                Family = Instance,
                Name = name,
                Map = new LightMap(lights) { Product = $"fractal:{VendorId:X4}:{productId:X4}" },
                RepaintMs = RepaintMs,
                KeepAliveMs = KeepAliveMs,
                KeepAliveIdleMs = KeepAliveMs,
                Begin = Begin,
            };
        }

        private static byte[] Report(params byte[] bytes)
        {
            var report = new byte[ReportSize];
            report[0] = ReportId;
            bytes.CopyTo(report, 1);
            return report;
        }

        /// <summary>The start and the end of the stream (SendStream with no
        /// frame, FractalDesignScapeController.cpp:195-215).</summary>
        internal static byte[] Start() => Report(Stream, StreamStart, 0x00, FullBrightness);

        internal static byte[] Stop() => Report(Stream, StreamStop, 0x00, FullBrightness);

        /// <summary>A picture's report, the colors from byte 5.</summary>
        internal static byte[] Frame(int[] colors)
        {
            var report = Report(Stream, StreamFrame, 0x00, FullBrightness);
            for (int i = 0; i < LedCount; i++)
            {
                report[5 + i * 3] = (byte)(colors[i] >> 16);
                report[6 + i * 3] = (byte)(colors[i] >> 8);
                report[7 + i * 3] = (byte)colors[i];
            }
            return report;
        }

        /// <summary>SelectEffectSlot (lines 177-183) through SendCommand and
        /// ReadReply (lines 217-270): the reports that wait are dropped, then
        /// the command goes out, and the report that echoes it has to carry
        /// status 0.</summary>
        internal static bool Select(IHidReportChannel io, byte slot)
        {
            var answer = new byte[ReportSize];
            for (int i = 0; i < 64 && io.ReadInput(answer, 0) > 0; i++) { }
            if (!io.WriteOutput(Report(Effect, SelectSlot, slot))) return false;
            for (int attempt = 0; attempt < ReadAttempts; attempt++)
            {
                if (io.ReadInput(answer, AnswerMs) <= 0) return false;
                if (answer[1] == Effect && answer[2] == SelectSlot) return answer[3] == 0;
            }
            return false;
        }

        private static HidLightingSession Begin(IHidReportChannel io, Action<int> wait)
            => io != null && Select(io, EffectSlot) && io.WriteOutput(Start()) ? new Session() : null;

        internal sealed class Session : HidLightingSession
        {
            private byte[][] _crash = { Stop() };

            public override bool Feature => false;

            /// <summary>The end of the stream, from its start on.</summary>
            public override byte[][] CrashFrames => _crash;

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
                => io != null && io.WriteOutput(Frame(CoolerMasterLighting.ByAddress(lights, colors, LedCount)))
                    ? HidLightingPaint.Sent : HidLightingPaint.Failed;

            public override bool HandBack(IHidReportChannel io, Action<int> wait)
            {
                if (_crash.Length == 0) return true;
                if (io == null || !io.WriteOutput(_crash[0])) return false;
                _crash = Array.Empty<byte[]>();
                return true;
            }
        }
    }
}
