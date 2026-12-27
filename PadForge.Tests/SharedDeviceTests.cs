using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Common.Input.Touchpads;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using PadForge.ViewModels;
using SDL3;

namespace PadForge.Tests
{
    /// <summary>What a device of another PC is on this one. Its row carries the
    /// other PC's name behind its own, and what it can do is what it can do
    /// there.</summary>
    public sealed class SharedDeviceTests
    {
        private static UserDevice Row(string name, ushort vendor, ushort product, string pc)
        {
            var info = LinkLifetimeFixtures.Info("one");
            (info.Name, info.VendorId, info.ProductId, info.PeerFingerprintHex) = (name + pc, vendor, product, new string('A', 64));
            var row = new UserDevice();
            row.LoadFromExternalDevice(new RemotePeerDevice(info));
            return row;
        }

        /// <summary>A Wii Remote's pointer, a Joy-Con's camera, Ring-Con and mouse
        /// and a WingMan Warrior's dial are known by the name their driver gives
        /// them. They are offered for a shared one as well, and for no other
        /// device whose name begins the same way.</summary>
        [Theory]
        [InlineData("Nintendo Wii Remote", 0x057E, 0x0306, nameof(UserDevice.HasIrCamera))]
        [InlineData("Nintendo Wii Remote with Nunchuk", 0x057E, 0x0306, nameof(UserDevice.HasIrCamera))]
        [InlineData("Nintendo Wii Remote with Classic Controller", 0x057E, 0x0306, nameof(UserDevice.HasIrCamera))]
        [InlineData("Nintendo Switch Joy-Con (R)", 0x057E, 0x2007, nameof(UserDevice.HasJoyConIr))]
        [InlineData("Nintendo Switch Joy-Con (R)", 0x057E, 0x2007, nameof(UserDevice.HasRingCon))]
        [InlineData("Nintendo Switch 2 Joy-Con (L)", 0x057E, 0x2067, nameof(UserDevice.HasJoyCon2Mouse))]
        [InlineData("Nintendo Switch 2 Joy-Con (R)", 0x057E, 0x2066, nameof(UserDevice.HasJoyCon2Mouse))]
        [InlineData("Logitech WingMan Warrior", 0, 0, nameof(UserDevice.HasSpinDial))]
        public void WhatADeviceHasByItsName_ASharedOneHasToo(string name, int vendor, int product, string part)
        {
            bool Has(UserDevice row) => (bool)typeof(UserDevice).GetProperty(part).GetValue(row);
            Assert.True(Has(new UserDevice { ProductName = name, VendorId = (ushort)vendor, ProdId = (ushort)product }), "the device itself");
            Assert.True(Has(Row(name, (ushort)vendor, (ushort)product, "")), "a shared one of a PC without a name");
            Assert.True(Has(Row(name, (ushort)vendor, (ushort)product, " (Desk PC)")), "a shared one");
            Assert.False(Has(Row(name + " with Guitar", (ushort)vendor, (ushort)product, " (Desk PC)")), "another device");
            Assert.False(Has(new UserDevice { ProductName = name + " (Desk PC)", VendorId = (ushort)vendor, ProdId = (ushort)product }), "a device of this PC");
        }
    }

    /// <summary>What only the PC a device is plugged into knows of it, as the
    /// other PC has it from the list it is sent.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class SharedDeviceListTests : IDisposable
    {
        private const BindingFlags Inside = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly Func<string, bool, int, long?> _totals = SourceCoercion.RelativeAxisTotalProvider;
        private readonly InputService _service = new(new MainViewModel());

        public SharedDeviceListTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            // What the engine's start wires.
            SourceCoercion.RelativeAxisTotalProvider = InputManager.RelativeAxisTotal;
        }

        public void Dispose()
        {
            SettingsManager.UserDevices = _devices;
            SourceCoercion.RelativeAxisTotalProvider = _totals;
        }

        private static UserDevice Own(ISdlInputDevice device)
        {
            var row = new UserDevice { InstanceGuid = Guid.NewGuid(), Device = device, CapType = device.GetInputDeviceType(), IsOnline = true };
            SettingsManager.UserDevices.Items.Add(row);
            return row;
        }

        /// <summary>The device's row on the other PC, from the list this one
        /// sends.</summary>
        private UserDevice Copy(UserDevice own)
        {
            var list = (IReadOnlyList<RemotePeerDeviceInfo>)typeof(InputService).GetMethod("BuildExposedDevices", Inside).Invoke(_service, null);
            var sent = LinkConnection.DecodeDeviceList(LinkConnection.EncodeDeviceList(list, ""))
                .Single(entry => entry.PeerLocalDeviceId == own.InstanceGuid.ToString("N"));
            sent.PeerFingerprintHex = new string('A', 64);
            var row = new UserDevice();
            row.LoadFromExternalDevice(new RemotePeerDevice(sent));
            row.IsOnline = true;
            SettingsManager.UserDevices.Items.Add(row);
            return row;
        }

        private sealed class Mouse() : WebControllerDevice(Guid.NewGuid().ToString("N"), "Mouse"), ISdlInputDevice
        {
            int ISdlInputDevice.GetInputDeviceType() => InputDeviceType.Mouse;
        }

        /// <summary>A touchpad that moves the pointer has one wheel, and a mouse has
        /// two. Each PC offers what there is.</summary>
        [Fact]
        public void ATouchpadsMouse_OffersNoSidewaysWheel_OnTheOtherPcEither()
        {
            var touchpad = Own(new TouchpadMouseDevice("tp-path", "mouse-path", Guid.NewGuid(), "Touchpad", 0, 0, null,
                consume: () => (false, 0, 0, 0, 0)));
            var mouse = Own(new Mouse());
            foreach (var (row, two) in new[] { (touchpad, false), (Copy(touchpad), false), (mouse, true), (Copy(mouse), true) })
            {
                var offered = MappingDisplayResolver.BuildInputChoices(row).Select(choice => choice.Descriptor).ToList();
                Assert.Contains(SourceCoercion.WheelTravelDescriptor, offered);
                Assert.Equal(two, offered.Contains(SourceCoercion.WheelTravelSidewaysDescriptor));
            }
        }

        /// <summary>The on-screen keyboard names its keys by the letters on the pad.
        /// They are SDL's answer, which only the pad's own PC has.</summary>
        [Theory]
        [InlineData(SDL.SDL_GAMEPAD_BUTTON_LABEL_CROSS, SDL.SDL_GAMEPAD_BUTTON_LABEL_UNKNOWN, "PlayStation")]
        [InlineData(SDL.SDL_GAMEPAD_BUTTON_LABEL_B, SDL.SDL_GAMEPAD_BUTTON_LABEL_A, "Nintendo")]
        [InlineData(SDL.SDL_GAMEPAD_BUTTON_LABEL_A, SDL.SDL_GAMEPAD_BUTTON_LABEL_X, "GameCube")]
        [InlineData(SDL.SDL_GAMEPAD_BUTTON_LABEL_A, SDL.SDL_GAMEPAD_BUTTON_LABEL_B, "Xbox")]
        public void TheKeyboardsLetters_AreThePads_OnTheOtherPcToo(int south, int east, string letters)
        {
            using var pad = new SdlDeviceWrapper();
            var labels = (int[])typeof(SdlDeviceWrapper).GetField("_faceLabels", Inside).GetValue(pad);
            (labels[SDL.SDL_GAMEPAD_BUTTON_SOUTH], labels[SDL.SDL_GAMEPAD_BUTTON_EAST]) = (south, east);
            var own = Own(pad);
            foreach (var row in new[] { own, Copy(own) })
                Assert.Equal(letters, typeof(InputManager).GetMethod("FamilyOf", Inside).Invoke(null, [new[] { row.InstanceGuid }]).ToString());
        }

        /// <summary>A program can give its device a button 16 beside a touchpad. The
        /// pad's click is then no button, and a macro that takes it as its trigger
        /// must not listen to that button.</summary>
        [Fact]
        public void AProgramsTouchpadClick_IsNotItsButtonSixteen_OnTheOtherPcEither()
        {
            var id = Guid.NewGuid();
            var own = Own(new ProgramDevice(id, id, "program://one", "One",
                new ProgramDeviceShape { Buttons = [(16, "Horn")], TouchpadFingers = [2] }));
            foreach (var row in new[] { own, Copy(own) })
            {
                Assert.True(MacroItem.TryBuildTriggerEntry(new InputChoice { Descriptor = "Touchpad 0 Click", DeviceGuid = row.InstanceGuid.ToString() }, out var entry));
                Assert.Equal("Touchpad 0 Click", entry.SourceDescriptor);
            }
        }

        private static RelativeHidAxes.Value Hid(ushort usage, bool relative) => new(0x01, usage, 0, 8, -127, relative);

        /// <summary>A controller SDL reads as a joystick, with the axes its opening
        /// counts and lists.</summary>
        private static SdlDeviceWrapper Joystick(string path, int axes = 3)
        {
            var joystick = new SdlDeviceWrapper();
            void Set(string name, object value) => typeof(SdlDeviceWrapper).GetProperty(name).SetValue(joystick, value);
            Set(nameof(SdlDeviceWrapper.SdlDevicePath), path);
            Set(nameof(SdlDeviceWrapper.RawAxisCount), axes);
            Set(nameof(SdlDeviceWrapper.NumAxes), axes);
            Set(nameof(SdlDeviceWrapper.SupportedAxisIndices),
                typeof(SdlDeviceWrapper).GetMethod("ComputeSupportedAxisIndices", Inside).Invoke(joystick, null));
            return joystick;
        }

        /// <summary>A spinner's turn is in its reports, and SDL's axis holds the last
        /// movement alone. The other PC has no reports. The frames bring it how far
        /// the spinner has gone, so it goes as far there, past a frame that got lost
        /// as well.</summary>
        [Fact]
        public void ASpinner_GoesAsFarOnTheOtherPc()
        {
            const string path = @"\\?\HID#VID_1234&PID_5679#shared";
            // X, relative, Y, absolute, and a dial, which SDL lists after them.
            var layout = RelativeHidAxes.Build(path, [Hid(0x30, true), Hid(0x31, false), Hid(0x37, true)]);
            RelativeHidAxes.RegisterForTest(layout);
            try
            {
                using var spinner = Joystick(path);
                var copy = Copy(Own(spinner));

                byte[] Turned(uint by, int reports)
                {
                    for (int i = 0; i < reports; i++) RelativeHidAxes.Add(layout, value => value.Relative ? by : 128u);
                    var frame = new CustomInputState();
                    frame.Axis[0] = frame.Axis[2] = 32768 + (int)by * 258;
                    InputService.AddRelativeTotals(frame, spinner);
                    return CustomInputStateCodec.Encode(frame, default);
                }
                var there = new SourceKindRuntime();
                double At(byte[] frame, string axis)
                {
                    there.FrameSeq++;
                    return SourceEvaluator.EvaluateForBipolarAxisTarget(CustomInputStateCodec.Decode(frame),
                        new MappingSource { Kind = "Direct", Descriptor = axis, DeviceGuid = "", ParamAxisRelative = true },
                        0, axis, 0, there, 0.001, copy.InstanceGuid.ToString());
                }
                double Counts(int counts) => (double)counts / MappingSource.DefaultTravelCounts;

                foreach (string axis in new[] { "Axis 0", "Axis 2" })
                {
                    Assert.Equal(0.0, At(Turned(5, 1), axis));
                    Assert.Equal(Counts(15), At(Turned(5, 3), axis), 6);
                    _ = Turned(5, 4);   // lost on the way
                    Assert.Equal(Counts(40), At(Turned(5, 1), axis), 6);
                    Assert.Equal(Counts(37), At(Turned(0xFD, 1), axis), 6);
                    Assert.Equal(Counts(37), At(Turned(0, 1), axis), 6);
                }
            }
            finally { RelativeHidAxes.ForgetForTest(path); }
        }

        /// <summary>DirectInput can leave a relative axis out, and the spinner's own PC
        /// then lists it behind SDL's axes. The other PC offers it at the same number,
        /// and marked it turns as far there. Unmarked it rests, since there is no reading
        /// of it, and a stick would take 0 for its end.</summary>
        [Theory]
        [InlineData(3)]
        [InlineData(0)]
        public void ASpinnerDirectInputLeavesOut_IsOfferedAndTurns_OnTheOtherPcToo(int listed)
        {
            const string path = @"\\?\HID#VID_1234&PID_567A#shared";
            RelativeHidAxes.Value[] sticks = [Hid(0x30, false), Hid(0x31, false), Hid(0x32, false)];
            var layout = RelativeHidAxes.Build(path, [.. sticks[..listed], Hid(0x37, true)]);
            RelativeHidAxes.RegisterForTest(layout);
            try
            {
                using var spinner = Joystick(path, listed);
                var own = Own(spinner);
                own.DeviceObjects = spinner.GetDeviceObjects();
                var copy = Copy(own);
                string axis = "Axis " + listed;
                (string Axes, bool MovesRelatively) Offered(UserDevice row)
                {
                    var item = new MappingItem("Left Stick X", "LeftThumbAxisX", MappingCategory.LeftStick);
                    item.LoadDescriptor(axis);
                    item.PrimarySourceDeviceGuid = row.InstanceGuid.ToString();
                    var names = MappingDisplayResolver.BuildInputChoices(row).Select(choice => choice.Descriptor);
                    return (string.Join(", ", names.Where(name => name.StartsWith("Axis "))), item.IsAxisRelativeApplicable);
                }
                var offered = (string.Join(", ", Enumerable.Range(0, listed + 1).Select(i => "Axis " + i)), true);
                Assert.Equal(offered, Offered(own));

                var there = new SourceKindRuntime();
                double Turned(bool relatively)
                {
                    RelativeHidAxes.Add(layout, value => value.Relative ? 5u : 128u);
                    var frame = new CustomInputState();
                    InputService.AddRelativeTotals(frame, spinner);
                    there.FrameSeq++;
                    return SourceEvaluator.EvaluateForBipolarAxisTarget(CustomInputStateCodec.Decode(CustomInputStateCodec.Encode(frame, default)),
                        new MappingSource { Kind = "Direct", Descriptor = axis, DeviceGuid = "", ParamAxisRelative = relatively },
                        0, axis, 0, there, 0.001, copy.InstanceGuid.ToString());
                }
                double rest = Math.Round(Turned(false), 3), first = Turned(true), turn = Math.Round(Turned(true), 6);
                Assert.Equal((offered, 0.0, 0.0, Math.Round(5.0 / MappingSource.DefaultTravelCounts, 6)), (Offered(copy), rest, first, turn));
            }
            finally { RelativeHidAxes.ForgetForTest(path); }
        }

        /// <summary>A controller's state has room for 24 axes, 0 to 23. The relative
        /// axes DirectInput leaves out of a device with many get the room that is left,
        /// on its own PC and on the other one, and turn there.</summary>
        [Theory]
        [InlineData(21, "21, 22, 23")]
        [InlineData(22, "22, 23")]
        [InlineData(24, "")]
        [InlineData(26, "")]
        public void AxesDirectInputLeavesOut_GetTheRoomThatIsLeft(int listed, string added)
        {
            string path = @"\\?\HID#VID_1234&PID_567B#shared" + listed;
            var layout = RelativeHidAxes.Build(path, [.. Enumerable.Repeat(Hid(0x36, false), listed), .. Enumerable.Repeat(Hid(0x37, true), 4)]);
            Assert.Equal(4, layout.LeftOutOrder.Length);
            RelativeHidAxes.RegisterForTest(layout);
            try
            {
                using var device = Joystick(path, listed);
                var own = Own(device);
                own.DeviceObjects = device.GetDeviceObjects();
                var copy = Copy(own);
                foreach (var row in new[] { own, copy })
                {
                    var choices = MappingDisplayResolver.BuildInputChoices(row).Select(choice => choice.Descriptor).ToList();
                    var behind = choices.Where(name => name.StartsWith("Axis ")).Select(name => int.Parse(name[5..])).Where(axis => axis >= listed);
                    // What a list holds past the last axis stands in it as sliders.
                    Assert.Equal((added, Math.Max(0, listed - CustomInputState.MaxAxis)),
                        (string.Join(", ", behind), choices.Count(name => name.StartsWith("Slider "))));
                }

                var there = new SourceKindRuntime();
                double Turned(string axis)
                {
                    RelativeHidAxes.Add(layout, value => value.Relative ? 5u : 128u);
                    var frame = new CustomInputState();
                    InputService.AddRelativeTotals(frame, device);
                    there.FrameSeq++;
                    return SourceEvaluator.EvaluateForBipolarAxisTarget(CustomInputStateCodec.Decode(CustomInputStateCodec.Encode(frame, default)),
                        new MappingSource { Kind = "Direct", Descriptor = axis, DeviceGuid = "", ParamAxisRelative = true },
                        0, axis, 0, there, 0.001, copy.InstanceGuid.ToString());
                }
                foreach (string axis in added.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(number => "Axis " + number))
                    Assert.Equal((0.0, 5.0 / MappingSource.DefaultTravelCounts), (Turned(axis), Math.Round(Turned(axis), 9)));
            }
            finally { RelativeHidAxes.ForgetForTest(path); }
        }

        /// <summary>Moves Relatively is offered for another PC's device where that
        /// PC's frames bring how far an axis has gone. An older PadForge sends the
        /// last movement alone. A gamepad's axes have no reports of their own on
        /// either PC, and a row that is marked already keeps its switch.</summary>
        [Theory]
        [InlineData(true, false, true)]
        [InlineData(false, false, false)]
        [InlineData(false, true, true)]
        public void MovesRelatively_NeedsTheOtherPcsTotals(bool totals, bool gamepad, bool offered)
        {
            using var joystick = Joystick("");
            var row = Copy(Own(joystick));
            var info = ((RemotePeerDevice)row.Device).Info;
            Assert.True(info.SendsRelativeTotals, "this PadForge sends them");
            info.SendsRelativeTotals = totals;
            info.GamepadLayout = gamepad;
            var item = new MappingItem("Left Stick X", "LeftThumbAxisX", MappingCategory.LeftStick);
            item.LoadDescriptor("Axis 3");
            item.PrimarySourceDeviceGuid = row.InstanceGuid.ToString();
            Assert.Equal(offered, item.IsAxisRelativeApplicable);
            var added = new MappingSourceItem { Kind = "Direct", Descriptor = "Axis 3", DeviceGuid = row.InstanceGuid.ToString() };
            Assert.Equal(offered, added.IsAxisRelativeApplicable);
            item.ParamAxisRelative = added.ParamAxisRelative = true;
            Assert.True(item.IsAxisRelativeApplicable && added.IsAxisRelativeApplicable);
        }

        private static RemotePeerDeviceInfo Listed(string id, bool traits) => new()
        {
            PeerLocalDeviceId = id, Name = "Pad", NumAxes = 6, NumButtons = 22, InputDeviceType = InputDeviceType.Joystick,
            ReadsSidewaysWheel = !traits, LabelFamily = (byte)(traits ? 4 : 0), OwnsButtonSixteen = traits, SendsRelativeTotals = traits,
            BalanceCalibration = "07BC118B06BA46520E6E18790D5D4D4C152E1F7114075451",
        };

        private static void AsAnOlderOwners(RemotePeerDeviceInfo info)
            => Assert.Equal((true, (byte)0, false, false), (info.ReadsSidewaysWheel, info.LabelFamily, info.OwnsButtonSixteen, info.SendsRelativeTotals));

        /// <summary>The four answers stand behind everything an older PadForge reads,
        /// one byte a device, and only where there is one. A list cut in the middle
        /// of them loses them alone, and an answer of a later version reads as
        /// none.</summary>
        [Fact]
        public void WhatOnlyTheOwnerKnows_StandsBehindTheListAsItWas()
        {
            byte[] plain = LinkConnection.EncodeDeviceList([Listed("one", false), Listed("two", false)], "");
            byte[] list = LinkConnection.EncodeDeviceList([Listed("one", false), Listed("two", true)], "");
            Assert.Equal(plain, list[..plain.Length]);
            Assert.Equal(new byte[] { 0xF1, 1, 1, 0b0011_1001 }, list[plain.Length..]);

            var read = LinkConnection.DecodeDeviceList(list);
            AsAnOlderOwners(read[0]);
            Assert.Equal((false, (byte)4, true, true),
                (read[1].ReadsSidewaysWheel, read[1].LabelFamily, read[1].OwnsButtonSixteen, read[1].SendsRelativeTotals));
            Assert.All(LinkConnection.DecodeDeviceList(plain), AsAnOlderOwners);

            byte[] later = list[..^1].Append((byte)0b1100_1010).ToArray();
            AsAnOlderOwners(LinkConnection.DecodeDeviceList(later)[1]);
            foreach (byte[] broken in new byte[][] { list[..^1], list[..^2], [.. plain, 0xF1, 1, 2, 1], [.. plain, 0xF1, 2, 1, 1, 1, 1] })
                foreach (var entry in LinkConnection.DecodeDeviceList(broken))
                {
                    AsAnOlderOwners(entry);
                    Assert.NotNull(entry.BalanceCalibration);
                }
        }

        /// <summary>Totals cross whole and only where there are some. A frame without
        /// them, an older PadForge's or another device's, has none, also in the
        /// state that held the one before it.</summary>
        [Fact]
        public void RunningTotals_CrossTheWire_AndGoWithTheCopy()
        {
            var state = new CustomInputState { MouseRawWheel = 7, RelativeTotals = new long[32] };
            Array.Fill(state.RelativeTotals, CustomInputState.NoTotal);
            Assert.Equal(CustomInputStateCodec.Encode(new CustomInputState { MouseRawWheel = 7 }, default), CustomInputStateCodec.Encode(state, default));
            (state.RelativeTotals[1], state.RelativeTotals[5], state.RelativeTotals[31]) = (0, long.MaxValue, -9_000_000_000);

            var copy = state.Clone();
            Assert.Equal(state.RelativeTotals, copy.RelativeTotals);
            Assert.NotSame(state.RelativeTotals, copy.RelativeTotals);
            new CustomInputState().CopyInto(copy);
            Assert.Null(copy.RelativeTotals);

            byte[] frame = CustomInputStateCodec.Encode(state, default);
            Assert.True(frame.Length <= CustomInputStateCodec.MaxEncodedSize(state, default));
            var there = CustomInputStateCodec.Decode(frame);
            Assert.Equal(state.RelativeTotals, there.RelativeTotals);
            Assert.Equal(7, there.MouseRawWheel);
            Assert.True(CustomInputStateCodec.DecodeInto(CustomInputStateCodec.Encode(new CustomInputState(), default), there));
            Assert.DoesNotContain(there.RelativeTotals, total => total != CustomInputState.NoTotal);
            Assert.False(CustomInputStateCodec.DecodeInto(frame.AsSpan(0, frame.Length - 1), there));
            Assert.DoesNotContain(there.RelativeTotals, total => total != CustomInputState.NoTotal);
            copy = state.Clone();
            copy.ResetForReuse();
            Assert.Null(copy.RelativeTotals);
        }
    }
}
