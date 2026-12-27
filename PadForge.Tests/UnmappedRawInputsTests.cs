using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Services;
using Xunit;
using static SDL3.SDL;

namespace PadForge.Tests
{
    /// <summary>
    /// The instruments, the pen tablet, the light guns, the boards and the
    /// cabinets that SDL reads as gamepads and whose mappings leave out the
    /// inputs a gamepad has no control for: the lowest keys of a Rock Band 3
    /// keyboard, a guitar's frets, a pen, a gun's trigger. Each input reads at
    /// one place, is listed where it reads, and every other pad reads as it
    /// did.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class UnmappedRawInputsTests
    {
        private const string Face = "a:b0,b:b1,back:b4,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b5,start:b6,x:b2,y:b3,";
        private const string LeftStick = "leftstick:b7,leftx:a0,lefty:a1,";
        private const string Cabinet = "a:b8,dpdown:b2,dpleft:b3,dpright:b4,dpup:b1,leftshoulder:b5,rightshoulder:b6,start:b0,y:b7,";
        private const string Tekken = "a:b2,b:b3,x:b0,y:b1,rightshoulder:b4,start:b5,dpup:h0.1,dpright:h0.2,dpdown:h0.4,dpleft:h0.8,";
        private const string XboxPad = "a:b0,b:b1,back:b4,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,leftshoulder:b9,leftstick:b7,"
            + "lefttrigger:a4,leftx:a0,lefty:a1,rightshoulder:b10,rightstick:b8,righttrigger:a5,rightx:a2,righty:a3,start:b6,x:b2,y:b3,";

        /// <summary>A device's identity, its raw counts, SDL's mapping and the
        /// raw buttons the driver never presses (SDL_rb3pro_proto.h,
        /// SDL_hidapi_ps3ext_proto.h, SDL_hidapi_konami_p3io_proto.h,
        /// SDL_hidapi_xid_proto.h and SDL_hidapi_usio_proto.h).</summary>
        private sealed record Kind(string Name, int Vid, int Pid, char Driver, int Byte15, int Buttons, int Axes, string Mapping, params int[] Never)
        {
            public UnmappedRawInputs Unmapped => UnmappedRawInputs.For((ushort)Vid, (ushort)Pid, Guid32(Driver, Byte15), Buttons, Axes, Mapping);
        }

        private static readonly Kind[] Kinds =
        {
            new("Rock Band 3 keyboard, PS3", 0x12BA, 0x2330, 'h', 0, 39, 7, Face, 7, 8, 9, 10),
            new("Rock Band 3 keyboard adapter, PS3", 0x12BA, 0x2338, 'h', 0, 39, 7, Face, 7, 8, 9, 10),
            new("Rock Band 3 keyboard, Wii", 0x1BAD, 0x3330, 'h', 0, 39, 7, Face, 7, 8, 9, 10),
            new("Rock Band 3 keyboard adapter, Wii", 0x1BAD, 0x3338, 'h', 0, 39, 7, Face, 7, 8, 9, 10),
            new("Rock Band 3 keyboard, Xbox 360", 0x1BAD, 0x1330, 'x', 0x0F, 39, 7, Face, 7, 8, 9, 10),
            new("Rock Band 3 Pro guitar, PS3", 0x12BA, 0x2430, 'h', 0, 19, 15, Face, 7, 8, 9, 10),
            new("Rock Band 3 Pro guitar adapter, PS3", 0x12BA, 0x2438, 'h', 0, 19, 15, Face, 7, 8, 9, 10),
            new("Rock Band 3 Squier, PS3", 0x12BA, 0x2530, 'h', 0, 19, 15, Face, 7, 8, 9, 10),
            new("Rock Band 3 Squier adapter, PS3", 0x12BA, 0x2538, 'h', 0, 19, 15, Face, 7, 8, 9, 10),
            new("Rock Band 3 Pro guitar, Wii", 0x1BAD, 0x3430, 'h', 0, 19, 15, Face, 7, 8, 9, 10),
            new("Rock Band 3 Pro guitar adapter, Wii", 0x1BAD, 0x3438, 'h', 0, 19, 15, Face, 7, 8, 9, 10),
            new("Rock Band 3 Squier, Wii", 0x1BAD, 0x3530, 'h', 0, 19, 15, Face, 7, 8, 9, 10),
            new("Rock Band 3 Squier adapter, Wii", 0x1BAD, 0x3538, 'h', 0, 19, 15, Face, 7, 8, 9, 10),
            new("Rock Band 3 Pro guitar, Xbox 360", 0x1BAD, 0x1430, 'x', 0x19, 19, 15, Face, 7, 8, 9, 10),
            new("uDraw GameTablet, PS3", 0x20D6, 0xCB17, 'h', 0, 14, 4, Face, 7, 8, 9, 10),
            new("Top Shot Elite", 0x12BA, 0x04A0, 'h', 0, 16, 8, Face + LeftStick + "rightstick:b8,rightx:a2,righty:a3,", 9, 10, 15),
            new("Top Shot Fearmaster", 0x12BA, 0x04A1, 'h', 0, 16, 7, Face + LeftStick, 8, 9, 10, 12),
            new("Tony Hawk RIDE", 0x12BA, 0x0400, 'h', 0, 7, 6, Face),
            new("Tony Hawk SHRED", 0x1430, 0x0100, 'h', 0, 7, 6, Face),
            new("DDR cabinet, player 1", 0x1CCF, 0x8008, 'h', 0, 12, 0, Cabinet),
            new("original Xbox light gun", 0x0B9A, 0x016B, 'h', 0x50, 12, 12, XboxPad, 5),
            new("Tekken cabinet, player 1", 0x0B9A, 0x0910, 'h', 0x02, 9, 0, Tekken),
            new("Tekken cabinet, player 1, the other board", 0x0B9A, 0x0900, 'h', 0x02, 9, 0, Tekken),
        };

        public static TheoryData<string> Names()
        {
            var names = new TheoryData<string>();
            foreach (var kind in Kinds) names.Add(kind.Name);
            return names;
        }

        private static string Guid32(int driver, int byte15) => "0300" + new string('0', 24) + driver.ToString("x2") + byte15.ToString("x2");

        /// <summary>The raw numbers a mapping names, "b" or "a" for the
        /// kind.</summary>
        private static HashSet<int> Named(string mapping, char kind)
            => mapping.Split(',').Select(s => s[(s.IndexOf(':') + 1)..]).Where(v => v.Length > 1 && v[0] == kind)
                .Select(v => int.Parse(v[1..])).ToHashSet();

        private static SDL_GamepadSnapshot Pressed(int raw, int buttons)
        {
            var s = new SDL_GamepadSnapshot { connected = 1, num_joystick_buttons = buttons };
            if (raw >= 0) s.joystick_buttons0 = 1UL << raw;
            return s;
        }

        private static CustomInputState Read(SDL_GamepadSnapshot snapshot, int buttons, string mapping, UnmappedRawInputs unmapped)
        {
            var state = new CustomInputState();
            SdlDeviceWrapper.ReadSnapshotControls(in snapshot, state, new bool[22], false, buttons, Named(mapping, 'b'), unmapped: unmapped);
            return state;
        }

        /// <summary>Each raw button and axis reads once: through the gamepad
        /// where the mapping names it, at its own number from 22 and 6 on, and
        /// past those numbers otherwise. One nothing presses reads
        /// nowhere.</summary>
        [Theory]
        [MemberData(nameof(Names))]
        public void EveryInput_ReadsAtOnePlace(string name)
        {
            var kind = Kinds.Single(k => k.Name == name);
            var (buttons, axes, mapping, never, unmapped) = (kind.Buttons, kind.Axes, kind.Mapping, kind.Never, kind.Unmapped);
            var named = Named(mapping, 'b');
            for (int raw = 0; raw < buttons; raw++)
            {
                var state = Read(Pressed(raw, buttons), buttons, mapping, unmapped);
                int[] expected = named.Contains(raw) || never.Contains(raw) ? Array.Empty<int>()
                    : new[] { raw >= 22 ? raw : UnmappedRawInputs.ButtonsPosition + raw };
                var at = Enumerable.Range(0, state.Buttons.Length).Where(i => state.Buttons[i]).ToArray();
                Assert.True(expected.SequenceEqual(at), $"{name}: raw button {raw} reads at [{string.Join(", ", at)}]");
            }

            var byName = Named(mapping, 'a');
            var reader = UnmappedRawInputs.RawAxisReader;
            var joystick = new IntPtr(77);
            var read = new CustomInputState();
            try
            {
                UnmappedRawInputs.RawAxisReader = (j, axis) => j == joystick ? (short)((axis + 1) * 1000) : reader(j, axis);
                unmapped?.ReadAxes(joystick, read);
            }
            finally { UnmappedRawInputs.RawAxisReader = reader; }
            // From 6 up a raw axis reads at its own number.
            for (int raw = 0; raw < Math.Min(axes, 6); raw++)
                Assert.True((byName.Contains(raw) ? 0 : 32768 + (raw + 1) * 1000) == read.Axis[UnmappedRawInputs.AxesPosition + raw],
                    $"{name}: raw axis {raw} reads {read.Axis[UnmappedRawInputs.AxesPosition + raw]}");
            Assert.Equal(unmapped?.Axes.Length ?? 0, read.Axis.Count(v => v != 0));
        }

        /// <summary>The gamepad's positions and the raw numbers past them read
        /// what they read without these inputs, with every button
        /// down.</summary>
        [Theory]
        [MemberData(nameof(Names))]
        public void TheGamepadsPositions_ReadAsBefore(string name)
        {
            var kind = Kinds.Single(k => k.Name == name);
            var (buttons, mapping) = (kind.Buttons, kind.Mapping);
            var snapshot = Pressed(-1, buttons);
            snapshot.buttons = (1UL << (SDL_GAMEPAD_BUTTON_MISC6 + 1)) - 1;
            snapshot.joystick_buttons0 = (1UL << buttons) - 1;
            (snapshot.axis0, snapshot.axis4) = (12345, 23456);
            CustomInputState with = Read(snapshot, buttons, mapping, kind.Unmapped), without = Read(snapshot, buttons, mapping, null);
            Assert.Equal(without.Buttons[..UnmappedRawInputs.ButtonsPosition], with.Buttons[..UnmappedRawInputs.ButtonsPosition]);
            Assert.Equal(without.Axis, with.Axis);
            Assert.Equal(without.Povs, with.Povs);
        }

        /// <summary>Their numbers stand past every raw number these devices
        /// have, past a Wii Remote's own buttons, and below the voice
        /// phrases.</summary>
        [Fact]
        public void TheNumbers_StandOnNoOtherControl()
        {
            int buttons = Kinds.Max(k => k.Buttons), axes = Kinds.Max(k => k.Axes);
            Assert.True(UnmappedRawInputs.ButtonsPosition >= Math.Max(buttons, WiiRemoteIdentity.OwnButtonsPosition + WiiRemoteIdentity.OwnButtonCount));
            Assert.True(UnmappedRawInputs.ButtonsPosition + 22 <= SourceCoercion.VoicePhraseButtonBase);
            Assert.True(UnmappedRawInputs.AxesPosition >= axes);
            Assert.Equal(CustomInputState.MaxAxis, UnmappedRawInputs.AxesPosition + 6);
        }

        /// <summary>Every other pad has none. Many leave out the on/off twin of
        /// an analog trigger, and a recording of the trigger would take the
        /// twin.</summary>
        [Theory]
        [InlineData("a pad with trigger buttons", 0x0F0D, 0x0066, 0, 0, 14, 6)]
        [InlineData("an Xbox 360 pad", 0x045E, 0x028E, 0x78, 0x01, 11, 6)]
        [InlineData("an Xbox 360 guitar", 0x1BAD, 0x0002, 0x78, 0x07, 11, 6)]
        [InlineData("a DualShock 3", 0x054C, 0x0268, 0x68, 0, 17, 16)]
        [InlineData("an original Xbox pad", 0x045E, 0x0289, 0x68, 0x01, 11, 12)]
        [InlineData("an original Xbox dance pad", 0x0C12, 0x8809, 0x68, 0x80, 15, 12)]
        [InlineData("a Taiko cabinet", 0x0B9A, 0x0910, 0x68, 0x01, 10, 4)]
        [InlineData("a Tekken cabinet, player 2", 0x0B9A, 0x0910, 0x68, 0x02, 6, 0)]
        [InlineData("a DDR cabinet, player 2", 0x1CCF, 0x8008, 0x68, 0, 9, 0)]
        [InlineData("a pad whose GUID ends in the light gun's byte", 0x2E8A, 0x10C6, 0x68, 0x50, 22, 6)]
        [InlineData("a tablet DirectInput reads", 0x20D6, 0xCB17, 0, 0, 14, 4)]
        [InlineData("a keyboard with no GUID", 0x12BA, 0x2330, -1, 0, 39, 7)]
        public void EveryOtherPad_HasNone(string name, int vid, int pid, int driver, int byte15, int buttons, int axes)
            => Assert.True(UnmappedRawInputs.For((ushort)vid, (ushort)pid, driver < 0 ? null : Guid32(driver, byte15), buttons, axes, XboxPad) == null, name);

        /// <summary>An input the user's own row of the controller database
        /// names reads through the gamepad alone.</summary>
        [Fact]
        public void AnInputTheUsersOwnRowNames_ReadsThereAlone()
        {
            var unmapped = UnmappedRawInputs.For(0x12BA, 0x2330, Guid32('h', 0), 39, 7, Face + "misc1:b13,leftx:a0,righttrigger:+a5,lefttrigger:a4~,");
            Assert.NotNull(unmapped);
            Assert.Equal(new[] { 11, 12, 14, 15, 16, 17, 18, 19, 20, 21 }, unmapped.Buttons);
            Assert.Equal(new[] { 1, 2, 3 }, unmapped.Axes);
        }

        /// <summary>The device's lists and its objects name the numbers it
        /// reads, under numbered names, so the picker, the Devices page and a
        /// recording show them. Its raw read keeps them too.</summary>
        [Fact]
        public void TheDevice_ListsWhatItReads()
        {
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var tablet = new SdlDeviceWrapper();
            GC.SuppressFinalize(tablet);
            var unmapped = UnmappedRawInputs.For(0x20D6, 0xCB17, Guid32('h', 0), 14, 4, Face);
            Assert.NotNull(unmapped);
            typeof(SdlDeviceWrapper).GetField("_unmappedRawInputs", Hidden).SetValue(tablet, unmapped);
            int[] List(string method) => (int[])typeof(SdlDeviceWrapper).GetMethod(method, Hidden).Invoke(tablet, null);
            Assert.Equal(new[] { 111, 112, 113 }, List("ComputeSupportedButtonIndices"));
            Assert.Equal(new[] { 18, 19, 20, 21 }, List("ComputeSupportedAxisIndices"));

            var objects = tablet.GetDeviceObjects();
            Assert.Equal(new[] { 18, 19, 20, 21 }, objects.Where(o => o.IsAxis && !o.IsSlider).Select(o => o.InputIndex));
            Assert.Equal(new[] { 111, 112, 113 }, objects.Where(o => o.IsButton).Select(o => o.InputIndex));
            Assert.Equal(7, objects.Length);
            Assert.Equal(new[] { "Axis 18", "Button 113" }, new[] { objects[0].Name, objects[^1].Name });

            var raw = new CustomInputState();
            raw.Buttons[13] = true;
            raw.Axis[2] = 40000;
            unmapped.CopyFromRaw(raw);
            Assert.Equal((true, false, 40000), (raw.Buttons[113], raw.Buttons[112], raw.Axis[20]));
        }

        /// <summary>The wrapper asks for them when it opens a gamepad and reads
        /// them in both of its reads. The test host runs no SDL, so this is
        /// read from the source.</summary>
        [Fact]
        public void TheWrapper_ReadsThem()
        {
            string source = File.ReadAllText(Path.Combine(Root(), "PadForge.Engine", "Common", "SdlDeviceWrapper.cs")).Replace("\r\n", "\n");
            string Body(string head)
            {
                int at = source.IndexOf(head, StringComparison.Ordinal);
                Assert.True(at >= 0, head);
                return source[at..source.IndexOf("\n        }\n", at, StringComparison.Ordinal)];
            }
            Assert.Contains("_unmappedRawInputs = UnmappedRawInputs.For(VendorId, ProductId, SdlGuid, RawButtonCount, RawAxisCount, mapping);", source);
            string gamepad = Body("private CustomInputState GetGamepadState(");
            Assert.Contains("HasWiiRemoteButtons, _unmappedRawInputs);", gamepad);
            Assert.Contains("_unmappedRawInputs?.ReadAxes(Joystick, state);", gamepad);
            Assert.Contains("_unmappedRawInputs?.CopyFromRaw(state);", Body("private CustomInputState GetJoystickState()"));
        }

        private static UserDevice Keyboard() => new()
        {
            VendorId = 0x12BA, ProdId = 0x2330, ProductName = "Rock Band 3 Keyboard", CapType = InputDeviceType.Gamepad,
            RawButtonCount = 39, RawAxisCount = 7, HasExtraGenericAxes = true, CapPovCount = 1,
            CapButtonIndices = new[] { 0, 1, 2, 3, 6, 7, 10 }.Concat(Enumerable.Range(22, 17)).Concat(Enumerable.Range(111, 11)).ToArray(),
            CapAxisIndices = new[] { 6, 18, 19, 20, 21, 22, 23 },
        };

        /// <summary>A mapping on these numbers is the device's own, so
        /// assigning it again keeps it. A Wii Remote's own buttons beside an
        /// extension stand past its raw count too.</summary>
        [Fact]
        public void AMappingOnThem_StaysWhenTheDeviceIsAssignedAgain()
        {
            var judge = typeof(DeviceService).GetMethod("IsForeignPadSetting", BindingFlags.NonPublic | BindingFlags.Static);
            bool Foreign(UserDevice ud, PadSetting ps) => (bool)judge.Invoke(null, new object[] { ps, ud, VirtualControllerType.Xbox, null });
            Assert.False(Foreign(Keyboard(), new PadSetting { ButtonA = "Button 113", LeftThumbAxisX = "Axis 18" }));
            Assert.True(Foreign(Keyboard(), new PadSetting { ButtonA = "Button 130" }));

            var remote = new UserDevice
            {
                VendorId = 0x057E, ProdId = 0x0306, ProductName = "Nintendo Wii Remote with Classic Controller", CapType = InputDeviceType.Gamepad,
                RawButtonCount = 26, RawAxisCount = 10, CapPovCount = 1,
                CapButtonIndices = Enumerable.Range(0, 8).Concat(new[] { 10, 22, 23, 24, 25 }).Concat(Enumerable.Range(32, 7)).ToArray(),
                CapAxisIndices = Enumerable.Range(0, 6).ToArray(),
            };
            Assert.False(Foreign(remote, new PadSetting { ButtonA = "Button 38" }));
            Assert.True(Foreign(remote, new PadSetting { ButtonA = "Button 39" }));
        }

        /// <summary>A linked PC lists the same numbers. The axes are as many as
        /// the raw count here, and the list went out as "all of them, from
        /// 0".</summary>
        [Fact]
        public void ALinkedPc_ListsTheSameNumbers()
        {
            var ud = Keyboard();
            var info = new RemotePeerDeviceInfo
            {
                Slot = 1, PeerLocalDeviceId = "keys", Name = ud.ProductName, VendorId = ud.VendorId, ProductId = ud.ProdId,
                NumAxes = 6, NumButtons = 22, NumHats = 1, RawButtonCount = 39, RawAxisCount = 7, HasExtraGenericAxes = true,
                SupportedButtonIndices = ud.CapButtonIndices, SupportedAxisIndices = ud.CapAxisIndices, InputDeviceType = InputDeviceType.Gamepad,
            };
            var received = Assert.Single(LinkConnection.DecodeDeviceList(LinkConnection.EncodeDeviceList(new[] { info })));
            received.PeerFingerprintHex = "0123456789abcdef0123456789abcdef";
            using var copy = new RemotePeerDevice(received);
            Assert.Equal(ud.CapAxisIndices, copy.SupportedAxisIndices);
            Assert.Equal(ud.CapButtonIndices, copy.SupportedButtonIndices);

            // A set that is all of them still goes out in one byte.
            info.SupportedAxisIndices = Enumerable.Range(0, 7).ToArray();
            int dense = LinkConnection.EncodeDeviceList(new[] { info }).Length;
            info.SupportedAxisIndices = null;
            Assert.Equal(dense, LinkConnection.EncodeDeviceList(new[] { info }).Length);
        }

        /// <summary>No automatic row reads them, for any kind of virtual
        /// controller.</summary>
        [Fact]
        public void NoAutomaticRow_ReadsThem()
        {
            foreach (var type in Enum.GetValues<VirtualControllerType>())
            {
                var made = SettingsManager.CreateDefaultPadSetting(Keyboard(), type, null);
                foreach (string row in made?.GetAllMappingDescriptors() ?? new List<string>())
                    foreach (string part in row.Split('|'))
                        Assert.False(int.TryParse(part.Trim().Split(' ').ElementAtOrDefault(1), out int index)
                            && (part.Contains("Axis") ? index >= UnmappedRawInputs.AxesPosition : index >= UnmappedRawInputs.ButtonsPosition),
                            $"{type}: {row}");
            }
        }

        private static string Root()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            return d!.FullName;
        }
    }
}
