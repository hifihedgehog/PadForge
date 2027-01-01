namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// What the two ends agreed on: payload types, stream numbers and header
/// extensions. A browser's offer makes one (SdpAnswer). Remote Link makes a
/// fixed one. The picture is H.264 or HEVC and the sound Opus.
/// </summary>
public sealed class MediaPlan
{
    /// <summary>The canonical name both streams carry, which lets a receiver keep them together (RFC 3550 6.5.1).</summary>
    public const string Name = "padforge";

    /// <summary>Payload types. -1 for a stream the receiver does not take. A viewer without the picture has no plan.</summary>
    public int Video = -1, Repair = -1, Audio = -1;
    /// <summary>
    /// The payload types of the picture and of its repairs in HEVC. -1 when the receiver takes H.264 alone. Both codecs
    /// go over the same two streams with one row of numbers each, so the type of a packet is all that names its codec,
    /// and the picture can change from one to the other with any key frame.
    /// </summary>
    public int Hevc = -1, HevcRepair = -1;
    /// <summary>
    /// The payload types of 5.1 and 7.1 sound (Link.SoundLayout). -1 when the receiver takes stereo alone. All three go over the stream of
    /// <see cref="Audio"/> with one row of numbers and one clock, so the kind of sound can change with any packet.
    /// </summary>
    public int Audio51 = -1, Audio71 = -1;
    public uint VideoSsrc = RtpStream.RandomSsrc(), RepairSsrc = RtpStream.RandomSsrc(), AudioSsrc = RtpStream.RandomSsrc();
    public RtpExtensions VideoExtensions, AudioExtensions;
}
