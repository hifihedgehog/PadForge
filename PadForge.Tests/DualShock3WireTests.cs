using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The plain DualShock 3 (SIXAXIS) preset's frames through HIDMaestro's
    /// own encoder. Each state is the one PadForge hands HIDMaestro for a
    /// PlayStation slot on the preset (the extended SubmitGamepadState Step 5
    /// calls when no Sony packer exists), and the report is what
    /// VendorBlobCodec.EncodeInput makes of it, run as
    /// HMController.SubmitStateCore runs it for an always-armed profile. The
    /// expected bytes are profiles/sony/dualshock-3.json's at HIDMaestro
    /// 2.4.1: report 0x01, button masks at bytes 2 to 4, sticks at 6 to 9,
    /// pressure at 14 to 17 and 20 to 25, L2 and R2 at 18 and 19, and
    /// big-endian 10-bit motion at 41 to 48 (center 512, 113 counts per g
    /// from 8192, 123 counts per 90 degrees a second from 1440).
    /// </summary>
    public class DualShock3WireTests
    {
        private const string Id = "dualshock-3";
        private const BindingFlags Any =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static readonly Assembly Sdk = typeof(HMContext).Assembly;

        private sealed class Recorder : IHMaestroSubmitTarget
        {
            private readonly List<HMGamepadState> _states = new();

            public void SubmitState(in HMGamepadState state)
            {
                var copy = state;
                copy.Axes = state.Axes == null ? null : new Dictionary<HMAxis, float>(state.Axes);
                lock (_states) _states.Add(copy);
            }

            public void SubmitRawReport(ReadOnlySpan<byte> report) { }
            public void SubmitRawExtendedReport(ReadOnlySpan<byte> report) { }

            public HMGamepadState Last(int count)
            {
                long until = Environment.TickCount64 + 5000;
                while (true)
                {
                    lock (_states)
                        if (_states.Count >= count) return _states[count - 1];
                    if (Environment.TickCount64 > until) throw new TimeoutException("no frame reached HIDMaestro");
                    Thread.Sleep(1);
                }
            }
        }

        private static HMProfile Profile()
            => HMaestroProfileCatalog.AllProfiles.Single(p => p.Id == Id);

        private readonly record struct Frame(Gamepad Pad, MotionSnapshot Motion, ButtonPressureState Pressure);

        /// <summary>Each frame through PadForge's own builder, then
        /// HIDMaestro's encoder: the reports, in order.</summary>
        private static List<byte[]> Reports(params Frame[] frames)
        {
            Assert.Null(SonyReportPackers.ForProfile(Id));
            var recorder = new Recorder();
            var shell = (HMContext)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(HMContext));
            var vc = new HMaestroVirtualController(shell, Profile(), VirtualControllerType.PlayStation)
            {
                CreateControllerSeam = (p, key) => null,
                SubmitTargetSeam = () => recorder,
            };
            vc.Connect();
            var reports = new List<byte[]>();
            try
            {
                for (int i = 0; i < frames.Length; i++)
                {
                    vc.SubmitGamepadState(frames[i].Pad, default(TouchpadState), frames[i].Motion, 100, false, frames[i].Pressure);
                    reports.Add(Encode(recorder.Last(i + 1)));
                }
            }
            finally
            {
                vc.Dispose();
            }
            return reports;
        }

        private static byte[] Report(Frame frame) => Reports(frame)[0];

        private static byte[] Report(Gamepad pad) => Report(new Frame(pad, default, default));

        /// <summary>HIDMaestro's encode of one state for this profile: the
        /// six slots HMController.ResolveSimpleSlots resolves (the declared
        /// sticks, and the triggers on the axes its ResolveCanonicalAxis reads
        /// from the axisMap, through ResolveTrigger), then
        /// VendorBlobCodec.EncodeInput on the profile's extendedReport.</summary>
        private static byte[] Encode(HMGamepadState s)
        {
            var p = Profile();
            double Axis(HMAxis a) =>
                s.Axes != null && s.Axes.TryGetValue(a, out float v) ? Math.Clamp(v, 0f, 1f) : 0.5;
            var sticks = p.Sticks;
            Assert.Equal(2, sticks.Count);
            var controller = Sdk.GetType("HIDMaestro.HMController", true);
            var canonical = controller.GetMethod("ResolveCanonicalAxis", Any);
            var trigger = controller.GetMethod("ResolveTrigger", Any);
            Assert.NotNull(canonical);
            Assert.NotNull(trigger);
            var lt = (HMAxis)canonical.Invoke(null, new object[] { p.AxisMap, "lefttrigger", HMAxis.Z });
            var rt = (HMAxis)canonical.Invoke(null, new object[] { p.AxisMap, "righttrigger", HMAxis.Rz });
            float ltv = (float)(double)trigger.Invoke(null, new object[] { s.Axes, p.Triggers, 0, lt });
            float rtv = (float)(double)trigger.Invoke(null, new object[] { s.Axes, p.Triggers, 1, rt });

            var codec = Sdk.GetType("HIDMaestro.Internal.VendorBlobCodec", true);
            object counters = Activator.CreateInstance(codec.GetNestedType("EncoderState", Any));
            var spec = p.ExtendedReport;
            Assert.NotNull(spec);
            Assert.True(spec!.AlwaysArmed);
            var report = new byte[spec.Size];
            codec.GetMethod("EncodeInput", Any).Invoke(null, new object[]
            {
                spec, s,
                (float)Axis(sticks[0].XAxis), (float)Axis(sticks[0].YAxis),
                (float)Axis(sticks[1].XAxis), (float)Axis(sticks[1].YAxis),
                ltv, rtv,
                report, counters,
            });
            return report;
        }

        // ── The profile's own wire table (dualshock-3.json, HIDMaestro 2.4.1) ──

        /// <summary>Each Gamepad button, the mask bit its DS3 button has, and
        /// its pressure byte (-1 for none).</summary>
        public static IEnumerable<object[]> Buttons() => new[]
        {
            new object[] { Gamepad.BACK, 2, 0, -1 },
            new object[] { Gamepad.LEFT_THUMB, 2, 1, -1 },
            new object[] { Gamepad.RIGHT_THUMB, 2, 2, -1 },
            new object[] { Gamepad.START, 2, 3, -1 },
            new object[] { Gamepad.DPAD_UP, 2, 4, 14 },
            new object[] { Gamepad.DPAD_RIGHT, 2, 5, 15 },
            new object[] { Gamepad.DPAD_DOWN, 2, 6, 16 },
            new object[] { Gamepad.DPAD_LEFT, 2, 7, 17 },
            new object[] { Gamepad.LEFT_SHOULDER, 3, 2, 20 },
            new object[] { Gamepad.RIGHT_SHOULDER, 3, 3, 21 },
            new object[] { Gamepad.Y, 3, 4, 22 },
            new object[] { Gamepad.B, 3, 5, 23 },
            new object[] { Gamepad.A, 3, 6, 24 },
            new object[] { Gamepad.X, 3, 7, 25 },
            new object[] { Gamepad.GUIDE, 4, 0, -1 },
        };

        private static readonly int[] PressureBytes = { 14, 15, 16, 17, 20, 21, 22, 23, 24, 25 };

        /// <summary>The bits set in the three button bytes, as (byte, bit).</summary>
        private static List<(int, int)> MaskBits(byte[] r)
        {
            var bits = new List<(int, int)>();
            for (int at = 2; at <= 4; at++)
                for (int bit = 0; bit < 8; bit++)
                    if ((r[at] & (1 << bit)) != 0) bits.Add((at, bit));
            return bits;
        }

        private static int Be10(byte[] r, int at) => (r[at] << 8) | r[at + 1];

        /// <summary>The table above is the profile's: its masks name the
        /// same bits, its pressure fields sit on the same bytes, and its
        /// triggers and motion fields where the expectations below read
        /// them.</summary>
        [Fact]
        public void TheWireTableIsTheProfiles()
        {
            var spec = Profile().ExtendedReport!;
            Assert.Equal((byte)0x01, spec.ReportIdByte);
            Assert.Equal(49, spec.Size);
            var masks = spec.Fields.Where(f => f.Type == "button-mask").ToDictionary(f => f.Byte ?? -1, f => f.Buttons);
            Assert.Equal(new[] { "Back", "LeftStick", "RightStick", "Start", "DPAD_UP", "DPAD_RIGHT", "DPAD_DOWN", "DPAD_LEFT" }, masks[2]);
            Assert.Equal(new[] { "LT_DIGITAL", "RT_DIGITAL", "LeftBumper", "RightBumper", "Y", "B", "A", "X" }, masks[3]);
            Assert.Equal(new[] { "Guide" }, masks[4]);
            Assert.Equal(PressureBytes, spec.Fields.Where(f => f.Type == "uint8-pressure").Select(f => f.Byte ?? -1).OrderBy(b => b));
            var bySemantic = spec.Fields.Where(f => f.Semantic != null).ToDictionary(f => f.Semantic!, f => f);
            Assert.Equal(18, bySemantic["leftTrigger"].Byte);
            Assert.Equal(19, bySemantic["rightTrigger"].Byte);
            Assert.Equal(new[] { 41, 43, 45, 47 }, new[] { "accelX", "accelZ", "accelY", "gyroYaw" }.Select(n => bySemantic[n].Byte ?? -1));
        }

        /// <summary>A slot at rest sends report 0x01 pressing nothing: every
        /// mask bit clear, the sticks at 128, the triggers and every pressure
        /// byte 0, and each motion word at its center, 0x0200.</summary>
        [Fact]
        public void ARestingSlotPressesNothing()
        {
            var r = Report(default(Gamepad));
            Assert.Equal(0x01, r[0]);
            Assert.Empty(MaskBits(r));
            Assert.Equal(new byte[] { 128, 128, 128, 128 }, r[6..10]);
            Assert.Equal((0, 0), (r[18], r[19]));
            Assert.All(PressureBytes, at => Assert.Equal(0, r[at]));
            foreach (int at in new[] { 41, 43, 45, 47 }) Assert.Equal(512, Be10(r, at));
        }

        /// <summary>Each button alone sets its own bit and no other, and a
        /// button with a pressure byte sends it at 255 when the slot carries
        /// no pressure for it, every other pressure byte 0.</summary>
        [Theory]
        [MemberData(nameof(Buttons))]
        public void EachButtonReachesItsOwnBitAlone(ushort button, int at, int bit, int pressureAt)
        {
            var r = Report(new Gamepad { Buttons = button });
            Assert.Equal(new[] { (at, bit) }, MaskBits(r));
            foreach (int p in PressureBytes) Assert.Equal(p == pressureAt ? 255 : 0, r[p]);
            Assert.Equal((0, 0), (r[18], r[19]));
        }

        /// <summary>L2 and R2 go out analog at bytes 18 and 19, each with its
        /// digital bit (byte 3 bits 0 and 1) while above zero.</summary>
        [Fact]
        public void BothTriggersReachTheirBytesAndBits()
        {
            var reports = Reports(
                new Frame(new Gamepad { LeftTrigger = 65535 }, default, default),
                new Frame(new Gamepad { RightTrigger = 65535 }, default, default),
                new Frame(new Gamepad { LeftTrigger = 32768, RightTrigger = 13107 }, default, default));
            Assert.Equal((255, 0), (reports[0][18], reports[0][19]));
            Assert.Equal(new[] { (3, 0) }, MaskBits(reports[0]));
            Assert.Equal((0, 255), (reports[1][18], reports[1][19]));
            Assert.Equal(new[] { (3, 1) }, MaskBits(reports[1]));
            // 32768 of 65535 is 127.5 counts and a bit, 13107 is 51.
            Assert.Equal((128, 51), (reports[2][18], reports[2][19]));
            Assert.Equal(new[] { (3, 0), (3, 1) }, MaskBits(reports[2]));
        }

        /// <summary>The sticks reach bytes 6 to 9, Y down high as the DS3
        /// sends it.</summary>
        [Fact]
        public void TheSticksReachBytes6To9()
        {
            var r = Report(new Gamepad { ThumbLX = 32767, ThumbLY = 32767, ThumbRX = -32768, ThumbRY = -32768 });
            Assert.Equal(new byte[] { 255, 0, 0, 255 }, r[6..10]);
            Assert.Empty(MaskBits(r));
        }

        /// <summary>Each pressed button sends the pressure the slot gives it
        /// on its own byte: cross at 40 percent is 102 at byte 24. A pressure
        /// on a button the frame does not press sends nothing.</summary>
        [Fact]
        public void PressureReachesEachButtonsOwnByte()
        {
            ushort all = Gamepad.A | Gamepad.B | Gamepad.X | Gamepad.Y | Gamepad.LEFT_SHOULDER | Gamepad.RIGHT_SHOULDER;
            var pressure = new ButtonPressureState
            {
                ButtonA = 102, ButtonB = 20, ButtonX = 30, ButtonY = 40, LeftShoulder = 50, RightShoulder = 60,
                DPadUp = 70, DPadDown = 80, DPadLeft = 90, DPadRight = 100,
            };
            var reports = Reports(
                new Frame(new Gamepad { Buttons = (ushort)(all | Gamepad.DPAD_UP | Gamepad.DPAD_LEFT) }, default, pressure),
                new Frame(new Gamepad { Buttons = (ushort)(Gamepad.DPAD_DOWN | Gamepad.DPAD_RIGHT) }, default, pressure),
                new Frame(default(Gamepad), default, pressure));
            var r = reports[0];
            Assert.Equal(102, r[24]);  // cross
            Assert.Equal(20, r[23]);   // circle
            Assert.Equal(30, r[25]);   // square
            Assert.Equal(40, r[22]);   // triangle
            Assert.Equal(50, r[20]);   // L1
            Assert.Equal(60, r[21]);   // R1
            Assert.Equal(70, r[14]);   // up
            Assert.Equal(90, r[17]);   // left
            Assert.Equal((0, 0), (r[15], r[16]));
            Assert.Equal(100, reports[1][15]);  // right
            Assert.Equal(80, reports[1][16]);   // down
            Assert.All(PressureBytes, at => Assert.Equal(0, reports[2][at]));
        }

        /// <summary>The accelerometer and the yaw gyro reach bytes 41 to 48:
        /// 1 g is 8192 in HIDMaestro's state and 113 counts on the wire, 90
        /// degrees a second is 1440 and 123 counts, and Y, Z and yaw are
        /// inverted. Pitch and roll have no place in the report.</summary>
        [Fact]
        public void MotionReachesBytes41To48()
        {
            var motion = new MotionSnapshot
            {
                HasMotion = true, AccelX = 1f, AccelY = 0.5f, AccelZ = -1f,
                GyroYaw = 90f, GyroPitch = 45f, GyroRoll = -45f,
            };
            var r = Report(new Frame(default, motion, default));
            Assert.Equal(512 + 113, Be10(r, 41));  // accelX
            Assert.Equal(512 + 113, Be10(r, 43));  // accelZ, inverted
            Assert.Equal(512 - 57, Be10(r, 45));   // accelY, 56.5 away from zero, inverted
            Assert.Equal(512 - 123, Be10(r, 47));  // gyroYaw, inverted
            Assert.Empty(MaskBits(r));
        }
    }
}
