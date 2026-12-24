using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using PadForge.Resources.Strings;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The addresses PadForge's pages tell a device to open: the one in this
    /// PC's home, whatever a VPN does to its way out, and the one in a ZeroTier
    /// network. Both follow the PC to another network.
    /// </summary>
    public sealed class PcAddressesTests
    {
        // This PC's cards on 2026-12-23, with other addresses.
        private static readonly PcCard s_wifi = Card("192.168.1.20", "Intel(R) Wi-Fi 6E AX210 160MHz", NetworkInterfaceType.Wireless80211, "192.168.1.1"),
            s_cable = Card("192.168.7.1", "Realtek Gaming 2.5GbE Family Controller"),
            s_zeroTier = Card("10.147.17.5", "ZeroTier Virtual Port", router: "25.255.255.254"),
            s_vpn = Card("10.5.0.2", "NordLynx Tunnel", (NetworkInterfaceType)53),
            s_hyperV = Card("172.28.0.1", "Hyper-V Virtual Ethernet Adapter");

        private static PcCard Card(string address, string description, NetworkInterfaceType type = NetworkInterfaceType.Ethernet, string router = null)
            => new(IPAddress.Parse(address), type, description, router == null ? [] : [IPAddress.Parse(router)]);

        private static (string Network, string ZeroTier) Choose(string wayOut, params PcCard[] cards)
            => PcAddresses.Choose(cards, wayOut == null ? null : IPAddress.Parse(wayOut));

        /// <summary>The card with the home's router, and not one a virtual
        /// machine or a cable to another device has.</summary>
        [Fact]
        public void ThePageNamesTheCardWithTheRouter()
            => Assert.Equal(("192.168.1.20", null), Choose("192.168.1.20", s_cable, s_hyperV, s_wifi));

        /// <summary>With a VPN on, the way out leaves by the VPN's card, whose
        /// address no phone in the home can open. OpenVPN's card calls itself an
        /// ordinary one and has no router.</summary>
        [Fact]
        public void AVpn_DoesNotChangeTheAddress()
        {
            Assert.Equal(("192.168.1.20", null), Choose("10.5.0.2", s_vpn, s_cable, s_wifi));
            Assert.Equal(("192.168.1.20", null), Choose("10.8.0.6", Card("10.8.0.6", "TAP-Windows Adapter V9"), s_wifi));
        }

        /// <summary>Some routers show themselves by IPv6 alone. The home's card
        /// counts then as well, and not Hamachi's, which always has one.</summary>
        [Theory]
        [InlineData("fe80::1", "192.168.1.20")]
        [InlineData("0.0.0.0", "25.1.2.3")]
        [InlineData("::", "25.1.2.3")]
        public void ARouterOfEitherKind_Counts(string router, string network)
            => Assert.Equal((network, null), Choose("192.168.1.20", Card("25.1.2.3", "LogMeIn Hamachi Virtual Ethernet Adapter", router: "25.0.0.1"),
                s_wifi with { Routers = [IPAddress.Parse(router)] }));

        /// <summary>Of two cards with a router, the one Windows uses.</summary>
        [Fact]
        public void OfTwoCards_TheOneInUseIsNamed()
        {
            var cable = s_cable with { Routers = [IPAddress.Parse("192.168.7.254")] };
            Assert.Equal("192.168.1.20", Choose("192.168.1.20", cable, s_wifi).Network);
            Assert.Equal("192.168.7.1", Choose("192.168.7.1", cable, s_wifi).Network);
            Assert.Equal("192.168.7.1", Choose("10.5.0.2", cable, s_wifi, s_vpn).Network);
        }

        /// <summary>ZeroTier's card has a router that is none, so it never
        /// takes the home's place. Where ZeroTier carries everything, the home's
        /// address stays too.</summary>
        [Theory]
        [InlineData("192.168.1.20")]
        [InlineData("10.147.17.5")]
        public void ZeroTier_HasAnAddressOfItsOwn(string wayOut)
            => Assert.Equal(("192.168.1.20", "10.147.17.5"), Choose(wayOut, s_zeroTier, s_wifi));

        /// <summary>A mobile connection has no home around it, and without any
        /// network only this PC itself is left. A second address that is the
        /// same is none.</summary>
        [Fact]
        public void WithoutAHome_TheWayOutIsNamed()
        {
            Assert.Equal(("100.70.1.2", null), Choose("100.70.1.2", Card("100.70.1.2", "Mobile Broadband", NetworkInterfaceType.Wwanpp, "100.70.1.1")));
            Assert.Equal(("10.147.17.5", null), Choose("10.147.17.5", s_zeroTier));
            Assert.Equal(("localhost", null), Choose(null));
            Assert.Equal(("localhost", null), Choose(null, s_cable));
        }

        /// <summary>Whatever this PC has, the two are addresses a browser can
        /// open.</summary>
        [Fact]
        public void ThisPcsOwn_AreAddresses()
        {
            var (network, zeroTier) = PcAddresses.Read();
            Assert.True(network == "localhost" || IPAddress.TryParse(network, out _), network);
            Assert.True(zeroTier == null || IPAddress.TryParse(zeroTier, out _), zeroTier);
        }

        // ─────────────────────────────────────────────
        //  Another network
        // ─────────────────────────────────────────────

        /// <summary>A listener that takes every address and never has a
        /// request.</summary>
        private sealed class Listener : IWebControllerListener
        {
            private readonly ManualResetEventSlim _stopped = new();
            public bool IsListening { get; private set; }
            public void Start(string prefix) => IsListening = true;
            public void AddPrefix(string prefix) { }
            public HttpListenerContext GetContext()
            {
                _stopped.Wait(TimeSpan.FromSeconds(10));
                throw new HttpListenerException();
            }
            public void Stop() { IsListening = false; _stopped.Set(); }
            public void Close() => Stop();
        }

        /// <summary>A PC that starts PadForge before it is on its network, or
        /// that moves to another, names its new address without a restart, and
        /// says so once.</summary>
        [Fact]
        public void AnotherNetwork_ChangesTheAddress()
        {
            (string, string) now = ("localhost", null);
            int read = 0;
            using var server = new WebControllerServer(_ => null, () => new Listener()) { Addresses = () => { Interlocked.Increment(ref read); return now; } };
            var said = new List<string>();
            server.StatusChanged += (_, status) => { lock (said) said.Add(status.Text); };
            Assert.Null(server.ZeroTierUrl);
            Assert.True(server.Start(18080));
            Assert.Equal(("http://localhost:18080", null), (server.Url, server.ZeroTierUrl));

            // Windows tells one change many times, and it is read once for
            // all that come in one go.
            now = ("192.168.1.20", "10.147.17.5");
            for (int i = 0; i < 200; i++) server.OnAddressChanged(null, EventArgs.Empty);
            Assert.True(SpinWait.SpinUntil(() => { lock (said) return said.Count == 2; }, TimeSpan.FromSeconds(20)));
            Assert.Equal(("http://192.168.1.20:18080", "http://10.147.17.5:18080"), (server.Url, server.ZeroTierUrl));
            Assert.Equal(string.Format(Strings.Instance.Server_RunningOn_Format, server.Url), said[1]);
            Assert.InRange(read, 2, 20);

            // The same ones again are no news.
            server.FollowAddresses();
            Assert.Equal(2, said.Count);
            now = ("192.168.1.20", null);
            server.FollowAddresses();
            Assert.Null(server.ZeroTierUrl);
            Assert.Equal(3, said.Count);

            server.Stop();
            Assert.Equal(Strings.Instance.Common_Stopped, said[3]);
            now = ("192.168.4.4", null);
            server.FollowAddresses();
            Assert.Equal(("http://192.168.1.20:18080", 4), (server.Url, said.Count));
        }

        /// <summary>The network that comes up while the listener starts, as it
        /// may right after the sign-in, is shown too. Windows told of it before
        /// anybody listened.</summary>
        [Fact]
        public void ANetworkThatComesUpDuringTheStart_IsShownToo()
        {
            int read = 0;
            using var server = new WebControllerServer(_ => null, () => new Listener())
            {
                Addresses = () => Interlocked.Increment(ref read) == 1 ? ("localhost", null) : ("192.168.1.20", null),
            };
            Assert.True(server.Start(18080));
            Assert.True(SpinWait.SpinUntil(() => server.Url == "http://192.168.1.20:18080", TimeSpan.FromSeconds(20)), server.Url);
        }

        /// <summary>Windows tells the listener of a change from its start to its
        /// stop. A test cannot change this PC's addresses, so the two lines are
        /// read.</summary>
        [Fact]
        public void TheListener_HearsOfAChangeWhileItRuns()
        {
            string source = OffLimitsSource.Read("PadForge.App/Services/WebControllerServer.cs");
            Assert.Contains("NetworkChange.NetworkAddressChanged += OnAddressChanged;", FenceSource.Body(source, "public bool Start("), StringComparison.Ordinal);
            Assert.Contains("NetworkChange.NetworkAddressChanged -= OnAddressChanged;", FenceSource.Body(source, "public void Stop()"), StringComparison.Ordinal);
        }
    }
}
