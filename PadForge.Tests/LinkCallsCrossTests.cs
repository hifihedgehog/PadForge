using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemoteLink.Dht;
using CallEnd = PadForge.Engine.RemoteLink.LinkServer.CallEnd;
using CallingPc = PadForge.Tests.LinkServerTests.CallingPc;
using Line = PadForge.Tests.LinkServerTests.Line;
using LocalRelay = PadForge.Tests.RemoteLinkInternetLaneTests.LocalRelay;
using Kind = PadForge.Engine.RemoteLink.LinkServer.LinkStatusKind;

namespace PadForge.Tests
{
    /// <summary>Two PCs have one call at a time, on whichever way and whoever makes
    /// it. A call whose PC is gone makes room for the next one, and a call beside
    /// an open one asks nobody a second time.</summary>
    [Collection("RemoteLinkSockets")]
    public sealed class LinkCallsCrossTests
    {
        private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

        /// <summary>Two PCs. The one with the lower fingerprint leads a call without
        /// a relay.</summary>
        private static (PeerIdentity Lower, PeerIdentity Higher) Identities()
        {
            var a = PeerIdentity.Generate();
            var b = PeerIdentity.Generate();
            return a.Fingerprint.AsSpan().SequenceCompareTo(b.Fingerprint) < 0 ? (a, b) : (b, a);
        }

        private static CodeRendezvous.RelayRendezvous CodeOf(CallingPc pc) => CodeRendezvous.DeriveRelay(
            LinkCode.EncodeSelfContained(null, pc.Address, pc.Fingerprint, DateTimeOffset.UtcNow.AddHours(1)));
        private static Task Listens(LocalRelay relay, CallingPc host, CodeRendezvous.RelayRendezvous code, CancellationToken stop)
            => RemoteLinkInternetLaneTests.Listens(relay, host.Server, code, stop);
        private static Task<byte[]> Reaches(LocalRelay relay, CallingPc caller, CodeRendezvous.RelayRendezvous code, bool leads)
            => RemoteLinkInternetLaneTests.Reaches(relay, caller.Server, code, leads);

        private static Task<CallEnd> CallOverTheRelay(CallingPc caller, CallingPc host, CodeRendezvous.RelayRendezvous code)
            => caller.Server.CallByCodeRelayAsync(code, Array.Empty<RemotePeerDeviceInfo>(), Limit, sharedNonce: caller.NonceWith(host));
        private static async Task<bool> Links(Task<CallEnd> call) => await call == CallEnd.Linked;

        private static int Failures(CallingPc pc) => pc.Said.Count(status => status.Kind == Kind.ConnectFailed);
        /// <summary>No call of this PC runs any more, made or answered without a
        /// relay.</summary>
        private static Task<bool> Quiet(CallingPc pc) => LinkServerTests.WaitUntil(
            () => ((ICollection)typeof(LinkServer).GetField("_calls", Inside).GetValue(pc.Server)).Count == 0, 10_000);

        /// <summary>A program ends without a word while both users have the question.
        /// It starts again, calls and is heard at once, over the relay too, whoever
        /// led the old call, whoever leads the new one, and whoever had called. The
        /// question of the old call closes.</summary>
        [Theory]
        [InlineData(false, false, true)]
        [InlineData(false, true, true)]
        [InlineData(true, false, true)]
        [InlineData(true, true, true)]
        [InlineData(false, true, false)]
        public async Task AProgramThatEndedWithoutAWord_IsHeardAgainOverTheRelay(bool led, bool leads, bool hadCalled)
        {
            using var relay = new LocalRelay();
            using var stop = new CancellationTokenSource();
            var (lower, higher) = Identities();
            using CallingPc here = new(lower), gone = new(higher);
            var ours = CodeOf(here);
            await Listens(relay, here, ours, stop.Token);
            byte[] line;
            if (hadCalled)
            {
                line = await Reaches(relay, gone, ours, led);
                _ = CallOverTheRelay(gone, here, ours);
            }
            else
            {
                var theirs = CodeOf(gone);
                line = theirs.PublicKey;
                await Listens(relay, gone, theirs, stop.Token);
                await Reaches(relay, here, theirs, !led);
                _ = CallOverTheRelay(here, gone, theirs);
            }
            var old = await here.Asked(1);
            await gone.Asked(1);
            relay.Cut(line);
            gone.Server.Stop();
            gone.Start();
            await Reaches(relay, gone, ours, leads);
            await LinkServerTests.BothPair(gone, here, Links(CallOverTheRelay(gone, here, ours)), 2, 2);
            await old.Closed.Task.WaitAsync(Limit);
            stop.Cancel();
        }

        /// <summary>The PC that was called has gone without a word, and the caller still
        /// has the question. PadForge starts again there, and the next press of
        /// Connect reaches it at once. A program that ends with an answered call
        /// open says nothing of it under the field.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task APcThatCameBack_IsReachedByTheNextPress(bool overTheRelay)
        {
            using var relay = new LocalRelay();
            using var stop = new CancellationTokenSource();
            var (lower, higher) = Identities();
            using CallingPc caller = new(lower), host = new(higher);
            using var line = new Line(caller, host);
            var code = CodeOf(host);
            await Listens(relay, host, code, stop.Token);
            await Reaches(relay, caller, code, leads: true);
            Task<CallEnd> Call() => overTheRelay ? CallOverTheRelay(caller, host, code) : caller.Call(host, line.Address);

            var first = Call();
            var old = await caller.Asked(1);
            await host.Asked(1);
            relay.Cut(code.PublicKey);
            var passed = new TaskCompletionSource();
            line.Loses = (_, datagram) => { if (datagram.Length == 1) passed.TrySetResult(); return true; };
            host.Server.Stop();
            // Behind all that it has sent.
            using (var last = new UdpClient(new IPEndPoint(IPAddress.Loopback, host.Address.Port))) last.Send([0], 1, line.Address);
            await passed.Task.WaitAsync(Limit);
            line.Loses = (_, _) => false;
            host.Start();
            await Listens(relay, host, code, stop.Token);

            await LinkServerTests.BothPair(caller, host, Links(Call()), 2, 2);
            Assert.Equal(CallEnd.WentSilent, await first.WaitAsync(Limit));
            await old.Closed.Task.WaitAsync(Limit);
            if (overTheRelay) Assert.Equal(0, Failures(host));
            stop.Cancel();
        }

        /// <summary>Both users press Connect. The second press finds the call of the
        /// other PC open and is that call, so nobody is asked again. The line under
        /// the field hears how it ends, and nothing before that.</summary>
        [Theory]
        [InlineData(true, true)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public async Task APressBesideTheOtherPcsCall_IsTheSameCall(bool callerLeads, bool yes)
        {
            using var relay = new LocalRelay();
            using var stop = new CancellationTokenSource();
            var (lower, higher) = Identities();
            using CallingPc caller = new(lower), host = new(higher);
            var code = CodeOf(host);
            await Listens(relay, host, code, stop.Token);
            await Reaches(relay, caller, code, callerLeads);
            var call = CallOverTheRelay(caller, host, code);
            var here = await caller.Asked(1);
            var there = await host.Asked(1);

            Assert.Equal(CallEnd.Answered, await host.Call(caller).WaitAsync(Limit));
            Assert.Equal((0, 0), (Failures(caller), Failures(host)));
            if (yes)
            {
                await LinkServerTests.BothPair(caller, host, Links(call), 1, 1);
                Assert.True(await Quiet(caller) && await Quiet(host));
                Assert.Equal((0, 0), (Failures(caller), Failures(host)));
            }
            else
            {
                here.Answer.SetResult(false);
                Assert.Equal(CallEnd.Answered, await call.WaitAsync(Limit));
                await there.Closed.Task.WaitAsync(Limit);
                Assert.True(await LinkServerTests.WaitUntil(() => Failures(host) > 0, 10_000), "the line never heard of the end");
            }
            Assert.Single(caller.Questions);
            Assert.Single(host.Questions);
            stop.Cancel();
        }

        /// <summary>A PC looks for a direct way while the other one calls it over the
        /// relay. When that call has its answer, the PC's own call has it too. It
        /// does not count as one that reached nobody, which would go on to the
        /// relay and ask both again.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task AnAnswerThatCameMeanwhile_IsTheOwnCallsToo(bool yes)
        {
            using var relay = new LocalRelay();
            using var stop = new CancellationTokenSource();
            using var nobody = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            nobody.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            using CallingPc caller = new(PeerIdentity.Generate()), host = new(PeerIdentity.Generate());
            var code = CodeOf(host);
            await Listens(relay, host, code, stop.Token);
            await Reaches(relay, caller, code, leads: true);

            var own = host.Call(caller, (IPEndPoint)nobody.LocalEndPoint, looksFor: TimeSpan.FromSeconds(3));
            var call = CallOverTheRelay(caller, host, code);
            var here = await caller.Asked(1);
            var there = await host.Asked(1);
            there.Answer.SetResult(true);
            here.Answer.SetResult(yes);
            Assert.Equal(yes ? CallEnd.Linked : CallEnd.Answered, await call.WaitAsync(Limit));
            Assert.Equal(CallEnd.Answered, await own.WaitAsync(Limit));
            Assert.Single(caller.Questions);
            Assert.Single(host.Questions);
            stop.Cancel();
        }

        /// <summary>A PC with an earlier version does not look for an open call, so its
        /// press brings a second one beside it. One of the two stays, the same on
        /// both PCs. The other one asks nobody once it has been turned away, and the
        /// line under the field ends with the link.</summary>
        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task AnEarlierVersionsSecondCall_LeavesOneLink(bool canonical, bool yes)
        {
            using var relay = new LocalRelay();
            using var stop = new CancellationTokenSource();
            var (lower, higher) = Identities();
            using CallingPc caller = new(lower), host = new(higher);
            var code = CodeOf(host);
            await Listens(relay, host, code, stop.Token);
            await Reaches(relay, caller, code, leads: canonical);
            var call = CallOverTheRelay(caller, host, code);
            await caller.Asked(1);
            await host.Asked(1);

            // A call without a relay is always canonical.
            var second = CallWithoutALook(host, caller);
            int stays = canonical ? 1 : 2;
            if (canonical)
            {
                Assert.Equal(CallEnd.Answered, await second.WaitAsync(Limit));
                await BothStand(caller);
            }
            if (yes)
            {
                await LinkServerTests.BothPair(caller, host, Links(canonical ? call : second), stays, stays);
                Assert.True(await Quiet(caller) && await Quiet(host));
                foreach (var pc in new[] { caller, host })
                {
                    Assert.Single(pc.Said, status => status.Kind == Kind.PeerConnected);
                    Assert.Equal(Kind.PeerConnected, pc.Said.Last().Kind);
                    if (canonical) Assert.Equal(0, Failures(pc));
                }
            }
            else
            {
                (await caller.Asked(stays)).Answer.SetResult(false);
                Assert.Equal(CallEnd.Answered, await call.WaitAsync(Limit));
                Assert.True(await Quiet(caller) && await Quiet(host));
            }
            Assert.Equal((stays, stays), (caller.Questions.Count, host.Questions.Count));
            stop.Cancel();
        }

        /// <summary>The called PC turns the second call away, and its word of that is
        /// lost. The caller finds it out by itself, so a no to the first call brings
        /// no second question. That no is the end that is remembered, and the
        /// caller asks nobody about a call that the other PC had made before
        /// it.</summary>
        [Fact]
        public async Task ACallThatWasTurnedAway_AsksNobody_AlsoWhenTheWordOfItIsLost()
        {
            using var relay = new LocalRelay();
            using var stop = new CancellationTokenSource();
            var (lower, higher) = Identities();
            var passed = TimeSpan.Zero;
            DateTimeOffset Now() => DateTimeOffset.UtcNow + passed;
            using CallingPc caller = new(lower) { Clock = Now }, host = new(higher) { Clock = Now };
            using var line = new Line(caller, host);
            // A side that leaves says so with a message that holds nothing.
            line.Loses = (_, datagram) => datagram.Length == UdpControlChannel.HeaderLen && datagram[0] == UdpControlChannel.TagData;
            var code = CodeOf(host);
            await Listens(relay, host, code, stop.Token);
            await Reaches(relay, caller, code, leads: true);
            var call = CallOverTheRelay(caller, host, code);
            var here = await caller.Asked(1);
            await host.Asked(1);

            Assert.Equal(CallEnd.Answered, await CallWithoutALook(host, caller, line.Address).WaitAsync(Limit));
            await BothStand(caller);
            // The other PC calls once more a minute later, and the no comes a minute
            // after that.
            passed = TimeSpan.FromMinutes(1);
            var made = Issued(host);
            passed = TimeSpan.FromMinutes(2);
            here.Answer.SetResult(false);
            Assert.Equal(CallEnd.Answered, await call.WaitAsync(Limit));
            // A call that went silent counts from the exchange of its keys, which is
            // counted back from now by the time that has really passed. So the
            // clock goes back for it.
            passed = TimeSpan.Zero;
            bool quiet = await Quiet(caller);
            Assert.Single(caller.Questions);
            Assert.True(quiet, "the call that was turned away never ended");
            passed = TimeSpan.FromMinutes(3);
            Assert.Equal(CallEnd.Answered, await caller.Call(host, issuedAt: made).WaitAsync(Limit));
            Assert.Single(caller.Questions);
            stop.Cancel();
        }

        /// <summary>Two calls of a PC have exchanged keys, so the later one stands
        /// behind the other.</summary>
        private static async Task BothStand(CallingPc pc)
        {
            object admissions = typeof(LinkServer).GetField("_admissions", Inside).GetValue(pc.Server);
            object gate = typeof(LinkAdmissionCoordinator).GetField("_gate", Inside).GetValue(admissions);
            var attempts = (HashSet<LinkAdmission>)typeof(LinkAdmissionCoordinator).GetField("_attempts", Inside).GetValue(admissions);
            Assert.True(await LinkServerTests.WaitUntil(() => { lock (gate) return attempts.Count(attempt => attempt.Peer != null) == 2; }, 10_000));
        }

        /// <summary>A call without a relay as the versions before this one make it,
        /// which look for no other call of the two PCs.</summary>
        private static Task<CallEnd> CallWithoutALook(CallingPc caller, CallingPc host, IPEndPoint at = null)
        {
            object Runs(string method, params object[] with) => typeof(LinkServer).GetMethod(method, Inside).Invoke(caller.Server, with);
            byte[] nonce = caller.NonceWith(host);
            Func<Task<CallEnd?>> dial = () => (Task<CallEnd?>)Runs("PunchConnectAsync", caller.Leads(host), new[] { at ?? host.Address }, nonce,
                Array.Empty<RemotePeerDeviceInfo>(), Limit, CancellationToken.None);
            return (Task<CallEnd>)Runs("OneCallAsync", Convert.ToHexString(nonce), null, null, dial, CancellationToken.None);
        }

        /// <summary>Two PCs and two calls between them, in every order in which the two
        /// PCs can take the calls and hear that the other one has ended one, and with
        /// every choice of who leads which. One call stays, the same on both.</summary>
        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public async Task OfTwoCallsThatCross_BothPcsKeepTheSameOne(bool firstLedByOne, bool secondLedByOne)
        {
            bool[] ledByOne = [firstLedByOne, secondLedByOne];
            var open = new Stack<int[]>([[]]);
            int orders = 0;
            while (open.TryPop(out int[] order))
            {
                // By call and PC. The first PC has the lower fingerprint.
                var pcs = new[] { new LinkAdmissionCoordinator(), new LinkAdmissionCoordinator() };
                var sides = new LinkAdmission[2, 2];
                var taken = new Task[2, 2];
                var over = new bool[2, 2];
                foreach (var (call, pc) in Sides) sides[call, pc] = pcs[pc].Capture()(CancellationToken.None);
                void End(int call, int pc) { over[call, pc] = true; sides[call, pc].Dispose(); }

                foreach (int step in order)
                {
                    var (call, pc) = Sides[step % 4];
                    if (step >= 4) End(call, pc);
                    else
                    {
                        bool leads = ledByOne[call] == (pc == 0);
                        taken[call, pc] = sides[call, pc].BindAsync("the other PC", leads, canonical: leads == (pc == 0));
                    }
                    for (bool moved = true; moved;)
                    {
                        moved = false;
                        foreach (var (c, p) in Sides)
                        {
                            if (over[c, p] || taken[c, p] is not { } bind) continue;
                            // One that waits for its turn goes on once the other call has given it up.
                            if (!bind.IsCompleted && sides[1 - c, p].InitiatorLease != null) continue;
                            var refused = await Record.ExceptionAsync(() => bind.WaitAsync(Limit));
                            Assert.False(refused is TimeoutException, $"call {c} still waits on PC {p} after {string.Join(" ", order)}");
                            if (refused == null && !sides[c, p].Token.IsCancellationRequested) continue;
                            End(c, p);
                            moved = true;
                        }
                    }
                }

                var next = new List<int>();
                for (int i = 0; i < 4; i++)
                {
                    var (call, pc) = Sides[i];
                    if (over[call, pc]) continue;
                    if (taken[call, pc] == null) next.Add(i);
                    if (over[call, 1 - pc]) next.Add(i + 4);
                }
                if (next.Count > 0)
                {
                    foreach (int step in next) open.Push([.. order, step]);
                    continue;
                }
                orders++;
                var stay = Enumerable.Range(0, 2).Where(call => !over[call, 0] && !over[call, 1]).ToArray();
                Assert.True(stay.Length == 1, $"{stay.Length} calls stay after {string.Join(" ", order)}");
                Assert.True(sides[stay[0], 0].TryPublish(() => true) && sides[stay[0], 1].TryPublish(() => true), string.Join(" ", order));
            }
            Assert.InRange(orders, 24, int.MaxValue);
        }

        private static readonly (int Call, int Pc)[] Sides = [(0, 0), (0, 1), (1, 0), (1, 1)];

        /// <summary>The time of a call that a PC makes now, as its record in the DHT
        /// has it.</summary>
        private static DateTimeOffset Issued(CallingPc pc) => DateTimeOffset.FromUnixTimeSeconds(pc.Clock().ToUnixTimeSeconds());

        private static async Task GetsANo(CallingPc caller, CallingPc host, int callersQuestion, int hostsQuestion)
        {
            var call = caller.Call(host);
            await caller.Asked(callersQuestion);
            (await host.Asked(hostsQuestion)).Answer.SetResult(false);
            Assert.Equal(CallEnd.Answered, await call.WaitAsync(Limit));
            Assert.True(await Quiet(caller) && await Quiet(host));
        }

        /// <summary>A call stays in the DHT for minutes with the time of its caller's
        /// clock, and the called PC can read it after a no. It asks nobody again,
        /// however far the two clocks are apart. The caller's next call is punched
        /// back.</summary>
        [Theory]
        [InlineData(10)]
        [InlineData(-10)]
        public async Task AfterANo_TheOldCallIsKnown_AndTheNextOneIsNew_WithClocksApart(int ahead)
        {
            var passed = TimeSpan.Zero;
            using CallingPc caller = new(PeerIdentity.Generate()) { Clock = () => DateTimeOffset.UtcNow + TimeSpan.FromSeconds(ahead) + passed };
            using CallingPc host = new(PeerIdentity.Generate()) { Clock = () => DateTimeOffset.UtcNow + passed };
            var issued = Issued(caller);
            await GetsANo(caller, host, 1, 1);
            Assert.Equal(CallEnd.Answered, await host.Call(caller, issuedAt: issued).WaitAsync(Limit));
            Assert.Equal((1, 1), (caller.Questions.Count, host.Questions.Count));

            passed = TimeSpan.FromSeconds(2);
            await LinkServerTests.BothPair(host, caller, Links(host.Call(caller, issuedAt: Issued(caller))), 2, 2);
        }

        /// <summary>A clock may be two minutes ahead, and a call from it counts for five
        /// minutes then. Its end is remembered as long, whoever calls
        /// meanwhile.</summary>
        [Fact]
        public async Task ACallsEnd_IsRemembered_ForAsLongAsTheCallCounts()
        {
            var passed = TimeSpan.Zero;
            using CallingPc caller = new(PeerIdentity.Generate()) { Clock = () => DateTimeOffset.UtcNow.AddSeconds(119) };
            using CallingPc host = new(PeerIdentity.Generate()) { Clock = () => DateTimeOffset.UtcNow + passed };
            using CallingPc third = new(PeerIdentity.Generate());
            var issued = Issued(caller);
            await GetsANo(caller, host, 1, 1);
            passed = TimeSpan.FromSeconds(280);
            await GetsANo(third, host, 1, 2);
            Assert.True(new CodeRendezvous.CallRequest { IssuedAt = issued }.IsFresh(host.Clock(), TimeSpan.FromMinutes(3)));
            Assert.Equal(CallEnd.Answered, await host.Call(caller, issuedAt: issued).WaitAsync(Limit));
            Assert.Equal((1, 2), (caller.Questions.Count, host.Questions.Count));
        }

        /// <summary>A program ended without a word, runs again and calls, and all of that
        /// is over before this PC notices. The call that is dead is not punched
        /// back, and the new one is.</summary>
        [Fact]
        public async Task ACallMadeBeforeTheOldOneWasNoticedDead_IsPunchedBack()
        {
            using CallingPc caller = new(PeerIdentity.Generate()), host = new(PeerIdentity.Generate());
            using var line = new Line(caller, host);
            var issued = Issued(caller);
            _ = caller.Call(host, line.Address);
            await caller.Asked(1);
            await host.Asked(1);
            line.Loses = (_, _) => true;
            caller.Server.Stop();
            caller.Start();
            var again = DateTimeOffset.UtcNow;
            var open = (Task<bool>)typeof(LinkServer).GetMethod("HasOpenCallAsync", Inside).Invoke(host.Server, [Convert.ToHexString(host.NonceWith(caller))]);
            Assert.False(await open.WaitAsync(Limit));
            Assert.True(await Quiet(host));
            Assert.Equal(CallEnd.Answered, await host.Call(caller, issuedAt: issued).WaitAsync(Limit));
            Assert.Single(host.Questions);
            await LinkServerTests.BothPair(host, caller, Links(host.Call(caller, issuedAt: again)), 2, 2);
        }

        /// <summary>A PC tells its clock behind what it can do, where a version that
        /// does not know of it never looks. One that tells none counts as having
        /// this PC's clock, and one that tells nonsense moves its own calls by an
        /// hour at most.</summary>
        [Fact]
        public void AClockIsTold_BehindWhatThePcCanDo()
        {
            var now = new DateTimeOffset(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
            byte[] told = LinkConnection.WithClock([1, 0, 1, 1], now);
            Assert.Equal(new byte[] { 1, 0, 1, 1 }, told[..4]);
            Assert.Equal(new byte[] { 1, 0, 0, 0 }, LinkConnection.WithClock([1, 0], now)[..4]);
            Assert.Equal(TimeSpan.FromSeconds(7), LinkConnection.AheadOf(told, now.AddSeconds(-7)));
            Assert.Equal(TimeSpan.FromSeconds(-7), LinkConnection.AheadOf(told, now.AddSeconds(7)));
            foreach (byte[] none in new byte[][] { null, [], [1, 0], [1, 0, 1, 1], told[..11] })
                Assert.Equal(TimeSpan.Zero, LinkConnection.AheadOf(none, now));
            foreach (long nonsense in new[] { long.MinValue, long.MaxValue, 0 })
            {
                BinaryPrimitives.WriteInt64LittleEndian(told.AsSpan(4), nonsense);
                Assert.Equal(TimeSpan.FromHours(1), LinkConnection.AheadOf(told, now).Duration());
            }
        }
    }
}
