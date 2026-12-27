using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;

namespace PadForge.Tests
{
    /// <summary>What is left of a call when somebody says no, closes the
    /// question, goes away or calls twice. The next call of the same two PCs has
    /// to ask both and to pair them.</summary>
    public partial class LinkServerTests
    {
        /// <summary>One PC of such a call, with the questions it has put to its
        /// user and what the line under the field was told.</summary>
        internal sealed class CallingPc : IDisposable
        {
            internal sealed class Question
            {
                internal string Digits;
                internal readonly TaskCompletionSource<bool> Answer = new();
                internal readonly TaskCompletionSource Closed = new();
            }

            private readonly PeerIdentity _identity;
            private int _port;
            internal readonly PeerTrustStore Trust = new();
            internal readonly ConcurrentQueue<Question> Questions = new();
            internal readonly ConcurrentQueue<LinkServer.LinkStatus> Said = new();
            internal Func<DateTimeOffset> Clock = () => DateTimeOffset.UtcNow;
            internal LinkServer Server;

            internal CallingPc(PeerIdentity identity) { _identity = identity; Start(); }
            internal byte[] Fingerprint => _identity.Fingerprint;
            internal IPEndPoint Address => new(IPAddress.Loopback, _port);

            internal void Start()
            {
                Server = new LinkServer(_identity, Trust, Ask) { Clock = () => Clock() };
                Server.StatusChanged += Said.Enqueue;
                if (_port == 0) _port = StartOnFreePort(Server);
                else Assert.True(Server.Start(_port, IPAddress.Loopback), "the PC did not come back on its port");
            }

            private PairingApproval Ask(PendingPairing asked)
            {
                var question = new Question { Digits = asked.Sas };
                Questions.Enqueue(question);
                try
                {
                    // Closed from outside, a question is a no.
                    question.Answer.Task.Wait(asked.Over);
                    return question.Answer.Task.Result;
                }
                catch (OperationCanceledException) { return false; }
                finally { question.Closed.TrySetResult(); }
            }

            internal async Task<Question> Asked(int number)
            {
                Assert.True(await WaitUntil(() => Questions.Count >= number, 10_000), $"question {number} never came");
                return Questions.ElementAt(number - 1);
            }

            internal byte[] NonceWith(CallingPc other) => LinkCode.TwoWayPunchNonce(Fingerprint, other.Fingerprint);
            internal bool Leads(CallingPc other) => LinkCode.IsHandshakeInitiator(Fingerprint, other.Fingerprint);

            internal async Task<bool> Punch(CallingPc other, IPEndPoint at = null) => await Call(other, at) == LinkServer.CallEnd.Linked;

            internal Task<LinkServer.CallEnd> Call(CallingPc other, IPEndPoint at = null, TimeSpan? looksFor = null, DateTimeOffset? issuedAt = null)
                => Server.CallByPunchAsync(new[] { at ?? other.Address }, NonceWith(other), Leads(other),
                    Array.Empty<RemotePeerDeviceInfo>(), looksFor ?? TimeSpan.FromSeconds(10), issuedAt);

            internal Task<bool> Dial(CallingPc other)
                => Server.ConnectAsync("127.0.0.1", other._port, Array.Empty<RemotePeerDeviceInfo>());

            public void Dispose()
            {
                foreach (var question in Questions) question.Answer.TrySetResult(false);
                Server.Dispose();
            }
        }

        /// <summary>The line between two PCs, which loses what a test names.
        /// Each PC sees the other at the line's own address.</summary>
        internal sealed class Line : IDisposable
        {
            private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            private readonly CallingPc _one, _other;
            /// <summary>Whether a datagram is lost. True for one that the first
            /// PC has sent.</summary>
            internal volatile Func<bool, byte[], bool> Loses = (_, _) => false;
            internal IPEndPoint Address => (IPEndPoint)_socket.LocalEndPoint;

            internal Line(CallingPc one, CallingPc other)
            {
                (_one, _other) = (one, other);
                _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                new Thread(Carry) { IsBackground = true }.Start();
            }

            private void Carry()
            {
                var held = new byte[65536];
                while (true)
                {
                    EndPoint from = new IPEndPoint(IPAddress.Loopback, 0);
                    try
                    {
                        int length = _socket.ReceiveFrom(held, ref from);
                        bool fromOne = ((IPEndPoint)from).Port == _one.Address.Port;
                        byte[] datagram = held.AsSpan(0, length).ToArray();
                        if (!Loses(fromOne, datagram)) _socket.SendTo(datagram, fromOne ? _other.Address : _one.Address);
                    }
                    catch (ObjectDisposedException) { return; }
                    catch (SocketException) when (!_socket.IsBound) { return; }
                    catch (SocketException) { }     // a PC that is off
                }
            }

            public void Dispose() => _socket.Dispose();
        }

        private static async Task<bool> Ended(Task<bool> call)
        {
            Assert.True(await Task.WhenAny(call, Task.Delay(10_000)) == call, "the call never ended");
            return await call;
        }

        /// <summary>Both are asked with the same digits, both say yes, and both
        /// have the link and the pairing.</summary>
        internal static async Task BothPair(CallingPc caller, CallingPc host, Task<bool> call, int callerQuestion, int hostQuestion)
        {
            var here = await caller.Asked(callerQuestion);
            var there = await host.Asked(hostQuestion);
            Assert.Equal(here.Digits, there.Digits);
            here.Answer.SetResult(true);
            there.Answer.SetResult(true);
            Assert.True(await Ended(call), "the next call brought no link");
            Assert.True(await WaitUntil(() => caller.Server.HasConnections && host.Server.HasConnections, 5_000), "one PC has no link");
            Assert.Single(caller.Trust.Peers);
            Assert.Single(host.Trust.Peers);
        }

        /// <summary>The other PC's question closes with the call, nobody keeps the
        /// pairing, and the next call pairs both. The one who answers first says
        /// no, says yes before the other's no, or ends PadForge with the question
        /// open or after a yes.</summary>
        [Theory]
        [InlineData("no", true, true)]
        [InlineData("no", false, true)]
        [InlineData("yes, then the other's no", true, true)]
        [InlineData("yes, then the other's no", false, true)]
        [InlineData("leaves", true, true)]
        [InlineData("leaves", false, true)]
        [InlineData("yes and leaves", true, true)]
        [InlineData("yes and leaves", false, true)]
        [InlineData("no", true, false)]
        [InlineData("no", false, false)]
        [InlineData("leaves", true, false)]
        [InlineData("yes and leaves", false, false)]
        public async Task ACallThatCameToNothing_ClosesBothQuestions_AndTheNextOnePairs(string first, bool callerIsFirst, bool punched)
        {
            using var caller = new CallingPc(PeerIdentity.Generate());
            using var host = new CallingPc(PeerIdentity.Generate());
            Task<bool> Call() => punched ? caller.Punch(host) : caller.Dial(host);
            var call = Call();
            var atCaller = await caller.Asked(1);
            var atHost = await host.Asked(1);
            var (one, other) = callerIsFirst ? (atCaller, atHost) : (atHost, atCaller);
            var leaver = callerIsFirst ? caller : host;

            if (first.StartsWith("yes")) one.Answer.SetResult(true);
            if (first.EndsWith("leaves"))
            {
                if (first.StartsWith("yes")) await Task.Delay(200);     // its list is on its way
                leaver.Server.Stop();
            }
            else if (first == "no") one.Answer.SetResult(false);
            else other.Answer.SetResult(false);

            Assert.False(await Ended(call));
            Assert.True(await Task.WhenAny(other.Closed.Task, Task.Delay(5_000)) == other.Closed.Task, "the other question stayed open");
            Assert.Empty(caller.Trust.Peers);
            Assert.Empty(host.Trust.Peers);

            if (first.EndsWith("leaves")) leaver.Start();
            await BothPair(caller, host, Call(), 2, 2);
        }

        /// <summary>A PC that dies without a word calls again. The one that still
        /// asks its user about the first call takes the new one at once.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task APcThatDiedAndCallsAgain_IsHeard(bool callerDies)
        {
            using var caller = new CallingPc(PeerIdentity.Generate());
            using var host = new CallingPc(PeerIdentity.Generate());
            using var line = new Line(caller, host);
            var call = caller.Punch(host, line.Address);
            await caller.Asked(1);
            await host.Asked(1);
            var (dead, left) = callerDies ? (caller, host) : (host, caller);
            line.Loses = (_, _) => true;
            dead.Server.Stop();
            await Task.Delay(1_200);
            line.Loses = (_, _) => false;
            dead.Start();
            await BothPair(dead, left, dead.Punch(left, line.Address), 2, 2);
            Assert.True(left.Questions.First().Closed.Task.IsCompleted, "the dead call's question stayed open");
            await Ended(call);
        }

        /// <summary>The PC that is done confirms the other's last message, and
        /// that confirmation is lost. The other sends the message again, and gets
        /// its confirmation, so both keep the pairing and the link.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ALostLastConfirmation_LeavesBothPaired(bool callerIsDone)
        {
            using var caller = new CallingPc(PeerIdentity.Generate());
            using var host = new CallingPc(PeerIdentity.Generate());
            using var line = new Line(caller, host);
            var done = callerIsDone ? caller : host;
            line.Loses = (fromCaller, datagram) => fromCaller == callerIsDone && datagram[0] == UdpControlChannel.TagAck
                && BinaryPrimitives.ReadUInt32BigEndian(datagram.AsSpan(5)) == 2 && !done.Server.HasConnections;
            await BothPair(caller, host, caller.Punch(host, line.Address), 1, 1);
        }

        /// <summary>A second dial of the same PC while its first one still asks,
        /// as the poll of the DHT makes it or a second press of Connect, is the
        /// same call. It asks nobody again and ends as the first one does.</summary>
        [Fact]
        public async Task ASecondDialDuringTheQuestion_IsTheSameCall()
        {
            using var caller = new CallingPc(PeerIdentity.Generate());
            using var host = new CallingPc(PeerIdentity.Generate());
            var call = caller.Punch(host);
            var here = await caller.Asked(1);
            var there = await host.Asked(1);
            var second = caller.Punch(host);
            var back = host.Punch(caller);
            await Task.Delay(500);
            here.Answer.SetResult(true);
            there.Answer.SetResult(true);
            Assert.True(await Ended(call), "the first dial brought no link");
            Assert.True(await Ended(second), "the second dial brought no link");
            Assert.True(await Ended(back), "the host's own dial brought no link");
            Assert.Single(caller.Questions);
            Assert.Single(host.Questions);
            Assert.True(caller.Server.IsPeerConnected(Convert.ToHexString(host.Fingerprint)));
        }

        /// <summary>The host's poll finds the caller's record while the host
        /// already answers the call. A no ends that dial too, and nobody is asked
        /// again.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ADialThatWaitedForTheAnswer_TakesTheNo(bool callerSaysNo)
        {
            using var caller = new CallingPc(PeerIdentity.Generate());
            using var host = new CallingPc(PeerIdentity.Generate());
            var call = caller.Punch(host);
            var here = await caller.Asked(1);
            var there = await host.Asked(1);
            var back = host.Punch(caller);
            (callerSaysNo ? here : there).Answer.SetResult(false);
            Assert.False(await Ended(call));
            Assert.False(await Ended(back));
            await Task.Delay(500);
            Assert.Single(caller.Questions);
            Assert.Single(host.Questions);
        }
    }
}
