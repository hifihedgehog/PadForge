using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A Steam Deck persona's haptics (#338): how strong they are, that they
    /// end by themselves, and that they leave a running rumble alone. A tick
    /// on a trackpad (0xEA) with no end would leave both motors at its
    /// strength until a later command says 0, and on a bass shaker with a
    /// minimum output even the weakest is a hum that does not stop.
    /// </summary>
    public class DeckHapticStopTests
    {
        private const int Slot = 3;
        private const byte Off = 0, Tick = 1, Click = 2, Tone = 3, Rumble = 4, Noise = 5, Script = 6, Sweep = 7;

        private readonly Vibration[] _slots = Enumerable.Range(0, 16).Select(_ => new Vibration()).ToArray();
        private readonly object _deckLock = new();
        private readonly HMaestroVirtualController _vc;

        public DeckHapticStopTests() => _vc = Deck(_deckLock, _slots);

        /// <summary>A controller on <see cref="Slot"/>. The decode needs its
        /// lock and its motors. No device is made.</summary>
        private static HMaestroVirtualController Deck(object deckLock, Vibration[] slots)
        {
            var vc = (HMaestroVirtualController)RuntimeHelpers.GetUninitializedObject(typeof(HMaestroVirtualController));
            typeof(HMaestroVirtualController).GetField("_deckLock", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(vc, deckLock);
            vc.RegisterFeedbackCallback(Slot, slots);
            return vc;
        }

        /// <summary>A 0xEA feature report as Steam sends it: 64 bytes, 13 of
        /// them the message.</summary>
        private static byte[] Haptic(byte command, short durationMs, byte intensity = 4, sbyte gain = 2)
        {
            var report = new byte[64];
            report[0] = 0xEA;
            report[1] = 0x0D;
            report[2] = 1;
            report[3] = command;
            report[4] = intensity;
            report[5] = unchecked((byte)gain);
            report[8] = (byte)(durationMs & 0xFF);
            report[9] = (byte)((durationMs >> 8) & 0xFF);
            return report;
        }

        /// <summary>A 0x8F feature report as the Linux driver builds it
        /// (hid-steam.c steam_haptic_pulse): each pulse's length and the time
        /// after it in microseconds, the count and the gain.</summary>
        private static byte[] Pulses(ushort onUs, ushort offUs, ushort count, sbyte gain = 0)
        {
            var report = new byte[64];
            report[0] = 0x8F;
            report[1] = 8;
            report[2] = 2;
            report[3] = (byte)onUs; report[4] = (byte)(onUs >> 8);
            report[5] = (byte)offUs; report[6] = (byte)(offUs >> 8);
            report[7] = (byte)count; report[8] = (byte)(count >> 8);
            report[9] = unchecked((byte)gain);
            return report;
        }

        /// <summary>A 0xEB feature report, a game's rumble.</summary>
        private static byte[] GameRumble(ushort left, ushort right)
        {
            var report = new byte[64];
            report[0] = 0xEB;
            report[1] = 9;
            report[5] = (byte)left; report[6] = (byte)(left >> 8);
            report[7] = (byte)right; report[8] = (byte)(right >> 8);
            return report;
        }

        private void Send(byte[] report) => _vc.DecodeDeckFeature(report, _vc.Motors);

        /// <summary>What a haptic plays at. The lock holds its stop back while
        /// the motors are read.</summary>
        private ushort StrengthOf(byte[] report)
        {
            lock (_deckLock)
            {
                Send(report);
                return Strength();
            }
        }

        /// <summary>What both motors and the pack have now.</summary>
        private ushort Strength()
        {
            ushort strength = _vc.Motors.LeftMotorSpeed;
            AssertLevel(strength, strength);
            return strength;
        }

        private void AssertLevel(ushort left, ushort right)
        {
            Assert.Equal((left, right), (_vc.Motors.LeftMotorSpeed, _vc.Motors.RightMotorSpeed));
            Assert.Equal(LfeOutputState.Pack(left, right, 0, 0), _vc.InboundRumblePack);
        }

        private bool Reaches(ushort left, ushort right) => SpinWait.SpinUntil(() => _vc.Motors.LeftMotorSpeed == left
            && _vc.Motors.RightMotorSpeed == right && _vc.InboundRumblePack == LfeOutputState.Pack(left, right, 0, 0), 10_000);

        private bool GoesSilent() => Reaches(0, 0);

        /// <summary>Returns once a tick sent before this call is due to end:
        /// another controller has played three of them, one after the
        /// other.</summary>
        private static void ATicksLengthPasses()
        {
            var gate = new object();
            var other = Deck(gate, new[] { new Vibration(), new Vibration(), new Vibration(), new Vibration() });
            for (int i = 0; i < 3; i++)
            {
                lock (gate)
                {
                    other.DecodeDeckFeature(Haptic(Tick, 0), other.Motors);
                    Assert.True(other.Motors.LeftMotorSpeed > 0, "the other controller's tick has no strength");
                }
                Assert.True(SpinWait.SpinUntil(() => other.Motors.LeftMotorSpeed == 0, 10_000), "the other controller's tick did not end");
            }
        }

        [Theory]
        [InlineData(Tick, (short)0x7FFF)]
        [InlineData(Click, (short)-1)]
        [InlineData(Script, (short)0x7FFF)]
        [InlineData(Tone, (short)60)]
        public void AHapticEndsByItself(byte command, short durationBytes)
        {
            Assert.True(StrengthOf(Haptic(command, durationBytes)) > 0);
            Assert.True(GoesSilent(), "the haptic did not end");
        }

        /// <summary>The packet has a duration for a tone, a rumble, noise and
        /// a sweep. A tick and a click have a length of their own, whatever
        /// those bytes hold.</summary>
        [Theory]
        [InlineData(Off, (short)300, 0)]
        [InlineData(Tick, (short)300, 50)]
        [InlineData(Tick, (short)-1, 50)]
        [InlineData(Click, (short)300, 150)]
        [InlineData(Click, (short)-1, 150)]
        [InlineData(Tone, (short)300, 300)]
        [InlineData(Rumble, (short)1200, 1200)]
        [InlineData(Noise, (short)40, 40)]
        [InlineData(Sweep, (short)700, 700)]
        [InlineData(Tone, (short)0x7FFF, 0x7FFF)]
        [InlineData(Tone, (short)-1, -1)]
        [InlineData(Script, (short)300, 150)]
        public void ALengthFromThePacketIsUsedWhereTheCommandHasOne(byte command, short durationBytes, int expectedMs)
            => Assert.Equal(expectedMs, HMaestroVirtualController.DeckHapticMs(Haptic(command, durationBytes)));

        /// <summary>A packet too short for a duration still ends.</summary>
        [Fact]
        public void AToneWithNoDurationInItsPacketEnds()
            => Assert.Equal(150, HMaestroVirtualController.DeckHapticMs(Haptic(Tone, 0).AsSpan(0, 8)));

        /// <summary>The strength is the gain in dB, -24 to +6, times the
        /// intensity's step, 1 to 5, as InputPlumber scales the same two
        /// bytes: (gain + 24) * (intensity + 1) / 150 of a motor's range.
        /// 0 dB is the plain strength of a haptic, and Handheld Companion's
        /// three strengths are -7, -1 and 5 dB at intensity 0.</summary>
        [Theory]
        [InlineData(0, 0, 10485)]
        [InlineData(0, -7, 7427)]
        [InlineData(0, -1, 10048)]
        [InlineData(0, 5, 12670)]
        [InlineData(0, 6, 13107)]
        [InlineData(2, 0, 31456)]
        [InlineData(4, 2, 56797)]
        [InlineData(4, 6, 65535)]
        // Silence. SteamHapticsSinger ends a note with a gain of 0x80.
        [InlineData(0, -24, 0)]
        [InlineData(4, -24, 0)]
        [InlineData(0, -128, 0)]
        [InlineData(4, -128, 0)]
        // Past the two ranges, the end of each.
        [InlineData(4, 127, 65535)]
        [InlineData(255, 6, 65535)]
        [InlineData(255, -24, 0)]
        public void AHapticsStrengthIsItsGainAndItsIntensity(byte intensity, sbyte gain, int strength)
            => Assert.Equal(strength, StrengthOf(Haptic(Tick, 0, intensity, gain)));

        /// <summary>All 65,536 pairs of the two bytes: more gain or more
        /// intensity is never softer, so none of them wraps around, and at
        /// -24 dB and below every intensity is silent.</summary>
        [Fact]
        public void NoStrengthWrapsAround()
        {
            var softer = new int[256];
            for (int intensity = 0; intensity < 256; intensity++)
            {
                int before = 0;
                for (int gain = sbyte.MinValue; gain <= sbyte.MaxValue; gain++)
                {
                    Send(Haptic(Tone, -1, (byte)intensity, (sbyte)gain));
                    int strength = _vc.Motors.LeftMotorSpeed;
                    if (strength < before || strength < softer[gain + 128] || (gain <= -24 && strength != 0))
                        Assert.Fail($"intensity {intensity} and gain {gain} play at {strength}, after {before} and {softer[gain + 128]}");
                    softer[gain + 128] = before = strength;
                }
                Assert.Equal(Math.Min(intensity + 1, 5) * 13107, before);
            }
        }

        /// <summary>Two haptics of one strength: the first one's stop comes
        /// while the second still plays, and leaves it alone.</summary>
        [Fact]
        public void ANewerCommandOutlivesTheStopOfAnOlderOne()
        {
            Send(Haptic(Tick, 0));
            ushort strength = StrengthOf(Haptic(Tone, -1));
            Assert.True(strength > 0);
            ATicksLengthPasses();
            AssertLevel(strength, strength);
        }

        [Fact]
        public void OffIsSilenceWhateverStrengthItNames()
        {
            Assert.True(StrengthOf(Haptic(Tone, -1)) > 0);
            Send(Haptic(Off, 300));
            AssertLevel(0, 0);
        }

        /// <summary>0x8F, 25 pulses 2 ms apart, ends, and 0xEB plays until the
        /// next command.</summary>
        [Fact]
        public void APulseTrainEndsAndATriggerRumbleStays()
        {
            Assert.Equal(65535, StrengthOf(Pulses(0, 2000, 25)));
            Assert.True(GoesSilent(), "the pulse train did not end");

            Send(GameRumble(0x1234, 0x5678));
            ATicksLengthPasses();
            AssertLevel(0x1234, 0x5678);
        }

        /// <summary>A train lasts its pulses and the time after each, with
        /// long pulses and with long pauses: 30 times 21 ms are 630 ms. Either
        /// part alone would be 600 or 30 ms. A stop is never early by more than
        /// a tick of the system clock, so 614 ms is the least a right one
        /// takes.</summary>
        [Theory]
        [InlineData((ushort)20_000, (ushort)1_000)]
        [InlineData((ushort)1_000, (ushort)20_000)]
        public void APulseTrainLastsItsPulsesAndTheTimeBetweenThem(ushort onUs, ushort offUs)
        {
            var clock = Stopwatch.StartNew();
            Assert.True(StrengthOf(Pulses(onUs, offUs, 30)) > 0);
            Assert.True(GoesSilent(), "the pulse train did not end");
            Assert.True(clock.ElapsedMilliseconds >= 610, $"the train ended after {clock.ElapsedMilliseconds} ms");
        }

        /// <summary>A train's gain is a signed number of dB, as a haptic's
        /// is, so a softer train plays below the plain one. Read as 0 to 255,
        /// -24 would be the loudest of all. A train of no pulses plays
        /// nothing.</summary>
        [Fact]
        public void ASofterPulseTrainPlaysSofter()
        {
            int soft = StrengthOf(Pulses(5000, 5000, 2, gain: -24));
            int plain = StrengthOf(Pulses(5000, 5000, 2));
            int loud = StrengthOf(Pulses(5000, 5000, 2, gain: 6));
            Assert.True(soft < plain && plain < loud, $"-24 dB plays at {soft}, 0 dB at {plain}, 6 dB at {loud}");
            Assert.Equal(0, StrengthOf(Pulses(5000, 5000, 1, gain: -24)));
            Assert.Equal(0, StrengthOf(Pulses(5000, 5000, 0, gain: 6)));
        }

        /// <summary>A game rumbles (0xEB) and a finger moves on a trackpad.
        /// The rumble goes on when the tick ends, and when a pulse train
        /// does.</summary>
        [Fact]
        public void ARunningRumbleGoesOnWhenAHapticEnds()
        {
            Send(GameRumble(0x1234, 0x5678));
            Send(Haptic(Tick, 0));
            Assert.True(Reaches(0x1234, 0x5678), "the tick ended the rumble");
            Send(Pulses(1000, 1000, 25));
            Assert.True(Reaches(0x1234, 0x5678), "the pulse train ended the rumble");
        }

        /// <summary>While both play, each motor has the stronger of the
        /// two.</summary>
        [Fact]
        public void AHapticOverARumblePlaysTheStrongerOfTheTwo()
        {
            ushort haptic = StrengthOf(Haptic(Tone, -1));
            Assert.InRange(haptic, 2, ushort.MaxValue - 1);
            Send(GameRumble((ushort)(haptic - 1), (ushort)(haptic + 1)));
            Send(Haptic(Tone, -1));
            AssertLevel(haptic, (ushort)(haptic + 1));
        }

        /// <summary>Off ends the haptic and leaves the rumble.</summary>
        [Fact]
        public void OffLeavesARunningRumble()
        {
            Send(GameRumble(0x1234, 0x5678));
            Send(Haptic(Tone, -1));
            Send(Haptic(Off, 0));
            AssertLevel(0x1234, 0x5678);
        }

        /// <summary>A rumble the game has stopped is over: no haptic brings
        /// it back.</summary>
        [Fact]
        public void AStoppedRumbleStaysStopped()
        {
            Send(GameRumble(0x1234, 0x5678));
            Send(GameRumble(0, 0));
            AssertLevel(0, 0);
            Assert.True(StrengthOf(Haptic(Tick, 0)) > 0);
            Assert.True(GoesSilent(), "the haptic did not end in silence");
        }

        /// <summary>A stop that is due while a newer command holds the lock
        /// waits for it, and by then it is the newer one's motors it would
        /// clear.</summary>
        [Fact]
        public void AStopWaitsForTheLock()
        {
            lock (_deckLock)
            {
                Send(Haptic(Tick, 0));
                ushort strength = Strength();
                Assert.True(strength > 0);
                ATicksLengthPasses();
                AssertLevel(strength, strength);
            }
            Assert.True(GoesSilent(), "the haptic did not end");
        }

        /// <summary>A command that comes while a stop holds the lock waits for
        /// it, so the stop cannot clear what the command set.</summary>
        [Fact]
        public void ACommandWaitsForTheLock()
        {
            var game = new Thread(() => Send(Haptic(Tone, -1))) { IsBackground = true };
            lock (_deckLock)
            {
                game.Start();
                Assert.True(SpinWait.SpinUntil(() => !game.IsAlive || (game.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, 10_000),
                    "the command neither ran nor waited");
                AssertLevel(0, 0);
            }
            Assert.True(game.Join(10_000), "the command did not go on");
            Assert.True(Strength() > 0);
        }

        /// <summary>A controller moved to another slot between a tick and
        /// its stop: a reorder moves its motors with it, and the tick ends
        /// there.</summary>
        [Fact]
        public void AStopAfterAMoveEndsTheHapticOnTheNewSlot()
        {
            lock (_deckLock)
            {
                Send(Haptic(Tick, 0));
                (_slots[5], _slots[Slot]) = (_vc.Motors, new Vibration());
                _vc.FeedbackPadIndex = 5;
                Assert.True(_slots[5].LeftMotorSpeed > 0 && _slots[5].RightMotorSpeed > 0);
            }
            Assert.True(SpinWait.SpinUntil(() => _slots[5].LeftMotorSpeed == 0
                && _slots[5].RightMotorSpeed == 0 && _vc.InboundRumblePack == 0, 10_000), "the haptic did not end");
        }

        /// <summary>A controller taken away between a tick and its stop: its
        /// pack goes silent, and the motors of the slot's next controller are
        /// left alone.</summary>
        [Fact]
        public void AStopAfterTheControllerIsGoneLeavesTheNextOnesMotors()
        {
            HMaestroVirtualController next;
            lock (_deckLock)
            {
                Send(Haptic(Tick, 0));
                _vc.UnregisterFeedback();
                next = Deck(new object(), _slots);
                next.Motors.LeftMotorSpeed = next.Motors.RightMotorSpeed = 0x4321;
            }
            Assert.True(SpinWait.SpinUntil(() => _vc.InboundRumblePack == 0, 10_000), "the pack kept the tick");
            lock (_deckLock) { } // the stop has let go
            Assert.Equal((0x4321, 0x4321), ((int)next.Motors.LeftMotorSpeed, (int)next.Motors.RightMotorSpeed));
        }

        /// <summary>The commands as HIDMaestro hands them to the output
        /// handler. A Deck's reports have no ID, so a report's first byte, the
        /// command, is the packet's ReportId and the rest its Data
        /// (HMOutputPacket.ReportId). The data starts with the length, so no
        /// command is found there.</summary>
        [Fact]
        public void TheOutputHandlerTakesEveryCommand()
        {
            var profile = HMaestroProfileCatalog.GetProfileById("steam-deck-composite");
            byte[] items = Convert.FromHexString(profile.DescriptorHex);
            for (int i = 0; i < items.Length; i += 1 + ((items[i] & 3) == 3 ? 4 : items[i] & 3))
                Assert.True((items[i] & 0xFC) != 0x84, "the Deck's descriptor has a report ID");

            typeof(HMaestroVirtualController).GetField("_profile", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(_vc, profile);
            var handler = VirtualControllerLifecycleAudit16Tests.OutputHandlers(_vc, Slot, _slots).Received;
            void Take(byte[] report) => handler(null, new HMOutputPacket(HMOutputSource.HidFeature, report[0], report.AsMemory(1), 1));
            lock (_deckLock)
            {
                Take(GameRumble(0x1234, 0x5678));
                AssertLevel(0x1234, 0x5678);
                Take(GameRumble(0, 0));
                AssertLevel(0, 0);
                Take(Haptic(Tone, -1));
                Assert.True(Strength() > 0, "the haptic plays nothing");
                Take(Haptic(Off, 0));
                AssertLevel(0, 0);
                Take(Pulses(5000, 5000, 2));
                Assert.True(Strength() > 0, "the pulse train plays nothing");
            }
        }
    }
}
