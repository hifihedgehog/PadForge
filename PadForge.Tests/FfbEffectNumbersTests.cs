using System;
using System.Collections.Generic;
using System.Linq;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The numbers of a game's effects. A controller that takes forces declares
    /// the PID reports Block Load and Pool, so Windows asks it for a number for
    /// each effect and writes that number into every report about the effect.
    /// HIDMaestro's controllers declared neither through 2.4.4. The reports with
    /// an effect's parameters came with the number 0 then, and a game that
    /// changed the strength of a force that played, and nothing else, was not
    /// heard: a Logitech G27 stayed limp.
    /// <para>The reports are the ones Windows 11 wrote to a virtual controller
    /// of HIDMaestro 2.4.5, recorded on 2026-12-28.</para>
    /// </summary>
    public sealed class FfbEffectNumbersTests
    {
        private const int Constant = 1, Ramp = 2, Sine = 4, Spring = 8, Damper = 9;
        private const int Endless = 0xFFFF;

        private readonly HMaestroFfbDecoder _game = new(null);
        private readonly Vibration _frame = new();
        private long _ms = 1_000_000;
        /// <summary>The PID State published last.</summary>
        private (int Effect, PidStateFlags Flags) _state;
        /// <summary>Every effect PID State named, and whether it played, since
        /// the test last looked.</summary>
        private readonly List<(int Effect, bool Plays)> _told = new();

        public FfbEffectNumbersTests() => _game.PublishState = (effect, flags) =>
        {
            _state = (effect, flags);
            _told.Add((effect, flags.HasFlag(PidStateFlags.EffectPlaying)));
        };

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

        private static string Hex(params byte[][] parts) => string.Concat(parts.Select(Convert.ToHexString));

        private static byte[] Of(short value) => BitConverter.GetBytes(value);

        private static string Force(int number, short level) => $"15:{number:X2}" + Hex(Of(level));
        private static string Wave(int number, short level, short offset = 0, uint period = 50)
            => $"14:{number:X2}" + Hex(Of(level), Of(offset), Of(0), BitConverter.GetBytes(period));
        private static string Slope(int number, short from, short to) => $"16:{number:X2}" + Hex(Of(from), Of(to));
        private static string Condition(int number, short coefficient, short center = 0, int axis = 0)
            => $"13:{number:X2}{axis:X2}" + Hex(Of(center), Of(coefficient), Of(coefficient), Of(10000), Of(10000), Of(0));
        private static string FadeIn(int number, uint ms) => $"12:{number:X2}00000000" + Hex(BitConverter.GetBytes(ms), new byte[4]);

        private static string Set(int number, int type, int duration = Endless)
            => $"11:{number:X2}{type:X2}" + Hex(BitConverter.GetBytes((ushort)duration)) + "000000000000FFFF04FF1F000000000000";
        private static string Start(int number) => $"1A:{number:X2}0101";
        private static string Stop(int number) => $"1A:{number:X2}0300";
        /// <summary>The game lets go of the effect, and its number is free.</summary>
        private static string Free(int number) => $"1B:{number:X2}";
        private const string Reset = "1C:04";

        private static int Level(Vibration frame) => frame.HasDirectionalData ? frame.SignedMagnitude : 0;

        /// <summary>The builders above make what was recorded.</summary>
        [Fact]
        public void TheReportsAreTheRecordedOnes()
        {
            Assert.Equal("15:018813", Force(1, 5000));
            Assert.Equal("14:02A00F0000000032000000", Wave(2, 4000));
            Assert.Equal("13:01006400401F401F102710270000", Condition(1, 8000, 100));
            Assert.Equal("13:0101C800A00FA00F102710270000", Condition(1, 4000, 200, axis: 1));
            Assert.Equal("11:0204FFFF000000000000FFFF04FF1F000000000000", Set(2, Sine));
            Assert.Equal(("1A:010101", "1A:010300", "1B:01"), (Start(1), Stop(1), Free(1)));
        }

        // ── A change of the effect that plays ──

        [Fact]
        public void AForceChangedWhileItPlays_IsPlayedAtOnce()
        {
            Assert.Equal(0, Level(Writes(Force(1, 0), Set(1, Constant), Start(1))));
            foreach (short level in new short[] { 6000, 6100, -3000, 0, 5000 })
                Assert.Equal(level, Level(After(16, Force(1, level))));
            Assert.Equal(5000, Level(After(16, Start(1))));
        }

        /// <summary>irFFB steers with a wave of no strength around an
        /// offset (irFFB.cpp, line 249). A wave without a period goes on with
        /// the one it has.</summary>
        [Fact]
        public void AWaveChangedWhileItPlays_IsPlayedAtOnce()
        {
            Assert.Equal(0, Level(Writes(Wave(1, 0, 0, uint.MaxValue), Set(1, Sine), Start(1))));
            var steering = After(3, Wave(1, 0, 6000, uint.MaxValue));
            Assert.Equal((FfbEffectTypes.Const, 6000), (steering.EffectType, Level(steering)));

            var shake = After(3, Wave(1, 2000));
            Assert.Equal((FfbEffectTypes.Sine, 2000, 50u), (shake.EffectType, Level(shake), shake.Period));
            shake = After(3, Wave(1, 3000, 0, 0));
            Assert.Equal((FfbEffectTypes.Sine, 3000, 50u), (shake.EffectType, Level(shake), shake.Period));
        }

        [Fact]
        public void ARampAndAFadeInChangedWhileTheyPlay_ArePlayedAtOnce()
        {
            Writes(Slope(1, 1000, 9000), Set(1, Ramp, 2000), Start(1));
            Assert.Equal(5000, Level(After(1000)));
            Assert.Equal(-5000, Level(Writes(Slope(1, -5000, -5000))));

            Writes(Stop(1), Force(2, 8000), FadeIn(2, 1000), Set(2, Constant), Start(2));
            Assert.Equal(4000, Level(After(500)));
            Assert.Equal(8000, Level(Writes(FadeIn(2, 400))));
        }

        // ── Several at once ──

        /// <summary>Two of a kind play, and each is changed by its own
        /// number.</summary>
        [Fact]
        public void TwoOfAKind_EachTakesItsOwnChange()
        {
            Writes(Force(1, 5000), Set(1, Constant), Start(1), Force(2, 1000), Set(2, Constant), Start(2));
            Assert.Equal(6000, Level(_frame));
            Assert.Equal(8000, Level(After(16, Force(2, 3000))));
            Assert.Equal(1000, Level(After(16, Force(1, -2000))));
            Assert.Equal(-2000, Level(After(16, Stop(2))));

            Writes(Reset, Condition(1, 6000), Set(1, Spring), Start(1), Condition(2, 2000), Set(2, Damper), Start(2));
            var both = After(16, Condition(2, 9000)).Beside.Conditions;
            Assert.Equal((6000, 9000), (both.Spring.PositiveCoefficient, both.Damper.PositiveCoefficient));
            both = After(16, Condition(1, 500)).Beside.Conditions;
            Assert.Equal((500, 9000), (both.Spring.PositiveCoefficient, both.Damper.PositiveCoefficient));
        }

        /// <summary>A strength that is set while the effect is stopped waits
        /// for its start and goes to no other effect.</summary>
        [Fact]
        public void AStoppedForce_PlaysAtItsStartWhatItWasChangedTo()
        {
            Writes(Force(1, 5000), Set(1, Constant), Start(1), Stop(1));
            After(16, Force(1, 8000));
            Assert.Equal(1000, Level(After(500, Wave(2, 1000), Set(2, Sine), Start(2))));
            After(16, Stop(2));
            Assert.Equal(8000, Level(After(16, Start(1))));
        }

        /// <summary>HIDMaestro numbers 40 effects, and all of them play.</summary>
        [Fact]
        public void FortyForces_PlayAtOnce()
        {
            for (int number = 1; number <= 40; number++)
                Assert.Equal(number * 100, Level(Writes(Force(number, 100), Set(number, Constant), Start(number))));
            for (int number = 1; number <= 40; number++)
                Assert.Equal((40 - number) * 100, Level(Writes(Stop(number), Free(number))));
        }

        /// <summary>The two reports of a spring on two axes name the axis. A
        /// wheel turns on the first.</summary>
        [Fact]
        public void ASpringOnTwoAxes_HasEachAtItsPlace()
        {
            Writes(Condition(1, 8000, 100), Condition(1, 4000, 200, axis: 1), Set(1, Spring), Start(1));
            Assert.Equal((2, 8000, 100, 4000, 200), Axes());
            After(16, Condition(1, 3000, 400, axis: 1));
            Assert.Equal((2, 8000, 100, 3000, 400), Axes());

            // A damper on two axes leaves both of the spring's.
            After(16, Condition(2, 1000), Condition(2, 2000, axis: 1), Set(2, Damper), Start(2));
            Assert.Equal((8000, 1000), (_frame.Beside.Conditions.Spring.PositiveCoefficient, _frame.Beside.Conditions.Damper.PositiveCoefficient));
            After(16, Stop(2));
            Assert.Equal((2, 8000, 100, 3000, 400), Axes());

            (int, int, int, int, int) Axes() => (_frame.ConditionAxisCount,
                _frame.ConditionAxes[0].PositiveCoefficient, _frame.ConditionAxes[0].Offset,
                _frame.ConditionAxes[1].PositiveCoefficient, _frame.ConditionAxes[1].Offset);
        }

        // ── A number that is given again ──

        /// <summary>The driver gives a released number to the game's next
        /// effect, which has nothing of the one before: no fade, no second
        /// axis, and no force until its own start.</summary>
        [Fact]
        public void ANumberGivenAgain_IsANewEffect()
        {
            Writes(Force(1, 8000), FadeIn(1, 400), Set(1, Constant), Start(1));
            Assert.Equal(0, Level(Writes(Stop(1), Free(1), Force(1, 5000), Set(1, Constant))));
            Assert.Equal(5000, Level(Writes(Start(1))));

            Writes(Stop(1), Free(1), Condition(1, 8000), Condition(1, 4000, axis: 1), Set(1, Spring), Start(1));
            Writes(Free(1), Condition(1, 3000), Set(1, Spring), Start(1));
            Assert.Equal((1, 3000), (_frame.ConditionAxisCount, _frame.ConditionAxes[0].PositiveCoefficient));
        }

        /// <summary>A reset frees every number, so what a closed game left
        /// under them is gone.</summary>
        [Fact]
        public void AReset_EndsEveryEffect()
        {
            Writes(Force(1, 8000), Set(1, Constant), Start(1), Force(2, 500), Set(2, Constant), Start(2));
            Assert.Equal(0, Level(Writes(Reset)));
            Assert.Equal(0, Level(Writes(Set(1, Constant), Start(1))));
        }

        /// <summary>A game that uses Windows.Gaming.Input finds the forces
        /// stopped, switched off and reset by Windows, which never switches
        /// them on (measured on December 28, 2026). A reset does that, and it
        /// ends a pause (PID 1.0, Device Reset).</summary>
        [Fact]
        public void AReset_SwitchesTheForcesOn()
        {
            Writes("1D:40", "1C:05", "1C:03", "1C:02");
            Assert.Equal(0, Level(Writes(Force(1, 8000), Set(1, Constant), Start(1))));
            Writes(Reset, "1D:FF");
            Assert.Equal(8000, Level(Writes(Force(1, 8000), Set(1, Constant), Start(1))));
        }

        // ── What PID State says ──

        /// <summary>PID State names one effect and says whether that one
        /// plays (HIDMaestro's HMPidState.cs, EffectPlaying). Another effect
        /// that goes on has no say in it.</summary>
        [Fact]
        public void PidState_SaysWhetherTheEffectItNamesPlays()
        {
            Writes(Force(1, 100), Set(1, Constant), Start(1));
            Assert.Equal((1, true), State());
            Writes(Force(2, 100), Set(2, Constant), Start(2));
            Assert.Equal((2, true), State());
            Writes(Stop(2));
            Assert.Equal((2, false), State());
            Writes("1C:01");
            Assert.Equal((2, false), State());

            // The end of its duration.
            Writes(Force(3, 100), Set(3, Constant, 100), Start(3));
            Assert.Equal((3, true), State());
            After(100);
            Assert.Equal((3, false), State());
            Writes(Start(3), Start(2));
            After(100);
            Assert.Equal((3, false), State());

            // An effect that is let go of is not named, and another one that
            // is leaves the name alone.
            Writes(Start(2), Free(3));
            Assert.Equal((2, true), State());
            Writes(Free(2));
            Assert.Equal((0, false), State());

            Writes(Stop(1));
            Assert.Equal((1, false), State());
            Writes(Start(1), "1C:05");
            Assert.Equal((1, true), State());
            Assert.True(_state.Flags.HasFlag(PidStateFlags.DeviceIsPaused));
            Writes("1C:06", "1C:03");
            Assert.Equal((1, false), State());
            Writes(Start(1), Reset);
            Assert.Equal((0, false), State());
            Assert.Equal(PidStateFlags.ActuatorsEnabled | PidStateFlags.ActuatorPower, _state.Flags);

            (int, bool) State() => (_state.Effect, _state.Flags.HasFlag(PidStateFlags.EffectPlaying));
        }

        /// <summary>A game takes an effect for playing until a PID State that
        /// names it says it is over, so each effect that ends needs one of its
        /// own (read_device_state in Wine's joystick_hid.c). A game that waits
        /// for the end of a force before it plays it again plays it once
        /// otherwise.</summary>
        [Fact]
        public void EveryEffectThatEnds_GetsAPidStateOfItsOwn()
        {
            string[] three = [Force(1, 100), Set(1, Constant, 100), Force(2, 100), Set(2, Constant, 100), Force(3, 100), Set(3, Constant)];

            // Two run out in one pass, the third goes on.
            Writes([.. three, Start(1), Start(2), Start(3)]);
            Assert.Equal(new[] { (1, true), (2, true), (3, true) }, Told());
            After(100);
            Assert.Equal(new[] { (1, false), (2, false) }, Told());

            // Start Solo ends the others, and one that did not play is not named.
            Writes(Start(1), Start(3));
            Told();
            Writes("1A:020201");
            Assert.Equal(new[] { (1, false), (3, false), (2, true) }, Told());

            // Stop All ends every one.
            Writes(Start(1), Start(3));
            Told();
            Writes("1C:03");
            Assert.Equal(new[] { (1, false), (2, false), (3, false) }, Told().Distinct());

            (int, bool)[] Told() { var told = _told.ToArray(); _told.Clear(); return told; }
        }

        // ── The controllers ──

        /// <summary>Every controller PadForge offers that takes forces asks
        /// Windows for the numbers, and lists the stick's X axis before its Y
        /// axis: a program that steers with the first axis that takes a force
        /// pushes the wheel then (SDL_HAPTIC_STEERING_AXIS).</summary>
        [Fact]
        public void EveryControllerWithForces_NumbersItsEffects()
        {
            var withForces = HMaestroProfileCatalog.AllProfiles
                .Where(p => HMaestroVirtualController.DescriptorHasPidFfbBlock(p.DescriptorHex)).ToList();
            Assert.Contains(withForces, p => p.Id == HMaestroProfileCatalog.CustomProfileId);
            Assert.Contains(withForces, p => p.Id == "sidewinder-force-feedback-2");
            foreach (var profile in withForces)
            {
                var (features, axes) = Declared(Convert.FromHexString(profile.DescriptorHex));
                Assert.True(features.Contains(CreateNewEffect) && features.Contains(BlockLoad) && features.Contains(Pool),
                    $"{profile.Id} leaves the numbers to Windows");
                Assert.True(axes.IndexOf(X) >= 0 && axes.IndexOf(X) < axes.IndexOf(Y), $"{profile.Id} lists Y first");
            }
        }

        /// <summary>A controller read in with Manage Profiles from one that
        /// HIDMaestro 2.4.4 made keeps that version's description, in which
        /// Windows asked for no numbers. HIDMaestro brings it up to date as it
        /// loads, so a game's forces play on it as on the others.</summary>
        [Fact]
        public void AControllerSavedByAnOlderVersion_NumbersItsEffects()
        {
            var (before, _) = Declared(Convert.FromHexString(CustomOf244));
            Assert.Contains(CreateNewEffect, before);
            Assert.DoesNotContain(BlockLoad, before);

            const string id = "padforge-test-old-forces-user";
            string json = $$"""
                { "id": "{{id}}", "name": "Custom", "vendor": "Custom", "vid": "0xBEEF", "pid": "0xF000",
                  "productString": "PadForge Game Controller", "manufacturerString": "PadForge",
                  "type": "gamepad", "connection": "usb", "descriptor": "{{CustomOf244}}" }
                """;
            using var ctx = HMaestroContexts.ForProfiles();
            Assert.Empty(HMaestroProfileCatalog.LoadUserProfiles(ctx, new[] { json }));
            var loaded = ctx.GetProfile(id);
            Assert.True(HMaestroVirtualController.DescriptorHasPidFfbBlock(loaded.DescriptorHex));
            var (features, axes) = Declared(Convert.FromHexString(loaded.DescriptorHex));
            Assert.True(features.Contains(CreateNewEffect) && features.Contains(BlockLoad) && features.Contains(Pool),
                "Windows writes the number 0 into the reports of this controller's effects");
            Assert.True(axes.IndexOf(X) >= 0 && axes.IndexOf(X) < axes.IndexOf(Y), "Y is listed before X");
        }

        /// <summary>PadForge's Custom controller as HIDMaestro 2.4.4 described it.</summary>
        private const string CustomOf244 =
            "05010904A1018501A10009300931150027FFFF0000950275108102C0A10009320935150027FFFF0000950275108102C005010933150027FFFF000095" +
            "017510810205010934150027FFFF000095017510810205010939150025073500463B0166140075089501814245006500050919012910150025019510" +
            "75018102050F0921A1028511092215012528350145287508950191020925A102092609270930093109320933093409400941094209430929250C1501" +
            "3501450C750895019100C009500954095109A7150026FF7F350046FF7F66031055FD75109504910255006600000952150026FF003500461027750895" +
            "019102095315012508350145087508950191020955A10205010930093115002501750195029102C0050F095695019102950591030957A1020B01000A" +
            "000B02000A0066140055FE150027FF7F0000350047A08C00006600007510950291025500660000C0050F0958A1020B01000A000B02000A0026FD7F75" +
            "1095029102C0C0095AA102851209221501252835014528750895019102095B095D160000261027360000461027751095029102095C095E66031055FD" +
            "27FF7F000047FF7F00007520910245006600005500C0095FA10285130922150125283501452875089501910209231500250335004503750495019102" +
            "0958A1020B01000A000B02000A00750295029102C016F0D826102736F0D8461027096075109501910236F0D846102709610962950291021600002610" +
            "2736000046102709630964751095029102096516000026102736000046102795019102C0096EA1028514092215012528350145287508950191020970" +
            "160000261027360000461027751095019102096F16F0D826102736F0D8461027950175109102097166140055FE1500279F8C00003500479F8C000075" +
            "10950191020972150027FF7F0000350047FF7F000066031055FD7520950191026600005500C00973A102851509221501252835014528750895019102" +
            "097016F0D826102736F0D8461027751095019102C00974A1028516092215012528350145287508950191020975097616F0D826102736F0D846102775" +
            "1095029102C00968A102851709221501252835014528750895019102096C1500261027350046102775109501910209691581257F350046FF00750895" +
            "0C920201C00966A10285180501093009311581257F350046FF00750895029102C0050F0977A102851A092215012528350145287508950191020978A1" +
            "020979097A097B15012503750895019100C0097C150026FF00350046FF009102C00990A102851B09222528150135014528750895019102C00996A102" +
            "851C099709980999099A099B099C15012506750895019100C0097DA102851D097E150026FF003500461027750895019102C0096BA102851E09221501" +
            "252835014528750895019102096D150026FF00350046FF00750895019102095166031055FD150026FF7F350046FF7F7510950191025500660000C009" +
            "ABA10285110925A102092609270930093109320933093409400941094209430929250C15013501450C75089501B100C00501093B150026FF01350046" +
            "FF01750A9501B1027506B101C0C0";

        private const uint CreateNewEffect = 0x0F00AB, BlockLoad = 0x0F0089, Pool = 0x0F007F, X = 0x010030, Y = 0x010031;

        /// <summary>The collections a report descriptor's feature reports stand
        /// in, and its input usages in the order DirectInput lists them: the
        /// usages of one item from the last to the first.</summary>
        private static (HashSet<uint> Features, List<uint> Inputs) Declared(byte[] descriptor)
        {
            var features = new HashSet<uint>();
            var inputs = new List<uint>();
            var open = new Stack<uint>();
            var usages = new List<uint>();
            var pages = new Stack<uint>();
            uint page = 0;
            for (int at = 0; at < descriptor.Length;)
            {
                byte prefix = descriptor[at++];
                int size = (prefix & 3) == 3 ? 4 : prefix & 3;
                uint value = 0;
                for (int i = 0; i < size; i++) value |= (uint)descriptor[at + i] << (8 * i);
                at += size;
                switch (prefix & 0xFC)
                {
                    case 0x04: page = value; break;
                    case 0xA4: pages.Push(page); break;
                    case 0xB4: page = pages.Pop(); break;
                    case 0x08: usages.Add(size == 4 ? (value >> 16) << 16 | value & 0xFFFF : page << 16 | value); break;
                    case 0xA0: open.Push(usages.LastOrDefault()); usages.Clear(); break;
                    case 0xC0: open.Pop(); break;
                    case 0x80: inputs.AddRange(Enumerable.Reverse(usages)); usages.Clear(); break;
                    case 0x90: usages.Clear(); break;
                    case 0xB0: features.UnionWith(open); usages.Clear(); break;
                }
            }
            return (features, inputs);
        }
    }
}
