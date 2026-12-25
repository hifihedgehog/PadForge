using System;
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
        }

        private readonly Knob[] _knobs = new Knob[MidiInputState.CcCount];

        /// <param name="baseline">The device as the recording found it. The
        /// caller leaves it unchanged.</param>
        public RecordedKnobs(MidiInputState baseline)
        {
            Baseline = baseline;
            for (int i = 0; i < _knobs.Length; i++) _knobs[i].Value = _knobs[i].From = baseline.Cc[i];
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

                int move = Math.Abs(value - (knob.HasEnds ? Baseline.Cc[i] : knob.From));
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
            return "Midi CC " + taken + (farthest >= 0 ? "" : steppedUp ? " Up" : " Down");
        }
    }
}
