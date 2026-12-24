using Concentus;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>
/// Another PC's sound between the network and this PC's speaker. Packets go
/// in as they come. The sound device's thread takes as many samples as it
/// needs, whenever it needs them, and always gets them.
///
/// <para>There is one rule. For each packet the queue knows how early it came,
/// compared with the moment its first sample is needed. It keeps the least
/// early one of the last 30 seconds at 3 ms. When they come too early it takes
/// 481 samples for every 480 it gives, and when they come too late 479. That
/// takes out the difference between the two PCs' sound clocks, finds the delay
/// a network needs, and brings it down again when the network is quiet. The
/// step is the one PadForge's Bluetooth sound was tuned to by ear
/// (AudioPassthroughService.BtMaxTrimFrames).</para>
///
/// <para>Only a standstill leaves more than 70 ms to spare in every packet.
/// Then it takes 490 samples for 480 until that is gone, a third of a semitone
/// higher for a few seconds, and not half a minute or more of late sound. When
/// the network stands still again within half a minute the delay stays, since
/// without it each time would be heard.</para>
/// </summary>
public sealed class SoundQueue
{
    private const int Channels = RtpOpus.Channels, Frame = RtpOpus.FrameSamples;
    private const double Sample = (double)MediaClock.Second / RtpOpus.SampleRate, FrameTime = Frame * Sample;
    /// <summary>A longer packet than the link carries is none.</summary>
    private const int LongestPacket = LinkCarrier.MaxPacket;
    private const int Slots = 64;
    /// <summary>Packets that may wait. When there are more, the oldest go, or everything after them would stay late.</summary>
    private const int MostWaiting = 15;
    /// <summary>Samples around the one that is made: one before, and two after.</summary>
    private const int Around = 3;
    private const double Spare = 3 * MediaClock.Millisecond, Slack = 1.5 * MediaClock.Millisecond;
    private const int Memory = 30;                                     // seconds
    /// <summary>So much to spare in all of the last seconds is what a standstill left behind. A Wi-Fi that stands still for 60 ms now and then needs 64.</summary>
    private const double MuchSpare = 70 * MediaClock.Millisecond;
    private const int Lately = 3, Hurry = 10;
    /// <summary>Frames the decoder makes up while nothing comes. By then its guess has faded, and silence costs nothing.</summary>
    private const int MostMadeUp = 20;

    private readonly object _gate = new();
    private readonly IOpusDecoder _decoder = OpusCodecFactory.CreateDecoder(RtpOpus.SampleRate, Channels);

    // Packets by their number, which goes on where the 16 bits wrap.
    private readonly byte[] _data = new byte[Slots * LongestPacket];
    private readonly int[] _length = new int[Slots];
    private readonly long[] _held = new long[Slots];
    private long _next = -1, _newest = -1;
    private bool _plays;
    /// <summary>Frames in a row that were made up, and how many of them while the next packet was waited for.</summary>
    private int _madeUp, _waited;

    // Decoded samples that wait, the interpolation's own among them.
    private readonly float[] _pcm = new float[(4 * Frame + 8) * Channels];
    private int _have;
    private double _phase;
    private long _readAt;

    /// <summary>The least early packet of each of the last seconds, as if it came now. Infinity for a second without one.</summary>
    private readonly double[] _least = new double[Memory];
    private int _second, _taken, _trim;
    /// <summary>Seconds since a standstill was forgotten.</summary>
    private int _forgotten = Memory;

    /// <summary>For tests: packets that were not there although a later one was, frames for which nothing was there, packets that waited too long, blocks at another speed, all blocks.</summary>
    internal int Lost, Empty, Dropped, Trimmed, Blocks;
    /// <summary>For tests: how early the last packet came.</summary>
    internal double Early { get; private set; }

    /// <summary>Make a new one each time a speaker is opened. One that nobody read from for a second plays 140 ms late, and needs a
    /// minute to catch up. Another stream needs no new one.</summary>
    public SoundQueue()
    {
        Array.Fill(_held, -1);
        Array.Fill(_least, double.PositiveInfinity);
    }

    /// <summary>Puts one Opus packet of 10 ms in, as it came. One whose moment has passed is dropped, and so is a second copy.</summary>
    /// <param name="sequence">Its number (<see cref="LinkSound.Sequence"/>). A number that was left out is a lost packet.</param>
    /// <param name="now">The media clock's time, as for <see cref="Take"/>.</param>
    /// <param name="isFirst">It is the first of another stream (<see cref="LinkSound.IsFirst"/>). By chance its number may lie so near to
    /// the former stream's that it would count as a late packet, or as one after a loss.</param>
    public void Put(ushort sequence, ReadOnlySpan<byte> opus, long now, bool isFirst = false)
    {
        if (opus.Length is 0 or > LongestPacket) return;
        lock (_gate)
        {
            long n = _newest < 0 ? 0x10000 + sequence : _newest + (short)(sequence - (ushort)_newest);
            // No network is late by 640 ms and in order again. This is the first packet, or another stream.
            if (isFirst || _next < 0 || Math.Abs(n - _next) >= Slots) Begin(0x10000 + sequence, out n);
            int slot = (int)(n % Slots);
            if (n < _next || _held[slot] == n) return;
            opus.CopyTo(_data.AsSpan(slot * LongestPacket));
            _length[slot] = opus.Length;
            _held[slot] = n;
            _newest = Math.Max(_newest, n);
            if (!_plays) return;

            // The samples in front of this packet will be used up then, counted from the last read.
            Early = _readAt + (_have - Around + Frame * (n - _next)) * Sample - now;
            _least[_second] = Math.Min(_least[_second], Early);
            if (_newest - _next >= MostWaiting) PassLost();
            if (_newest - _next < MostWaiting) return;
            // What stood still for so long is not waited for again, so its lateness is forgotten.
            for (; _newest - _next >= MostWaiting; _next++) Dropped++;
            Array.Fill(_least, double.PositiveInfinity);
        }
    }

    private void Begin(long first, out long n)
    {
        n = _next = _newest = first;
        _plays = false;
        Array.Fill(_held, -1);
    }

    /// <summary>Fills the output with 48 kHz stereo, always the whole of it. It is silence before the second packet.</summary>
    /// <param name="output">Left and right by turns.</param>
    /// <param name="now">The media clock's time.</param>
    public void Take(Span<float> output, long now)
    {
        lock (_gate)
        {
            if (!_plays)
            {
                if (_newest <= _next) { output.Clear(); return; }
                // The device may have opened late. What came until then is old.
                _next = _newest - 1;
                _plays = true;
                _have = _taken = _trim = _madeUp = _waited = 0;
                _phase = 0;
                Array.Fill(_least, double.PositiveInfinity);
                _decoder.ResetState();
            }
            while (output.Length >= Channels)
            {
                int want = Math.Min(output.Length / Channels, Frame);
                Give(output[..(want * Channels)], want);
                output = output[(want * Channels)..];
            }
            output.Clear();
            _readAt = now;
        }
    }

    /// <summary>One block of samples at the speed that is due.</summary>
    private void Give(Span<float> output, int want)
    {
        Blocks++;
        double step = 1 + _trim / (double)Frame;
        for (int need = (int)Math.Ceiling(_phase + want * step) + Around; _have < need;) Decode();
        // Catmull-Rom over four samples. At the plain speed it is a copy.
        for (int i = 0; i < want; i++)
        {
            double at = _phase + i * step;
            int k = (int)at;
            float f = (float)(at - k);
            for (int c = 0; c < Channels; c++)
            {
                float a = _pcm[k * Channels + c], b = _pcm[(k + 1) * Channels + c], d = _pcm[(k + 2) * Channels + c], e = _pcm[(k + 3) * Channels + c];
                output[i * Channels + c] = b + 0.5f * f * (d - a + f * (2 * a - 5 * b + 4 * d - e + f * (3 * (b - d) + e - a)));
            }
        }
        _phase += want * step;
        int used = (int)_phase;
        _phase -= used;
        _have -= used;
        Array.Copy(_pcm, used * Channels, _pcm, 0, _have * Channels);
        if (_trim != 0)
        {
            Trimmed++;
            Later(-_trim * want / (double)Frame * Sample);
        }

        double least = double.PositiveInfinity, lately = double.PositiveInfinity;
        foreach (double early in _least) least = Math.Min(least, early);
        for (int i = 0; i < Lately; i++) lately = Math.Min(lately, SecondAgo(i));
        if (double.IsInfinity(least) || _waited > 0) _trim = 0;        // a packet that is waited for may be lost, and then nothing is later
        else if (lately > MuchSpare && !double.IsInfinity(lately) && OneStandstill(lately - MuchSpare))
        {
            // The standstill's own packets had nothing to spare. They would slow the sound down again.
            for (int i = Lately; i < Memory; i++) SecondAgo(i) = double.PositiveInfinity;
            _trim = Hurry;
        }
        else if (_trim > 0) _trim = least > Spare ? 1 : 0;             // once it trims, it goes all the way
        else if (_trim < 0) _trim = least < Spare ? -1 : 0;
        else _trim = least > Spare + Slack ? 1 : least < Spare - Slack ? -1 : 0;

        _taken += want;
        if (_taken < RtpOpus.SampleRate) return;
        _taken = 0;
        _forgotten++;
        _second = (_second + 1) % Memory;
        _least[_second] = double.PositiveInfinity;
    }

    /// <summary>
    /// Whether this network stood still once in the time the queue remembers,
    /// and not again and again.
    /// </summary>
    /// <param name="needed">A second with less than this to spare would have been too late after the hurry.</param>
    private bool OneStandstill(double needed)
    {
        int stood = _forgotten < Memory ? 1 : 0;
        bool before = false;
        for (int i = Lately; i < Memory; i++)
        {
            bool late = SecondAgo(i) < needed;
            if (late && !before) stood++;
            before = late;
        }
        if (stood > 1) return false;
        if (stood == 1 && _forgotten >= Memory) _forgotten = 0;
        return true;
    }

    private ref double SecondAgo(int seconds) => ref _least[(_second + Memory - seconds) % Memory];

    /// <summary>Everything that waits now waits this much longer. What was measured before is told in those terms.</summary>
    private void Later(double time)
    {
        for (int i = 0; i < Memory; i++) _least[i] += time;
    }

    /// <summary>
    /// Goes past packets that were waited for in vain: a later one is here, so
    /// they are lost. What was made up meanwhile were their own 10 ms. Made up
    /// once more, each lost packet would leave the sound 10 ms later than before.
    /// </summary>
    private void PassLost()
    {
        for (; _waited > 0 && _newest > _next && _held[_next % Slots] != _next; _next++, _waited--)
        {
            Lost++;
            Empty--;
            Later(-FrameTime);
        }
    }

    /// <summary>Decodes the next packet, or makes up its 10 ms when it is not there.</summary>
    private void Decode()
    {
        PassLost();
        var into = _pcm.AsSpan(_have * Channels, Frame * Channels);
        _have += Frame;
        int slot = (int)(_next % Slots);
        ReadOnlySpan<byte> packet = default;
        if (_held[slot] == _next)
        {
            packet = _data.AsSpan(slot * LongestPacket, _length[slot]);
            _next++;
            _madeUp = _waited = 0;
        }
        else
        {
            if (_newest > _next) { _next++; Lost++; }                  // a later one is here
            else { Empty++; _waited++; Later(FrameTime); }             // it may still come, and is played then
            if (++_madeUp > MostMadeUp) { into.Clear(); return; }
        }
        int made = 0;
        try { made = _decoder.Decode(packet, into, Frame, false); }
        catch (Exception) { _decoder.ResetState(); }                   // the bytes come from another PC
        into[(Math.Max(made, 0) * Channels)..].Clear();
        if (_madeUp == MostMadeUp)
            for (int i = 0; i < into.Length; i++) into[i] *= 1 - (i / Channels + 1) / (float)Frame;
    }
}
