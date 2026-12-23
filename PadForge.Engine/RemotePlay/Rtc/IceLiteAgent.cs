using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>
/// The PC's side of ICE. A lite agent has one host address, sends no checks,
/// and answers the browser's (RFC 8445 2.5, 5.2). The browser is the
/// controlling side and names the address pair to use.
/// </summary>
internal sealed class IceLiteAgent
{
    private readonly byte[] _password;
    private readonly string _user;

    public string Fragment { get; } = RandomNumberGenerator.GetString(Letters, 8);
    public string Password { get; } = RandomNumberGenerator.GetString(Letters, 24);
    /// <summary>The browser's address, once it has named one.</summary>
    public IPEndPoint Remote { get; private set; }

    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    public IceLiteAgent(string browserFragment)
    {
        _password = Encoding.ASCII.GetBytes(Password);
        _user = Fragment + ":" + browserFragment;
    }

    /// <summary>The answer to a check, or null when it is not one of this session's.</summary>
    public byte[] Answer(ReadOnlySpan<byte> datagram, IPEndPoint from)
    {
        var check = StunMessage.Read(datagram, _password);
        if (check == null || !check.Authentic || check.User != _user) return null;
        // Facing a lite agent a browser nominates only the pair it uses, and the new one when it moves
        // (libwebrtc p2p/base/basic_ice_controller.cc, GetUseCandidateAttr).
        if (check.Nominated && !from.Equals(Remote)) Remote = from;
        return check.Success(from, _password);
    }
}
