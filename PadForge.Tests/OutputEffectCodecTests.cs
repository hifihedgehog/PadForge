using PadForge.Engine;
using PadForge.Engine.RemoteLink;

namespace PadForge.Tests
{
    public class OutputEffectCodecTests
    {
        [Fact]
        public void SonyEffectRoundTripsVerbatim()
        {
            var payload = new byte[47];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 3 + 1);
            byte[] wire = OutputEffectCodec.EncodeSonyEffect(payload);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            Assert.Equal(OutputEffectCodec.Kind.SonyEffect, e.Kind);
            Assert.Equal(payload, e.SonyBody);
        }

        [Fact]
        public void Ds4LengthSonyEffectRoundTrips()
        {
            var payload = new byte[31];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(0xFF - i);
            byte[] wire = OutputEffectCodec.EncodeSonyEffect(payload);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            Assert.Equal(payload, e.SonyBody);
        }

        [Fact]
        public void VibrationScalarRoundTrips()
        {
            var v = new Vibration
            {
                LeftMotorSpeed = 0x1234,
                RightMotorSpeed = 0xABCD,
                LeftTriggerMotorSpeed = 0x00FF,
                RightTriggerMotorSpeed = 0xFF00,
                DeviceGain = 200,
            };
            byte[] wire = OutputEffectCodec.EncodeVibration(v);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            Assert.Equal(OutputEffectCodec.Kind.Vibration, e.Kind);
            Assert.Equal(0x1234, e.Vibration.LeftMotorSpeed);
            Assert.Equal(0xABCD, e.Vibration.RightMotorSpeed);
            Assert.Equal(0x00FF, e.Vibration.LeftTriggerMotorSpeed);
            Assert.Equal(0xFF00, e.Vibration.RightTriggerMotorSpeed);
            Assert.Equal(200, e.Vibration.DeviceGain);
            Assert.False(e.Vibration.HasDirectionalData);
            Assert.False(e.Vibration.HasConditionData);
        }

        [Fact]
        public void VibrationDirectionalAndConditionRoundTrips()
        {
            var v = new Vibration
            {
                LeftMotorSpeed = 10, RightMotorSpeed = 20,
                HasDirectionalData = true,
                EffectType = 4,
                SignedMagnitude = -7000,
                Direction = 16384,
                Period = 250,
                DeviceGain = 128,
                HasConditionData = true,
                ConditionAxisCount = 1,
                ConditionAxes = new[]
                {
                    new ConditionAxisData
                    {
                        PositiveCoefficient = 5000, NegativeCoefficient = -5000,
                        Offset = -1000, DeadBand = 200,
                        PositiveSaturation = 9000, NegativeSaturation = 8000,
                    },
                },
            };
            byte[] wire = OutputEffectCodec.EncodeVibration(v);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            var d = e.Vibration;
            Assert.True(d.HasDirectionalData);
            Assert.Equal(4u, d.EffectType);
            Assert.Equal(-7000, d.SignedMagnitude);
            Assert.Equal(16384, d.Direction);
            Assert.Equal(250u, d.Period);
            Assert.True(d.HasConditionData);
            Assert.Equal(1, d.ConditionAxisCount);
            Assert.Equal(5000, d.ConditionAxes[0].PositiveCoefficient);
            Assert.Equal(-5000, d.ConditionAxes[0].NegativeCoefficient);
            Assert.Equal(-1000, d.ConditionAxes[0].Offset);
            Assert.Equal(9000u, d.ConditionAxes[0].PositiveSaturation);
        }

        [Fact]
        public void WheelRoundTripsWithItsRangeLeftToTheWheel()
        {
            foreach (bool left in new[] { false, true })
            {
                byte[] wire = OutputEffectCodec.EncodeWheel(
                    hasCond: false, dir: true, force: 100, peak: 0, ac: 0, effect: 0, period: 0,
                    pc: 0, nc: 0, off: 0, db: 0, ps: 0, ns: 0, condGain: 100,
                    rangeDeg: 540, ledMask: 0, ledValid: false, rangeLeftToWheel: left);
                // Bit 3 is new, and bits 0 to 2 keep their meaning, so an owner
                // that reads only those still finds the range and sets it.
                Assert.Equal(left ? 0x0A : 0x02, wire[1]);
                Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
                Assert.Equal(left, e.Wheel.RangeLeftToWheel);
                Assert.Equal(540, e.Wheel.RangeDeg);
                Assert.True(e.Wheel.Dir);
                Assert.False(e.Wheel.HasCond);
                Assert.False(e.Wheel.LedValid);
            }
        }

        [Fact]
        public void WheelRoundTrips()
        {
            byte[] wire = OutputEffectCodec.EncodeWheel(
                hasCond: true, dir: false, force: -12345, peak: 9000, ac: 0xC000, effect: 8, period: 33,
                pc: 4000, nc: -3000, off: 500, db: 100, ps: 7000, ns: 6000, condGain: 75,
                rangeDeg: 900, ledMask: 0x1FF, ledValid: true);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            Assert.Equal(OutputEffectCodec.Kind.Wheel, e.Kind);
            var w = e.Wheel;
            Assert.True(w.HasCond);
            Assert.False(w.Dir);
            Assert.True(w.LedValid);
            Assert.Equal(-12345, w.Force);
            Assert.Equal(9000, w.Peak);
            Assert.Equal(0xC000, w.Ac);
            Assert.Equal(8u, w.Effect);
            Assert.Equal(33, w.Period);
            Assert.Equal(4000, w.Pc);
            Assert.Equal(-3000, w.Nc);
            Assert.Equal(500, w.Off);
            Assert.Equal(75, w.CondGain);
            Assert.Equal(900, w.RangeDeg);
            Assert.Equal(0x1FF, w.LedMask);
        }

        [Fact]
        public void PlayerIndexRoundTrips()
        {
            byte[] wire = OutputEffectCodec.EncodePlayerIndex(3);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            Assert.Equal(OutputEffectCodec.Kind.PlayerIndex, e.Kind);
            Assert.Equal(3, e.PlayerIndex);
        }

        [Fact]
        public void VibrationImpulseTriggersSurviveAlongsideDirectional()
        {
            // GAP 3 wire pin: the relayed Vibration must carry all FOUR channels
            // (large / small / LT / RT) so the owner can drive an Xbox impulse
            // pad's trigger motors. The four must survive with a directional
            // payload present, since that's what an FFB game frame looks like.
            var v = new Vibration
            {
                LeftMotorSpeed = 0x1111,
                RightMotorSpeed = 0x2222,
                LeftTriggerMotorSpeed = 0x3333,
                RightTriggerMotorSpeed = 0x4444,
                HasDirectionalData = true,
                EffectType = 2,
                SignedMagnitude = 6000,
                Direction = 8192,
                Period = 100,
            };
            byte[] wire = OutputEffectCodec.EncodeVibration(v);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            var d = e.Vibration;
            Assert.Equal(0x1111, d.LeftMotorSpeed);
            Assert.Equal(0x2222, d.RightMotorSpeed);
            Assert.Equal(0x3333, d.LeftTriggerMotorSpeed);
            Assert.Equal(0x4444, d.RightTriggerMotorSpeed);
            Assert.True(d.HasDirectionalData);
            Assert.Equal(8192, d.Direction);
        }

        /// <summary>A wave's phase and its offset ride behind everything else
        /// in both frames. The frame up to them is the one an owner from
        /// before reads, and a wave with neither makes that frame
        /// alone.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AWavesPhaseAndOffsetAreTheLastTail(bool behindTheOthers)
        {
            WavePlacement sent = new(35999, 123456, -10000), got = new(35999, 0, -10000), none = new(0, 123456);
            var falcon = behindTheOthers ? new OutputEffectCodec.FalconTail(true, 1, 2, 3, 4, 5, 6, 7, 8, 90, 100) : (OutputEffectCodec.FalconTail?)null;
            var centering = behindTheOthers ? new OutputEffectCodec.CenteringTail(100, 200, 300, 400, 500, 600) : default;
            byte[] Vibrates(WavePlacement placement)
            {
                var wave = new ForceEffect(FfbEffectTypes.Sine, 5000, 8192, 100, placement);
                var v = new Vibration
                {
                    HasDirectionalData = true, EffectType = wave.EffectType, SignedMagnitude = wave.SignedMagnitude,
                    Direction = wave.Direction, Period = wave.Period, WavePlacement = placement, HasConditionData = behindTheOthers,
                };
                if (behindTheOthers)
                {
                    v.ConditionAxisCount = 1;
                    v.ConditionAxes = new[] { new ConditionAxisData { PositiveCoefficient = 4000 } };
                    v.Beside = new WheelEffects(FfbEffectTypes.Spring, default, wave);
                }
                return OutputEffectCodec.EncodeVibration(v, falcon);
            }
            byte[] Steers(WavePlacement placement) => OutputEffectCodec.EncodeWheel(false, true, 0, 16383, 0, FfbEffectTypes.Sine, 100,
                0, 0, 0, 0, 0, 0, 100, 540, 0, false, centering: centering, placement: placement);
            static OutputEffectCodec.OutputEffect Read(byte[] bytes)
            {
                Assert.True(OutputEffectCodec.TryDecode(bytes, out var effect));
                return effect;
            }

            byte[] with = Vibrates(sent), plain = Vibrates(none);
            Assert.Equal(plain, with[..^5]);
            Assert.Equal(got, Read(with).Vibration.WavePlacement);
            Assert.Equal(behindTheOthers ? got : default, Read(with).Vibration.Beside.Force.WavePlacement);
            Assert.Equal(falcon, Read(with).Falcon);
            Assert.Equal(default, Read(plain).Vibration.WavePlacement);
            Assert.Equal(default, Read(with[..^1]).Vibration.WavePlacement);

            (with, plain) = (Steers(sent), Steers(none));
            Assert.Equal(plain, with[..^5]);
            Assert.Equal(got, Read(with).Wheel.Placement);
            Assert.Equal(centering, Read(with).Wheel.Centering);
            Assert.Equal(default, Read(plain).Wheel.Placement);
            Assert.Equal(default, Read(with[..^1]).Wheel.Placement);
        }

        /// <summary>The wave behind a wheel frame's level rides last of all. The
        /// frame up to it is the one an owner from before reads, whole and with
        /// the same level. A frame cut short in it, and one whose wave has no
        /// period or no shape, has none.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheWaveBehindALevelIsTheLastTail(bool behindTheOthers)
        {
            var centering = behindTheOthers ? new OutputEffectCodec.CenteringTail(100, 200, 300, 400, 500, 600) : default;
            var placement = behindTheOthers ? new WavePlacement(9000, 0, 100) : default;
            byte[] Steers(WheelWave wave) => OutputEffectCodec.EncodeWheel(false, true, -1234, 0, 0, FfbEffectTypes.Sine, 100,
                0, 0, 0, 0, 0, 0, 100, 540, 0, false, centering: centering, placement: placement, wave: wave);
            static OutputEffectCodec.WheelFrame Read(byte[] bytes)
            {
                Assert.True(OutputEffectCodec.TryDecode(bytes, out var effect));
                return effect.Wheel;
            }
            WheelWave sent = new(-32000, FfbEffectTypes.SawDown, 70000, new WavePlacement(35999, 123456, -9830));

            byte[] with = Steers(sent), plain = Steers(default);
            Assert.Equal(plain, with[..^12]);
            Assert.Equal(sent with { Placement = sent.Placement with { At = 0 } }, Read(with).Wave);
            Assert.Equal((-1234, centering, placement), ((int)Read(with).Force, Read(with).Centering, Read(with).Placement));
            Assert.Equal((-1234, centering, placement), ((int)Read(plain).Force, Read(plain).Centering, Read(plain).Placement));
            foreach (byte[] none in new[] { plain, with[..^1], Steers(sent with { Period = 0 }), Steers(sent with { EffectType = FfbEffectTypes.Const }) })
                Assert.Equal(default, Read(none).Wave);
            if (behindTheOthers) Assert.Equal(OutputEffectCodec.WheelFrameMax, with.Length);
        }

        /// <summary>The longest vibration frame there is: two axes, a Falcon's
        /// settings, the force beside a condition effect and its wave. It fills
        /// the buffer the poll writes it into, and each value stands where a PC
        /// with an older version reads it.</summary>
        [Fact]
        public void TheLongestVibrationFrame_FillsItsBuffer()
        {
            var vibration = new Vibration
            {
                LeftMotorSpeed = 0x1122, RightMotorSpeed = 0x3344, LeftTriggerMotorSpeed = 0x5566, RightTriggerMotorSpeed = 0x7788,
                HasDirectionalData = true, HasConditionData = true, EffectType = FfbEffectTypes.Spring, SignedMagnitude = -1234,
                Direction = 9000, Period = 250, DeviceGain = 200, ConditionAxisCount = 2,
                ConditionAxes =
                [
                    new() { PositiveCoefficient = 4000, NegativeCoefficient = -3000, Offset = 500, DeadBand = 100, PositiveSaturation = 9000, NegativeSaturation = 8000 },
                    new() { PositiveCoefficient = 5000, NegativeCoefficient = -2000, Offset = -700, DeadBand = 200, PositiveSaturation = 7000, NegativeSaturation = 6000 },
                ],
                Beside = new WheelEffects(FfbEffectTypes.Spring, default, new ForceEffect(FfbEffectTypes.Sine, -2500, 18000, 120, new WavePlacement(9000, 0, -1500))),
            };
            byte[] frame = OutputEffectCodec.EncodeVibration(vibration, new OutputEffectCodec.FalconTail(true, 2, 3, 4, 5, 6, 7, 8, 9, 123, 95));
            Assert.Equal(OutputEffectCodec.VibrationFrameMax, frame.Length);
            Assert.Equal("02221144336655887703080000002EFB2823FA000000C802"
                + "A00F48F4F4016400000028230000401F0000" + "881330F844FDC8000000581B000070170000"
                + "FA0102030405060708097B005F" + "F008043CF6504678000000" + "F1282324FA", Convert.ToHexString(frame));
        }

        [Fact]
        public void GuideLedRoundTrips()
        {
            byte[] wire = OutputEffectCodec.EncodeGuideLed(35);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            Assert.Equal(OutputEffectCodec.Kind.GuideLed, e.Kind);
            Assert.Equal(35, e.GuideLedPercent);
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(100, 100)]
        [InlineData(250, 100)]   // encode clamps above 100
        [InlineData(-7, 0)]      // encode clamps below 0
        public void GuideLedPercentClampsOnEncode(int input, int expected)
        {
            byte[] wire = OutputEffectCodec.EncodeGuideLed(input);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            Assert.Equal(expected, e.GuideLedPercent);
        }

        [Fact]
        public void GuideLedOutOfRangeByteClampsOnDecode()
        {
            // A hand-framed percent above 100 (e.g. a future/garbled sender)
            // decodes to the 100 ceiling rather than an out-of-range value.
            Assert.True(OutputEffectCodec.TryDecode(
                new byte[] { (byte)OutputEffectCodec.Kind.GuideLed, 200 }, out var e));
            Assert.Equal(OutputEffectCodec.Kind.GuideLed, e.Kind);
            Assert.Equal(100, e.GuideLedPercent);
        }

        [Fact]
        public void LightRoundTrips()
        {
            byte[] wire = OutputEffectCodec.EncodeLight(10, 20, 30);
            Assert.True(OutputEffectCodec.TryDecode(wire, out var e));
            Assert.Equal(OutputEffectCodec.Kind.Light, e.Kind);
            Assert.Equal(((byte)10, (byte)20, (byte)30), e.Light);
        }

        [Theory]
        [InlineData(new byte[0])]               // empty
        [InlineData(new byte[] { 99 })]         // unknown kind
        [InlineData(new byte[] { 1 })]          // SonyEffect with no body
        [InlineData(new byte[] { 2, 0, 0 })]    // Vibration truncated
        [InlineData(new byte[] { 3, 0, 0 })]    // Wheel truncated
        [InlineData(new byte[] { 5 })]          // PlayerIndex with no number
        [InlineData(new byte[] { 6 })]          // GuideLed with no percent byte
        [InlineData(new byte[] { 7, 1, 2 })]    // Light with no blue
        public void MalformedFramesFailClosed(byte[] wire)
        {
            Assert.False(OutputEffectCodec.TryDecode(wire, out var e));
            Assert.Equal(default, e.Kind);
        }

        [Fact]
        public void OversizedSonyEffectRejected()
        {
            byte[] wire = new byte[1 + 512];
            wire[0] = (byte)OutputEffectCodec.Kind.SonyEffect;
            Assert.False(OutputEffectCodec.TryDecode(wire, out _));
        }
    }
}
