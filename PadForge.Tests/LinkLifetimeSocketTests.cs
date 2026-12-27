using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine;
using PadForge.Engine.RemoteLink;

namespace PadForge.Tests
{
    public partial class LinkServerTests
    {
        private delegate void DatagramRoute(ReadOnlySpan<byte> datagram, IPEndPoint endpoint);
        private static void DeliverDatagram(LinkServer server, byte[] datagram)
            => typeof(LinkServer).GetMethod("RouteDatagram", BindingFlags.NonPublic | BindingFlags.Instance)
                .CreateDelegate<DatagramRoute>(server)(datagram, null);
        private static LinkSession DataSession(LinkServer server)
        {
            var connections = (IEnumerable)typeof(LinkServer).GetField("_connections", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(server);
            var connection = Assert.Single(connections.Cast<object>());
            return (LinkSession)connection.GetType().GetField("DataSession").GetValue(connection);
        }
        private static LinkDeviceInventory SingleInventory(long revision, string id)
            => new(revision, new[] { LinkLifetimeFixtures.Info(id) });

        /// <summary>ConnectAsync answers false for a refused socket, a failed
        /// handshake and a refused registration alike, and says which only
        /// through StatusChanged. A test that asserts on it records that
        /// stream, so a failure states its own cause. One of these failed in
        /// a full run on 2026-09-20 with nothing but "Expected: True".
        /// Subscribe before Start, so a bind failure is recorded too. Each
        /// entry carries its time, so a wait that ran out shows where the
        /// time went.</summary>
        private static ConcurrentQueue<string> TraceStatus(params (string Name, LinkServer Server)[] servers)
        {
            var trace = new ConcurrentQueue<string>();
            var clock = Stopwatch.StartNew();
            foreach (var (name, server) in servers)
                server.StatusChanged += status => trace.Enqueue(
                    $"{clock.ElapsedMilliseconds} ms {name} {System.Text.Json.JsonSerializer.Serialize(status)}");
            return trace;
        }
        private static string Why(LinkServer dialer, ConcurrentQueue<string> trace)
            => "ConnectAsync returned false. DiagLastError=" + (dialer.DiagLastError ?? "(null)")
               + " | status: " + string.Join(" | ", trace);

        /// <summary>What each side sent, received and opened over UDP, for an
        /// exchange that went unanswered, so the failure says which direction
        /// carried nothing. An assignment query timed out once with nothing
        /// but "Expected: Denied, Actual: TimedOut".</summary>
        private static string Traffic(params (string Name, LinkServer Server)[] servers)
            => string.Join(" | ", servers.Select(s => $"{s.Name} port={s.Server.Port} sent={s.Server.DiagDatagramsSent}"
                + $" received={s.Server.DiagDatagramsReceived} opened={s.Server.DiagDatagramsOpened}"
                + $" error={s.Server.DiagLastError ?? "(null)"}"));

        [Fact]
        public async Task SparseInventoryKeepsDelayedInputAndEveryReverseChannelOnTheirOriginalSource()
        {
            using var consumer = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            using var owner = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            var devices = new ConcurrentDictionary<string, RemotePeerDevice>();
            consumer.DeviceConnected += device => devices[device.Info.PeerLocalDeviceId] = device;
            var received = new ConcurrentQueue<LinkIncomingFrame>();
            owner.FrameReceived += received.Enqueue;
            var current = SingleInventory(1, "a");
            owner.ExposeProvider = () => Volatile.Read(ref current);
            var status = TraceStatus(("consumer", consumer), ("owner", owner));
            int port = StartOnFreePort(consumer);
            StartOnFreePort(owner, port);
            Assert.True(await owner.ConnectAsync("127.0.0.1", port, current), Why(owner, status));
            Assert.True(await WaitUntil(() => devices.ContainsKey("a"), 5000));
            var original = devices["a"];
            var ownerSession = DataSession(owner);
            var consumerSession = DataSession(consumer);
            var stateA = CustomInputStateCodec.CreateNeutral();
            stateA.Buttons[0] = true;
            byte[] inputA = CustomInputStateCodec.Encode(stateA, new CustomInputStateCodec.Caps(false, false));
            DeliverDatagram(consumer, ownerSession.Seal(LinkMessageType.Input, 0, 1, inputA));
            Assert.True(original.GetCurrentState().Buttons[0]);
            // Slot 1 has not been advertised. Its input cannot update the slot-0 device.
            DeliverDatagram(consumer, ownerSession.Seal(LinkMessageType.Input, 1, 2, new byte[] { 0 }));
            Assert.True(original.GetCurrentState().Buttons[0]);
            var staleInput = ownerSession.Seal(LinkMessageType.Input, 0, 3, inputA);
            foreach (var type in new[] { LinkMessageType.Output, LinkMessageType.Audio, LinkMessageType.SourceDemand })
                DeliverDatagram(owner, consumerSession.Seal(type, 0, 1, new byte[] { 1, 2, 3, 4 }));
            Assert.Equal(3, received.Count);
            var staleReverse = received.ToArray();
            received.Clear();

            current = new LinkDeviceInventory(2, Array.Empty<RemotePeerDeviceInfo>());
            owner.PushDeviceList(current);
            Assert.True(await WaitUntil(() => !original.IsAttached, 5000));
            current = SingleInventory(3, "b");
            owner.PushDeviceList(current);
            Assert.True(await WaitUntil(() => devices.ContainsKey("b"), 5000));
            var next = devices["b"];
            Assert.Equal((byte)1, next.LinkSlot);
            DeliverDatagram(consumer, staleInput);
            Assert.False(next.GetCurrentState()?.Buttons[0] == true);
            int applied = 0;
            foreach (var frame in staleReverse) Assert.False(frame.TryCommit(0, () => applied++));
            foreach (var type in new[] { LinkMessageType.Output, LinkMessageType.Audio, LinkMessageType.SourceDemand })
            {
                DeliverDatagram(owner, consumerSession.Seal(type, 0, 2, new byte[] { 1, 2, 3, 4 }));
                DeliverDatagram(owner, consumerSession.Seal(type, 1, 3, new byte[] { 1, 2, 3, 4 }));
            }
            while (received.TryDequeue(out var frame))
            {
                if (frame.Slot == 0) Assert.False(frame.TryCommit(0, () => applied++));
                else
                {
                    Assert.Equal("b", frame.DeviceId);
                    Assert.True(frame.TryCommit(0, () => applied++));
                }
            }
            Assert.Equal(3, applied);
            var stateB = CustomInputStateCodec.CreateNeutral();
            stateB.Buttons[1] = true;
            DeliverDatagram(consumer, ownerSession.Seal(LinkMessageType.Input, 1, 4,
                CustomInputStateCodec.Encode(stateB, new CustomInputStateCodec.Caps(false, false))));
            Assert.True(next.GetCurrentState().Buttons[1]);
            Assert.False(next.GetCurrentState().Buttons[0]);
        }

        [Fact]
        public async Task ADeviceWhoseTypeChangesRegistersAgain()
        {
            // The consumer refreshed the owner's type in place, but its row
            // kept the type it registered with, so a Bliss-Box port the owner's
            // switch reopened kept the other shape's rest rule.
            using var consumer = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            using var owner = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            RemotePeerDevice device = null;
            int registrations = 0;
            consumer.DeviceConnected += d =>
            {
                Volatile.Write(ref device, d);
                Interlocked.Increment(ref registrations);
            };
            var current = SingleInventory(1, "a");
            owner.ExposeProvider = () => Volatile.Read(ref current);
            var status = TraceStatus(("consumer", consumer), ("owner", owner));
            int port = StartOnFreePort(consumer);
            StartOnFreePort(owner, port);
            Assert.True(await owner.ConnectAsync("127.0.0.1", port, current), Why(owner, status));
            Assert.True(await WaitUntil(() => Volatile.Read(ref registrations) == 1, 5000));
            // The same type again registers nothing, and a new one registers.
            current = SingleInventory(2, "a");
            owner.PushDeviceList(current);
            Assert.Equal(17, Volatile.Read(ref device).SupportedButtonIndices.Length);
            var joystick = LinkLifetimeFixtures.Info("a");
            joystick.InputDeviceType = InputDeviceType.Joystick;
            joystick.NumButtons = 24;
            joystick.SupportedButtonIndices = Enumerable.Range(0, 24).ToArray();
            current = new LinkDeviceInventory(3, new[] { joystick });
            owner.PushDeviceList(current);
            Assert.True(await WaitUntil(() => Volatile.Read(ref registrations) >= 2
                && Volatile.Read(ref device).Info.InputDeviceType == InputDeviceType.Joystick, 5000));
            Assert.Equal(2, Volatile.Read(ref registrations));
            // The registration reads the owner's new button set, not the one
            // the device was built with.
            Assert.Equal(24, Volatile.Read(ref device).SupportedButtonIndices.Length);
        }

        private static DeviceObjectItem AxisItem(int index) => new()
        {
            InputIndex = index, ObjectTypeGuid = ObjectGuid.ZAxis, Name = "Axis " + index,
            ObjectType = DeviceObjectTypeFlags.AbsoluteAxis, Offset = index * 4,
        };

        /// <summary>What a registration recorded, read inside the event:
        /// the copy's info is refreshed in place afterward.</summary>
        private sealed record AxisInventory(int Raw, bool Extras, int Count, int[] Set, int[] Objects, bool Has12, bool Has7);

        [Fact]
        public async Task ADeviceWhoseAxisSetChangesRegistersAgain()
        {
            // The consumer refreshed the owner's axis set in place, but its
            // row kept the set it registered with, and an "(Any Device)"
            // read skips a 0 on an axis the row lacks, so an axis the
            // owner's device gained lost its full deflection.
            using var consumer = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            using var owner = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            var registered = new ConcurrentQueue<AxisInventory>();
            consumer.DeviceConnected += d =>
            {
                var row = new PadForge.Engine.Data.UserDevice();
                row.LoadFromExternalDevice(d);
                registered.Enqueue(new AxisInventory(d.Info.RawAxisCount, d.Info.HasExtraGenericAxes, d.Info.NumAxes,
                    (int[])d.SupportedAxisIndices?.Clone(), d.Info.DeviceObjects?.Select(o => o.InputIndex).ToArray(),
                    row.HasAxis(12), row.HasAxis(7)));
            };
            long revision = 1;
            var last = LinkLifetimeFixtures.Info("a");
            var current = new LinkDeviceInventory(revision++, new[] { last });
            owner.ExposeProvider = () => Volatile.Read(ref current);
            var status = TraceStatus(("consumer", consumer), ("owner", owner));
            int port = StartOnFreePort(consumer);
            StartOnFreePort(owner, port);
            Assert.True(await owner.ConnectAsync("127.0.0.1", port, current), Why(owner, status));
            Assert.True(await WaitUntil(() => registered.Count == 1, 5000));

            // Each push re-sends the list as it stands, which registers
            // nothing, then the new one, which registers once. A spurious
            // registration lands first and shows the old inventory.
            async Task<AxisInventory> Push(string name, Action<RemotePeerDeviceInfo> change)
            {
                int before = registered.Count;
                current = new LinkDeviceInventory(revision++, new[] { last });
                owner.PushDeviceList(current);
                var info = LinkLifetimeFixtures.Info("a");
                change?.Invoke(info);
                current = new LinkDeviceInventory(revision++, new[] { info });
                owner.PushDeviceList(current);
                last = info;
                Assert.True(await WaitUntil(() => registered.Count >= before + 1, 5000), name);
                Assert.Equal(before + 1, registered.Count);
                // The resend reconciled cleanly. A throw in the reconcile
                // registers nothing and lands here, not in a count.
                Assert.False((consumer.DiagLastError ?? "").StartsWith("devlist-recv", StringComparison.Ordinal),
                    name + ": " + consumer.DiagLastError);
                return registered.ToArray()[^1];
            }

            Assert.Equal(12, (await Push("raw axis count", i => i.RawAxisCount = 12)).Raw);
            Assert.Equal(0, (await Push("raw axis count back", null)).Raw);
            Assert.True((await Push("extras flag", i => i.HasExtraGenericAxes = true)).Extras);
            Assert.False((await Push("extras flag back", null)).Extras);
            Assert.Equal(8, (await Push("axis count", i => i.NumAxes = 8)).Count);
            Assert.Equal(6, (await Push("axis count back", null)).Count);
            Assert.Contains(9, (await Push("axis set", i => i.SupportedAxisIndices = new[] { 0, 1, 2, 3, 4, 5, 9 })).Set);
            Assert.DoesNotContain(9, (await Push("axis set back", null)).Set);

            // The object list counts only when one replaces it, so it goes
            // last. The registration reads it: the axis it gained answers,
            // and one it never had does not.
            var objects = await Push("object list", i => i.DeviceObjects = new[] { AxisItem(0), AxisItem(9), AxisItem(12) });
            Assert.Contains(12, objects.Objects);
            Assert.True(objects.Has12);
            Assert.False(objects.Has7);
        }

        /// <summary>What a device gains while it is shared, or loses, reaches the
        /// row the other PC keeps for it. A phone's Motion is turned on after the
        /// link is up, a Joy-Con gets its other half, a pad shows its serial
        /// number late.</summary>
        [Fact]
        public async Task ADeviceThatGainsOrLosesAPartRegistersAgain()
        {
            using var consumer = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            using var owner = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            var registered = new ConcurrentQueue<PadForge.Engine.Data.UserDevice>();
            consumer.DeviceConnected += d =>
            {
                var row = new PadForge.Engine.Data.UserDevice();
                row.LoadFromExternalDevice(d);
                registered.Enqueue(row);
            };
            long revision = 1;
            var last = LinkLifetimeFixtures.Info("a");
            var current = new LinkDeviceInventory(revision++, new[] { last });
            owner.ExposeProvider = () => Volatile.Read(ref current);
            var status = TraceStatus(("consumer", consumer), ("owner", owner));
            int port = StartOnFreePort(consumer);
            StartOnFreePort(owner, port);
            Assert.True(await owner.ConnectAsync("127.0.0.1", port, current), Why(owner, status));
            Assert.True(await WaitUntil(() => registered.Count == 1, 5000));

            // As above: the list as it stands registers nothing, the new one once.
            async Task Push(string name, object with, object without, Func<PadForge.Engine.Data.UserDevice, object> read, Action<RemotePeerDeviceInfo> gain)
            {
                foreach (bool gains in new[] { true, false })
                {
                    int before = registered.Count;
                    current = new LinkDeviceInventory(revision++, new[] { last });
                    owner.PushDeviceList(current);
                    var info = LinkLifetimeFixtures.Info("a");
                    if (gains) gain(info);
                    current = new LinkDeviceInventory(revision++, new[] { info });
                    owner.PushDeviceList(current);
                    last = info;
                    Assert.True(await WaitUntil(() => registered.Count >= before + 1, 5000), name + (gains ? " gained" : " lost"));
                    Assert.Equal(before + 1, registered.Count);
                    Assert.Equal(gains ? with : without, read(registered.ToArray()[^1]));
                }
            }

            await Push("gyro", true, false, row => row.HasGyro, i => i.HasGyro = true);
            await Push("accelerometer", true, false, row => row.HasAccel, i => i.HasAccel = true);
            await Push("left accelerometer", true, false, row => row.HasAccelAux, i => i.HasAccelAux = true);
            await Push("left gyro", true, false, row => row.HasGyroAux, i => i.HasGyroAux = true);
            await Push("trigger rumble", true, false, row => row.HasRumbleTriggers, i => i.HasRumbleTriggers = true);
            await Push("touchpad", 2, 0, row => row.CapTouchpadCount, i =>
                (i.HasTouchpad, i.NumTouchpads, i.TouchpadFingerCounts) = (true, 2, new[] { 1, 2 }));
            await Push("raw buttons", 24, 17, row => row.RawButtonCount, i => i.RawButtonCount = 24);
            await Push("button set", 2, 17, row => row.CapButtonCount, i => i.SupportedButtonIndices = new[] { 0, 1 });
            await Push("hats", 2, 1, row => row.CapPovCount, i => i.NumHats = 2);
            // The names of its inputs follow the layout its owner reads it in.
            await Push("raw read", "Button 4", "Left Shoulder", row => row.DeviceObjects.Single(o => o.IsButton && o.InputIndex == 4).Name,
                i => i.GamepadLayout = false);
            await Push("capacitive sensors", 3, 0, row => row.CapSenseChannelMask, i => i.CapSenseChannelMask = 3);
        }

        /// <summary>A serial number and an SDL identifier that come late are taken
        /// too. A list without them takes neither away.</summary>
        [Fact]
        public async Task ADeviceWhoseIdentifiersComeLateRegistersAgain()
        {
            using var consumer = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            using var owner = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            var registered = new ConcurrentQueue<(string Serial, string Guid)>();
            consumer.DeviceConnected += d => registered.Enqueue((d.SerialNumber, d.SdlGuid));
            var current = new LinkDeviceInventory(1, new[] { LinkLifetimeFixtures.Info("a") });
            owner.ExposeProvider = () => Volatile.Read(ref current);
            var status = TraceStatus(("consumer", consumer), ("owner", owner));
            int port = StartOnFreePort(consumer);
            StartOnFreePort(owner, port);
            Assert.True(await owner.ConnectAsync("127.0.0.1", port, current), Why(owner, status));
            Assert.True(await WaitUntil(() => registered.Count == 1, 5000));

            const string Guid = "030000004c050000e60c000000006800";
            var info = LinkLifetimeFixtures.Info("a");
            (info.SerialNumber, info.SdlGuid) = ("A1B2", Guid);
            current = new LinkDeviceInventory(2, new[] { info });
            owner.PushDeviceList(current);
            Assert.True(await WaitUntil(() => registered.Count == 2, 5000), "the identifiers did not come");
            Assert.Equal(("A1B2", Guid), registered.ToArray()[1]);

            // The next change is the first thing that registers again.
            current = new LinkDeviceInventory(3, new[] { LinkLifetimeFixtures.Info("a") });
            owner.PushDeviceList(current);
            info = LinkLifetimeFixtures.Info("a");
            info.HasGyro = true;
            current = new LinkDeviceInventory(4, new[] { info });
            owner.PushDeviceList(current);
            Assert.True(await WaitUntil(() => registered.Count == 3, 5000));
            Assert.Equal(("A1B2", Guid), registered.ToArray()[2]);
        }

        /// <summary>What only the owner's reader knows of a device comes with every
        /// list, also after the first.</summary>
        [Fact]
        public async Task WhatOnlyTheOwnerKnowsOfADeviceComesWithALaterListToo()
        {
            using var consumer = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            using var owner = new LinkServer(PeerIdentity.Generate(), new PeerTrustStore(), _ => true);
            RemotePeerDevice received = null;
            consumer.DeviceConnected += device => Volatile.Write(ref received, device);
            var current = new LinkDeviceInventory(1, new[] { LinkLifetimeFixtures.Info("a") });
            owner.ExposeProvider = () => Volatile.Read(ref current);
            var status = TraceStatus(("consumer", consumer), ("owner", owner));
            int port = StartOnFreePort(consumer);
            StartOnFreePort(owner, port);
            Assert.True(await owner.ConnectAsync("127.0.0.1", port, current), Why(owner, status));
            Assert.True(await WaitUntil(() => Volatile.Read(ref received) != null, 5000));
            Assert.False(received.Info.SendsRelativeTotals);

            var info = LinkLifetimeFixtures.Info("a");
            (info.ReadsSidewaysWheel, info.LabelFamily, info.OwnsButtonSixteen, info.SendsRelativeTotals) = (false, 4, true, true);
            current = new LinkDeviceInventory(2, new[] { info });
            owner.PushDeviceList(current);
            Assert.True(await WaitUntil(() => received.Info.SendsRelativeTotals, 5000), "the second list brought nothing");
            Assert.Equal((false, (byte)4, true), (received.ReadsSidewaysWheel, received.Info.LabelFamily, received.Info.OwnsButtonSixteen));
        }

        [Fact]
        public async Task ExhaustionRekeysAndReplaysCurrentInventoryWithAutoReconnectDisabled()
        {
            // The consumer holds the lower fingerprint. That is the order in
            // which it refuses a second session the owner opens while the
            // first is under ten seconds old (LinkServer.Register).
            var first = PeerIdentity.Generate();
            var second = PeerIdentity.Generate();
            var consumerIdentity = first.Fingerprint.AsSpan().SequenceCompareTo(second.Fingerprint) < 0 ? first : second;
            var ownerIdentity = ReferenceEquals(consumerIdentity, first) ? second : first;
            var ownerTrust = new PeerTrustStore();
            var consumerTrust = new PeerTrustStore();
            int approvals = 0;
            using var consumer = new LinkServer(consumerIdentity, consumerTrust, _ => { Interlocked.Increment(ref approvals); return true; });
            using var owner = new LinkServer(ownerIdentity, ownerTrust, _ => { Interlocked.Increment(ref approvals); return true; });
            RemotePeerDevice received = null;
            consumer.DeviceConnected += device => Volatile.Write(ref received, device);
            var current = SingleInventory(1, "id0");
            owner.ExposeProvider = () => Volatile.Read(ref current);
            var status = TraceStatus(("consumer", consumer), ("owner", owner));
            int port = StartOnFreePort(consumer);
            StartOnFreePort(owner, port);
            Assert.True(await owner.ConnectAsync("127.0.0.1", port, current), Why(owner, status));
            Assert.True(await WaitUntil(() => received != null, 5000));
            ownerTrust.Find(consumerIdentity.PublicKey).ReconnectEnabled = false;
            consumerTrust.Find(ownerIdentity.PublicKey).ReconnectEnabled = false;
            // This socket fixture covers loopback TCP/UDP, not the public relay.
            ownerTrust.Find(consumerIdentity.PublicKey).RendezvousCapabilityBase64 = "";
            consumerTrust.Find(ownerIdentity.PublicKey).RendezvousCapabilityBase64 = "";
            // The connection is established, not a fresh collision: a list
            // runs out long after its session began. While the first session
            // was under ten seconds old the consumer refused the owner's new
            // one, three times at 4.5 seconds apart, so every run with this
            // order spent fifteen of the wait's forty-five seconds there.
            // The wait ran out once in 292 runs under a hammer on
            // 2026-10-11, and that run kept no record of where its time
            // went.
            long established = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 20;
            foreach (var server in new[] { owner, consumer })
                RekeyConnection(server).GetType().GetField("EstablishedTicks").SetValue(RekeyConnection(server), established);
            var oldRoute = received.Connection;
            var oldTargets = owner.CaptureInputTargets();
            var oldSession = DataSession(owner);
            byte[] stale = oldSession.Seal(LinkMessageType.Input, 0, 1,
                CustomInputStateCodec.Encode(CustomInputStateCodec.CreateNeutral(), new CustomInputStateCodec.Caps(false, false)));
            for (int i = 1; i <= 256; i++)
            {
                Volatile.Write(ref current, SingleInventory(i + 1, "id" + i));
                owner.PushDeviceList(current);
            }
            Assert.True(await WaitUntil(() => received?.Info.PeerLocalDeviceId == "id256"
                && received.Connection.IsCurrent && owner.HasConnections
                && !owner.IsPeerConnecting(consumerIdentity.FingerprintHex), 45000),
                $"Rekey incomplete. device={received?.Info.PeerLocalDeviceId} current={received?.Connection.IsCurrent}"
                + $" ownerConnected={owner.HasConnections} rekeying={owner.IsPeerConnecting(consumerIdentity.FingerprintHex)}"
                + $" approvals={approvals} ownerError={owner.DiagLastError ?? "(null)"}"
                + $" consumerError={consumer.DiagLastError ?? "(null)"} | status: " + string.Join(" | ", status));
            Assert.False(oldRoute.IsCurrent);
            Assert.NotSame(oldSession, DataSession(owner));
            Assert.Equal(2, approvals);
            Assert.False(oldRoute.Send(LinkMessageType.Output, 0, new byte[] { 1 }, deviceId: "id0"));
            DeliverDatagram(consumer, stale);
            Assert.False(received.GetCurrentState()?.Buttons[2] == true);
            var live = CustomInputStateCodec.CreateNeutral();
            live.Buttons[2] = true;
            owner.PushLocalFrame(oldTargets, "id0", live, new CustomInputStateCodec.Caps(false, false), 2);
            owner.PushLocalFrame(owner.CaptureInputTargets(), "id256", live, new CustomInputStateCodec.Caps(false, false), 3);
            Assert.True(await WaitUntil(() => received.GetCurrentState()?.Buttons[2] == true, 5000));
            Volatile.Write(ref current, SingleInventory(258, "id257"));
            owner.PushDeviceList(current);
            Assert.True(await WaitUntil(() => received.Info.PeerLocalDeviceId == "id257" && received.Connection.IsCurrent, 5000));
        }

        [Fact]
        public async Task RevocationCancelsARequiredRekeyInsteadOfLettingItsRetryOutliveThePeer()
        {
            var identity = PeerIdentity.Generate();
            var trust = new PeerTrustStore();
            using var consumer = new LinkServer(identity, new PeerTrustStore(), _ => true);
            using var owner = new LinkServer(PeerIdentity.Generate(), trust, _ => true);
            var current = SingleInventory(1, "id0");
            owner.ExposeProvider = () => current;
            var status = TraceStatus(("consumer", consumer), ("owner", owner));
            int port = StartOnFreePort(consumer);
            StartOnFreePort(owner, port);
            Assert.True(await owner.ConnectAsync("127.0.0.1", port, current), Why(owner, status));
            trust.Find(identity.PublicKey).RendezvousCapabilityBase64 = "";
            consumer.Stop();
            for (int i = 1; i <= 256; i++)
            {
                current = SingleInventory(i + 1, "id" + i);
                owner.PushDeviceList(current);
            }
            Assert.True(owner.IsPeerConnecting(identity.FingerprintHex));
            var pending = Assert.Single(owner.RekeyTasks);
            owner.RevokePeer(identity.FingerprintHex);
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(owner.IsPeerConnecting(identity.FingerprintHex));
            Assert.False(owner.HasConnections);
        }
    }
}
