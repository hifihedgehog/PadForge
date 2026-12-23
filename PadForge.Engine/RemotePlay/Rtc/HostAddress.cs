using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>
/// Which address of this PC a browser is told: the one its own page came in
/// on, because it has just reached the PC there. A browser whose page came
/// from another PC is told the one that leads to it.
/// </summary>
public static class HostAddress
{
    /// <summary>
    /// IPv4 inside IPv6 is written as IPv4. A link-local IPv6 address, which a
    /// phone can get for a .local name, holds only together with the number of
    /// a network card, and an ICE candidate has no field for that (RFC 8839
    /// 5.1). The same card's IPv4 address takes its place.
    /// </summary>
    public static IPAddress For(IPAddress local)
    {
        if (local.IsIPv4MappedToIPv6) return local.MapToIPv4();
        if (!local.IsIPv6LinkLocal) return local;
        var bytes = local.GetAddressBytes();
        foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
        {
            var addresses = card.GetIPProperties().UnicastAddresses.Select(a => a.Address).ToList();
            if (addresses.Exists(a => a.IsIPv6LinkLocal && a.GetAddressBytes().AsSpan().SequenceEqual(bytes) && (local.ScopeId == 0 || a.ScopeId == local.ScopeId)))
                return addresses.Find(a => a.AddressFamily == AddressFamily.InterNetwork) ?? local;
        }
        return local;
    }

    /// <summary>
    /// The address from which Windows would answer a device at
    /// <paramref name="there"/>, or null when no network leads there. A UDP
    /// socket that is connected knows it, and nothing is sent. libwebrtc finds
    /// a PC's default address the same way (rtc_base/network.cc,
    /// QueryDefaultLocalAddress).
    /// </summary>
    public static IPAddress Toward(IPAddress there)
    {
        if (there.IsIPv4MappedToIPv6) there = there.MapToIPv4();
        try
        {
            using var socket = new Socket(there.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(there, 9));
            return ((IPEndPoint)socket.LocalEndPoint).Address;
        }
        catch (SocketException) { return null; }
    }
}
