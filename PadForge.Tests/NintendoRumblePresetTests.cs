using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A game's rumble to the Extended presets of Nintendo pads. HIDMaestro
    /// decodes one motor for a pad that has one, and the output handler once
    /// took the motors only when both were there, so a virtual N64 pad or
    /// single Joy-Con dropped every rumble. Bass Shakers was hidden on these
    /// presets too, since they carry no force feedback block.
    ///
    /// <para>Both checks run on the HIDMaestro.Core.dll on disk: the motors
    /// through its own decoder and PadForge's own handler, and the list
    /// against what each of its profiles decodes.</para>
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class NintendoRumblePresetTests
    {
        /// <summary>Each preset, and the motors its pad has.</summary>
        public static TheoryData<string, bool, bool> Presets => new()
        {
            { "joycon-l", true, false },
            { "joycon-l-usb", true, false },
            { "joycon-r", false, true },
            { "joycon-r-usb", false, true },
            { "joycon-charging-grip", true, true },
            { "n64-nso", true, false },
            { "n64-nso-usb", true, false },
        };

        /// <summary>A rumble report as a Switch host writes it: report 0x10,
        /// a counter and four bytes a side. Bits 1 to 7 of a side's second
        /// byte are the strength of its high band, 100 for full. The low band
        /// rests at 40 40.</summary>
        private static byte[] Rumble(int left, int right) =>
            new byte[] { 0x00, 0x00, (byte)(left << 1), 0x40, 0x40, 0x00, (byte)(right << 1), 0x40, 0x40 };

        [Theory]
        [MemberData(nameof(Presets))]
        public void AGamesRumbleReachesTheMotorsThePadHas(string id, bool left, bool right)
        {
            const int pad = 9;
            var profile = HMaestroProfileCatalog.GetProfileById(id);
            var context = (HMContext)RuntimeHelpers.GetUninitializedObject(typeof(HMContext));
            var vc = new HMaestroVirtualController(context, profile, VirtualControllerType.Extended);
            var game = VirtualControllerLifecycleAudit16Tests.OutputHandlers(vc, pad, new Vibration[InputManager.MaxPads]).Decoded;
            (int, int) After(byte[] data)
            {
                var fields = Switch2ProCompositeTests.DecodeOutput(id, 0x10, data).ToDictionary(f => f.Key, f => (object)f.Value);
                Assert.Equal((left, right), (fields.ContainsKey("leftMotor"), fields.ContainsKey("rightMotor")));
                game(null, new HMOutputDecodedEventArgs { ReportId = 0x10, Fields = fields, RawBytes = data.Prepend((byte)0x10).ToArray(), CrcValid = true });
                return (vc.Motors.LeftMotorSpeed, vc.Motors.RightMotorSpeed);
            }

            Assert.Equal((left ? 255 * 257 : 0, right ? 127 * 257 : 0), After(Rumble(100, 50)));
            Assert.NotEqual(0L, vc.InboundRumblePack);
            Assert.Equal((0, 0), After(Rumble(0, 0)));
            Assert.Equal(0L, vc.InboundRumblePack);
        }

        /// <summary>One motor is enough, and a report with none sets nothing,
        /// which leaves the DualShock 3's own fields to their decode.</summary>
        [Fact]
        public void AReportWithoutAMotorSetsNothing()
        {
            static (bool, int, int) Of(params (string, object)[] fields)
            {
                bool set = HMaestroVirtualController.TryDecodedMotors(fields.ToDictionary(f => f.Item1, f => f.Item2), out byte left, out byte right);
                return (set, left, right);
            }
            Assert.Equal((true, 7, 0), Of(("leftMotor", (byte)7)));
            Assert.Equal((true, 0, 9), Of(("rightMotor", (byte)9)));
            Assert.Equal((true, 7, 9), Of(("leftMotor", (byte)7), ("rightMotor", (byte)9)));
            Assert.Equal((false, 0, 0), Of(("leftMotorForce", (byte)7), ("rightMotorOn", (byte)1)));
            Assert.Equal((false, 0, 0), Of(("leftMotor", 7)));
            Assert.False(HMaestroVirtualController.TryDecodedMotors(null, out _, out _));
        }

        /// <summary>The Extended presets whose motors the library decodes are
        /// the ones PadForge names, so a preset that gains a decode with a new
        /// HIDMaestro fails here until it shows Bass Shakers.</summary>
        [Fact]
        public void PadForgeNamesEveryPresetWhoseMotorsHIDMaestroDecodes()
        {
            var library = typeof(HMContext).Assembly;
            var decoded = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in library.GetManifestResourceNames().Where(n => n.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            {
                using var stream = library.GetManifestResourceStream(name);
                using var profile = JsonDocument.Parse(stream);
                var root = profile.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("protocol", out var protocol)
                    || !protocol.TryGetProperty("decoders", out var decoders)) continue;
                if (decoders.EnumerateObject().SelectMany(d => d.Value.GetProperty("fields").EnumerateArray())
                    .Any(f => f.GetProperty("semantic").GetString() is "leftMotor" or "rightMotor"))
                    decoded.Add(root.GetProperty("id").GetString());
            }
            string Of(Func<string, bool> which) => string.Join(" ", HMaestroProfileCatalog.ExtendedProfiles.Select(p => p.Id).Where(which).Order(StringComparer.Ordinal));

            Assert.Equal("joycon-charging-grip joycon-l joycon-l-usb joycon-r joycon-r-usb joypad-steam-input n64-nso n64-nso-usb sinput", Of(decoded.Contains));
            Assert.Equal(Of(decoded.Contains), Of(id => HMaestroVirtualController.DecodesSInputMotors(id) || HMaestroVirtualController.DecodesNintendoMotors(id)));
        }

        /// <summary>Bass Shakers shows on each of them.</summary>
        [Theory]
        [MemberData(nameof(Presets))]
        public void BassShakersShows(string id, bool left, bool right)
        {
            Assert.True(left || right);
            var page = new PadViewModel(0) { OutputType = VirtualControllerType.Extended, ProfileId = id };
            Assert.True(page.RumbleAudioTabVisible);
        }
    }
}
