using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Consume Mapped Inputs holds a mouse's mapped movement and wheel turns
    /// in the mouse hook, for that mouse alone. Before, the hook looked at
    /// buttons only, so a mouse mapped to a stick turned the stick and moved
    /// the pointer at once, with the switch on.
    ///
    /// <para>Each test hands the apply's collection to the hook the way
    /// ApplyInputHooks does, and feeds the hook's own entry and the Raw Input
    /// reader's own entry. A move's record follows its hook call and a wheel's
    /// comes before it, as Windows orders them.</para>
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class MouseMotionConsumeTests : IDisposable
    {
        private const int Slot = 0;
        private const int WmMouseMove = 0x0200, WmMouseWheel = 0x020A, WmMouseHWheel = 0x020E;
        private const uint Injected = 0x01;
        private static readonly Guid PadGuid = new("88888888-8888-8888-8888-888888888888");
        private static readonly IntPtr Handle = 0x5A110, OtherHandle = 0x5A120, NoDevice = IntPtr.Zero;

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
        private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
        private readonly MappingSet _set = new();
        private readonly List<MacroItem> _macros = new();
        private readonly UserDevice _mouse;

        private long _now = 100_000;
        private int _x = 500, _y = 400;
        private int _pointerMoves;
        private bool _ownWindow;

        public MouseMotionConsumeTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            Array.Clear(SettingsManager.SlotCreated);
            SettingsManager.SlotCreated[Slot] = true;
            Array.Fill(SettingsManager.SlotEnabled, true);
            InputManager.ClearAllShiftRuntime();
            SettingsManager.SlotMappingSets[Slot] = _set;

            MouseMotionConsume.ResetForTests();
            OwnHidOutput.ResetForTests();
            MouseMotionConsume.Clock = () => _now;
            OwnHidOutput.Clock = () => _now;
            MouseMotionConsume.CursorPos = (out int x, out int y) => { (x, y) = (_x, _y); return true; };
            MouseMotionConsume.MoveCursor = (x, y) => { (_x, _y) = (x, y); _pointerMoves++; return true; };
            MouseMotionConsume.OwnWindowInFront = () => _ownWindow;
            foreach (var h in new[] { Handle, OtherHandle }) RawInputListener.SetOwnVirtualDeviceForTests(h, false);

            _mouse = Mouse(Handle);
        }

        public void Dispose()
        {
            InputManager.SetLayerGatedHookRows(Array.Empty<InputManager.HookRowKey>());
            InputManager.SetLayerGatedHookKeys(Array.Empty<InputManager.HookTriggerKey>());
            InputManager.PublishLayerGatedHookKeys(evaluating: false);
            MouseMotionConsume.ResetForTests();
            OwnHidOutput.ResetForTests();
            foreach (var h in new[] { Handle, OtherHandle, NoDevice, RawInputListener.AggregateMouseHandle })
            {
                RawInputListener.ConsumeMouseDelta(h, out _, out _);
                RawInputListener.ConsumeMouseScroll(h);
                RawInputListener.ConsumeMouseScrollH(h);
            }
            foreach (var h in new[] { Handle, OtherHandle }) RawInputListener.SetOwnVirtualDeviceForTests(h, null);
            InputManager.ClearAllShiftRuntime();
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.SlotMappingSets = _sets;
            Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
            Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
        }

        // ── A PC with a mouse ───────────────────────────────────────────

        private static UserDevice Mouse(IntPtr handle)
        {
            var wrapper = new SdlMouseWrapper();
            wrapper.UpdateHandle(handle);
            return Device(InputDeviceType.Mouse, wrapper);
        }

        private static UserDevice Device(int capType, ISdlInputDevice device = null)
        {
            var id = Guid.NewGuid();
            var ud = new UserDevice
            {
                InstanceGuid = id, ProductGuid = id, IsOnline = true,
                ProductName = "Device", InstanceName = "Device", CapType = capType, Device = device,
            };
            SettingsManager.UserDevices.Items.Add(ud);
            var setting = new UserSetting { InstanceGuid = id, ProductGuid = id, MapTo = Slot };
            setting.SetPadSetting(new PadSetting());
            SettingsManager.UserSettings.Items.Add(setting);
            return ud;
        }

        private MappingSource Row(string target, string descriptor, string layer = "Base", Action<MappingSource> with = null)
        {
            var source = new MappingSource { Descriptor = descriptor, DeviceGuid = _mouse.InstanceGuid.ToString() };
            with?.Invoke(source);
            _set.Rows.Add(new MappingRow { Target = target, LayerMask = layer, Sources = new List<MappingSource> { source } });
            return source;
        }

        /// <summary>Both axes on the right stick, as an aim mapping has
        /// them.</summary>
        private void MapMovement(string layer = "Base")
        {
            Row("RightThumbAxisX", "Axis 0", layer);
            Row("RightThumbAxisY", "Axis 1", layer);
        }

        private (HashSet<int> Buttons, ConsumedMouse Mouse) Collect(UserDevice device)
        {
            var keys = new HashSet<int>();
            var buttons = new HashSet<int>();
            var rows = new List<InputManager.HookRowKey>();
            var triggers = new List<InputManager.HookTriggerKey>();
            var mouse = new ConsumedMouse(device);
            InputService.CollectSuppressedInputs(device, keys, buttons, rows, mouse);
            InputService.CollectMacroTriggerKeys(device, slot => slot == Slot ? _macros : null, keys, buttons, triggers, mouse);
            InputManager.SetLayerGatedHookRows(rows.ToArray());
            InputManager.SetLayerGatedHookKeys(triggers.ToArray());
            return (buttons, mouse);
        }

        private ConsumedMouse Apply()
        {
            var (_, mouse) = Collect(_mouse);
            MouseMotionConsume.Mice = (mouse.Always | mouse.OnLayers) == MouseParts.None
                ? null : new[] { mouse };
            InputManager.PublishLayerGatedHookKeys(evaluating: true);
            return mouse;
        }

        private void HoldShift(bool held)
        {
            var st = new CustomInputState();
            st.Buttons[9] = held;
            InputManager.ResolveActiveLayerMask(Slot, _set, st, PadGuid.ToString());
            InputManager.PublishLayerGatedHookKeys(evaluating: true);
        }

        private void Layer(bool inheritUnmapped)
            => _set.ShiftActivators.Add(new ShiftActivator
            {
                DeviceGuid = PadGuid.ToString(),
                Descriptor = "Button 9",
                LayerMask = "Shift",
                LayerName = "Shift",
                Mode = "Hold",
                InheritUnmapped = inheritUnmapped,
            });

        /// <summary>One move as Windows delivers it, to the hook and then to
        /// Raw Input. True when the hook ate it, and the pointer follows when
        /// it did not.</summary>
        private bool Move(IntPtr device, int dx = 3, int dy = 2, uint flags = 0, IntPtr extra = default)
        {
            bool eaten = InputHookManager.HandleMouseMotion(WmMouseMove, _x + dx, _y + dy, 0, extra, flags);
            if (!eaten) { _x += dx; _y += dy; }
            RawInputListener.ApplyMouseRecord(device, 0, 0, 0, dx, dy, (uint)extra);
            _now += 1;
            return eaten;
        }

        /// <summary>The mouse has moved before, and nothing else lately.</summary>
        private void HasMoved(IntPtr device)
        {
            RawInputListener.ApplyMouseRecord(device, 0, 0, 0, 1, 1, 0);
            _now += 1000;
        }

        /// <summary>One turn as Windows delivers it, to Raw Input and then to
        /// the hook.</summary>
        private bool Turn(IntPtr device, int delta, bool sideways = false, uint flags = 0)
        {
            RawInputListener.ApplyMouseRecord(device, 0, (ushort)(sideways ? 0x0800 : 0x0400), (ushort)(short)delta, 0, 0, 0);
            return Message(delta, sideways, flags);
        }

        private static bool Message(int delta, bool sideways = false, uint flags = 0, IntPtr extra = default)
            => InputHookManager.HandleMouseMotion(sideways ? WmMouseHWheel : WmMouseWheel, 0, 0,
                (uint)(ushort)(short)delta << 16, extra, flags);

        // ── What is held ────────────────────────────────────────────────

        [Fact]
        public void MappedMovement_LeavesThePointerStill()
        {
            MapMovement();
            Apply();
            HasMoved(Handle);
            var before = (_x, _y);
            for (int i = 0; i < 20; i++) Assert.True(Move(Handle));
            Assert.Equal(before, (_x, _y));
            Assert.Equal(0, _pointerMoves);
            Assert.False(Turn(Handle, 120));   // the wheel is not mapped
        }

        [Fact]
        public void WithNothingMapped_TheMouseIsLeftAlone()
        {
            Row("ButtonA", "Button 0");
            var mouse = Apply();
            Assert.Equal(MouseParts.None, mouse.Always | mouse.OnLayers);
            HasMoved(Handle);
            Assert.False(Move(Handle));
            Assert.False(Turn(Handle, 120));
        }

        /// <summary>Steering with X leaves the pointer free up and down.</summary>
        [Theory]
        [InlineData("Axis 0", 500, 407)]
        [InlineData("Axis 1", 505, 400)]
        public void OneMappedAxis_IsHeldAlone(string axis, int x, int y)
        {
            Row("LeftThumbAxisX", axis);
            Apply();
            HasMoved(Handle);
            Assert.True(Move(Handle, 5, 7));
            Assert.Equal((x, y), (_x, _y));
            Assert.Equal(1, _pointerMoves);

            // A move along the held axis alone asks for no pointer move.
            Assert.True(axis == "Axis 0" ? Move(Handle, 5, 0) : Move(Handle, 0, 5));
            Assert.Equal(1, _pointerMoves);

            // And where the pointer cannot be moved, the event goes through.
            MouseMotionConsume.MoveCursor = (_, _) => false;
            Assert.False(Move(Handle, 5, 7));
        }

        /// <summary>The recorder saves wheel up on a button as the whole axis
        /// and wheel down as its inverted half.</summary>
        [Fact]
        public void TheWheel_IsHeldByDirection()
        {
            Row("ButtonA", "Axis 2");
            Apply();
            Assert.True(Turn(Handle, 120));
            Assert.False(Turn(Handle, -120));
            Assert.False(Turn(Handle, 120, sideways: true));
            HasMoved(Handle);
            Assert.False(Move(Handle));

            _set.Rows.Clear();
            Row("ButtonA", "Axis 2", with: s => { s.HalfAxis = true; s.Invert = true; });
            Apply();
            Assert.False(Turn(Handle, 120));
            Assert.True(Turn(Handle, -120));
        }

        /// <summary>A stick, a trigger, a mouse axis, a scroll wheel, a MIDI
        /// CC and a touchpad position take the whole wheel. A press takes one
        /// direction of it.</summary>
        [Theory]
        [InlineData("RightThumbAxisY", true)]
        [InlineData("LeftTrigger", true)]
        [InlineData("KbmMouseX", true)]
        [InlineData("KbmScroll", true)]
        [InlineData("MidiCC1", true)]
        [InlineData("RawAxis0", true)]
        [InlineData("TouchpadX1", true)]
        [InlineData("ButtonA", false)]
        [InlineData("DPadUp", false)]
        public void AnOutputWithARange_TakesBothDirectionsOfTheWheel(string target, bool both)
        {
            Row(target, "Axis 2");
            Assert.Equal(both ? MouseParts.UprightWheel : MouseParts.WheelUp, Apply().Always);
        }

        [Theory]
        [InlineData("Axis 0", true, false, false, false, false, MouseParts.MoveX)]
        [InlineData("Axis 0", true, true, true, false, false, MouseParts.MoveX)]
        [InlineData("Axis 1", false, false, false, false, true, MouseParts.MoveY)]
        [InlineData("Axis 2", true, false, false, false, false, MouseParts.WheelUp)]
        [InlineData("Axis 2", true, false, true, false, false, MouseParts.WheelDown)]
        [InlineData("Axis 2", true, true, false, false, false, MouseParts.WheelUp)]
        [InlineData("Axis 2", true, true, true, false, false, MouseParts.WheelDown)]
        [InlineData("Axis 2", true, true, false, true, false, MouseParts.UprightWheel)]
        [InlineData("Axis 2", false, false, false, false, false, MouseParts.UprightWheel)]
        [InlineData("Axis 2", false, true, false, false, false, MouseParts.WheelUp)]
        [InlineData("Axis 2", false, false, false, false, true, MouseParts.None)]
        [InlineData("Axis 3", false, false, false, false, false, MouseParts.None)]
        [InlineData("Between 10 80 11 Axis 2", false, false, false, false, false, MouseParts.WheelDown)]
        [InlineData("Between 10 80 10 Axis 2", false, false, false, false, false, MouseParts.WheelUp)]
        [InlineData("Mouse Travel X", false, false, false, false, false, MouseParts.MoveX)]
        [InlineData("Mouse Travel Y", true, false, false, false, false, MouseParts.MoveY)]
        [InlineData("Wheel Travel", false, false, false, false, false, MouseParts.UprightWheel)]
        [InlineData("Wheel Travel Sideways", false, false, false, false, false, MouseParts.SidewaysWheel)]
        [InlineData("Mouse Position X", false, false, false, false, false, MouseParts.None)]
        [InlineData("Mouse Gesture Up", true, false, false, false, false, MouseParts.None)]
        [InlineData("Gamepad LeftStickX", false, false, false, false, false, MouseParts.None)]
        [InlineData("Button 0", true, false, false, false, false, MouseParts.None)]
        [InlineData("", true, false, false, false, false, MouseParts.None)]
        [InlineData(null, true, false, false, false, false, MouseParts.None)]
        public void ARead_TakesTheseParts(string descriptor, bool press, bool half, bool invert, bool both, bool anyDevice, MouseParts parts)
            => Assert.Equal(parts, MouseMotionConsume.PartsRead(descriptor, press, half, invert, both, anyDevice));

        /// <summary>A gate, a second gate and an Invert on Hold modifier can
        /// be a wheel turn. The up and down keys of an Incremental row read
        /// buttons only, so an axis there is nobody's input.</summary>
        [Fact]
        public void TheOtherInputsOfASource_CountByWhatTheyRead()
        {
            Row("ButtonA", "Button 0", with: s => { s.GateDescriptor = "Axis 2"; s.Gate2Descriptor = "Between 10 80 11 Axis 2"; });
            Assert.Equal(MouseParts.UprightWheel, Apply().Always);

            _set.Rows.Clear();
            Row("LeftThumbAxisX", "Button 0", with: s => { s.Kind = "InvertOnHold"; s.ParamModifier = "Axis 2"; s.ParamModifierDeviceGuid = s.DeviceGuid; });
            Assert.Equal(MouseParts.WheelUp, Apply().Always);

            _set.Rows.Clear();
            Row("LeftThumbAxisX", "Axis 0", with: s =>
            {
                s.Kind = "Incremental";
                (s.ParamUp, s.ParamDown) = ("Axis 2", "Axis 2");
                s.ParamUpDeviceGuid = s.ParamDownDeviceGuid = s.DeviceGuid;
            });
            Assert.Equal(MouseParts.None, Apply().Always);

            // A steering kind reads its second axis too.
            _set.Rows.Clear();
            Row("LeftThumbAxisX", "Axis 0", with: s => { s.Kind = "WindingStick"; s.ParamYDescriptor = "Axis 1"; });
            Assert.Equal(MouseParts.Movement, Apply().Always);
        }

        /// <summary>A row for any device reads a mouse's movement and never
        /// its wheel. A row of another device reads neither.</summary>
        [Fact]
        public void ARowForAnotherDevice_HoldsNothing()
        {
            Row("RightThumbAxisX", "Axis 0", with: s => s.DeviceGuid = "");
            Row("RightThumbAxisY", "Axis 2", with: s => s.DeviceGuid = "");
            Assert.Equal(MouseParts.MoveX, Apply().Always);

            _set.Rows.Clear();
            Row("RightThumbAxisX", "Axis 0", with: s => s.DeviceGuid = Guid.NewGuid().ToString());
            Assert.Equal(MouseParts.None, Apply().Always);
        }

        /// <summary>Every input the pickers offer for a mouse is a button, is
        /// held, or stands here with its reason to pass. A new one fails
        /// until it has its place.</summary>
        [Fact]
        public void EveryInputOfferedForAMouse_IsHeldOrHasItsReason()
        {
            _mouse.CapAxeCount = 3;
            _mouse.CapButtonCount = 5;
            _mouse.DeviceObjects = _mouse.Device.GetDeviceObjects();
            var offered = MappingDisplayResolver.BuildInputChoices(_mouse).Select(c => c.Descriptor)
                .Where(d => !string.IsNullOrEmpty(d)).ToList();
            Assert.Contains("Axis 0", offered);
            Assert.Contains("Button 0", offered);
            foreach (string input in offered)
            {
                if (input.StartsWith("Button ", StringComparison.Ordinal)) continue;
                // They follow the pointer, which has to move for them.
                if (input is "Mouse Position X" or "Mouse Position Y"
                    || input.StartsWith("Mouse Gesture ", StringComparison.Ordinal)) continue;
                Assert.True(MouseMotionConsume.PartsRead(input, press: false) != MouseParts.None,
                    $"{input} is offered for a mouse, and Consume Mapped Inputs neither holds it nor says why.");
            }
        }

        // ── When ────────────────────────────────────────────────────────

        /// <summary>A mouse mapped on a layer moves the pointer until that
        /// layer is engaged, and a layer that replaces Base gives a Base
        /// mapping's mouse back.</summary>
        [Fact]
        public void ALayersMovement_IsHeldOnlyWhileTheLayerIsEngaged()
        {
            Layer(inheritUnmapped: false);
            MapMovement("Shift");
            Row("ButtonA", "Axis 2");
            Assert.Equal(MouseParts.None, Apply().Always);

            HoldShift(false);
            HasMoved(Handle);
            Assert.False(Move(Handle));
            Assert.True(Turn(Handle, 120));

            HoldShift(true);
            Assert.True(Move(Handle));
            Assert.False(Turn(Handle, 120));

            HoldShift(false);
            Assert.False(Move(Handle));
            Assert.True(Turn(Handle, 120));
        }

        [Fact]
        public void WithNothingEvaluated_NothingIsHeld()
        {
            Layer(inheritUnmapped: false);
            MapMovement();
            Row("ButtonA", "Axis 2", "Shift");
            Apply();
            HasMoved(Handle);
            Assert.True(Move(Handle));
            InputManager.PublishLayerGatedHookKeys(evaluating: false);
            Assert.False(Move(Handle));
            InputManager.PublishLayerGatedHookKeys(evaluating: true);
            Assert.True(Move(Handle));
        }

        /// <summary>A controller switched off sends nothing, so its keys, its
        /// buttons and the mouse are given back, and so is what its macros
        /// held, since they rest. One that can turn a controller on again goes
        /// on running and keeps its trigger.</summary>
        [Fact]
        public void ASwitchedOffController_HoldsOnlyWhatItsMacrosActOn()
        {
            MapMovement();
            Row("ButtonA", "Button 0");
            Macro(null, e => e.RawButton = 3);
            Macro(null, e => { e.SourceDescriptor = "Axis 2"; e.HalfAxis = true; e.Invert = true; });
            Macro(null, e => { e.SourceDescriptor = "Axis 2"; e.HalfAxis = true; }).Actions
                .Add(new MacroAction { Type = MacroActionType.Delay });
            Macro(null, e => e.RawButton = 4).Actions
                .Add(new MacroAction { Type = MacroActionType.ProfileShortcut, ProfileShortcutMode = SwitchProfileMode.ToggleVCsDisabled });
            var (buttons, mouse) = Collect(_mouse);
            Assert.Equal(new[] { 0, 3, 4 }, buttons.Order());
            Assert.Equal(MouseParts.Movement | MouseParts.UprightWheel, mouse.Always);

            SettingsManager.SlotEnabled[Slot] = false;
            (buttons, mouse) = Collect(_mouse);
            Assert.Equal(new[] { 4 }, buttons);
            Assert.Equal(MouseParts.None, mouse.Always);
        }

        /// <summary>A Mouse Position mapping reads the pointer, so the
        /// pointer moves while one is live. The wheel is no part of
        /// it.</summary>
        [Fact]
        public void ALivePointerMapping_KeepsThePointerMoving()
        {
            MapMovement();
            Row("ButtonA", "Axis 2");
            Apply();
            HasMoved(Handle);
            Assert.True(Move(Handle));

            using (var cursor = new CursorControlService())
            {
                InputManager.PublishLayerGatedHookKeys(evaluating: true);
                Assert.True(Move(Handle));
                SourceCoercion.MouseCursorProvider();
                InputManager.PublishLayerGatedHookKeys(evaluating: true);
                Assert.False(Move(Handle));
                Assert.True(Turn(Handle, 120));
            }
            InputManager.PublishLayerGatedHookKeys(evaluating: true);
            Assert.True(Move(Handle));
        }

        /// <summary>The switch is turned off with the mouse it holds.</summary>
        [Fact]
        public void WithPadForgeInFront_TheMouseWorks()
        {
            MapMovement();
            Row("ButtonA", "Axis 2");
            Apply();
            HasMoved(Handle);
            _ownWindow = true;
            Assert.False(Move(Handle));
            Assert.False(Turn(Handle, 120));
            _ownWindow = false;
            Assert.True(Move(Handle));
            Assert.True(Turn(Handle, 120));
        }

        // ── Whose movement ──────────────────────────────────────────────

        /// <summary>A second mouse keeps the pointer. Its first move after
        /// the mapped one can be lost, since the hook is told no device.
        /// While both move, both pass.</summary>
        [Fact]
        public void AnotherMouse_KeepsThePointer()
        {
            MapMovement();
            Apply();
            HasMoved(Handle);
            Assert.True(Move(Handle));

            Move(OtherHandle);
            for (int i = 0; i < 20; i++) Assert.False(Move(OtherHandle));
            for (int i = 0; i < 20; i++)
            {
                Assert.False(Move(Handle));
                Assert.False(Move(OtherHandle));
            }

            _now += 1000;
            Move(Handle);
            _now += 1000;
            for (int i = 0; i < 20; i++) Assert.True(Move(Handle));
        }

        /// <summary>A mouse that moves on while a layer takes it is held at
        /// once: its own moves from before are not another mouse's.</summary>
        [Fact]
        public void ALayerTakesAMovingMouse_AtOnce()
        {
            Layer(inheritUnmapped: true);
            MapMovement("Shift");
            Apply();
            HoldShift(false);
            for (int i = 0; i < 5; i++) Assert.False(Move(Handle));
            HoldShift(true);
            Assert.True(Move(Handle));
        }

        [Fact]
        public void AMoveNoMouseIsKnownFor_Passes()
        {
            MapMovement();
            Apply();
            Assert.False(Move(Handle));
            Assert.True(Move(Handle));
        }

        /// <summary>Remote control sends absolute positions, which PadForge
        /// does not map.</summary>
        [Fact]
        public void AbsoluteMovement_Passes()
        {
            MapMovement();
            Apply();
            HasMoved(Handle);
            RawInputListener.ApplyMouseRecord(NoDevice, 1, 0, 0, 30000, 20000, 0);
            Assert.False(InputHookManager.HandleMouseMotion(WmMouseMove, 700, 300, 0, IntPtr.Zero, Injected));
            Assert.False(InputHookManager.HandleMouseMotion(WmMouseMove, 700, 300, 0, IntPtr.Zero, 0));
        }

        /// <summary>Another program's movement has no device in Raw Input. A
        /// precision touchpad's has none either, and PadForge then reads
        /// those records as the mouse.</summary>
        [Fact]
        public void MovementWithNoDevice_IsHeldOnlyWhereItIsReadAsTheMouse()
        {
            MapMovement();
            Apply();
            HasMoved(Handle);
            Assert.False(InputHookManager.HandleMouseMotion(WmMouseMove, _x + 3, _y, 0, IntPtr.Zero, Injected));
            HasMoved(NoDevice);
            Assert.False(Move(NoDevice, flags: Injected));
            Assert.False(Move(NoDevice));

            ((SdlMouseWrapper)_mouse.Device).UpdateHandle(NoDevice);
            _now += 1000;
            Assert.True(Move(NoDevice, flags: Injected));
            Assert.True(Move(NoDevice));
        }

        [Fact]
        public void TheMergedMouse_IsEveryMouse()
        {
            ((SdlMouseWrapper)_mouse.Device).UpdateHandle(RawInputListener.AggregateMouseHandle);
            MapMovement();
            Row("ButtonA", "Axis 2");
            Apply();
            HasMoved(Handle);
            Assert.True(Move(Handle));
            Assert.True(Move(OtherHandle));
            Assert.True(Move(OtherHandle));
            Assert.True(Turn(OtherHandle, 120));
        }

        /// <summary>A mouse Windows never gets, such as one shared by another
        /// PC, holds nothing here.</summary>
        [Fact]
        public void AMouseThatMovesNoPointerHere_HoldsNothing()
        {
            _mouse.Device = null;
            MapMovement();
            Row("ButtonA", "Axis 2");
            Apply();
            HasMoved(Handle);
            Assert.False(Move(Handle));
            Assert.False(Turn(Handle, 120));
            _now += 1000;
            Assert.False(Message(120));
        }

        // ── Whose wheel ─────────────────────────────────────────────────

        [Fact]
        public void AnotherMousesWheel_Scrolls()
        {
            Row("ButtonA", "Axis 2");
            Apply();
            Assert.True(Turn(Handle, 120));
            Assert.False(Turn(OtherHandle, 120));
            Assert.True(Turn(Handle, 120));
        }

        /// <summary>The record tells the direction, since Windows can reverse
        /// the one in the message.</summary>
        [Fact]
        public void AReversedWheelMessage_IsReadByItsRecord()
        {
            Row("ButtonA", "Axis 2");
            Apply();
            RawInputListener.ApplyMouseRecord(Handle, 0, 0x0400, 120, 0, 0, 0);
            Assert.True(Message(-120));
            RawInputListener.ApplyMouseRecord(Handle, 0, 0x0400, unchecked((ushort)(short)-120), 0, 0, 0);
            Assert.False(Message(120));
        }

        /// <summary>The first turn after a rest can reach the hook before the
        /// reader has woken for its record. The hook waits for it, so another
        /// mouse's turn is not taken for the held one's.</summary>
        [Fact]
        public void ATurnWhoseRecordIsLate_IsItsOwnMouses()
        {
            Row("ButtonA", "Axis 2");
            Apply();
            Assert.True(Turn(Handle, 120));
            _now += 1000;
            bool late = true;
            MouseMotionConsume.Clock = () =>
            {
                if (late)
                {
                    late = false;
                    RawInputListener.ApplyMouseRecord(OtherHandle, 0, 0x0400, 120, 0, 0, 0);
                }
                return _now;
            };
            Assert.False(Message(120));
            Assert.False(late);
        }

        /// <summary>A turn just after a held one finds that one's record
        /// still fresh and its own on the way. It is judged by its own, the
        /// other way or another mouse's.</summary>
        [Theory]
        [InlineData(false, -120)]
        [InlineData(true, 120)]
        public void ATurnJustAfterAHeldOne_IsJudgedByItsOwnRecord(bool otherMouse, int delta)
        {
            Row("ButtonA", "Axis 2");
            Apply();
            Assert.True(Turn(Handle, 120));
            _now += 30;
            bool late = true;
            MouseMotionConsume.Clock = () =>
            {
                if (late)
                {
                    late = false;
                    RawInputListener.ApplyMouseRecord(otherMouse ? OtherHandle : Handle, 0, 0x0400, (ushort)(short)delta, 0, 0, 0);
                }
                return _now;
            };
            Assert.False(Message(delta));
            Assert.False(late);
        }

        /// <summary>With no record of its own in time, a turn goes by the last
        /// one while that is fresh.</summary>
        [Fact]
        public void ATurnWithNoRecordOfItsOwn_GoesByTheLast()
        {
            Row("ButtonA", "Axis 2");
            Apply();
            Assert.False(Turn(OtherHandle, 120));
            _now += 30;
            Assert.False(Message(120));
            _now += 1000;
            Assert.True(Message(120));
        }

        /// <summary>With no record in time, a mapped turn is held on every
        /// mouse, as a mapped button is. Another program's turn is not.</summary>
        [Fact]
        public void AWheelMessageWithNoRecord_IsReadByItself()
        {
            Row("ButtonA", "Axis 2");
            Apply();
            Assert.True(Message(120));
            Assert.False(Message(-120));
            Assert.False(Message(120, sideways: true));
            Assert.False(Message(120, flags: Injected));
        }

        // ── What is never held ──────────────────────────────────────────

        [Fact]
        public void PadForgesOwnSentOutput_Passes()
        {
            MapMovement();
            Row("ButtonA", "Axis 2");
            Apply();
            HasMoved(Handle);
            Assert.False(Move(Handle, flags: Injected, extra: InputHookManager.OutputTag));
            Assert.False(Message(120, flags: Injected, extra: InputHookManager.OutputTag));
            Assert.True(Move(Handle));
        }

        /// <summary>PadForge's virtual mouse carries no tag. Each movement or
        /// turn it sends lets one event through, in its own direction, for a
        /// tenth of a second.</summary>
        [Fact]
        public void PadForgesOwnVirtualMouse_Passes()
        {
            MapMovement();
            Row("ButtonA", "Axis 2");
            Apply();
            HasMoved(Handle);

            OwnHidOutput.NoteMotion(4, 0, 1, 0);
            Assert.True(Move(Handle, -4, 0));    // the mouse, the other way
            Assert.False(Move(Handle, 4, 0));    // the virtual mouse
            Assert.True(Move(Handle, 4, 0));     // the mouse
            Assert.False(Message(120));
            Assert.True(Message(120));

            OwnHidOutput.NoteMotion(4, 0, 0, 0);
            _now += OwnHidOutput.MotionWindowMs + 1;
            Assert.True(Move(Handle, 4, 0));

            // Nothing is recorded while no mouse is held.
            MouseMotionConsume.Mice = null;
            OwnHidOutput.NoteMotion(4, 0, 1, 1);
            Assert.False(OwnHidOutput.AwaitsMotion);
        }

        /// <summary>A pen and a finger move the pointer with messages that
        /// carry Windows' signature.</summary>
        [Theory]
        [InlineData(0xFF515701)]
        [InlineData(0xFF515780)]
        public void APenAndAFinger_Pass(uint signature)
        {
            MapMovement();
            Apply();
            HasMoved(Handle);
            Assert.False(InputHookManager.HandleMouseMotion(WmMouseMove, 700, 300, 0, (IntPtr)(long)signature, 0));
            Assert.False(InputHookManager.HandleMouseMotion(WmMouseMove, 700, 300, 0, (IntPtr)(int)signature, 0));
            Assert.True(Move(Handle));
        }

        // ── Macros ──────────────────────────────────────────────────────

        private MacroItem Macro(string layer, Action<MacroItem.TriggerInputEntry> trigger)
        {
            var entry = new MacroItem.TriggerInputEntry { DeviceGuid = _mouse.InstanceGuid };
            trigger(entry);
            var macro = new MacroItem { PadIndex = Slot, LayerMask = layer };
            macro.SetTriggerInputEntries(new List<MacroItem.TriggerInputEntry> { entry });
            _macros.Add(macro);
            return macro;
        }

        /// <summary>The editor and an import save a wheel trigger in two
        /// forms.</summary>
        [Fact]
        public void AWheelMacrosTurn_IsHeld()
        {
            Macro(null, e => { e.AxisTarget = MacroAxisTarget.LeftTrigger; e.HalfAxis = true; });
            Assert.Equal(MouseParts.WheelUp, Apply().Always);
            Assert.True(Turn(Handle, 120));
            Assert.False(Turn(Handle, -120));

            _macros.Clear();
            Macro(null, e => { e.SourceDescriptor = "Axis 2"; e.HalfAxis = true; e.Invert = true; });
            Assert.Equal(MouseParts.WheelDown, Apply().Always);

            _macros.Clear();
            Macro(null, e => e.SourceDescriptor = "Between 10 80 11 Axis 2");
            Assert.Equal(MouseParts.WheelDown, Apply().Always);
        }

        [Fact]
        public void ALayerMacrosTurn_IsHeldOnlyWhileTheLayerIsEngaged()
        {
            Layer(inheritUnmapped: false);
            Macro("Shift", e => { e.AxisTarget = MacroAxisTarget.LeftTrigger; e.HalfAxis = true; });
            Assert.Equal(MouseParts.None, Apply().Always);
            HoldShift(false);
            Assert.False(Turn(Handle, 120));
            HoldShift(true);
            Assert.True(Turn(Handle, 120));
            HoldShift(false);
            Assert.False(Turn(Handle, 120));
        }

        /// <summary>A macro with nothing to do holds its trigger back and
        /// does no more, which is how an import keeps movement its file unmaps
        /// from Windows. An axis is held whole.</summary>
        [Fact]
        public void AnEmptyMacroOnMovement_HoldsTheAxis()
        {
            var macro = Macro(null, e => e.SourceDescriptor = "Axis 0");
            Assert.Equal(MouseParts.MoveX, Apply().Always);
            macro.Actions.Add(new MacroAction { Type = MacroActionType.Delay });
            Assert.Equal(MouseParts.None, Apply().Always);

            _macros.Clear();
            Macro(null, e => { e.AxisTarget = MacroAxisTarget.LeftStickY; e.HalfAxis = true; });
            Assert.Equal(MouseParts.MoveY, Apply().Always);
        }

        /// <summary>A macro that does something on movement watches the
        /// pointer, and a trigger of several inputs is left alone as a chord
        /// of keys is.</summary>
        [Fact]
        public void TheseMacroTriggers_HoldNothing()
        {
            static void Wheel(MacroItem.TriggerInputEntry e) { e.AxisTarget = MacroAxisTarget.LeftTrigger; e.HalfAxis = true; }
            static void Acts(MacroItem macro) => macro.Actions.Add(new MacroAction { Type = MacroActionType.Delay });

            Acts(Macro(null, e => { e.AxisTarget = MacroAxisTarget.LeftStickX; e.HalfAxis = true; }));
            Acts(Macro(null, e => e.SourceDescriptor = "Axis 1"));
            Macro(null, e => e.SourceDescriptor = SourceCoercion.WheelTravelDescriptor);
            Macro(null, e => { Wheel(e); e.DeviceGuid = Guid.NewGuid(); });
            Macro(null, Wheel).ConsumeTriggerButtons = false;
            Macro(null, Wheel).IsEnabled = false;
            Macro(null, Wheel).TriggerMode = MacroTriggerMode.Always;
            var chord = Macro(null, Wheel);
            chord.SetTriggerInputEntries(chord.GetTriggerInputEntries()
                .Append(new MacroItem.TriggerInputEntry { DeviceGuid = _mouse.InstanceGuid, RawButton = 0 }).ToList());
            Assert.Equal(MouseParts.None, Apply().Always);
        }

        // ── The apply ───────────────────────────────────────────────────

        /// <summary>The app's own apply on a mouse with its movement mapped,
        /// and what stands after it and after the teardown. No hook starts in
        /// the test host.</summary>
        private void ApplyTheApp(Action<ConsumedMouse[], bool> applied)
        {
            Assert.True(InputHookManager.DesktopInputOffLimits);
            Assert.True(HidHideController.SeamsOnlyForTest);
            var vm = new MainViewModel();
            vm.Settings.EnableInputHiding = true;
            var service = new InputService(vm);
            var manager = typeof(InputService).GetField("_hookManager", BindingFlags.Instance | BindingFlags.NonPublic);
            try
            {
                service.ApplyDeviceHiding();
                applied(MouseMotionConsume.Mice, manager.GetValue(service) != null);
            }
            finally { service.RemoveDeviceHiding(keepCloaks: true); }
            Assert.Empty(MouseMotionConsume.Mice);
            Assert.Null(manager.GetValue(service));
        }

        /// <summary>A mouse with only its movement mapped needs the hooks as
        /// much as one with a mapped button, on a layer too, and the teardown
        /// gives the mouse back.</summary>
        [Theory]
        [InlineData("Base")]
        [InlineData("Shift")]
        public void MappedMovementAlone_InstallsTheHooks(string layer)
        {
            Layer(inheritUnmapped: true);
            MapMovement(layer);
            _mouse.ConsumeInputEnabled = true;
            ApplyTheApp((mice, hooks) =>
            {
                var mouse = Assert.Single(mice);
                Assert.Equal(MouseParts.Movement, layer == "Base" ? mouse.Always : mouse.OnLayers);
                Assert.True(hooks);
            });
        }

        /// <summary>A mouse with the switch off keeps its movement. One that
        /// PadForge reads over its own driver sends the hook nothing, and
        /// holding its movement there would hold another mouse's.</summary>
        [Theory]
        [InlineData(false, null)]
        [InlineData(true, @"\\?\usb#vid_046d&pid_c54d&mi_01#8&340f50e3&0&0001#{fd826c66-3556-4845-9436-0fe7580ded02}")]
        public void AMouseTheHookIsNotFor_InstallsNone(bool consume, string path)
        {
            MapMovement();
            _mouse.ConsumeInputEnabled = consume;
            _mouse.DevicePath = path;
            Assert.Equal(path != null, InputService.ServedByPadForgeDriver(_mouse));
            ApplyTheApp((mice, hooks) =>
            {
                Assert.Empty(mice);
                Assert.False(hooks);
            });
        }
    }
}
