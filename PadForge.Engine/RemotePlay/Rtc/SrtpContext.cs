using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>
/// One direction of SRTP and SRTCP, in place, with .NET's AES and HMAC:
/// AEAD_AES_128_GCM (RFC 7714) and AES128_CM_HMAC_SHA1_80 (RFC 3711).
/// Compared with SharpSRTP src/SharpSRTP/SRTP/SrtpContext.cs and libsrtp
/// srtp/srtp.c, and checked with the test vectors of both RFCs.
/// Not safe for two threads at once.
/// </summary>
internal sealed class SrtpContext : IDisposable
{
    /// <summary>The most bytes a protected packet is longer than the plain one (GCM tag and SRTCP index).</summary>
    public const int Overhead = 20;

    private sealed class Rollover { public uint Count; public ushort Highest; public bool Runs; }

    private readonly bool _gcm;
    private readonly byte[] _rtpSalt, _rtcpSalt, _rtpAuth, _rtcpAuth;
    private readonly AesGcm _rtpGcm, _rtcpGcm;
    private readonly Aes _rtpAes, _rtcpAes;
    private readonly Dictionary<uint, Rollover> _rtp = new();
    private readonly Dictionary<uint, uint> _rtcpNext = new();
    private readonly Dictionary<uint, (uint Highest, ulong Seen)> _rtcpSeen = new();

    /// <summary>From one direction's master key and salt, as DTLS exports them.</summary>
    public SrtpContext(int profile, byte[] key, byte[] salt) : this(profile == SrtpKeys.AeadAes128Gcm,
        Derive(key, salt, 0, 16), Derive(key, salt, 1, 20), Derive(key, salt, 2, SrtpKeys.SaltLength(profile)),
        Derive(key, salt, 3, 16), Derive(key, salt, 4, 20), Derive(key, salt, 5, SrtpKeys.SaltLength(profile))) { }

    /// <summary>From session keys, which the RFC 7714 test vectors give.</summary>
    internal SrtpContext(bool gcm, byte[] rtpKey, byte[] rtpAuth, byte[] rtpSalt, byte[] rtcpKey, byte[] rtcpAuth, byte[] rtcpSalt)
    {
        _gcm = gcm;
        _rtpSalt = rtpSalt;
        _rtcpSalt = rtcpSalt;
        if (gcm) { _rtpGcm = new AesGcm(rtpKey, 16); _rtcpGcm = new AesGcm(rtcpKey, 16); return; }
        _rtpAuth = rtpAuth;
        _rtcpAuth = rtcpAuth;
        _rtpAes = Aes.Create();
        _rtpAes.Key = rtpKey;
        _rtcpAes = Aes.Create();
        _rtcpAes.Key = rtcpKey;
    }

    /// <summary>Key derivation with rate 0 (RFC 3711 4.3.1, 4.3.3). A 12-byte salt counts as 14 bytes ending in zeros (RFC 7714 11).</summary>
    internal static byte[] Derive(byte[] key, byte[] salt, byte label, int length)
    {
        Span<byte> iv = stackalloc byte[16];
        iv.Clear();
        salt.CopyTo(iv);
        iv[7] ^= label;
        using var aes = Aes.Create();
        aes.Key = key;
        var derived = new byte[length];
        CounterMode(aes, iv, derived);
        return derived;
    }

    /// <summary>AES in counter mode (RFC 3711 4.1.1). The last two bytes of the 16 count the blocks.</summary>
    private static void CounterMode(Aes aes, ReadOnlySpan<byte> iv, Span<byte> data)
    {
        int blocks = (data.Length + 15) / 16;
        Span<byte> stream = blocks <= 128 ? stackalloc byte[blocks * 16] : new byte[blocks * 16];
        for (int i = 0; i < blocks; i++)
        {
            iv.CopyTo(stream[(i * 16)..]);
            BinaryPrimitives.WriteUInt16BigEndian(stream[(i * 16 + 14)..], (ushort)i);
        }
        aes.EncryptEcb(stream, stream, PaddingMode.None);
        var words = MemoryMarshal.Cast<byte, ulong>(data);
        var keys = MemoryMarshal.Cast<byte, ulong>(stream);
        for (int i = 0; i < words.Length; i++) words[i] ^= keys[i];
        for (int i = words.Length * 8; i < data.Length; i++) data[i] ^= stream[i];
    }

    /// <summary>Protects an RTP packet and returns the new length. The span has <see cref="Overhead"/> bytes behind it.</summary>
    public int ProtectRtp(Span<byte> b, int length)
    {
        uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(b[8..]);
        ushort sequence = BinaryPrimitives.ReadUInt16BigEndian(b[2..]);
        uint rollover = RolloverOf(ssrc, sequence);
        int header = 12 + 4 * (b[0] & 15);
        if ((b[0] & 16) != 0) header += 4 + 4 * BinaryPrimitives.ReadUInt16BigEndian(b[(header + 2)..]);
        var payload = b[header..length];
        if (_gcm)
        {
            Span<byte> iv = stackalloc byte[12];                    // RFC 7714 8.1
            iv.Clear();
            BinaryPrimitives.WriteUInt32BigEndian(iv[2..], ssrc);
            BinaryPrimitives.WriteUInt32BigEndian(iv[6..], rollover);
            BinaryPrimitives.WriteUInt16BigEndian(iv[10..], sequence);
            Xor(iv, _rtpSalt);
            _rtpGcm.Encrypt(iv, payload, payload, b.Slice(length, 16), b[..header]);
            return length + 16;
        }
        Span<byte> counter = stackalloc byte[16];                   // RFC 3711 4.1.1
        counter.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(counter[4..], ssrc);
        BinaryPrimitives.WriteUInt32BigEndian(counter[8..], rollover);
        BinaryPrimitives.WriteUInt16BigEndian(counter[12..], sequence);
        Xor(counter, _rtpSalt);
        CounterMode(_rtpAes, counter, payload);
        BinaryPrimitives.WriteUInt32BigEndian(b[length..], rollover);   // authenticated, not sent (4.2)
        Span<byte> mac = stackalloc byte[20];
        HMACSHA1.HashData(_rtpAuth, b[..(length + 4)], mac);
        mac[..10].CopyTo(b[length..]);
        return length + 10;
    }

    /// <summary>
    /// How often this stream's 16-bit sequence number has wrapped at this
    /// packet (RFC 3711 3.3.1, appendix A). An older packet sent again gets
    /// its old count, so the same plain bytes give the same protected bytes
    /// and no GCM nonce covers two texts.
    /// </summary>
    private uint RolloverOf(uint ssrc, ushort sequence)
    {
        if (!_rtp.TryGetValue(ssrc, out var s)) _rtp[ssrc] = s = new Rollover();
        if (!s.Runs) { s.Runs = true; s.Highest = sequence; return s.Count; }
        int ahead = (short)(sequence - s.Highest);
        if (ahead <= 0) return sequence > s.Highest ? s.Count - 1 : s.Count;
        if (sequence < s.Highest) s.Count++;
        s.Highest = sequence;
        return s.Count;
    }

    /// <summary>Protects a compound RTCP packet and returns the new length (RFC 3711 3.4, RFC 7714 9).</summary>
    public int ProtectRtcp(Span<byte> b, int length)
    {
        uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(b[4..]);
        _rtcpNext.TryGetValue(ssrc, out uint index);
        _rtcpNext[ssrc] = index + 1 & 0x7FFFFFFF;
        uint word = index | 0x80000000;                             // the E bit: encrypted
        if (_gcm)
        {
            Span<byte> iv = stackalloc byte[12], covered = stackalloc byte[12];
            RtcpNonce(iv, ssrc, index);
            b[..8].CopyTo(covered);
            BinaryPrimitives.WriteUInt32BigEndian(covered[8..], word);
            _rtcpGcm.Encrypt(iv, b[8..length], b[8..length], b.Slice(length, 16), covered);
            BinaryPrimitives.WriteUInt32BigEndian(b[(length + 16)..], word);
            return length + 20;
        }
        Span<byte> counter = stackalloc byte[16], mac = stackalloc byte[20];
        RtcpCounter(counter, ssrc, index);
        CounterMode(_rtcpAes, counter, b[8..length]);
        BinaryPrimitives.WriteUInt32BigEndian(b[length..], word);
        HMACSHA1.HashData(_rtcpAuth, b[..(length + 4)], mac);
        mac[..10].CopyTo(b[(length + 4)..]);
        return length + 14;
    }

    /// <summary>The plain compound RTCP packet, or null when it does not authenticate or came before.</summary>
    public byte[] UnprotectRtcp(ReadOnlySpan<byte> p)
    {
        int length = p.Length - (_gcm ? 20 : 14);
        if (length < 8) return null;
        uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(p[4..]);
        uint word = BinaryPrimitives.ReadUInt32BigEndian(_gcm ? p[^4..] : p[length..]), index = word & 0x7FFFFFFF;
        if (Replayed(ssrc, index)) return null;
        var plain = p[..length].ToArray();
        if (_gcm)
        {
            Span<byte> iv = stackalloc byte[12], covered = stackalloc byte[12];
            RtcpNonce(iv, ssrc, index);
            p[..8].CopyTo(covered);
            BinaryPrimitives.WriteUInt32BigEndian(covered[8..], word);
            if (word >> 31 == 0) return null;                       // an unencrypted one is not something a browser sends
            try { _rtcpGcm.Decrypt(iv, p[8..length], p.Slice(length, 16), plain.AsSpan(8), covered); }
            catch (CryptographicException) { return null; }
        }
        else
        {
            Span<byte> mac = stackalloc byte[20];
            HMACSHA1.HashData(_rtcpAuth, p[..(length + 4)], mac);
            if (!CryptographicOperations.FixedTimeEquals(mac[..10], p[(length + 4)..])) return null;
            Span<byte> counter = stackalloc byte[16];
            RtcpCounter(counter, ssrc, index);
            if (word >> 31 != 0) CounterMode(_rtcpAes, counter, plain.AsSpan(8));
        }
        Remember(ssrc, index);
        return plain;
    }

    /// <summary>The replay check (RFC 3711 3.3.2) over the last 64 packets of each source.</summary>
    private bool Replayed(uint ssrc, uint index)
    {
        if (!_rtcpSeen.TryGetValue(ssrc, out var s) || index > s.Highest) return false;
        uint back = s.Highest - index;
        return back >= 64 || (s.Seen >> (int)back & 1) != 0;
    }

    private void Remember(uint ssrc, uint index)
    {
        if (!_rtcpSeen.TryGetValue(ssrc, out var s)) { _rtcpSeen[ssrc] = (index, 1); return; }
        if (index > s.Highest)
        {
            uint ahead = index - s.Highest;
            _rtcpSeen[ssrc] = (index, (ahead >= 64 ? 0 : s.Seen << (int)ahead) | 1);
        }
        else _rtcpSeen[ssrc] = (s.Highest, s.Seen | 1UL << (int)(s.Highest - index));
    }

    private void RtcpNonce(Span<byte> iv, uint ssrc, uint index)    // RFC 7714 9.1
    {
        iv.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(iv[2..], ssrc);
        BinaryPrimitives.WriteUInt32BigEndian(iv[8..], index);
        Xor(iv, _rtcpSalt);
    }

    private void RtcpCounter(Span<byte> counter, uint ssrc, uint index)
    {
        counter.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(counter[4..], ssrc);
        BinaryPrimitives.WriteUInt32BigEndian(counter[10..], index);
        Xor(counter, _rtcpSalt);
    }

    private static void Xor(Span<byte> a, byte[] b) { for (int i = 0; i < b.Length; i++) a[i] ^= b[i]; }

    public void Dispose()
    {
        _rtpGcm?.Dispose();
        _rtcpGcm?.Dispose();
        _rtpAes?.Dispose();
        _rtcpAes?.Dispose();
    }
}
