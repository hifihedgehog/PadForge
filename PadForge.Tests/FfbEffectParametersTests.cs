using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What a game sets for one effect beside its strength: the effect's own
    /// gain, its start delay, and where in its cycle a wave begins. Gain and
    /// delay ride in Set Effect, at bytes 10 and 8..9 of the layout
    /// HIDMaestro's descriptor declares, and the phase in Set Periodic, at
    /// 5..6 (HidDescriptorBuilder.cs, usages 0x52, 0xA7 and 0x71). A game that
    /// set its forces' strength with the gain got them in full, a delayed
    /// force started at once, and a wave began anywhere.
    /// </summary>
    public class FfbEffectParametersTests
    {
        private const byte Constant = 0x01, Ramp = 0x02, Sine = 0x04, Spring = 0x08, Damper = 0x09;
        private const int Endless = 0xFFFF;

        /// <summary>Set Effect in the 21-byte layout, to the side.</summary>
        private static byte[] SetEffect(byte type, byte gain = 255, int delay = 0, int duration = Endless, byte block = 1,
            ushort direction = 8192)
        {
            var report = new byte[21];
            report[0] = block;
            report[1] = type;
            BitConverter.GetBytes((ushort)duration).CopyTo(report, 2);
            BitConverter.GetBytes((ushort)delay).CopyTo(report, 8);
            report[10] = gain;
            BitConverter.GetBytes(direction).CopyTo(report, 13);
            return report;
        }

        /// <summary>An effect's own report: 8000 of 10000 for each kind, and
        /// for a condition effect a limit of 10000 on one side and none on
        /// the other.</summary>
        private static (byte Id, byte[] Data) Strength(byte type, byte block)
        {
            byte[] of(short value) => BitConverter.GetBytes(value);
            byte[] Join(params byte[][] parts)
            {
                var bytes = new System.Collections.Generic.List<byte> { block };
                foreach (var part in parts) bytes.AddRange(part);
                return bytes.ToArray();
            }
            return type switch
            {
                Constant => (0x15, Join(of(-8000))),
                Ramp => (0x16, Join(of(-8000), of(-8000))),
                Sine => (0x14, Join(of(8000), of(0), of(0), BitConverter.GetBytes(100u))),
                _ => (0x13, Join(new byte[1], of(500), of(8000), of(6000), of(10000), of(0), of(700))),
            };
        }

        private static HMaestroFfbDecoder Playing(byte type, byte[] setEffect, HMaestroFfbDecoder decoder = null)
        {
            decoder ??= new HMaestroFfbDecoder(null);
            decoder.OnHidOutput(0x11, setEffect);
            var (id, data) = Strength(type, setEffect[0]);
            decoder.OnHidOutput(id, data);
            decoder.OnHidOutput(0x1A, new byte[] { setEffect[0], 1, 1 });
            return decoder;
        }

        private static Vibration Now(HMaestroFfbDecoder decoder)
        {
            var vibration = new Vibration();
            decoder.Apply(vibration);
            return vibration;
        }

        private static FieldInfo Field(object of, string name)
            => of.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        /// <summary>The frame this many ms after the start: the start is
        /// moved back by that much.</summary>
        private static Vibration After(HMaestroFfbDecoder decoder, int ms)
        {
            var effect = ((IDictionary)Field(decoder, "_effects").GetValue(decoder))[(byte)1];
            Field(effect, "StartTicks").SetValue(effect, EffectClock.NowMs - ms);
            return Now(decoder);
        }

        [Theory]
        [InlineData(Constant, 255, -8000)]
        [InlineData(Constant, 128, -4015)]
        [InlineData(Constant, 1, -31)]
        [InlineData(Ramp, 128, -4015)]
        [InlineData(Sine, 255, 8000)]
        [InlineData(Sine, 128, 4015)]
        public void TheGainOfAForceScalesIt(byte type, byte gain, int expected)
        {
            var alone = Now(Playing(type, SetEffect(type, gain)));
            Assert.True(alone.HasDirectionalData);
            Assert.Equal(expected, alone.SignedMagnitude);

            // Beside a condition effect the wheel is told the force by itself.
            var beside = Now(Playing(Spring, SetEffect(Spring, block: 2), Playing(type, SetEffect(type, gain))));
            Assert.Equal(expected, beside.Beside.Force.SignedMagnitude);
        }

        /// <summary>The device's gain and the Overall Gain setting are not in
        /// the frame's magnitude. They multiply on top, where the force goes
        /// out.</summary>
        [Fact]
        public void TheDevicesGainAndTheOverallGainMultiplyOnTop()
        {
            var decoder = Playing(Constant, SetEffect(Constant, gain: 128));
            decoder.OnHidOutput(0x1D, new byte[] { 128 });
            var frame = Now(decoder);
            Assert.Equal(-4015, frame.SignedMagnitude);
            Assert.Equal(128, frame.DeviceGain);
            // 8000 x 128/255 x 128/255 x 50 percent, of 32767.
            Assert.InRange(ForceFeedbackState.ComputeWheelSteeringPeak(frame, 50), -3310, -3295);
        }

        [Theory]
        [InlineData(255, 8000, 6000, 10000)]
        [InlineData(128, 4015, 3011, 5020)]
        public void TheGainOfASpringScalesItsStrengthAndItsLimit(byte gain, int positive, int negative, int limit)
        {
            var frame = Now(Playing(Spring, SetEffect(Spring, gain)));
            Assert.Equal(positive, frame.SignedMagnitude);
            foreach (var axis in new[] { frame.ConditionAxes[0], frame.Beside.Conditions.Spring })
            {
                Assert.Equal((positive, negative), (axis.PositiveCoefficient, axis.NegativeCoefficient));
                Assert.Equal((uint)limit, axis.PositiveSaturation);
                // No limit stays none, and a place is no strength.
                Assert.Equal(0u, axis.NegativeSaturation);
                Assert.Equal((500, 700u), (axis.Offset, axis.DeadBand));
            }
        }

        /// <summary>A gain of 0 is an effect of no strength. The next one
        /// plays, and the wheel gets no empty spring.</summary>
        [Fact]
        public void AnEffectWithAGainOfZeroDoesNotPlay()
        {
            var silent = Now(Playing(Constant, SetEffect(Constant, gain: 0)));
            Assert.False(silent.HasDirectionalData);
            Assert.Equal((0, 0), (silent.LeftMotorSpeed, silent.RightMotorSpeed));

            var spring = Now(Playing(Spring, SetEffect(Spring, gain: 0)));
            Assert.False(spring.HasConditionData);

            var next = Now(Playing(Constant, SetEffect(Constant, gain: 1, block: 2), Playing(Sine, SetEffect(Sine, gain: 0))));
            Assert.Equal((uint)FfbEffectTypes.Const, next.EffectType);
        }

        /// <summary>What a game sends that leaves its strength to the
        /// magnitude: a gain of 10000, which arrives as 255. Then the gain
        /// changes nothing, and a report without the field is the same.</summary>
        [Theory]
        [InlineData(Constant)]
        [InlineData(Ramp)]
        [InlineData(Sine)]
        [InlineData(Spring)]
        [InlineData(Damper)]
        public void AnEffectAtFullGainAndWithoutADelayPlaysAsBefore(byte type)
        {
            var frame = Now(Playing(type, SetEffect(type)));
            bool force = type is Constant or Ramp;
            Assert.Equal(force ? -8000 : 8000, frame.SignedMagnitude);
            Assert.Equal((uint)type, frame.EffectType);
            Assert.Equal(8192, frame.Direction);
            Assert.Equal(type == Sine ? 100u : 0u, frame.Period);
            Assert.Equal((52427, 0), (frame.LeftMotorSpeed, frame.RightMotorSpeed));

            var narrow = Now(Playing(type, SetEffect(type)[..4]));
            Assert.Equal(frame.SignedMagnitude, narrow.SignedMagnitude);
        }

        /// <summary>The SideWinder Force Feedback 2's own report has 15 bytes,
        /// with the gain at 8 and the delay at 13..14
        /// (sidewinder-force-feedback-2.json).</summary>
        [Fact]
        public void TheSideWindersReportSaysTheSame()
        {
            var report = new byte[15];
            report[0] = 1;
            report[1] = Constant;
            report[2] = report[3] = 0xFF;
            report[8] = 128;
            report[10] = 4;
            BitConverter.GetBytes((ushort)30000).CopyTo(report, 13);
            var decoder = Playing(Constant, report);
            Assert.False(Now(decoder).HasDirectionalData);
            Assert.Equal(-4015, After(decoder, 31000).SignedMagnitude);
        }

        /// <summary>The SideWinder's report says where a force comes from in
        /// one byte, 0..255 for 0..360 degrees, at 11
        /// (sidewinder-force-feedback-2.json, usage 0x57 with the ordinals
        /// 0x0A:1 and 0x0A:2). Every force of a game came from the front.</summary>
        [Theory]
        [InlineData(0, 0, 0)]
        [InlineData(64, 8223, 32766)]     // from the right
        [InlineData(191, 24543, -32763)]  // from the left
        public void TheSideWindersForceComesFromWhereTheGameSaid(byte direction, int expected, int steering)
        {
            var report = new byte[15];
            report[0] = 1;
            report[1] = Sine;
            report[2] = report[3] = 0xFF;
            report[8] = 255;
            report[10] = 4;
            report[11] = direction;
            var decoder = new HMaestroFfbDecoder(null);
            decoder.OnHidOutput(0x11, report);
            decoder.OnHidOutput(0x14, new byte[] { 1, 0x10, 0x27, 0, 0, 0, 0, 100, 0, 0, 0 });
            decoder.OnHidOutput(0x1A, new byte[] { 1, 1, 1 });
            var frame = Now(decoder);
            Assert.Equal(expected, frame.Direction);
            Assert.InRange(ForceFeedbackState.ComputeWheelSteeringPeak(frame, 100), steering - 20, steering + 20);
        }

        /// <summary>The delay is silence, and the duration runs from its
        /// end.</summary>
        [Theory]
        [InlineData(0, false)]
        [InlineData(29000, false)]
        [InlineData(31000, true)]
        [InlineData(39000, true)]
        [InlineData(41000, false)]
        public void AForceStartsAfterItsDelay(int ms, bool plays)
        {
            foreach (byte type in new[] { Constant, Sine, Spring })
            {
                var frame = After(Playing(type, SetEffect(type, delay: 30000, duration: 10000)), ms);
                Assert.Equal(plays, frame.HasDirectionalData);
                Assert.Equal(plays && type == Spring, frame.HasConditionData);
                Assert.Equal(plays, frame.LeftMotorSpeed > 0);
            }
        }

        /// <summary>The envelope and a ramp start with the force, not with
        /// the delay.</summary>
        [Fact]
        public void AFadeInStartsAfterTheDelay()
        {
            var decoder = Playing(Constant, SetEffect(Constant, delay: 30000, duration: 40000));
            decoder.OnHidOutput(0x12, new byte[] { 1, 0, 0, 0, 0, 0x10, 0x27, 0, 0, 0, 0, 0, 0 });   // ten seconds in
            Assert.InRange(After(decoder, 35000).SignedMagnitude, -4400, -3600);
        }

        /// <summary>The force comes with the passing time and no further
        /// report.</summary>
        [Fact]
        public void ADelayedForceComesByItself()
        {
            var decoder = Playing(Constant, SetEffect(Constant, delay: 60));
            var frame = new Vibration();
            decoder.ApplyIfDue(frame);
            Assert.False(frame.HasDirectionalData);
            Thread.Sleep(120);
            decoder.ApplyIfDue(frame);
            Assert.Equal(-8000, frame.SignedMagnitude);
        }

        /// <summary>The effects' clock moves by the ms. Windows' tick count moves
        /// by about 16 at once, which is a whole swing of a wave of 60
        /// Hz.</summary>
        [Fact]
        public void TheEffectsClock_MovesByTheMs()
        {
            long last = EffectClock.NowMs;
            bool MovedByLittle()
            {
                long now = EffectClock.NowMs, step = now - last;
                last = now;
                return step is > 0 and < 5;
            }
            Assert.True(SpinWait.SpinUntil(MovedByLittle, 10_000));
        }

        /// <summary>A pause holds the delay too: what was left of it is left
        /// after it.</summary>
        [Fact]
        public void APauseHoldsTheDelay()
        {
            var decoder = Playing(Constant, SetEffect(Constant, delay: 30000));
            After(decoder, 10000);
            decoder.OnHidOutput(0x1C, new byte[] { 5 });
            Field(decoder, "_pauseStartTicks").SetValue(decoder, EffectClock.NowMs - 8000);
            decoder.OnHidOutput(0x1C, new byte[] { 6 });
            var effect = ((IDictionary)Field(decoder, "_effects").GetValue(decoder))[(byte)1];
            Assert.InRange(EffectClock.NowMs - (long)Field(effect, "StartTicks").GetValue(effect), 2000, 3000);
            Assert.False(Now(decoder).HasDirectionalData);
        }

        /// <summary>The delay counts from the start command. One that is sent
        /// while the force plays waits for the next start.</summary>
        [Fact]
        public void ANewDelayDoesNotInterruptAPlayingForce()
        {
            var decoder = Playing(Constant, SetEffect(Constant));
            decoder.OnHidOutput(0x11, SetEffect(Constant, delay: 30000));
            Assert.True(Now(decoder).HasDirectionalData);
            decoder.OnHidOutput(0x1A, new byte[] { 1, 1, 1 });
            Assert.False(Now(decoder).HasDirectionalData);
        }

        /// <summary>A sine of 8000 with a phase, its parameters sent first
        /// as pid.dll sends them.</summary>
        private static HMaestroFfbDecoder Wave(ushort phase, uint period = 20000, int delay = 0, ushort strength = 8000,
            short offset = 0, byte gain = 255)
        {
            var decoder = new HMaestroFfbDecoder(null);
            var report = new byte[11];
            report[0] = 1;
            BitConverter.GetBytes(strength).CopyTo(report, 1);
            BitConverter.GetBytes(offset).CopyTo(report, 3);
            BitConverter.GetBytes(phase).CopyTo(report, 5);
            BitConverter.GetBytes(period).CopyTo(report, 7);
            decoder.OnHidOutput(0x14, report);
            decoder.OnHidOutput(0x11, SetEffect(Sine, gain, delay));
            decoder.OnHidOutput(0x1A, new byte[] { 1, 1, 1 });
            return decoder;
        }

        private const int Peak = 26213;   // 8000 of 10000, of 32767

        private static short OnAWheel(Vibration frame) => ForceFeedbackState.ComputeWheelSteeringLevel(frame, 100);

        /// <summary>A Logitech or a Fanatec wheel has its waves made for it,
        /// from the start of the effect and at the phase. The wave takes
        /// twenty seconds, so a busy PC moves it by a hair.</summary>
        [Theory]
        [InlineData(9000, 0, 0, Peak)]
        [InlineData(27000, 0, 0, -Peak)]
        [InlineData(18000, 5000, 0, -Peak)]
        [InlineData(9000, 10000, 0, -Peak)]
        [InlineData(9000, 40000, 30000, -Peak)]
        public void AWaveBeginsAtItsPhase(ushort phase, int ms, int delay, int expected)
            => Assert.InRange(OnAWheel(After(Wave(phase, delay: delay), ms)), expected - 1300, expected + 1300);

        /// <summary>A device that runs the wave itself is told the phase
        /// (SDL_haptic.h, SDL_HapticPeriodic).</summary>
        [Fact]
        public void ADeviceThatRunsTheWaveIsToldThePhase()
        {
            using var device = new HapticEffectFixture();
            device.Apply(Now(Wave(9000, 100)));
            Assert.Equal(9000, device.Writes[0].periodic.phase);
            device.Apply(Now(Wave(27000, 100)));
            Assert.Equal(27000, device.Writes[1].periodic.phase);
        }

        /// <summary>A field that is all ones is past its range and says
        /// nothing: the force starts at once, and the wave at its
        /// beginning.</summary>
        [Fact]
        public void AValuePastItsRangeIsNone()
        {
            var frame = Now(Wave(0xFFFF, delay: 0xFFFF));
            Assert.True(frame.HasDirectionalData);
            Assert.Equal(0, frame.WavePlacement.Phase);
        }

        /// <summary>The SideWinder's phase is one byte for the whole
        /// turn.</summary>
        [Fact]
        public void TheSideWindersPhaseIsOneByte()
        {
            using var device = new HapticEffectFixture();
            var decoder = new HMaestroFfbDecoder(null);
            decoder.OnHidOutput(0x14, new byte[] { 1, 0x40, 0x1F, 85, 100, 0 });
            decoder.OnHidOutput(0x11, SetEffect(Sine));
            decoder.OnHidOutput(0x1A, new byte[] { 1, 1, 1 });
            device.Apply(Now(decoder));
            Assert.Equal((12000, 100), (device.Writes[0].periodic.phase, device.Writes[0].periodic.period));
        }

        /// <summary>A wave without a phase begins at the beginning of its
        /// cycle, after its delay. It was sampled by the PC's clock and began
        /// anywhere, so a bump of half a cycle could pull to the other
        /// side.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(30000)]
        public void AWaveWithoutAPhaseBeginsAtItsBeginning(int delay)
        {
            Assert.InRange(OnAWheel(After(Wave(0, delay: delay), delay + 5000)), Peak - 1300, Peak + 1300);
            Assert.InRange(OnAWheel(After(Wave(0, delay: delay), delay + 15000)), -Peak - 1300, -Peak + 1300);
        }

        /// <summary>A wave swings around its offset, a steady force the
        /// effect's gain scales as well (DIPERIODIC.lOffset, bytes 3..4 of Set
        /// Periodic, usage 0x6F). The two together go no further than a force
        /// can. PadForge read the offset nowhere, and the steady part of such
        /// a force was missing.</summary>
        [Theory]
        [InlineData(4000, 3000, 255, 22936, -3276)]
        [InlineData(4000, -3000, 255, 3276, -22936)]
        [InlineData(4000, 3000, 128, 11508, -1645)]
        [InlineData(4000, 8000, 255, 32767, 13106)]
        public void AWaveSwingsAroundItsOffset(ushort strength, short offset, byte gain, int quarter, int threeQuarters)
        {
            int At(int ms) => OnAWheel(After(Wave(0, strength: strength, offset: offset, gain: gain), ms));
            Assert.InRange(At(5000), quarter - 1300, quarter + 1300);
            Assert.InRange(At(15000), threeQuarters - 1300, threeQuarters + 1300);
        }

        /// <summary>A wave of no strength is its offset alone, a steady force,
        /// which some games send so (hid-ftec.c handle_pid_set_periodic). The
        /// motors of a pad follow a wave's strength, as before.</summary>
        [Fact]
        public void AWaveWithoutStrengthIsASteadyForce()
        {
            var frame = Now(Wave(0, strength: 0, offset: 5000));
            Assert.Equal((FfbEffectTypes.Const, (short)5000), (frame.EffectType, frame.SignedMagnitude));
            Assert.Equal((0, 0), (frame.LeftMotorSpeed, frame.RightMotorSpeed));
            Assert.False(Now(Wave(0, strength: 0)).HasDirectionalData);
        }

        /// <summary>An envelope moves the wave alone, and the offset is the
        /// line it fades in from.</summary>
        [Fact]
        public void AFadeInLeavesTheOffsetWhereItIs()
        {
            var decoder = Wave(0, strength: 4000, offset: 3000);
            decoder.OnHidOutput(0x12, new byte[] { 1, 0, 0, 0, 0, 0x10, 0x27, 0, 0, 0, 0, 0, 0 });   // ten seconds in
            Assert.InRange(OnAWheel(After(decoder, 5000)), 16383 - 1300, 16383 + 1300);
        }

        /// <summary>Of a wave and a force on another line the device plays the
        /// stronger, and a wave pushes as hard as its strength and its offset
        /// together.</summary>
        [Fact]
        public void AWavesOffsetCountsForWhichEffectIsTheStrongest()
        {
            var front = SetEffect(Constant, block: 2, direction: 0);
            var decoder = Playing(Constant, front, Wave(0, strength: 5000, offset: 4000));
            Assert.Equal((uint)Sine, Now(decoder).EffectType);
            decoder = Playing(Constant, front, Wave(0, strength: 5000, offset: 2000));
            Assert.Equal((uint)Constant, Now(decoder).EffectType);
        }

        // ── Several forces at once ──

        /// <summary>Steady forces that play at once push together. On one line
        /// they add up or take from each other, whichever the game made first,
        /// and none pushes harder than the whole. The stronger one played
        /// alone.</summary>
        [Theory]
        [InlineData(5000, 8192, 3000, 8192, 8000, 8192)]
        [InlineData(5000, 8192, 3000, 24576, 2000, 8192)]
        [InlineData(5000, 8192, -3000, 8192, 2000, 8192)]
        [InlineData(5000, 24576, 3000, 8192, 2000, 24576)]
        [InlineData(-8000, 8192, -8000, 8192, -10000, 8192)]
        public void SteadyForcesOnOneLine_AddUp(short first, ushort from, short second, ushort secondFrom, int sum, int sumFrom)
        {
            foreach (bool turned in new[] { false, true })
            {
                var game = new FfbGame();
                game.Force(first, from, block: (byte)(turned ? 5 : 1));
                game.Force(second, secondFrom, block: 3);
                var frame = game.Play(new Vibration());
                Assert.Equal((FfbEffectTypes.Const, sum, sumFrom), (frame.EffectType, (int)frame.SignedMagnitude, (int)frame.Direction));
                // Beside a spring the wheel is told the same force.
                game.Spring(9000);
                Assert.Equal(new ForceEffect(FfbEffectTypes.Const, (short)sum, (ushort)sumFrom, 0), game.Play(new Vibration()).Beside.Force);
            }
        }

        /// <summary>Two that are as strong as each other from opposite sides
        /// push nowhere, and the game still plays a force: its motor levels are
        /// no rumble for a wheel.</summary>
        [Fact]
        public void ForcesThatCancelEachOther_PushNowhere()
        {
            var game = new FfbGame();
            game.Force(8000);
            game.Force(8000, 24576, block: 3);
            var frame = game.Play(new Vibration());
            Assert.True(frame.HasDirectionalData);
            Assert.Equal(0, ForceFeedbackState.ComputeWheelSteeringLevel(frame, 100));
        }

        /// <summary>From two lines the force comes from between them.</summary>
        [Fact]
        public void SteadyForcesFromTwoSides_MakeOneFromBetween()
        {
            var game = new FfbGame();
            game.Force(3000);
            game.Force(4000, 0, block: 3);
            var frame = game.Play(new Vibration());
            Assert.Equal(FfbEffectTypes.Const, frame.EffectType);
            Assert.InRange(frame.SignedMagnitude, 4998, 5002);
            Assert.InRange(frame.Direction, 3350, 3362);   // 36.87 of 360 degrees, of 32767
            // A wheel has the part of the one from its side.
            Assert.InRange(ForceFeedbackState.ComputeWheelSteeringLevel(frame, 100), 9820, 9840);
        }

        /// <summary>A steady force beside a wave on the same line is a part of
        /// what the wave swings around.</summary>
        [Theory]
        [InlineData(4000, 8192, 0, 4000)]
        [InlineData(4000, 24576, 0, -4000)]
        [InlineData(-4000, 8192, 1000, -3000)]
        [InlineData(9000, 8192, 3000, 10000)]
        [InlineData(2000, 8192, 0, 2000)]
        public void ASteadyForceBesideAWave_IsWhatTheWaveSwingsAround(short force, ushort from, short own, int offset)
        {
            var game = new FfbGame();
            game.Sine(3000, phase: 9000, offset: own);
            game.Force(force, from, block: 3);
            var frame = game.Play(new Vibration());
            Assert.Equal((FfbEffectTypes.Sine, 3000, 8192, 9000, offset), (frame.EffectType, (int)frame.SignedMagnitude,
                (int)frame.Direction, frame.WavePlacement.Phase, (int)frame.WavePlacement.Offset));
        }

        /// <summary>Of two waves the stronger plays.</summary>
        [Fact]
        public void OfTwoWaves_TheStrongerPlays()
        {
            var game = new FfbGame();
            game.Sine(3000);
            game.Wave((byte)FfbEffectTypes.Square, 5000, block: 3);
            var frame = game.Play(new Vibration());
            Assert.Equal((FfbEffectTypes.Square, (short)5000), (frame.EffectType, frame.SignedMagnitude));
        }

        /// <summary>The sum of two forces and the spring beside them are what
        /// is compared for the strongest effect, and a device that plays a
        /// force and a spring at once gets both.</summary>
        [Theory]
        [InlineData(6000, 8u, 6000)]
        [InlineData(4000, 1u, 5000)]
        public void TwoForcesBesideASpring_AreOneForceBesideIt(short spring, uint strongest, short level)
        {
            var game = new FfbGame();
            game.Force(2000);
            game.Force(3000, block: 3);
            game.Spring(spring);
            var frame = game.Play(new Vibration());
            Assert.Equal((strongest, level), (frame.EffectType, frame.SignedMagnitude));
            Assert.Equal((FfbEffectTypes.Spring, FfbEffectTypes.Const, (short)5000),
                (frame.Beside.ConditionType, frame.Beside.Force.EffectType, frame.Beside.Force.SignedMagnitude));
        }

        // ── Condition effects on two axes ──

        private static byte[] Axis(byte which, short positive, short negative)
        {
            var report = new byte[14];
            report[0] = 1;
            report[1] = which;
            BitConverter.GetBytes(positive).CopyTo(report, 4);
            BitConverter.GetBytes(negative).CopyTo(report, 6);
            BitConverter.GetBytes((ushort)10000).CopyTo(report, 8);
            BitConverter.GetBytes((ushort)10000).CopyTo(report, 10);
            return report;
        }

        /// <summary>A condition effect on two axes comes in two reports, and
        /// the parameter block offset names the axis of each, as Windows
        /// numbers them (Wine's writer, dlls/dinput/joystick_hid.c, does the
        /// same). The second was written over the first. The type specific
        /// offset beside it counts where the first field is 0. The effect is as
        /// strong as the stronger axis.</summary>
        [Theory]
        [InlineData(0x01, 3000, 2000)]
        [InlineData(0x10, 3000, 2000)]
        [InlineData(0x01, 0, 0)]
        public void EachAxisOfAConditionEffectKeepsItsOwn(byte second, short positive, short negative)
        {
            var decoder = new HMaestroFfbDecoder(null);
            decoder.OnHidOutput(0x11, SetEffect(Spring));
            decoder.OnHidOutput(0x13, Axis(0, 8000, 6000));
            decoder.OnHidOutput(0x13, Axis(second, positive, negative));
            decoder.OnHidOutput(0x1A, new byte[] { 1, 1, 1 });
            var frame = Now(decoder);
            Assert.True(frame.HasConditionData);
            Assert.Equal((2, 8000), (frame.ConditionAxisCount, (int)frame.SignedMagnitude));
            Assert.Equal(((short)8000, (short)6000), (frame.ConditionAxes[0].PositiveCoefficient, frame.ConditionAxes[0].NegativeCoefficient));
            Assert.Equal((positive, negative), (frame.ConditionAxes[1].PositiveCoefficient, frame.ConditionAxes[1].NegativeCoefficient));
        }

        /// <summary>Of a spring and a friction the stronger is the one a
        /// device with room for one plays, whichever the game made
        /// first.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OfTwoConditionEffects_TheStrongerIsNamed(bool springFirst)
        {
            var game = new FfbGame();
            if (springFirst) game.Spring(6000);
            game.Friction(1000);
            if (!springFirst) game.Spring(6000);
            var frame = game.Play(new Vibration());
            Assert.Equal((FfbEffectTypes.Spring, (short)6000), (frame.Beside.ConditionType, frame.ConditionAxes[0].PositiveCoefficient));
            Assert.Equal((short)1000, frame.Beside.Conditions.Friction.PositiveCoefficient);
        }

        /// <summary>The SideWinder's condition report has one byte for each
        /// value: -128 to 127 for the center and the two strengths, 0 to 255
        /// for the limits and the dead band (sidewinder-force-feedback-2.json).
        /// Every one was thrown away.</summary>
        [Fact]
        public void TheSideWindersConditionReport_IsRead()
        {
            var decoder = new HMaestroFfbDecoder(null);
            decoder.OnHidOutput(0x11, SetEffect(Spring));
            decoder.OnHidOutput(0x13, new byte[] { 1, 0, 64, 127, 0x80, 255, 128, 51 });
            decoder.OnHidOutput(0x13, new byte[] { 1, 1, 0xFF, 32, 32, 255, 255, 0 });
            decoder.OnHidOutput(0x1A, new byte[] { 1, 1, 1 });
            var frame = Now(decoder);
            Assert.Equal((2, 10000), (frame.ConditionAxisCount, (int)frame.SignedMagnitude));
            Assert.Equal(new ConditionAxisData
            {
                Offset = 5039, PositiveCoefficient = 10000, NegativeCoefficient = -10000,
                PositiveSaturation = 10000, NegativeSaturation = 5019, DeadBand = 2000,
            }, frame.ConditionAxes[0]);
            Assert.Equal(new ConditionAxisData
            {
                PositiveCoefficient = 2519, NegativeCoefficient = 2519, PositiveSaturation = 10000, NegativeSaturation = 10000,
            }, frame.ConditionAxes[1]);
        }

        /// <summary>The SideWinder's offset is one byte, -128 to 127 for the
        /// whole of a force to either side. None lies between -1 and
        /// 0.</summary>
        [Theory]
        [InlineData(0, 0)]
        [InlineData(0xFF, 0)]
        [InlineData(127, 10000)]
        [InlineData(0x80, -10000)]
        [InlineData(64, 5039)]
        public void TheSideWindersOffsetIsOneByte(byte offset, int expected)
        {
            const string periodic = "050F" + "096E" + "A102" + "8514"   // Set Periodic Report, Report ID 0x14
                + "0970" + "1500" + "26FF00" + "7508" + "9501" + "9102" + "C0";   // Magnitude, 0..255, one byte
            var decoder = new HMaestroFfbDecoder(null, periodic);
            // Block, magnitude, offset, phase and a period of 16 bits
            // (sidewinder-force-feedback-2.json).
            decoder.OnHidOutput(0x14, new byte[] { 1, 0, offset, 0, 100, 0 });
            decoder.OnHidOutput(0x11, SetEffect(Sine));
            decoder.OnHidOutput(0x1A, new byte[] { 1, 1, 1 });
            var frame = Now(decoder);
            Assert.Equal(expected, frame.HasDirectionalData ? frame.SignedMagnitude : 0);
        }

        /// <summary>A device that runs the wave itself hears of it once. A
        /// wave that starts again changes nothing it is told, alone and
        /// beside a spring.</summary>
        [Fact]
        public void ADeviceThatRunsTheWaveIsToldItOnce()
        {
            using var device = new HapticEffectFixture();
            device.Apply(Now(Wave(0, 100)));
            Assert.Equal(0, device.Writes[0].periodic.phase);
            device.Apply(After(Wave(0, 100), 1000));
            Assert.Single(device.Writes);

            Vibration Beside(int ms) => After(Playing(Spring, SetEffect(Spring, block: 2), Wave(0, 100)), ms);
            using var both = new HapticEffectFixture();
            both.Apply(Beside(0));
            Assert.Equal(2, both.Writes.Count);
            both.Apply(Beside(1000));
            Assert.Equal(2, both.Writes.Count);
        }
    }
}
