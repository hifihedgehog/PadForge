using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemoteLink.Dht;
using PadForge.Services;
using PadForge.ViewModels;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>Remote Link's part over the internet, on the program's own lane:
    /// This PC's Code, the public address and the names of the DHT. The test
    /// host finds no name, which is how a PC without a network behaves. Runs
    /// beside no other test, since it puts loopback in the place of the servers'
    /// names.</summary>
    [Collection("RemoteLinkSockets")]
    public class RemoteLinkInternetLaneTests
    {
        private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly IPAddress Card = new([192, 168, 1, 20]);
        private static readonly PropertyInfo[] Code = typeof(InputService).GetNestedType("OwnCode", BindingFlags.NonPublic).GetProperties();

        private static object Field(object of, string name) => of.GetType().GetField(name, Inside).GetValue(of);
        private static void Call(InputService service, string method, params object[] with)
            => typeof(InputService).GetMethod(method, Inside).Invoke(service, with);

        /// <summary>The codes that are answered on the relay, the one on the page last.</summary>
        private static string[] Answered(InputService service) => ((object[])Field(service, "_myCodes"))
            .Where(c => !((CancellationTokenSource)Code.Single(p => p.Name == "Listener").GetValue(c)).IsCancellationRequested)
            .Select(c => (string)Code.Single(p => p.Name == "Text").GetValue(c)).ToArray();

        private static LinkCode.SelfContainedCode Read(string code)
        {
            Assert.True(LinkCode.TryParseSelfContained(code, out var parsed), code);
            return parsed;
        }

        /// <summary>Runs a test on an interface thread of its own, with a link
        /// that listens on loopback.</summary>
        private static void Run(Action<MainViewModel, InputService, LinkServer, PeerIdentity, Func<Func<bool>, bool>> body)
        {
            Exception failure = null;
            string file = Path.Combine(Path.GetTempPath(), $"PadForge-{Guid.NewGuid():N}.xml");
            var stun = StunClient.DefaultServers.ToArray();
            var dht = DhtPresenceStore.DefaultBootstrap.ToArray();
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                try
                {
                    var vm = new MainViewModel();
                    var settings = new SettingsService(vm);
                    typeof(SettingsService).GetField("_settingsFilePath", Inside).SetValue(settings, file);
                    using var service = new InputService(vm) { SettingsService = settings, OpenDht = () => new SilentDht() };
                    var self = PeerIdentity.Generate();
                    using var link = new LinkServer(self, settings.RemoteLink.Trust, _ => true);
                    Assert.True(link.Start(0, IPAddress.Loopback));
                    typeof(InputService).GetField("_linkServer", Inside).SetValue(service, link);
                    typeof(InputService).GetField("_remoteLinkIdentity", Inside).SetValue(service, self);
                    try { body(vm, service, link, self, met => Until(dispatcher, met)); }
                    finally { Call(service, "StopRemoteLink"); }
                }
                catch (Exception error) { failure = error; }
                finally { dispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            bool ended = thread.Join(TimeSpan.FromSeconds(60));
            stun.CopyTo(StunClient.DefaultServers, 0);
            dht.CopyTo(DhtPresenceStore.DefaultBootstrap, 0);
            Assert.True(ended, "The dispatcher test did not finish.");
            File.Delete(file);
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>Lets the interface work until the condition holds, ten
        /// seconds at most.</summary>
        private static bool Until(Dispatcher dispatcher, Func<bool> met)
        {
            long end = Environment.TickCount64 + 10_000;
            while (!met() && Environment.TickCount64 < end)
            {
                var frame = new DispatcherFrame();
                using var wake = new Timer(_ => frame.Continue = false, null, 20, Timeout.Infinite);
                Dispatcher.PushFrame(frame);
            }
            return met();
        }

        /// <summary>A PC can start PadForge before its network is up. With no
        /// address on any card and no name found, the lane has nothing to stand
        /// on. Once the network is there, the code gets both addresses, the
        /// warning goes and paired PCs are looked for, with nobody turning Remote
        /// Link off and on. The same holds where the card has its address and only
        /// the names are missing yet. There the keepalive is the first to hear the
        /// public address. It can take longer than a code is good, and the page has
        /// a good one all the time.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AStartBeforeTheNetwork_GetsItsInternetPart_OnceTheNetworkIsUp(bool cardUp)
        {
            using var stun = new LocalStun();
            Run((vm, service, link, self, until) =>
            {
                bool up = cardUp;
                int rounds = 0;
                var now = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
                service.CodeClock = () => now;
                service.NamesWait = TimeSpan.FromMilliseconds(50);
                service.LanAddress = port => { Interlocked.Increment(ref rounds); return Volatile.Read(ref up) ? new IPEndPoint(Card, port) : null; };
                Call(service, "StartRemoteLinkInternetLane", self);
                Assert.True(until(() => vm.Dashboard.HasRemoteLinkMyCode && Field(link, "_natKeepalive") != null));
                if (cardUp) link.StartNatKeepalive(TimeSpan.FromMilliseconds(50));
                else Assert.True(until(() => Volatile.Read(ref rounds) > 5));
                string before = "";
                foreach (int hours in new[] { 0, 25 })
                {
                    now = now.AddHours(hours);
                    service.KeepMyCodeGood(self, link);
                    Assert.True(until(() => vm.Dashboard.RemoteLinkMyCode != before));
                    before = vm.Dashboard.RemoteLinkMyCode;
                    Assert.Equal(now.AddHours(24), Read(before).Expiry);
                    Assert.Null(Read(before).PublicEndpoint);
                    Assert.Equal(cardUp, Read(before).PrivateEndpoint != null);
                    Assert.Equal(Strings.Instance.RemoteLink_NatNoPublic, vm.Dashboard.RemoteLinkNatWarning);
                    Assert.Null(Field(service, "_internetService"));
                }

                Array.Fill(StunClient.DefaultServers, ("127.0.0.1", stun.Port));
                Volatile.Write(ref up, true);
                Array.Fill(DhtPresenceStore.DefaultBootstrap, ("127.0.0.1", stun.Port));
                Assert.True(until(() => Field(service, "_remoteLinkInternetTimer") != null));
                Assert.NotNull(Field(service, "_internetService"));
                Assert.NotNull(Field(service, "_dhtStore"));
                Assert.NotNull(Field(service, "_rdvPollTimer"));
                Assert.True(until(() => vm.Dashboard.RemoteLinkMyCode != before));
                Assert.Equal(LocalStun.Seen, Read(vm.Dashboard.RemoteLinkMyCode).PublicEndpoint);
                Assert.Equal(new IPEndPoint(Card, link.Port), Read(vm.Dashboard.RemoteLinkMyCode).PrivateEndpoint);
                Assert.Equal(now.AddHours(24), Read(vm.Dashboard.RemoteLinkMyCode).Expiry);
                Assert.Equal("", vm.Dashboard.RemoteLinkNatWarning);
                Assert.NotNull(link.Nat);

                // The lane stands, so nothing asks again and the code stays.
                string after = vm.Dashboard.RemoteLinkMyCode;
                int asked = Volatile.Read(ref rounds);
                long later = Environment.TickCount64 + 400;
                until(() => Environment.TickCount64 > later);
                Assert.Equal(asked, Volatile.Read(ref rounds));
                Assert.Equal(after, vm.Dashboard.RemoteLinkMyCode);
            });
        }

        /// <summary>Remote Link turned off while it waits for the network stops
        /// the asking, and a network that comes up later starts nothing.</summary>
        [Fact]
        public void ALinkTurnedOff_WaitsForNoNetwork()
        {
            Run((vm, service, link, self, until) =>
            {
                int rounds = 0;
                service.NamesWait = TimeSpan.FromMilliseconds(50);
                service.LanAddress = _ => { Interlocked.Increment(ref rounds); return null; };
                Call(service, "StartRemoteLinkInternetLane", self);
                Assert.True(until(() => Volatile.Read(ref rounds) > 3));
                Call(service, "StopRemoteLink");
                Array.Fill(DhtPresenceStore.DefaultBootstrap, ("127.0.0.1", 9));
                long later = Environment.TickCount64 + 100;
                until(() => Environment.TickCount64 > later);
                int asked = Volatile.Read(ref rounds);
                later = Environment.TickCount64 + 400;
                until(() => Environment.TickCount64 > later);
                Assert.Equal(asked, Volatile.Read(ref rounds));
                Assert.Null(Field(service, "_internetService"));
                Assert.Empty(Answered(service));
                Assert.Equal("", vm.Dashboard.RemoteLinkMyCode);
                Assert.Equal("", vm.Dashboard.RemoteLinkNatWarning);
            });
        }

        /// <summary>The code on the page works for as long as Remote Link runs. It
        /// is renewed with six of its 24 hours left, on the timer that sends the
        /// device list every 2 s, and the one before it is answered until its own
        /// time is up, since somebody may have just copied it.</summary>
        [Fact]
        public void TheCodeOnThePage_IsRenewedInTime_AndTheOneBeforeItStaysGood()
        {
            var start = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
            var now = start;
            Run((vm, service, link, self, until) =>
            {
                service.CodeClock = () => now;
                service.LanAddress = port => new IPEndPoint(Card, port);
                Call(service, "StartRemoteLinkInternetLane", self);
                Assert.True(until(() => vm.Dashboard.HasRemoteLinkMyCode));
                string first = vm.Dashboard.RemoteLinkMyCode;

                string At(double hours)
                {
                    now = start.AddHours(hours);
                    service.KeepMyCodeGood(self, link);
                    bool shown = false;
                    Dispatcher.CurrentDispatcher.BeginInvoke(() => shown = true);
                    Assert.True(until(() => shown));
                    return vm.Dashboard.RemoteLinkMyCode;
                }
                Assert.Equal(first, At(17.9));
                Assert.Equal(new[] { first }, Answered(service));
                string second = At(18);
                Assert.NotEqual(first, second);
                Assert.Equal(start.AddHours(42), Read(second).Expiry);
                Assert.Equal(new[] { first, second }, Answered(service));
                Assert.Equal(second, At(23.9));
                Assert.Equal(new[] { first, second }, Answered(service));
                Assert.Equal(second, At(24));
                Assert.Equal(new[] { second }, Answered(service));

                // A PC that slept over the end has a new one 2 s after it wakes.
                // Its network is not back by then, and the code keeps the address.
                service.LanAddress = _ => null;
                for (double hour = 24.5; hour < 24 * 9; hour += hour > 100 ? 30 : 2)
                {
                    var code = Read(At(hour));
                    Assert.False(code.IsExpired(now), $"after {hour} hours");
                    Assert.Equal(new IPEndPoint(Card, link.Port), code.PrivateEndpoint);
                }
            });
            string source = OffLimitsSource.Read("PadForge.App/Services/InputService.cs");
            Assert.Contains("KeepMyCodeGood(identity, s);", FenceSource.Body(source, "private void StartRemoteLinkIfEnabled()"));
        }

        /// <summary>A code that was copied before its renewal reaches this PC over
        /// the relay afterward, while the new one is listened on as well. The person
        /// who calls takes longer over the digits than the call had to get through,
        /// and the host waits. The call keeps that relay open past the end of the
        /// code's time and past the next renewal. Once the call has ended, the code
        /// ends too and the new ones stay. Turned off during the call, Remote Link
        /// tells its end while everything that hears it is still there, and nothing
        /// afterward.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ACallOnTheCodeBefore_IsAnswered_AndKeepsItsRelay(bool turnedOff)
        {
            var start = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
            var now = start;
            using var relay = new LocalRelay();
            var other = PeerIdentity.Generate();
            using var caller = new LinkServer(other, new PeerTrustStore(), _ => { Thread.Sleep(2300); return true; });
            Assert.True(caller.Start(0, IPAddress.Loopback));
            Run((vm, service, link, self, until) =>
            {
                void Ends(Task task) => Assert.True(until(() => task.IsCompleted) && task.IsCompletedSuccessfully, task.Exception?.ToString());
                service.CodeClock = () => now;
                service.LanAddress = port => new IPEndPoint(Card, port);
                // What the lane will make at each of its three times.
                string[] codes = new[] { 0, 18, 36 }.Select(hour => LinkCode.EncodeSelfContained(null, new IPEndPoint(Card, link.Port),
                    self.Fingerprint, start.AddHours(hour + 24))).ToArray();
                var listening = (ConcurrentDictionary<string, IrohRelayClient>)Field(link, "_relayListen");
                foreach (var code in codes.Select(CodeRendezvous.DeriveRelay))
                {
                    var client = new IrohRelayClient(code.PrivateKey);
                    Ends(Task.Run(() => relay.Connect(client, code.Host, link)));
                    listening[Convert.ToHexString(client.PublicKey)] = client;
                }
                Call(service, "StartRemoteLinkInternetLane", self);
                Assert.True(until(() => vm.Dashboard.HasRemoteLinkMyCode));
                now = start.AddHours(18);
                service.KeepMyCodeGood(self, link);
                Assert.Equal(codes[..2], Answered(service));

                var copied = CodeRendezvous.DeriveRelay(codes[0]);
                var dial = new IrohRelayClient();
                Ends(Task.Run(() => relay.Connect(dial, copied.Host, caller)));
                typeof(LinkServer).GetField("_relayDial", Inside).SetValue(caller, dial);
                Task<bool> call = caller.ConnectByCodeRelayAsync(copied, Array.Empty<RemotePeerDeviceInfo>(), TimeSpan.FromSeconds(2));
                Ends(call);
                Assert.True(call.Result);
                Assert.True(until(() => link.IsPeerConnected(other.FingerprintHex)));
                Assert.True(link.ListenRelayInUse(copied.PublicKey));
                if (turnedOff)
                {
                    var told = new ConcurrentQueue<int>();
                    link.PeerDropped += _ => told.Enqueue(Environment.CurrentManagedThreadId);
                    Call(service, "StopRemoteLink");
                    long later = Environment.TickCount64 + 300;
                    until(() => Environment.TickCount64 > later);
                    Assert.Equal(new[] { Environment.CurrentManagedThreadId }, told.ToArray());
                    Assert.Empty(listening);
                    return;
                }

                foreach (int hour in new[] { 24, 36 })
                {
                    now = start.AddHours(hour);
                    service.KeepMyCodeGood(self, link);
                    Assert.Equal(codes[..(hour / 12)], Answered(service));
                    Assert.True(link.IsPeerConnected(other.FingerprintHex));
                }
                link.RevokePeer(other.FingerprintHex);
                Assert.True(until(() => !link.ListenRelayInUse(copied.PublicKey)));
                service.KeepMyCodeGood(self, link);
                Assert.Equal(codes[1..], Answered(service));
                Assert.True(until(() => listening.Count == 2));
                Assert.All(listening.Values, client => Assert.True(client.IsConnected));
            });
        }

        /// <summary>A code whose time is up is not called, and the line under
        /// the field says why.</summary>
        [Fact]
        public void ACodeThatRanOut_SaysSo()
        {
            Run((vm, service, link, self, until) =>
            {
                string code = LinkCode.EncodeSelfContained(new IPEndPoint(IPAddress.Loopback, 27500), null, new byte[32], DateTimeOffset.UtcNow.AddMinutes(-5));
                vm.Dashboard.RemoteLinkStatus = "";
                Call(service, "OnConnectToPeerRequested", code);
                Assert.True(until(() => vm.Dashboard.RemoteLinkStatus != ""));
                Assert.Equal(string.Format(Strings.Instance.RemoteLink_StatusConnectFailed, Strings.Instance.RemoteLink_CodeRanOut), vm.Dashboard.RemoteLinkStatus);
            });
        }

        /// <summary>A relay on loopback, which hands each datagram to the client it
        /// names. PadForge reaches a relay by a name, and the test host finds none,
        /// so a client gets its connection here, past the lookup and the
        /// sign-in.</summary>
        private sealed class LocalRelay : IDisposable
        {
            private readonly TcpListener _door = new(IPAddress.Loopback, 0);
            private readonly ConcurrentDictionary<string, (WebSocket Socket, SemaphoreSlim Gate)> _clients = new();

            internal LocalRelay() => _door.Start();

            internal async Task Connect(IrohRelayClient client, string host, LinkServer owner)
            {
                Task<TcpClient> comes = _door.AcceptTcpClientAsync();
                var socket = new ClientWebSocket();
                socket.Options.Proxy = null;
                Task connects = socket.ConnectAsync(new Uri("ws://127.0.0.1:" + ((IPEndPoint)_door.LocalEndpoint).Port + "/relay"), CancellationToken.None);
                NetworkStream stream = (await comes).GetStream();
                string head = "";
                var one = new byte[1];
                while (!head.EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    await stream.ReadExactlyAsync(one);
                    head += (char)one[0];
                }
                string key = Regex.Match(head, @"Sec-WebSocket-Key: *(\S+)", RegexOptions.IgnoreCase).Groups[1].Value;
                string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"));
                await connects;
                var here = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, Timeout.InfiniteTimeSpan);
                _clients[Convert.ToHexString(client.PublicKey)] = (here, new SemaphoreSlim(1, 1));
                _ = Forward(client.PublicKey, here);

                void Set(string field, object value) => typeof(IrohRelayClient).GetField(field, Inside).SetValue(client, value);
                var life = new CancellationTokenSource();
                Set("_ws", socket);
                Set("_cts", life);
                Set("_connected", true);
                typeof(IrohRelayClient).GetProperty(nameof(client.RelayHost)).SetValue(client, host);
                client.DatagramReceived += typeof(LinkServer).GetMethod("OnRelayDatagram", Inside).CreateDelegate<Action<byte[], byte[]>>(owner);
                Set("_recvLoop", typeof(IrohRelayClient).GetMethod("RecvLoopAsync", Inside).Invoke(client, new object[] { life.Token }));
            }

            /// <summary>A datagram goes in as 4, the key it is for, one byte and the
            /// payload. It comes out as 6 with the key it is from.</summary>
            private async Task Forward(byte[] from, WebSocket socket)
            {
                var frame = new byte[70000];
                try
                {
                    while (true)
                    {
                        int length = 0;
                        WebSocketReceiveResult part;
                        do
                        {
                            part = await socket.ReceiveAsync(new ArraySegment<byte>(frame, length, frame.Length - length), CancellationToken.None);
                            length += part.Count;
                        } while (!part.EndOfMessage);
                        if (part.MessageType == WebSocketMessageType.Close) return;
                        if (frame[0] != 4 || !_clients.TryGetValue(Convert.ToHexString(frame, 1, 32), out var to)) continue;
                        frame[0] = 6;
                        from.CopyTo(frame, 1);
                        await to.Gate.WaitAsync();
                        try { await to.Socket.SendAsync(new ArraySegment<byte>(frame, 0, length), WebSocketMessageType.Binary, true, CancellationToken.None); }
                        catch (Exception gone) when (gone is WebSocketException or ObjectDisposedException or InvalidOperationException) { }
                        finally { to.Gate.Release(); }
                    }
                }
                catch (Exception gone) when (gone is WebSocketException or ObjectDisposedException or IOException) { }
            }

            public void Dispose()
            {
                _door.Stop();
                foreach (var client in _clients.Values) client.Socket.Dispose();
            }
        }

        /// <summary>A DHT that answers nothing.</summary>
        private sealed class SilentDht : IKrpcTransport
        {
            public Action<IPEndPoint, byte[]> OnDatagram { get; set; }
            public Task SendAsync(byte[] datagram, IPEndPoint node, CancellationToken ct) => Task.CompletedTask;
        }

        /// <summary>A STUN server on loopback that sees every caller at one
        /// public address.</summary>
        private sealed class LocalStun : IDisposable
        {
            internal static readonly IPEndPoint Seen = new(new IPAddress([203, 0, 113, 9]), 40000);
            private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            internal int Port => ((IPEndPoint)_socket.LocalEndPoint).Port;

            internal LocalStun()
            {
                _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                new Thread(Answer) { IsBackground = true }.Start();
            }

            private void Answer()
            {
                var asked = new byte[512];
                while (true)
                {
                    EndPoint from = new IPEndPoint(IPAddress.Loopback, 0);
                    try
                    {
                        int length = _socket.ReceiveFrom(asked, ref from);
                        if (length >= 20) _socket.SendTo(Response(asked.AsSpan(8, 12)), from);
                    }
                    catch (ObjectDisposedException) { return; }
                    catch (SocketException) when (!_socket.IsBound) { return; }
                    catch (SocketException) { }
                }
            }

            /// <summary>A binding response with one XOR-MAPPED-ADDRESS (RFC 5389).</summary>
            private static byte[] Response(ReadOnlySpan<byte> transaction)
            {
                var answer = new byte[32];
                BinaryPrimitives.WriteUInt16BigEndian(answer, 0x0101);
                BinaryPrimitives.WriteUInt16BigEndian(answer.AsSpan(2), 12);
                BinaryPrimitives.WriteUInt32BigEndian(answer.AsSpan(4), StunClient.MagicCookie);
                transaction.CopyTo(answer.AsSpan(8));
                BinaryPrimitives.WriteUInt16BigEndian(answer.AsSpan(20), 0x0020);
                BinaryPrimitives.WriteUInt16BigEndian(answer.AsSpan(22), 8);
                answer[25] = 1;
                BinaryPrimitives.WriteUInt16BigEndian(answer.AsSpan(26), (ushort)(Seen.Port ^ (int)(StunClient.MagicCookie >> 16)));
                BinaryPrimitives.WriteUInt32BigEndian(answer.AsSpan(28),
                    BinaryPrimitives.ReadUInt32BigEndian(Seen.Address.GetAddressBytes()) ^ StunClient.MagicCookie);
                return answer;
            }

            public void Dispose() => _socket.Dispose();
        }
    }
}
