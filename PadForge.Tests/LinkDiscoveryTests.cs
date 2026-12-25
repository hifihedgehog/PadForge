using PadForge.Engine.RemoteLink;

namespace PadForge.Tests
{
    public class LinkDiscoveryTests
    {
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
