using System;
using System.Collections.Generic;
using PadForge.Engine;

namespace PadForge.Common.Input
{
    /// <summary>
    /// What a recording takes from the controllers (CC) of a MIDI device: a
    /// pedal, a button, a fader or a knob, or a step of an endless knob. An
    /// endless knob sends steps, 65 for one up and 63 for one down, or more
    /// when it is turned fast. A knob with ends passes through the same values
    /// near its middle. It is told by how it goes on: it leaves them, meets 64
    /// or has come a way when it stops.
    /// </summary>
    internal sealed class RecordedKnobs
    {
        /// <summary>How far a controller moves (0-127) before it is
        /// taken.</summary>
        private const int Threshold = 10;

        /// <summary>The steps of an endless knob lie this near 64. Matches
        /// MidiInputDevice.RelativeMax.</summary>
        private const int StepBand = 16;

        /// <summary>The largest step of an endless knob that is turned
        /// slowly.</summary>
        private const int SlowStep = 3;

        /// <summary>Looks without a change after which a knob is at rest,
        /// 300 ms at one every 33. The pulses of its last message are over by
        /// then.</summary>
        private const int RestLooks = 9;

        private struct Knob
        {
            public int Value, From, Rest;
            public bool Moved, HasEnds, Taken;

            /// <summary>Where the move of a controller with ends is counted
            /// from.</summary>
            public int Start;

            /// <summary>Held since a recording before this one. It counts
            /// again once it is back at <see cref="Start"/>, or past
            /// it.</summary>
            public bool Held;

            /// <summary>For a knob known to be endless, the one way it still
            /// counts: 1 up, -1 down.</summary>
            public int Only;
        }

        private readonly Knob[] _knobs = new Knob[MidiInputState.CcCount];
        private readonly HashSet<int> _whole;

        /// <param name="baseline">The device as the recording found it. The
        /// caller leaves its controllers unchanged.</param>
        /// <param name="before">What this device gave the recording before, or
        /// null. A controller goes on moving after it was taken, or comes
        /// back, and is not taken twice. An endless knob gives its other way
        /// alone.</param>
        /// <param name="rest">In a Map All, the device as its first recording
        /// found it, which is where its controllers rest. One that has sent
        /// nothing rests at 0. A pedal that is held into this recording comes
        /// back to there, which is no press.</param>
        /// <param name="whole">In a Map All, the controllers it took whole, to
        /// which this recording adds its own, else null. A value near 64 is a
        /// step of an endless knob or the place of a controller with ends, and
        /// one that was taken whole has ends.</param>
        public RecordedKnobs(MidiInputState baseline, string before = null, MidiInputState rest = null, HashSet<int> whole = null)
        {
            Baseline = baseline;
            _whole = whole;
            for (int i = 0; i < _knobs.Length; i++)
            {
                ref Knob at = ref _knobs[i];
                at.Value = at.From = at.Start = baseline.Cc[i];
                int resting = rest?.Cc[i] ?? 0;
                if (whole == null || Math.Abs(at.Start - resting) <= Threshold) continue;
                at.Held = Math.Abs(at.Start - 64) > StepBand || whole.Contains(i);
                at.Start = resting;
            }
            if (before?.StartsWith("Midi CC ", StringComparison.Ordinal) != true) return;
            string[] words = before.Split(' ');
            ref Knob knob = ref _knobs[int.Parse(words[2], System.Globalization.CultureInfo.InvariantCulture)];
            knob.Taken = words.Length == 3;
            if (!knob.Taken) knob.Only = words[3] == "Up" ? -1 : 1;
        }

        public MidiInputState Baseline { get; }

        /// <summary>Takes the device's state, once per tick. Returns the
        /// controller or the step it shows ("Midi CC 7", "Midi CC 7 Up"), each
        /// controller once, or null.</summary>
        /// <param name="steps">Whether the recording takes an endless knob's
        /// step, which is an on/off input.</param>
        public string Look(MidiInputState now, bool steps)
        {
            int farthest = -1, far = Threshold, stepped = -1;
            bool steppedUp = false;
            for (int i = 0; i < _knobs.Length; i++)
            {
                ref Knob knob = ref _knobs[i];
                if (knob.Taken) continue;
                int value = now.Cc[i];
                if (knob.Only != 0)
                {
                    bool up = knob.Only > 0;
                    if (steps && stepped < 0 && (up ? value > 64 : value < 64)
                        && (value != knob.Value || (up ? now.CcUp[i] && !Baseline.CcUp[i] : now.CcDown[i] && !Baseline.CcDown[i])))
                    {
                        stepped = i;
                        steppedUp = up;
                    }
                    knob.Value = value;
                    continue;
                }
                if (knob.Held)
                {
                    int away = value - knob.Start;
                    if (Math.Abs(away) > Threshold && Math.Sign(away) == Math.Sign(knob.Value - knob.Start)) continue;
                    knob.Held = false;
                    knob.Value = knob.From = knob.Start;
                }
                bool inBand = Math.Abs(value - 64) <= StepBand;
                if (value != knob.Value)
                {
                    // A controller that has sent nothing yet stands at 0. Its
                    // first value says where it is, not how far it came.
                    if (!knob.Moved && inBand && Math.Abs(knob.Value - 64) > StepBand) knob.From = value;
                    knob.Moved = true;
                    knob.HasEnds |= !inBand || value == 64;
                    knob.Value = value;
                    knob.Rest = 0;
                }
                else if (knob.Rest < RestLooks) knob.Rest++;
                bool atRest = knob.Rest == RestLooks;

                int move = Math.Abs(value - (knob.HasEnds ? knob.Start : knob.From));
                if (move > far && (knob.HasEnds || atRest))
                {
                    farthest = i;
                    far = move;
                }

                // A pulse on a value that stands still is a step, and so is a
                // small one the knob stopped on.
                if (!steps || stepped >= 0 || knob.HasEnds || (knob.Moved && !atRest)) continue;
                bool slow = knob.Moved && Math.Abs(value - 64) <= SlowStep && Math.Abs(knob.From - 64) <= SlowStep;
                steppedUp = slow ? value > 64 : now.CcUp[i] && !Baseline.CcUp[i];
                if (steppedUp || (slow ? value < 64 : now.CcDown[i] && !Baseline.CcDown[i])) stepped = i;
            }
            int taken = farthest >= 0 ? farthest : stepped;
            if (taken < 0) return null;
            _knobs[taken].Taken = true;
            if (farthest >= 0) _whole?.Add(taken);
            return "Midi CC " + taken + (farthest >= 0 ? "" : steppedUp ? " Up" : " Down");
        }
    }
}
