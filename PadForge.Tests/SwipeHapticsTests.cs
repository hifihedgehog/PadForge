using System;
using System.IO;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Haptics;
using PadForge.Engine.Touchpad;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Discussion #219 swipe-haptic ticks: the travel-detent evaluator
    /// (semantics per SteamlessController ddb9117 ControllerManager.cpp
    /// :316-395, travel counted past the 2026 pad's own move threshold and
    /// ticks while a pad is held, #622), the one-shot pulse encoders
    /// (DS4MapperTest's 0x8F feedback packet, Valve's 0x82
    /// MsgHapticCommand), the Sony-side pulse cells (DS4MapperTest's 80 ms
    /// burst, max-combined with game rumble like audio-bass), and the
    /// settings round-trip legs.
    /// </summary>
    public class SwipeHapticsTests
    {
        // ─── Evaluator helpers ────────────────────────────────────────

        private static TouchpadInputState Pad(int fingers = 2) => new TouchpadInputState(fingers);

        private static void SetFinger(TouchpadInputState pad, int slot, bool down, float x, float y, int contactId)
        {
            pad.FingerDown[slot] = down;
            pad.FingerX[slot] = x;
            pad.FingerY[slot] = y;
            pad.FingerContactId[slot] = down ? contactId : -1;
        }

        private const float Tick = SwipeHapticsEvaluator.DefaultTickDistance; // 5000/65536 ≈ 0.0763

        // One reading per millisecond, PadForge's 1000 Hz poll.
        private long _now;
        private int Step(SwipeHapticsState st, TouchpadInputState pad) => SwipeHapticsEvaluator.Update(st, pad, ++_now);

        // ─── Evaluator: seed / travel / ticks ─────────────────────────

        [Fact]
        public void NewTouch_DoesNotTick()
        {
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.5f, 0.5f, 1);
            Assert.Equal(0, Step(st, pad));
        }

        [Fact]
        public void MoveThreshold_IsThePadsOwn1500Units()
        {
            // sc26re app/src/haptics.c:29, HAPTICS_LIZARD_MOVE_THRESHOLD on
            // the pad's 65536-unit axis span.
            Assert.Equal(1500f / 65536f, SwipeHapticsEvaluator.MoveThreshold);
            Assert.Equal(0.3f * Tick, SwipeHapticsEvaluator.MoveThreshold, 6);
        }

        [Fact]
        public void TravelPastThreshold_TicksOnce()
        {
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.10f, 0.5f, 1);
            Step(st, pad); // seed

            // Move just under one detent: no tick yet.
            SetFinger(pad, 0, true, 0.10f + Tick * 0.9f, 0.5f, 1);
            Assert.Equal(0, Step(st, pad));

            // Cross it: one tick, remainder carried.
            SetFinger(pad, 0, true, 0.10f + Tick * 1.4f, 0.5f, 1);
            Assert.Equal(1, Step(st, pad));
        }

        [Fact]
        public void LongSweep_EmitsMultipleTicksInOneFrame()
        {
            // SteamlessController's while-loop (ddb9117 :371-374) can emit
            // several ticks in one report when the travel spans multiple
            // detents.
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.05f, 0.5f, 1);
            Step(st, pad); // seed

            SetFinger(pad, 0, true, 0.05f + Tick * 3.5f, 0.5f, 1);
            Assert.Equal(3, Step(st, pad));

            // The 0.5 remainder still counts toward the next detent.
            SetFinger(pad, 0, true, 0.05f + Tick * 4.1f, 0.5f, 1);
            Assert.Equal(1, Step(st, pad));
        }

        [Fact]
        public void DiagonalTravel_IsEuclidean()
        {
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.2f, 0.2f, 1);
            Step(st, pad); // seed

            // dx = dy = Tick / sqrt(2) => Euclidean distance exactly one detent.
            float leg = Tick / MathF.Sqrt(2f) * 1.01f;
            SetFinger(pad, 0, true, 0.2f + leg, 0.2f + leg, 1);
            Assert.Equal(1, Step(st, pad));
        }

        [Fact]
        public void Lift_ResetsAccumulator()
        {
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.10f, 0.5f, 1);
            Step(st, pad); // seed
            SetFinger(pad, 0, true, 0.10f + Tick * 0.8f, 0.5f, 1);
            Assert.Equal(0, Step(st, pad)); // 80% banked

            // Lift, then a new touch continues from a fresh seed: the
            // banked 80% must NOT combine with the next 50% into a tick.
            SetFinger(pad, 0, false, 0f, 0f, -1);
            Step(st, pad);
            SetFinger(pad, 0, true, 0.5f, 0.5f, 2);
            Step(st, pad); // seed (no tick on the jump)
            SetFinger(pad, 0, true, 0.5f + Tick * 0.5f, 0.5f, 2);
            Assert.Equal(0, Step(st, pad));
        }

        [Fact]
        public void NewContactId_SameSlot_ReseedsInsteadOfTickingOnTheJump()
        {
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.1f, 0.1f, 1);
            Step(st, pad);

            // Same slot, new contact ID landing far away (finger lifted and
            // a new one landed between polls): the positional jump must not
            // register as travel.
            SetFinger(pad, 0, true, 0.9f, 0.9f, 2);
            Assert.Equal(0, Step(st, pad));
        }

        [Fact]
        public void Wobble_UnderTheMoveThreshold_NeverTicks_RestingOrHeld()
        {
            // A thumb resting on the pad, then pressing it down, wobbles
            // around one point. Summed reading to reading, two seconds of
            // this wobble is hundreds of detents. Counted from the anchor,
            // as the 2026 pad's lizard mode counts it, it is none.
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.5f, 0.5f, 1);
            Step(st, pad); // seed

            int ticks = 0;
            for (int i = 0; i < 2000; i++)
            {
                if (i == 1000) pad.Clicked = true; // the thumb presses down
                float ox = (i & 1) == 0 ? 0.2f : -0.2f;
                float oy = (i & 2) == 0 ? 0.2f : -0.2f;
                SetFinger(pad, 0, true, 0.5f + Tick * ox, 0.5f + Tick * oy, 1);
                ticks += Step(st, pad);
            }
            Assert.Equal(0, ticks);
        }

        [Fact]
        public void SlowCreep_CountsInFullOncePastTheThreshold()
        {
            // Each reading moves 0.04 of a detent, well under the threshold,
            // but the anchor stays put, so the creep counts every eighth
            // reading (0.32 of a detent) and none of it is lost.
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.10f, 0.5f, 1);
            Step(st, pad); // seed

            int ticks = 0;
            for (int i = 1; i <= 56; i++)
            {
                SetFinger(pad, 0, true, 0.10f + Tick * 0.04f * i, 0.5f, 1);
                ticks += Step(st, pad);
            }
            Assert.Equal(2, ticks); // seven counted moves of 0.32 = 2.24 detents
        }

        [Fact]
        public void HeldPad_KeepsTicking_AndThePressRestartsTravel()
        {
            // #622: the 2026 pad's lizard mode ticks while a pad is held
            // (sc26re app/src/haptics.c:772-802). The press restarts the
            // travel once it is confirmed, and nothing counts while it waits,
            // so the press itself never ticks.
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.10f, 0.5f, 1);
            Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, 1)); // seed
            SetFinger(pad, 0, true, 0.10f + Tick * 0.9f, 0.5f, 1);
            Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, 2)); // 90% banked

            // The press moves 60% more: counted, that would be 150%, a tick
            // on the click.
            pad.Clicked = true;
            SetFinger(pad, 0, true, 0.10f + Tick * 1.5f, 0.5f, 1);
            for (long t = 3; t <= 11; t++)
                Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, t)); // confirmed at 11

            // Held, the finger keeps traveling and ticks once it has gone a
            // detent from where the press landed.
            SetFinger(pad, 0, true, 0.10f + Tick * 2.1f, 0.5f, 1);
            Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, 12));
            SetFinger(pad, 0, true, 0.10f + Tick * 2.7f, 0.5f, 1);
            Assert.Equal(1, SwipeHapticsEvaluator.Update(st, pad, 13));
        }

        [Fact]
        public void Release_HoldsTicksBack180ms_ThenCountsFromTheThumb()
        {
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.10f, 0.5f, 1);
            Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, 1)); // seed
            pad.Clicked = true;
            Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, 2));
            Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, 10)); // press confirmed

            // Let go at 100 ms, confirmed at 116: no tick until 296, however
            // far the peeling thumb's centroid jumps.
            pad.Clicked = false;
            float x = 0.10f;
            Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, 100));
            foreach (long t in new long[] { 108, 116, 150, 200, 295 })
            {
                x += Tick * 0.9f;
                SetFinger(pad, 0, true, x, 0.5f, 1);
                Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, t));
            }
            Assert.Equal(180, SwipeHapticsEvaluator.ReleaseQuietMs);
            Assert.Equal(296, st.QuietUntilMs);

            // From 296 ms travel counts again, from where the thumb was.
            x += Tick * 0.5f;
            SetFinger(pad, 0, true, x, 0.5f, 1);
            Assert.Equal(0, SwipeHapticsEvaluator.Update(st, pad, 296));
            x += Tick * 0.6f;
            SetFinger(pad, 0, true, x, 0.5f, 1);
            Assert.Equal(1, SwipeHapticsEvaluator.Update(st, pad, 297));
        }

        // A zigzag that moves 0.4 of a detent every reading, one reading a
        // millisecond: a steady drag, a tick every 2.5 ms.
        private static float Zig(long i) => (i & 1) == 0 ? 0.4f : 0.4f + Tick * 0.4f;

        private static int Drag(SwipeHapticsState st, TouchpadInputState pad, ref long t, int ms)
        {
            int ticks = 0;
            for (int i = 0; i < ms; i++)
            {
                ++t;
                SetFinger(pad, 0, true, Zig(t), 0.5f, 1);
                ticks += SwipeHapticsEvaluator.Update(st, pad, t);
            }
            return ticks;
        }

        [Fact]
        public void HeldDrag_ClickDipShorterThanTheConfirm_KeepsTicking()
        {
            // The click bit can dip for a few milliseconds while a pad is
            // held ("even if the bit chatters low", SteamlessController
            // 0feaf61 ControllerManager.cpp:1830-1831). A dip shorter than the
            // release wait is no release, so ticks keep coming.
            var st = new SwipeHapticsState();
            var pad = Pad();
            long t = 0;
            Drag(st, pad, ref t, 1); // seed
            pad.Clicked = true;
            Drag(st, pad, ref t, 20); // the press settles
            Assert.True(Drag(st, pad, ref t, 50) >= 15, "a held drag ticks");

            pad.Clicked = false;
            Drag(st, pad, ref t, 10); // a 10 ms dip
            pad.Clicked = true;
            int after = Drag(st, pad, ref t, 50);
            Assert.True(after >= 15, "after the dip the drag ticked " + after);
        }

        [Fact]
        public void LightSwipe_ClickBlipShorterThanTheConfirm_KeepsTicking()
        {
            // A light swipe that brushes the pad's threshold for 5 ms is no
            // press, so it neither restarts the travel nor holds ticks back.
            var st = new SwipeHapticsState();
            var pad = Pad();
            long t = 0;
            Drag(st, pad, ref t, 21);
            pad.Clicked = true;
            Drag(st, pad, ref t, 5); // a 5 ms blip
            pad.Clicked = false;
            int after = Drag(st, pad, ref t, 50);
            Assert.True(after >= 15, "after the blip the swipe ticked " + after);
        }

        [Fact]
        public void Reset_ClearsTheClickAndTheQuietWindow()
        {
            var st = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.10f, 0.5f, 1);
            pad.Clicked = true;
            SwipeHapticsEvaluator.Update(st, pad, 1); // the first reading seeds a held click
            Assert.True(st.Click.Held);
            pad.Clicked = false;
            SwipeHapticsEvaluator.Update(st, pad, 2);
            SwipeHapticsEvaluator.Update(st, pad, 18); // release confirmed: quiet until 198
            Assert.Equal(198, st.QuietUntilMs);
            Assert.False(st.Click.Held);

            pad.Clicked = true;
            SwipeHapticsEvaluator.Update(st, pad, 20); // a press waiting to be confirmed
            st.Reset();
            Assert.False(st.Click.Seeded);
            Assert.Equal(-1, st.Click.PendingSinceMs);
            Assert.Equal(0, st.QuietUntilMs);
        }

        [Fact]
        public void TwoFingers_AccumulateIndependently()
        {
            var st = new SwipeHapticsState();
            var pad = Pad(2);
            SetFinger(pad, 0, true, 0.1f, 0.5f, 1);
            SetFinger(pad, 1, true, 0.9f, 0.5f, 2);
            Step(st, pad); // seed both

            // Each finger travels 60% of a detent: neither alone crosses,
            // and their travel must not pool into a shared tick.
            SetFinger(pad, 0, true, 0.1f + Tick * 0.6f, 0.5f, 1);
            SetFinger(pad, 1, true, 0.9f - Tick * 0.6f, 0.5f, 2);
            Assert.Equal(0, Step(st, pad));

            // Both cross on the same frame: two ticks.
            SetFinger(pad, 0, true, 0.1f + Tick * 1.2f, 0.5f, 1);
            SetFinger(pad, 1, true, 0.9f - Tick * 1.2f, 0.5f, 2);
            Assert.Equal(2, Step(st, pad));
        }

        [Fact]
        public void SeparateStates_AreIsolated()
        {
            // Two (slot, device, pad) keys hold independent accumulators:
            // banked travel in one never ticks the other.
            var a = new SwipeHapticsState();
            var b = new SwipeHapticsState();
            var pad = Pad();
            SetFinger(pad, 0, true, 0.1f, 0.5f, 1);
            Step(a, pad);
            SetFinger(pad, 0, true, 0.1f + Tick * 0.9f, 0.5f, 1);
            Step(a, pad); // a banks 90%

            SetFinger(pad, 0, true, 0.1f + Tick * 0.9f, 0.5f, 1);
            Step(b, pad); // b seeds here
            SetFinger(pad, 0, true, 0.1f + Tick * 1.4f, 0.5f, 1);
            Assert.Equal(0, Step(b, pad)); // b has only 50%
        }

        // ─── Encoders ─────────────────────────────────────────────────

        [Fact]
        public void SteamClassicPulse_MatchesDs4MapperTestPacket()
        {
            // DS4MapperTest SteamControllerDevice.cs:404-419: 0x8F, 0x07,
            // position, amplitude u16 LE, period u16 LE, count u16 LE.
            var blob = HapticToneEncoder.EncodeSteamClassicPulse(
                HapticToneEncoder.SteamPulsePadLeft, 1200, 600, 1);
            Assert.Equal(64, blob.Length);
            Assert.Equal(0x8F, blob[0]);
            Assert.Equal(0x07, blob[1]);
            Assert.Equal(0x01, blob[2]);            // left pad
            Assert.Equal(1200 & 0xFF, blob[3]);     // 0xB0
            Assert.Equal(1200 >> 8, blob[4]);       // 0x04
            Assert.Equal(600 & 0xFF, blob[5]);      // 0x58
            Assert.Equal(600 >> 8, blob[6]);        // 0x02
            Assert.Equal(1, blob[7]);
            Assert.Equal(0, blob[8]);
            for (int i = 9; i < 64; i++) Assert.Equal(0, blob[i]);

            var right = HapticToneEncoder.EncodeSteamClassicPulse(
                HapticToneEncoder.SteamPulsePadRight, 200, 600, 1);
            Assert.Equal(0x00, right[2]);           // right pad
        }

        [Theory]
        [InlineData(1.0f, 1200)]  // (1200-200)*1 + 200
        [InlineData(0.5f, 700)]
        [InlineData(0.0f, 200)]
        [InlineData(2.0f, 1200)]  // clamped
        public void SteamPulseOnTime_MatchesDs4MapperTestFormula(float amp, int expectedUs)
        {
            Assert.Equal(expectedUs, HapticToneEncoder.SteamPulseOnTimeUs(amp));
        }

        [Fact]
        public void TritonHapticCommand_IsValvesMsgHapticCommand_WithTheSideAsAnIndex()
        {
            // [0x82, side, command, gain dB]: SDL fork controller_structs.h
            // :186-190. Side 0 is the left pad and 1 the right (sc26re
            // app/src/haptics.c:548-569, sc2-research docs/HAPTICS.md:14,
            // SteamlessController cb6b1f3), command 1 tick and 2 click
            // (Valve's haptic_type_t, controller_structs.h:86-95).
            Assert.Equal(0, HapticToneEncoder.TritonSideLeftPad);
            Assert.Equal(1, HapticToneEncoder.TritonSideRightPad);
            Assert.Equal(1, HapticToneEncoder.TritonCommandTick);
            Assert.Equal(2, HapticToneEncoder.TritonCommandClick);

            Assert.Equal(new byte[] { 0x82, 0x00, 0x01, 0x02 },
                HapticToneEncoder.EncodeTritonHapticCommand(
                    HapticToneEncoder.TritonSideLeftPad, HapticToneEncoder.TritonCommandTick, 2));
            Assert.Equal(new byte[] { 0x82, 0x01, 0x02, 0x06 },
                HapticToneEncoder.EncodeTritonHapticCommand(
                    HapticToneEncoder.TritonSideRightPad, HapticToneEncoder.TritonCommandClick, 6));
            Assert.Equal(new byte[] { 0x82, 0x00, 0x02, unchecked((byte)(sbyte)(-23)) },
                HapticToneEncoder.EncodeTritonHapticCommand(
                    HapticToneEncoder.TritonSideLeftPad, HapticToneEncoder.TritonCommandClick, -23));

            // The gain byte is a signed dB value, clamped to its range.
            Assert.Equal(0x7F, HapticToneEncoder.EncodeTritonHapticCommand(0, 1, 300)[3]);
            Assert.Equal(0x80, HapticToneEncoder.EncodeTritonHapticCommand(0, 1, -300)[3]);
        }

        [Theory]
        [InlineData(1.0f, 2, 2)]      // a tick at sc26re's lizard-mode level
        [InlineData(1.0f, 6, 6)]      // a click at sc26re's lizard-mode level
        [InlineData(0.5f, 2, -4)]     // the default tick, beside Steam's -3
        [InlineData(0.5f, 6, 0)]      // the default click, SteamlessController's 0
        [InlineData(0.1f, 6, -14)]    // Steam's click level
        [InlineData(0.25f, 2, -10)]
        [InlineData(0.05f, 2, -23)]   // floored at the pad's lowest gain
        [InlineData(2.0f, 6, 6)]      // clamped to full intensity
        public void TritonGain_ScalesBelowTheLizardModeLevel(float amp, int ceiling, int expectedDb)
        {
            Assert.Equal(expectedDb, HapticToneEncoder.TritonGainDb(amp, ceiling));
        }

        [Fact]
        public void TritonGain_SendsNothingAtZero()
        {
            Assert.Equal(2, HapticToneEncoder.TritonTickCeilingDb);    // sc26re haptics.c:30
            Assert.Equal(6, HapticToneEncoder.TritonClickCeilingDb);   // sc26re haptics.c:31
            Assert.Equal(-23, HapticToneEncoder.TritonGainFloorDb);
            Assert.Null(HapticToneEncoder.TritonGainDb(0f, HapticToneEncoder.TritonTickCeilingDb));
            Assert.Null(HapticToneEncoder.TritonGainDb(-1f, HapticToneEncoder.TritonClickCeilingDb));
            Assert.Null(HapticToneEncoder.TritonGainDb(float.NaN, HapticToneEncoder.TritonClickCeilingDb));
        }

        // ─── Sony pulse cells + dispatcher mix ────────────────────────

        [Fact]
        public void PulseCell_HoldsFor80ms_ThenExpires()
        {
            TouchpadPulseService.Clear();
            var dev = Guid.NewGuid();
            TouchpadPulseService.Pulse(3, dev, 0.5f, nowMs: 1000);

            Assert.Equal(0.5f, TouchpadPulseService.CurrentLevel(3, dev, 1000));
            Assert.Equal(0.5f, TouchpadPulseService.CurrentLevel(3, dev, 1079));
            Assert.Equal(0f, TouchpadPulseService.CurrentLevel(3, dev, 1080)); // 80 ms window closed
        }

        [Fact]
        public void PulseCell_MaxCombines_WhileLive()
        {
            // DS4MapperTest's pending-haptics merge: a stronger request wins,
            // a weaker one never lowers a live burst.
            TouchpadPulseService.Clear();
            var dev = Guid.NewGuid();
            TouchpadPulseService.Pulse(0, dev, 0.3f, nowMs: 1000);
            TouchpadPulseService.Pulse(0, dev, 0.8f, nowMs: 1010);
            Assert.Equal(0.8f, TouchpadPulseService.CurrentLevel(0, dev, 1020));

            TouchpadPulseService.Pulse(0, dev, 0.3f, nowMs: 1030);
            Assert.Equal(0.8f, TouchpadPulseService.CurrentLevel(0, dev, 1040));

            // After the burst dies, a weaker fresh tick replaces it outright.
            TouchpadPulseService.Pulse(0, dev, 0.3f, nowMs: 5000);
            Assert.Equal(0.3f, TouchpadPulseService.CurrentLevel(0, dev, 5010));
        }

        [Fact]
        public void PulseCells_ArePerSlotAndPerDevice()
        {
            // TATTOO: config and runtime state key per (slot, device). One
            // device's burst must not leak to another slot or device.
            TouchpadPulseService.Clear();
            var devA = Guid.NewGuid();
            var devB = Guid.NewGuid();
            TouchpadPulseService.Pulse(1, devA, 0.7f, nowMs: 1000);

            Assert.Equal(0.7f, TouchpadPulseService.CurrentLevel(1, devA, 1010));
            Assert.Equal(0f, TouchpadPulseService.CurrentLevel(2, devA, 1010)); // other slot
            Assert.Equal(0f, TouchpadPulseService.CurrentLevel(1, devB, 1010)); // other device
        }

        [Fact]
        public void SlotActive_TracksLiveBursts_ForTheDispatcherKeepalive()
        {
            TouchpadPulseService.Clear();
            var dev = Guid.NewGuid();
            Assert.False(TouchpadPulseService.IsSlotActive(4, 1000));
            TouchpadPulseService.Pulse(4, dev, 0.5f, nowMs: 1000);
            Assert.True(TouchpadPulseService.IsSlotActive(4, 1050));
            Assert.False(TouchpadPulseService.IsSlotActive(4, 1200)); // expired
            Assert.False(TouchpadPulseService.IsSlotActive(5, 1050)); // other slot
        }

        [Fact]
        public void MixIntoMotors_IsMaxLikeAudioBass()
        {
            // Pulse stronger than game rumble: pulse wins on both motors.
            ushort l = 10000, r = 20000;
            TouchpadPulseService.MixIntoMotors(ref l, ref r, 0.5f);
            Assert.Equal((ushort)32767, l);
            Assert.Equal((ushort)32767, r);

            // Live game rumble stronger than the pulse: rumble untouched.
            l = 60000; r = 61000;
            TouchpadPulseService.MixIntoMotors(ref l, ref r, 0.5f);
            Assert.Equal((ushort)60000, l);
            Assert.Equal((ushort)61000, r);

            // Zero level: no-op.
            l = 123; r = 456;
            TouchpadPulseService.MixIntoMotors(ref l, ref r, 0f);
            Assert.Equal((ushort)123, l);
            Assert.Equal((ushort)456, r);
        }

        // ─── Settings legs ────────────────────────────────────────────

        [Fact]
        public void Defaults_AreOff_AtMediumIntensity()
        {
            var s = TouchpadGestureSettings.Default();
            Assert.False(s.EnableSwipeHaptics);
            Assert.Equal(0.5f, s.SwipeHapticsIntensity);
        }

        [Fact]
        public void Clone_CopiesSwipeHapticsFields()
        {
            var s = new TouchpadGestureSettings
            {
                EnableSwipeHaptics = true,
                SwipeHapticsIntensity = 0.8f,
            };
            var c = s.Clone();
            Assert.True(c.EnableSwipeHaptics);
            Assert.Equal(0.8f, c.SwipeHapticsIntensity);
        }

        [Fact]
        public void PadSettingXml_RoundTripsSwipeHapticsFields()
        {
            var ps = new PadSetting
            {
                TouchpadSettings = new[]
                {
                    new TouchpadSettingsEntry
                    {
                        DeviceGuid = "11111111-2222-3333-4444-555555555555",
                        TouchpadIndex = 1,
                        Settings = new TouchpadGestureSettings
                        {
                            EnableSwipeHaptics = true,
                            SwipeHapticsIntensity = 0.3f,
                        },
                    },
                },
            };

            var ser = new XmlSerializer(typeof(PadSetting));
            using var sw = new StringWriter();
            ser.Serialize(sw, ps);
            using var sr = new StringReader(sw.ToString());
            var back = (PadSetting)ser.Deserialize(sr);

            var entry = Assert.Single(back.TouchpadSettings);
            Assert.Equal(1, entry.TouchpadIndex);
            Assert.True(entry.Settings.EnableSwipeHaptics);
            Assert.Equal(0.3f, entry.Settings.SwipeHapticsIntensity);
        }

        [Fact]
        public void ContentHash_ReflectsSwipeHapticsFields()
        {
            // The SaveToFile dedup-by-checksum trap: two PadSettings that
            // differ only in a per-pad toggle must hash differently or the
            // second one's toggle silently drops on save.
            static PadSetting Make(bool enabled, float intensity) => new PadSetting
            {
                TouchpadSettings = new[]
                {
                    new TouchpadSettingsEntry
                    {
                        DeviceGuid = "11111111-2222-3333-4444-555555555555",
                        TouchpadIndex = 0,
                        Settings = new TouchpadGestureSettings
                        {
                            EnableSwipeHaptics = enabled,
                            SwipeHapticsIntensity = intensity,
                        },
                    },
                },
            };

            string baseline = Make(false, 0.5f).ComputeChecksum();
            Assert.NotEqual(baseline, Make(true, 0.5f).ComputeChecksum());
            Assert.NotEqual(baseline, Make(false, 0.9f).ComputeChecksum());
            Assert.Equal(baseline, Make(false, 0.5f).ComputeChecksum());
        }
    }
}
