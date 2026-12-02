using System;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Opens With through the real runtime (#603): a device's state goes into
    /// <see cref="InputManager.UpdateMenuContexts"/>, and the overlay snapshot
    /// and the fired cells come out. Two buttons held together open a Radial
    /// Ring, the stick alone never does and only steers, While Held closes the
    /// ring and fires on the release, On Press toggles it and Touch Release
    /// fires on a re-center while it stays open, a layer gates it, an edit to
    /// Opens With fires nothing, two controllers of one slot can hold the two
    /// buttons, and a hotbar's Show or Hide takes two held together. The
    /// fixture is MenuLayerGateRuntimeTests', whose stay-open path Opens With
    /// drives.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class MenuOpenerRuntimeTests : IDisposable
    {
        private static readonly Guid DevA = new("cccccccc-3333-3333-3333-333333333333");
        private static readonly Guid DevB = new("dddddddd-4444-4444-4444-444444444444");

        private readonly DeviceCollection _savedDevices;
        private readonly SettingsCollection _savedSettings;
        private readonly MappingSet[] _savedSets;
        private readonly Func<int, string, int, int, bool> _savedMenuProvider;

        /// <summary>The menu runtime's clock, held, as in
        /// MenuLayerGateRuntimeTests: a commit lives 100 ms on it.</summary>
        private long _now = 10_000;

        public MenuOpenerRuntimeTests()
        {
            _savedDevices = SettingsManager.UserDevices;
            _savedSettings = SettingsManager.UserSettings;
            _savedSets = (MappingSet[])SettingsManager.SlotMappingSets.Clone();
            _savedMenuProvider = PadForge.Engine.Common.Mapping.SourceCoercion.MenuItemFiredProvider;
            MenuClock.Source = () => _now;
        }

        public void Dispose()
        {
            MenuClock.Source = null;
            SettingsManager.UserDevices = _savedDevices;
            SettingsManager.UserSettings = _savedSettings;
            for (int i = 0; i < _savedSets.Length; i++)
                SettingsManager.SlotMappingSets[i] = _savedSets[i];
            PadForge.Engine.Common.Mapping.SourceCoercion.MenuItemFiredProvider = _savedMenuProvider;
            InputManager.ClearAllShiftRuntime();
            InputManager.ClearSourceKindRuntime();
        }

        private static InputManager WiredManager()
        {
            var im = new InputManager();
            PadForge.Engine.Common.Mapping.SourceCoercion.MenuItemFiredProvider =
                (slot, guid, menuId, item) => im.IsMenuItemFired(slot, guid, menuId, item);
            return im;
        }

        /// <summary>A 4-cell ring on the right stick with no center, opened by
        /// Button 4 and Button 5 held together on pad A.</summary>
        private static MenuDefinitionEntry ArrangeRing(KeyboardOpenPress press, MenuFireType fire, string layer = "")
        {
            InputManager.ClearAllShiftRuntime();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();

            var set = new MappingSet();
            if (layer.Length > 0)
                set.ShiftActivators.Add(new ShiftActivator
                {
                    LayerMask = layer, LayerName = "Menus", Descriptor = "Gamepad Back", Mode = "Hold",
                });
            var def = new MenuDefinitionEntry
            {
                MenuId = 1, Kind = MenuKind.Radial, CellCount = 4, HasCenter = false,
                HostDescriptor = "Gamepad RightStick", LayerMask = layer, FireType = fire,
                EngageDeadzonePercent = 25, OpenPress = press,
            };
            KeyboardMenuDefaults.SetOpenInput(def, new KeyboardInput("Button 4", DevA.ToString(), "Button 5", DevA.ToString()));
            for (int i = 0; i <= 4; i++)
                def.Items.Add(new MenuItemDefinition { Index = i, VirtualKey = 0x41 + i });
            set.Menus.Add(def);
            SettingsManager.SlotMappingSets[0] = set;
            return def;
        }

        private static (UserDevice ud, CustomInputState st) AddPad(Guid guid)
        {
            var st = new CustomInputState();
            st.Axis[3] = 32768;
            st.Axis[4] = 32768;
            var ud = new UserDevice
            {
                InstanceGuid = guid,
                CapType = InputDeviceType.Gamepad,
                CapButtonCount = 16,
                IsOnline = true,
                InputState = st,
            };
            lock (SettingsManager.UserDevices.SyncRoot)
                SettingsManager.UserDevices.Items.Add(ud);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = guid, MapTo = 0 });
            return (ud, st);
        }

        /// <summary>One poll of pad A: the two buttons, and the right stick at
        /// rest or pushed full right, which is ring cell 2.</summary>
        private void Tick(InputManager im, UserDevice ud, CustomInputState st, bool b4, bool b5, bool push)
        {
            st.Buttons[4] = b4;
            st.Buttons[5] = b5;
            st.Axis[3] = push ? 65535 : 32768;
            st.Axis[4] = 32768;
            im.UpdateMenuContexts(ud, st);
            _now += 5;
        }

        private static bool Fired(InputManager im, int index) => im.IsMenuItemFired(0, null, 1, index);

        [Fact]
        public void TwoButtonsOpenTheRing_TheStickAloneNeverDoes_AndWhileHeldFiresOnRelease()
        {
            ArrangeRing(KeyboardOpenPress.WhileHeld, MenuFireType.TouchRelease);
            var im = WiredManager();
            var (ud, st) = AddPad(DevA);

            Tick(im, ud, st, false, false, false);
            Tick(im, ud, st, false, false, true);
            Assert.Null(im.ActiveMenuOverlay);
            Assert.False(Fired(im, 2));

            Tick(im, ud, st, false, false, false);
            Tick(im, ud, st, true, false, false);
            Assert.Null(im.ActiveMenuOverlay);

            Tick(im, ud, st, true, true, false);
            Assert.NotNull(im.ActiveMenuOverlay);
            Assert.Equal(-1, im.ActiveMenuOverlay.HoveredIndex);

            Tick(im, ud, st, true, true, true);
            Assert.Equal(2, im.ActiveMenuOverlay.HoveredIndex);
            Assert.False(Fired(im, 2));

            // Let go of the two with the stick still pushed: the ring closes
            // and fires the cell it pointed at.
            Tick(im, ud, st, false, false, true);
            Assert.Null(im.ActiveMenuOverlay);
            Assert.True(Fired(im, 2));
        }

        [Fact]
        public void OnPress_TogglesTheRing_AndTouchReleaseFiresOnARecenterWhileItStaysOpen()
        {
            ArrangeRing(KeyboardOpenPress.Press, MenuFireType.TouchRelease);
            var im = WiredManager();
            var (ud, st) = AddPad(DevA);

            Tick(im, ud, st, false, false, false);
            Tick(im, ud, st, true, true, false);
            Tick(im, ud, st, false, false, false);
            Assert.NotNull(im.ActiveMenuOverlay);

            Tick(im, ud, st, false, false, true);
            Assert.Equal(2, im.ActiveMenuOverlay.HoveredIndex);
            Tick(im, ud, st, false, false, false);
            Assert.True(Fired(im, 2));
            Assert.NotNull(im.ActiveMenuOverlay);

            _now += 200;
            Tick(im, ud, st, true, true, false);
            Assert.Null(im.ActiveMenuOverlay);
            Tick(im, ud, st, false, false, false);
            Assert.Null(im.ActiveMenuOverlay);
        }

        [Fact]
        public void TwoButtonsHeldAtTheFirstRead_WaitForTheirRelease()
        {
            ArrangeRing(KeyboardOpenPress.WhileHeld, MenuFireType.Always);
            var im = WiredManager();
            var (ud, st) = AddPad(DevA);

            Tick(im, ud, st, true, true, false);
            Tick(im, ud, st, true, true, false);
            Assert.Null(im.ActiveMenuOverlay);
            Tick(im, ud, st, false, false, false);
            Tick(im, ud, st, true, true, false);
            Assert.NotNull(im.ActiveMenuOverlay);
        }

        [Fact]
        public void ARingOnALayer_OpensOnlyInIt_AndLeavingTheLayerClosesIt()
        {
            ArrangeRing(KeyboardOpenPress.Press, MenuFireType.Always, layer: "L1");
            var im = WiredManager();
            var (ud, st) = AddPad(DevA);

            Tick(im, ud, st, false, false, false);
            Tick(im, ud, st, true, true, false);
            Tick(im, ud, st, false, false, false);
            Assert.Null(im.ActiveMenuOverlay);

            InputManager.ApplyMacroLayerSwitch(0, "L1");
            Tick(im, ud, st, true, true, false);
            Tick(im, ud, st, false, false, false);
            Assert.NotNull(im.ActiveMenuOverlay);

            InputManager.ApplyMacroLayerSwitch(0, "");
            Tick(im, ud, st, false, false, false);
            Assert.Null(im.ActiveMenuOverlay);
        }

        [Fact]
        public void AnEditToOpensWith_ClosesTheRing_AndFiresNothing()
        {
            var def = ArrangeRing(KeyboardOpenPress.WhileHeld, MenuFireType.TouchRelease);
            var im = WiredManager();
            var (ud, st) = AddPad(DevA);

            Tick(im, ud, st, false, false, false);
            Tick(im, ud, st, true, true, false);
            Tick(im, ud, st, true, true, true);
            Assert.Equal(2, im.ActiveMenuOverlay.HoveredIndex);

            KeyboardMenuDefaults.SetOpenInput(def, new KeyboardInput("Button 6", DevA.ToString(), "Button 7", DevA.ToString()));
            Tick(im, ud, st, true, true, true);
            Assert.Null(im.ActiveMenuOverlay);
            Assert.False(Fired(im, 2));
        }

        [Fact]
        public void TwoButtonsOnTwoControllersOfTheSlot_OpenTheRingTogether()
        {
            var def = ArrangeRing(KeyboardOpenPress.WhileHeld, MenuFireType.Always);
            KeyboardMenuDefaults.SetOpenInput(def, new KeyboardInput("Button 4", DevA.ToString(), "Button 5", DevB.ToString()));
            var im = WiredManager();
            var (udA, stA) = AddPad(DevA);
            var (udB, stB) = AddPad(DevB);
            void Both()
            {
                im.UpdateMenuContexts(udA, stA);
                im.UpdateMenuContexts(udB, stB);
                _now += 5;
            }

            Both();
            stA.Buttons[4] = true;
            Both();
            Assert.Null(im.ActiveMenuOverlay);
            stB.Buttons[5] = true;
            Both();
            Assert.NotNull(im.ActiveMenuOverlay);
            stA.Buttons[4] = false;
            Both();
            Assert.Null(im.ActiveMenuOverlay);
        }

        /// <summary>An "(Any Device)" Opens With on a slot with two
        /// controllers is one press for the ring, as the Keyboard menu's is: a
        /// press on either pad opens it and a press on either closes it, the
        /// ring stays closed after, and a combination's two inputs may be held
        /// on the two pads.</summary>
        [Fact]
        public void AnAnyDeviceOpensWith_OnTwoControllersOfTheSlot_IsOnePressForTheRing()
        {
            var def = ArrangeRing(KeyboardOpenPress.Press, MenuFireType.Always);
            KeyboardMenuDefaults.SetOpenInput(def, new KeyboardInput("Button 4"));
            var im = WiredManager();
            var (udA, stA) = AddPad(DevA);
            var (udB, stB) = AddPad(DevB);
            void Both(int polls = 1)
            {
                for (int i = 0; i < polls; i++)
                {
                    im.UpdateMenuContexts(udA, stA);
                    im.UpdateMenuContexts(udB, stB);
                    _now += 5;
                }
            }

            // A press held when pad B is first read waits for its release,
            // as each pad's own first read did.
            stB.Buttons[4] = true;
            Both(2);
            Assert.Null(im.ActiveMenuOverlay);
            stB.Buttons[4] = false;
            Both();
            Assert.Null(im.ActiveMenuOverlay);

            stA.Buttons[4] = true;
            Both();
            stA.Buttons[4] = false;
            Both();
            Assert.NotNull(im.ActiveMenuOverlay);
            stB.Buttons[4] = true;
            Both();
            stB.Buttons[4] = false;
            Both();
            Assert.Null(im.ActiveMenuOverlay);
            // Past the time a context nobody ticks stays credible.
            Both(60);
            Assert.Null(im.ActiveMenuOverlay);

            // Opens With split across the two pads: Button 4 on A, Button 5 on B.
            def.OpenPress = KeyboardOpenPress.WhileHeld;
            KeyboardMenuDefaults.SetOpenInput(def, new KeyboardInput("Button 4", "", "Button 5"));
            Both(2);
            stA.Buttons[4] = true;
            Both();
            Assert.Null(im.ActiveMenuOverlay);
            stB.Buttons[5] = true;
            Both();
            Assert.NotNull(im.ActiveMenuOverlay);
            stA.Buttons[4] = false;
            Both();
            Assert.Null(im.ActiveMenuOverlay);
        }

        /// <summary>A second controller that joins the slot while the first
        /// holds a combination recorded on the first leaves the ring as it
        /// is: both read the same named inputs.</summary>
        [Fact]
        public void ASecondPadJoiningWhileANamedOpensWithIsHeld_LeavesTheRingOpen()
        {
            ArrangeRing(KeyboardOpenPress.Press, MenuFireType.Always);
            var im = WiredManager();
            var (udA, stA) = AddPad(DevA);
            // Pad B is on the slot and first read once the ring is open, as a
            // pad that connects or wakes then.
            var (udB, stB) = AddPad(DevB);
            Tick(im, udA, stA, false, false, false);
            Tick(im, udA, stA, true, true, false);
            Assert.NotNull(im.ActiveMenuOverlay);

            for (int i = 0; i < 4; i++)
            {
                im.UpdateMenuContexts(udA, stA);
                im.UpdateMenuContexts(udB, stB);
                _now += 5;
                Assert.NotNull(im.ActiveMenuOverlay);
            }
        }

        [Fact]
        public void AGridOnTheFaceButtons_StepsOnlyWhileOpensWithHoldsItOpen()
        {
            var def = ArrangeRing(KeyboardOpenPress.Press, MenuFireType.Click);
            def.Kind = MenuKind.Grid;
            def.HostDescriptor = "Gamepad Diamond";
            var im = WiredManager();
            var (ud, st) = AddPad(DevA);
            // B is Button 1, the face buttons' right (GamepadDescriptorTests).
            void Poll(bool b4, bool b5, bool right)
            {
                st.Buttons[4] = b4;
                st.Buttons[5] = b5;
                st.Buttons[1] = right;
                im.UpdateMenuContexts(ud, st);
                _now += 5;
            }

            Poll(false, false, false);
            Poll(false, false, true);
            Assert.False(Fired(im, 0));
            Assert.Null(im.ActiveMenuOverlay);

            Poll(false, false, false);
            Poll(true, true, false);
            Poll(false, false, false);
            Assert.NotNull(im.ActiveMenuOverlay);

            Poll(false, false, true);
            Assert.True(Fired(im, 0));
            Assert.NotNull(im.ActiveMenuOverlay);
        }

        [Fact]
        public void ARingOnATouchpad_OpensOnlyByOpensWith_AndALiftFiresWhileItStaysOpen()
        {
            var def = ArrangeRing(KeyboardOpenPress.Press, MenuFireType.TouchRelease);
            def.HostDescriptor = "Touchpad 0";
            var im = WiredManager();
            var (ud, st) = AddPad(DevA);
            st.Touchpads = new[] { new TouchpadInputState(2) };
            var pad = st.Touchpads[0];
            // A finger on the right of the pad points at ring cell 2.
            void Poll(bool b4, bool b5, bool touch)
            {
                st.Buttons[4] = b4;
                st.Buttons[5] = b5;
                pad.FingerDown[0] = touch;
                pad.FingerX[0] = 1f;
                pad.FingerY[0] = 0.5f;
                im.UpdateMenuContexts(ud, st);
                _now += 5;
            }

            Poll(false, false, false);
            Poll(false, false, true);
            Assert.Null(im.ActiveMenuOverlay);
            Poll(false, false, false);
            Assert.False(Fired(im, 2));

            Poll(true, true, false);
            Poll(false, false, false);
            Assert.NotNull(im.ActiveMenuOverlay);
            Poll(false, false, true);
            Assert.Equal(2, im.ActiveMenuOverlay.HoveredIndex);
            Poll(false, false, false);
            Assert.True(Fired(im, 2));
            Assert.NotNull(im.ActiveMenuOverlay);
        }

        [Fact]
        public void AHotbarsShowOrHide_TakesTwoHeldTogether()
        {
            var def = ArrangeRing(KeyboardOpenPress.Press, MenuFireType.Click);
            def.Kind = MenuKind.Hotbar;
            def.HostDescriptor = "Custom";
            def.CellCount = 3;
            var im = WiredManager();
            var (ud, st) = AddPad(DevA);

            Tick(im, ud, st, false, false, false);
            Tick(im, ud, st, true, false, false);
            Tick(im, ud, st, false, false, false);
            Assert.Null(im.ActiveMenuOverlay);

            Tick(im, ud, st, true, true, false);
            Tick(im, ud, st, false, false, false);
            Assert.NotNull(im.ActiveMenuOverlay);
            Assert.Equal(1, im.ActiveMenuOverlay.HoveredIndex);

            Tick(im, ud, st, true, true, false);
            Tick(im, ud, st, false, false, false);
            Assert.Null(im.ActiveMenuOverlay);
        }
    }
}
