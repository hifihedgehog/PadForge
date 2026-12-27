namespace PadForge.Engine.Haptics
{
    /// <summary>
    /// One way the 2026 Steam Controller takes haptic samples for its two
    /// grips: the stream mode of report 0x86, the samples a report 0x88
    /// carries, and how full PadForge keeps the pad's own buffer.
    ///
    /// <para>The pad's buffer holds 512 bytes a grip. Playback starts with
    /// the first packet that finds 16 ms waiting, takes 12 ms at once, and
    /// from then on takes 8 ms every 8 ms. A buffer that runs dry is
    /// emptied and starts over at 16 ms (sc26re app/src/haptics_pwm_ibex.c,
    /// steam-controller-stuff readme.md). So what counts is the fill at the
    /// start: a fill of N ms leaves N - 12 ms behind each take, and a sample
    /// is felt N + 4 ms after it leaves, less its own packet.</para>
    ///
    /// <para>Times are in the 100 ns units of
    /// <see cref="RemotePlay.Media.MediaClock"/>.</para>
    /// </summary>
    public sealed class TritonPcmFormat
    {
        private TritonPcmFormat(string name, byte mode, int sampleRate, bool muLaw, int packetsPerBeat, int fillPackets)
        {
            Name = name;
            Mode = mode;
            SampleRate = sampleRate;
            MuLaw = muLaw;
            PacketsPerBeat = packetsPerBeat;
            FillPackets = fillPackets;
            FramesPerPacket = TritonPcmEncoder.FramesPerPacket(muLaw);
            PacketTime = FramesPerPacket * 10_000_000L / sampleRate;
        }

        /// <summary>By cable: 16 bit at 8 kHz, 1.875 ms a packet, two
        /// packets at a time. The pad takes one packet a millisecond. The
        /// fill of 20.6 ms leaves at least 4.9 ms behind each take.</summary>
        public static readonly TritonPcmFormat Cable =
            new("cable", TritonPcmEncoder.ModeWired8k16, 8000, muLaw: false, packetsPerBeat: 2, fillPackets: 11);

        /// <summary>Over the Puck: 8 bit mu-law at 8 kHz, 3.875 ms a
        /// packet. The Puck passes one packet a radio turn, so the fill of
        /// 31 ms leaves 15 ms for its jitter.</summary>
        public static readonly TritonPcmFormat Puck =
            new("puck", TritonPcmEncoder.ModePuck8kMuLaw, 8000, muLaw: true, packetsPerBeat: 1, fillPackets: 8);

        /// <summary>Over a Puck whose radio does not keep up with 258
        /// packets a second: half the samples, half the packets
        /// (steam-controller-live-haptics README, "4 kHz clean").</summary>
        public static readonly TritonPcmFormat PuckNarrow =
            new("puck 4 kHz", TritonPcmEncoder.Mode4kMuLaw, 4000, muLaw: true, packetsPerBeat: 1, fillPackets: 5);

        /// <summary>Over Bluetooth: 8 bit mu-law at 4 kHz, 7.75 ms a
        /// packet, the mode steam-controller-live-haptics streams on
        /// Windows (haptics.cpp, "BT: 4kHz mode (Windows native stack)").
        /// The fill of 46.5 ms rides out one lost connection event.</summary>
        public static readonly TritonPcmFormat Bluetooth =
            new("bluetooth", TritonPcmEncoder.Mode4kMuLaw, 4000, muLaw: true, packetsPerBeat: 1, fillPackets: 6);

        public string Name { get; }

        /// <summary>The mode byte of report 0x86.</summary>
        public byte Mode { get; }

        public int SampleRate { get; }

        public bool MuLaw { get; }

        /// <summary>Stereo frames in one report 0x88.</summary>
        public int FramesPerPacket { get; }

        /// <summary>How long one packet plays.</summary>
        public long PacketTime { get; }

        /// <summary>Packets that leave together.</summary>
        public int PacketsPerBeat { get; }

        public long BeatTime => PacketTime * PacketsPerBeat;

        /// <summary>Packets that leave as fast as they can when the stream
        /// starts, silence included.</summary>
        public int FillPackets { get; }

        /// <summary>The packet of these the pad starts playing with, the
        /// first to find 16 ms waiting.</summary>
        public int StartPacket => (int)((StartLevel + PacketTime - 1) / PacketTime) + 1;

        /// <summary>How late a packet can leave and still find samples
        /// before it on the pad: the fill less the first take and the beat
        /// that is due, counted from the packet the pad starts
        /// with.</summary>
        public long SpareTime => FillPackets * PacketTime - FirstTake - BeatTime;

        /// <summary>A stream later than this has run dry on the pad for
        /// certain.</summary>
        public long StallTime => SpareTime + Take;

        private const long StartLevel = 160_000, FirstTake = 120_000, Take = 80_000;

        /// <summary>48 kHz frames for one frame of the stream.</summary>
        public int Factor => HapticPlayoutRing.Rate / SampleRate;

        public override string ToString() => Name;
    }
}
