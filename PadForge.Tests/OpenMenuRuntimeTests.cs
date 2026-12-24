using System;
using System.Collections.Generic;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Open Menu through the real runtime (#630): a controller's state goes
    /// into <see cref="InputManager.UpdateMenuContexts"/>, a macro step into
    /// the slot's evaluators, and the menu on screen and the fired cells come
    /// out. The menu that holds the cell closes and commits nothing, the
    /// target opens as after a press of its Opens With and closes by its own
    /// rules, and what is held at that moment steers and fires nothing until
    /// it is let go. The fixture is MenuOpenerRuntimeTests', with the
    /// On-Screen Keyboard's of OnScreenKeyboardMenuTests.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class OpenMenuRuntimeTests : IDisposable
    {
        private const int Slot = 2;

        /// <summary>SDL's gamepad button order (SourceCoercion).</summary>
        private const int TypeButton = 0, CloseButton = 1, LeftShoulder = 4, Start = 7, StickClick = 9, Guide = 10;

        /// <summary>A ring's four cells: straight up is the first, and they
        /// run clockwise.</summary>
        private const int Up = 1, Right = 2, Down = 3, Left = 4;

        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly MappingSet[] _sets = (MappingSet[])SettingsManager.SlotMappingSets.Clone();
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly Func<int, string, int, int, bool> _menuProvider = SourceCoercion.MenuItemFiredProvider;
        private readonly InputManager _im = new();
        private readonly MappingSet _set = new();
        private readonly List<Pad> _pads = new();

        /// <summary>The menu runtime's clock, held, as in
        /// MenuLayerGateRuntimeTests: a commit lives 100 ms on it.</summary>
        private long _now = 10_000;

        public OpenMenuRuntimeTests()
        {
            MenuClock.Source = () => _now;
            InputManager.ClearAllShiftRuntime();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotCreated[Slot] = true;
            SettingsManager.SlotMappingSets[Slot] = _set;
            _set.ShiftActivators.Add(new ShiftActivator
            {
                LayerMask = "L1", LayerName = "One", Descriptor = "Gamepad Paddle4", Mode = "Hold",
            });
            OwnHidOutput.ResetForTests();
            _im.OnScreenKeyboardOutputOverride = new OnScreenKeyboardEngineTests.Record();
            _im.SetOnScreenKeyboardLayout(new OnScreenKeyboardEngineTests.UsLayout());
            SourceCoercion.MenuItemFiredProvider = _im.IsMenuItemFired;
        }

        public void Dispose()
        {
            _im.ResetOnScreenKeyboardRuntime();
            SpinWait.SpinUntil(() => !_im.MenuKeyboardLifecyclePending, 5000);
            MenuClock.Source = null;
            SourceCoercion.MenuItemFiredProvider = _menuProvider;
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
            SettingsManager.SlotCreated = _created;
            for (int i = 0; i < _sets.Length; i++) SettingsManager.SlotMappingSets[i] = _sets[i];
            InputManager.ClearAllShiftRuntime();
            InputManager.ClearSourceKindRuntime();
            OwnHidOutput.ResetForTests();
        }

        // ── Fixture ──────────────────────────────────────────────

        /// <summary>A controller and what it holds.</summary>
        private sealed class Pad
        {
            public UserDevice Ud;
            /// <summary>Off for a controller the runtime has not read
            /// yet.</summary>
            public bool Read = true;
            public double X, Y, LeftX, LeftY;
            /// <summary>The D-pad, in hundredths of a degree, or -1.</summary>
            public int Hat = -1;
            public (float X, float Y)? Finger;
            public readonly HashSet<int> Buttons = new();

            public CustomInputState State()
            {
                static int Raw(double v) => (int)Math.Round(32768 + v * 32767);
                var s = new CustomInputState();
                Array.Fill(s.Povs, -1);
                s.Axis[0] = Raw(LeftX);
                s.Axis[1] = Raw(LeftY);
                s.Axis[3] = Raw(X);
                s.Axis[4] = Raw(Y);
                s.Povs[0] = Hat;
                foreach (int b in Buttons) s.Buttons[b] = true;
                s.Touchpads = new[] { new TouchpadInputState(2) };
                if (Finger is { } f)
                {
                    s.Touchpads[0].FingerDown[0] = true;
                    s.Touchpads[0].FingerX[0] = f.X;
                    s.Touchpads[0].FingerY[0] = f.Y;
                }
                return s;
            }
        }

        /// <summary>A controller on a slot. Every one a test reads is added
        /// before its first poll: the runtime refreshes which slots a device
        /// feeds four times a second on the system clock.</summary>
        private Pad AddPad(int slot = Slot)
        {
            var pad = new Pad
            {
                Ud = new UserDevice
                {
                    InstanceGuid = Guid.NewGuid(),
                    CapType = InputDeviceType.Gamepad,
                    CapButtonCount = 16,
                    CapPovCount = 1,
                    HasTouchpad = true,
                    IsOnline = true,
                },
            };
            pad.Ud.InputState = pad.State();
            lock (SettingsManager.UserDevices.SyncRoot)
                SettingsManager.UserDevices.Items.Add(pad.Ud);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = pad.Ud.InstanceGuid, MapTo = slot });
            _pads.Add(pad);
            return pad;
        }

        private MenuDefinitionEntry Add(MenuDefinitionEntry def)
        {
            _set.Menus.Add(def);
            return def;
        }

        private MenuDefinitionEntry Ring(int id, MenuFireType fire = MenuFireType.TouchRelease,
            string host = "Gamepad RightStick")
            => Add(new MenuDefinitionEntry
            {
                MenuId = id, Name = "Ring " + id, Kind = MenuKind.Radial, CellCount = 4, HasCenter = false,
                HostDescriptor = host, FireType = fire, EngageDeadzonePercent = 25,
            });

        private MenuDefinitionEntry Grid(int id, MenuFireType fire, string host)
        {
            var def = Ring(id, fire, host);
            def.Kind = MenuKind.Grid;
            return def;
        }

        /// <summary>A bar of three cells on the D-pad: down shows it, left and
        /// right step it, up fires.</summary>
        private MenuDefinitionEntry Hotbar(int id)
        {
            var def = Ring(id, MenuFireType.Click, "Gamepad DPad");
            def.Kind = MenuKind.Hotbar;
            def.CellCount = 3;
            for (int i = 0; i < 3; i++) def.Items.Add(new MenuItemDefinition { Index = i, Label = "Cell " + i });
            return def;
        }

        private MenuDefinitionEntry Keyboard(int id, string opensWith = "")
        {
            var def = KeyboardMenuDefaults.Create(id, "Keys " + id);
            def.Suggestions = false;
            KeyboardMenuDefaults.SetOpenInput(def, new KeyboardInput(opensWith));
            return Add(def);
        }

        private static void Opens(MenuDefinitionEntry def, int cell, int target)
        {
            var item = def.Items.Find(i => i.Index == cell);
            if (item == null) def.Items.Add(item = new MenuItemDefinition { Index = cell });
            item.OpenMenuId = target;
        }

        /// <summary>Opens With on the left shoulder of any controller.</summary>
        private static void OpensWith(MenuDefinitionEntry def, KeyboardOpenPress press = KeyboardOpenPress.Press)
        {
            KeyboardMenuDefaults.SetOpenInput(def, new KeyboardInput("Button 4"));
            def.OpenPress = press;
        }

        private static void Layer(string mask) => InputManager.ApplyMacroLayerSwitch(Slot, mask);

        /// <summary>Polls. In each, Step 2 reads every controller, and then the
        /// keyboard ticks.</summary>
        private void Poll(int times = 1)
        {
            for (int i = 0; i < times; i++)
            {
                _now += 5;
                foreach (var pad in _pads)
                {
                    if (!pad.Read) continue;
                    var raw = pad.State();
                    var seen = _im.OnScreenKeyboardFilter(pad.Ud, raw);
                    pad.Ud.InputState = seen;
                    _im.UpdateMenuContexts(pad.Ud, seen, raw);
                }
                _im.TickOnScreenKeyboard();
            }
        }

        /// <summary>The right stick pushed at a ring's cell.</summary>
        private static void Push(Pad pad, int cell, double by = 1)
            => (pad.X, pad.Y) = cell switch
            {
                Up => (0d, -by),
                Right => (by, 0d),
                Down => (0d, by),
                _ => (-by, 0d),
            };

        private static void LetGo(Pad pad) => (pad.X, pad.Y) = (0, 0);

        /// <summary>The right stick to a cell and back, a poll each.</summary>
        private void Flick(Pad pad, int cell)
        {
            Push(pad, cell);
            Poll();
            LetGo(pad);
            Poll();
        }

        /// <summary>Lets the hold of a hotbar's stick run out. The bar reads
        /// its stick as Steam's D-pad mode does, which holds each change for
        /// 1/120 s on the system's clock (BoundedReads.Engaged). The polls here
        /// follow each other faster than that.</summary>
        private static void PassStickHold() => Thread.Sleep(15);

        /// <summary>The D-pad pressed for a poll and let go.</summary>
        private void Tap(Pad pad, int hat)
        {
            pad.Hat = hat;
            Poll();
            pad.Hat = -1;
            Poll();
        }

        /// <summary>One act of Opens With, by its press.</summary>
        private void Act(Pad pad, KeyboardOpenPress press = KeyboardOpenPress.Press)
        {
            void Taps(int count)
            {
                for (int i = 0; i < count; i++)
                {
                    pad.Buttons.Add(LeftShoulder);
                    Poll(4);
                    pad.Buttons.Remove(LeftShoulder);
                    Poll(4);
                }
            }
            switch (press)
            {
                case KeyboardOpenPress.Hold:
                    pad.Buttons.Add(LeftShoulder);
                    Poll(110);      // 550 ms, past the 500 ms hold time
                    pad.Buttons.Remove(LeftShoulder);
                    Poll();
                    break;
                case KeyboardOpenPress.DoublePress: Taps(2); break;
                case KeyboardOpenPress.TriplePress: Taps(3); break;
                case KeyboardOpenPress.SinglePress:
                    Taps(1);
                    Poll(100);      // 500 ms, past the 442 ms press window
                    break;
                default: Taps(1); break;
            }
        }

        private MacroItem Macro(params MacroAction[] steps)
        {
            var m = new MacroItem
            {
                Name = "Steps", IsEnabled = true, PadIndex = Slot, TriggerMode = MacroTriggerMode.OnPress,
                RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false,
            };
            foreach (var step in steps) m.Actions.Add(step);
            return m;
        }

        /// <summary>A press of a macro, evaluated as Step 4b does until its
        /// steps are through.</summary>
        private void Run(MacroItem m, bool extended = false)
        {
            for (int i = 0; i < 4; i++)
            {
                _im.MacroPassTick++;
                m.MenuTriggerTick = _im.MacroPassTick;
                if (extended)
                {
                    var raw = RawHidState.Create(8, 32, 1);
                    _im.EvaluateSlotMacrosExtended(ref raw, new[] { m });
                }
                else
                {
                    var gp = new Gamepad();
                    _im.EvaluateSlotMacros(ref gp, new[] { m });
                }
            }
        }

        private static MacroAction OpenMenuStep(int menuId)
            => new() { Type = MacroActionType.OpenMenu, OpenMenuId = menuId };

        private bool Fired(int menu, int cell) => _im.IsMenuItemFired(Slot, null, menu, cell);

        private bool KeyboardIsOpen => _im.OnScreenKeyboardEngine?.IsOpen == true;

        /// <summary>The menu on screen, by number, and the cell it
        /// highlights.</summary>
        private void Shows(int menu, int cell = -1)
        {
            var overlay = _im.ActiveMenuOverlay;
            Assert.True(overlay != null, $"menu {menu} is not on screen");
            Assert.Equal((Slot, menu, cell), (overlay.Slot, overlay.Menu.MenuId, overlay.HoveredIndex));
        }

        private void ShowsNothing() => Assert.Null(_im.ActiveMenuOverlay);

        // ── A ring opens a ring ──────────────────────────────────

        [Fact]
        public void ACellOpensAnotherRing_InTheSamePoll_AndTheNextPushSteersIt()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Ring(2);
            Poll();
            Push(pad, Right);
            Poll();
            Shows(1, Right);

            LetGo(pad);
            Poll();
            Shows(2);
            Assert.True(Fired(1, Right));
            Poll(40);
            Shows(2);
            Assert.False(Fired(1, Right));

            // The push steers ring 2 alone, and its end fires and closes it.
            Push(pad, Up);
            Poll();
            Shows(2, Up);
            LetGo(pad);
            Poll();
            Assert.True(Fired(2, Up));
            Assert.False(Fired(1, Up));
            ShowsNothing();
            Poll(40);
            ShowsNothing();

            // Nothing is remembered: the next push is ring 1's again.
            Push(pad, Up);
            Poll();
            Shows(1, Up);
        }

        [Theory]
        [InlineData(MenuFireType.TouchRelease)]
        [InlineData(MenuFireType.Always)]
        public void TheTargetMayStandBeforeTheHolderInTheList(MenuFireType fire)
        {
            var pad = AddPad();
            Ring(2, fire);
            Opens(Ring(1, fire), Right, 2);
            Poll();
            Flick(pad, Right);
            Shows(2);
            Assert.False(Fired(2, Right));
            Push(pad, Up);
            Poll();
            Shows(2, Up);
            LetGo(pad);
            Poll();
            ShowsNothing();
        }

        [Fact]
        public void APushHeldAtTheOpening_SteersNothing_UntilTheStickLetsGo()
        {
            var pad = AddPad();
            Opens(Ring(1, MenuFireType.Always), Right, 2);
            Ring(2, MenuFireType.Always);
            Poll();
            Push(pad, Right);
            Poll();
            Shows(2);
            // The cell that fired stays readable for its 100 ms, so a row or a
            // macro trigger on it still sees the press.
            Assert.True(Fired(1, Right));
            Poll(40);
            Shows(2);
            Assert.False(Fired(1, Right));
            Assert.False(Fired(2, Right));

            // A wobble is the same push, and so is a dip under the Engage
            // Deadzone, which is 25 here.
            foreach (double by in new[] { 0.8, 1, 0.2, 0.3 })
            {
                Push(pad, Right, by);
                Poll();
                Shows(2);
            }

            LetGo(pad);
            Poll();
            Push(pad, Right);
            Poll();
            Shows(2, Right);
            Assert.True(Fired(2, Right));
            LetGo(pad);
            Poll();
            ShowsNothing();
            Assert.False(Fired(2, Right));
        }

        /// <summary>The push that opens a menu goes on, poll by poll, past
        /// that menu's own deadzone. It is still the push that opened
        /// it.</summary>
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void APushThatGrows_CountsInTheHolderAlone(bool bar, bool targetFirst)
        {
            var pad = AddPad();
            void Target()
            {
                var def = bar ? Hotbar(2) : Ring(2, MenuFireType.Always);
                def.HostDescriptor = "Gamepad RightStick";
                def.EngageDeadzonePercent = bar ? 61 : 50;
            }
            if (targetFirst) Target();
            Opens(Ring(1, MenuFireType.Always), Up, 2);
            if (!targetFirst) Target();
            int rests = bar ? 1 : -1, fires = bar ? 1 : Up;
            Poll();
            foreach (double by in new[] { 0.1, 0.3, 0.4, 0.55, 0.7, 0.85, 1 })
            {
                Push(pad, Up, by);
                Poll();
            }
            Shows(2, rests);
            Poll(30);
            Shows(2, rests);
            Assert.False(Fired(2, fires));

            PassStickHold();
            LetGo(pad);
            Poll();
            Shows(2, rests);
            PassStickHold();
            Push(pad, Up);
            Poll();
            Assert.True(Fired(2, fires));
        }

        /// <summary>The other way round, the push closes the target at its low
        /// deadzone and goes on past the holder's higher one.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void APushThatClosedTheTarget_CountsNowhereElse_HoweverFarItGoesOn(bool targetFirst)
        {
            var pad = AddPad();
            void Target() => Opens(Ring(2, MenuFireType.Always), Right, 3);
            if (targetFirst) Target();
            var holder = Ring(1, MenuFireType.Always);
            holder.EngageDeadzonePercent = 50;
            Opens(holder, Up, 2);
            if (!targetFirst) Target();
            Ring(3, host: "Gamepad LeftStick");
            Poll();
            Flick(pad, Up);
            Shows(2);
            foreach (double by in new[] { 0.3, 0.6, 1 })
            {
                Push(pad, Right, by);
                Poll();
                Shows(3);
                Assert.False(Fired(1, Right));
            }
        }

        /// <summary>A slow push hovers at the deadzone, now over it and now
        /// under. The menu stays open and fires when the stick lets
        /// go.</summary>
        [Fact]
        public void NoiseAtTheDeadzone_DoesNotCloseTheTarget()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Ring(2);
            Poll();
            Flick(pad, Right);
            for (int i = 0; i < 20; i++)
            {
                Push(pad, Up, 0.2505);
                Poll();
                Shows(2, Up);
                Push(pad, Up, 0.2495);
                Poll();
                Shows(2, Up);
            }
            LetGo(pad);
            Poll();
            Assert.True(Fired(2, Up));
            ShowsNothing();
        }

        /// <summary>A worn stick rests at 20 percent here, short of the
        /// deadzone and over 70 percent of it. It counts as let go after 150
        /// ms there.</summary>
        [Fact]
        public void AStickThatRestsUnderTheDeadzone_SteersTheTarget_AndClosesIt()
        {
            var pad = AddPad();
            Opens(Ring(1, MenuFireType.Always), Right, 2);
            Ring(2);
            Push(pad, Up, 0.2);
            Poll();
            Push(pad, Right);
            Poll();
            Shows(2);
            Push(pad, Up, 0.2);
            Poll(31);
            Shows(2);

            Push(pad, Up);
            Poll();
            Shows(2, Up);
            Push(pad, Up, 0.2);
            Poll(30);
            Shows(2, Up);
            Poll();
            Assert.True(Fired(2, Up));
            ShowsNothing();
        }

        /// <summary>A stick that rests past the deadzone never comes back
        /// under it, and one swept from cell to cell may not either. Its next
        /// push is a rise by a quarter of the travel.</summary>
        [Fact]
        public void AStickThatStaysPastTheDeadzone_SteersTheTarget_WithItsNextPush()
        {
            var pad = AddPad();
            Opens(Ring(1, MenuFireType.Always), Right, 2);
            Ring(2);
            Poll();
            Push(pad, Right);
            Poll();
            Push(pad, Right, 0.3);
            Poll(60);
            Shows(2);
            Push(pad, Up, 0.5);
            Poll();
            Shows(2);
            Push(pad, Up, 0.6);
            Poll();
            Shows(2, Up);
        }

        [Fact]
        public void AClickHeldAtTheOpening_FiresNothing_WhenItLetsGoInTheNewRing()
        {
            var pad = AddPad();
            Opens(Ring(1, MenuFireType.Click), Right, 2);
            Ring(2, MenuFireType.ClickRelease);
            Poll();
            Push(pad, Right);
            Poll();
            Shows(1, Right);
            pad.Buttons.Add(StickClick);
            Poll();
            Shows(2);

            // A new push with the old click still down, and then the click ends.
            LetGo(pad);
            Poll();
            Push(pad, Right);
            Poll();
            Shows(2, Right);
            pad.Buttons.Clear();
            Poll();
            Assert.False(Fired(2, Right));

            // The next click is ring 2's own.
            pad.Buttons.Add(StickClick);
            Poll();
            pad.Buttons.Clear();
            Poll();
            Assert.True(Fired(2, Right));
            Shows(2, Right);
            LetGo(pad);
            Poll();
            ShowsNothing();
        }

        [Fact]
        public void TwoRingsThatOpenEachOther_GoBackAndForth_AndTheFirstOfTheListKeepsThePush()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Opens(Ring(2), Right, 1);
            Poll();
            for (int i = 0; i < 2; i++)
            {
                Push(pad, Right);
                Poll();
                Shows(1, Right);
                LetGo(pad);
                Poll();
                Shows(2);
                Push(pad, Right);
                Poll();
                Shows(2, Right);
                LetGo(pad);
                Poll();
                Shows(1);
            }
            Flick(pad, Up);
            ShowsNothing();
            Push(pad, Up);
            Poll();
            Shows(1, Up);
            LetGo(pad);
            Poll();
            Assert.False(Fired(2, Up));
        }

        [Fact]
        public void AChainOfRings_OpensOneAtATime()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Opens(Ring(2), Right, 3);
            Ring(3);
            Poll();
            Flick(pad, Right);
            Shows(2);
            Assert.False(Fired(2, Right));
            Assert.False(Fired(3, Right));
            Flick(pad, Right);
            Shows(3);
            Assert.False(Fired(3, Right));
            Flick(pad, Up);
            Assert.True(Fired(3, Up));
            ShowsNothing();
        }

        /// <summary>A chain holds the last ring's push back only while the ring
        /// between is in its layer. Outside it no cell leads there, and the
        /// push opens the last ring too, as without Open Menu.</summary>
        [Fact]
        public void AChainHoldsAPushBack_OnlyWhileTheRingBetweenIsInItsLayer()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            var between = Ring(2);
            between.LayerMask = "L1";
            Opens(between, Up, 3);
            Ring(3);
            Poll();
            Flick(pad, Left);
            Assert.Equal((true, false, true), (Fired(1, Left), Fired(2, Left), Fired(3, Left)));

            Layer("L1");
            Poll(25);
            Assert.False(Fired(3, Left));
            Flick(pad, Left);
            Assert.Equal((true, false, false), (Fired(1, Left), Fired(2, Left), Fired(3, Left)));
        }

        [Fact]
        public void TwoRingsOnOneStickWithNoOpenMenu_FireTogether_AsBefore()
        {
            var pad = AddPad();
            Ring(1);
            Ring(2);
            Poll();
            Flick(pad, Right);
            Assert.True(Fired(1, Right));
            Assert.True(Fired(2, Right));
        }

        [Fact]
        public void ATargetWithACenter_ReachesItInsideThePush_ThatCloses()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Ring(2, MenuFireType.Click).HasCenter = true;
            Poll();
            Flick(pad, Right);
            Shows(2, 0);

            // Under the deadzone and over 40 percent of it the push goes on,
            // with the center under it.
            Push(pad, Right);
            Poll();
            Shows(2, Right);
            Push(pad, Right, 0.15);
            Poll();
            Shows(2, 0);
            pad.Buttons.Add(StickClick);
            Poll();
            Assert.True(Fired(2, 0));
            pad.Buttons.Clear();
            LetGo(pad);
            Poll();
            ShowsNothing();
        }

        /// <summary>A center cell under While Hovered is pressed with nothing
        /// held, so two of them that name each other's rings would open one
        /// another forever. The cell waits for the first input after its menu
        /// opened.</summary>
        [Fact]
        public void AnOpenMenuOnARestingCenter_WaitsForAnInput()
        {
            var pad = AddPad();
            var first = Ring(1, MenuFireType.Always);
            first.HasCenter = true;
            OpensWith(first);
            Opens(first, 0, 2);
            var second = Ring(2, MenuFireType.Always);
            second.HasCenter = true;
            Opens(second, 0, 1);
            Poll();
            Act(pad);
            Shows(2, 0);
            Poll(40);
            Shows(2, 0);

            Push(pad, Right);
            Poll();
            Shows(2, Right);
            Push(pad, Right, 0.15);
            Poll();
            Shows(1);
            Poll(40);
            Shows(1, 0);
        }

        // ── What closes the target ───────────────────────────────

        public static TheoryData<KeyboardOpenPress> Presses => new(Enum.GetValues<KeyboardOpenPress>());

        [Theory]
        [MemberData(nameof(Presses))]
        public void ATargetWithOpensWith_ClosesOnTheNextActOfIt(KeyboardOpenPress press)
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            OpensWith(Ring(2), press);
            Poll();
            Flick(pad, Right);
            Shows(2);

            // Its Steer With fires and leaves it open, with nothing held.
            Flick(pad, Up);
            Assert.True(Fired(2, Up));
            Shows(2);
            Poll(200);
            Shows(2);

            Act(pad, press);
            ShowsNothing();
            // One more act opens it as ever. While Held is over with its act.
            Act(pad, press);
            if (press == KeyboardOpenPress.WhileHeld) ShowsNothing();
            else Shows(2);
        }

        [Fact]
        public void AWhileHeldTarget_ClosesWhenItsInputLetsGo_AndFiresTheCellThen()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            OpensWith(Ring(2), KeyboardOpenPress.WhileHeld);
            Poll();
            Flick(pad, Right);
            Shows(2);
            pad.Buttons.Add(LeftShoulder);
            Poll();
            Push(pad, Up);
            Poll();
            Shows(2, Up);
            pad.Buttons.Clear();
            Poll();
            ShowsNothing();
            Assert.True(Fired(2, Up));
        }

        [Fact]
        public void AHolderOpenedByOpensWith_ClosesFiringNothing_AndItsNextActOpensIt()
        {
            var pad = AddPad();
            var holder = Ring(1, MenuFireType.Click);
            OpensWith(holder);
            Opens(holder, Right, 2);
            Ring(2, host: "Gamepad LeftStick");
            Poll();
            Act(pad);
            Shows(1);
            Push(pad, Right);
            pad.Buttons.Add(StickClick);
            Poll();
            Shows(2);
            LetGo(pad);
            pad.Buttons.Clear();
            Poll(40);
            Shows(2);
            Assert.False(Fired(1, Right));
            pad.LeftY = -1;
            Poll();
            Shows(2, Up);
            pad.LeftY = 0;
            Poll();
            Assert.True(Fired(2, Up));
            ShowsNothing();
            Act(pad);
            Shows(1);
        }

        /// <summary>An Open Menu cell under a center that rests pressed waits
        /// for an input only as long as the menu stays open.</summary>
        [Fact]
        public void AMenuThatClosedUnused_StartsOverAtItsNextOpening()
        {
            var pad = AddPad();
            var ring = Ring(1, MenuFireType.Always);
            ring.HasCenter = true;
            OpensWith(ring);
            Opens(ring, 0, 2);
            Ring(2);
            Poll();
            Run(Macro(OpenMenuStep(1)));
            Poll(3);
            Shows(1, 0);
            Act(pad);
            ShowsNothing();
            Act(pad);
            Shows(2);
        }

        [Fact]
        public void ATargetThatIsOpenAlready_StaysAsItIs()
        {
            var pad = AddPad();
            Opens(Ring(1, host: "Gamepad LeftStick"), Right, 2);
            OpensWith(Ring(2));
            Poll();
            Act(pad);
            Push(pad, Up);
            Poll();
            Shows(2, Up);

            // Ring 1's cell on the other stick names it, and its push goes on.
            pad.LeftX = 1;
            Poll();
            pad.LeftX = 0;
            Poll();
            Assert.True(Fired(1, Right));
            Shows(2, Up);
            LetGo(pad);
            Poll();
            Assert.True(Fired(2, Up));
            Shows(2);
            Act(pad);
            ShowsNothing();
        }

        /// <summary>Opens With set in the editor takes over at once from the
        /// Open Menu that holds the menu open.</summary>
        [Fact]
        public void AMenuHeldOpen_IsOpensWiths_OnceOpensWithIsSet()
        {
            var pad = AddPad();
            var ring = Ring(1);
            Poll();
            Run(Macro(OpenMenuStep(1)));
            Poll();
            Shows(1);
            OpensWith(ring);
            Poll();
            ShowsNothing();
            Act(pad);
            Shows(1);
            Act(pad);
            ShowsNothing();
        }

        // ── When nothing opens ───────────────────────────────────

        [Theory]
        [InlineData("removed")]
        [InlineData("switched off")]
        [InlineData("outside its layer")]
        [InlineData("run by no controller")]
        [InlineData("steered by a pad no controller has")]
        [InlineData("may not type")]
        public void ACellWhoseTargetCannotOpen_DoesNothing_AndItsMenuStaysOpen(string target)
        {
            var pad = AddPad();
            var holder = Ring(1, MenuFireType.Always);
            OpensWith(holder);
            bool keys = target == "may not type";
            var other = keys ? Keyboard(2) : Ring(2, MenuFireType.Always);
            Opens(holder, Right, 2);
            switch (target)
            {
                case "removed": _set.Menus.Remove(other); break;
                case "switched off": other.Enabled = false; break;
                case "outside its layer": other.LayerMask = "L1"; break;
                case "run by no controller": other.DeviceGuid = Guid.NewGuid().ToString(); break;
                case "steered by a pad no controller has": other.HostDescriptor = "Touchpad 1"; break;
                case "may not type": _im.SetDeviceRestricted(pad.Ud.InstanceGuid, true); break;
            }
            Poll();
            Act(pad);
            Shows(1);
            Push(pad, Right);
            Poll(3);
            Shows(1, Right);
            Assert.True(Fired(1, Right));
            Assert.False(KeyboardIsOpen);
            LetGo(pad);
            Poll();
            Shows(1);

            // The same push opens it once it can.
            switch (target)
            {
                case "removed": _set.Menus.Add(other); break;
                case "switched off": other.Enabled = true; break;
                case "outside its layer": Layer("L1"); break;
                case "run by no controller": other.DeviceGuid = ""; break;
                case "steered by a pad no controller has": other.HostDescriptor = "Gamepad RightStick"; break;
                case "may not type": _im.SetDeviceRestricted(pad.Ud.InstanceGuid, false); break;
            }
            Poll();
            Push(pad, Right);
            Poll();
            Assert.Equal(keys, KeyboardIsOpen);
            if (keys) ShowsNothing();
            else Shows(2);
        }

        /// <summary>The cell fires as its ring closes, and naming that ring
        /// does not bring it back.</summary>
        [Fact]
        public void ACellThatNamesItsOwnMenu_DoesNothing()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 1);
            Poll();
            Flick(pad, Right);
            Assert.True(Fired(1, Right));
            ShowsNothing();
        }

        [Fact]
        public void AControllerNoLongerRead_GetsNoMenu()
        {
            var pad = AddPad();
            Ring(1);
            Poll();
            pad.Read = false;
            Poll(60);       // 300 ms, past the 250 a read stays good
            Run(Macro(OpenMenuStep(1)));
            ShowsNothing();
        }

        /// <summary>A keyboard has no D-pad and no face buttons, so nothing on
        /// it could steer such a menu or close it. The menu opens where a
        /// controller has them.</summary>
        [Theory]
        [InlineData(MenuKind.Radial, "Gamepad DPad")]
        [InlineData(MenuKind.Radial, "Gamepad Diamond")]
        [InlineData(MenuKind.Grid, "Gamepad DPad")]
        [InlineData(MenuKind.Grid, "Gamepad Diamond")]
        [InlineData(MenuKind.Hotbar, "Gamepad DPad")]
        public void AMenuOnButtons_OpensOnlyWhereAControllerHasThem(MenuKind kind, string host)
        {
            var keys = AddPad();
            keys.Ud.CapType = InputDeviceType.Keyboard;
            keys.Ud.CapPovCount = 0;
            keys.Ud.HasTouchpad = false;
            var pad = AddPad();
            pad.Read = false;
            if (kind == MenuKind.Hotbar) Hotbar(1);
            else Ring(1, MenuFireType.Click, host).Kind = kind;
            Poll();
            Run(Macro(OpenMenuStep(1)));
            ShowsNothing();

            pad.Read = true;
            Poll();
            Run(Macro(OpenMenuStep(1)));
            Poll(2);
            Shows(1, kind == MenuKind.Hotbar ? 1 : -1);
            Assert.Equal(pad.Ud.InstanceGuid, _im.ActiveMenuOverlay.Device);
        }

        [Fact]
        public void AHeldCell_AsksOnce()
        {
            var pad = AddPad();
            var holder = Ring(1, MenuFireType.Always);
            OpensWith(holder);
            Opens(holder, Right, 2);
            Ring(2).LayerMask = "L1";
            Poll();
            Act(pad);
            Push(pad, Right);
            Poll();
            // The layer engages under a cell that was pressed before it.
            Layer("L1");
            Poll(3);
            Shows(1, Right);
            LetGo(pad);
            Poll();
            Push(pad, Right);
            Poll();
            Shows(2);
        }

        // ── Layers ───────────────────────────────────────────────

        [Fact]
        public void ATargetOnALayer_ClosesWithTheLayer_AndStaysClosedWhenItComesBack()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Ring(2).LayerMask = "L1";
            Layer("L1");
            Poll();
            Flick(pad, Right);
            Shows(2);
            Layer("Base");
            Poll();
            ShowsNothing();
            Layer("L1");
            Poll();
            ShowsNothing();
        }

        [Fact]
        public void AMenuItsLayerHoldsOpen_StaysClosedUntilTheLayerEnds_OrAnOpenMenuNamesIt()
        {
            var pad = AddPad();
            Opens(Ring(1, host: "Gamepad LeftStick"), Right, 3);
            var held = Ring(2);
            held.LayerMask = "L1";
            held.LayerHoldsOpen = true;
            Opens(Ring(3, host: "Gamepad LeftStick"), Up, 2);
            void LeftFlick(double x, double y)
            {
                (pad.LeftX, pad.LeftY) = (x, y);
                Poll();
                (pad.LeftX, pad.LeftY) = (0, 0);
                Poll();
            }

            Poll();
            Layer("L1");
            Poll();
            Shows(2);
            LeftFlick(1, 0);
            Shows(3);
            Assert.False(Fired(2, Right));

            // Ring 3 closes with its push, and the layer brings nothing back.
            LeftFlick(1, 0);
            ShowsNothing();
            Poll(40);
            ShowsNothing();

            LeftFlick(1, 0);
            Shows(3);
            LeftFlick(0, -1);
            Shows(2);
            Flick(pad, Right);
            Assert.True(Fired(2, Right));
            Shows(2);

            LeftFlick(1, 0);
            LeftFlick(1, 0);
            ShowsNothing();
            Layer("Base");
            Poll();
            Layer("L1");
            Poll();
            Shows(2);
        }

        /// <summary>The closing is the layer's: with Stay Open switched off
        /// in the editor, the menu opens by its stick again.</summary>
        [Fact]
        public void AMenuClosedOnItsLayer_OpensByItsStick_OnceStayOpenIsOff()
        {
            var pad = AddPad();
            var held = Ring(1);
            held.LayerMask = "L1";
            held.LayerHoldsOpen = true;
            Opens(held, Right, 2);
            Ring(2, host: "Gamepad LeftStick");
            Layer("L1");
            Poll();
            Flick(pad, Right);
            Shows(2);
            pad.LeftX = 1;
            Poll();
            pad.LeftX = 0;
            Poll();
            ShowsNothing();
            held.LayerHoldsOpen = false;
            Poll();
            Push(pad, Up);
            Poll();
            Shows(1, Up);
        }

        /// <summary>A menu an Open Menu holds open goes over to its layer when
        /// Stay Open is switched on, so no push closes it any more, on either
        /// controller.</summary>
        [Fact]
        public void AMenuHeldOpen_IsItsLayers_OnceStayOpenIsOn()
        {
            var a = AddPad();
            var b = AddPad();
            var ring = Ring(1);
            ring.LayerMask = "L1";
            Layer("L1");
            Poll();
            Run(Macro(OpenMenuStep(1)));
            Poll();
            Shows(1);
            ring.LayerHoldsOpen = true;
            Poll();
            Flick(a, Up);
            Assert.True(Fired(1, Up));
            Shows(1);
            Push(b, Right);
            Poll(2);
            Shows(1, Right);
        }

        /// <summary>Leaving a layer with the stick pushed fires the cell under
        /// it (On Touch Release). A menu on the layer that ended does not open
        /// from it, and one on any layer does.</summary>
        [Fact]
        public void ACellFiredByLeavingItsLayer_OpensAMenuOfAnyLayer_AndNoneOfTheLayerThatEnded()
        {
            var pad = AddPad();
            var holder = Ring(1);
            holder.LayerMask = "L1";
            Opens(holder, Right, 2);
            Opens(holder, Left, 3);
            Ring(2, host: "Gamepad LeftStick");
            Ring(3).LayerMask = "L1";
            Poll();

            Layer("L1");
            Push(pad, Left);
            Poll();
            Shows(1, Left);
            Layer("Base");
            Poll();
            Assert.True(Fired(1, Left));
            ShowsNothing();
            LetGo(pad);
            Poll();

            Layer("L1");
            Push(pad, Right);
            Poll();
            Shows(1, Right);
            Layer("Base");
            Poll();
            Shows(2);
        }

        // ── Other styles and surfaces ────────────────────────────

        [Fact]
        public void AGridOnTheDPad_OpensARingOnIt_AndEachPressServesOne()
        {
            var pad = AddPad();
            var grid = Grid(1, MenuFireType.Click, "Gamepad DPad");
            Opens(grid, 0, 2);
            Ring(2, MenuFireType.Click, "Gamepad DPad");
            Poll();

            // The first press right steps onto cell 0 and fires it. Held, it
            // presses nothing in the ring.
            pad.Hat = 9000;
            Poll();
            Shows(2);
            Poll(3);
            Shows(2);
            Assert.False(Fired(2, Right));
            pad.Hat = -1;
            Poll();
            Shows(2);

            // The next press is the ring's, and its release closes the ring.
            pad.Hat = 9000;
            Poll();
            Shows(2, Right);
            Assert.True(Fired(2, Right));
            Assert.False(Fired(1, 1));
            pad.Hat = -1;
            Poll();
            ShowsNothing();

            // The grid goes on from the cell it stood on.
            Tap(pad, 9000);
            Assert.True(Fired(1, 1));
        }

        [Fact]
        public void AGridOnTheDPad_AsTheTarget_StepsWhileItIsOpen()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Grid(2, MenuFireType.Click, "Gamepad DPad");
            Poll();
            Flick(pad, Right);
            Shows(2);
            pad.Hat = 9000;
            Poll();
            Shows(2, 0);
            Assert.True(Fired(2, 0));
            pad.Hat = -1;
            Poll();
            ShowsNothing();
        }

        [Theory]
        [InlineData(MenuFireType.TouchRelease)]
        [InlineData(MenuFireType.Always)]
        public void OnATouchpad_TheFingerThatFiredTheCell_TouchesNothingInTheTarget(MenuFireType fire)
        {
            var pad = AddPad();
            Opens(Ring(1, fire, "Touchpad 0"), Right, 2);
            Grid(2, fire, "Touchpad 0");
            Poll();
            pad.Finger = (1f, 0.5f);
            Poll(3);
            if (fire == MenuFireType.Always) Shows(2);
            else Shows(1, Right);
            pad.Finger = null;
            Poll();
            Shows(2);

            pad.Finger = (0.1f, 0.1f);
            Poll();
            Shows(2, 0);
            pad.Finger = null;
            Poll();
            Assert.Equal(fire == MenuFireType.TouchRelease, Fired(2, 0));
            ShowsNothing();
        }

        /// <summary>A click on a button of its own that fired the cell waits
        /// for its release with the finger up too, so the next touch does not
        /// find it pressed.</summary>
        [Fact]
        public void OnATouchpad_AClickHeldThroughTheLift_FiresNothingAtTheNextTouch()
        {
            var pad = AddPad();
            var holder = Grid(1, MenuFireType.Click, "Touchpad 0");
            holder.ClickDescriptor = "Button 7";
            Opens(holder, 0, 2);
            Ring(2);
            Poll();
            pad.Finger = (0.1f, 0.1f);
            Poll();
            pad.Buttons.Add(Start);
            Poll();
            Assert.True(Fired(1, 0));
            Shows(2);

            pad.Finger = null;
            Poll(30);
            pad.Finger = (0.1f, 0.1f);
            Poll(3);
            Assert.False(Fired(1, 0));
            pad.Buttons.Clear();
            Poll();
            pad.Buttons.Add(Start);
            Poll();
            Assert.True(Fired(1, 0));
        }

        [Fact]
        public void AHotbar_ShowsOnTheControllerThatFired()
        {
            var a = AddPad();
            var b = AddPad();
            Opens(Ring(1), Right, 2);
            Hotbar(2);
            Poll();
            Flick(a, Right);
            Shows(2, 1);

            // The other controller has no bar to step or fire.
            Tap(b, 9000);
            Tap(b, 0);
            Shows(2, 1);
            Assert.False(Fired(2, 1));
            Assert.False(Fired(2, 2));

            Tap(a, 9000);
            Shows(2, 2);
            a.Hat = 0;
            Poll();
            Assert.True(Fired(2, 2));
            ShowsNothing();
        }

        [Fact]
        public void AHotbarOnTheDPad_OpensARingOnIt_AndTheHeldFirePressesNothingThere()
        {
            var pad = AddPad();
            Opens(Hotbar(1), 1, 2);
            Ring(2, MenuFireType.Click, "Gamepad DPad");
            Poll();

            // Down shows the bar and leaves the ring closed.
            Tap(pad, 18000);
            Shows(1, 1);
            Assert.False(Fired(2, Down));
            pad.Hat = 0;
            Poll();
            Shows(2);
            Poll(3);
            Assert.False(Fired(2, Up));
            pad.Hat = -1;
            Poll();
            pad.Hat = 0;
            Poll();
            Shows(2, Up);
            Assert.True(Fired(2, Up));
            pad.Hat = -1;
            Poll();
            ShowsNothing();
        }

        /// <summary>New menus go to the end of the list, so a target often
        /// stands before the menu that opens it. It has closed on a press by
        /// the time that menu reads the same press.</summary>
        [Fact]
        public void AHotbarBeforeItsHolder_KeepsThePressThatClosesIt()
        {
            var pad = AddPad();
            Hotbar(1);
            Opens(Ring(2, MenuFireType.Click, "Gamepad DPad"), Up, 1);
            Poll();
            Tap(pad, 0);
            Shows(1, 1);
            Tap(pad, 9000);
            // The ring's press that opened the bar stays readable for 100 ms.
            Poll(20);
            Shows(1, 2);

            pad.Hat = 0;
            Poll();
            Assert.True(Fired(1, 2));
            Assert.False(Fired(2, Up));
            ShowsNothing();
            Poll(3);
            ShowsNothing();
            pad.Hat = -1;
            Poll();
            ShowsNothing();

            // The next press is the ring's.
            pad.Hat = 9000;
            Poll();
            Shows(2, Right);
        }

        [Fact]
        public void ARingBeforeItsHolder_KeepsThePressThatOpensTheKeyboard()
        {
            var pad = AddPad();
            Opens(Ring(1, MenuFireType.Click, "Gamepad DPad"), Right, 3);
            Opens(Ring(2, MenuFireType.Click, "Gamepad DPad"), Right, 1);
            Keyboard(3);
            Poll();
            Tap(pad, 9000);
            Shows(1);
            Assert.False(KeyboardIsOpen);
            Tap(pad, 9000);
            Assert.True(KeyboardIsOpen);
            ShowsNothing();
        }

        /// <summary>The press that steps the grid onto its last cell is the
        /// bar's Fire too. It fires nothing there until it is pressed
        /// again.</summary>
        [Fact]
        public void AGridsPressThatOpensAHotbar_FiresNothingThere()
        {
            var pad = AddPad();
            Opens(Grid(1, MenuFireType.Click, "Gamepad DPad"), 3, 2);
            Hotbar(2);
            Poll();
            pad.Hat = 0;
            Poll(4);
            Shows(2, 1);
            Assert.False(Fired(2, 1));
            pad.Hat = -1;
            Poll();
            pad.Hat = 0;
            Poll();
            Assert.True(Fired(2, 1));
            ShowsNothing();
        }

        /// <summary>Down is the bar's Show or Hide and a cell of the ring that
        /// opens the bar. It is the ring's while the bar is closed.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AHotbarsShowDirection_WaitsForTheRingThatOpensTheBar(bool barFirst)
        {
            var pad = AddPad();
            if (barFirst) Hotbar(2);
            Opens(Ring(1, host: "Gamepad DPad"), Right, 2);
            if (!barFirst) Hotbar(2);
            Poll();
            pad.Hat = 18000;
            Poll(2);
            Shows(1, Down);
            pad.Hat = -1;
            Poll(2);
            ShowsNothing();

            Tap(pad, 9000);
            Poll();
            Shows(2, 1);
            Tap(pad, 18000);
            Poll();
            ShowsNothing();
        }

        /// <summary>On a stick the whole push waits: the directions it sweeps
        /// over step and fire nothing in a bar that opened under it.</summary>
        [Fact]
        public void AStickHotbarOpenedUnderAPush_WaitsForTheWholePush()
        {
            var pad = AddPad();
            var bar = Hotbar(1);
            bar.HostDescriptor = "Gamepad RightStick";
            bar.EngageDeadzonePercent = 61;
            Poll();
            Push(pad, Up);
            Poll();
            Run(Macro(OpenMenuStep(1)));
            foreach (int cell in new[] { Up, Right, Down, Left })
            {
                Push(pad, cell);
                Poll(2);
                Shows(1, 1);
                Assert.False(Fired(1, 1));
            }
            PassStickHold();
            LetGo(pad);
            Poll();
            Shows(1, 1);
            PassStickHold();
            Push(pad, Right);
            Poll();
            Shows(1, 2);
        }

        // ── The On-Screen Keyboard ───────────────────────────────

        [Fact]
        public void ARingsCell_OpensTheOnScreenKeyboard_WhichItsCloseControlCloses()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Keyboard(2);
            Poll();
            Assert.False(KeyboardIsOpen);
            Flick(pad, Right);
            Assert.True(KeyboardIsOpen);
            Assert.Equal((Slot, 2), _im.OnScreenKeyboardOwner);
            ShowsNothing();

            // The stick steers the keyboard now, so no ring opens with it.
            Flick(pad, Up);
            Assert.True(KeyboardIsOpen);
            ShowsNothing();

            pad.Buttons.Add(CloseButton);
            Poll();
            Assert.False(KeyboardIsOpen);
            pad.Buttons.Clear();
            Poll();
            Push(pad, Up);
            Poll();
            Shows(1, Up);
        }

        [Fact]
        public void AWhileHeldKeyboard_StaysOpenWithNothingHeld_UntilItsInputIsPressedAndLetGo()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Keyboard(2, "Gamepad ButtonGuide").OpenPress = KeyboardOpenPress.WhileHeld;
            Poll();
            Flick(pad, Right);
            Assert.True(KeyboardIsOpen);
            Poll(40);
            Assert.True(KeyboardIsOpen);
            pad.Buttons.Add(Guide);
            Poll(3);
            Assert.True(KeyboardIsOpen);
            pad.Buttons.Clear();
            Poll();
            Assert.False(KeyboardIsOpen);
        }

        /// <summary>Opens With on a button that types too: the keyboard takes
        /// its press, so the release closes nothing.</summary>
        [Fact]
        public void AWhileHeldKeyboard_StaysOpen_WhenItsInputTypes()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Keyboard(2, "Gamepad ButtonA").OpenPress = KeyboardOpenPress.WhileHeld;
            Poll();
            Flick(pad, Right);
            Assert.True(KeyboardIsOpen);
            pad.Buttons.Add(TypeButton);
            Poll(3);
            pad.Buttons.Clear();
            Poll(3);
            Assert.True(KeyboardIsOpen);
        }

        /// <summary>An Opens With that is down when an Open Menu opens the
        /// keyboard has had its act, so letting it go closes nothing.</summary>
        [Fact]
        public void AnOpensWithHeldAtTheOpening_DoesNotCloseTheKeyboard()
        {
            var pad = AddPad();
            Opens(Ring(1), Right, 2);
            Keyboard(2, "Gamepad ButtonGuide").OpenPress = KeyboardOpenPress.Release;
            Poll();
            pad.Buttons.Add(Guide);
            Poll();
            Flick(pad, Right);
            Assert.True(KeyboardIsOpen);
            pad.Buttons.Clear();
            Poll(3);
            Assert.True(KeyboardIsOpen);

            pad.Buttons.Add(Guide);
            Poll();
            pad.Buttons.Clear();
            Poll();
            Assert.False(KeyboardIsOpen);
        }

        /// <summary>The keyboard's window takes the mouse too, so it opens
        /// with no controller on the slot.</summary>
        [Fact]
        public void AMacroOpensTheKeyboard_WithNoControllerOnTheSlot()
        {
            Keyboard(1);
            Poll();
            Run(Macro(OpenMenuStep(1)));
            Poll(3);
            Assert.Equal((Slot, 1), _im.OnScreenKeyboardOwner);
        }

        [Fact]
        public void AMenuOpenedInTheKeyboardsPlace_ClosesIt()
        {
            var pad = AddPad();
            Ring(1);
            Keyboard(2, "Gamepad ButtonGuide");
            Poll();
            pad.Buttons.Add(Guide);
            Poll();
            pad.Buttons.Clear();
            Poll();
            Assert.True(KeyboardIsOpen);

            Run(Macro(OpenMenuStep(1)));
            Shows(1);
            Poll();
            Assert.False(KeyboardIsOpen);
            Shows(1);
            Push(pad, Up);
            Poll();
            Shows(1, Up);
        }

        // ── A macro step ─────────────────────────────────────────

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AMacroStep_OpensAMenuOfItsSlot_InBothEvaluators(bool extended)
        {
            var pad = AddPad();
            Ring(1, host: "Gamepad LeftStick");
            Ring(2);
            Poll();
            pad.LeftX = 1;
            Poll();
            Shows(1, Right);

            // The open menu closes and commits nothing.
            Run(Macro(OpenMenuStep(2)), extended);
            Shows(2);
            Assert.False(Fired(1, Right));
            pad.LeftX = 0;
            Poll();
            Assert.False(Fired(1, Right));
            Shows(2);
            Flick(pad, Up);
            Assert.True(Fired(2, Up));
            ShowsNothing();

            // A step that names no menu, or one that is gone, does nothing.
            Run(Macro(OpenMenuStep(0), OpenMenuStep(9)), extended);
            Poll();
            ShowsNothing();
        }

        [Fact]
        public void ASwitchLayerStepFirst_OpensAMenuOfTheNewLayer()
        {
            AddPad();
            Ring(2).LayerMask = "L1";
            Poll();
            Run(Macro(OpenMenuStep(2)));
            ShowsNothing();
            Run(Macro(new MacroAction { Type = MacroActionType.SwitchLayer, SwitchLayerMask = "L1" }, OpenMenuStep(2)));
            Shows(2);
            Poll();
            Shows(2);
        }

        [Fact]
        public void AHotbarFromAMacro_ShowsOnEachController_AndTheFirstOneUsedKeepsIt()
        {
            var a = AddPad();
            var b = AddPad();
            Hotbar(1);
            Poll();
            Run(Macro(OpenMenuStep(1)));
            Poll();
            Shows(1, 1);

            Tap(b, 9000);
            Shows(1, 2);
            Tap(a, 0);
            Assert.False(Fired(1, 1));
            Shows(1, 2);
            b.Hat = 0;
            Poll();
            Assert.True(Fired(1, 2));
            ShowsNothing();
        }

        /// <summary>Two macros, or a cell and a macro, can each open a menu in
        /// one poll, before the first one's menu has had a tick. One is open
        /// afterward, the last.</summary>
        [Theory]
        [InlineData("ring", "ring")]
        [InlineData("ring", "hotbar")]
        [InlineData("hotbar", "ring")]
        [InlineData("ring", "keyboard")]
        [InlineData("keyboard", "ring")]
        [InlineData("keyboard", "keyboard")]
        public void TwoOpenMenusInOnePoll_LeaveTheLastOneOpen(string first, string second)
        {
            var pad = AddPad();
            void Menu(int id, string kind)
            {
                if (kind == "ring") Ring(id, host: id == 1 ? "Gamepad LeftStick" : "Gamepad RightStick");
                else if (kind == "hotbar") Hotbar(id);
                else Keyboard(id);
            }
            Menu(1, first);
            Menu(2, second);
            Poll();
            Run(Macro(OpenMenuStep(1)));
            Run(Macro(OpenMenuStep(2)));
            Poll(2);
            Assert.Equal(second == "keyboard", KeyboardIsOpen);
            if (second == "keyboard")
            {
                Assert.Equal((Slot, 2), _im.OnScreenKeyboardOwner);
                ShowsNothing();
                pad.Buttons.Add(CloseButton);
                Poll();
                pad.Buttons.Clear();
            }
            else
            {
                Shows(2, second == "hotbar" ? 1 : -1);
                if (second == "hotbar") Tap(pad, 18000);
                else Flick(pad, Up);
                Assert.Equal(second == "ring", Fired(2, Up));
            }
            Poll();
            ShowsNothing();
            Assert.False(KeyboardIsOpen);
        }

        [Fact]
        public void AnOpenKeyboard_NamedLastInAPoll_StaysOpen()
        {
            var pad = AddPad();
            Ring(1);
            Keyboard(2, "Gamepad ButtonGuide");
            Poll();
            pad.Buttons.Add(Guide);
            Poll();
            pad.Buttons.Clear();
            Poll();
            Run(Macro(OpenMenuStep(1)));
            Run(Macro(OpenMenuStep(2)));
            Poll(2);
            Assert.True(KeyboardIsOpen);
            ShowsNothing();
        }

        // ── More than one controller, more than one slot ─────────

        [Fact]
        public void APushOnEitherController_SteersAndClosesTheTarget_OnBoth()
        {
            var a = AddPad();
            var b = AddPad();
            Opens(Ring(1), Right, 2);
            Ring(2);
            Poll();
            Flick(a, Right);
            Shows(2);
            Push(b, Up);
            Poll(2);
            Shows(2, Up);
            LetGo(b);
            Poll();
            Assert.True(Fired(2, Up));
            ShowsNothing();
            Poll(40);

            // Controller A finds ring 2 closed, so its push is ring 1's.
            Push(a, Up);
            Poll();
            Shows(1, Up);
        }

        /// <summary>Each controller has its own hotbar. One that is up stays
        /// as it is while the other controller's cell shows its own.</summary>
        [Fact]
        public void AHotbarUpOnOneController_ShowsOnTheOneThatFiredToo()
        {
            var a = AddPad();
            var b = AddPad();
            Hotbar(1);
            Opens(Ring(2), Right, 1);
            Poll();
            Tap(a, 18000);
            Tap(a, 9000);
            Shows(1, 2);

            Flick(b, Right);
            Poll();
            Shows(1, 1);
            Tap(b, 27000);
            Shows(1, 0);
            Tap(b, 18000);
            Poll();
            Shows(1, 2);
            Tap(a, 18000);
            Poll();
            ShowsNothing();
        }

        /// <summary>A push that holds a ring open on one controller goes on
        /// while the other controller's cell opens that ring there.</summary>
        [Fact]
        public void ARingPushedOpenOnOneController_OpensOnTheOneThatFiredToo()
        {
            var a = AddPad();
            var b = AddPad();
            Opens(Ring(1, host: "Gamepad LeftStick"), Right, 2);
            Ring(2);
            Poll();
            Push(a, Up);
            Poll();
            Shows(2, Up);

            b.LeftX = 1;
            Poll();
            b.LeftX = 0;
            Poll();
            Shows(2);
            LetGo(a);
            Poll();
            Assert.True(Fired(2, Up));
            Shows(2);
            Flick(b, Down);
            Assert.True(Fired(2, Down));
            ShowsNothing();
        }

        /// <summary>A controller without the touchpad a menu is steered with
        /// does not hold that menu open once the one that has it is
        /// gone.</summary>
        [Fact]
        public void AMenuIsHeldOpen_OnlyWhereItCanBeSteered()
        {
            var a = AddPad();
            AddPad();
            a.Ud.CapTouchpadCount = 2;
            Ring(1, host: "Touchpad 1");
            Poll();
            Run(Macro(OpenMenuStep(1)));
            Poll(3);
            Shows(1);
            Assert.Equal(a.Ud.InstanceGuid, _im.ActiveMenuOverlay.Device);
            a.Read = false;
            _im.PurgeMenuContextsForDevice(a.Ud.InstanceGuid);
            Poll();
            ShowsNothing();
        }

        [Fact]
        public void AControllerThatJoins_FindsTheMenuOpen()
        {
            var a = AddPad();
            var b = AddPad();
            b.Read = false;
            Opens(Ring(1), Right, 2);
            Ring(2);
            Poll();
            Flick(a, Right);
            Shows(2);
            b.Read = true;
            Poll();
            Flick(b, Up);
            Assert.True(Fired(2, Up));
            Assert.False(Fired(1, Up));
            ShowsNothing();
        }

        /// <summary>A controller that joined while the menu waits for its
        /// first input waits too, so its resting center opens nothing once the
        /// other controller is gone.</summary>
        [Fact]
        public void AControllerThatJoins_WaitsForAnInputToo()
        {
            var a = AddPad();
            var b = AddPad();
            b.Read = false;
            var first = Ring(1, MenuFireType.Always);
            first.HasCenter = true;
            OpensWith(first);
            Opens(first, 0, 2);
            var second = Ring(2, MenuFireType.Always);
            second.HasCenter = true;
            Opens(second, 0, 1);
            Poll();
            Act(a);
            Shows(2, 0);
            b.Read = true;
            Poll();
            a.Read = false;
            Poll(60);       // 300 ms, past the 250 a read stays good
            Shows(2, 0);
            Push(b, Right);
            Poll();
            Shows(2, Right);
        }

        /// <summary>One menu is on screen at a time, and the first keeps it.
        /// An Open Menu takes the picture of its own slot's menu alone.</summary>
        [Fact]
        public void AnotherSlotsMenu_KeepsTheScreen_UntilItCloses()
        {
            const int otherSlot = Slot + 1;
            var pad = AddPad();
            var other = AddPad(otherSlot);
            var otherSet = new MappingSet();
            otherSet.Menus.Add(new MenuDefinitionEntry
            {
                MenuId = 1, Kind = MenuKind.Radial, CellCount = 4, HasCenter = false,
                HostDescriptor = "Gamepad RightStick", FireType = MenuFireType.TouchRelease, EngageDeadzonePercent = 25,
            });
            SettingsManager.SlotMappingSets[otherSlot] = otherSet;
            Opens(Ring(1), Right, 2);
            Ring(2);
            Poll();
            Push(other, Down);
            Poll();
            Assert.Equal(otherSlot, _im.ActiveMenuOverlay.Slot);
            Flick(pad, Right);
            Assert.Equal((otherSlot, Down), (_im.ActiveMenuOverlay.Slot, _im.ActiveMenuOverlay.HoveredIndex));
            LetGo(other);
            Poll(2);
            Shows(2);
        }
    }
}
