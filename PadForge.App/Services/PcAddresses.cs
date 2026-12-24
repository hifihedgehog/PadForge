using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PadForge.Engine.RemotePlay.Rtc;

namespace PadForge.Services
{
    /// <summary>One IPv4 address of this PC and the network card it is on.</summary>
    /// <param name="Routers">What Windows lists as the card's routers. A Wi-Fi
    /// card can list one by IPv6 alone.</param>
    internal sealed record PcCard(IPAddress Address, NetworkInterfaceType Type, string Description, IReadOnlyList<IPAddress> Routers)
    {
        internal bool HasRouter => Routers.Any(r => !r.Equals(IPAddress.Any) && !r.Equals(IPAddress.IPv6Any));
    }

    /// <summary>The addresses of this PC that a page tells a device to
    /// open.</summary>
    internal static class PcAddresses
    {
        /// <summary>The address for a device on the same network, "localhost"
        /// without one, and the address in a ZeroTier network, or null. Reading
        /// every card took 68 ms on this PC, so it belongs on a worker.</summary>
        internal static (string Network, string ZeroTier) Read()
        {
            var cards = new List<PcCard>();
            try
            {
                foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (card.OperationalStatus != OperationalStatus.Up || card.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var has = card.GetIPProperties();
                    var routers = has.GatewayAddresses.Select(g => g.Address).ToList();
                    foreach (var one in has.UnicastAddresses)
                        if (one.Address.AddressFamily == AddressFamily.InterNetwork && !one.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                            cards.Add(new PcCard(one.Address, card.NetworkInterfaceType, card.Description, routers));
                }
            }
            catch (NetworkInformationException) { /* a card that went away meanwhile */ }
            return Choose(cards, HostAddress.Toward(new IPAddress(new byte[] { 8, 8, 8, 8 })));
        }

        /// <param name="wayOut">The address this PC reaches the internet from. It
        /// is the home's, except while a VPN is on, whose address no device in
        /// the home can open. Then the card with the home's router
        /// counts.</param>
        internal static (string Network, string ZeroTier) Choose(IReadOnlyList<PcCard> cards, IPAddress wayOut)
        {
            var homes = cards.Where(c => c.HasRouter && !IsZeroTier(c) && c.Type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Wireless80211).ToList();
            string network = ((homes.Find(c => c.Address.Equals(wayOut)) ?? homes.FirstOrDefault())?.Address ?? wayOut)?.ToString() ?? "localhost";
            string zeroTier = cards.FirstOrDefault(IsZeroTier)?.Address.ToString();
            return (network, zeroTier == network ? null : zeroTier);
        }

        /// <summary>ZeroTier's driver calls its card "ZeroTier Virtual Port"
        /// (windows/TapDriver6/zttap300.inf), and its service gives it a router
        /// that is none (osdep/WindowsEthernetTap.cpp).</summary>
        private static bool IsZeroTier(PcCard card) => card.Description.StartsWith("ZeroTier", StringComparison.Ordinal);
    }
}
