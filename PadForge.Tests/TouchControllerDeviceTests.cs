using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PadForge.Common.TouchController;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Touch Controller's device (#599): one row of the Gamepad kind,
    /// whose surface is exactly the showing pad's controls, and whose state
    /// the touch windows' thread writes copy-on-write, as a program device
    /// keeps its own, so the poll thread reads a whole change with no
    /// lock.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class TouchControllerDeviceTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly string _path = Path.Combine(Path.GetTempPath(), "PadForgeTouchDevice_" + Guid.NewGuid().ToString("N") + ".xml");

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.SlotMappingSets = _sets;
            InputManager.RegistrationFoundForTest = null;
            try { File.Delete(_path); } catch { }
        }

        private static void FreshLists()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
        }

        private static TouchControllerDevice Showing(TouchControllerStarter starter)
        {
            var device = new TouchControllerDevice();
            device.SetSurface(TouchControllerPadSurface.Of(TouchControllerStarters.Make(starter)));
            return device;
        }

        [Fact]
        public void ItIsOneFixedDeviceOfTheGamepadKind_OnPadForgesOwnScheme()
        {
            var device = new TouchControllerDevice();
            Assert.Equal("overlay://pad", device.DevicePath);
            Assert.Equal(new Guid("BEBC0001-0000-0000-0000-CAFEFACE0003"), device.InstanceGuid);
            Assert.Equal(new Guid("BEBC0000-0000-0000-0000-CAFEFACE0003"), device.ProductGuid);
            Assert.Equal(new TouchControllerDevice().InstanceGuid, device.InstanceGuid);
            Assert.Equal((ushort)0xBEEF, device.VendorId);
            Assert.Equal((ushort)0xCA7D, device.ProductId);
            Assert.Equal(InputDeviceType.Gamepad, device.GetInputDeviceType());
            Assert.Equal("Touch Controller", device.Name);
            Assert.Equal(SyntheticInstanceId.From("overlay://pad"), device.SdlInstanceId);
            Assert.True(device.SdlInstanceId >= SyntheticInstanceId.ReservedBase);
            // Its own ids are nobody else's.
            Assert.NotEqual(TouchpadOverlayDevice.OverlayProductGuid, device.ProductGuid);
            Assert.NotEqual(TouchpadOverlayDevice.OverlayInstanceGuid, device.InstanceGuid);
            Assert.NotEqual(new TouchpadOverlayDevice().ProductId, device.ProductId);
            Assert.True(InputService.IsOwnSchemeWrapper(device));
            Assert.True(DeviceRowViewModel.IsInternalVirtualPath(device.DevicePath));

            // It has no motor and says so.
            Assert.False(device.HasRumble);
            Assert.False(device.HasRumbleTriggers);
            Assert.False(device.SetRumble(65535, 65535));
            Assert.False(device.StopRumble());
            Assert.False(((ISdlInputDevice)device).SetTriggerRumble(65535, 65535));
        }

        /// <summary>The Devices page and every mapping list name the device
        /// in the language in use, by its path, as they name the Touchpad
        /// Overlay.</summary>
        [Fact]
        public void ItsRowIsNamedInTheLanguageInUse()
        {
            var row = new UserDevice();
            row.LoadFromExternalDevice(new TouchControllerDevice());
            Assert.Equal(Strings.Instance.Dashboard_TouchController, InputService.LocalizedDeviceName(row));
            string service = ExtrasPageTests.RepoText("PadForge.App", "Services", "InputService.cs");
            Assert.Contains("case TouchControllerDevice.TouchControllerPath: return Strings.Instance.Dashboard_TouchController;", service);
            Assert.Contains(": ud.DevicePath == TouchControllerDevice.TouchControllerPath ? Strings.Instance.Dashboard_TouchController", service);
        }

        /// <summary>The surface is exactly the showing pad's controls: a
        /// stick's two axes, a trigger's one, its buttons, a hat for a D-pad
        /// and a touchpad of five fingers for a touch area, with nothing the
        /// pad lacks.</summary>
        [Fact]
        public void TheSurfaceIsExactlyTheShowingPadsControls()
        {
            var empty = new TouchControllerDevice();
            Assert.Empty(empty.SupportedAxisIndices);
            Assert.Empty(empty.SupportedButtonIndices);
            Assert.Equal(0, empty.NumHats);
            Assert.False(empty.HasTouchpad);
            Assert.Empty(empty.GetDeviceObjects());

            var full = Showing(TouchControllerStarter.FullGamepad);
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, full.SupportedAxisIndices);
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, full.SupportedButtonIndices);
            Assert.Equal(1, full.NumHats);
            Assert.False(full.HasTouchpad);
            Assert.Equal(11, full.NumButtons);
            Assert.Equal(6 + 11 + 1, full.GetDeviceObjects().Length);
            Assert.Equal("Left Trigger", full.GetDeviceObjects().Single(o => o.InputIndex == 2 && o.ObjectType == DeviceObjectTypeFlags.AbsoluteAxis).Name);
            Assert.Equal("D-Pad", full.GetDeviceObjects().Single(o => o.ObjectType == DeviceObjectTypeFlags.PointOfViewController).Name);

            var racing = Showing(TouchControllerStarter.Racing);
            Assert.Equal(new[] { 0, 1, 2, 5 }, racing.SupportedAxisIndices);
            Assert.Equal(new[] { 0, 1, 4, 5, 6, 7 }, racing.SupportedButtonIndices);
            Assert.Equal(0, racing.NumHats);

            var handheld = Showing(TouchControllerStarter.Handheld);
            Assert.Empty(handheld.SupportedAxisIndices);
            Assert.Equal(new[] { 10, 11, 12, 13, 14, 15, 16 }, handheld.SupportedButtonIndices);
            Assert.True(handheld.HasTouchpad);
            Assert.Equal(1, handheld.NumTouchpads);
            Assert.Equal(new[] { 5 }, handheld.TouchpadFingerCounts);
            Assert.Equal(true, handheld.TouchpadClickSupported);
            Assert.Equal(17, handheld.NumButtons);
            // The touchpad's click is the touchpad's: no button object for it.
            Assert.DoesNotContain(handheld.GetDeviceObjects(), o => o.InputIndex == 16 && o.ObjectType == DeviceObjectTypeFlags.PushButton);
            Assert.Equal("Right Paddle 1", handheld.GetDeviceObjects().Single(o => o.InputIndex == 12).Name);

            var touch = Showing(TouchControllerStarter.TouchArea);
            Assert.Empty(touch.SupportedAxisIndices);
            Assert.Equal(new[] { 16 }, touch.SupportedButtonIndices);
            Assert.Empty(touch.GetDeviceObjects());

            // A trigger's axis rests at 0 and a stick's at the middle.
            Assert.Equal(0, full.PublishedForTest.Axis[2]);
            Assert.Equal(0, full.PublishedForTest.Axis[5]);
            Assert.Equal(32767, full.PublishedForTest.Axis[0]);
            Assert.Equal(32767, full.PublishedForTest.Axis[4]);
            Assert.Equal(-1, full.PublishedForTest.Povs[0]);
            Assert.Null(full.PublishedForTest.Touchpads);
            Assert.All(handheld.PublishedForTest.Touchpads[0].FingerContactId, id => Assert.Equal(-1, id));

            // An axis the pad lacks rests too: the row's mapping stays from
            // pad to pad, and a stick's axis left at 0 reads as pushed to its
            // corner.
            var lacking = Showing(TouchControllerStarter.Racing);
            lacking.SetSurface(TouchControllerPadSurface.Of(TouchControllerStarters.Make(TouchControllerStarter.Handheld)));
            Assert.Equal(new[] { 32767, 32767, 0, 32767, 32767, 0 }, lacking.PublishedForTest.Axis.Take(6));
            Assert.Equal(new[] { 32767, 32767, 0, 32767, 32767, 0 }, new TouchControllerDevice().PublishedForTest.Axis.Take(6));
            lacking.SetButton(10, true);
            Assert.True(lacking.PublishedForTest.Buttons[10]);
            lacking.ReleaseAll();
            Assert.False(lacking.PublishedForTest.Buttons[10]);
            Assert.Equal(new[] { 32767, 32767, 0, 32767, 32767, 0 }, lacking.PublishedForTest.Axis.Take(6));
            Assert.Equal(new[] { 32767, 32767, 0, 32767, 32767, 0 }, lacking.GetCurrentState().Axis.Take(6));
        }

        /// <summary>A pad that changes the surface lets every control go and
        /// says so once, for the row to read the new one. The same surface
        /// again changes nothing and says nothing.</summary>
        [Fact]
        public void ANewSurface_LetsEverythingGo_AndIsHeardOnce()
        {
            var device = Showing(TouchControllerStarter.FullGamepad);
            int heard = 0;
            device.CapabilitiesChanged += () => heard++;
            device.SetButton(0, true);
            device.SetStick(0, 65535, 0);
            Assert.False(device.SetSurface(TouchControllerPadSurface.Of(TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, "Another", "floating", 4))));
            Assert.Equal(0, heard);
            Assert.True(device.PublishedForTest.Buttons[0]);

            Assert.True(device.SetSurface(TouchControllerPadSurface.Of(TouchControllerStarters.Make(TouchControllerStarter.Racing))));
            Assert.Equal(1, heard);
            var s = device.PublishedForTest;
            Assert.False(s.Buttons[0]);
            Assert.Equal(32767, s.Axis[0]);
            // A control the new pad lacks is left out.
            device.SetButton(2, true);
            device.SetHat(9000);
            Assert.False(device.PublishedForTest.Buttons[2]);
            Assert.Equal(-1, device.PublishedForTest.Povs[0]);
            Assert.Same(s, device.PublishedForTest);
        }

        /// <summary>Each setter publishes a new state and leaves the one it
        /// found as it was, so a state the poll thread took is whole. A set
        /// of what is already set publishes nothing.</summary>
        [Fact]
        public void EveryChangeIsCopyOnWrite_AndNoChangePublishesNothing()
        {
            var device = Showing(TouchControllerStarter.FullGamepad);
            var before = device.PublishedForTest;
            device.SetButton(0, true);
            var pressed = device.PublishedForTest;
            Assert.NotSame(before, pressed);
            Assert.False(before.Buttons[0]);
            Assert.True(pressed.Buttons[0]);
            device.SetButton(0, true);
            Assert.Same(pressed, device.PublishedForTest);

            device.SetAxis(2, 70000);
            Assert.Equal(65535, device.PublishedForTest.Axis[2]);
            device.SetAxis(5, -3);
            Assert.Equal(0, device.PublishedForTest.Axis[5]);

            // A stick's two axes land in one change.
            var beforeStick = device.PublishedForTest;
            device.SetStick(3, 100, 200);
            var stick = device.PublishedForTest;
            Assert.Equal((100, 200), (stick.Axis[3], stick.Axis[4]));
            Assert.Equal((32767, 32767), (beforeStick.Axis[3], beforeStick.Axis[4]));

            device.SetHat(4500);
            Assert.Equal(4500, device.PublishedForTest.Povs[0]);
            device.SetHat(36000);
            Assert.Equal(-1, device.PublishedForTest.Povs[0]);

            // The poll thread's read is a pooled copy of the state published.
            var read = device.GetCurrentState();
            Assert.NotSame(device.PublishedForTest, read);
            Assert.True(read.Buttons[0]);
            Assert.Equal(100, read.Axis[3]);
        }

        /// <summary>The touch area is the device's touchpad: five fingers,
        /// each landing with a new contact id, places kept inside 0 to 1, and
        /// the click on button 16 and the touchpad's click.</summary>
        [Fact]
        public void TheTouchAreaIsATouchpadOfFiveFingers_WithItsClick()
        {
            var device = Showing(TouchControllerStarter.Handheld);
            device.SetFinger(0, 0.25f, 0.5f, true, 0.8f);
            device.SetFinger(4, 1.5f, -2f, true);
            device.SetFinger(5, 0.5f, 0.5f, true);
            var pad = device.PublishedForTest.Touchpads[0];
            Assert.True(pad.FingerDown[0] && pad.FingerDown[4]);
            Assert.Equal((0.25f, 0.5f, 0.8f), (pad.FingerX[0], pad.FingerY[0], pad.FingerPressure[0]));
            Assert.Equal((1f, 0f), (pad.FingerX[4], pad.FingerY[4]));
            int first = pad.FingerContactId[0];
            Assert.True(first > 0 && pad.FingerContactId[4] > first);
            device.SetFinger(0, 0.3f, 0.5f, true);
            Assert.Equal(first, device.PublishedForTest.Touchpads[0].FingerContactId[0]);
            device.SetFinger(0, 0.3f, 0.5f, false);
            Assert.Equal(-1, device.PublishedForTest.Touchpads[0].FingerContactId[0]);
            Assert.Equal(0f, device.PublishedForTest.Touchpads[0].FingerPressure[0]);
            device.SetFinger(0, 0.3f, 0.5f, true);
            Assert.True(device.PublishedForTest.Touchpads[0].FingerContactId[0] > first);

            device.SetTouchpadClick(true);
            Assert.True(device.PublishedForTest.Buttons[16]);
            Assert.True(device.PublishedForTest.Touchpads[0].Clicked);
            device.SetTouchpadClick(false);
            Assert.False(device.PublishedForTest.Buttons[16]);

            // A pad with no touch area takes no finger and no click.
            var full = Showing(TouchControllerStarter.FullGamepad);
            var state = full.PublishedForTest;
            full.SetFinger(0, 0.5f, 0.5f, true);
            full.SetTouchpadClick(true);
            Assert.Same(state, full.PublishedForTest);
        }

        /// <summary>Let go of everything at once: buttons up, axes at rest,
        /// the hat centered, fingers lifted, the click up. A device already
        /// at rest publishes nothing.</summary>
        [Fact]
        public void ReleaseAll_PutsEveryControlAtRest()
        {
            var device = new TouchControllerDevice();
            device.SetSurface(TouchControllerSurface.Of(new[] { 0, 1 }, new[] { 2 }, new[] { 0, 12 }, true, true));
            device.Edit(0, static (e, _) =>
            {
                e.SetButton(0, true);
                e.SetButton(12, true);
                e.SetAxis(0, 0);
                e.SetAxis(2, 40000);
                e.SetHat(18000);
                e.SetFinger(1, 0.5f, 0.5f, true);
                e.SetTouchpadClick(true);
            });
            device.ReleaseAll();
            var s = device.PublishedForTest;
            Assert.False(s.Buttons[0] || s.Buttons[12] || s.Buttons[16]);
            Assert.Equal(32767, s.Axis[0]);
            Assert.Equal(0, s.Axis[2]);
            Assert.Equal(-1, s.Povs[0]);
            Assert.False(s.Touchpads[0].FingerDown[1]);
            Assert.False(s.Touchpads[0].Clicked);
            device.ReleaseAll();
            Assert.Same(s, device.PublishedForTest);

            // The editor's own release does the same inside one change.
            device.Edit(0, static (e, _) => { e.SetButton(0, true); e.SetFinger(2, 0.1f, 0.1f, true); });
            device.Edit(0, static (e, _) => e.ReleaseAll());
            Assert.False(device.PublishedForTest.Buttons[0]);
            Assert.False(device.PublishedForTest.Touchpads[0].FingerDown[2]);
        }

        /// <summary>One pointer message's every touch lands in one change:
        /// one publish, whatever it sets, and none when nothing moved.</summary>
        [Fact]
        public void AnEdit_LandsEveryControlInOneChange()
        {
            var device = Showing(TouchControllerStarter.FullGamepad);
            var before = device.PublishedForTest;
            var seen = new List<CustomInputState>();
            device.Edit(seen, (e, list) =>
            {
                e.SetButton(0, true);
                list.Add(device.PublishedForTest);
                e.SetButton(1, true);
                e.SetAxis(2, 65535);
                list.Add(device.PublishedForTest);
            });
            // Nothing is published until the edit ends.
            Assert.All(seen, s => Assert.Same(before, s));
            var after = device.PublishedForTest;
            Assert.True(after.Buttons[0] && after.Buttons[1]);
            Assert.Equal(65535, after.Axis[2]);
            device.Edit(0, static (e, _) => { e.SetButton(0, true); e.SetAxis(2, 65535); });
            Assert.Same(after, device.PublishedForTest);
        }

        /// <summary>The surface a pad gives is what its controls drive: an
        /// axis a stick and a trigger both drive rests as the stick's, codes
        /// outside the gamepad layout are left out, and the touchpad's click
        /// is no button of the surface.</summary>
        [Fact]
        public void APadsSurface_IsWhatItsControlsDrive()
        {
            var pad = new TouchControllerPad { Name = "Odd", Aspect = 2 };
            foreach (var (kind, code) in new[] { ("stick", 5), ("slider", 5), ("slider", 2), ("button", 16), ("button", 3), ("button", 300), ("dpad", 0), ("dpad", 0) })
                pad.Controls.Add(new TouchControllerControl { Kind = kind, Code = code });
            var surface = TouchControllerPadSurface.Of(pad);
            Assert.Equal(new[] { 2, 5 }, surface.Controls.Axes);
            Assert.Equal(new[] { 3 }, surface.Controls.Buttons);
            Assert.True(surface.Controls.HasPov);
            Assert.False(surface.HasTouchArea);
            Assert.Equal(32767, surface.RestOf(5));
            Assert.Equal(0, surface.RestOf(2));
            Assert.Same(TouchControllerSurface.Empty, TouchControllerPadSurface.Of(null));
        }

        /// <summary>What the device costs the poll thread on each pass while
        /// a pad shows, and what one control's change costs the touch thread,
        /// written to %TEMP%\PadForgeTouchControllerDeviceBench.txt. Off, the
        /// device is off the device list and the engine reads nothing of
        /// it.</summary>
        [Fact]
        public void ThePollsReadAndATouch_Bench()
        {
            var device = Showing(TouchControllerStarter.FullGamepad);
            const int passes = 200_000;
            for (int i = 0; i < 1000; i++) device.GetCurrentState();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < passes; i++) device.GetCurrentState();
            double read = watch.Elapsed.TotalMilliseconds * 1_000_000 / passes;
            watch.Restart();
            for (int i = 0; i < passes; i++) device.SetButton(0, (i & 1) == 0);
            double touch = watch.Elapsed.TotalMilliseconds * 1_000_000 / passes;
            device.ReleaseAll();
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "PadForgeTouchControllerDeviceBench.txt"), string.Join(Environment.NewLine,
                FormattableString.Invariant($"the poll's read: {read:F0} ns a pass"),
                FormattableString.Invariant($"a button's change: {touch:F0} ns")));
            Assert.False(device.PublishedForTest.Buttons[0]);
        }

        /// <summary>A quiet slot hears the device (the quiet slots' rule that
        /// every change of a device's state moves the pass): once passes with
        /// nothing new are reused, a press on the pad reaches the slot's
        /// output on the next pass, and the release on the one after.</summary>
        [Fact]
        public void AQuietSlot_HearsAPress_AndItsRelease()
        {
            FreshLists();
            var device = Showing(TouchControllerStarter.Racing);
            var guid = TouchControllerDevice.TouchControllerInstanceGuid;
            var set = new MappingSet();
            set.Rows.Add(SlotQuietScript.Row("ButtonA", "Button 0", guid.ToString()));
            using var rig = new SlotQuietTests.Rig(Array.Empty<Guid>(), set, () => new PadSetting());
            device.SetAttached(true);
            SettingsManager.UserDevices.Items.Add(new UserDevice
            {
                InstanceGuid = guid, Device = device, IsOnline = true, CapType = InputDeviceType.Gamepad,
                VendorId = TouchControllerDevice.TouchControllerVendorId, ProdId = TouchControllerDevice.TouchControllerProductId,
            });
            var us = new UserSetting { InstanceGuid = guid, MapTo = 0 };
            us.SetPadSetting(new PadSetting());
            SettingsManager.UserSettings.Items.Add(us);
            rig.Im.SlotQuietForTest = InputManager.SlotQuietMode.On;
            for (int pass = 0; pass < 12; pass++) rig.Pass();
            Assert.True(rig.Im.SlotSkippedForTest(0), "the slot never went quiet");
            Assert.Equal(0, rig.Im.CombinedOutputStates[0].Buttons & Gamepad.A);
            device.SetButton(0, true);
            rig.Pass();
            Assert.False(rig.Im.SlotSkippedForTest(0));
            Assert.NotEqual(0, rig.Im.CombinedOutputStates[0].Buttons & Gamepad.A);
            for (int pass = 0; pass < 12; pass++) rig.Pass();
            Assert.NotEqual(0, rig.Im.CombinedOutputStates[0].Buttons & Gamepad.A);
            device.SetButton(0, false);
            rig.Pass();
            Assert.Equal(0, rig.Im.CombinedOutputStates[0].Buttons & Gamepad.A);
        }

        /// <summary>Registered, the device has its row, online and loaded
        /// with the showing pad's surface, under the device list's lock. A
        /// new pad reloads the row. Taken down, the row stays and goes
        /// offline. A stopped manager registers nothing.</summary>
        [Fact]
        public void ItsRowFollowsThePad_AndStaysWhenItGoesOffline()
        {
            FreshLists();
            var engine = new InputManager();
            var device = Showing(TouchControllerStarter.Racing);
            int updates = 0;
            engine.DevicesUpdated += (_, _) => updates++;
            engine.RegisterTouchControllerDevice(device);
            var row = Assert.Single(SettingsManager.UserDevices.Items);
            Assert.Same(device, row.Device);
            Assert.True(row.IsOnline);
            Assert.True(device.IsAttached);
            Assert.Equal("overlay://pad", row.DevicePath);
            Assert.Equal(InputDeviceType.Gamepad, row.CapType);
            Assert.Equal(new[] { 0, 1, 2, 5 }, row.CapAxisIndices);
            Assert.Equal(new[] { 0, 1, 4, 5, 6, 7 }, row.CapButtonIndices);
            Assert.Equal(1, updates);

            device.SetSurface(TouchControllerPadSurface.Of(TouchControllerStarters.Make(TouchControllerStarter.Handheld)));
            Assert.Null(row.CapAxisIndices);
            Assert.Equal(new[] { 10, 11, 12, 13, 14, 15, 16 }, row.CapButtonIndices);
            Assert.True(row.HasTouchpad);
            Assert.Equal(new[] { 5 }, row.CapTouchpadFingerCounts);
            Assert.Equal(2, updates);

            engine.UnregisterTouchControllerDevice(device);
            Assert.Same(row, Assert.Single(SettingsManager.UserDevices.Items));
            Assert.False(row.IsOnline);
            Assert.False(device.IsAttached);
            // Off the manager, a new pad reloads no row.
            device.SetSurface(TouchControllerPadSurface.Of(TouchControllerStarters.Make(TouchControllerStarter.FullGamepad)));
            Assert.Equal(new[] { 10, 11, 12, 13, 14, 15, 16 }, row.CapButtonIndices);

            // The same device on the next start's manager: one row, found
            // again by its fixed ids.
            engine.ReleaseTouchControllerDevices();
            var next = new InputManager();
            next.RegisterTouchControllerDevice(device);
            Assert.Same(row, Assert.Single(SettingsManager.UserDevices.Items));
            Assert.True(row.IsOnline);
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, row.CapButtonIndices);
            // The stopped manager registers nothing and hears nothing.
            engine.RegisterTouchControllerDevice(device);
            int before = updates;
            device.SetSurface(TouchControllerPadSurface.Of(TouchControllerStarters.Make(TouchControllerStarter.TouchArea)));
            Assert.Equal(before, updates);
            next.ReleaseTouchControllerDevices();
        }

        /// <summary>A Reload of the settings while the device registers keeps
        /// the device listed and online: the row is found and loaded under the
        /// device list's lock, as a program device's is.</summary>
        [Fact]
        public void AReloadDuringARegistration_KeepsTheDevice()
        {
            FreshLists();
            var settings = new SettingsService(new MainViewModel());
            Assert.True(settings.SaveToFile(_path));
            var engine = new InputManager();
            var device = Showing(TouchControllerStarter.FullGamepad);
            System.Threading.Thread reload = null;
            Exception reloadFailure = null;
            InputManager.RegistrationFoundForTest = () =>
            {
                reload = new System.Threading.Thread(() =>
                {
                    try { settings.LoadFromFile(_path); }
                    catch (Exception e) { reloadFailure = e; }
                });
                reload.Start();
                reload.Join(2000);
            };
            try { engine.RegisterTouchControllerDevice(device); }
            finally { InputManager.RegistrationFoundForTest = null; }
            Assert.NotNull(reload);
            Assert.True(reload.Join(10000), "the reload did not finish");
            Assert.Null(reloadFailure);
            var row = Assert.Single(SettingsManager.UserDevices.Items, d => d.InstanceGuid == device.InstanceGuid);
            Assert.Same(device, row.Device);
            Assert.True(row.IsOnline);
            engine.ReleaseTouchControllerDevices();
        }

        /// <summary>The Touch Controller's device keeps its state in its own
        /// copy-on-write cell, read through the cell's pooled buffers, and its
        /// surface in its own class, both the device's own types in its
        /// file.</summary>
        [Fact]
        public void TheDeviceKeepsItsOwnCellAndSurface()
        {
            string touch = ExtrasPageTests.RepoText("PadForge.Engine", "Common", "TouchControllerDevice.cs");
            int from = touch.IndexOf("public sealed class TouchControllerDevice", StringComparison.Ordinal);
            int to = touch.IndexOf("public sealed class TouchControllerEdit", StringComparison.Ordinal);
            Assert.True(from >= 0 && to > from);
            string device = touch.Substring(from, to - from);
            Assert.Contains("private readonly TouchControllerStateCell _cell;", device);
            Assert.DoesNotContain("PooledInputStatePair", device);
            Assert.Contains("TouchControllerGamepadSurface.Of(all, buttons, hasPov)", touch);
            Assert.Contains("internal sealed class TouchControllerStateCell", touch);
            Assert.Contains("internal sealed class TouchControllerGamepadSurface", touch);
        }
    }
}
