using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemoteLink.Dht;

namespace PadForge.Tests
{
    /// <summary>The relay address that paired PCs come back to. Anybody who has
    /// seen this PC's public key can call it.</summary>
    public partial class LinkServerTests
    {
        /// <summary>A PC that calls again is answered once its last call has
        /// ended here, also when that one broke off. So the called half lasts no
        /// longer than the calling half. A relay cannot run in a test, so this
        /// reads the source.</summary>
        [Fact]
        public void TheIdentityRelay_WaitsNoLongerThanACallerDoes()
        {
            string source = ExtrasPageTests.RepoText("PadForge.Engine", "RemoteLink", "LinkServer.cs");
            string Method(string start)
            {
                int at = source.IndexOf(start, StringComparison.Ordinal);
                Assert.True(at > 0, start);
                return source[at..source.IndexOf("/// <summary>", at, StringComparison.Ordinal)];
            }
            Assert.Contains("linked.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));", Method("async Task<bool> ConnectByIdentityRelayAsync("));
            Assert.Contains("timeout.CancelAfter(TimeSpan.FromSeconds(30));", Method("async Task AcceptRelayCallAsync("));
        }

        [Fact]
        public void TheIdentityRelay_TakesEightCallersAndEveryPairedPc()
        {
            var capability = new byte[32];
            new Random(11).NextBytes(capability);
            var friend = PeerIdentity.Generate();
            var trust = new PeerTrustStore();
            trust.Grant(friend.PublicKey, "Friend", "t", reconnect: true, gamepadOnly: false);
            trust.SetRendezvousCapability(friend.PublicKey, capability);
            using var server = new LinkServer(PeerIdentity.Generate(), trust, _ => true);
            uint paired = CodeRendezvous.ChannelForCapability(capability), other = paired ^ 1;
            var calls = (ConcurrentDictionary<string, byte>)typeof(LinkServer)
                .GetField("_relayInFlight", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(server);

            for (int i = 0; i < 8; i++)
            {
                Assert.True(server.TakesIdentityCall(other), $"no place after {i} calls");
                calls[$"caller {i}"] = 0;
            }
            Assert.False(server.TakesIdentityCall(other));
            Assert.True(server.TakesIdentityCall(paired));
        }

        /// <summary>A relay cannot run in a test, so this reads the source. Who
        /// calls a paired PC there takes that PC's key alone. The lane of the
        /// connection code is where a new PC pairs over a relay, and it still
        /// asks.</summary>
        [Fact]
        public void TheIdentityRelay_AsksNobodyWhetherToPair()
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder != null && !File.Exists(Path.Combine(folder.FullName, "PadForge.sln"))) folder = folder.Parent;
            Assert.NotNull(folder);
            string source = File.ReadAllText(Path.Combine(folder.FullName, "PadForge.Engine", "RemoteLink", "LinkServer.cs"));
            string Method(string name)
            {
                int start = source.IndexOf($" async {name}(", StringComparison.Ordinal);
                Assert.True(start > 0, name);
                return source[start..source.IndexOf("/// <summary>", start, StringComparison.Ordinal)];
            }
            Assert.Contains("_identity, _trust, expose, _caps, _ => false,", Method("Task AcceptRelayCallAsync"));
            Assert.Contains("expose.Reconnect ??= new LinkReconnectAuthorization(peerIdentityPublicKey,", Method("Task<bool> ConnectByIdentityRelayAsync"));
            Assert.Contains("_identity, _trust, expose, _caps, _approve,", Method("Task AcceptCodeRelayCallAsync"));
        }
    }
}
