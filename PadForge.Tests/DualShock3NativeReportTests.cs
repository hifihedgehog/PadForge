using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The plain DualShock 3 (SIXAXIS) preset against HIDMaestro 2.4.1's
    /// dualshock-3 profile (HIDMaestro#78), which sends the native report
    /// 0x01 whole: each HMButton bit on its own DS3 button (buttonMap and the
    /// button masks of bytes 2 to 4), the hat as the D-pad buttons, and L2
    /// and R2 at bytes 18 and 19 from the trigger axes its axisMap names.
    /// Each test runs the frame PadForge builds for a PlayStation slot on the
    /// preset, the extended SubmitGamepadState Step 5 calls when no Sony
    /// packer exists, and reads what reached HIDMaestro.
    /// </summary>
    public class DualShock3NativeReportTests
    {
        private const string Id = "dualshock-3";

        private sealed class Recorder : IHMaestroSubmitTarget
        {
            private readonly List<(HMButton Buttons, HMHat Hat, Dictionary<HMAxis, float> Axes)> _states = new();

            public void SubmitState(in HMGamepadState state)
            {
                lock (_states)
                    _states.Add((state.Buttons, state.Hat,
                        state.Axes == null ? new Dictionary<HMAxis, float>() : new Dictionary<HMAxis, float>(state.Axes)));
            }

            public void SubmitRawReport(ReadOnlySpan<byte> report) { }
            public void SubmitRawExtendedReport(ReadOnlySpan<byte> report) { }

            public (HMButton Buttons, HMHat Hat, Dictionary<HMAxis, float> Axes) Last(int count)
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

        private static HMaestroVirtualController Connected(Recorder recorder)
        {
            var shell = (HMContext)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(HMContext));
            var vc = new HMaestroVirtualController(shell, Profile(), VirtualControllerType.PlayStation)
            {
                CreateControllerSeam = (p, key) => null,
                SubmitTargetSeam = () => recorder,
            };
            vc.Connect();
            return vc;
        }

        /// <summary>Submits each frame the way Step 5 does for a PlayStation
        /// slot with no packer, and gives back what HIDMaestro got.</summary>
        private static List<(HMButton Buttons, HMHat Hat, Dictionary<HMAxis, float> Axes)> Run(params Gamepad[] frames)
        {
            Assert.Null(SonyReportPackers.ForProfile(Id));
            var recorder = new Recorder();
            var vc = Connected(recorder);
            var got = new List<(HMButton, HMHat, Dictionary<HMAxis, float>)>();
            try
            {
                for (int i = 0; i < frames.Length; i++)
                {
                    vc.SubmitGamepadState(frames[i], default(TouchpadState), default(MotionSnapshot), 100, false,
                        default(PadForge.Engine.Common.ButtonPressureState));
                    got.Add(recorder.Last(i + 1));
                }
            }
            finally
            {
                vc.Dispose();
            }
            return got;
        }

        /// <summary>The names the profile's report puts in its button masks,
        /// by byte.</summary>
        private static Dictionary<int, List<string>> MaskButtons()
        {
            var spec = Profile().ExtendedReport;
            Assert.NotNull(spec);
            return spec!.Fields.Where(f => f.Type == "button-mask")
                .ToDictionary(f => f.Byte ?? -1, f => f.Buttons ?? new List<string>());
        }

        [Fact]
        public void TheProfileSendsReport01Whole_WithTheTriggersAtBytes18And19()
        {
            var spec = Profile().ExtendedReport;
            Assert.NotNull(spec);
            Assert.True(spec!.AlwaysArmed);
            Assert.Equal((byte)0x01, spec.ReportIdByte);
            Assert.Equal(49, spec.Size);
            var triggers = spec.Fields.Where(f => f.Type == "uint8-trigger").ToDictionary(f => f.Semantic!, f => f.Byte ?? -1);
            Assert.Equal(18, triggers["leftTrigger"]);
            Assert.Equal(19, triggers["rightTrigger"]);
            var masks = MaskButtons();
            Assert.Equal(new[] { "DPAD_UP", "DPAD_RIGHT", "DPAD_DOWN", "DPAD_LEFT" },
                masks[2].Where(n => n.StartsWith("DPAD_", StringComparison.Ordinal)));
        }

        public static IEnumerable<object[]> Buttons() => new[]
        {
            new object[] { Gamepad.A, HMButton.A, 14 },
            new object[] { Gamepad.B, HMButton.B, 13 },
            new object[] { Gamepad.X, HMButton.X, 15 },
            new object[] { Gamepad.Y, HMButton.Y, 12 },
            new object[] { Gamepad.LEFT_SHOULDER, HMButton.LeftBumper, 10 },
            new object[] { Gamepad.RIGHT_SHOULDER, HMButton.RightBumper, 11 },
            new object[] { Gamepad.BACK, HMButton.Back, 0 },
            new object[] { Gamepad.START, HMButton.Start, 3 },
            new object[] { Gamepad.LEFT_THUMB, HMButton.LeftStick, 1 },
            new object[] { Gamepad.RIGHT_THUMB, HMButton.RightStick, 2 },
            new object[] { Gamepad.GUIDE, HMButton.Guide, 16 },
        };

        /// <summary>Each button PadForge presses reaches HIDMaestro as its own
        /// HMButton bit alone, the report's button masks carry that bit by
        /// name, and the profile's buttonMap puts the bit on the DS3 button
        /// the profile's layout gives that role (Sony's order: Select 0, L3
        /// 1, R3 2, Start 3, L1 10, R1 11, triangle 12, circle 13, cross 14,
        /// square 15, PS 16).</summary>
        [Theory]
        [MemberData(nameof(Buttons))]
        public void EachButtonReachesItsOwnDs3Button(ushort xinput, HMButton bit, int ds3Button)
        {
            var frame = Run(new Gamepad { Buttons = xinput })[0];
            Assert.Equal(bit, frame.Buttons);
            Assert.Equal(HMHat.None, frame.Hat);
            // By value: HMButton names cross, circle and square as aliases
            // of A, B and X, which the profile's masks spell.
            Assert.Contains(MaskButtons().Values.SelectMany(names => names),
                name => Enum.TryParse<HMButton>(name, out var named) && named == bit);
            int index = System.Numerics.BitOperations.TrailingZeroCount((uint)bit);
            var map = Profile().ButtonMap;
            Assert.NotNull(map);
            Assert.Equal(ds3Button, map![index]);
        }

        [Fact]
        public void NoTwoButtonsShareADs3Button()
        {
            var map = Profile().ButtonMap!;
            var used = Buttons().Select(b => map[System.Numerics.BitOperations.TrailingZeroCount((uint)(HMButton)b[1])]).ToList();
            Assert.Equal(used.Count, used.Distinct().Count());
        }

        [Theory]
        [InlineData(Gamepad.DPAD_UP, HMHat.North)]
        [InlineData(Gamepad.DPAD_RIGHT, HMHat.East)]
        [InlineData(Gamepad.DPAD_DOWN, HMHat.South)]
        [InlineData(Gamepad.DPAD_LEFT, HMHat.West)]
        [InlineData(Gamepad.DPAD_UP | Gamepad.DPAD_RIGHT, HMHat.NorthEast)]
        [InlineData(Gamepad.DPAD_DOWN | Gamepad.DPAD_RIGHT, HMHat.SouthEast)]
        [InlineData(Gamepad.DPAD_DOWN | Gamepad.DPAD_LEFT, HMHat.SouthWest)]
        [InlineData(Gamepad.DPAD_UP | Gamepad.DPAD_LEFT, HMHat.NorthWest)]
        public void TheDPadRidesTheHat(ushort xinput, HMHat hat)
        {
            var frame = Run(new Gamepad { Buttons = xinput })[0];
            Assert.Equal(hat, frame.Hat);
            Assert.Equal(HMButton.None, frame.Buttons);
        }

        /// <summary>L2 and R2 land on the axes the axisMap names for the
        /// triggers, Rx and Ry, which no stick holds, so they are sent at bytes
        /// 18 and 19. The right stick keeps Z and Rz.</summary>
        [Fact]
        public void BothTriggersLandOnTheAxisMapsTriggerAxes()
        {
            var map = Profile().AxisMap!;
            Assert.Equal("leftTrigger", map["0x33"]);
            Assert.Equal("rightTrigger", map["0x34"]);
            Assert.DoesNotContain(Profile().Sticks, s => s.XAxis is HMAxis.Rx or HMAxis.Ry || s.YAxis is HMAxis.Rx or HMAxis.Ry);

            var frames = Run(
                new Gamepad(),
                new Gamepad { LeftTrigger = 65535 },
                new Gamepad { RightTrigger = 65535 },
                new Gamepad { LeftTrigger = 32768, RightTrigger = 16384, ThumbRX = 32767, ThumbRY = -32767 });

            Assert.Equal(0f, frames[0].Axes[HMAxis.Rx]);
            Assert.Equal(0f, frames[0].Axes[HMAxis.Ry]);
            Assert.Equal(1f, frames[1].Axes[HMAxis.Rx]);
            Assert.Equal(0f, frames[1].Axes[HMAxis.Ry]);
            Assert.Equal(0f, frames[2].Axes[HMAxis.Rx]);
            Assert.Equal(1f, frames[2].Axes[HMAxis.Ry]);
            Assert.Equal(32768 / 65535f, frames[3].Axes[HMAxis.Rx]);
            Assert.Equal(16384 / 65535f, frames[3].Axes[HMAxis.Ry]);
            // The right stick stays on its own axes, full right and full down.
            Assert.Equal(1f, frames[3].Axes[HMAxis.Z]);
            Assert.Equal(1f, frames[3].Axes[HMAxis.Rz]);
            // A trigger pull moves no stick axis.
            Assert.Equal(frames[0].Axes[HMAxis.Z], frames[1].Axes[HMAxis.Z]);
            Assert.Equal(frames[0].Axes[HMAxis.Rz], frames[2].Axes[HMAxis.Rz]);
        }
    }
}
