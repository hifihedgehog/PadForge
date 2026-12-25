using System.Net;
using System.Net.Sockets;
using PadForge.Engine.RemoteLink;

namespace PadForge.Tests
{
    public class LinkDiscoveryTests
    {
        private static IPAddress Ip(string address) => IPAddress.Parse(address);

        [Theory]
        [InlineData("192.168.1.20", "255.255.255.0", "192.168.1.255")]
        [InlineData("172.16.5.4", "255.255.0.0", "172.16.255.255")]
        [InlineData("10.1.18.3", "255.255.240.0", "10.1.31.255")]
        [InlineData("192.168.1.21", "255.255.255.252", "192.168.1.23")]
        // A card with a cable and no router gives itself an address.
        [InlineData("169.254.7.9", "255.255.0.0", "169.254.255.255")]
        // The tunnel of a VPN has one or two addresses, and none that reaches all.
        [InlineData("10.0.0.2", "255.255.255.254", null)]
        [InlineData("10.0.0.2", "255.255.255.255", null)]
        // A card that names no mask.
        [InlineData("10.0.0.2", "0.0.0.0", "255.255.255.255")]
        public void ACardsBroadcastAddress(string address, string mask, string broadcast)
            => Assert.Equal(broadcast, LinkDiscovery.BroadcastAddress(Ip(address), Ip(mask))?.ToString());

        private static LinkDiscovery On(Func<IReadOnlyList<(IPAddress, IPAddress)>> addresses) => new() { OwnAddresses = addresses };
        private static readonly (IPAddress, IPAddress) Cable = (Ip("169.254.7.9"), Ip("255.255.0.0"));
        private static readonly (IPAddress, IPAddress) WiFi = (Ip("192.168.1.20"), Ip("255.255.255.0"));
        private static readonly (IPAddress, IPAddress) Dock = (Ip("192.168.1.21"), Ip("255.255.255.0"));
        private static readonly (IPAddress, IPAddress) Vpn = (Ip("10.0.0.2"), Ip("255.255.255.255"));

        /// <summary>The announcement went to 255.255.255.255 alone, which Windows
        /// sends out of one card. On a PC with a cable that leads to no router it
        /// left there, and the other PC on the Wi-Fi heard nothing. A card that
        /// refuses it, unplugged a moment ago, keeps it from no other.</summary>
        [Fact]
        public void TheAnnouncement_GoesOutOnEveryNetworkCard()
        {
            using var discovery = On(() => [Cable, WiFi, Dock, Vpn]);
            var tried = new List<string>();
            discovery.Announce(to =>
            {
                tried.Add(to.ToString());
                if (tried.Count < 3) throw new SocketException((int)SocketError.NetworkUnreachable);
            });
            Assert.Equal(["255.255.255.255:27501", "169.254.255.255:27501", "192.168.1.255:27501"], tried);
        }

        /// <summary>Reading a PC's cards takes tens of milliseconds, and there is an
        /// announcement every two seconds.</summary>
        [Fact]
        public void TheCards_AreReadAgainOnlyAfterAChange()
        {
            int read = 0;
            (IPAddress, IPAddress)[] cards = [Cable];
            using var discovery = On(() => { read++; return cards ?? throw new System.Net.NetworkInformation.NetworkInformationException(); });
            string Announced()
            {
                var to = new List<string>();
                discovery.Announce(at => to.Add(at.Address.ToString()));
                return string.Join(" ", to.Skip(1));
            }

            Assert.Equal(("169.254.255.255", "169.254.255.255", 1), (Announced(), Announced(), read));
            cards = [WiFi];
            Assert.Equal(("169.254.255.255", 1), (Announced(), read));
            discovery.OnAddressChanged(null, EventArgs.Empty);
            Assert.Equal(("192.168.1.255", "192.168.1.255", 2), (Announced(), Announced(), read));

            // Reading them fails, as it can while a card goes away. What was known stands, and they are read again.
            cards = null;
            discovery.OnAddressChanged(null, EventArgs.Empty);
            Assert.Equal(("192.168.1.255", 3), (Announced(), read));
            cards = [];
            Assert.Equal(("", "", 4), (Announced(), Announced(), read));
        }

        /// <summary>Windows tells discovery of a change from its start to its stop.
        /// No test starts one, so the lines are read.</summary>
        [Fact]
        public void Discovery_HearsOfAChangeWhileItRuns()
        {
            string source = OffLimitsSource.Read("PadForge.Engine/RemoteLink/LinkDiscovery.cs");
            Assert.Contains("NetworkChange.NetworkAddressChanged += OnAddressChanged;", FenceSource.Body(source, "public void Start("), StringComparison.Ordinal);
            Assert.Contains("NetworkChange.NetworkAddressChanged -= OnAddressChanged;", FenceSource.Body(source, "public void Stop()"), StringComparison.Ordinal);
        }

        /// <summary>A PC is heard once by each broadcast on a card and once in each
        /// network it shares with this one. It is one PC, at the address it was
        /// heard at first, for as long as it is heard there. With one address for a
        /// PC, each beacon from its other network was a change.</summary>
        [Fact]
        public void APcThatIsHeardTwice_IsOnePc()
        {
            long now = 1_000_000;
            using var discovery = new LinkDiscovery(() => now);
            int said = 0;
            discovery.PeersChanged += () => said++;
            IPAddress home = Ip("192.168.1.10"), tunnel = Ip("10.147.17.10");
            void Hear(IPAddress from, string name = "DEN", int port = 27500) => discovery.Hear(LinkDiscovery.BuildBeacon(port, name, "AB12"), from);
            string[] At() => discovery.HeardAt("AB12").Select(p => p.Endpoint.ToString()).ToArray();

            Hear(home);
            Hear(home);
            Assert.Equal((1, "192.168.1.10:27500"), (said, Assert.Single(discovery.Peers).Endpoint.ToString()));
            for (int i = 0; i < 10; i++)
            {
                Hear(tunnel);
                Hear(home);
                now += 2 * System.Diagnostics.Stopwatch.Frequency;
                discovery.DropSilent();
            }
            Assert.Equal(["192.168.1.10:27500", "10.147.17.10:27500"], At());
            Assert.Equal((2, "192.168.1.10:27500"), (said, Assert.Single(discovery.Peers).Endpoint.ToString()));

            // It says something else at one address, and keeps its place there.
            Hear(home, "STUDY", 27600);
            Assert.Equal((3, "STUDY"), (said, Assert.Single(discovery.Peers).Name));
            Assert.Equal(["192.168.1.10:27600", "10.147.17.10:27500"], At());

            // It leaves the first network.
            for (int i = 0; i < 6; i++)
            {
                now += 2 * System.Diagnostics.Stopwatch.Frequency;
                Hear(tunnel);
                discovery.DropSilent();
            }
            Assert.Equal(["10.147.17.10:27500"], At());
            Assert.Equal((4, "10.147.17.10:27500"), (said, Assert.Single(discovery.Peers).Endpoint.ToString()));

            // And the second.
            now += 11 * System.Diagnostics.Stopwatch.Frequency;
            Assert.Empty(discovery.Peers);
            Assert.Empty(At());
            discovery.DropSilent();
            Assert.Equal(5, said);
            Assert.Empty(discovery.HeardAt("CD34"));
        }

        [Fact]
        public void Beacon_RoundTrips()
        {
            var bytes = LinkDiscovery.BuildBeacon(27500, "BOBS-LAPTOP", "AABBCCDD11223344");
            Assert.True(LinkDiscovery.TryParseBeacon(bytes, out int port, out string name, out string fp));
            Assert.Equal(27500, port);
            Assert.Equal("BOBS-LAPTOP", name);
            Assert.Equal("AABBCCDD11223344", fp);
        }

        [Fact]
        public void Beacon_HandlesEmptyNameAndFingerprint()
        {
            var bytes = LinkDiscovery.BuildBeacon(1024, "", "");
            Assert.True(LinkDiscovery.TryParseBeacon(bytes, out int port, out string name, out string fp));
            Assert.Equal(1024, port);
            Assert.Equal("", name);
            Assert.Equal("", fp);
        }

        [Theory]
        [InlineData(new byte[] { 0x00 })]
        [InlineData(new byte[] { (byte)'P', (byte)'F', (byte)'L', (byte)'K', 99 })] // wrong version
        [InlineData(new byte[] { (byte)'X', (byte)'X', (byte)'X', (byte)'X', 1, 0, 0, 0 })] // wrong magic
        public void Beacon_RejectsMalformed(byte[] data)
        {
            Assert.False(LinkDiscovery.TryParseBeacon(data, out _, out _, out _));
        }

        /// <summary>A PC that is turned off leaves the list of nearby PCs,
        /// which is read again only when the discovery says that it has
        /// changed. It said so for a PC that was found and never for one that
        /// fell silent.</summary>
        [Fact]
        public void APcThatFallsSilent_IsTakenOffTheList_AndThatIsSaidOnce()
        {
            long now = 1_000_000;
            long Seconds(double s) => (long)(s * System.Diagnostics.Stopwatch.Frequency);
            using var discovery = new LinkDiscovery(() => now);
            int said = 0;
            var shown = new List<string>();
            discovery.PeersChanged += () => { said++; shown = discovery.Peers.Select(p => p.Name).ToList(); };
            void Hear(string name, byte at) =>
                discovery.Hear(LinkDiscovery.BuildBeacon(27500, name, name.ToLowerInvariant()), new System.Net.IPAddress([192, 168, 1, at]));

            Hear("Den", 10);
            Hear("Attic", 11);
            Assert.Equal((2, 2), (said, shown.Count));

            // Both go on, one every two seconds, as a PadForge announces itself.
            for (int i = 0; i < 6; i++)
            {
                now += Seconds(2);
                Hear("Den", 10);
                if (i < 2) Hear("Attic", 11);
                discovery.DropSilent();
            }
            // The other one has been silent for eight seconds.
            Assert.Equal((2, 2), (said, discovery.Peers.Count));

            now += Seconds(2.5);
            Hear("Den", 10);
            // Reading the list tells nobody and takes nobody off it.
            Assert.Equal("Den", Assert.Single(discovery.Peers).Name);
            Assert.Equal(2, said);
            discovery.DropSilent();
            Assert.Equal(3, said);
            Assert.Equal(["Den"], shown);
            discovery.DropSilent();
            Assert.Equal(3, said);

            // It is back.
            Hear("Attic", 11);
            Assert.Equal(4, said);
            Assert.Equal(["Attic", "Den"], shown);
        }

        /// <summary>A timer looks for the PCs that fell silent, so a listener
        /// that fails there would end PadForge.</summary>
        [Fact]
        public void AListenerThatFails_EndsNothing()
        {
            long now = 1_000_000;
            using var discovery = new LinkDiscovery(() => now);
            discovery.Hear(LinkDiscovery.BuildBeacon(27500, "Den", "den"), new System.Net.IPAddress([192, 168, 1, 10]));
            int said = 0;
            discovery.PeersChanged += () => { said++; throw new NullReferenceException("a fault of the listener"); };
            now += 11 * System.Diagnostics.Stopwatch.Frequency;
            discovery.DropSilent();
            Assert.Equal((1, 0), (said, discovery.Peers.Count));
        }

        /// <summary>One program that made up fingerprints filled the list of
        /// 256, and a PC that was new to it got no place.</summary>
        [Fact]
        public void OneAddress_HoldsFourPlacesOnTheList()
        {
            using var discovery = new LinkDiscovery(() => 1_000_000);
            void Hear(string name, byte at) =>
                discovery.Hear(LinkDiscovery.BuildBeacon(27500, name, name.ToLowerInvariant()), new System.Net.IPAddress([192, 168, 1, at]));

            for (int i = 0; i < 300; i++) Hear("Made up " + i, 66);
            Hear("Den", 10);
            Assert.Equal(["Den", "Made up 0", "Made up 1", "Made up 2", "Made up 3"], discovery.Peers.Select(p => p.Name).ToList());

            // A beacon from there that names another PC would be its fifth.
            Hear("Den", 66);
            Assert.Single(discovery.HeardAt("den"));
        }

        /// <summary>One PC that sent from ever new addresses would fill the memory
        /// with them.</summary>
        [Fact]
        public void TheList_Holds256AddressesOfAllPcsTogether()
        {
            using var discovery = new LinkDiscovery(() => 1_000_000);
            byte[] beacon = LinkDiscovery.BuildBeacon(27500, "Den", "den");
            for (int i = 0; i < 1000; i++) discovery.Hear(beacon, new IPAddress([10, 0, (byte)(i >> 8), (byte)i]));
            Assert.Equal(256, discovery.HeardAt("den").Count);
            discovery.Hear(LinkDiscovery.BuildBeacon(27500, "Attic", "attic"), Ip("192.168.1.11"));
            Assert.Equal("Den", Assert.Single(discovery.Peers).Name);
        }

        [Fact]
        public void Beacon_RejectsTruncatedNameLength()
        {
            // Valid header claiming a 200-byte name but no bytes follow.
            var good = LinkDiscovery.BuildBeacon(5000, "x", "ab");
            var truncated = good[..(good.Length - 1)]; // drop the last name byte
            Assert.False(LinkDiscovery.TryParseBeacon(truncated, out _, out _, out _));
        }

        [Fact]
        public void Beacon_ClampsOverlongName()
        {
            string longName = new string('Z', 300);
            var bytes = LinkDiscovery.BuildBeacon(27500, longName, "aa");
            Assert.True(LinkDiscovery.TryParseBeacon(bytes, out _, out string name, out _));
            Assert.True(name.Length <= 64);
        }
    }
}
