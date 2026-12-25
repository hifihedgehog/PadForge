using System;
using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using PadForge.Engine.RemoteLink;

namespace PadForge.Tests
{
    public partial class LinkServerTests
    {
        /// <summary>A punch probe begins a session that sends to the address the
        /// probe came from. Eight of them run for unknown PCs at most, and a
        /// paired PC gets its own beside them.</summary>
        [Fact]
        public void ProbesOfUnknownPcs_BeginEightSessionsAtMost()
        {
            PeerIdentity identity = PeerIdentity.Generate(), friend = PeerIdentity.Generate();
            var trust = new PeerTrustStore();
            trust.Grant(friend.PublicKey, "Friend", "t", reconnect: true, gamepadOnly: false);
            using var server = new LinkServer(identity, trust, _ => false);
            int port = StartOnFreePort(server);
            int remotePort;
            do { remotePort = FreePort(); } while (remotePort == port);
            var remote = new IPEndPoint(IPAddress.Loopback, remotePort);
            const BindingFlags inside = BindingFlags.NonPublic | BindingFlags.Instance;
            var sessions = (ConcurrentDictionary<string, byte>)typeof(LinkServer).GetField("_autoResponding", inside).GetValue(server);
            var respond = typeof(LinkServer).GetMethod("TryAutoRespondToPunch", inside);
            void Probe(byte[] fingerprint) => respond.Invoke(server,
                new object[] { remote, PunchProbe(fingerprint, LinkCode.TwoWayPunchNonce(identity.Fingerprint, fingerprint)) });

            for (int i = 0; i < 64; i++) Probe(RandomNumberGenerator.GetBytes(32));
            Assert.Equal(8, sessions.Count);
            Probe(friend.Fingerprint);
            Assert.Equal(9, sessions.Count);
            // The paired PC's next probe belongs to the session it has.
            Probe(friend.Fingerprint);
            Assert.Equal(9, sessions.Count);
        }
    }
}
