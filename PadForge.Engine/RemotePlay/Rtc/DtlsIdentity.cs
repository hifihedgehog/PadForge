using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>
/// The certificate PadForge shows in the DTLS handshake: ECDSA P-256, the
/// kind every WebRTC browser must accept (RFC 8827 6.5), signed by itself.
/// Nobody checks who issued it. The browser compares its SHA-256
/// fingerprint with the one in the SDP answer (RFC 8122 5), which came over
/// the web controller's own connection. One lives as long as the process.
/// </summary>
public sealed class DtlsIdentity
{
    internal byte[] Certificate { get; }
    internal string Fingerprint { get; }
    internal AsymmetricKeyParameter Key { get; }

    public DtlsIdentity()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=PadForge", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        Certificate = certificate.RawData;
        Fingerprint = FingerprintOf(Certificate);
        Key = PrivateKeyFactory.CreateKey(key.ExportPkcs8PrivateKey());
    }

    /// <summary>SHA-256 as SDP writes it: upper-case hex pairs with colons.</summary>
    internal static string FingerprintOf(byte[] certificate) => string.Join(':', SHA256.HashData(certificate).Select(b => b.ToString("X2")));
}
