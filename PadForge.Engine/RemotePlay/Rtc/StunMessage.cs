using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>
/// The two STUN messages an ICE-lite host needs: it reads a Binding request
/// and writes the success response (RFC 8489 5, 14.2, 14.5, 14.7, RFC 8445
/// 7.3). The same steps as libpeer src/stun.c and libjuice src/stun.c.
/// </summary>
internal sealed class StunMessage
{
    private const uint Cookie = 0x2112A442;
    private const ushort BindingRequest = 0x0001, BindingSuccess = 0x0101;
    private const ushort Username = 0x0006, MessageIntegrity = 0x0008, XorMappedAddress = 0x0020,
                         UseCandidate = 0x0025, Fingerprint = 0x8028;

    private byte[] _transaction;

    /// <summary>The answering side's name fragment, a colon, the asking side's (RFC 8445 7.2.2).</summary>
    public string User { get; private set; }
    /// <summary>The browser chose this address pair (USE-CANDIDATE).</summary>
    public bool Nominated { get; private set; }
    /// <summary>MESSAGE-INTEGRITY matches the password.</summary>
    public bool Authentic { get; private set; }

    public static bool Looks(ReadOnlySpan<byte> d)
        => d.Length >= 20 && d[0] < 4 && BinaryPrimitives.ReadUInt32BigEndian(d[4..]) == Cookie;

    /// <summary>The name in a request, or null, to find the session it belongs to.</summary>
    public static string NameOf(ReadOnlySpan<byte> d) => Read(d, null)?.User;

    /// <summary>Reads a Binding request, or gives null for anything else.</summary>
    public static StunMessage Read(ReadOnlySpan<byte> d, byte[] password)
    {
        int length = BinaryPrimitives.ReadUInt16BigEndian(d[2..]);
        if (BinaryPrimitives.ReadUInt16BigEndian(d) != BindingRequest || length + 20 != d.Length || (length & 3) != 0) return null;
        var m = new StunMessage { _transaction = d.Slice(8, 12).ToArray() };
        for (int at = 20; at + 4 <= d.Length;)
        {
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(d[at..]), size = BinaryPrimitives.ReadUInt16BigEndian(d[(at + 2)..]);
            if (at + 4 + size > d.Length) return null;
            var value = d.Slice(at + 4, size);
            switch (type)
            {
                case Username: m.User = Encoding.UTF8.GetString(value); break;
                case UseCandidate: m.Nominated = true; break;
                case MessageIntegrity when size == 20 && password != null:
                    // The HMAC covers everything before this attribute, with a header length that ends behind it (14.5).
                    var covered = d[..at].ToArray();
                    BinaryPrimitives.WriteUInt16BigEndian(covered.AsSpan(2), (ushort)(at + 24 - 20));
                    m.Authentic = CryptographicOperations.FixedTimeEquals(HMACSHA1.HashData(password, covered), value);
                    return m;                                       // what follows it is not covered and does not count, FINGERPRINT aside
            }
            at += 4 + (size + 3 & ~3);
        }
        return m;
    }

    /// <summary>The success response: the address the request came from, MESSAGE-INTEGRITY, FINGERPRINT.</summary>
    public byte[] Success(IPEndPoint from, byte[] password)
    {
        var address = from.Address.IsIPv4MappedToIPv6 ? from.Address.MapToIPv4() : from.Address;
        byte[] ip = address.GetAddressBytes();
        int at = 20, total = 20 + 8 + ip.Length + 24 + 8;
        var m = new byte[total];
        BinaryPrimitives.WriteUInt16BigEndian(m, BindingSuccess);
        BinaryPrimitives.WriteUInt32BigEndian(m.AsSpan(4), Cookie);
        _transaction.CopyTo(m, 8);

        Head(m, at, XorMappedAddress, 4 + ip.Length);
        m[at + 5] = (byte)(address.AddressFamily == AddressFamily.InterNetwork ? 1 : 2);
        BinaryPrimitives.WriteUInt16BigEndian(m.AsSpan(at + 6), (ushort)(from.Port ^ Cookie >> 16));
        for (int i = 0; i < ip.Length; i++) m[at + 8 + i] = (byte)(ip[i] ^ m[4 + i]);      // cookie, then transaction id
        at += 8 + ip.Length;

        BinaryPrimitives.WriteUInt16BigEndian(m.AsSpan(2), (ushort)(at + 24 - 20));
        byte[] mac = HMACSHA1.HashData(password, m.AsSpan(0, at));
        Head(m, at, MessageIntegrity, 20);
        mac.CopyTo(m, at + 4);
        at += 24;

        BinaryPrimitives.WriteUInt16BigEndian(m.AsSpan(2), (ushort)(total - 20));
        uint crc = Crc32(m.AsSpan(0, at)) ^ 0x5354554E;
        Head(m, at, Fingerprint, 4);
        BinaryPrimitives.WriteUInt32BigEndian(m.AsSpan(at + 4), crc);
        return m;
    }

    private static void Head(byte[] m, int at, ushort type, int length)
    {
        BinaryPrimitives.WriteUInt16BigEndian(m.AsSpan(at), type);
        BinaryPrimitives.WriteUInt16BigEndian(m.AsSpan(at + 2), (ushort)length);
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint c = ~0u;
        foreach (byte b in data)
        {
            c ^= b;
            for (int bit = 0; bit < 8; bit++) c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1;
        }
        return ~c;
    }
}
