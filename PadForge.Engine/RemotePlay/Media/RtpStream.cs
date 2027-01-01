using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// One RTP stream: its source number, sequence numbers and timestamps, and
/// the header in front of each payload (RFC 3550 5.1, extensions RFC 8285 4.2).
/// </summary>
internal sealed class RtpStream
{
    /// <summary>Where the transport-wide sequence number sits when a stream has the extension: it is always the first one.</summary>
    private const int SequenceAt = 12 + 4 + 1;

    private readonly RtpExtensions _extensions;
    private readonly int _clockRate;
    private long _anchorTime;
    private uint _anchor;
    private ushort _sequence;
    private uint _packets, _octets;

    public uint Ssrc { get; }
    public int HeaderLength { get; }
    /// <summary>Whether the packets can carry the number that counts the packets of all streams. The receiver reports those that do.</summary>
    public bool Numbered => _extensions.Sequence != 0;

    public RtpStream(uint ssrc, int clockRate, RtpExtensions extensions)
    {
        Ssrc = ssrc;
        _clockRate = clockRate;
        _extensions = extensions;
        HeaderLength = 12 + extensions.Length;
        // The first sequence number and timestamp are random (RFC 3550 5.1). The sequence number starts in
        // the lower half, so SRTP's rollover counter cannot be misread at the start (RFC 3711 3.3.1).
        _sequence = (ushort)(RandomNumberGenerator.GetInt32(1, 0x8000));
        _anchor = RandomSsrc();
    }

    public static uint RandomSsrc() => (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);

    /// <summary>The RTP timestamp of a moment on the media clock.</summary>
    public uint Timestamp(long time)
    {
        long since = time - _anchorTime;
        return _anchor + (uint)(since / MediaClock.Second * _clockRate + since % MediaClock.Second * _clockRate / MediaClock.Second);
    }

    /// <summary>Ties a moment to a timestamp. Sound counts its samples on the sound device's clock, which
    /// drifts from the media clock, so each sound packet sets this and the reports stay right.</summary>
    public void Anchor(long time, uint timestamp) { _anchorTime = time; _anchor = timestamp; }

    /// <summary>Writes header and payload and returns the packet's length. <see cref="Number"/> comes when it leaves.</summary>
    public int Write(Span<byte> packet, int payloadType, ReadOnlySpan<byte> payload, bool marker, uint timestamp)
    {
        packet[1] = (byte)((marker ? 0x80 : 0) | payloadType);
        BinaryPrimitives.WriteUInt16BigEndian(packet[2..], _sequence++);
        BinaryPrimitives.WriteUInt32BigEndian(packet[4..], timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(packet[8..], Ssrc);
        packet[0] = (byte)(HeaderLength > 12 ? 0x90 : 0x80);
        if (HeaderLength > 12) WriteExtensions(packet);
        payload.CopyTo(packet[HeaderLength..]);
        Count(payload.Length);
        return HeaderLength + payload.Length;
    }

    /// <summary>
    /// Writes a lost packet again as this stream's next packet: the same
    /// header fields and extensions, the lost sequence number, the lost
    /// payload (RFC 4588 4). It is a new packet and gets a number of its own.
    /// </summary>
    public int WriteRepair(Span<byte> packet, int payloadType, ReadOnlySpan<byte> lost)
    {
        int header = HeaderOf(lost);
        lost[..header].CopyTo(packet);
        packet[1] = (byte)(lost[1] & 0x80 | payloadType);
        BinaryPrimitives.WriteUInt16BigEndian(packet[2..], _sequence++);
        BinaryPrimitives.WriteUInt32BigEndian(packet[8..], Ssrc);
        lost.Slice(2, 2).CopyTo(packet[header..]);
        lost[header..].CopyTo(packet[(header + 2)..]);
        Count(lost.Length - header + 2);
        return lost.Length + 2;
    }

    /// <summary>The sequence number of the packet that a repair brings again.</summary>
    public static ushort Repaired(ReadOnlySpan<byte> repair) => BinaryPrimitives.ReadUInt16BigEndian(repair[HeaderOf(repair)..]);

    private static int HeaderOf(ReadOnlySpan<byte> packet) => packet[0] == 0x90 ? 16 + 4 * BinaryPrimitives.ReadUInt16BigEndian(packet[14..]) : 12;

    /// <summary>Writes the number that counts the packets of all streams into a packet of a stream that is <see cref="Numbered"/>, or takes its
    /// place with padding when the packet gets none (RFC 8285 4.2: a zero byte between two elements).</summary>
    public void Number(Span<byte> packet, ushort? running)
    {
        // draft-holmer-rmcat-transport-wide-cc-extensions-01 2
        packet[SequenceAt - 1] = (byte)(running == null ? 0 : _extensions.Sequence << 4 | 2 - 1);
        BinaryPrimitives.WriteUInt16BigEndian(packet[SequenceAt..], running ?? 0);
    }

    private void Count(int payload) { _packets++; _octets += (uint)payload; }

    private void WriteExtensions(Span<byte> packet)
    {
        BinaryPrimitives.WriteUInt16BigEndian(packet[12..], 0xBEDE);
        BinaryPrimitives.WriteUInt16BigEndian(packet[14..], (ushort)((HeaderLength - 16) / 4));
        int o = 16;
        if (_extensions.Sequence != 0) o += 3;                         // Number writes it
        if (_extensions.PlayoutDelay != 0)
        {
            // 12 bits of least and 12 bits of most delay in units of 10 ms, both 0: show each picture as it
            // arrives (libwebrtc docs/native-code/rtp-hdrext/playout-delay). Its rendering goes by this value.
            packet[o++] = (byte)(_extensions.PlayoutDelay << 4 | 3 - 1);
            packet.Slice(o, 3).Clear();
            o += 3;
        }
        if (_extensions.Mid != 0)
        {
            // Which m-line this stream belongs to (RFC 9143 15).
            packet[o++] = (byte)(_extensions.Mid << 4 | _extensions.MidValue.Length - 1);
            o += Encoding.ASCII.GetBytes(_extensions.MidValue, packet[o..]);
        }
        packet[o..HeaderLength].Clear();
    }

    /// <summary>
    /// Writes a sender report, which ties this stream's timestamps to the
    /// clock both streams share, and the name both streams share (RFC 3550
    /// 6.4.1 and 6.5). A receiver keeps lips and sound together with it.
    /// </summary>
    public int WriteReport(Span<byte> packet, string name, long time)
        => RtcpWriter.SenderReport(packet, Ssrc, MediaClock.Ntp(time), Timestamp(time), _packets, _octets, name);
}
