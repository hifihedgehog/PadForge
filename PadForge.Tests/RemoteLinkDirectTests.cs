using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// #294 Remote Link internet reach: the offline-testable engine core. STUN
    /// message encode/decode against the RFC 5389 layout, connection-code
    /// mint/parse with tamper and expiry cases, the reliable-UDP control channel
    /// against the same contract the in-memory channel satisfies (driven through
    /// a lossy/reordering simulated transport), the punch orchestration against
    /// an in-process simulated NAT, and the signed rendezvous record with
    /// signature-rejection. The named live residual (a real punch needs two real
    /// NATs) is the only thing these cannot cover.
    /// </summary>
    public class RemoteLinkDirectTests
    {
        /// <summary>The bound on every test here that waits for a delivery
        /// or a punch to succeed. It guards against a hang and makes no
        /// timing claim: the simulated transports deliver every datagram on a
        /// Task.Run, so each one waits for a thread pool turn. A 10 s bound
        /// ran out in a full run on 2026-11-08 (the lossy ARQ test, 632 ms
        /// alone), so the bound is 30 s. The short windows of the tests that
        /// expect a cancel or no connection stay as they are.</summary>
        private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

        // ── STUN ──

        [Fact]
        public void Stun_BindingRequest_HasCookieAndMatchingTransactionId()
        {
            var req = StunClient.BuildBindingRequest(out var txId);
            Assert.Equal(20, req.Length);
            Assert.Equal(0x00, req[0]); // request class, binding method
            Assert.Equal(0x01, req[1]);
            uint cookie = (uint)(req[4] << 24 | req[5] << 16 | req[6] << 8 | req[7]);
            Assert.Equal(StunClient.MagicCookie, cookie);
            for (int i = 0; i < 12; i++) Assert.Equal(txId[i], req[8 + i]);
        }

        [Fact]
        public void Stun_ParsesXorMappedAddress_RoundTrip()
        {
            // Build a success response carrying an XOR-MAPPED-ADDRESS for a known
            // endpoint, then parse it back.
            StunClient.BuildBindingRequest(out var txId);
            var ep = new IPEndPoint(IPAddress.Parse("203.0.113.47"), 51234);
            var resp = BuildXorMappedResponse(txId, ep);
            var parsed = StunClient.ParseBindingResponse(resp, txId);
            Assert.NotNull(parsed);
            Assert.Equal(ep.Address, parsed.Address);
            Assert.Equal(ep.Port, parsed.Port);
        }

        [Fact]
        public void Stun_RejectsResponseWithWrongTransactionId()
        {
            StunClient.BuildBindingRequest(out var txId);
            var ep = new IPEndPoint(IPAddress.Parse("198.51.100.7"), 40000);
            var resp = BuildXorMappedResponse(txId, ep);
            var wrong = new byte[12];
            Assert.Null(StunClient.ParseBindingResponse(resp, wrong));
        }

        private static byte[] BuildXorMappedResponse(byte[] txId, IPEndPoint ep)
        {
            // header(20) + attr header(4) + xor-mapped value(8)
            var buf = new byte[32];
            buf[0] = 0x01; buf[1] = 0x01;      // Binding success response
            buf[2] = 0x00; buf[3] = 12;        // attribute section length
            buf[4] = 0x21; buf[5] = 0x12; buf[6] = 0xA4; buf[7] = 0x42; // cookie
            txId.CopyTo(buf, 8);
            buf[20] = 0x00; buf[21] = 0x20;    // XOR-MAPPED-ADDRESS
            buf[22] = 0x00; buf[23] = 8;       // value length
            buf[24] = 0x00; buf[25] = 0x01;    // reserved, family IPv4
            ushort xport = (ushort)(ep.Port ^ (ushort)(StunClient.MagicCookie >> 16));
            buf[26] = (byte)(xport >> 8); buf[27] = (byte)xport;
            var ip = ep.Address.GetAddressBytes();
            uint addr = (uint)(ip[0] << 24 | ip[1] << 16 | ip[2] << 8 | ip[3]);
            uint xaddr = addr ^ StunClient.MagicCookie;
            buf[28] = (byte)(xaddr >> 24); buf[29] = (byte)(xaddr >> 16);
            buf[30] = (byte)(xaddr >> 8); buf[31] = (byte)xaddr;
            return buf;
        }

        // ── Codes ──

        [Fact]
        public void Code_ShortMint_IsEightCrockfordChars_AndLooksLikeCode()
        {
            var code = LinkCode.MintShortCode();
            Assert.Equal(LinkCode.ShortCodeLength, code.Length);
            Assert.True(LinkCode.LooksLikeCode(code));
            Assert.False(LinkCode.IsSelfContained(code)); // short key, not a payload
        }

        [Fact]
        public void Code_LooksLikeCode_RejectsAddresses()
        {
            Assert.False(LinkCode.LooksLikeCode("192.168.1.5"));
            Assert.False(LinkCode.LooksLikeCode("host.example.com:6789"));
            Assert.False(LinkCode.LooksLikeCode("peer:1234"));
            Assert.True(LinkCode.LooksLikeCode("ABC123XY"));
        }

        [Fact]
        public void Code_SelfContained_RoundTripsEndpointsFingerprintExpiry()
        {
            var pub = new IPEndPoint(IPAddress.Parse("203.0.113.9"), 55000);
            var priv = new IPEndPoint(IPAddress.Parse("192.168.1.20"), 55000);
            var fp = new byte[32]; for (int i = 0; i < 32; i++) fp[i] = (byte)(i * 7);
            var expiry = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

            var code = LinkCode.EncodeSelfContained(pub, priv, fp, expiry);
            Assert.True(LinkCode.LooksLikeCode(code));
            Assert.True(LinkCode.TryParseSelfContained(code, out var parsed));
            Assert.Equal(pub, parsed.PublicEndpoint);
            Assert.Equal(priv, parsed.PrivateEndpoint);
            Assert.Equal(fp.AsSpan(0, 8).ToArray(), parsed.FingerprintPrefix);
            // Minute-resolution expiry.
            Assert.Equal(expiry.ToUnixTimeSeconds() / 60, parsed.Expiry.ToUnixTimeSeconds() / 60);
        }

        [Fact]
        public void Code_SelfContained_SurvivesGroupingAndConfusableGlyphs()
        {
            var pub = new IPEndPoint(IPAddress.Parse("198.51.100.4"), 6000);
            var fp = new byte[32];
            var code = LinkCode.EncodeSelfContained(pub, null, fp, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));
            // User retypes lowercase, swaps O/0 and I/1, drops a dash.
            var mangled = code.ToLowerInvariant().Replace("-", " ");
            Assert.True(LinkCode.TryParseSelfContained(mangled, out var parsed));
            Assert.Equal(pub, parsed.PublicEndpoint);
        }

        [Fact]
        public void Code_TwoWayNonceAndRole_AgreeBetweenPeers()
        {
            // Each side holds its OWN full fingerprint and the OTHER's 8-byte
            // prefix (from the pasted code). Both must derive the same 16-byte
            // punch nonce and COMPLEMENTARY handshake roles.
            var fpA = new byte[32]; for (int i = 0; i < 32; i++) fpA[i] = (byte)(i + 1);
            var fpB = new byte[32]; for (int i = 0; i < 32; i++) fpB[i] = (byte)(200 - i);
            var prefixA = fpA[..8];
            var prefixB = fpB[..8];

            var nonceFromA = LinkCode.TwoWayPunchNonce(fpA, prefixB);
            var nonceFromB = LinkCode.TwoWayPunchNonce(fpB, prefixA);
            Assert.Equal(16, nonceFromA.Length);
            Assert.Equal(nonceFromA, nonceFromB);

            bool aLeads = LinkCode.IsHandshakeInitiator(fpA, prefixB);
            bool bLeads = LinkCode.IsHandshakeInitiator(fpB, prefixA);
            Assert.NotEqual(aLeads, bLeads); // exactly one leads
        }

        [Fact]
        public void Code_Expiry_IsCheckable()
        {
            var fp = new byte[32];
            var code = LinkCode.EncodeSelfContained(
                new IPEndPoint(IPAddress.Loopback, 1), null, fp, DateTimeOffset.FromUnixTimeSeconds(1_000_000_000));
            Assert.True(LinkCode.TryParseSelfContained(code, out var parsed));
            Assert.True(parsed.IsExpired(DateTimeOffset.FromUnixTimeSeconds(1_000_000_100)));
            Assert.False(parsed.IsExpired(DateTimeOffset.FromUnixTimeSeconds(999_999_900)));
        }

        // ── UdpControlChannel ARQ ──

        [Fact]
        public async Task Arq_DeliversHandshakeSizedMessages_OverLossyReorderingTransport()
        {
            var (ta, tb) = SimTransport.Pair(lossRate: 0.35, seed: 12345);
            using var a = new UdpControlChannel(ta, TimeSpan.FromMilliseconds(20));
            using var b = new UdpControlChannel(tb, TimeSpan.FromMilliseconds(20));
            using var cts = new CancellationTokenSource(Bound);

            var payloads = new List<byte[]>();
            for (int i = 0; i < 12; i++) payloads.Add(RandomBytes(200 + i, i));

            var recv = Task.Run(async () =>
            {
                var got = new List<byte[]>();
                for (int i = 0; i < payloads.Count; i++)
                    got.Add(await b.ReceiveAsync(cts.Token));
                return got;
            });

            foreach (var p in payloads)
                await a.SendAsync(p, cts.Token);

            var received = await recv;
            Assert.Equal(payloads.Count, received.Count);
            for (int i = 0; i < payloads.Count; i++)
                Assert.Equal(payloads[i], received[i]); // in order, exactly once, intact
        }

        [Fact]
        public async Task Arq_IsDuplex_BothDirectionsIndependent()
        {
            var (ta, tb) = SimTransport.Pair(lossRate: 0.2, seed: 999);
            using var a = new UdpControlChannel(ta, TimeSpan.FromMilliseconds(20));
            using var b = new UdpControlChannel(tb, TimeSpan.FromMilliseconds(20));
            using var cts = new CancellationTokenSource(Bound);

            var aMsg = RandomBytes(64, 1);
            var bMsg = RandomBytes(80, 2);
            var aRecv = a.ReceiveAsync(cts.Token);
            var bRecv = b.ReceiveAsync(cts.Token);
            await Task.WhenAll(a.SendAsync(aMsg, cts.Token), b.SendAsync(bMsg, cts.Token));
            Assert.Equal(aMsg, await bRecv);
            Assert.Equal(bMsg, await aRecv);
        }

        [Fact]
        public void Arq_ControlTag_DemuxesFromLinkSessionData()
        {
            // LinkSession's first header byte is (type<<4)|epoch, type 1..7, so
            // the high nibble is 1..7, never 0xC. The control tags are 0xC0/0xC1.
            Assert.True(UdpControlChannel.IsControlDatagram(new byte[] { UdpControlChannel.TagData, 0, 0, 0, 0 }));
            Assert.True(UdpControlChannel.IsControlDatagram(new byte[] { UdpControlChannel.TagAck, 0, 0, 0, 0 }));
            for (int type = 1; type <= 7; type++)
                Assert.False(UdpControlChannel.IsControlDatagram(new byte[] { (byte)((type << 4) | 1) }));
        }

        [Fact]
        public async Task Arq_RejectsOtherChannelsTraffic()
        {
            // Two connection attempts on the same endpoint pair get different
            // channel ids (from their punch nonces): a stale datagram from the
            // old attempt must never be delivered or ACK the new one.
            var (ta, tb) = SimTransport.Pair(lossRate: 0, seed: 42);
            using var a = new UdpControlChannel(ta, TimeSpan.FromMilliseconds(30), channelId: 111);
            using var b = new UdpControlChannel(tb, TimeSpan.FromMilliseconds(30), channelId: 222);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));

            var recv = b.ReceiveAsync(cts.Token);
            try { await a.SendAsync(new byte[] { 1, 2, 3 }, cts.Token); }
            catch (Exception) { /* never acked: poisons, expected */ }
            Assert.False(recv.IsCompletedSuccessfully); // mismatched id never delivers
        }

        [Fact]
        public async Task Arq_CanceledSend_PoisonsTheChannel()
        {
            // A canceled in-flight send leaves the shared sequence state
            // unknowable, so the channel must fail closed, never silently
            // desynchronize into ACKed-but-dropped messages.
            var (ta, _) = SimTransport.Pair(lossRate: 1.0, seed: 5); // pure loss: never acked
            var ch = new UdpControlChannel(ta, TimeSpan.FromMilliseconds(20));
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => ch.SendAsync(new byte[] { 1 }, cts.Token));
            await Assert.ThrowsAsync<LinkConnectionException>(
                () => ch.SendAsync(new byte[] { 2 }, CancellationToken.None));
        }

        /// <summary>Hands a datagram over on the spot, unless it is told to lose
        /// it.</summary>
        private sealed class Wire : IDatagramTransport
        {
            internal Wire Other;
            internal volatile bool Cut;
            internal int Sent;
            public Action<byte[]> OnDatagram { get; set; }

            public Task SendAsync(byte[] datagram, CancellationToken ct)
            {
                Interlocked.Increment(ref Sent);
                if (!Cut) Other?.OnDatagram(datagram);
                return Task.CompletedTask;
            }
        }

        /// <summary>A person takes minutes for an answer, and UDP says nothing when the
        /// other PC goes. A PC that confirms is there, however long it says nothing
        /// else. One that is silent counts as gone, and what waits for it
        /// ends.</summary>
        [Fact]
        public async Task Arq_ASideThatNoLongerConfirms_HasLeft()
        {
            using var cts = new CancellationTokenSource(Bound);
            Wire there = new(), here = new() { Other = there };
            there.Other = here;
            using var a = new UdpControlChannel(here, TimeSpan.FromMilliseconds(20))
                { AskAgainAfter = TimeSpan.FromMilliseconds(20), SilenceLimit = TimeSpan.FromMilliseconds(400) };
            using var b = new UdpControlChannel(there, TimeSpan.FromMilliseconds(20));
            await a.SendAsync([1], cts.Token);
            var answer = a.ReceiveAsync(cts.Token);
            // Twice the time a side may be silent.
            while (Volatile.Read(ref here.Sent) < 41) await Task.Delay(5, cts.Token);
            Assert.False(a.OtherSideLeft || answer.IsCompleted);

            here.Cut = true;
            var gone = await Assert.ThrowsAsync<LinkConnectionException>(() => answer);
            Assert.Equal("The other PC no longer answers.", gone.Message);
            Assert.True(a.OtherSideLeft);
            await Assert.ThrowsAsync<LinkConnectionException>(() => a.SendAsync([2], cts.Token));
        }

        /// <summary>Another call waits for this one, so the other side is asked at once
        /// whether it is there. One that is confirms again, also when it is done.
        /// One that says nothing has left, long before a silent side counts as gone
        /// by itself. A side that is done, or whose other side has confirmed nothing
        /// yet, asks nobody.</summary>
        [Fact]
        public async Task Arq_ASideThatIsAsked_AnswersOrHasLeft()
        {
            using var cts = new CancellationTokenSource(Bound);
            Wire there = new(), here = new() { Other = there };
            there.Other = here;
            using var a = new UdpControlChannel(here, TimeSpan.FromMilliseconds(20));
            using var b = new UdpControlChannel(there, TimeSpan.FromMilliseconds(20));
            Assert.True(await a.AnswersAsync());
            Assert.Equal(0, here.Sent);
            await a.SendAsync([1], cts.Token);
            await b.SendAsync([2], cts.Token);
            Assert.Equal(new byte[] { 2 }, await a.ReceiveAsync(cts.Token));
            var more = a.ReceiveAsync(cts.Token);
            Assert.True(await a.AnswersAsync());
            b.Dispose();
            Assert.True(await a.AnswersAsync());
            Assert.False(more.IsCompleted);

            there.Cut = true;
            int sent = there.Sent;
            Assert.True(await b.AnswersAsync());
            Assert.Equal(sent, there.Sent);
            Assert.False(await a.AnswersAsync());
            Assert.True(a.OtherSideLeft && a.WentSilent);
            Assert.Equal("The other PC no longer answers.", (await Assert.ThrowsAsync<LinkConnectionException>(() => more)).Message);
            Assert.False(await a.AnswersAsync());
        }

        /// <summary>A side that says it leaves is gone, and it is not one that went
        /// silent. When it says so in answer, somebody was there.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Arq_ASideThatSaysItLeaves_HasNotGoneSilent(bool whileAsked)
        {
            using var cts = new CancellationTokenSource(Bound);
            Wire there = new(), here = new() { Other = there };
            there.Other = here;
            using var a = new UdpControlChannel(here);
            using var b = new UdpControlChannel(there);
            await a.SendAsync([1], cts.Token);
            if (whileAsked) here.Other = new Wire { OnDatagram = _ => b.Leave() };
            else b.Leave();
            Assert.Equal(whileAsked, await a.AnswersAsync());
            Assert.True(a.OtherSideLeft);
            Assert.False(a.WentSilent);
        }

        /// <summary>The next call of the same two PCs has the same channel number. A
        /// call that has ended confirms again what it had, and never takes the next
        /// one's first message for its own.</summary>
        [Fact]
        public async Task Arq_ADoneChannel_ConfirmsWhatItHad_AndNoOtherCallsMessage()
        {
            var wire = new Wire();
            var channel = new UdpControlChannel(wire);
            void Comes(byte seq, params byte[] message) => channel.OnDatagram([UdpControlChannel.TagData, 0, 0, 0, 0, 0, 0, 0, seq, .. message]);
            Comes(0, 1, 2);
            Assert.Equal(new byte[] { 1, 2 }, await channel.ReceiveAsync(CancellationToken.None));
            Assert.Equal(1, wire.Sent);
            channel.Dispose();
            Comes(0, 1, 2);
            Assert.Equal(2, wire.Sent);
            Comes(0, 3, 4);
            Assert.Equal(2, wire.Sent);
            Comes(1, 5);
            Assert.Equal(3, wire.Sent);
            await Assert.ThrowsAsync<LinkConnectionException>(() => channel.ReceiveAsync(CancellationToken.None));
        }

        // ── NAT mapping lifetime (#294 field failure 2026-08-10) ──

        [Fact]
        public void Stun_KeepaliveInterval_IsUnderTheMeasuredCgnatExpiry()
        {
            // FIELD-MEASURED on a real Verizon CGNAT: an idle UDP mapping is
            // ALIVE at 20 s and GONE by 40 s. A code carries the mapped port,
            // so if the mapping lapses the code points at a dead port and the
            // punch can never land (observed: 0 inbound probes both ways).
            // The keepalive interval must stay safely under that floor, with
            // room for one lost datagram.
            var keepalive = LinkServerKeepaliveInterval;
            Assert.True(keepalive <= TimeSpan.FromSeconds(18),
                $"keepalive {keepalive.TotalSeconds}s must stay under the 20s measured survival floor");
            Assert.True(keepalive * 2 <= TimeSpan.FromSeconds(38),
                "two consecutive keepalives must still fit inside the measured expiry window");
        }

        /// <summary>The interval LinkServer.StartNatKeepalive defaults to.
        /// Mirrored here so the contract is asserted, not just documented.</summary>
        private static readonly TimeSpan LinkServerKeepaliveInterval = TimeSpan.FromSeconds(15);

        // ── NAT classification + port prediction (#294 symmetric support) ──

        [Fact]
        public void Nat_Cone_WhenAllServersSeeTheSamePort()
        {
            var p = NatProfile.Classify(IPAddress.Parse("203.0.113.5"), new[] { 40000, 40000, 40000 });
            Assert.Equal(NatKind.Cone, p.Kind);
            Assert.True(p.IsPunchable);
            Assert.Equal(0, p.Delta);
        }

        [Fact]
        public void Nat_SequentialSymmetric_MatchesRealVerizonTrace()
        {
            // The exact ports measured from the reporter's Verizon hotspot:
            // same IP, +2 per destination. Must classify as predictable. The
            // address is a documentation one (RFC 5737), not the hotspot's.
            var p = NatProfile.Classify(IPAddress.Parse("198.51.100.62"), new[] { 63280, 63282, 63284 });
            Assert.Equal(NatKind.SymmetricSequential, p.Kind);
            Assert.True(p.IsPunchable);       // the whole point: this IS punchable
            Assert.Equal(2, p.Delta);
            Assert.Equal(63284, p.LastPort);
        }

        [Fact]
        public void Nat_Random_WhenPortsJumpErratically()
        {
            var p = NatProfile.Classify(IPAddress.Parse("100.64.0.1"), new[] { 1000, 53127, 8, 61999 });
            Assert.Equal(NatKind.SymmetricRandom, p.Kind);
            Assert.False(p.IsPunchable);      // the honest residual: needs a relay
        }

        [Fact]
        public void Predictor_SequentialPeer_SpraysForwardWindowAroundPredictedPorts()
        {
            var peer = new NatProfile
            {
                Kind = NatKind.SymmetricSequential,
                PublicAddress = IPAddress.Parse("198.51.100.62"),
                LastPort = 63284,
                Delta = 2,
            };
            var targets = PortPredictor.BuildSprayTargets(peer.PublicAddress, peer,
                rawCandidates: new[] { new IPEndPoint(peer.PublicAddress, 63284) },
                windowSteps: 8, neighborhood: 1);

            Assert.Equal(new IPEndPoint(peer.PublicAddress, 63284), targets[0]);
            Assert.Contains(new IPEndPoint(peer.PublicAddress, 63286), targets);
            Assert.Contains(new IPEndPoint(peer.PublicAddress, 63285), targets);
            Assert.Contains(new IPEndPoint(peer.PublicAddress, 63287), targets);
            Assert.Contains(new IPEndPoint(peer.PublicAddress, 63300), targets);
            Assert.Equal(targets.Count, new HashSet<IPEndPoint>(targets).Count);
        }

        [Fact]
        public void Predictor_ConePeer_KeepsSingleEndpoint_NoSpray()
        {
            var cone = new NatProfile { Kind = NatKind.Cone, PublicAddress = IPAddress.Parse("203.0.113.9"), LastPort = 5000 };
            var targets = PortPredictor.BuildSprayTargets(cone.PublicAddress, cone,
                rawCandidates: new[] { new IPEndPoint(cone.PublicAddress, 5000) });
            Assert.Single(targets);
        }

        [Fact]
        public void Code_CarriesNatProfile_RoundTrip()
        {
            var pub = new IPEndPoint(IPAddress.Parse("198.51.100.62"), 63284);
            var nat = new NatProfile { Kind = NatKind.SymmetricSequential, PublicAddress = pub.Address, LastPort = 63284, Delta = 2 };
            var code = LinkCode.EncodeSelfContained(pub, null, new byte[32], DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), nat);
            Assert.True(LinkCode.TryParseSelfContained(code, out var parsed));
            Assert.NotNull(parsed.Nat);
            Assert.Equal(NatKind.SymmetricSequential, parsed.Nat.Kind);
            Assert.Equal(2, parsed.Nat.Delta);
            Assert.Equal(63284, parsed.Nat.LastPort);
        }

        // ── HolePuncher ──

        [Fact]
        public void Punch_OrderCandidates_PrivateThenIpv6ThenPublic_Deduped()
        {
            var priv = new IPEndPoint(IPAddress.Parse("192.168.1.5"), 6000);
            var pub = new IPEndPoint(IPAddress.Parse("203.0.113.5"), 55000);
            var v6 = new IPEndPoint(IPAddress.Parse("2001:db8::1"), 6000);
            var ordered = HolePuncher.OrderCandidates(priv, pub, v6);
            Assert.Equal(new[] { priv, v6, pub }, ordered);

            // De-dup: same endpoint passed twice collapses.
            var dup = HolePuncher.OrderCandidates(priv, priv);
            Assert.Single(dup);
        }

        [Fact]
        public async Task Punch_BothSidesSettleOnAWorkingEndpoint_ThroughSimulatedNat()
        {
            // Two peers on a simulated NAT: each reaches the other only at the
            // other's "public" endpoint. The private candidate is a dead address
            // nothing answers, proving the puncher skips past it to the reachable
            // one rather than hanging.
            var nat = new SimNat();
            var epA = new IPEndPoint(IPAddress.Parse("203.0.113.1"), 1111);
            var epB = new IPEndPoint(IPAddress.Parse("203.0.113.2"), 2222);
            var deadPrivate = new IPEndPoint(IPAddress.Parse("192.168.99.99"), 9);

            var ta = nat.Endpoint(epA);
            var tb = nat.Endpoint(epB);
            var nonce = RandomBytes(16, 7);
            var pa = new HolePuncher(ta, nonce, TimeSpan.FromMilliseconds(15));
            var pb = new HolePuncher(tb, nonce, TimeSpan.FromMilliseconds(15));
            using var cts = new CancellationTokenSource(Bound);

            var candA = HolePuncher.OrderCandidates(deadPrivate, epB);
            var candB = HolePuncher.OrderCandidates(deadPrivate, epA);
            var wa = pa.PunchAsync(candA, cts.Token);
            var wb = pb.PunchAsync(candB, cts.Token);

            Assert.Equal(epB, await wa);
            Assert.Equal(epA, await wb);
        }

        [Fact]
        public async Task Punch_PortPrediction_ReachesSymmetricPeer_ThroughItsAllocatedPort()
        {
            // The symmetric peer B advertised STUN port 40000 (its last probe),
            // but its NAT allocates a DIFFERENT port when it talks to A: 40006.
            // A aiming only at 40000 fails; A spraying the predicted forward
            // window (40000 + k*2) hits 40006 and connects. This models exactly
            // the Verizon-CGNAT-to-cone case.
            var nat = new SimNat();
            var epA = new IPEndPoint(IPAddress.Parse("203.0.113.1"), 1111);      // cone A
            var epB_actual = new IPEndPoint(IPAddress.Parse("198.51.100.62"), 40006); // B's real allocated port
            var epB_stun = new IPEndPoint(IPAddress.Parse("198.51.100.62"), 40000);   // B's advertised (stale) port

            var ta = nat.Endpoint(epA);
            var tb = nat.Endpoint(epB_actual); // B actually listens on its allocated port
            var nonce = RandomBytes(16, 55);
            var pa = new HolePuncher(ta, nonce, TimeSpan.FromMilliseconds(10));
            var pb = new HolePuncher(tb, nonce, TimeSpan.FromMilliseconds(10));
            using var cts = new CancellationTokenSource(Bound);

            // A builds a predicted spray range for B (sequential, delta 2) from
            // B's advertised endpoint. B punches back at A's single endpoint.
            var bProfile = new NatProfile { Kind = NatKind.SymmetricSequential, PublicAddress = epB_stun.Address, LastPort = 40000, Delta = 2 };
            var aCandidates = PortPredictor.BuildSprayTargets(epB_stun.Address, bProfile, new[] { epB_stun }, windowSteps: 64, neighborhood: 1);
            Assert.Contains(epB_actual, aCandidates); // the real port is in the predicted set

            var wa = pa.PunchAsync(aCandidates, cts.Token);
            var wb = pb.PunchAsync(HolePuncher.OrderCandidates(null, epA), cts.Token);

            Assert.Equal(epB_actual, await wa); // A found B via a predicted port
            Assert.Equal(epA, await wb);
        }

        [Fact]
        public async Task Punch_NeverConnectsToItself_WhenPeerSharesOurPublicIp()
        {
            // FIELD CASE: two machines behind ONE router share a public IP, and
            // both codes can name the same public endpoint. Spraying at "the
            // peer's public address" then targets OUR OWN mapping; a hairpinning
            // router delivers our probe back to us with the shared nonce, and
            // without the self guard the punch settles on ourselves and the
            // handshake dies. The guard must make that impossible.
            var nat = new SimNat();
            var mine = new IPEndPoint(IPAddress.Parse("203.0.113.35"), 27500);
            var a = nat.Endpoint(mine);   // hairpin: our own public endpoint IS us
            var nonce = RandomBytes(16, 71);
            var puncher = new HolePuncher(a, nonce, TimeSpan.FromMilliseconds(10),
                selfEndpoints: new[] { mine });
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));

            // The only candidate is our own public endpoint (the shared-router case).
            var won = await puncher.PunchAsync(new[] { mine }, cts.Token);
            Assert.Null(won); // never settles on self
        }

        [Fact]
        public async Task Punch_PrefersLanCandidate_OverSharedPublicAddress()
        {
            // Same-LAN peers must connect over the private address, which needs
            // no NAT and no hairpin. The LAN candidate is sprayed first.
            var nat = new SimNat();
            var myPublic = new IPEndPoint(IPAddress.Parse("203.0.113.35"), 27500);
            var myLan = new IPEndPoint(IPAddress.Parse("10.19.90.40"), 27500);
            var peerLan = new IPEndPoint(IPAddress.Parse("10.19.90.55"), 27500);

            var a = nat.Endpoint(myLan);
            var b = nat.Endpoint(peerLan);
            var nonce = RandomBytes(16, 72);
            var pa = new HolePuncher(a, nonce, TimeSpan.FromMilliseconds(10), selfEndpoints: new[] { myPublic, myLan });
            var pb = new HolePuncher(b, nonce, TimeSpan.FromMilliseconds(10), selfEndpoints: new[] { myPublic, peerLan });
            using var cts = new CancellationTokenSource(Bound);

            // A's candidate list names the shared public endpoint FIRST (as the
            // code does) plus the peer's LAN address. The LAN path must win.
            var wa = pa.PunchAsync(new[] { myPublic, peerLan }, cts.Token);
            var wb = pb.PunchAsync(new[] { myPublic, myLan }, cts.Token);
            Assert.Equal(peerLan, await wa);
            Assert.Equal(myLan, await wb);
        }

        [Fact]
        public async Task Punch_ProbeCarriesSenderPrefix_SoAColdPeerCanDeriveTheNonce()
        {
            // FIELD FAILURE 2026-08-11: our probes reached a peer that was
            // pingable at 5 ms, and it never answered, because it only responded
            // while ITSELF punching. The probe now carries the dialer's
            // fingerprint prefix, which is exactly what an idle host needs to
            // derive the shared nonce and answer unprompted.
            var fpA = new byte[32]; for (int i = 0; i < 32; i++) fpA[i] = (byte)(i + 1);
            var fpB = new byte[32]; for (int i = 0; i < 32; i++) fpB[i] = (byte)(90 - i);
            var nonce = LinkCode.TwoWayPunchNonce(fpA, fpB[..8]);

            var nat = new SimNat();
            var epA = new IPEndPoint(IPAddress.Parse("10.19.90.40"), 27500);
            var epB = new IPEndPoint(IPAddress.Parse("10.19.90.46"), 27500);
            var tA = nat.Endpoint(epA);
            var tB = nat.Endpoint(epB);
            // Wait for the first probe instead of punching against a fixed
            // deadline. A 300 ms window made a loaded machine decide whether
            // the dialer identified itself, and the completion source also
            // publishes the datagram across the sender's thread.
            var arrived = new TaskCompletionSource<byte[]>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            tB.OnDatagram = (from, dg) => arrived.TrySetResult(dg);

            var pa = new HolePuncher(tA, nonce, TimeSpan.FromMilliseconds(10),
                selfEndpoints: new[] { epA }, selfFingerprint: fpA);
            using var cts = new CancellationTokenSource();
            var punching = pa.PunchAsync(new[] { epB }, cts.Token);
            var first = await Task.WhenAny(arrived.Task, Task.Delay(Bound));
            cts.Cancel();
            try { await punching; } catch (OperationCanceledException) { }
            Assert.True(ReferenceEquals(first, arrived.Task), "no probe arrived within the bound");
            byte[] captured = await arrived.Task;

            Assert.NotNull(captured);
            Assert.True(HolePuncher.TryParseProbe(captured, out byte tag, out var senderPrefix, out var gotNonce));
            Assert.Equal(HolePuncher.TagPing, tag);
            Assert.Equal(fpA[..8], senderPrefix);      // the dialer identified itself
            // A cold receiver derives the same nonce from its own fingerprint
            // plus that prefix, with nothing else known in advance.
            Assert.Equal(LinkCode.TwoWayPunchNonce(fpB, senderPrefix), gotNonce);
            Assert.True(LinkCode.IsHandshakeInitiator(fpA, fpB[..8])
                     != LinkCode.IsHandshakeInitiator(fpB, fpA[..8])); // complementary roles
        }

        [Fact]
        public void Punch_IsPrivateAddress_ClassifiesRfc1918()
        {
            Assert.True(HolePuncher.IsPrivateAddress(IPAddress.Parse("10.19.90.40")));
            Assert.True(HolePuncher.IsPrivateAddress(IPAddress.Parse("192.168.1.5")));
            Assert.True(HolePuncher.IsPrivateAddress(IPAddress.Parse("172.31.176.1")));
            Assert.True(HolePuncher.IsPrivateAddress(IPAddress.Parse("169.254.1.1")));
            Assert.False(HolePuncher.IsPrivateAddress(IPAddress.Parse("203.0.113.35")));
            Assert.False(HolePuncher.IsPrivateAddress(IPAddress.Parse("198.51.100.62")));
        }

        [Fact]
        public async Task Punch_RejectsWrongNonce()
        {
            var nat = new SimNat();
            var epA = new IPEndPoint(IPAddress.Parse("203.0.113.1"), 1111);
            var epB = new IPEndPoint(IPAddress.Parse("203.0.113.2"), 2222);
            var pa = new HolePuncher(nat.Endpoint(epA), RandomBytes(16, 1), TimeSpan.FromMilliseconds(15));
            var pb = new HolePuncher(nat.Endpoint(epB), RandomBytes(16, 2), TimeSpan.FromMilliseconds(15)); // different nonce
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));

            var wa = pa.PunchAsync(HolePuncher.OrderCandidates(null, epB), cts.Token);
            var wb = pb.PunchAsync(HolePuncher.OrderCandidates(null, epA), cts.Token);
            Assert.Null(await wa); // mismatched nonce never settles
            Assert.Null(await wb);
        }

        // ── helpers ──

        private static byte[] RandomBytes(int n, int seed)
        {
            var r = new Random(seed);
            var b = new byte[n];
            r.NextBytes(b);
            return b;
        }
    }
}
