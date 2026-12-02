using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// #619: a game's rumble reaches a virtual Bluetooth DualSense in every
    /// form a real one takes. Since HIDMaestro 2.4.2 (hifihedgehog/HIDMaestro#80)
    /// the three DualSense Bluetooth profiles decode report 0x31 in both of its
    /// framings, Sony's with the state at byte 3 and SDL2's with it at byte 2,
    /// and the state packet (packet 0x10, tag 90) that reports 0x32 to 0x39
    /// carry. Each write here is built the way the driver hands it on: the
    /// report ID and the first 256 bytes after it, the slot cap of
    /// driver/companion.c. It is decoded the way HMController's OutputDecoded
    /// branch decodes it, with VendorBlobCodec.Decode for 0x31 and
    /// TryDecodeCarried for a carrier, and the result goes through
    /// HMaestroVirtualController's motor gate, as a game's write does.
    /// </summary>
    public class Issue619RumbleFormsTests
    {
        private const BindingFlags Any =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        /// <summary>The driver keeps 256 bytes after the report ID
        /// (driver/companion.c HM_OUTPUT_SLOT_DATA_CAP), and Windows sizes
        /// every write to the descriptor's largest output report, 547
        /// bytes on these profiles, so every write reaches the decoder 257
        /// bytes long.</summary>
        private const int DriverCap = 256;

        public static IEnumerable<object[]> Profiles =>
            new[] { "dualsense-bt", "dualsense-bt-full", "dualsense-edge-bt" }.Select(id => new object[] { id });

        // ── Report builders ────────────────────────────────────────────

        /// <summary>CRC-32 over A2 and the report, as a Bluetooth output
        /// report carries it in its last four bytes.</summary>
        private static uint Crc32(IEnumerable<byte> data)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte b in data)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
            return ~crc;
        }

        /// <summary>A report of <paramref name="size"/> bytes with its
        /// checksum written into its last four.</summary>
        private static byte[] Seal(byte[] report)
        {
            int at = report.Length - 4;
            uint crc = Crc32(new byte[] { 0xA2 }.Concat(report.Take(at)));
            report[at] = (byte)crc;
            report[at + 1] = (byte)(crc >> 8);
            report[at + 2] = (byte)(crc >> 16);
            report[at + 3] = (byte)(crc >> 24);
            return report;
        }

        /// <summary>What the decoder receives for a write: the report ID
        /// and the first 256 bytes after it, zero past the report's
        /// end.</summary>
        private static byte[] AsDelivered(byte[] report)
        {
            var full = new byte[1 + DriverCap];
            Array.Copy(report, full, Math.Min(report.Length, full.Length));
            return full;
        }

        /// <summary>The 47-byte state a game writes: valid flags 0x03 and
        /// 0x04 (rumble emulation, no audio haptics, the lightbar), the
        /// right motor 0x80, the left 0x40, a lightbar color.</summary>
        private static byte[] State(byte right = 0x80, byte left = 0x40)
        {
            var s = new byte[47];
            s[0] = 0x03;
            s[1] = 0x04;
            s[2] = right;
            s[3] = left;
            s[44] = 0x12;
            s[45] = 0x34;
            s[46] = 0x56;
            return s;
        }

        /// <summary>Sony's framing: 31, a sequence in the high nibble of
        /// byte 1, the tag 10, the state from byte 3.</summary>
        private static byte[] TagFramed(byte[] state)
        {
            var r = new byte[78];
            r[0] = 0x31;
            r[1] = 0x30;
            r[2] = 0x10;
            Array.Copy(state, 0, r, 3, state.Length);
            return Seal(r);
        }

        /// <summary>SDL2's framing: 31, 02, the state from byte 2.</summary>
        private static byte[] FlagFramed(byte[] state)
        {
            var r = new byte[78];
            r[0] = 0x31;
            r[1] = 0x02;
            Array.Copy(state, 0, r, 2, state.Length);
            return Seal(r);
        }

        /// <summary>Report 0x32 carrying the state as packet 0x10 right
        /// after the sequence byte, as DS5Dongle's update_state writes it
        /// (src/bt.cpp:924-932): 32, 10, 90, 63, the state.</summary>
        private static byte[] Carrier32(byte[] state)
        {
            var r = new byte[142];
            r[0] = 0x32;
            r[1] = 0x10;
            r[2] = 0x90;
            r[3] = 63;
            Array.Copy(state, 0, r, 4, state.Length);
            return Seal(r);
        }

        /// <summary>Report 0x36 with the audio header packet first and the
        /// state packet after it, the layout DS5_Bridge documents for
        /// DS5Dongle's audio branch (docs/ds5dongle-clone-audio-ram-implementation.md):
        /// 91 at byte 2, 90 at 11, the state from 13. Its checksum falls past
        /// the driver's 256 bytes.</summary>
        private static byte[] Carrier36(byte[] state)
        {
            var r = new byte[398];
            r[0] = 0x36;
            r[1] = 0x10;
            r[2] = 0x91;
            r[3] = 7;
            r[4] = 0xFF;
            r[11] = 0x90;
            r[12] = 63;
            Array.Copy(state, 0, r, 13, state.Length);
            r[76] = 0x92;
            r[77] = 64;
            return Seal(r);
        }

        /// <summary>Report 0x32 with haptics and no state packet: the
        /// audio header and 64 actuator bytes, as PadForge's own
        /// Bluetooth haptics frame is laid out.</summary>
        private static byte[] HapticsOnly32()
        {
            var r = new byte[142];
            r[0] = 0x32;
            r[1] = 0x10;
            r[2] = 0x91;
            r[3] = 7;
            r[4] = 0xFE;
            r[11] = 0x92;
            r[12] = 64;
            for (int i = 0; i < 64; i++) r[13 + i] = (byte)(i * 3);
            return Seal(r);
        }

        // ── HIDMaestro's decoder, reached the way HMController calls it ──

        private delegate object Decode31Fn(object spec, byte[] full, out bool crcChecked);

        private delegate bool DecodeCarriedFn(object spec, byte[] full, int frameBytes,
            out Dictionary<string, object> fields, out bool crcValid, out bool crcChecked);

        private static Type Codec() =>
            typeof(HMContext).Assembly.GetType("HIDMaestro.Internal.VendorBlobCodec", true)!;

        /// <summary>Decode(spec, buffer, out crcChecked), the overload
        /// HMController calls since 2.4.2. Picked by its parameters, since
        /// the two-argument overload shares the name.</summary>
        private static Decode31Fn Decode31()
        {
            var decode = Codec().GetMethods(Any).Single(m => m.Name == "Decode"
                && m.GetParameters().Length == 3
                && m.GetParameters()[2].ParameterType == typeof(bool).MakeByRefType());
            var spec = decode.GetParameters()[0].ParameterType;
            var toSpan = typeof(ReadOnlySpan<byte>).GetMethod("op_Implicit", new[] { typeof(byte[]) })!;
            var dm = new DynamicMethod("decode31", typeof(object),
                new[] { typeof(object), typeof(byte[]), typeof(bool).MakeByRefType() },
                typeof(HMContext).Assembly.ManifestModule, true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, spec);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, toSpan);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Call, decode);
            il.Emit(OpCodes.Box, decode.ReturnType);
            il.Emit(OpCodes.Ret);
            return (Decode31Fn)dm.CreateDelegate(typeof(Decode31Fn));
        }

        private static DecodeCarriedFn DecodeCarried()
        {
            var decode = Codec().GetMethods(Any).Single(m => m.Name == "TryDecodeCarried");
            var spec = decode.GetParameters()[0].ParameterType;
            var toSpan = typeof(ReadOnlySpan<byte>).GetMethod("op_Implicit", new[] { typeof(byte[]) })!;
            var dm = new DynamicMethod("decodeCarried", typeof(bool),
                new[]
                {
                    typeof(object), typeof(byte[]), typeof(int),
                    typeof(Dictionary<string, object>).MakeByRefType(),
                    typeof(bool).MakeByRefType(), typeof(bool).MakeByRefType(),
                },
                typeof(HMContext).Assembly.ManifestModule, true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, spec);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, toSpan);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg_S, (byte)4);
            il.Emit(OpCodes.Ldarg_S, (byte)5);
            il.Emit(OpCodes.Call, decode);
            il.Emit(OpCodes.Ret);
            return (DecodeCarriedFn)dm.CreateDelegate(typeof(DecodeCarriedFn));
        }

        /// <summary>What reached the virtual controller from one write:
        /// null when HMController raises no OutputDecoded for it.</summary>
        private sealed record Decoded(Dictionary<string, object> Fields, bool CrcValid, bool CrcChecked, int RawBytes);

        private static Decoded Decode(string profileId, byte[] report)
        {
            var profile = HMaestroProfileCatalog.AllProfiles.Single(p => p.Id == profileId);
            object spec = profile.ExtendedOutputReport!;
            byte[] full = AsDelivered(report);
            if (report[0] == 0x31)
            {
                object tuple = Decode31()(spec, full, out bool checkedCrc);
                var fields = (Dictionary<string, object>)tuple.GetType().GetField("Item1")!.GetValue(tuple)!;
                bool valid = (bool)tuple.GetType().GetField("Item2")!.GetValue(tuple)!;
                return new Decoded(fields, valid, checkedCrc, full.Length);
            }
            // HMController passes the report's frame size from the
            // descriptor's report map, the report's own length.
            bool decoded = DecodeCarried()(spec, full, report.Length,
                out var carriedFields, out bool carriedValid, out bool carriedChecked);
            return decoded ? new Decoded(carriedFields, carriedValid, carriedChecked, full.Length) : null;
        }

        private static int DeclaredSize(string profileId) =>
            HMaestroProfileCatalog.AllProfiles.Single(p => p.Id == profileId).ExtendedOutputReport!.Size;

        /// <summary>HMaestroVirtualController's gate for a DualSense:
        /// a frame it trusts, and the motor bits claimed.</summary>
        private static bool RumbleApplied(string profileId, Decoded d)
            => HMaestroVirtualController.SonyFrameValid(d.RawBytes, DeclaredSize(profileId), d.CrcValid)
            && HMaestroVirtualController.SonyRumbleClaimed(
                d.Fields.GetValueOrDefault("validFlag0"), 0x03, d.Fields.GetValueOrDefault("validFlag2"));

        private static byte Byte(Decoded d, string field) => Assert.IsType<byte>(d.Fields[field]);

        // ── The forms ──────────────────────────────────────────────────

        /// <summary>The same state in each form decodes to the same
        /// flags, motors, lightbar and effect bytes, and the gate applies
        /// the rumble for every one: the bug was the SDL2 framing read
        /// one byte off, which cleared the motor bits and stopped the
        /// motors.</summary>
        [Theory]
        [MemberData(nameof(Profiles))]
        public void EveryForm_DecodesTheSameState_AndRumbles(string profileId)
        {
            var forms = new (string Name, byte[] Report)[]
            {
                ("31, Sony's framing", TagFramed(State())),
                ("31, SDL2's framing", FlagFramed(State())),
                ("32, the state packet", Carrier32(State())),
                ("36, the state packet behind an audio header", Carrier36(State())),
            };
            Decoded first = null;
            foreach (var (name, report) in forms)
            {
                var d = Decode(profileId, report);
                Assert.True(d != null, name);
                Assert.True(RumbleApplied(profileId, d), name);
                Assert.Equal(0x03, Byte(d, "validFlag0"));
                Assert.Equal(0x80, Byte(d, "rightMotor"));
                Assert.Equal(0x40, Byte(d, "leftMotor"));
                var payload = Assert.IsType<byte[]>(d.Fields["effectPayload"]);
                Assert.Equal(State(), payload.Take(47).ToArray());
                if (first == null) { first = d; continue; }
                foreach (string field in new[] { "validFlag0", "validFlag1", "rightMotor", "leftMotor", "lightbar" })
                    Assert.True(Equals(Render(first.Fields[field]), Render(d.Fields[field])), name + " " + field);
            }
        }

        private static string Render(object value) => value is byte[] bytes ? Convert.ToHexString(bytes) : value?.ToString();

        /// <summary>A checksum the decoder compared and found wrong stops
        /// the frame at the gate, so the motors keep what they had, in
        /// either framing and in a carrier whose checksum arrives.</summary>
        [Theory]
        [MemberData(nameof(Profiles))]
        public void ABrokenChecksum_IsNotTrusted(string profileId)
        {
            foreach (var report in new[] { TagFramed(State()), FlagFramed(State()), Carrier32(State()) })
            {
                report[report.Length - 1] ^= 0xFF;
                var d = Decode(profileId, report);
                Assert.NotNull(d);
                Assert.True(d.CrcChecked);
                Assert.False(d.CrcValid);
                Assert.False(HMaestroVirtualController.SonyFrameValid(d.RawBytes, DeclaredSize(profileId), d.CrcValid));
            }
        }

        /// <summary>Report 0x36 is 398 bytes and its checksum falls past
        /// the driver's 256, so it arrives unchecked. HIDMaestro reports
        /// that as CrcChecked false with CrcValid true, and the gate takes
        /// the state, as a real pad would from the whole report.</summary>
        [Theory]
        [MemberData(nameof(Profiles))]
        public void ACarrierCutAtTheDriversCap_ArrivesUncheckedAndRumbles(string profileId)
        {
            var d = Decode(profileId, Carrier36(State()));
            Assert.NotNull(d);
            Assert.False(d.CrcChecked);
            Assert.True(d.CrcValid);
            Assert.True(RumbleApplied(profileId, d));
        }

        /// <summary>A state packet that claims the motors at zero is a
        /// stop, the way dualsense-bt-haptics writes its state with the
        /// motor bit set and both motors at 0 (Program.cs:68-90).</summary>
        [Theory]
        [MemberData(nameof(Profiles))]
        public void AStatePacketWithBothMotorsAtZero_IsAStop(string profileId)
        {
            var d = Decode(profileId, Carrier32(State(right: 0, left: 0)));
            Assert.NotNull(d);
            Assert.True(RumbleApplied(profileId, d));
            Assert.Equal(0, Byte(d, "rightMotor"));
            Assert.Equal(0, Byte(d, "leftMotor"));
        }

        /// <summary>The pass-through forward takes the 47 effect bytes of
        /// the state in every form, the carriers 0x32 and 0x36 included,
        /// for HMaestroVirtualController to hand the physical DualSense.</summary>
        [Theory]
        [MemberData(nameof(Profiles))]
        public void TheForward_TakesTheStatesEffectBytes_FromEveryForm(string profileId)
        {
            foreach (var report in new[] { TagFramed(State()), FlagFramed(State()), Carrier32(State()), Carrier36(State()) })
            {
                var d = Decode(profileId, report);
                Assert.NotNull(d);
                var payload = HMaestroVirtualController.SonyForwardPayload(d.Fields, d.RawBytes, DeclaredSize(profileId), d.CrcValid);
                Assert.NotNull(payload);
                Assert.Equal(47, payload.Length);
                Assert.Equal(State(), payload);
            }
        }

        /// <summary>A checksum the decoder compared and found wrong keeps
        /// the frame from the forward, as it keeps it from the motors.</summary>
        [Theory]
        [MemberData(nameof(Profiles))]
        public void TheForward_SkipsABrokenChecksum(string profileId)
        {
            foreach (var report in new[] { TagFramed(State()), Carrier32(State()) })
            {
                report[report.Length - 1] ^= 0xFF;
                var d = Decode(profileId, report);
                Assert.NotNull(d);
                Assert.Null(HMaestroVirtualController.SonyForwardPayload(d.Fields, d.RawBytes, DeclaredSize(profileId), d.CrcValid));
            }
        }

        /// <summary>A carried state packet with every rumble bit clear,
        /// validFlag0 bits 0 and 1 and validFlag2 bit 2, is the DualSense's
        /// release (#434): the motors stop whatever the motor bytes hold.
        /// The DualShock 4 rule keeps the motors instead.</summary>
        [Theory]
        [MemberData(nameof(Profiles))]
        public void ACarriedStateWithEveryRumbleBitClear_IsTheRelease(string profileId)
        {
            var state = State();
            state[0] = 0x00;
            foreach (var report in new[] { Carrier32(state), Carrier36(state) })
            {
                var d = Decode(profileId, report);
                Assert.NotNull(d);
                Assert.Equal(0x00, Byte(d, "validFlag0"));
                Assert.Equal(0x00, Byte(d, "validFlag2"));
                Assert.Equal(0x80, Byte(d, "rightMotor"));
                Assert.Equal(0x40, Byte(d, "leftMotor"));
                bool frameValid = HMaestroVirtualController.SonyFrameValid(d.RawBytes, DeclaredSize(profileId), d.CrcValid);
                bool motorsValid = frameValid && HMaestroVirtualController.SonyRumbleClaimed(
                    d.Fields["validFlag0"], 0x03, d.Fields["validFlag2"]);
                Assert.True(frameValid);
                Assert.False(motorsValid);
                Assert.True(HMaestroVirtualController.SonyRumbleReleased(true, frameValid, motorsValid));
                Assert.False(HMaestroVirtualController.SonyRumbleReleased(false, frameValid, motorsValid));
            }
        }

        /// <summary>A carrier with no state packet, haptics alone, raises
        /// nothing, so the gate is never asked and the motors keep what
        /// they had.</summary>
        [Theory]
        [MemberData(nameof(Profiles))]
        public void ACarrierWithoutAStatePacket_DecodesNothing(string profileId)
            => Assert.Null(Decode(profileId, HapticsOnly32()));

        // ── The new device paths ───────────────────────────────────────

        private static AncestryHop Hop(string id, params string[] hardwareIds) => new(id, hardwareIds, null);

        /// <summary>Since 2.4.2 a Bluetooth profile's path carries its
        /// transport's marker, and PadForge still knows the pad as its own
        /// by the HIDMaestro hardware IDs on the child and the node above
        /// it. The two walks are what Windows' device tree showed while
        /// HIDMaestro's test app ran a virtual dualsense-bt and
        /// xbox-series-xs-bt on 2026-11-30. A real Bluetooth DualSense's
        /// child carries the very same segment and is not one.</summary>
        [Fact]
        public void TheNewBluetoothPaths_StillNameHidMaestrosPads()
        {
            var dualSense = new[]
            {
                Hop(@"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\1&74102611&0&0000",
                    @"HID\VID_054C&PID_0CE6", @"HID\HIDMaestro",
                    @"HID\{00001124-0000-1000-8000-00805f9b34fb}_VID&0002054c_PID&0ce6", "HID_DEVICE"),
                Hop(@"ROOT\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\HM_0000",
                    @"root\VID_054C&PID_0CE6", @"root\HIDMaestro",
                    @"BTHENUM\{00001124-0000-1000-8000-00805f9b34fb}_VID&0002054c_PID&0ce6"),
            };
            var xboxSeries = new[]
            {
                Hop(@"HID\{00001812-0000-1000-8000-00805F9B34FB}&DEV&VID_045E&PID_0B13&REV_0523&000000000000&IG_00\1&74102611&0&0000",
                    @"HID\VID_045E&PID_0B13&IG_00", @"HID\HIDMaestroGamepad", @"HID\HIDMaestro", "HID_DEVICE"),
                Hop(@"SWD\{00001812-0000-1000-8000-00805F9B34FB}&DEV&VID_045E&PID_0B13&REV_0523&000000000000&IG_00\HM_0000",
                    @"root\VID_045E&PID_0B13&IG_00", @"root\HIDMaestroGamepad", @"root\HIDMaestro"),
            };
            var realDualSense = new[]
            {
                Hop(@"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\A&32928F16&A&0000",
                    @"HID\{00001124-0000-1000-8000-00805f9b34fb}_VID&0002054c_PID&0ce6", "HID_DEVICE"),
                Hop(@"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\9&1479B2EE&0&0C275670ABDA_C00000000",
                    @"BTHENUM\{00001124-0000-1000-8000-00805f9b34fb}_VID&0002054c_PID&0ce6"),
                Hop(@"BTH\MS_BTHBRB\8&23B5FAB&1&1", @"BTH\MS_BTHBRB"),
            };

            Assert.Equal(UsbipAncestry.HidMaestroNode, HidMaestroAncestry.Classify(dualSense));
            Assert.Equal(UsbipAncestry.HidMaestroNode, HidMaestroAncestry.Classify(xboxSeries));
            Assert.True(HidMaestroAncestry.IsHidMaestroWalk(dualSense, () => false));
            Assert.True(HidMaestroAncestry.IsHidMaestroWalk(xboxSeries, () => false));
            Assert.Equal(UsbipAncestry.None, HidMaestroAncestry.Classify(realDualSense));
            Assert.False(HidMaestroAncestry.IsHidMaestroWalk(realDualSense, () => false));
        }
    }
}
