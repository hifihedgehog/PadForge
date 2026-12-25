using System;
using System.Collections.Generic;
using PadForge.Common.Input.Peripherals.HidFamilies;

namespace PadForge.Common.Input.Peripherals
{
    /// <summary>
    /// The ENE lighting controller of Acer Nitro laptops (0CF2:5130) that
    /// OpenRGB's AcerNitroHidKeyboardController lights (#557). The
    /// collection is OpenRGB's registration
    /// (AcerHidKeyboardControllerDetect.cpp:92 at a4d6ce27), usage page 0xFF5A,
    /// with feature reports of <see cref="PacketSize"/> bytes. One controller
    /// drives several devices. A session asks which, as OpenRGB does since
    /// a4d6ce27 (GetTargets, AcerNitroHidKeyboardController.cpp:41-107): report
    /// A1 names up to three, and A2 with a device's ID followed by a read of A3
    /// gives its zones, 1 to 16, and the modes it takes. A device with more than
    /// one zone is a keyboard, and one with a single zone a light on the laptop,
    /// 0x83 the logo (AcerHidKeyboardControllerDetect.cpp:47-86,
    /// RGBController_AcerNitroHidLed.cpp:37-53). A device that does not take the
    /// static mode has no color to set. A controller that names none is the
    /// first OpenRGB lit: the keyboard's four zones (device 0x21) and a light on
    /// the laptop (device 0x65), five lights (lines 42-46).
    ///
    /// <para>A picture goes out as OpenRGB's Direct mode sends it: one
    /// report per light, A4, the device, the static mode, brightness 100,
    /// 00 01, the color and the light's zone bit, low byte first (SetLEDs,
    /// AcerNitroHidKeyboardController.cpp:109-142, with the Direct mode's
    /// brightness of 100, RGBController_AcerNitroHidKeyboard.cpp:44-55).
    /// OpenRGB marks the mode as one that saves nothing ("@save :x:").</para>
    ///
    /// <para>Hand-back. Nothing goes out: no reference reads the
    /// controller's mode back. The keyboard shows PadForge's last colors
    /// until Acer's program sets others or the laptop restarts. No source
    /// names a process of Acer's NitroSense or PredatorSense, so none is
    /// listed.</para>
    /// </summary>
    internal sealed class AcerNitroLighting : IHidLightingFamily
    {
        public static readonly AcerNitroLighting Instance = new();

        internal const string OpenRgbFamily = "AcerNitroHidKeyboardController";

        /// <summary>ACER_HID_PACKET_SIZE, the report with its ID 0xA4
        /// (AcerNitroHidKeyboardController.h:32 and 37).</summary>
        internal const int PacketSize = 11;
        internal const byte ReportId = 0xA4;

        /// <summary>The reports that ask which devices the controller drives,
        /// and their sizes (AcerNitroHidKeyboardController.h:34-41).</summary>
        internal const byte EnumerateReport = 0xA1, SelectReport = 0xA2, CapabilitiesReport = 0xA3;
        internal const int EnumerateSize = 5, SelectSize = 2, CapabilitiesSize = 9;

        /// <summary>The most devices a controller names and the most zones of
        /// one (AcerNitroHidKeyboardController.cpp:55-58 and .h:31).</summary>
        internal const int MaxTargets = 3, MaxZones = 16;

        /// <summary>The keyboard's, the light's and the logo's device IDs.</summary>
        internal const byte KeyboardDevice = 0x21;
        internal const byte LedDevice = 0x65;
        internal const byte LogoDevice = 0x83;

        /// <summary>One device the controller drives (AcerHidTargetInfo,
        /// AcerNitroHidKeyboardController.h:51-57): its ID, its zones and whether
        /// it takes the static mode.</summary>
        internal readonly record struct Target(byte Id, int Zones, bool Static);

        /// <summary>The devices of a controller that names none.</summary>
        internal static readonly Target[] DefaultTargets = { new(KeyboardDevice, 4, true), new(LedDevice, 1, true) };

        /// <summary>ACER_HID_MODE_STATIC, which SetLEDs sends for the Direct
        /// mode (AcerNitroHidKeyboardController.h:17).</summary>
        internal const byte StaticMode = 0x02;

        /// <summary>The Direct mode's brightness.</summary>
        internal const byte Brightness = 100;

        /// <summary>The address of the light on the laptop, after the four
        /// keyboard zones 0 to 3.</summary>
        internal const int LedAddress = 0x100;

        /// <summary>The shortest time between two pictures, PadForge's bound
        /// for a mode that saves nothing
        /// (<see cref="AsusTufLaptopLighting.RepaintMs"/>).</summary>
        internal const int RepaintMs = AsusTufLaptopLighting.RepaintMs;

        public string Name => "Acer Nitro";

        private static readonly Lazy<HidLightingModel> s_model = new(() => new HidLightingModel
        {
            Family = Instance,
            Name = "AcerNitroHidKeyboardController",
            Map = MapOf(Lights()),
            RepaintMs = RepaintMs,
            Begin = (io, _) => Begin(io),
        });

        private static LightMap MapOf(IReadOnlyList<LightInfo> lights) => new(lights) { Product = "acer:0CF2:5130" };

        public HidLightingModel Match(HidCollectionInfo collection)
        {
            if (collection == null || collection.FeatureReportLength < PacketSize) return null;
            return OpenRgbRegistrations.Match(OpenRgbFamily, collection).Count > 0 ? s_model.Value : null;
        }

        /// <summary>GetTargets (AcerNitroHidKeyboardController.cpp:41-107): the
        /// devices the controller names, each with what report A3 answers for it.
        /// A device that does not answer, answers for another or has no zones is
        /// left out, and a controller that does not know report A1 names none.</summary>
        internal static List<Target> Targets(IHidReportChannel io)
        {
            var targets = new List<Target>();
            var named = new byte[EnumerateSize];
            if (io == null || !io.GetFeature(EnumerateReport, named)) return targets;
            for (int i = 0; i < Math.Min((int)named[1], MaxTargets); i++)
            {
                byte id = named[2 + i];
                if (id == 0 || targets.Exists(t => t.Id == id)) continue;
                if (!io.SetFeature(new[] { SelectReport, id })) continue;
                var answer = new byte[CapabilitiesSize];
                if (!io.GetFeature(CapabilitiesReport, answer) || answer[1] != id) continue;
                int zones = answer[4];
                if (zones == 0 || zones > MaxZones) continue;
                uint modes = answer[5] | (uint)answer[6] << 8 | (uint)answer[7] << 16 | (uint)answer[8] << 24;
                targets.Add(new Target(id, zones, modes == 0 || (modes & 1u << StaticMode - 1) != 0));
            }
            return targets;
        }

        /// <summary>A session with the lights of the devices the controller names.
        /// Null when none of them takes a color.</summary>
        private static HidLightingSession Begin(IHidReportChannel io)
        {
            var targets = Targets(io);
            if (targets.Count == 0) return new Session();
            var lights = Lights(targets);
            return lights.Count == 0 ? null : new Session(MapOf(lights));
        }

        internal static IReadOnlyList<LightInfo> Lights() => Lights(DefaultTargets);

        /// <summary>The lights in OpenRGB's order, the devices with more zones
        /// than one before the single lights (AcerHidKeyboardControllerDetect.cpp:47-86):
        /// "Keyboard Backlight Zone 1" and on, then the light OpenRGB names "LED",
        /// an Other light, or the logo (RGBController_AcerNitroHidKeyboard.cpp:208-231,
        /// RGBController_AcerNitroHidLed.cpp:142-159).</summary>
        internal static IReadOnlyList<LightInfo> Lights(IReadOnlyList<Target> targets)
        {
            var lights = new List<LightInfo>();
            foreach (var target in targets)
                for (int place = 0; target.Static && target.Zones > 1 && place < target.Zones; place++)
                    lights.Add(new LightInfo(AddressOf(target.Id, place), LightKind.Zone, 0, LightKeySource.None) { Zone = lights.Count + 1 });
            foreach (var target in targets)
                if (target.Static && target.Zones == 1)
                    lights.Add(new LightInfo(AddressOf(target.Id, 0), target.Id == LogoDevice ? LightKind.Logo : LightKind.Other, 0, LightKeySource.None));
            return lights;
        }

        /// <summary>A light's address: its place on the keyboard, device 0x21,
        /// <see cref="LedAddress"/> for the light of device 0x65, and the device's
        /// ID above twelve bits of its place on any other.</summary>
        internal static int AddressOf(byte device, int place) => device switch
        {
            KeyboardDevice => place,
            LedDevice when place == 0 => LedAddress,
            _ => device << 12 | place,
        };

        /// <summary>The device and the place an address names.</summary>
        internal static (byte Device, int Place) TargetOf(int address)
            => address == LedAddress ? (LedDevice, 0)
                : address < MaxZones ? (KeyboardDevice, address)
                : ((byte)(address >> 12), address & 0xFFF);

        /// <summary>SetLEDs' report for one light: the zone bit is
        /// 1 shifted by the light's place in its device, in 16 bits.</summary>
        internal static byte[] Frame(byte device, int place, int rgb)
            => new byte[]
            {
                ReportId, device, StaticMode, Brightness, 0, 1, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb,
                (byte)(1 << place), (byte)(1 << place >> 8),
            };

        /// <summary>The reports of a picture, the keyboard's zones then the
        /// light, in the order of the lights.</summary>
        internal static List<byte[]> Frames(IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
        {
            var frames = new List<byte[]>();
            int count = Math.Min(lights?.Count ?? 0, colors?.Count ?? 0);
            for (int n = 0; n < count; n++)
            {
                if (lights[n].Address < 0) continue;
                var (device, place) = TargetOf(lights[n].Address);
                if (place < MaxZones) frames.Add(Frame(device, place, colors[n]));
            }
            return frames;
        }

        internal sealed class Session : HidLightingSession
        {
            public Session(LightMap map = null) => Map = map;

            /// <summary>The lights of the devices the controller named, or null
            /// for the model's.</summary>
            public override LightMap Map { get; }

            public override bool Feature => true;

            public override byte[][] CrashFrames => Array.Empty<byte[]>();

            public override HidLightingPaint Paint(IHidReportChannel io, Action<int> wait,
                IReadOnlyList<LightInfo> lights, IReadOnlyList<int> colors)
            {
                foreach (var frame in Frames(lights, colors))
                    if (!io.SetFeature(frame)) return HidLightingPaint.Failed;
                return HidLightingPaint.Sent;
            }

            public override bool HandBack(IHidReportChannel io, Action<int> wait) => true;
        }
    }
}
