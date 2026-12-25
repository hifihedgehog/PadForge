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
    /// A game's force over its length on an Extended controller: an envelope
    /// fades it in and out, and a ramp goes from its start to its end. A
    /// fade was ignored, and a ramp played at its stronger end from the
    /// first moment to the last. The reports are the ones HIDMaestro's
    /// descriptor declares (HidDescriptorBuilder.cs, Set Envelope 0x12 and
    /// Set Ramp Force 0x16).
    /// </summary>
    public class FfbStrengthOverTimeTests
    {
        private const byte Constant = 0x01, Ramp = 0x02, Sine = 0x04;
        private const int Endless = 0xFFFF;

        private static byte[] Report(params object[] fields)
        {
            var bytes = new System.Collections.Generic.List<byte>();
            foreach (var field in fields)
                bytes.AddRange(field switch
                {
                    byte b => new[] { b },
                    short s => BitConverter.GetBytes(s),
                    ushort u => BitConverter.GetBytes(u),
                    uint u => BitConverter.GetBytes(u),
                    _ => throw new ArgumentException(field.GetType().Name),
                });
            return bytes.ToArray();
        }

        /// <summary>The parameters go out under block 0, as pid.dll sends
        /// them, then Set Effect and the start.</summary>
        private static HMaestroFfbDecoder Started(byte type, int duration, byte loops, params (byte Id, byte[] Data)[] parameters)
        {
            var decoder = new HMaestroFfbDecoder(null);
            foreach (var (id, data) in parameters) decoder.OnHidOutput(id, data);
            Start(decoder, type, duration, loops);
            return decoder;
        }

        private static void Start(HMaestroFfbDecoder decoder, byte type, int duration, byte loops)
        {
            decoder.OnHidOutput(0x11, Report((byte)1, type, (ushort)duration));
            decoder.OnHidOutput(0x1A, Report((byte)1, (byte)1, loops));
        }

        /// <summary>Levels 2000 and 4000, ten seconds in and twenty out. The
        /// times are long, so a busy PC moves the strength by a hair.</summary>
        private static readonly (byte, byte[]) Envelope =
            (0x12, Report((byte)0, (ushort)2000, (ushort)4000, 10000u, 20000u));

        /// <summary>The force at a moment of the effect: its start is moved
        /// back by that much.</summary>
        private static int At(HMaestroFfbDecoder decoder, int ms)
        {
            var effects = (IDictionary)typeof(HMaestroFfbDecoder)
                .GetField("_effects", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(decoder);
            var effect = effects[(byte)1];
            effect.GetType().GetField("StartTicks").SetValue(effect, Environment.TickCount64 - ms);
            var vibration = new Vibration();
            decoder.Apply(vibration);
            return vibration.HasDirectionalData ? vibration.SignedMagnitude : 0;
        }

        private static void Near(int expected, int actual)
            => Assert.InRange(actual, expected - 400, expected + 400);

        [Theory]
        [InlineData(0, 2000)]
        [InlineData(5000, 5000)]
        [InlineData(10000, 8000)]
        [InlineData(19000, 8000)]
        [InlineData(30000, 6000)]
        [InlineData(39000, 4200)]
        [InlineData(41000, 0)]
        public void AFadeInAndAFadeOutShapeTheForce(int ms, int expected)
        {
            // A constant force keeps its sign, and a wave fades by its height.
            Near(-expected, At(Started(Constant, 40000, 1,
                (0x15, Report((byte)0, (short)-8000)), Envelope), ms));
            Near(expected, At(Started(Sine, 40000, 1,
                (0x14, Report((byte)0, (ushort)8000, (short)0, (ushort)0, 50u)), Envelope), ms));
        }

        [Fact]
        public void AnEffectWithoutAnEndFadesInAndHolds()
        {
            var decoder = Started(Constant, Endless, 1, (0x15, Report((byte)0, (short)8000)), Envelope);
            Near(5000, At(decoder, 5000));
            Near(8000, At(decoder, 3600000));
        }

        [Fact]
        public void EachRepetitionFadesInAgain()
        {
            var decoder = Started(Constant, 40000, 3, (0x15, Report((byte)0, (short)8000)), Envelope);
            Near(8000, At(decoder, 40000 + 15000));
            Near(5000, At(decoder, 80000 + 5000));
            Near(0, At(decoder, 121000));
        }

        [Theory]
        [InlineData(0, -6000)]
        [InlineData(10000, -1000)]
        [InlineData(20000, 4000)]
        [InlineData(29000, 8500)]
        public void ARampGoesFromItsStartToItsEnd(int ms, int expected)
            => Near(expected, At(Started(Ramp, 30000, 1, (0x16, Report((byte)0, (short)-6000, (short)9000))), ms));

        /// <summary>The SideWinder Force Feedback 2 profile brings its own
        /// descriptor: one byte for each level and each end of a ramp.</summary>
        [Fact]
        public void TheSideWindersNarrowReportsSayTheSame()
        {
            const string ramp = "050F" + "0974" + "A102" + "8516"  // Set Ramp Force Report, Report ID 0x16
                + "0975" + "0976" + "1581" + "257F"                // Ramp Start, Ramp End, -127..127
                + "7508" + "9502" + "9102" + "C0";                 // two 8-bit outputs
            var decoder = new HMaestroFfbDecoder(null, ramp);
            decoder.OnHidOutput(0x16, new byte[] { 0, unchecked((byte)-127), 127 });
            Start(decoder, Ramp, 40000, 1);
            Near(-5000, At(decoder, 10000));
            Near(5000, At(decoder, 30000));

            var faded = Started(Constant, 40000, 1, (0x15, Report((byte)0, (short)8000)),
                (0x12, Report((byte)0, (byte)51, (byte)102, (ushort)10000, (ushort)20000)));
            Near(5000, At(faded, 5000));
            Near(6000, At(faded, 30000));
        }

        /// <summary>The next step comes with the passing time and no further
        /// report, and a strength that holds is not worked out again.</summary>
        [Fact]
        public void AFadeMovesByItselfAndRestsWhileTheForceHolds()
        {
            var decoder = Started(Constant, 40000, 1, (0x15, Report((byte)0, (short)10000)),
                (0x12, Report((byte)0, (ushort)0, (ushort)0, 1000u, 1000u)));
            var first = new Vibration();
            decoder.ApplyIfDue(first);
            Thread.Sleep(120);
            var later = new Vibration();
            decoder.ApplyIfDue(later);
            Assert.True(later.SignedMagnitude > first.SignedMagnitude, $"{first.SignedMagnitude} then {later.SignedMagnitude}");

            Near(10000, At(decoder, 20000));
            var untouched = new Vibration();
            decoder.ApplyIfDue(untouched);
            Assert.False(untouched.HasDirectionalData);
        }
    }
}
