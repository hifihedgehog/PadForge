using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A Wii Balance Board shared from another PC. Its corners cross as
    /// raw counts, and only the calibration its owner's driver read from the
    /// board says what a count weighs. The device list carries it, so the copy
    /// weighs and leans as the board does on its own PC.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class BalanceBoardRemoteLinkTests : IDisposable
    {
        private const string Us = "07BC118B06BA46520E6E18790D5D4D4C152E1F7114075451";
        private const string Finnish = "4DA9427B4C2336585436496D53093D1C5AC9506659FC43EF";

        private static readonly MethodInfo BuildExposed = typeof(InputService)
            .GetMethod("BuildExposedDevices", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo Parse = typeof(InputService)
            .GetMethod("ParseBalanceCalibrationHex", BindingFlags.NonPublic | BindingFlags.Static);

        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly Func<string, float[]> _provider = SourceCoercion.BalanceCalibrationProvider;
        private readonly InputService _service = new(new MainViewModel());

        public BalanceBoardRemoteLinkTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            // What the engine's start wires (TheProvider_AsksTheRowsDevice).
            SourceCoercion.BalanceCalibrationProvider = id => (float[])Parse.Invoke(null, new object[]
                { SettingsManager.UserDevices.Items.Single(d => d.InstanceGuid.ToString() == id).Device.BalanceCalibration });
        }

        public void Dispose()
        {
            SettingsManager.UserDevices = _devices;
            SourceCoercion.BalanceCalibrationProvider = _provider;
        }

        /// <summary>A board on this PC, with the calibration its driver
        /// has.</summary>
        private sealed class Board() : WebControllerDevice(Guid.NewGuid().ToString("N"), "Nintendo Wii Balance Board"), ISdlInputDevice
        {
            public string Calibration;
            ushort ISdlInputDevice.VendorId => 0x057E;
            ushort ISdlInputDevice.ProductId => 0x0306;
            string ISdlInputDevice.BalanceCalibration => Calibration;
        }

        private static UserDevice Row(ISdlInputDevice device)
        {
            var row = new UserDevice();
            row.LoadFromExternalDevice(device);
            row.IsOnline = true;
            SettingsManager.UserDevices.Items.Add(row);
            Assert.True(row.IsBalanceBoard);
            return row;
        }

        /// <summary>The board's entry in the list its owner sends, as the other
        /// PC reads it.</summary>
        private RemotePeerDeviceInfo Sent()
        {
            var list = (IReadOnlyList<RemotePeerDeviceInfo>)BuildExposed.Invoke(_service, null);
            var sent = Assert.Single(LinkConnection.DecodeDeviceList(LinkConnection.EncodeDeviceList(list, "")));
            sent.PeerFingerprintHex = "0123456789abcdef0123456789abcdef";
            return sent;
        }

        private static float Weight(UserDevice row, CustomInputState state)
            => SourceCoercion.EvaluateForTriggerTarget(state, new MappingSource { Descriptor = "Balance Total Weight" }, 0, row.InstanceGuid.ToString());

        private static float LeanX(UserDevice row, CustomInputState state)
            => SourceCoercion.EvaluateForBipolarAxisTarget(state, new MappingSource { Descriptor = "Balance Lean X" }, 0,
                evaluatedDeviceGuid: row.InstanceGuid.ToString());

        /// <summary>The driver writes the calibration in lower case
        /// (SDL_hidapi_wii.c).</summary>
        [Theory]
        [MemberData(nameof(BalanceBoardLeanTests.Boards), MemberType = typeof(BalanceBoardLeanTests))]
        public void ASharedBoard_WeighsAndLeansInKilograms(string board)
        {
            Row(new Board { Calibration = board.Replace(" ", "").ToLowerInvariant() });
            var copy = Row(new RemotePeerDevice(Sent()));

            var nobody = BalanceBoardLeanTests.Standing(board, 0, 0, 0, 0);
            Assert.Equal(0f, Weight(copy, nobody), 3);
            Assert.Equal(0f, LeanX(copy, nobody));
            Assert.Equal(68f / 150, Weight(copy, BalanceBoardLeanTests.Standing(board, 17, 17, 17, 17)), 3);
            Assert.InRange(LeanX(copy, BalanceBoardLeanTests.Standing(board, 0, 34, 0, 34)), 0.99f, 1f);
        }

        /// <summary>A calibration the driver has only after the list went out goes
        /// with the next one, and the copy reads kilograms from then on.</summary>
        [Fact]
        public void ACalibrationReadLater_GoesOutWithTheNextList()
        {
            var board = new Board();
            Row(board);
            var shared = new RemotePeerDevice(Sent());
            var copy = Row(shared);
            Assert.Null(shared.Info.BalanceCalibration);
            var nobody = BalanceBoardLeanTests.Standing(Us, 0, 0, 0, 0);
            Assert.Equal((0x07BC + 0x118B + 0x06BA + 0x4652) / 200f / 150, Weight(copy, nobody), 3);

            board.Calibration = Us;
            // The refresh a copy gets, LinkServerTests has it over a real link.
            shared.Info.BalanceCalibration = Sent().BalanceCalibration;
            Assert.Equal(0f, Weight(copy, nobody), 3);
        }

        /// <summary>Only the engine's start wires the provider, so its text is
        /// what a test can hold.</summary>
        [Fact]
        public void TheProvider_AsksTheRowsDevice()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            string service = File.ReadAllText(Path.Combine(dir.FullName, "PadForge.App", "Services", "InputService.cs"));
            int wired = service.IndexOf("SourceCoercion.BalanceCalibrationProvider = deviceGuid =>", StringComparison.Ordinal);
            Assert.True(wired > 0, "the provider moved");
            Assert.Contains("ParseBalanceCalibrationHex(FindUserDevice(g)?.Device?.BalanceCalibration);",
                service[wired..service.IndexOf("            };", wired, StringComparison.Ordinal)]);
        }

        private static RemotePeerDeviceInfo Listed(string id, string calibration = null) => new()
        {
            PeerLocalDeviceId = id, Name = "Nintendo Wii Balance Board", VendorId = 0x057E, ProductId = 0x0306,
            NumAxes = 6, NumButtons = 22, InputDeviceType = InputDeviceType.Gamepad, BalanceCalibration = calibration,
        };

        private static byte[] Encoded(params RemotePeerDeviceInfo[] list) => LinkConnection.EncodeDeviceList(list, "");

        /// <summary>The same list with no calibration known.</summary>
        private static byte[] Bare(params RemotePeerDeviceInfo[] list) => Encoded(list.Select(d =>
        {
            var bare = d.CloneForSlot(d.Slot);
            bare.BalanceCalibration = null;
            return bare;
        }).ToArray());

        /// <summary>The tail comes after everything an earlier version reads, and
        /// what it reads is the list it got before.</summary>
        [Fact]
        public void TheCalibrationsCrossTheWire_AfterTheListAsItWas()
        {
            var list = new[] { Listed("a", Us), Listed("b"), Listed("c", Finnish) };
            list[1].FirmwareText = "1.2.3.4";
            byte[] payload = Encoded(list), before = Bare(list);
            Assert.Equal(new[] { Us, null, Finnish }, LinkConnection.DecodeDeviceList(payload).Select(d => d.BalanceCalibration));
            Assert.Equal(before, payload[..before.Length]);
            Assert.Equal(0xF0, payload[before.Length]);
            Assert.Equal(before.Length + 2 + 2 * (1 + 24), payload.Length);

            // The list of an owner with an earlier version.
            var older = LinkConnection.DecodeDeviceList(before);
            Assert.Equal("1.2.3.4", older[1].FirmwareText);
            Assert.All(older, d => Assert.Null(d.BalanceCalibration));
        }

        /// <summary>A list with every other tail and a board without a calibration,
        /// byte for byte what the version before the tail sent.</summary>
        [Fact]
        public void AListWithoutACalibration_IsTheListItWas()
        {
            var pad = new RemotePeerDeviceInfo
            {
                Slot = 3, PeerLocalDeviceId = "pad", Name = "Pad", VendorId = 0x054C, ProductId = 0x0268, NumAxes = 6, NumButtons = 22, NumHats = 1,
                RawButtonCount = 24, RawAxisCount = 9, SupportedButtonIndices = new[] { 0, 1, 14 }, SupportedAxisIndices = Array.Empty<int>(),
                SdlGuid = "030000004c0500006802000000000000", SerialNumber = "00:11", HasRumble = true, HasGyro = true,
                NumTouchpads = 1, TouchpadFingerCounts = new[] { 2 },
                DeviceObjects = new[] { new DeviceObjectItem { Name = "Key", InputIndex = 1, ObjectType = DeviceObjectTypeFlags.PushButton } },
                InputDeviceType = InputDeviceType.Gamepad, AnalogKeyOrder = new[] { 4, 5 }, BlissBoxRestMask = 3, Ds3Identity = "001fe2a1b2c3/direct",
                CapSenseChannelMask = 3, HasVoicePhrases = true, FirmwareText = "1.2", ProductRevision = "0100", OnBluetooth = true,
            };
            byte[] payload = LinkConnection.EncodeDeviceList(new[] { pad, Listed("board"), Listed("other", "no calibration") }, "PC");
            Assert.Equal("367B59D2315D56FE", Convert.ToHexString(SHA256.HashData(payload))[..16]);
        }

        [Fact]
        public void AMalformedTail_CostsTheCalibrationsAlone()
        {
            var list = new[] { Listed("a", Us), Listed("b", Finnish) };
            list[0].FirmwareText = "1.2.3.4";
            byte[] payload = Encoded(list);
            int start = Bare(list).Length;
            void Refused(string firmware, Func<byte[], byte[]> broken)
            {
                var read = LinkConnection.DecodeDeviceList(broken((byte[])payload.Clone()));
                Assert.Equal(new[] { "a", "b" }, read.Select(d => d.PeerLocalDeviceId));
                Assert.Equal(firmware, read[0].FirmwareText);
                Assert.All(read, d => Assert.Null(d.BalanceCalibration));
            }
            Assert.Equal(Us, LinkConnection.DecodeDeviceList(payload)[0].BalanceCalibration);

            // A row past the list, a row twice and a record cut short.
            Refused("1.2.3.4", p => { p[start + 2] = 9; return p; });
            Refused("1.2.3.4", p => { p[start + 2 + 25] = 0; return p; });
            Refused("1.2.3.4", p => p[..^1]);
            // A tail before it that cannot be read does not say where this one
            // begins: the link byte of the dossier's record.
            int dossier = start - (2 + 2 + (2 + "1.2.3.4".Length) + 2);
            Assert.Equal(0xEF, payload[dossier]);
            Refused(null, p => { p[dossier + 3] = 9; return p; });
        }

        /// <summary>The tail never makes a list longer than the peer reads, and it
        /// goes before what only the Devices page shows.</summary>
        [Fact]
        public void TheTail_RidesOnlyWhileTheListFits()
        {
            var board = Listed("a", Us);
            int bare = Bare(board).Length;
            board.FirmwareText = "1.2.3.4";
            RemotePeerDeviceInfo Within(int budget)
            {
                byte[] payload = LinkConnection.EncodeDeviceList(new[] { board }, "", budget);
                Assert.True(payload.Length <= budget);
                return LinkConnection.DecodeDeviceList(payload).Single();
            }
            Assert.Null(Within(bare + 26).BalanceCalibration);
            Assert.Equal((Us, null), (Within(bare + 27).BalanceCalibration, Within(bare + 27).FirmwareText));
            var full = Within(LinkConnection.MaxListPayload);
            Assert.Equal((Us, "1.2.3.4"), (full.BalanceCalibration, full.FirmwareText));
        }
    }
}
