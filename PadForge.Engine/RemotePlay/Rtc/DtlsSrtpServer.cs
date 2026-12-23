using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>
/// The DTLS 1.2 server a browser shakes hands with, on BouncyCastle: ECDHE
/// with the P-256 certificate, the use_srtp extension, a client certificate
/// whose fingerprint is the one in the offer, and the exported SRTP keys
/// (RFC 5763 5, RFC 5764 4.1, 4.2). BouncyCastle 2.7.0 has no DTLS 1.3, and
/// browsers offer both. The same shape as SharpSRTP
/// src/SharpSRTP/DTLSSRTP/BcDtlsSrtpServer.cs and libpeer src/dtls_srtp.c.
///
/// No cookie exchange: the ICE check has already shown that the browser
/// holds the address it writes from.
/// </summary>
internal sealed class DtlsSrtpServer : DefaultTlsServer
{
    private readonly DtlsIdentity _identity;
    private readonly string _browserFingerprint;
    private int _profile;

    /// <summary>Set when the handshake is complete.</summary>
    public SrtpKeys Keys { get; private set; }

    public DtlsSrtpServer(DtlsIdentity identity, string browserFingerprint) : base(new BcTlsCrypto())
    {
        _identity = identity;
        _browserFingerprint = browserFingerprint;
    }

    protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();

    /// <summary>The first is the one RFC 8827 6.5 makes every browser have. A record of either has 8 bytes of nonce and 16 of tag, which <see cref="DtlsPipe"/> counts on.</summary>
    protected override int[] GetSupportedCipherSuites() =>
    [
        CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
        CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
    ];

    public override bool RequiresExtendedMasterSecret() => true;
    public override int GetHandshakeTimeoutMillis() => 15000;

    protected override TlsCredentialedSigner GetECDsaSignerCredentials()
    {
        var algorithm = new SignatureAndHashAlgorithm(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa);
        if (m_context.SecurityParameters.ClientSigAlgs?.Contains(algorithm) != true) throw new TlsFatalAlert(AlertDescription.handshake_failure);
        var crypto = (BcTlsCrypto)Crypto;
        var chain = new Certificate([crypto.CreateCertificate(_identity.Certificate)]);
        return new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context), crypto, _identity.Key, chain, algorithm);
    }

    public override void ProcessClientExtensions(IDictionary<int, byte[]> clientExtensions)
    {
        base.ProcessClientExtensions(clientExtensions);
        int[] offered = TlsSrtpUtilities.GetUseSrtpExtension(clientExtensions)?.ProtectionProfiles ?? [];
        _profile = SrtpKeys.Profiles.FirstOrDefault(offered.Contains);
        if (_profile == 0) throw new TlsFatalAlert(AlertDescription.handshake_failure);
    }

    public override IDictionary<int, byte[]> GetServerExtensions()
    {
        var extensions = TlsExtensionsUtilities.EnsureExtensionsInitialised(base.GetServerExtensions());
        TlsSrtpUtilities.AddUseSrtpExtension(extensions, new UseSrtpData([_profile], []));
        return extensions;
    }

    public override CertificateRequest GetCertificateRequest()
        => new([ClientCertificateType.ecdsa_sign, ClientCertificateType.rsa_sign], TlsUtilities.GetDefaultSupportedSignatureAlgorithms(m_context), null);

    public override void NotifyClientCertificate(Certificate clientCertificate)
    {
        if (clientCertificate == null || clientCertificate.IsEmpty
            || !string.Equals(DtlsIdentity.FingerprintOf(clientCertificate.GetCertificateAt(0).GetEncoded()), _browserFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new TlsFatalAlert(AlertDescription.bad_certificate);
    }

    public override void NotifyHandshakeComplete()
    {
        base.NotifyHandshakeComplete();
        Keys = SrtpKeys.Export(m_context, _profile);
    }
}
