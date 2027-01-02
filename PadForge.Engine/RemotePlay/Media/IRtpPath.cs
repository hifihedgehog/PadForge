namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// The line between the media and what carries it. In front of it are the
/// packetizers, Opus, the send history, the reports and the rate: plain RTP
/// and RTCP. Behind it is a carrier. A browser session protects the packets
/// with SRTP and sends them from its UDP port. Remote Link seals the same
/// packets in its own datagrams.
/// </summary>
public interface IRtpPath
{
    /// <summary>The largest plain RTP packet this carrier takes, its header included.</summary>
    int MaxPacket { get; }

    /// <summary>Whether the receiver puts each report of what arrived into one datagram, as a browser does. A report about more than some 1,400
    /// packets does not fit, and the browser sends none at all then (libwebrtc modules/rtp_rtcp/source/rtcp_sender.cc, max_packet_size_).</summary>
    bool ReportsAreShort => false;

    /// <summary>How many packets the receiver keeps behind a missing one until the repair is there, or 0 where that sets no limit.</summary>
    int Keeps => 0;

    /// <summary>Free bytes every packet array has behind the packet, so a carrier can protect it in place.</summary>
    public const int Tail = 32;

    /// <summary>Sends one plain RTP packet. The carrier may change the bytes.
    /// A sequence number that is sent a second time carries the same bytes as the first time.</summary>
    void SendRtp(byte[] packet, int length);

    /// <summary>Sends one plain compound RTCP packet. The carrier may change the bytes.</summary>
    void SendRtcp(byte[] packet, int length);
}
