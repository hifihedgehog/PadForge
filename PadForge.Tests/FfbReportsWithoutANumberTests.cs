using System;
using PadForge.Common.Input;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What Windows writes when a game changes an effect. It numbers the effect
    /// in Set Effect (0x11) and in Effect Operation (0x1A) alone. The reports
    /// with an effect's parameters come with the number 0, just before those.
    /// A game that changes nothing but the parameters of an effect that plays
    /// (SetParameters with DIEP_TYPESPECIFICPARAMS and no start, as in
    /// irFFB.cpp, line 249) sends no report with a number at all. PadForge
    /// waited for one. A Logitech G27 stayed at the strength its force had
    /// started with, mostly none, and the change went to whatever started next.
    /// <para>The reports are the ones Windows 11 wrote to a virtual controller
    /// of HIDMaestro 2.4.4, recorded on 2026-12-28.</para>
    /// </summary>
    public sealed class FfbReportsWithoutANumberTests
    {
        private const int Constant = 1, Ramp = 2, Sine = 4, Spring = 8, Damper = 9;
        private const int Endless = 0xFFFF;

        private readonly HMaestroFfbDecoder _game = new(null);
        private readonly Vibration _frame = new();
        private long _ms = 1_000_000;

        private Vibration Writes(params string[] reports) => After(0, reports);

        /// <summary>What the game's effects are some ms later. Every report is
        /// applied as it comes, as the controller does it.</summary>
        private Vibration After(int ms, params string[] reports)
        {
            _ms += ms;
            EffectClock.ForTest = () => _ms;
            try
            {
                _game.Apply(_frame);
                foreach (var report in reports)
                {
                    _game.OnHidOutput(Convert.ToByte(report[..2], 16), Convert.FromHexString(report[3..]));
                    _game.Apply(_frame);
                }
                return _frame;
            }
            finally { EffectClock.ForTest = null; }
        }

        // ── The reports, as Windows writes them ──

        private static string Hex(params byte[][] parts)
        {
            string all = "";
            foreach (var part in parts) all += Convert.ToHexString(part);
            return all;
        }

        private static byte[] Of(short value) => BitConverter.GetBytes(value);

        private static string Force(short level) => "15:00" + Hex(Of(level));
        private static string Wave(short level, short offset = 0, uint period = 50)
            => "14:00" + Hex(Of(level), Of(offset), Of(0), BitConverter.GetBytes(period));
        private static string Slope(short from, short to) => "16:00" + Hex(Of(from), Of(to));
        /// <summary>The axis is left out as well: 0xF.</summary>
        private static string Condition(short coefficient, short center = 0)
            => "13:000F" + Hex(Of(center), Of(coefficient), Of(coefficient), Of(10000), Of(10000), Of(0));
        private static string FadeIn(uint ms) => "12:0000000000" + Hex(BitConverter.GetBytes(ms), new byte[4]);

        private static string Named(int number, int type, int duration = Endless)
            => $"11:{number:X2}{type:X2}" + Hex(BitConverter.GetBytes((ushort)duration)) + "000000000000FFFF04FF1F0000FFFFFFFF";
        private static string Start(int number) => $"1A:{number:X2}0101";
        private static string Stop(int number) => $"1A:{number:X2}0300";

        private static int Level(Vibration frame) => frame.HasDirectionalData ? frame.SignedMagnitude : 0;

        // ── A change of the effect that plays ──

        /// <summary>The builders above make what was recorded.</summary>
        [Fact]
        public void TheReportsAreTheRecordedOnes()
        {
            Assert.Equal("15:008813", Force(5000));
            Assert.Equal("14:00000070170000FFFFFFFF", Wave(0, 6000, uint.MaxValue));
            Assert.Equal("16:00E8032823", Slope(1000, 9000));
            Assert.Equal("13:000F6400401F401F102710270000", Condition(8000, 100));
            Assert.Equal("12:0000000000C800000000000000", FadeIn(200));
            Assert.Equal("11:0101FFFF000000000000FFFF04FF1F0000FFFFFFFF", Named(1, Constant));
            Assert.Equal("11:0102D007000000000000FFFF04FF1F0000FFFFFFFF", Named(1, Ramp, 2000));
        }

        [Fact]
        public void AForceChangedWhileItPlays_IsPlayedAtOnce()
        {
            Assert.Equal(0, Level(Writes(Force(0), Named(1, Constant), Start(1))));
            foreach (short level in new short[] { 6000, 6100, -3000, 0, 5000 })
                Assert.Equal(level, Level(After(16, Force(level))));
            // Its number comes with the next start, and the strength stays.
            Assert.Equal(5000, Level(After(16, Start(1))));
        }

        /// <summary>irFFB steers with a wave of no strength around an
        /// offset.</summary>
        [Fact]
        public void AWaveChangedWhileItPlays_IsPlayedAtOnce()
        {
            Assert.Equal(0, Level(Writes(Wave(0, 0, uint.MaxValue), Named(1, Sine), Start(1))));
            var steering = After(3, Wave(0, 6000, uint.MaxValue));
            Assert.Equal((FfbEffectTypes.Const, 6000), (steering.EffectType, Level(steering)));

            var shake = After(3, Wave(2000));
            Assert.Equal((FfbEffectTypes.Sine, 2000, 50u), (shake.EffectType, Level(shake), shake.Period));
        }

        [Fact]
        public void ASpringChangedWhileItPlays_IsPlayedAtOnce()
        {
            Writes(Condition(0), Named(1, Spring), Start(1));
            var axis = After(16, Condition(4000, 500)).ConditionAxes[0];
            Assert.Equal((4000, 500), (axis.PositiveCoefficient, axis.Offset));
            Assert.Equal(4000, _frame.Beside.Conditions.Spring.PositiveCoefficient);
        }

        [Fact]
        public void ARampAndAFadeInChangedWhileTheyPlay_ArePlayedAtOnce()
        {
            Writes(Slope(1000, 9000), Named(1, Ramp, 2000), Start(1));
            Assert.Equal(5000, Level(After(1000)));
            Assert.Equal(-5000, Level(Writes(Slope(-5000, -5000))));

            Writes(Stop(1), Force(8000), FadeIn(1000), Named(2, Constant), Start(2));
            Assert.Equal(4000, Level(After(500)));
            Assert.Equal(8000, Level(Writes(FadeIn(400))));
        }

        // ── The values of another effect ──

        /// <summary>A second force that is made, or started again, brings its
        /// strength without a number too. The first one keeps its own.</summary>
        [Fact]
        public void ASecondForce_LeavesTheFirstAsItIs()
        {
            Writes(Force(5000), Named(1, Constant), Start(1));
            Assert.Equal(8000, Level(After(100, Force(3000), Named(2, Constant), Start(2))));
            Assert.Equal(5000, Level(After(100, Stop(2))));
            Assert.Equal(6000, Level(After(100, Force(1000), Start(2))));
            Assert.Equal(5000, Level(After(100, Stop(2))));
            // SDL sends every parameter and no start.
            Assert.Equal(5000, Level(After(100, Force(700), Named(2, Constant))));
            Assert.Equal(5700, Level(After(100, Start(2))));
        }

        /// <summary>However late its number comes, a new effect's strength is
        /// its own: Windows makes none without one.</summary>
        [Fact]
        public void ANewForcesStrength_IsItsOwnHoweverLateItsNumberComes()
        {
            Writes(Force(5000), Named(1, Constant), Start(1));
            After(100, Force(3000));
            Assert.Equal(8000, Level(After(80, Named(2, Constant), Start(2))));
        }

        [Fact]
        public void WhatThePlayingForceTook_DoesNotGoToTheNextStart()
        {
            Writes(Wave(1000), Named(2, Sine), Start(2), Stop(2));
            Writes(Force(3000), Named(3, Constant), Start(3), Stop(3));
            Writes(Force(0), Named(1, Constant), Start(1));
            Assert.Equal(6000, Level(After(16, Force(6000))));

            // The shake at its own strength, around the steering force.
            var shaken = After(16, Start(2));
            Assert.Equal((FfbEffectTypes.Sine, 1000, 6000), (shaken.EffectType, Level(shaken), (int)shaken.WavePlacement.Offset));
            After(16, Stop(2));
            // The push at its own strength, on top of it.
            Assert.Equal(9000, Level(After(16, Start(3))));
        }

        [Fact]
        public void AStoppedForce_PlaysAtItsStartWhatItWasChangedTo()
        {
            Writes(Force(5000), Named(1, Constant), Start(1), Stop(1));
            After(16, Force(8000));
            Assert.Equal(1000, Level(After(500, Wave(1000), Named(2, Sine), Start(2))));
            After(16, Stop(2));
            Assert.Equal(8000, Level(After(16, Start(1))));
        }

        [Fact]
        public void AReset_ForgetsWhatWaited()
        {
            Writes(Force(8000), "1C:04", Named(1, Constant), Start(1));
            Assert.Equal(0, Level(_frame));
        }

        // ── Several of a kind ──

        /// <summary>A push of 300 ms beside a steering force that is changed
        /// while it plays: the steering goes on.</summary>
        [Fact]
        public void ASteeringForce_GoesOnBesideAPush()
        {
            Writes(Force(0), Named(1, Constant), Start(1));
            After(16, Force(1000));
            After(16, Force(2000));
            Assert.Equal(5000, Level(After(16, Force(3000), Named(2, Constant, 300), Start(2))));
            Assert.Equal(5500, Level(After(16, Force(2500))));
            Assert.Equal(-1500, Level(After(16, Force(-4500))));
            Assert.Equal(-4500, Level(After(300)));
            Assert.Equal(-4000, Level(After(16, Force(-4000))));
        }

        /// <summary>Of two that were never changed that way there is no
        /// telling which one a change is for. Neither gets it, and nor does the
        /// next one that starts.</summary>
        [Fact]
        public void OfTwoThatPlay_NeitherIsGuessed()
        {
            Writes(Force(3000), Named(3, Constant), Start(3), Stop(3));
            Writes(Force(5000), Named(1, Constant), Start(1), Force(1000), Named(2, Constant), Start(2));
            Assert.Equal(6000, Level(After(16, Force(9000))));
            Assert.Equal(9000, Level(After(16, Start(3))));

            Writes("1C:04", Condition(6000), Named(1, Spring), Start(1), Condition(2000), Named(2, Damper), Start(2));
            var both = After(16, Condition(9000)).Beside.Conditions;
            Assert.Equal((6000, 2000), (both.Spring.PositiveCoefficient, both.Damper.PositiveCoefficient));
        }

        // ── Conditions ──

        /// <summary>The two reports of one call are the effect's first axis
        /// and its second. A wheel turns on the first and got the
        /// second's.</summary>
        [Fact]
        public void ASpringOnTwoAxes_HasEachAtItsPlace()
        {
            Writes(Condition(8000, 100), Condition(4000, 200), Named(1, Spring), Start(1));
            Assert.Equal((2, 8000, 100, 4000, 200), Axes());

            After(16, Condition(6000, 300), Condition(3000, 400));
            Assert.Equal((2, 6000, 300, 3000, 400), Axes());
            After(16, Condition(5000, 500), Condition(9000, 600));
            Assert.Equal((2, 5000, 500, 9000, 600), Axes());

            // A damper on two axes leaves both of the spring's.
            After(16, Condition(1000), Condition(2000), Named(2, Damper), Start(2));
            Assert.Equal((5000, 1000), (_frame.Beside.Conditions.Spring.PositiveCoefficient, _frame.Beside.Conditions.Damper.PositiveCoefficient));
            After(16, Stop(2));
            Assert.Equal((2, 5000, 500, 9000, 600), Axes());

            (int, int, int, int, int) Axes() => (_frame.ConditionAxisCount,
                _frame.ConditionAxes[0].PositiveCoefficient, _frame.ConditionAxes[0].Offset,
                _frame.ConditionAxes[1].PositiveCoefficient, _frame.ConditionAxes[1].Offset);
        }

        /// <summary>A spring that is changed while it plays, and in the same
        /// moment a damper that starts again: two reports in a row that are no
        /// two axes.</summary>
        [Fact]
        public void ASpringChangedJustBeforeADamperStarts_KeepsTheChange()
        {
            Writes(Condition(2000), Named(2, Damper), Start(2), Stop(2), Condition(6000), Named(1, Spring), Start(1));
            var both = After(16, Condition(5000), Condition(3000), Start(2)).Beside.Conditions;
            Assert.Equal((5000, 3000), (both.Spring.PositiveCoefficient, both.Damper.PositiveCoefficient));
        }

        // ── A number that is given again ──

        /// <summary>Windows gives a released effect's number to the next one
        /// and says nothing of it. Another type gives it away, and the new
        /// effect has no fade of the old one.</summary>
        [Fact]
        public void AnotherTypeOnTheSameNumber_IsANewEffect()
        {
            Writes(Force(8000), FadeIn(400), Named(1, Constant), Start(1), Stop(1), Stop(1));
            After(50, Slope(1000, 9000), Named(1, Ramp, 2000), Start(1));
            Assert.Equal(1480, Level(After(120)));
        }
    }
}
