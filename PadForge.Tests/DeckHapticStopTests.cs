using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A Steam Deck persona's haptics (#338) end by themselves. A tick on a
    /// trackpad (0xEA) used to leave both motors at its strength until a
    /// later command said 0. On a bass shaker with a minimum output even the
    /// weakest of them is a hum that does not stop.
    /// </summary>
    public class DeckHapticStopTests
    {
        private const int Slot = 3;
        private const byte Off = 0, Tick = 1, Click = 2, Tone = 3, Rumble = 4, Noise = 5, Script = 6, Sweep = 7;

        /// <summary>What intensity 4 and a gain of 2 make: 4 + 2 * 8, as a u16.</summary>
        private const ushort Level = 20 * 257;

        private readonly Vibration[] _slots = Enumerable.Range(0, 16).Select(_ => new Vibration()).ToArray();
        private readonly object _deckLock = new();
        private readonly HMaestroVirtualController _vc;

        public DeckHapticStopTests()
        {
            // The decode needs its lock and its motors. No device is made.
            _vc = (HMaestroVirtualController)RuntimeHelpers.GetUninitializedObject(typeof(HMaestroVirtualController));
            typeof(HMaestroVirtualController).GetField("_deckLock", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(_vc, _deckLock);
            _vc.RegisterFeedbackCallback(Slot, _slots);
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

        private void Send(byte[] report) => _vc.DecodeDeckFeature(report, _vc.Motors);

        private void AssertLevel(ushort left, ushort right)
        {
            Assert.Equal((left, right), (_slots[Slot].LeftMotorSpeed, _slots[Slot].RightMotorSpeed));
            Assert.Equal(LfeOutputState.Pack(left, right, 0, 0), _vc.InboundRumblePack);
        }

        private bool GoesSilent() => SpinWait.SpinUntil(() => _slots[Slot].LeftMotorSpeed == 0
            && _slots[Slot].RightMotorSpeed == 0 && _vc.InboundRumblePack == 0, 10_000);

        [Theory]
        [InlineData(Tick, (short)0x7FFF)]
        [InlineData(Click, (short)-1)]
        [InlineData(Script, (short)0x7FFF)]
        [InlineData(Tone, (short)60)]
        public void AHapticEndsByItself(byte command, short durationBytes)
        {
            lock (_deckLock) // holds the stop back while the level is read
            {
                Send(Haptic(command, durationBytes));
                AssertLevel(Level, Level);
            }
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

        /// <summary>Two haptics of one strength: the first one's stop comes
        /// while the second still plays, and leaves it alone.</summary>
        [Fact]
        public void ANewerCommandOutlivesTheStopOfAnOlderOne()
        {
            Send(Haptic(Tick, 0));
            Send(Haptic(Tone, -1));
            Thread.Sleep(250);
            AssertLevel(Level, Level);
        }

        [Fact]
        public void OffIsSilenceWhateverStrengthItNames()
        {
            Send(Haptic(Tone, -1));
            AssertLevel(Level, Level);
            Send(Haptic(Off, 300));
            AssertLevel(0, 0);
        }

        /// <summary>0x8F, 25 pulses of 2 ms, ends as before, and 0xEB plays
        /// until the next command.</summary>
        [Fact]
        public void APulseTrainEndsAndATriggerRumbleStays()
        {
            var pulses = new byte[64];
            pulses[0] = 0x8F;
            pulses[5] = 0xD0; pulses[6] = 0x07;
            pulses[7] = 25;
            lock (_deckLock)
            {
                Send(pulses);
                AssertLevel(255 * 257, 255 * 257);
            }
            Assert.True(GoesSilent(), "the pulse train did not end");

            var rumble = new byte[64];
            rumble[0] = 0xEB;
            rumble[5] = 0x34; rumble[6] = 0x12;
            rumble[7] = 0x78; rumble[8] = 0x56;
            Send(rumble);
            Thread.Sleep(250);
            AssertLevel(0x1234, 0x5678);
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
                (_slots[5], _slots[Slot]) = (_slots[Slot], new Vibration());
                _vc.FeedbackPadIndex = 5;
                Assert.Equal((Level, Level), (_slots[5].LeftMotorSpeed, _slots[5].RightMotorSpeed));
            }
            Assert.True(SpinWait.SpinUntil(() => _slots[5].LeftMotorSpeed == 0
                && _slots[5].RightMotorSpeed == 0 && _vc.InboundRumblePack == 0, 10_000), "the haptic did not end");
        }

        /// <summary>A controller taken away between a tick and its stop: its
        /// pack goes silent, and the motors belong to the slot's next
        /// controller.</summary>
        [Fact]
        public void AStopAfterTheControllerIsGoneLeavesTheNextOnesMotors()
        {
            lock (_deckLock)
            {
                Send(Haptic(Tick, 0));
                _vc.UnregisterFeedback();
                _slots[Slot].LeftMotorSpeed = _slots[Slot].RightMotorSpeed = 0x4321;
            }
            Assert.True(SpinWait.SpinUntil(() => _vc.InboundRumblePack == 0, 10_000), "the pack kept the tick");
            lock (_deckLock) { } // the stop has let go
            Assert.Equal((0x4321, 0x4321), ((int)_slots[Slot].LeftMotorSpeed, (int)_slots[Slot].RightMotorSpeed));
        }

        /// <summary>The handler hands a Deck persona's feature reports to the
        /// decode. It is subscribed on the SDK controller, which the test host
        /// never makes, so the call is read from the source.</summary>
        [Fact]
        public void TheOutputHandlerCallsTheDecode()
        {
            string src = ExtrasPageTests.RepoText("PadForge.App", "Common", "Input", "HMaestroVirtualController.cs").Replace("\r", "");
            int gate = src.IndexOf("&& DecodesDeckFeatureFeedback(_profile.Id)", StringComparison.Ordinal);
            int call = src.IndexOf("DecodeDeckFeature(data, motors);", StringComparison.Ordinal);
            Assert.True(gate > 0 && call > gate && call - gate < 200, "the handler no longer calls the decode behind its gate");
        }
    }
}
