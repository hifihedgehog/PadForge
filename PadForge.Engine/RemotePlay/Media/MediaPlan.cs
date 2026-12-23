namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// What the two ends agreed on: payload types, stream numbers and header
/// extensions. A browser's offer makes one (SdpAnswer). Remote Link makes a
/// fixed one. The picture is always H.264 and the sound Opus.
/// </summary>
public sealed class MediaPlan
{
    /// <summary>The canonical name both streams carry, which lets a receiver keep them together (RFC 3550 6.5.1).</summary>
    public const string Name = "padforge";

    /// <summary>Payload types. -1 for a stream the receiver does not take. A viewer without the picture has no plan.</summary>
    public int Video = -1, Repair = -1, Audio = -1;
    public uint VideoSsrc = RtpStream.RandomSsrc(), RepairSsrc = RtpStream.RandomSsrc(), AudioSsrc = RtpStream.RandomSsrc();
    public RtpExtensions VideoExtensions, AudioExtensions;
}
