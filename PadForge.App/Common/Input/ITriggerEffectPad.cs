using System;

namespace PadForge.Common.Input
{
    /// <summary>A pad that plays a DualSense's trigger effects and is none: a
    /// Flydigi Apex pad on its own triggers (#586), the 2026 Steam Controller
    /// on its grips. The slot's effects pass hands it what each trigger should
    /// show (<see cref="UserEffectsDispatcher"/>) and holds the device lock
    /// meanwhile, so neither member waits for the pad.</summary>
    internal interface ITriggerEffectPad
    {
        /// <summary>The triggers themselves move. What PadForge plays on
        /// triggers that do comes here too: the Impulse Triggers levels and
        /// the steering lock's cues.</summary>
        bool MovesTriggers { get; }

        /// <summary>The 11-byte DualSense effect one trigger should show.
        /// <paramref name="ours"/> says it is PadForge's own setting, so its
        /// type 0 releases the trigger.</summary>
        void SetTriggerBlock(bool right, ReadOnlySpan<byte> block, bool ours);
    }
}
