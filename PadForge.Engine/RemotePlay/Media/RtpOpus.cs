using Concentus;
using Concentus.Enums;
using Concentus.Structs;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>How the sound goes to a viewer.</summary>
public enum SoundKind
{
    /// <summary>10 ms and 128 kbit/s.</summary>
    Full,
    /// <summary>For a thin line: 40 ms in one packet, 24 kbit/s. The bytes around each packet weigh more than the sound there.</summary>
    Thin,
    /// <summary>The same for a linked PC, which plays 10 ms at a time: four frames in one packet, 32 kbit/s.</summary>
    ThinJoined,
    /// <summary>For a linked PC that takes one frame in each packet, as PadForge 7.1.1 does.</summary>
    ThinSingle,
    /// <summary>5.1, 10 ms and 320 kbit/s. Both front channels come out as near to what went in as in <see cref="Full"/>.</summary>
    Surround51,
    /// <summary>7.1, 10 ms and 450 kbit/s, which does the same.</summary>
    Surround71,
}

/// <summary>
/// The PC's sound as Opus packets: 48 kHz, two channels, 10 ms each, or 40 on
/// a thin line. One Opus packet is one RTP payload and the timestamp counts
/// samples at 48 kHz (RFC 7587 4.1, 4.2). Restricted low delay leaves out the
/// speech coder and its look-ahead, which puts the encoder's own delay at 2.5
/// ms (RFC 6716 2, and the Lookahead value Concentus reports). The thin kind
/// for a browser has both, 6.5 ms, because that coder sounds better at so few
/// bits.
///
/// <para>A packet of 5.1 or 7.1 has several streams (RFC 7845 5.1.1.2): one for
/// the front pair, one for the back pair and in 7.1 one for the side pair,
/// then the center and the low channel, each alone. The encoder gets the
/// channels in the order of Vorbis, since it knows where each of them stands
/// then. It gives the low one the few bits it needs, and hides errors behind
/// what the other channels play. The bytes lie the same way as without that,
/// and no channel comes out further from what went in.</para>
/// </summary>
public sealed class RtpOpus
{
    /// <summary>The channels of everything but surround sound.</summary>
    public const int Channels = 2;
    public const int SampleRate = 48000, FrameSamples = SampleRate / 100;

    /// <summary>The most bytes of a packet with several streams. It has to fit into <see cref="IRtpPath.MaxPacket"/> with what RTP puts in front.
    /// At the bitrates here one has 850 at most.</summary>
    private const int MostSurround = 1100;
    /// <summary>For each channel in the order of Vorbis, where it is in the order of Windows: left, right, center, low, back and side.</summary>
    private static readonly int[] s_order51 = [0, 2, 1, 4, 5, 3], s_order71 = [0, 2, 1, 4, 5, 6, 7, 3];

    private readonly IOpusEncoder _encoder;
    private readonly IOpusMultiStreamEncoder _surround;
    private readonly int _channels;
    private readonly int[] _order;
    private readonly float[] _frame, _ordered;
    private readonly byte[] _packet = new byte[1 + 1275];              // the largest Opus frame (RFC 6716 3.2.1)
    private readonly int _most;
    private readonly OpusJoiner _joiner;
    private readonly Action<ReadOnlyMemory<byte>, long> _send;
    private long _frameTime;
    private int _filled;
    private bool _renews;

    /// <param name="send">Takes each packet and the time its first sample was heard on the PC.</param>
    public RtpOpus(Action<ReadOnlyMemory<byte>, long> send, SoundKind kind = SoundKind.Full)
    {
        _send = send;
        _channels = ChannelsOf(kind);
        _frame = new float[(kind == SoundKind.Thin ? 4 * FrameSamples : FrameSamples) * _channels];
        if (_channels > Channels)
        {
            (_order, _ordered, _most) = (_channels == 6 ? s_order51 : s_order71, new float[_frame.Length], MostSurround);
            _surround = OpusCodecFactory.CreateMultiStreamEncoder(SampleRate, _channels, 1, out _, out _, new byte[_channels],
                OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
            (_surround.Bitrate, _surround.UseVBR, _surround.UseConstrainedVBR, _surround.Complexity) = (_channels == 6 ? 320_000 : 450_000, true, true, 5);
            return;
        }
        _most = _packet.Length;
        if (kind == SoundKind.ThinJoined) (_joiner, _most) = (new OpusJoiner(send), 1 + OpusJoiner.MostFrame);
        _encoder = OpusCodecFactory.CreateEncoder(SampleRate, Channels,
            kind == SoundKind.Thin ? OpusApplication.OPUS_APPLICATION_AUDIO : OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
        _encoder.Bitrate = kind switch { SoundKind.Full => 128_000, SoundKind.Thin => 24_000, _ => 32_000 };
        _encoder.UseVBR = true;
        _encoder.UseConstrainedVBR = true;
        _encoder.Complexity = 5;
    }

    /// <summary>How many samples of each channel a packet has (RFC 6716 3.1). With several streams all have the same number.</summary>
    public static int SamplesIn(ReadOnlySpan<byte> packet) => OpusPacketInfo.GetNumSamples(packet, SampleRate);

    /// <summary>How many channels a kind has.</summary>
    public static int ChannelsOf(SoundKind kind) => kind switch { SoundKind.Surround51 => 6, SoundKind.Surround71 => 8, _ => Channels };

    /// <summary>Whether all the sound it got has left in packets. Somebody who goes over to another kind here misses nothing.</summary>
    public bool IsBetween => _filled == 0 && _joiner is null or { IsEmpty: true };

    /// <summary>Somebody takes its packets from the next one on. That one does not build on those before it. Without this the new listener's
    /// decoder would be wrong for 50 ms about how loud each band is.</summary>
    public void Renew() => _renews = true;

    /// <summary>Takes recorded sound of any length: one channel after the other in the order of Windows, and the time of its first sample.</summary>
    public void Push(ReadOnlySpan<float> samples, long time)
    {
        while (samples.Length > 0)
        {
            if (_filled == 0) _frameTime = time;
            int n = Math.Min(samples.Length, _frame.Length - _filled);
            samples[..n].CopyTo(_frame.AsSpan(_filled));
            _filled += n;
            samples = samples[n..];
            time += n / _channels * MediaClock.Second / SampleRate;
            if (_filled < _frame.Length) return;
            _filled = 0;
            int length = Encode();
            if (length <= 0) continue;
            if (_joiner == null) _send(_packet.AsMemory(0, length), _frameTime);
            else _joiner.Add(_packet.AsSpan(0, length), _frameTime);
        }
    }

    private int Encode()
    {
        bool renews = _renews;
        _renews = false;
        if (_surround == null)
        {
            if (renews != _encoder.PredictionDisabled) _encoder.PredictionDisabled = renews;
            return _encoder.Encode(_frame, _frame.Length / Channels, _packet, _most);
        }
        if (renews != _surround.PredictionDisabled) _surround.PredictionDisabled = renews;
        for (int i = 0; i < _frame.Length; i += _channels)
            for (int c = 0; c < _channels; c++) _ordered[i + c] = _frame[i + _order[c]];
        return _surround.EncodeMultistream(_ordered, _ordered.Length / _channels, _packet, _most);
    }
}

/// <summary>
/// Puts four Opus packets of one frame each into one packet, with the length
/// of each frame but the last in front of them (code 3 with different lengths,
/// RFC 6716 3.2.5). All frames of a packet are coded the same way, which its
/// first byte says. When the encoder goes over to another way, the frames that
/// wait leave at once.
/// </summary>
/// <param name="send">Takes each packet and the time of its first frame.</param>
internal sealed class OpusJoiner(Action<ReadOnlyMemory<byte>, long> send)
{
    private const int Most = 4;
    /// <summary>Bytes of the largest frame whose length fits into one byte (3.2.1). At 32 kbit/s one of 10 ms has about 40.</summary>
    public const int MostFrame = 251;

    private readonly byte[] _frames = new byte[Most * MostFrame], _lengths = new byte[Most], _packet = new byte[1 + Most + Most * MostFrame];
    private int _count, _bytes;
    private byte _coding;
    private long _time;

    /// <summary>No frame waits for others.</summary>
    public bool IsEmpty => _count == 0;

    public void Add(ReadOnlySpan<byte> packet, long time)
    {
        if (_count > 0 && packet[0] != _coding) Send();
        if (_count == 0) (_coding, _time) = (packet[0], time);
        var frame = packet[1..];
        frame.CopyTo(_frames.AsSpan(_bytes));
        _lengths[_count++] = (byte)frame.Length;
        _bytes += frame.Length;
        if (_count == Most) Send();
    }

    private void Send()
    {
        _packet[0] = (byte)(_coding | 3);
        _packet[1] = (byte)(0x80 | _count);
        _lengths.AsSpan(0, _count - 1).CopyTo(_packet.AsSpan(2));
        _frames.AsSpan(0, _bytes).CopyTo(_packet.AsSpan(1 + _count));
        var whole = _packet.AsMemory(0, 1 + _count + _bytes);
        (_count, _bytes) = (0, 0);
        send(whole, _time);
    }
}
