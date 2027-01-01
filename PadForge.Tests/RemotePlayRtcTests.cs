using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Engine.RemotePlay.Rtc;
using static PadForge.Tests.RemotePlayMediaTests;
using HashAlgorithm = Org.BouncyCastle.Tls.HashAlgorithm;

namespace PadForge.Tests
{
    /// <summary>
    /// How Remote Play reaches a browser: the answer to its offer, its address
    /// checks, the handshake, and the protection around the media. The
    /// published test vectors of each document are here, and a whole session
    /// with a browser's side of it on loopback.
    /// </summary>
    public class RemotePlayRtcTests
    {
        private static void Same(ReadOnlySpan<byte> got, string expected) => Assert.Equal(Hex(expected), got.ToArray());

        // ─────────────────────────────────────────────
        //  Address checks
        // ─────────────────────────────────────────────

        private const string StunRequest = """
            000100582112a442b7e7a701bc34d686fa87dfae802200105354554e207465737420636c69656e74002400046e0001ff80290008932ff9b151263b36
            000600096576746a3a68367659202020000800149aeaa70cbfd8cb56781ef2b5b2d3f249c1b571a280280004e57a3bcf
            """;
        private static readonly byte[] StunPassword = "VOkJxbRl1RmTxUk/WvJxBt"u8.ToArray();

        /// <summary>RFC 5769 2.1.</summary>
        [Fact]
        public void ACheck_IsReadAndVerified()
        {
            var request = Hex(StunRequest);
            Assert.True(StunMessage.Looks(request));
            Assert.True(StunMessage.Read(request, StunPassword) is { Authentic: true, User: "evtj:h6vY", Nominated: false });
            Assert.True(StunMessage.Read(request, "wrong"u8.ToArray()) is { Authentic: false });
            Assert.Equal("evtj:h6vY", StunMessage.NameOf(request));
            request[30] ^= 1;
            Assert.True(StunMessage.Read(request, StunPassword) is { Authentic: false });
        }

        /// <summary>RFC 5769 2.2 and 2.3. The published responses carry a
        /// SOFTWARE attribute that ours does not, so the mapped addresses are
        /// compared on their own.</summary>
        [Fact]
        public void TheAnswerToACheck_NamesTheAddress()
        {
            var check = StunMessage.Read(Hex(StunRequest), StunPassword);
            Same(check.Success(IPEndPoint.Parse("192.0.2.1:32853"), StunPassword).AsSpan(20, 12), "002000080001a147e112a643");
            Same(check.Success(IPEndPoint.Parse("[2001:db8:1234:5678:11:2233:4455:6677]:32853"), StunPassword).AsSpan(20, 24),
                "002000140002a1470113a9faa5d3f179bc25f4b5bed2b9d9");
        }

        /// <summary>An ICE candidate has no field for a network card's number,
        /// so a link-local address gives way to the card's IPv4
        /// address.</summary>
        [Fact]
        public void TheAddressInTheAnswer_IsOneTheBrowserCanUse()
        {
            Assert.Equal(IPAddress.Parse("192.0.2.7"), HostAddress.For(IPAddress.Parse("::ffff:192.0.2.7")));
            Assert.Equal(IPAddress.Parse("192.0.2.7"), HostAddress.For(IPAddress.Parse("192.0.2.7")));
            Assert.Equal(IPAddress.Parse("2001:db8::7"), HostAddress.For(IPAddress.Parse("2001:db8::7")));
            foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
            {
                var addresses = card.GetIPProperties().UnicastAddresses.Select(a => a.Address).ToList();
                var v4 = addresses.Find(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (v4 == null) continue;
                foreach (var local in addresses.Where(a => a.IsIPv6LinkLocal))
                    Assert.Contains(HostAddress.For(local), addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork));
            }
        }

        /// <summary>A browser whose page came from another PC is told the
        /// address that leads to it. For one of this PC's own addresses that is
        /// the address itself.</summary>
        [Fact]
        public void TheAddressTowardADevice_IsTheOneWindowsAnswersFrom()
        {
            Assert.Equal(IPAddress.Loopback, HostAddress.Toward(IPAddress.Loopback));
            Assert.Equal(IPAddress.Loopback, HostAddress.Toward(IPAddress.Parse("::ffff:127.0.0.1")));
            Assert.Null(HostAddress.Toward(IPAddress.Parse("0.0.0.0")));
            foreach (var card in NetworkInterface.GetAllNetworkInterfaces().Where(c => c.OperationalStatus == OperationalStatus.Up))
                foreach (var own in card.GetIPProperties().UnicastAddresses.Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork))
                    Assert.Equal(own, HostAddress.Toward(own));
        }

        // ─────────────────────────────────────────────
        //  Protection
        // ─────────────────────────────────────────────

        private static readonly byte[] MasterKey = Hex("E1F97A0D3E018BE0D64FA32C06DE4139"), MasterSalt = Hex("0EC675AD498AFEEBB6960B3AABE6");

        /// <summary>RFC 3711 B.3.</summary>
        [Fact]
        public void TheKeys_AreDerived()
        {
            Same(SrtpContext.Derive(MasterKey, MasterSalt, 0, 16), "C61E7A93744F39EE10734AFE3FF7A087");
            Same(SrtpContext.Derive(MasterKey, MasterSalt, 2, 14), "30CBBC08863D8C85D49DB34A9AE1");
            Same(SrtpContext.Derive(MasterKey, MasterSalt, 1, 48),
                "CEBE321F6FF7716B6FD4AB49AF256A156D38BAA48F0A0ACF3C34E2359E6CDBCEE049646C43D9327AD175578EF7227098");
        }

        /// <summary>The packets of libsrtp's own check, test/srtp_driver.c,
        /// srtp_validate.</summary>
        [Fact]
        public void Aes128CmSha1_80_ProtectsAsLibsrtpDoes()
        {
            using var context = new SrtpContext(SrtpKeys.Aes128CmSha1_80, MasterKey, MasterSalt);
            var b = new byte[64];
            Hex("800f1234decafbadcafebabeabababababababababababababababab").CopyTo(b, 0);
            int length = context.ProtectRtp(b, 28);
            Same(b.AsSpan(0, length), "800f1234decafbadcafebabe4e55dc4ce79978d88ca4d215949d2402b78d6acc99ea179b8dbb");

            var plain = Hex("81c8000bcafebabeabababababababababababababababab");
            plain.CopyTo(b, 0);
            context.ProtectRtcp(b, 24);                                             // index 0 for this source
            plain.CopyTo(b, 0);
            length = context.ProtectRtcp(b, 24);                                    // index 1, which the reference has
            Same(b.AsSpan(0, length), "81c8000bcafebabe7128035be487b9bdbef89041f977a5a880000001993e08cd54d6c1230798");
            Assert.Equal(plain, context.UnprotectRtcp(b.AsSpan(0, length)));
            Assert.Null(context.UnprotectRtcp(b.AsSpan(0, length)));                // a repeat
            b[12] ^= 1;
            Assert.Null(context.UnprotectRtcp(b.AsSpan(0, length)));
        }

        /// <summary>RFC 7714 16.1.1 and 17.1.</summary>
        [Fact]
        public void AeadAes128Gcm_ProtectsAsPublished()
        {
            byte[] key = Hex("000102030405060708090a0b0c0d0e0f"), salt = Encoding.ASCII.GetBytes("Quid pro quo");
            using var context = new SrtpContext(true, key, null, salt, key, null, salt);
            var b = new byte[96];
            Hex("8040f17b8041f8d35501a0b247616c6c696120657374206f6d6e69732064697669736120696e207061727465732074726573").CopyTo(b, 0);
            int length = context.ProtectRtp(b, 50);
            Same(b.AsSpan(0, length), "8040f17b8041f8d35501a0b2f24de3a3fb34de6cacba861c9d7e4bcabe633bd50d294e6f42a5f47a51c7d19b36de3adf8833899d7f27beb16a9152cf765ee4390cce");

            var plain = Hex("81c8000d4d6172734e5450314e545032525450200000042a0000e9304c756e61deadbeefdeadbeefdeadbeefdeadbeefdeadbeef");
            for (int i = 0; i <= 0x5d4; i++) { plain.CopyTo(b, 0); length = context.ProtectRtcp(b, plain.Length); }
            Same(b.AsSpan(0, length), "81c8000d4d61727363e94885dcdab67ca727d7662f6b7e997ff5c0f76c06f32dc676a5f1730d6fda4ce09b4686303ded0bb9275bc84aa45896cf4d2fc5abf87245d9eade800005d4");
            Assert.Equal(plain, context.UnprotectRtcp(b.AsSpan(0, length)));
            b[12] ^= 1;
            Assert.Null(context.UnprotectRtcp(b.AsSpan(0, length)));
        }

        /// <summary>RFC 3711 3.3.1: an older packet sent again gets the
        /// rollover count it had, so the same plain bytes give the same
        /// protected ones and no nonce covers two texts.</summary>
        [Theory]
        [InlineData(SrtpKeys.AeadAes128Gcm)]
        [InlineData(SrtpKeys.Aes128CmSha1_80)]
        public void APacketSentAgain_IsProtectedToTheSameBytes(int profile)
        {
            using var context = new SrtpContext(profile, MasterKey, MasterSalt[..SrtpKeys.SaltLength(profile)]);
            var first = new Dictionary<int, byte[]>();
            byte[] Protect(int k)
            {
                var b = new byte[80];
                (b[0], b[1], b[2], b[3], b[11], b[12], b[13]) = (0x80, 96, (byte)(k >> 8), (byte)k, 7, (byte)(k >> 16), (byte)k);
                return b[..context.ProtectRtp(b, 40)];
            }
            for (int k = 0x7000; k < 0x31000; k++)                                  // two rollovers
            {
                first[k] = Protect(k);
                if (k % 997 != 0 || k <= 0x7800) continue;
                for (int back = 1; back < 1500; back += 211) Assert.Equal(first[k - back], Protect(k - back));
            }
        }

        // ─────────────────────────────────────────────
        //  Offers
        // ─────────────────────────────────────────────

        /// <summary>The lines of Edge 159's offer that an answer needs, with
        /// their numbers.</summary>
        internal static string EdgeOffer(string fragment, string fingerprint) => $"""
            v=0
            o=- 8921376745141746656 2 IN IP4 127.0.0.1
            s=-
            t=0 0
            a=group:BUNDLE 0 1
            a=extmap-allow-mixed
            a=msid-semantic: WMS
            m=video 9 UDP/TLS/RTP/SAVPF 96 97 102 103 104 107 108 109 118 119
            c=IN IP4 0.0.0.0
            a=rtcp:9 IN IP4 0.0.0.0
            a=ice-ufrag:{fragment}
            a=ice-pwd:31BftwQIbZUkuEBEMV4011jk
            a=ice-options:trickle
            a=fingerprint:sha-256 {fingerprint}
            a=setup:actpass
            a=mid:0
            a=extmap:3 urn:3gpp:video-orientation
            a=extmap:4 http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01
            a=extmap:5 http://www.webrtc.org/experiments/rtp-hdrext/playout-delay
            a=extmap:9 urn:ietf:params:rtp-hdrext:sdes:mid
            a=recvonly
            a=rtcp-mux
            a=rtcp-rsize
            a=rtcp-xr:rcvr-rtt=all
            a=rtpmap:96 VP8/90000
            a=rtcp-fb:96 transport-cc
            a=rtpmap:97 rtx/90000
            a=fmtp:97 apt=96
            a=rtpmap:102 H264/90000
            a=fmtp:102 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42001f
            a=rtpmap:103 rtx/90000
            a=fmtp:103 apt=102
            a=rtpmap:104 H264/90000
            a=fmtp:104 level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=64001f
            a=rtpmap:107 rtx/90000
            a=fmtp:107 apt=104
            a=rtpmap:108 H264/90000
            a=fmtp:108 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f
            a=rtpmap:109 rtx/90000
            a=fmtp:109 apt=108
            a=rtpmap:118 H264/90000
            a=fmtp:118 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=64001f
            a=rtpmap:119 rtx/90000
            a=fmtp:119 apt=118
            m=audio 9 UDP/TLS/RTP/SAVPF 111 63
            c=IN IP4 0.0.0.0
            a=ice-ufrag:{fragment}
            a=ice-pwd:31BftwQIbZUkuEBEMV4011jk
            a=fingerprint:sha-256 {fingerprint}
            a=setup:actpass
            a=mid:1
            a=extmap:4 http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01
            a=extmap:9 urn:ietf:params:rtp-hdrext:sdes:mid
            a=recvonly
            a=rtcp-mux
            a=rtcp-xr:rcvr-rtt=all
            a=rtpmap:111 opus/48000/2
            a=fmtp:111 minptime=10;stereo=1;useinbandfec=1
            a=rtpmap:63 red/48000/2
            a=fmtp:63 111/111

            """.Replace("\r\n", "\n").Replace("\n", "\r\n");

        /// <summary>The same with HEVC behind the others, as Chrome 153 offers it
        /// where the graphics card decodes it.</summary>
        internal static string WithHevc(string offer, string parameters = "a=fmtp:49 level-id=180;profile-id=1;tier-flag=0;tx-mode=SRST\r\n")
            => offer.Replace(" 118 119\r\n", " 118 119 49 50\r\n")
                .Replace("a=fmtp:119 apt=118\r\n", "a=fmtp:119 apt=118\r\na=rtpmap:49 H265/90000\r\n" + parameters + "a=rtpmap:50 rtx/90000\r\na=fmtp:50 apt=49\r\n");

        private static SdpAnswer Answer(string offer, string host = "192.168.1.24:8080")
            => SdpAnswer.Make(SdpOffer.Parse(offer), IPEndPoint.Parse(host), new IceLiteAgent("D/dl"), "AA:BB");

        [Fact]
        public void AnOffer_GetsTheBestH264AndItsRepairs()
        {
            var answer = Answer(EdgeOffer("D/dl", "11:22"));
            Assert.Equal("6400", answer.H264Profile);
            Assert.Equal((118, 119, 111), (answer.Plan.Video, answer.Plan.Repair, answer.Plan.Audio));
            Assert.Equal(new RtpExtensions(4, 5, 9, "0"), answer.Plan.VideoExtensions);
            Assert.Equal(new RtpExtensions(4, 0, 9, "1"), answer.Plan.AudioExtensions);
            var lines = answer.Text.Split("\r\n");
            Assert.Contains("a=ice-lite", lines);
            Assert.Contains("a=group:BUNDLE 0 1", lines);
            Assert.Contains("m=video 8080 UDP/TLS/RTP/SAVPF 118 119", lines);
            Assert.Contains("m=audio 8080 UDP/TLS/RTP/SAVPF 111", lines);
            Assert.Contains("a=fmtp:118 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=64001f", lines);
            Assert.Contains("a=extmap:5 http://www.webrtc.org/experiments/rtp-hdrext/playout-delay", lines);
            Assert.Contains($"a=ssrc-group:FID {answer.Plan.VideoSsrc} {answer.Plan.RepairSsrc}", lines);
            Assert.Equal(2, lines.Count(l => l == "a=candidate:1 1 udp 2130706431 192.168.1.24 8080 typ host"));
            Assert.Equal(2, lines.Count(l => l == "a=setup:passive"));
            Assert.Equal(2, lines.Count(l => l == "a=sendonly"));
            Assert.Equal(2, lines.Count(l => l == "a=fingerprint:sha-256 AA:BB"));
        }

        /// <summary>For a browser that takes HEVC as well the answer has both, HEVC
        /// in front, in one stream with one stream of repairs. So the picture can
        /// change from one to the other without another answer.</summary>
        [Fact]
        public void AnOfferWithHevc_GetsBoth()
        {
            string offer = WithHevc(EdgeOffer("D/dl", "11:22"));
            var answer = Answer(offer);
            Assert.Equal((49, 50, 118, 119, "6400"), (answer.Plan.Hevc, answer.Plan.HevcRepair, answer.Plan.Video, answer.Plan.Repair, answer.H264Profile));
            var lines = answer.Text.Split("\r\n");
            Assert.Contains("m=video 8080 UDP/TLS/RTP/SAVPF 49 50 118 119", lines);
            foreach (string line in new[]
                     {
                         "a=rtpmap:49 H265/90000", "a=fmtp:49 level-id=180;profile-id=1;tier-flag=0;tx-mode=SRST", "a=rtpmap:50 rtx/90000", "a=fmtp:50 apt=49",
                         "a=rtpmap:118 H264/90000", "a=rtpmap:119 rtx/90000", "a=fmtp:119 apt=118", $"a=ssrc-group:FID {answer.Plan.VideoSsrc} {answer.Plan.RepairSsrc}",
                     })
                Assert.Equal(1, lines.Count(l => l == line));
            foreach (string type in new[] { "49", "118" })
                Assert.Equal(new[] { "nack", "nack pli", "ccm fir", "transport-cc" }, lines.Where(l => l.StartsWith($"a=rtcp-fb:{type} ", StringComparison.Ordinal)).Select(l => l[$"a=rtcp-fb:{type} ".Length..]));

            // Repairs for one codec alone have their stream too, whichever codec it is.
            foreach (var (without, plan, types) in new[] { ("a=fmtp:50 apt=49\r\n", (49, -1, 118, 119), "49 118 119"), ("a=fmtp:119 apt=118\r\n", (49, 50, 118, -1), "49 50 118") })
            {
                answer = Answer(offer.Replace(without, ""));
                Assert.Equal(plan, (answer.Plan.Hevc, answer.Plan.HevcRepair, answer.Plan.Video, answer.Plan.Repair));
                lines = answer.Text.Split("\r\n");
                Assert.Contains("m=video 8080 UDP/TLS/RTP/SAVPF " + types, lines);
                Assert.Contains($"a=ssrc-group:FID {answer.Plan.VideoSsrc} {answer.Plan.RepairSsrc}", lines);
            }
        }

        /// <summary>The same with 5.1 and 7.1 behind the stereo sound, as the page
        /// writes them into its own offer. A browser never offers them itself.</summary>
        internal static string WithSurround(string offer)
            => offer.Replace("SAVPF 111 63\r\n", "SAVPF 111 63 98 99\r\n").Replace("a=fmtp:63 111/111\r\n", "a=fmtp:63 111/111\r\n"
                + "a=rtpmap:98 multiopus/48000/6\r\na=fmtp:98 channel_mapping=0,1,4,5,2,3;coupled_streams=2;minptime=10;num_streams=4;useinbandfec=1\r\n"
                + "a=rtpmap:99 multiopus/48000/8\r\na=fmtp:99 channel_mapping=0,1,6,7,2,3,4,5;coupled_streams=3;minptime=10;num_streams=5;useinbandfec=1\r\n");

        /// <summary>A browser that names 5.1 and 7.1 gets both behind the stereo
        /// sound, with its own numbers, in the sound's one stream. One that does
        /// not stays with stereo.</summary>
        [Fact]
        public void AnOfferWithSurround_GetsItBesideStereo()
        {
            string offer = EdgeOffer("D/dl", "11:22");
            var answer = Answer(WithSurround(offer));
            Assert.Equal((111, 98, 99), (answer.Plan.Audio, answer.Plan.Audio51, answer.Plan.Audio71));
            var lines = answer.Text.Split("\r\n");
            Assert.Contains("m=audio 8080 UDP/TLS/RTP/SAVPF 111 98 99", lines);
            foreach (string line in new[]
                     {
                         "a=rtpmap:111 opus/48000/2", "a=fmtp:111 minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1", "a=rtcp-fb:111 transport-cc",
                         "a=rtpmap:98 multiopus/48000/6", "a=fmtp:98 channel_mapping=0,1,4,5,2,3;num_streams=4;coupled_streams=2;minptime=10;useinbandfec=1", "a=rtcp-fb:98 transport-cc",
                         "a=rtpmap:99 multiopus/48000/8", "a=fmtp:99 channel_mapping=0,1,6,7,2,3,4,5;num_streams=5;coupled_streams=3;minptime=10;useinbandfec=1", "a=rtcp-fb:99 transport-cc",
                         $"a=ssrc:{answer.Plan.AudioSsrc} cname:{MediaPlan.Name}",
                     })
                Assert.Equal(1, lines.Count(l => l == line));

            answer = Answer(offer);
            Assert.Equal((111, -1, -1), (answer.Plan.Audio, answer.Plan.Audio51, answer.Plan.Audio71));
            Assert.DoesNotContain("multiopus", answer.Text);
        }

        /// <summary>The decoder is made from the numbers in the offer, so an offer
        /// with another order of channels, or without one, gets no surround.</summary>
        [Theory]
        [InlineData("channel_mapping=0,1,4,5,2,3", "channel_mapping=0,4,1,2,3,5")]
        [InlineData("channel_mapping=0,1,4,5,2,3;", "")]
        [InlineData("coupled_streams=2", "coupled_streams=1")]
        [InlineData("num_streams=4", "num_streams=6")]
        [InlineData("multiopus/48000/6", "multiopus/48000/4")]
        [InlineData("multiopus/48000/6", "multiopus/48000")]
        public void ALayoutOfAnotherKind_IsNotTaken(string text, string other)
        {
            var answer = Answer(WithSurround(EdgeOffer("D/dl", "11:22")).Replace(text, other));
            Assert.Equal((111, -1, 99), (answer.Plan.Audio, answer.Plan.Audio51, answer.Plan.Audio71));
            Assert.Contains("m=audio 8080 UDP/TLS/RTP/SAVPF 111 99", answer.Text.Split("\r\n"));
        }

        /// <summary>A browser may take two kinds of HEVC, with 8 bits a color and
        /// with 10. The PC takes the one that stands first, and that one alone.
        /// Chrome names 8 first, and the page puts 10 in front where the browser
        /// shows HDR. Its decoder takes 8 as well, so the picture can change from
        /// one to the other without another answer.</summary>
        [Theory]
        [InlineData("49 50 51 52", 49, 50, "1")]
        [InlineData("51 52 49 50", 51, 52, "2")]
        public void OfTwoKindsOfHevc_TheFirstIsTaken(string order, int type, int repair, string profile)
        {
            string offer = WithHevc(EdgeOffer("D/dl", "11:22")).Replace(" 118 119 49 50\r\n", $" {order} 118 119\r\n")
                .Replace("a=fmtp:50 apt=49\r\n", "a=fmtp:50 apt=49\r\na=rtpmap:51 H265/90000\r\na=fmtp:51 level-id=180;profile-id=2;tier-flag=0;tx-mode=SRST\r\na=rtpmap:52 rtx/90000\r\na=fmtp:52 apt=51\r\n");
            var answer = Answer(offer);
            Assert.Equal((type, repair, 118, 119), (answer.Plan.Hevc, answer.Plan.HevcRepair, answer.Plan.Video, answer.Plan.Repair));
            var lines = answer.Text.Split("\r\n");
            Assert.Contains($"m=video 8080 UDP/TLS/RTP/SAVPF {type} {repair} 118 119", lines);
            Assert.Contains($"a=fmtp:{type} level-id=180;profile-id={profile};tier-flag=0;tx-mode=SRST", lines);
            Assert.Equal($"a=rtpmap:{type} H265/90000", Assert.Single(lines, l => l.Contains("H265", StringComparison.Ordinal)));
        }

        /// <summary>The main profile with all of a picture in one stream counts,
        /// and a browser that names none of that means it (RFC 7798 7.1). Safari
        /// names none. A decoder for 10 bits takes 8 as well, so that profile
        /// counts too.</summary>
        [Theory]
        [InlineData("", true)]
        [InlineData("a=fmtp:49 level-id=93\r\n", true)]
        [InlineData("a=fmtp:49 profile-id=1;tx-mode=srst\r\n", true)]
        [InlineData("a=fmtp:49 level-id=180;profile-id=2;tier-flag=0;tx-mode=SRST\r\n", true)]
        [InlineData("a=fmtp:49 level-id=180;profile-id=4;tier-flag=0;tx-mode=SRST\r\n", false)]
        [InlineData("a=fmtp:49 level-id=180;profile-id=1;tier-flag=0;tx-mode=MRST\r\n", false)]
        public void OnlyTheMainProfilesOfHevc_Count(string parameters, bool counts)
        {
            var answer = Answer(WithHevc(EdgeOffer("D/dl", "11:22"), parameters));
            Assert.Equal(counts ? (49, 50) : (-1, -1), (answer.Plan.Hevc, answer.Plan.HevcRepair));
            Assert.Equal((118, 119), (answer.Plan.Video, answer.Plan.Repair));
            Assert.Contains($"m=video 8080 UDP/TLS/RTP/SAVPF {(counts ? "49 50 " : "")}118 119", answer.Text.Split("\r\n"));
        }

        [Theory]
        [InlineData("profile-level-id=64001f", "profile-level-id=640c1f", "640c")]
        [InlineData("packetization-mode=1;profile-level-id=64001f", "packetization-mode=0;profile-level-id=64001f", "42e0")]
        [InlineData("profile-level-id=42e01f", "profile-level-id=4D001F", "6400")]
        public void TheProfile_IsTheBestOneInPacketizationMode1(string line, string other, string profile)
            => Assert.Equal(profile, Answer(EdgeOffer("D/dl", "11:22").Replace(line, other)).H264Profile);

        /// <summary>A browser with neither of the extensions still gets the
        /// picture, and one that takes no sound gets none.</summary>
        [Fact]
        public void APoorerOffer_IsAnsweredWithLess()
        {
            string offer = EdgeOffer("D/dl", "11:22");
            string bare = string.Join("\r\n", offer.Split("\r\n").Where(l => !l.StartsWith("a=extmap", StringComparison.Ordinal) && !l.Contains("rtx") && !l.Contains("apt=")));
            var answer = Answer(bare.Replace("m=audio 9", "m=audio 9").Replace("opus/48000/2", "G722/8000"), "[2001:db8::7]:8080");
            Assert.Equal((118, -1, -1), (answer.Plan.Video, answer.Plan.Repair, answer.Plan.Audio));
            Assert.Equal(0, answer.Plan.VideoExtensions.Length);
            var lines = answer.Text.Split("\r\n");
            Assert.Contains("a=group:BUNDLE 0", lines);
            Assert.Contains("m=audio 0 UDP/TLS/RTP/SAVPF 0", lines);
            Assert.Contains("a=inactive", lines);
            Assert.Contains("c=IN IP6 2001:db8::7", lines);
        }

        [Fact]
        public void AnOfferWithoutH264_GetsNoAnswer()
        {
            string offer = EdgeOffer("D/dl", "11:22");
            Assert.Null(Answer(offer.Replace("H264/90000", "H265/90000")));
            Assert.Null(Answer(offer.Replace("a=recvonly", "a=sendonly")));
        }

        // ─────────────────────────────────────────────
        //  Whatever the network sends
        // ─────────────────────────────────────────────

        /// <summary>An offer cut anywhere, or with lines and letters changed,
        /// gives an answer or none, and never a fault.</summary>
        [Fact]
        public void NoOffer_BreaksTheReader()
        {
            Assert.Null(SdpOffer.Parse(null));
            Assert.Null(SdpOffer.Parse(""));
            string offer = WithSurround(WithHevc(EdgeOffer("D/dl", "11:22")));
            var random = new Random(4);
            void Try(string text)
            {
                if (SdpOffer.Parse(text) is { } read)
                    SdpAnswer.Make(read, IPEndPoint.Parse("192.168.1.24:8080"), new IceLiteAgent(read.Fragment), "AA:BB");
            }
            for (int cut = 0; cut < offer.Length; cut += 7) Try(offer[..cut]);
            for (int round = 0; round < 3000; round++)
            {
                var text = new StringBuilder(offer);
                for (int i = random.Next(1, 40); i > 0; i--)
                {
                    int at = random.Next(text.Length);
                    if (random.Next(3) == 0) text.Remove(at, Math.Min(random.Next(1, 30), text.Length - at));
                    else text[at] = "\r\n:;=/ -09aZ\0\u00ff"[random.Next(14)];
                }
                Try(text.ToString());
            }
        }

        /// <summary>Datagrams with a right head and a wrong rest, and cut ones,
        /// into each reader.</summary>
        [Fact]
        public void NoDatagram_BreaksAReader()
        {
            var request = Hex(StunRequest);
            for (int cut = 0; cut <= request.Length; cut++) if (StunMessage.Looks(request.AsSpan(0, cut))) StunMessage.Read(request.AsSpan(0, cut), StunPassword);
            var random = new Random(6);
            for (int i = 0; i < 100_000; i++)
            {
                var d = request[..(4 * random.Next(5, request.Length / 4 + 1))];
                BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(2), (ushort)(d.Length - 20));
                for (int n = random.Next(1, 6); n > 0; n--) d[random.Next(d.Length)] = (byte)random.Next(256);
                if (StunMessage.Looks(d)) StunMessage.Read(d, StunPassword);
            }
            foreach (int profile in SrtpKeys.Profiles)
            {
                using var context = new SrtpContext(profile, MasterKey, MasterSalt[..SrtpKeys.SaltLength(profile)]);
                var junk = new byte[80];
                for (int i = 0; i < 20_000; i++)
                {
                    random.NextBytes(junk);
                    Assert.Null(context.UnprotectRtcp(junk.AsSpan(0, random.Next(junk.Length + 1))));
                }
            }
        }

        // ─────────────────────────────────────────────
        //  A whole session
        // ─────────────────────────────────────────────

        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

        private static RtcSocket Socket() => new(new IPEndPoint(IPAddress.Loopback, 0));

        private static T Within<T>(BlockingCollection<T> from)
        {
            Assert.True(from.TryTake(out var got, Soon), "nothing came");
            return got;
        }

        /// <summary>A browser checks the address, shakes hands, opens the
        /// picture and the sound, asks for a packet and a key frame, and says
        /// goodbye.</summary>
        [Theory]
        [InlineData(SrtpKeys.AeadAes128Gcm)]
        [InlineData(SrtpKeys.Aes128CmSha1_80)]
        public void ABrowser_GetsThePictureAndTheSound(int profile)
        {
            using var socket = Socket();
            using var browser = new Browser(profile);
            using var peer = RtcPeer.Make(socket, new DtlsIdentity(), browser.Offer);
            var ends = new BlockingCollection<RtcEnd>();
            var connected = new ManualResetEventSlim();
            var wanted = new BlockingCollection<bool>();
            peer.Connected = connected.Set;
            peer.Closed = ends.Add;
            using var sender = new MediaSender(peer, peer.Answer.Plan, new RateControl(20_000_000, 8_000_000));
            peer.RtcpArrived = packet => sender.OnRtcp(packet);
            sender.KeyFrameWanted = () => wanted.Add(true);

            browser.Take(peer.Answer.Text);
            browser.Shake();
            Assert.True(connected.Wait(Soon));
            Assert.InRange(peer.Way, 1, Soon.Ticks);
            sender.Start();
            byte[] unit = Enumerable.Range(0, 900).Select(i => (byte)(i % 250 + 2)).Prepend((byte)0x65).ToArray();
            sender.SendVideo(new byte[] { 0, 0, 0, 1 }.Concat(unit).ToArray(), MediaClock.Now);
            sender.SendAudio(new byte[] { 7, 8, 9 }, MediaClock.Now);

            var plan = peer.Answer.Plan;
            byte[] picture = browser.Packet(plan.Video), sound = browser.Packet(plan.Audio);
            Assert.Equal(unit, picture[(12 + plan.VideoExtensions.Length)..]);
            Assert.Equal(new byte[] { 7, 8, 9 }, sound[(12 + plan.AudioExtensions.Length)..]);

            var nack = Hex("81cd0003 00000001 00000000 00000000");
            BinaryPrimitives.WriteUInt32BigEndian(nack.AsSpan(8), plan.VideoSsrc);
            picture.AsSpan(2, 2).CopyTo(nack.AsSpan(12));
            browser.Say(nack);
            byte[] again = browser.Packet(plan.Repair);
            Assert.Equal(unit, again[(12 + plan.VideoExtensions.Length + 2)..]);
            browser.Say(Hex("81ce0002 00000001 01020304"));
            Assert.True(Within(wanted));

            browser.Goodbye();
            Assert.Equal(RtcEnd.Left, Within(ends));
            Assert.False(ends.TryTake(out _, 50));
        }

        /// <summary>A phone leaves the Wi-Fi in the middle of a session, and its
        /// browser goes on from another address. The picture follows it there,
        /// and what it says from there is heard.</summary>
        [Fact]
        public void ABrowserThatMoves_KeepsItsSession()
        {
            using var socket = Socket();
            using var browser = new Browser(SrtpKeys.AeadAes128Gcm);
            using var peer = RtcPeer.Make(socket, new DtlsIdentity(), browser.Offer);
            var connected = new ManualResetEventSlim();
            var wanted = new BlockingCollection<bool>();
            peer.Connected = connected.Set;
            using var sender = new MediaSender(peer, peer.Answer.Plan, new RateControl(20_000_000, 8_000_000));
            peer.RtcpArrived = packet => sender.OnRtcp(packet);
            sender.KeyFrameWanted = () => wanted.Add(true);
            browser.Take(peer.Answer.Text);
            browser.Shake();
            Assert.True(connected.Wait(Soon));
            sender.Start();

            var plan = peer.Answer.Plan;
            void Shows(byte seed)
            {
                byte[] unit = Enumerable.Range(0, 900).Select(i => (byte)(i % 250 + seed)).Prepend((byte)0x65).ToArray();
                sender.SendVideo(new byte[] { 0, 0, 0, 1 }.Concat(unit).ToArray(), MediaClock.Now);
                Assert.Equal(unit, browser.Packet(plan.Video)[(12 + plan.VideoExtensions.Length)..]);
            }
            Shows(2);
            browser.Move();
            // The answer to the second check says that the first one has been dealt with.
            Assert.True(browser.Check(nominate: true));
            Assert.True(browser.Check(nominate: true));
            Shows(3);
            browser.Say(Hex("81ce0002 00000001 01020304"));
            Assert.True(Within(wanted));
        }

        /// <summary>Stop on the PC reaches the browser at once, and nothing
        /// goes out after it.</summary>
        [Fact]
        public void Stop_ReachesTheBrowserAtOnce()
        {
            using var socket = Socket();
            using var browser = new Browser(SrtpKeys.AeadAes128Gcm);
            using var peer = RtcPeer.Make(socket, new DtlsIdentity(), browser.Offer);
            var ends = new BlockingCollection<RtcEnd>();
            var connected = new ManualResetEventSlim();
            peer.Connected = connected.Set;
            peer.Closed = ends.Add;
            browser.Take(peer.Answer.Text);
            browser.Shake();
            Assert.True(connected.Wait(Soon));
            peer.Dispose();
            Assert.Equal(RtcEnd.Stopped, Within(ends));
            Assert.True(browser.HearsGoodbye(Soon));
            var packet = new byte[200];
            packet[0] = 0x80;
            peer.SendRtp(packet, 100);
            Assert.Equal(0, packet[50]);                                           // it was not even protected
            Assert.False(browser.Check(nominate: true));
        }

        /// <summary>A record that is too short to be a protected one is nobody's.
        /// Anybody who can write from the browser's address can send one, so it
        /// is dropped, and so is one that stands behind another in its
        /// datagram.</summary>
        [Fact]
        public void AShortRecord_EndsNothing()
        {
            using var socket = Socket();
            using var browser = new Browser(SrtpKeys.AeadAes128Gcm);
            using var peer = RtcPeer.Make(socket, new DtlsIdentity(), browser.Offer);
            var ends = new BlockingCollection<RtcEnd>();
            var heard = new BlockingCollection<byte[]>();
            var connected = new ManualResetEventSlim();
            peer.Connected = connected.Set;
            peer.Closed = ends.Add;
            peer.RtcpArrived = heard.Add;
            browser.Take(peer.Answer.Text);
            browser.Shake();
            Assert.True(connected.Wait(Soon));
            static byte[] Record(int type, int length) => [(byte)type, 0xfe, 0xfd, 0, 1, 0, 0, 0, 0, 3, 0xe8, 0, (byte)length, .. new byte[length]];
            for (int type = 20; type <= 24; type++)
                foreach (int length in new[] { 0, 8, 23 }) browser.SendRaw(Record(type, length));
            browser.SendRaw([.. Record(23, 24), .. Record(23, 8)]);
            Assert.False(ends.TryTake(out var why, 200), $"it ended: {why}");
            var asks = Hex("81ce0002 00000001 01020304");
            browser.Say(asks);
            Assert.Equal(asks, Within(heard));
            browser.Goodbye();
            Assert.Equal(RtcEnd.Left, Within(ends));
        }

        /// <summary>The fingerprint in the offer came over the page's own
        /// connection. A handshake with another certificate is somebody
        /// else's.</summary>
        [Fact]
        public void AnotherCertificate_IsRefused()
        {
            using var socket = Socket();
            using var browser = new Browser(SrtpKeys.AeadAes128Gcm) { ShowsAnotherCertificate = true };
            using var peer = RtcPeer.Make(socket, new DtlsIdentity(), browser.Offer);
            var ends = new BlockingCollection<RtcEnd>();
            bool connected = false;
            peer.Connected = () => connected = true;
            peer.Closed = ends.Add;
            browser.Take(peer.Answer.Text);
            Assert.ThrowsAny<Exception>(browser.Shake);
            Assert.Equal(RtcEnd.NotSecured, Within(ends));
            Assert.False(connected);
        }

        /// <summary>A check with a wrong password or for another session gets
        /// no answer, and neither does anything from an address without a good
        /// check.</summary>
        [Fact]
        public void AStranger_GetsNoAnswer()
        {
            using var socket = Socket();
            using var browser = new Browser(SrtpKeys.AeadAes128Gcm);
            using var stranger = new Browser(SrtpKeys.AeadAes128Gcm, browser.Fragment);
            using var peer = RtcPeer.Make(socket, new DtlsIdentity(), browser.Offer);
            browser.Take(peer.Answer.Text);
            stranger.Take(peer.Answer.Text.Replace("a=ice-pwd:", "a=ice-pwd:x"));
            Assert.False(stranger.Check(nominate: true));
            stranger.Take(peer.Answer.Text.Replace("a=ice-ufrag:", "a=ice-ufrag:x"));
            Assert.False(stranger.Check(nominate: true));
            using var other = new Browser(SrtpKeys.AeadAes128Gcm);                 // the right password, and another page's name
            other.Take(peer.Answer.Text);
            Assert.False(other.Check(nominate: true));

            var random = new Random(8);
            for (int i = 0; i < 2000; i++)
            {
                var junk = new byte[random.Next(0, 1500)];
                random.NextBytes(junk);
                if (junk.Length > 0 && i % 3 == 0) junk[0] = 22;
                stranger.SendRaw(junk);
                if (i % 50 == 0) Thread.Sleep(1);                                  // the socket's buffer keeps them all
            }
            Assert.True(browser.Check(nominate: false));
        }

        /// <summary>When nothing of the browser's arrives, a firewall holds the
        /// port. When its checks arrive and no handshake, it is something
        /// else.</summary>
        [Theory]
        [InlineData(false, RtcEnd.Unreachable)]
        [InlineData(true, RtcEnd.NotSecured)]
        internal void ABrowserThatNeverConnects_IsGivenUp(bool checks, RtcEnd why)
        {
            using var socket = Socket();
            using var browser = new Browser(SrtpKeys.AeadAes128Gcm);
            using var peer = RtcPeer.Make(socket, new DtlsIdentity(), browser.Offer, startMillis: 700);
            var ends = new BlockingCollection<RtcEnd>();
            peer.Closed = ends.Add;
            browser.Take(peer.Answer.Text);
            if (checks) Assert.True(browser.Check(nominate: true));
            Assert.Equal(why, Within(ends));
        }

        /// <summary>The time from the end of the PC's flight to the browser's
        /// answer tells how far the browser is. A browser that hears nothing
        /// sends its message again, Firefox after 50 ms, and over a far way that
        /// one is there long before the answer. Neither side's repeats count, and
        /// neither does the time in which the PC makes its key.</summary>
        [Fact]
        public void TheHandshake_TellsHowFarTheBrowserIs()
        {
            // A handshake message with its number (RFC 6347 4.2.2), and a record of another type or one that is protected.
            static byte[] Message(int number) => [22, 0xfe, 0xfd, .. new byte[8], 0, 12, 1, 0, 0, 0, (byte)(number >> 8), (byte)number, .. new byte[6]];
            static byte[] Record(int type, int epoch, int length) => [(byte)type, 0xfe, 0xfd, 0, (byte)epoch, .. new byte[6], 0, (byte)length, .. new byte[length]];
            byte[] hello = Message(0), keys = Record(20, 0, 1), finished = Record(22, 1, 40), goodbye = Record(21, 1, 26);
            long now = MediaClock.Second;
            var pipe = new DtlsPipe(_ => { }) { Clock = () => now };
            void After(int milliseconds) => now += milliseconds * MediaClock.Millisecond;

            pipe.Arrived(hello);
            for (int number = 0; number < 5; number++, After(15)) pipe.Send(Message(number));
            After(35);
            pipe.Arrived(hello);
            Assert.Equal(0, pipe.Way);                                              // 50 ms, and the browser has heard nothing yet
            for (int number = 0; number < 5; number++) pipe.Send(Message(number));
            After(100);
            pipe.Arrived(hello);
            pipe.Arrived(Record(21, 0, 2));
            Assert.Equal(0, pipe.Way);
            After(150);
            pipe.Arrived([.. Message(1), .. Message(2)]);
            Assert.Equal(300 * MediaClock.Millisecond, pipe.Way);
            pipe.Arrived([.. Message(3), .. keys, .. finished]);

            pipe.Send(keys);
            pipe.Send(finished);
            After(7);
            pipe.Arrived([.. Message(1), .. Message(2)]);                           // it has not heard the end yet
            pipe.Arrived([.. Message(3), .. keys, .. finished]);
            pipe.Send(keys);
            pipe.Send(finished);
            pipe.Arrived(goodbye);
            Assert.Equal(300 * MediaClock.Millisecond, pipe.Way);
        }

        /// <summary>A browser's side of a session: checks, handshake, and
        /// packets both ways.</summary>
        internal sealed class Browser : IDisposable
        {
            private volatile Socket _socket = Bound();
            private readonly DtlsIdentity _identity = new();
            private readonly int _profile;
            private readonly DtlsPipe _pipe;
            private readonly BlockingCollection<byte[]> _checks = new();
            private readonly ConcurrentDictionary<int, BlockingCollection<byte[]>> _media = new();          // by payload type
            private readonly CancellationTokenSource _closed = new();
            private IPEndPoint _host;
            private string _hostFragment, _hostPassword, _hostFingerprint;
            private Client _client;
            private DtlsTransport _transport;
            private SrtpContext _in, _out;

            internal bool ShowsAnotherCertificate { get; init; }
            internal string Fragment { get; }
            internal string Offer => EdgeOffer(Fragment, _identity.Fingerprint);

            internal Browser(int profile, string fragment = null)
            {
                _profile = profile;
                Fragment = fragment ?? RandomNumberGenerator.GetString("abcdef", 4);
                _pipe = new DtlsPipe(d => _socket.SendTo(d, _host));
                new Thread(Receive) { IsBackground = true, Name = "test browser" }.Start();
            }

            private static Socket Bound()
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                return socket;
            }

            /// <summary>Goes on from another address and hears nothing at the
            /// old one. The PC learns of it with the next check.</summary>
            internal void Move()
            {
                var old = _socket;
                _socket = Bound();
                new Thread(Receive) { IsBackground = true, Name = "test browser" }.Start();
                old.Dispose();
            }

            internal void Take(string answer)
            {
                string Value(string name) => answer.Split("\r\n").First(l => l.StartsWith(name, StringComparison.Ordinal))[name.Length..];
                _hostFragment = Value("a=ice-ufrag:");
                _hostPassword = Value("a=ice-pwd:");
                _hostFingerprint = Value("a=fingerprint:sha-256 ");
                var candidate = Value("a=candidate:").Split(' ');
                _host = new IPEndPoint(IPAddress.Parse(candidate[4]), int.Parse(candidate[5]));
            }

            /// <summary>One check. True when the PC answered it (RFC 8445
            /// 7.2.2).</summary>
            internal bool Check(bool nominate)
            {
                var password = Encoding.ASCII.GetBytes(_hostPassword);
                var b = new List<byte>(Hex("0001 0000 2112a442"));
                b.AddRange(RandomNumberGenerator.GetBytes(12));
                void Attribute(ushort type, params byte[] value)
                {
                    b.AddRange([(byte)(type >> 8), (byte)type, (byte)(value.Length >> 8), (byte)value.Length, .. value, .. new byte[-value.Length & 3]]);
                }
                Attribute(0x0006, Encoding.ASCII.GetBytes(_hostFragment + ":" + Fragment));
                Attribute(0x0024, 0x6e, 0, 1, 0xff);
                Attribute(0x802a, 1, 2, 3, 4, 5, 6, 7, 8);
                if (nominate) Attribute(0x0025);
                var covered = b.ToArray();
                BinaryPrimitives.WriteUInt16BigEndian(covered.AsSpan(2), (ushort)(b.Count + 24 - 20));
                Attribute(0x0008, HMACSHA1.HashData(password, covered));
                var request = b.ToArray();
                BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), (ushort)(request.Length - 20));
                _socket.SendTo(request, _host);
                if (!_checks.TryTake(out var response, 400)) return false;
                Assert.Equal(request[4..20], response[4..20]);
                Assert.Equal(0x0101, BinaryPrimitives.ReadUInt16BigEndian(response));
                return true;
            }

            internal void Shake()
            {
                Assert.True(Check(nominate: false));
                _client = new Client(this);
                _transport = new DtlsClientProtocol().Connect(_client, _pipe);
                var keys = _client.Keys;
                Assert.Equal(_profile, keys.Profile);
                _in = new SrtpContext(keys.Profile, keys.ServerKey, keys.ServerSalt);
                _out = new SrtpContext(keys.Profile, keys.ClientKey, keys.ClientSalt);
                Assert.True(Check(nominate: true));
            }

            /// <summary>The next packet of a payload type, opened. Both ciphers
            /// add a key stream, so protecting the packet once more takes the
            /// protection off.</summary>
            internal byte[] Packet(int payloadType)
            {
                var packet = Within(Media(payloadType));
                int length = packet.Length - (_profile == SrtpKeys.AeadAes128Gcm ? 16 : 10);
                var room = new byte[packet.Length + IRtpPath.Tail];
                packet.CopyTo(room, 0);
                _in.ProtectRtp(room, length);
                return room[..length];
            }

            private BlockingCollection<byte[]> Media(int payloadType) => _media.GetOrAdd(payloadType, _ => new());

            internal void Say(byte[] rtcp)
            {
                var b = new byte[rtcp.Length + IRtpPath.Tail];
                rtcp.CopyTo(b, 0);
                SendRaw(b[.._out.ProtectRtcp(b, rtcp.Length)]);
            }

            internal void SendRaw(byte[] datagram) => _socket.SendTo(datagram, _host);
            internal void Goodbye() => _transport.Close();

            internal bool HearsGoodbye(TimeSpan within)
            {
                var until = DateTime.UtcNow + within;
                while (_client.Alert < 0 && DateTime.UtcNow < until)
                    try { _transport.Receive(new byte[2048], 0, 2048, 200); }
                    catch (Exception e) when (e is TlsException or System.IO.IOException) { }
                return _client.Alert == AlertDescription.close_notify;
            }

            private void Receive()
            {
                var b = new byte[2048];
                var socket = _socket;
                EndPoint from = new IPEndPoint(IPAddress.Loopback, 0);
                while (!_closed.IsCancellationRequested)
                    try
                    {
                        int n = socket.ReceiveFrom(b, ref from);
                        if (n == 0) continue;
                        if (b[0] < 4) _checks.Add(b[..n]);
                        else if (b[0] is >= 20 and <= 63) _pipe.Arrived(b.AsSpan(0, n));
                        else Media(b[1] & 127).Add(b[..n]);
                    }
                    catch (SocketException) { }
                    catch (ObjectDisposedException) { return; }
            }

            public void Dispose()
            {
                _closed.Cancel();
                _pipe.Close();
                _socket.Dispose();
                _in?.Dispose();
                _out?.Dispose();
            }

            private sealed class Client(Browser browser) : DefaultTlsClient(new BcTlsCrypto()), TlsAuthentication
            {
                internal SrtpKeys Keys;
                internal int Alert = -1;
                private int _profile;

                protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();

                public override IDictionary<int, byte[]> GetClientExtensions()
                {
                    var extensions = TlsExtensionsUtilities.EnsureExtensionsInitialised(base.GetClientExtensions());
                    TlsSrtpUtilities.AddUseSrtpExtension(extensions, new UseSrtpData([browser._profile], []));
                    return extensions;
                }

                public override void ProcessServerExtensions(IDictionary<int, byte[]> serverExtensions)
                {
                    base.ProcessServerExtensions(serverExtensions);
                    _profile = TlsSrtpUtilities.GetUseSrtpExtension(serverExtensions).ProtectionProfiles[0];
                }

                public override TlsAuthentication GetAuthentication() => this;

                public override void NotifyAlertReceived(short alertLevel, short alertDescription) => Alert = alertDescription;

                public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
                    => Assert.Equal(browser._hostFingerprint, DtlsIdentity.FingerprintOf(serverCertificate.Certificate.GetCertificateAt(0).GetEncoded()));

                public TlsCredentials GetClientCredentials(CertificateRequest certificateRequest)
                {
                    var identity = browser.ShowsAnotherCertificate ? new DtlsIdentity() : browser._identity;
                    var crypto = (BcTlsCrypto)Crypto;
                    var chain = new Certificate([crypto.CreateCertificate(identity.Certificate)]);
                    return new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context), crypto, identity.Key, chain,
                        new SignatureAndHashAlgorithm(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa));
                }

                public override void NotifyHandshakeComplete()
                {
                    base.NotifyHandshakeComplete();
                    Keys = SrtpKeys.Export(m_context, _profile);
                }
            }
        }
    }
}
