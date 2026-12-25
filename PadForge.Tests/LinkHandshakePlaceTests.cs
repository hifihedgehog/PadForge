using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;

namespace PadForge.Tests
{
    /// <summary>The places for PCs that connect and have not linked yet. One
    /// address holds half of them at most, and a connection that says nothing
    /// gives its place back.</summary>
    public partial class LinkServerTests
    {
        private static async Task<TcpClient> SayNothing(int port)
        {
            var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync("127.0.0.1", port);
            return client;
        }

        /// <summary>Whether the server closes the connection in that time.</summary>
        private static async Task<bool> IsClosed(TcpClient client, int ms)
        {
            using var over = new CancellationTokenSource(ms);
            try { return await client.GetStream().ReadAsync(new byte[1], over.Token) == 0; }
            catch (OperationCanceledException) { return false; }
            catch (IOException) { return true; }
        }

        [Fact]
        public async Task OneAddressHoldsHalfOfThePlacesAtMost()
        {
            using var host = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true) { KeyExchangeTime = TimeSpan.FromMinutes(1) };
            int port = StartOnFreePort(host);
            var silent = new List<TcpClient>();
            try
            {
                for (int i = 0; i < 5; i++) silent.Add(await SayNothing(port));
                Assert.True(await IsClosed(silent[4], 5000), "the fifth connection of one PC was kept");
                Assert.False(await IsClosed(silent[0], 100));
                Assert.False(await IsClosed(silent[3], 100));
            }
            finally { foreach (var client in silent) client.Dispose(); }
        }

        [Fact]
        public async Task ConnectionsThatSayNothingGiveTheirPlacesBack()
        {
            using var host = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true) { KeyExchangeTime = TimeSpan.FromSeconds(1) };
            using var other = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            int port = StartOnFreePort(host);
            StartOnFreePort(other, avoid: port);
            var silent = new List<TcpClient>();
            try
            {
                for (int i = 0; i < 4; i++) silent.Add(await SayNothing(port));
                foreach (var client in silent) Assert.True(await IsClosed(client, 10_000), "a connection that said nothing kept its place");
                // A place is free a moment after its connection closed.
                bool linked = false;
                for (int i = 0; i < 100 && !linked; i++)
                {
                    linked = await other.ConnectAsync("127.0.0.1", port, new[] { PadInfo() });
                    if (!linked) await Task.Delay(50);
                }
                Assert.True(linked, "a PC found no place after the silent ones were gone");
            }
            finally { foreach (var client in silent) client.Dispose(); }
        }

        /// <summary>The user reads the code on both PCs before they answer. The
        /// time for the keys has run out by then and ends nothing. It is three
        /// seconds here, so that a busy PC exchanges them in time.</summary>
        [Fact]
        public async Task TheUsersAnswerMayTakeLongerThanTheKeys()
        {
            var time = TimeSpan.FromSeconds(3);
            using var host = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(),
                _ => { Thread.Sleep(time * 1.1); return true; }) { KeyExchangeTime = time };
            using var other = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            int port = StartOnFreePort(host);
            StartOnFreePort(other, avoid: port);
            Assert.True(await other.ConnectAsync("127.0.0.1", port, new[] { PadInfo() }));
            Assert.True(await WaitUntil(() => host.ConnectedFingerprints().Count == 1, 5000));
        }
    }
}
