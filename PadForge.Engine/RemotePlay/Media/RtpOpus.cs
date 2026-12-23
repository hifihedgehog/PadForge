using Concentus;
using Concentus.Enums;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// The PC's sound as Opus packets: 48 kHz, two channels, 10 ms each. One
/// Opus packet is one RTP payload and the timestamp counts samples at 48 kHz
/// (RFC 7587 4.1, 4.2). Restricted low delay leaves out the speech coder and
/// its look-ahead, which puts the encoder's own delay at 2.5 ms (RFC 6716 2,
/// and the Lookahead value Concentus reports).
/// </summary>
public sealed class RtpOpus
{
    public const int SampleRate = 48000, Channels = 2, FrameSamples = SampleRate / 100;

    private const int BitRate = 128_000;

    private readonly IOpusEncoder _encoder;
    private readonly float[] _frame = new float[FrameSamples * Channels];
    private readonly byte[] _packet = new byte[1275];                  // the largest Opus frame (RFC 6716 3.2.1)
    private readonly Action<ReadOnlyMemory<byte>, long> _send;
    private long _frameTime;
    private int _filled;

    /// <param name="send">Takes each packet and the time its first sample was heard on the PC.</param>
    public RtpOpus(Action<ReadOnlyMemory<byte>, long> send)
    {
        _send = send;
        _encoder = OpusCodecFactory.CreateEncoder(SampleRate, Channels, OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
        _encoder.Bitrate = BitRate;
        _encoder.UseVBR = true;
        _encoder.UseConstrainedVBR = true;
        _encoder.Complexity = 5;
    }

    /// <summary>Takes recorded sound of any length: left and right by turns, and the time of its first sample.</summary>
    public void Push(ReadOnlySpan<float> samples, long time)
    {
        while (samples.Length > 0)
        {
            if (_filled == 0) _frameTime = time;
            int n = Math.Min(samples.Length, _frame.Length - _filled);
            samples[..n].CopyTo(_frame.AsSpan(_filled));
            _filled += n;
            samples = samples[n..];
            time += n / Channels * MediaClock.Second / SampleRate;
            if (_filled < _frame.Length) return;
            _filled = 0;
            int length = _encoder.Encode(_frame, FrameSamples, _packet, _packet.Length);
            if (length > 0) _send(_packet.AsMemory(0, length), _frameTime);
        }
    }
}
