using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>
/// Which address of this PC a browser is told: the one its own page came in
/// on, because it has just reached the PC there.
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
}
