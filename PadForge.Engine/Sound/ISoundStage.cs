using System;

namespace PadForge.Engine.Sound
{
    /// <summary>One processing stage of a sound (#347).
    ///
    /// <para>Three rules, and they are not style preferences. Every stage
    /// processes IN PLACE, preserves the frame count exactly, and looks ahead
    /// by nothing. A controller's Bluetooth lane rate-matches its send cadence
    /// against an adaptive 20 to 100 ms cushion, so a stage that buffers,
    /// resamples or delays does not merely add latency, it fights that control
    /// loop. That path's entire failure history is buffer and timing
    /// assumptions (#320 cracking, #325 the cushion, and 8024b879 where a
    /// clamp and the buffer it filled had to share a constant).</para>
    ///
    /// <para>No allocation once running. Coefficients are rebuilt off the
    /// audio thread and swapped in.</para></summary>
    public interface ISoundStage
    {
        /// <summary>False while the stage would be a no-op, so the chain can
        /// skip it without touching the buffer.</summary>
        bool Active { get; }

        /// <summary>Interleaved stereo, in place. <paramref name="frames"/> is
        /// pairs, so the span holds twice that many floats.</summary>
        void Process(Span<float> interleaved, int frames);

        /// <summary>Drop filter history at a stream discontinuity (transport
        /// flip, stall resync), so stale state cannot ring into new audio.</summary>
        void Reset();
    }
}
