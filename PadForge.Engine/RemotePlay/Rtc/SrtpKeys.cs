using Org.BouncyCastle.Tls;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>The keys a DTLS handshake gives SRTP (RFC 5764 4.2): client key, server key, client salt, server salt,
/// one behind the other. Key 16 bytes in both profiles, salt 14 (RFC 3711) or 12 (RFC 7714 12).</summary>
internal sealed class SrtpKeys
{
    /// <summary>Protection profiles (RFC 5764 4.1.2, RFC 7714 14.2), the better one first.</summary>
    public const int AeadAes128Gcm = 0x0007, Aes128CmSha1_80 = 0x0001;
    public static readonly int[] Profiles = [AeadAes128Gcm, Aes128CmSha1_80];

    public int Profile { get; init; }
    public byte[] ClientKey { get; init; }
    public byte[] ServerKey { get; init; }
    public byte[] ClientSalt { get; init; }
    public byte[] ServerSalt { get; init; }

    public static int SaltLength(int profile) => profile == AeadAes128Gcm ? 12 : 14;

    /// <summary>BouncyCastle exports keys only when both sides used the extended master secret (RFC 7627). Browsers do.</summary>
    public static SrtpKeys Export(TlsContext context, int profile)
    {
        int salt = SaltLength(profile);
        byte[] m = context.ExportKeyingMaterial(ExporterLabel.dtls_srtp, null, 2 * (16 + salt));
        return new SrtpKeys
        {
            Profile = profile,
            ClientKey = m[..16], ServerKey = m[16..32],
            ClientSalt = m[32..(32 + salt)], ServerSalt = m[(32 + salt)..],
        };
    }
}
