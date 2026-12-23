namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// The numbers of the RTP header extensions a receiver understands, 1 to 14,
/// or 0 for one it does not (RFC 8285 4.2, the one-byte form). A browser
/// chooses them in its offer. Remote Link uses fixed ones.
/// </summary>
public readonly record struct RtpExtensions(byte Sequence, byte PlayoutDelay, byte Mid, string MidValue)
{
    /// <summary>Bytes the extension block takes, its 4-byte head and padding included.</summary>
    public int Length
    {
        get
        {
            int n = (Sequence != 0 ? 3 : 0) + (PlayoutDelay != 0 ? 4 : 0) + (Mid != 0 ? 1 + MidValue.Length : 0);
            return n == 0 ? 0 : 4 + (n + 3 & ~3);
        }
    }
}
