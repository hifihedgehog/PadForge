using System.Net;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;
using PadForge.Services;

namespace PadForge.Tests
{
    public class ReconnectPauseTests
    {
        private readonly ReconnectPause _pause = new();
        private static IPAddress At(byte host) => new([192, 168, 1, host]);

        /// <summary>A beacon from elsewhere with a paired PC's fingerprint kept
        /// PadForge from calling that PC for as long as it went on. A second
        /// address waits, since it can be the same PC on another
        /// network.</summary>
        [Fact]
        public void ACallToAnotherAddress_TakesNoTurnFromThePairedPc()
        {
            Assert.Equal(0, _pause.Begin("DEN", At(66), 0));
            Assert.Equal(1000, _pause.Begin("DEN", At(10), 100));
            Assert.Null(_pause.Begin("DEN", At(10), 5099));
            Assert.Equal(0, _pause.Begin("DEN", At(10), 5100));
        }

        [Fact]
        public void OnePcIsCalledAtFourAddressesInFiveSeconds()
        {
            // One after the other, each with a second to bring the link.
            for (byte i = 1; i <= 4; i++) Assert.Equal((i - 1) * 1000, _pause.Begin("DEN", At(i), i));
            Assert.Null(_pause.Begin("DEN", At(5), 5));
            Assert.Equal(0, _pause.Begin("ATTIC", At(5), 5));
            Assert.NotNull(_pause.Begin("DEN", At(5), 5001));
        }

        /// <summary>Four made-up addresses that are heard before the PC would take
        /// its turns every time.</summary>
        [Fact]
        public void MadeUpAddresses_LeaveThePcItsTurn()
        {
            static byte[] Order(int addresses) => ReconnectPause.InTurn([.. Enumerable.Range(1, addresses).Select(i => new DiscoveredPeer { Endpoint = new(At((byte)i), 27500) })])
                .Select(p => p.Endpoint.Address.GetAddressBytes()[3]).ToArray();
            Assert.Equal([1, 2, 3, 4], Order(4));
            Assert.Equal([6, 5, 4, 3, 2, 1], Order(6));
            Assert.Empty(Order(0));
        }
    }

    public partial class LinkServerTests
    {
        /// <summary>Discovery takes a beacon's fingerprint as it comes, so the PC
        /// at the address may be another one. It got the pairing question
        /// then.</summary>
        [Fact]
        public async Task AReconnect_TakesNoOtherPcForThePairedOne()
        {
            PeerIdentity den = PeerIdentity.Generate();
            var trust = new PeerTrustStore();
            trust.Grant(den.PublicKey, "Den", "t", reconnect: true, gamepadOnly: false);
            int asked = 0;
            using var here = new LinkServer(PeerIdentity.Generate(), trust, _ => { asked++; return true; });
            using var stranger = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            using var real = new LinkServer(den, new PeerTrustStore(), _ => true);
            StartOnFreePort(here);
            int strangersPort = StartOnFreePort(stranger), port = StartOnFreePort(real);

            Assert.False(await here.ReconnectAsync("127.0.0.1", strangersPort, den.PublicKey, new[] { PadInfo() }));
            Assert.Empty(here.ConnectedFingerprints());
            Assert.True(await here.ReconnectAsync("127.0.0.1", port, den.PublicKey, new[] { PadInfo() }));
            Assert.Equal(den.FingerprintHex, Assert.Single(here.ConnectedFingerprints()));
            Assert.Equal((0, 1), (asked, trust.Peers.Count));
        }
    }
}
